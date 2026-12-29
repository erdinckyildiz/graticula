using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A stream service is fed over HTTP and subscribed to over a WebSocket — ADR-324. The root document carries the keys
/// Esri's Stream Service reference lists, a POST to <c>broadcast</c> is checked whole before anything is sent, and a
/// subscriber receives what was POSTed, filtered as it asked.
/// </summary>
/// <remarks>
/// The keys are from https://developers.arcgis.com/rest/services-reference/enterprise/stream-service/ and the
/// subscription from https://developers.arcgis.com/rest/services-reference/enterprise/subscribe-stream-service/; the
/// Maps SDK's StreamLayer drawing what is POSTed is proved headless (tools/sdk-probe/stream-drive.py, removed by ADR-366 and
/// kept on branch graticula-with-arcgis), which this suite
/// does not repeat. The client is .NET's own <see cref="ClientWebSocket"/>.
/// </remarks>
[Collection("catalogue walk")]
public sealed class AStreamServiceIsFedAndSubscribedTests : ArcGisClient
{
    private static async Task<(string Root, string Token, string Id, string User)> MakeStreamAsync(HttpClient http)
    {
        string root = BaseUrl!.TrimEnd('/');
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");
        string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";

        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/content/streams")
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                title = "Conformance vehicles " + Guid.NewGuid().ToString("N")[..8],
                geometryType = "esriGeometryPoint",
                wkid = 4326,
                trackIdField = "track_id",
                startTimeField = "observed",
                fields = new object[]
                {
                    new { name = "track_id", type = "esriFieldTypeString", nullable = false },
                    new { name = "speed", type = "esriFieldTypeDouble", nullable = true },
                    new { name = "observed", type = "esriFieldTypeDate", nullable = true },
                },
            }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"making a stream answered {(int)response.StatusCode}: {body}");
        return (root, token!, JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!, user);
    }

    private async Task DeleteAsync(string root, string token, string user, string id)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{user}/items/{id}/delete")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("f", "json")]),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, $"deleting the stream answered {(int)response.StatusCode}");
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> BroadcastAsync(string root, string token, string id, string json)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/rest/services/hosted/{id}/StreamServer/broadcast")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(body).RootElement.Clone());
    }

    private static async Task<ClientWebSocket> SubscribeAsync(string root, string id, string? token, string query = "", bool http2 = false)
    {
        ClientWebSocket socket = new();
        if (http2)
        {
            // RFC 8441: over HTTP/2 the handshake is an extended CONNECT, not a GET.
            socket.Options.HttpVersion = HttpVersion.Version20;
            socket.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        }

        using HttpMessageInvoker invoker = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });
        string ws = root.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ? "wss:" + root[6..] : "ws:" + root[5..];
        await socket.ConnectAsync(
            new Uri($"{ws}/ws/services/hosted/{id}/StreamServer/subscribe?outSR=4326"
                + (token is null ? string.Empty : $"&token={Uri.EscapeDataString(token)}") + query),
            invoker, CancellationToken.None);
        return socket;
    }

    /// <summary>
    /// One socket's messages, read one at a time with the read left pending between waits: cancelling a
    /// <see cref="ClientWebSocket"/> read aborts the socket, so "nothing arrived" is a race against a delay instead.
    /// </summary>
    private sealed class Listener(ClientWebSocket socket)
    {
        private Task<JsonElement>? _pending;

        public async Task<JsonElement?> NextAsync(TimeSpan within)
        {
            _pending ??= ReadAsync();
            if (await Task.WhenAny(_pending, Task.Delay(within)) != _pending)
            {
                return null;
            }

            JsonElement message = await _pending;
            _pending = null;
            return message;
        }

        private async Task<JsonElement> ReadAsync()
        {
            byte[] buffer = new byte[16384];
            using MemoryStream message = new();
            while (true)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None);
                Assert.NotEqual(WebSocketMessageType.Close, received.MessageType);
                message.Write(buffer, 0, received.Count);
                if (received.EndOfMessage)
                {
                    return JsonDocument.Parse(message.ToArray()).RootElement.Clone();
                }
            }
        }
    }

    [Fact]
    public async Task The_root_document_names_its_fields_geometry_track_and_socket()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            JsonElement service = await GetJsonAsync($"/rest/services/hosted/{id}/StreamServer?f=json");

            Assert.Equal("esriGeometryPoint", service.GetProperty("geometryType").GetString());
            Assert.Equal("objectid", service.GetProperty("objectIdField").GetString());
            Assert.Equal(4326, service.GetProperty("spatialReference").GetProperty("wkid").GetInt32());
            Assert.Equal("track_id", service.GetProperty("timeInfo").GetProperty("trackIdField").GetString());
            Assert.Equal("observed", service.GetProperty("timeInfo").GetProperty("startTimeField").GetString());

            List<string> fields = [];
            foreach (JsonElement field in service.GetProperty("fields").EnumerateArray())
            {
                fields.Add(field.GetProperty("name").GetString()!);
            }

            Assert.Equal(["objectid", "track_id", "speed", "observed"], fields);

            JsonElement stream = service.GetProperty("streamUrls")[0];
            Assert.Equal("ws", stream.GetProperty("transport").GetString());
            string socket = stream.GetProperty("urls")[0].GetString()!;
            Assert.EndsWith($"/ws/services/hosted/{id}/StreamServer", socket, StringComparison.Ordinal);
            Assert.StartsWith("ws", socket, StringComparison.Ordinal);

            // The item is the type Esri's item reference names.
            JsonElement item = await GetJsonAsync($"/sharing/rest/content/items/{id}?f=json");
            Assert.Equal("Stream Service", item.GetProperty("type").GetString());
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    [Fact]
    public async Task A_POST_with_one_bad_observation_sends_none_and_says_which()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            using ClientWebSocket socket = await SubscribeAsync(root, id, token);
            Listener heardBy = new(socket);
            await Task.Delay(300);

            (HttpStatusCode status, JsonElement body) = await BroadcastAsync(root, token, id, """
                [ { "geometry": { "x": 29.0, "y": 41.0 }, "attributes": { "track_id": "bus-1", "speed": 12.5 } },
                  { "geometry": { "x": 29.1, "y": 41.1 }, "attributes": { "track_id": "bus-2", "speed": "fast" } } ]
                """);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            string details = body.GetProperty("error").GetProperty("details").ToString();
            Assert.Contains("Feature 1", details, StringComparison.Ordinal);
            Assert.Contains("speed", details, StringComparison.Ordinal);

            // Nothing from the refused POST reached the subscriber.
            Assert.Null(await heardBy.NextAsync(TimeSpan.FromSeconds(1)));

            (status, body) = await BroadcastAsync(root, token, id, """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "geometry": { "type": "Point", "coordinates": [29.0, 41.0] },
                    "properties": { "track_id": "bus-1", "speed": 12.5 } } ] }
                """);
            Assert.True(status == HttpStatusCode.OK, $"GeoJSON answered {(int)status}: {body}");
            Assert.Equal(1, body.GetProperty("received").GetInt32());
            JsonElement? heard = await heardBy.NextAsync(TimeSpan.FromSeconds(5));
            Assert.True(heard is not null, "The accepted observation did not reach the subscriber.");
            Assert.Equal("bus-1", heard!.Value.GetProperty("attributes").GetProperty("track_id").GetString());
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    [Fact]
    public async Task A_subscriber_receives_what_its_where_and_envelope_keep()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            using ClientWebSocket fast = await SubscribeAsync(root, id, token, "&where=" + Uri.EscapeDataString("speed > 10"));
            using ClientWebSocket inside = await SubscribeAsync(root, id, token, "&geometry=28.5,40.5,29.5,41.5");
            Listener toFastSocket = new(fast);
            Listener toInsideSocket = new(inside);
            await Task.Delay(300);

            (HttpStatusCode status, JsonElement body) = await BroadcastAsync(root, token, id, """
                [ { "geometry": { "x": 29.0, "y": 41.0 }, "attributes": { "track_id": "slow-inside", "speed": 5 } },
                  { "geometry": { "x": 32.0, "y": 39.0 }, "attributes": { "track_id": "fast-outside", "speed": 50 } } ]
                """);
            Assert.True(status == HttpStatusCode.OK, $"broadcast answered {(int)status}: {body}");

            JsonElement? toFast = await toFastSocket.NextAsync(TimeSpan.FromSeconds(5));
            JsonElement? toInside = await toInsideSocket.NextAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("fast-outside", toFast?.GetProperty("attributes").GetProperty("track_id").GetString());
            Assert.Equal("slow-inside", toInside?.GetProperty("attributes").GetProperty("track_id").GetString());
            Assert.Null(await toFastSocket.NextAsync(TimeSpan.FromMilliseconds(500)));
            Assert.Null(await toInsideSocket.NextAsync(TimeSpan.FromMilliseconds(500)));

            // A filter message changes what it keeps, and is answered.
            byte[] change = Encoding.UTF8.GetBytes("""{"filter":{"where":"speed < 10"}}""");
            await fast.SendAsync(change, WebSocketMessageType.Text, true, CancellationToken.None);
            JsonElement? answer = await toFastSocket.NextAsync(TimeSpan.FromSeconds(5));
            Assert.True(answer?.TryGetProperty("filter", out _) == true, $"The filter message was answered {answer}.");
            Assert.Equal(JsonValueKind.Null, answer!.Value.GetProperty("error").ValueKind);

            await BroadcastAsync(root, token, id, """
                { "geometry": { "x": 29.0, "y": 41.0 }, "attributes": { "track_id": "slow-again", "speed": 3 } }
                """);
            Assert.Equal("slow-again", (await toFastSocket.NextAsync(TimeSpan.FromSeconds(5)))?.GetProperty("attributes").GetProperty("track_id").GetString());
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    [Fact]
    public async Task A_stream_keeps_each_tracks_latest_observation_in_a_hosted_layer()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential.");
        string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";

        string layer = "zz_stream_latest_" + Guid.NewGuid().ToString("N")[..8];
        (HttpStatusCode defined, string design) = await RequestAsync(HttpMethod.Post, $"{root}/admin/hosted/define", token!,
            JsonSerializer.Serialize(new
            {
                name = layer,
                geometryType = "Point",
                srid = 4326,
                fields = new object[] { new { name = "track_id", type = "text", nullable = true }, new { name = "speed", type = "double", nullable = true } },
            }));
        Assert.True(defined == HttpStatusCode.Created, $"Defining a layer answered {(int)defined}: {design}");
        string feature = JsonDocument.Parse(design).RootElement.GetProperty("services").GetProperty("feature").GetString()!;
        string[] parts = feature.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string service = parts[2] + "/" + parts[3];
        string? id = null;

        try
        {
            (HttpStatusCode made, string answer) = await RequestAsync(HttpMethod.Post, $"{root}/content/streams", token!,
                JsonSerializer.Serialize(new
                {
                    title = "Latest " + layer,
                    geometryType = "esriGeometryPoint",
                    wkid = 4326,
                    trackIdField = "track_id",
                    fields = new object[]
                    {
                        new { name = "track_id", type = "esriFieldTypeString", nullable = false },
                        new { name = "speed", type = "esriFieldTypeDouble", nullable = true },
                    },
                    latest = new { service, layer = 0 },
                }));
            Assert.True(made == HttpStatusCode.Created, $"making the stream answered {(int)made}: {answer}");
            id = JsonDocument.Parse(answer).RootElement.GetProperty("id").GetString()!;

            JsonElement root0 = await GetJsonAsync($"/rest/services/hosted/{id}/StreamServer?f=json");
            Assert.EndsWith($"/rest/services/{service}/FeatureServer/0",
                root0.GetProperty("keepLatestArchive").GetProperty("featuresUrl").GetString(), StringComparison.Ordinal);

            (HttpStatusCode status, JsonElement body) = await BroadcastAsync(root, token!, id, """
                [ { "geometry": { "x": 29.0, "y": 41.0 }, "attributes": { "track_id": "bus-1", "speed": 10 } },
                  { "geometry": { "x": 29.5, "y": 41.5 }, "attributes": { "track_id": "bus-1", "speed": 20 } },
                  { "geometry": { "x": 31.0, "y": 43.0 }, "attributes": { "track_id": "bus-2", "speed": 3 } } ]
                """);
            Assert.True(status == HttpStatusCode.OK, $"broadcast answered {(int)status}: {body}");
            (status, body) = await BroadcastAsync(root, token!, id, """
                { "geometry": { "x": 29.9, "y": 41.9 }, "attributes": { "track_id": "bus-1", "speed": 33 } }
                """);
            Assert.True(status == HttpStatusCode.OK, $"broadcast answered {(int)status}: {body}");

            // The write follows the POST's answer rather than holding it, so it is waited for.
            Dictionary<string, double> speeds = [];
            for (int attempt = 0; attempt < 20; attempt++)
            {
                JsonElement rows = await GetJsonAsync($"{feature}/query?where=1%3D1&outFields=track_id,speed");
                speeds = [];
                foreach (JsonElement row in rows.GetProperty("features").EnumerateArray())
                {
                    JsonElement attributes = row.GetProperty("attributes");
                    speeds[attributes.GetProperty("track_id").GetString()!] = attributes.GetProperty("speed").GetDouble();
                }

                if (speeds.GetValueOrDefault("bus-1") == 33)
                {
                    break;
                }

                await Task.Delay(250);
            }

            Assert.Equal(2, speeds.Count);
            Assert.Equal(33, speeds["bus-1"]);
            Assert.Equal(3, speeds["bus-2"]);
        }
        finally
        {
            if (id is not null)
            {
                await DeleteAsync(root, token!, user, id);
            }

            await RequestAsync(HttpMethod.Delete, $"{root}/admin/featureservices/{parts[3]}?folder={parts[2]}&drop=true", token!, json: null);
        }
    }

    /// <summary>
    /// A browser on the server's own origin reuses the page's HTTP/2 connection for the socket, so the handshake is an
    /// extended CONNECT. Studio's live-feed page was answered 405 until it was mapped (2026-12-08).
    /// </summary>
    [Fact]
    public async Task A_subscriber_over_HTTP2_is_served_as_one_over_HTTP1()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            using ClientWebSocket socket = await SubscribeAsync(root, id, token, http2: true);
            Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
            Listener heard = new(socket);
            await Task.Delay(300);
            (HttpStatusCode status, JsonElement body) = await BroadcastAsync(root, token, id, """
                { "geometry": { "x": 29.0, "y": 41.0 }, "attributes": { "track_id": "over-h2", "speed": 1 } }
                """);
            Assert.True(status == HttpStatusCode.OK, $"broadcast answered {(int)status}: {body}");
            Assert.Equal("over-h2", (await heard.NextAsync(TimeSpan.FromSeconds(5)))?.GetProperty("attributes").GetProperty("track_id").GetString());
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    /// <summary>The close a socket ends with, read to the end; null when it was not closed within the time.</summary>
    private static async Task<WebSocketCloseStatus?> ClosedWithAsync(ClientWebSocket socket, TimeSpan within)
    {
        using CancellationTokenSource limit = new(within);
        byte[] buffer = new byte[4096];
        try
        {
            while (true)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, limit.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    return received.CloseStatus;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// A private stream opened with no token is refused with Esri's 4401, as a close frame the client reads — over HTTP/2
    /// too, where returning right after the frame let the stream be reset first and a browser saw 1006 (2026-12-08).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_private_stream_subscribed_to_without_a_token_closes_with_4401(bool http2)
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            using ClientWebSocket socket = await SubscribeAsync(root, id, null, http2: http2);
            Assert.Equal((WebSocketCloseStatus)4401, await ClosedWithAsync(socket, TimeSpan.FromSeconds(10)));
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    /// <summary>
    /// Deleting a stream closes its subscribers with 1001 within a recheck, as Esri's close-code table says. The close is the server's while the client
    /// is reading; cancelling the read instead aborted the socket and the client saw 1006 (2026-12-08).
    /// </summary>
    [Fact]
    public async Task A_deleted_stream_closes_its_subscribers_with_1001()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        using ClientWebSocket socket = await SubscribeAsync(root, id, token, http2: true);
        await DeleteAsync(root, token, user, id);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await ClosedWithAsync(socket, TimeSpan.FromSeconds(45)));
    }

    /// <summary>
    /// D-519: a stream's definition is not a file to replace — not through Studio's document door, not through the
    /// portal's item update — and the stream still answers as itself afterwards.
    /// </summary>
    [Fact]
    public async Task A_streams_file_is_not_replaced_through_either_door()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            using (MultipartFormDataContent form = new())
            {
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("%PDF-1.4 not a stream")), "file", "replaced.pdf");
                using HttpRequestMessage request = new(HttpMethod.Put, $"{root}/content/documents/{id}/data") { Content = form };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage response = await Http.SendAsync(request);
                string body = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"Studio's replace answered {(int)response.StatusCode}: {body}");
            }

            using (MultipartFormDataContent form = new())
            {
                form.Add(new StringContent("json"), "f");
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("{\"not\":\"a stream\"}")), "file", "replaced.json");
                using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{user}/items/{id}/update") { Content = form };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage response = await Http.SendAsync(request);
                string body = await response.Content.ReadAsStringAsync();
                Assert.Contains("not a file to replace", body, StringComparison.Ordinal);
            }

            JsonElement service = await GetJsonAsync($"/rest/services/hosted/{id}/StreamServer?f=json");
            Assert.Equal("track_id", service.GetProperty("timeInfo").GetProperty("trackIdField").GetString());
            JsonElement item = await GetJsonAsync($"/sharing/rest/content/items/{id}?f=json");
            Assert.Equal("Stream Service", item.GetProperty("type").GetString());
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    [Fact]
    public async Task The_services_directory_lists_a_stream_to_whoever_may_read_it()
    {
        // D-516: a stream is a document, and the hosted folder listed only the catalogue's services. It is listed now as
        // ArcGIS's directory names a service in a folder — {name: "hosted/<id>", type: "StreamServer"} — by its item's own
        // sharing: to its owner while private, to the anonymous caller once shared with everyone.
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);

        try
        {
            static bool Lists(JsonElement listing, string id) => listing.TryGetProperty("services", out JsonElement services)
                && services.EnumerateArray().Any(s => s.GetProperty("name").GetString() == $"hosted/{id}"
                    && s.GetProperty("type").GetString() == "StreamServer");

            Assert.True(Lists(await GetJsonAsync("/rest/services/hosted"), id), "The owner's hosted folder does not list the stream.");

            (_, string stranger) = await AnonymousAsync("/rest/services/hosted");
            Assert.False(Lists(JsonDocument.Parse(stranger).RootElement, id), "A private stream was listed to an anonymous caller.");

            using (HttpRequestMessage page = new(HttpMethod.Get, $"{root}/rest/services/hosted?f=html"))
            {
                page.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage html = await Http.SendAsync(page);
                Assert.Contains($"/rest/services/hosted/{id}/StreamServer", await html.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            using (HttpRequestMessage share = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{user}/items/{id}/share")
            {
                Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("everyone", "true"), new KeyValuePair<string, string>("f", "json")]),
            })
            {
                share.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage shared = await Http.SendAsync(share);
                Assert.True(shared.IsSuccessStatusCode, $"sharing the stream answered {(int)shared.StatusCode}");
            }

            (_, stranger) = await AnonymousAsync("/rest/services/hosted");
            Assert.True(Lists(JsonDocument.Parse(stranger).RootElement, id), "A stream shared with everyone is not listed to an anonymous caller.");
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    [Fact]
    public async Task Nobody_without_a_token_feeds_a_stream()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/rest/services/hosted/{id}/StreamServer/broadcast")
            {
                Content = new StringContent("""{ "geometry": { "x": 29, "y": 41 }, "attributes": { "track_id": "x" } }""", Encoding.UTF8, "application/json"),
            };
            using HttpResponseMessage response = await Http.SendAsync(request);
            Assert.False(response.IsSuccessStatusCode, $"An anonymous POST to a private stream answered {(int)response.StatusCode}.");

            // And the private stream's document is not shown to an anonymous caller either.
            (HttpStatusCode status, string body) = await AnonymousAsync($"/rest/services/hosted/{id}/StreamServer");
            Assert.True(status != HttpStatusCode.OK || body.Contains("\"error\"", StringComparison.Ordinal),
                $"An anonymous caller read a private stream: {(int)status}");
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> RulesAsync(HttpMethod method, string root, string? token, string path, object? body = null)
    {
        using HttpRequestMessage request = new(method, root + path);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>
    /// ADR-381: a stream computes, leaves out and raises alerts on what is POSTed to it, tells only its owner how, and keeps a
    /// secret it was given to itself.
    /// </summary>
    [Fact]
    public async Task What_is_posted_is_processed_by_the_streams_rules()
    {
        await RequireServerAsync();
        (string root, string token, string id, string user) = await MakeStreamAsync(Http);
        string rules = $"/content/streams/{id}/rules";

        try
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await RulesAsync(HttpMethod.Get, root, null, rules)).Status);
            (HttpStatusCode none, JsonElement empty) = await RulesAsync(HttpMethod.Get, root, token, rules);
            Assert.Equal((HttpStatusCode.OK, 0), (none, empty.GetProperty("version").GetInt32()));

            (HttpStatusCode refused, JsonElement why) = await RulesAsync(HttpMethod.Put, root, token, rules, new { rules = new { keep = "nosuch > 1" } });
            Assert.Equal(HttpStatusCode.BadRequest, refused);
            Assert.Contains("nosuch", why.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            (HttpStatusCode saved, JsonElement answer) = await RulesAsync(HttpMethod.Put, root, token, rules, new
            {
                rules = new
                {
                    keep = "speed >= 0",
                    calculate = new[] { new { field = "mph", expression = "round(speed * 0.621371, 1)" } },
                    alerts = new[] { new { name = "Fast", when = "match", where = "mph > 60" } },
                },
                webhookSecret = "conformance-secret",
                version = 0,
            });
            Assert.True(saved == HttpStatusCode.OK, answer.ToString());
            Assert.DoesNotContain("conformance-secret", answer.ToString(), StringComparison.Ordinal);
            Assert.Contains(answer.GetProperty("definition").GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == "mph");
            Assert.Equal(HttpStatusCode.Conflict, (await RulesAsync(HttpMethod.Put, root, token, rules, new { rules = new { }, version = 0 })).Status);

            using ClientWebSocket socket = await SubscribeAsync(root, id, token);
            Listener listener = new(socket);
            (HttpStatusCode sent, JsonElement taken) = await BroadcastAsync(root, token, id, """
                [{"geometry":{"x":29,"y":41},"attributes":{"track_id":"a","speed":-1}},
                 {"geometry":{"x":29,"y":41},"attributes":{"track_id":"b","speed":100}}]
                """);
            Assert.Equal((HttpStatusCode.OK, 2, 1), (sent, taken.GetProperty("received").GetInt32(), taken.GetProperty("dropped").GetInt32()));
            JsonElement? heard = await listener.NextAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(62.1, heard!.Value.GetProperty("attributes").GetProperty("mph").GetDouble());

            JsonElement alert = Assert.Single((await RulesAsync(HttpMethod.Get, root, token, $"/content/streams/{id}/alerts")).Body.GetProperty("alerts").EnumerateArray().ToList());
            Assert.Equal(("Fast", "b"), (alert.GetProperty("name").GetString(), alert.GetProperty("track").GetString()));
            Assert.Equal(HttpStatusCode.NoContent, (await RulesAsync(HttpMethod.Delete, root, token, rules)).Status);
        }
        finally
        {
            await DeleteAsync(root, token, user, id);
        }
    }
}
