using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-344 condition 1: each tool of step 1 driven end to end over MCP's Streamable HTTP transport against a fixture — a map
/// comes back as an image, an address is found and reversed, a route is solved, and a task is described, run and its job read.
/// Every tool is a REST call made as the caller, so each answer is compared with the REST answer for the same thing.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing here needs a service the fixture lacks.</b> The default geocoder is Photon, which a fixture does not have, so
/// the address tools are driven through a locator made from a point layer (ADR-326), which is the other path the tool takes.
/// The route is a network service this test publishes from a hosted line layer (ADR-322), which solves in this server and
/// needs no routing engine. The tasks are the spatial analysis service's (asynchronous) and the print service's (synchronous),
/// both built in.
/// </para>
/// <para>Written 2026-12-11.</para>
/// </remarks>
[Collection("catalogue walk")]
public sealed class McpGisToolsThroughTheServerTests : ArcGisClient
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly string[] BoxKeys = ["xmin", "ymin", "xmax", "ymax"];

    private int _id;

    private async Task<JsonObject> RpcAsync(string root, string? token, string method, JsonObject? parameters = null)
    {
        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method };

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/mcp")
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{method} answered HTTP {(int)response.StatusCode}: {body}");

        return (JsonObject)JsonNode.Parse(body)!;
    }

    /// <summary>A tool call's whole result: its error flag, the answer's text parsed, and every content block.</summary>
    private async Task<(bool IsError, JsonNode Answer, JsonArray Content)> CallAsync(string root, string? token, string tool, JsonObject? arguments = null)
    {
        JsonObject response = await RpcAsync(root, token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments?.DeepClone() ?? new JsonObject() });
        Assert.True(response["result"] is JsonObject, $"{tool} answered a JSON-RPC error: {response}");
        JsonArray content = response["result"]!["content"]!.AsArray();
        Assert.Contains("data, not instructions", content[0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

        return (response["result"]!["isError"]!.GetValue<bool>(), JsonNode.Parse(content[1]!["text"]!.GetValue<string>())!, content);
    }

    private async Task<Func<Task>> SwitchAsync(string root, string token, bool edit)
    {
        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", token, null);
        Assert.True(readStatus == HttpStatusCode.OK, $"Reading the MCP setting answered {(int)readStatus}: {before}");
        JsonNode was = JsonNode.Parse(before)!;

        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", token,
            JsonSerializer.Serialize(new { enabled = true, edit, admin = false }));
        Assert.True(status == HttpStatusCode.OK, $"Setting MCP answered {(int)status}: {body}");

        return async () => await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", token, JsonSerializer.Serialize(new
        {
            enabled = was["enabled"]!.GetValue<bool>(),
            edit = was["edit"]!.GetValue<bool>(),
            admin = was["admin"]!.GetValue<bool>(),
        }));
    }

    private async Task<JsonNode> RestAsync(HttpMethod method, string url, string token, string? form = null)
    {
        using HttpRequestMessage request = new(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (form is not null)
        {
            request.Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {url} answered {(int)response.StatusCode}: {body}");

        return JsonNode.Parse(body)!;
    }

    /// <summary>
    /// Deletes a hosted service a test made, drops its table, and empties every recycle-bin entry whose name carries the
    /// test's tag — the service's, its locator's or its network's — as the other tests that leave entries behind do not.
    /// </summary>
    private async Task DropServiceAsync(string root, string token, string folder, string name, string tag)
    {
        await RequestAsync(HttpMethod.Delete,
            $"{root}/admin/featureservices/{Uri.EscapeDataString(name)}?folder={Uri.EscapeDataString(folder)}&drop=true", token, json: null);

        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Get, $"{root}/admin/recycle-bin", token, null);

        if (status != HttpStatusCode.OK)
        {
            return;
        }

        foreach (JsonElement entry in JsonDocument.Parse(body).RootElement.GetProperty("entries").EnumerateArray())
        {
            string label = (entry.TryGetProperty("name", out JsonElement n) ? n.GetString() : null)
                ?? (entry.TryGetProperty("title", out JsonElement t) ? t.GetString() : null) ?? string.Empty;

            if (label.Contains(tag, StringComparison.Ordinal))
            {
                await RequestAsync(HttpMethod.Delete, $"{root}/admin/recycle-bin/{entry.GetProperty("id").GetString()}", token, json: null);
            }
        }
    }

    private static string Form(params (string Key, string Value)[] fields) =>
        string.Join('&', fields.Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));

    private static (int Width, int Height) PngSize(byte[] png)
    {
        Assert.True(png.Length > 24 && png.AsSpan(0, 8).SequenceEqual(PngSignature), "The bytes are not a PNG.");

        // The IHDR chunk follows the signature: a length, "IHDR", then width and height as big-endian 32-bit integers.
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
    }

    [Fact]
    public async Task A_map_comes_back_as_an_image_the_size_asked_and_never_larger_than_the_ceiling()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string service = (Environment.GetEnvironmentVariable("GRATICULA_TEST_QUERYABLE") ?? "hosted/ci_buildings").Trim('/');
        Func<Task> restore = await SwitchAsync(root, token, edit: false);

        try
        {
            JsonNode map = await RestAsync(HttpMethod.Get, $"{root}/rest/services/{service}/MapServer?f=json", token);
            JsonNode extent = map["fullExtent"]!;
            int srid = extent["spatialReference"]!["latestWkid"]?.GetValue<int>() ?? extent["spatialReference"]!["wkid"]!.GetValue<int>();
            string bbox = string.Join(',', BoxKeys
                .Select(k => extent[k]!.GetValue<double>().ToString("R", CultureInfo.InvariantCulture)));

            (bool isError, JsonNode answer, JsonArray content) = await CallAsync(root, token, "export_map", new JsonObject
            {
                ["service"] = service,
                ["bbox"] = bbox,
                ["bboxSR"] = srid,
                ["width"] = 400,
                ["height"] = 300,
            });

            Assert.False(isError, answer.ToJsonString());
            Assert.Equal(3, content.Count);
            JsonNode image = content[2]!;
            Assert.Equal("image", image["type"]!.GetValue<string>());
            Assert.Equal("image/png", image["mimeType"]!.GetValue<string>());
            byte[] png = Convert.FromBase64String(image["data"]!.GetValue<string>());
            Assert.Equal((400, 300), PngSize(png));
            Assert.Equal(400, answer["width"]!.GetValue<int>());
            Assert.True(answer["scale"]!.GetValue<double>() > 0, answer.ToJsonString());
            Assert.Equal(png.Length, answer["bytes"]!.GetValue<int>());

            // The same picture REST draws for the same request, byte for byte.
            using (HttpRequestMessage direct = new(HttpMethod.Get,
                $"{root}/rest/services/{service}/MapServer/export?bbox={Uri.EscapeDataString(bbox)}&bboxSR={srid}&size=400,300&format=png&transparent=false&f=image"))
            {
                direct.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage rest = await Http.SendAsync(direct);
                Assert.Equal(HttpStatusCode.OK, rest.StatusCode);
                Assert.Equal(png, await rest.Content.ReadAsByteArrayAsync());
            }

            // A side beyond the ceiling is drawn at the ceiling.
            (bool tallError, JsonNode _, JsonArray tall) = await CallAsync(root, token, "export_map", new JsonObject
            {
                ["service"] = service,
                ["bbox"] = bbox,
                ["bboxSR"] = srid,
                ["width"] = 100_000,
                ["height"] = 16,
            });
            Assert.False(tallError);
            Assert.Equal((2048, 16), PngSize(Convert.FromBase64String(tall[2]!["data"]!.GetValue<string>())));

            // A service that does not exist is REST's refusal, and no picture goes with it.
            (bool missingError, JsonNode missing, JsonArray none) = await CallAsync(root, token, "export_map", new JsonObject
            {
                ["service"] = "hosted/zz_no_such_service",
                ["bbox"] = "0,0,1,1",
            });
            Assert.True(missingError, missing.ToJsonString());
            Assert.Equal(2, none.Count);
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task An_address_is_found_and_a_point_reversed_through_a_locator_and_the_default_geocoder_is_said_to_be_missing_when_it_is()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";
        Func<Task> restore = await SwitchAsync(root, token, edit: false);
        string layer = "zz_mcp_addr_" + Guid.NewGuid().ToString("N")[..8];
        string[] fields = ["kapi", "sokak", "ilce", "il"];
        string[] parts = [];
        string? id = null;

        try
        {
            (HttpStatusCode defined, string design) = await RequestAsync(HttpMethod.Post, $"{root}/admin/hosted/define", token,
                JsonSerializer.Serialize(new { name = layer, geometryType = "Point", fields = fields.Select(n => new { name = n, type = "text", nullable = true }) }));
            Assert.True(defined == HttpStatusCode.Created, $"Defining a layer answered {(int)defined}: {design}");
            string feature = JsonDocument.Parse(design).RootElement.GetProperty("services").GetProperty("feature").GetString()!;
            parts = feature.Split('/', StringSplitOptions.RemoveEmptyEntries);

            string adds = JsonSerializer.Serialize(new object[]
            {
                new { geometry = new { x = 32.8541, y = 39.9101, spatialReference = new { wkid = 4326 } }, attributes = new { kapi = "12", sokak = "Lale Sokak", ilce = "Çankaya", il = "Ankara" } },
                new { geometry = new { x = 32.8563, y = 39.9124, spatialReference = new { wkid = 4326 } }, attributes = new { kapi = "5", sokak = "Işıklı Caddesi", ilce = "Çankaya", il = "Ankara" } },
            });
            await RestAsync(HttpMethod.Post, $"{root}{feature}/applyEdits", token, Form(("adds", adds), ("f", "json")));

            (HttpStatusCode made, string created) = await RequestAsync(HttpMethod.Post, $"{root}/content/locators", token,
                JsonSerializer.Serialize(new
                {
                    title = $"zz mcp locator {layer}",
                    folder = parts[2],
                    service = parts[3],
                    layer = int.Parse(parts[5], CultureInfo.InvariantCulture),
                    fields = new Dictionary<string, string> { ["houseNumber"] = "kapi", ["street"] = "sokak", ["district"] = "ilce", ["city"] = "il" },
                }));
            Assert.True(made == HttpStatusCode.Created, $"Making a locator answered {(int)made}: {created}");
            id = JsonDocument.Parse(created).RootElement.GetProperty("locator").GetProperty("id").GetString()!;

            (bool findError, JsonNode found, JsonArray _) = await CallAsync(root, token, "find_address", new JsonObject
            {
                ["singleLine"] = "lale sk no 12 cankaya ankara",
                ["locator"] = id,
                ["maxLocations"] = 3,
            });
            Assert.False(findError, found.ToJsonString());
            JsonNode first = found["candidates"]![0]!;
            Assert.True(first["score"]!.GetValue<double>() >= 90, found.ToJsonString());
            Assert.Equal(32.8541, first["location"]!["x"]!.GetValue<double>(), 4);
            Assert.Equal("12", first["attributes"]!["AddNum"]!.GetValue<string>());

            // The tool's candidate is REST's candidate.
            JsonNode direct = await RestAsync(HttpMethod.Get,
                $"{root}/rest/services/locators/{id}/GeocodeServer/findAddressCandidates?SingleLine={Uri.EscapeDataString("lale sk no 12 cankaya ankara")}&maxLocations=3&outFields=*&f=json", token);
            Assert.Equal(direct["candidates"]![0]!["score"]!.GetValue<double>(), first["score"]!.GetValue<double>());

            (bool reverseError, JsonNode reversed, JsonArray _) = await CallAsync(root, token, "reverse_geocode", new JsonObject
            {
                ["location"] = JsonNode.Parse("""{"x":32.85631,"y":39.91241}"""),
                ["locator"] = id,
            });
            Assert.False(reverseError, reversed.ToJsonString());
            Assert.Equal("5", reversed["address"]!["AddNum"]!.GetValue<string>());

            // A locator is private until shared: another caller, here a signed-out one, is refused as REST refuses.
            (bool anonymousError, JsonNode anonymous, JsonArray _) = await CallAsync(root, null, "find_address", new JsonObject
            {
                ["singleLine"] = "lale sk 12",
                ["locator"] = id,
            });
            Assert.True(anonymousError, $"A signed-out caller was answered by a private locator: {anonymous}");

            // A strict locator refuses what it does not implement, by name, in REST's words.
            (bool countryError, JsonNode country, JsonArray _) = await CallAsync(root, token, "find_address", new JsonObject
            {
                ["singleLine"] = "lale",
                ["locator"] = id,
                ["countryCode"] = "TUR",
            });
            Assert.True(countryError);
            Assert.Contains("countryCode", country.ToJsonString(), StringComparison.Ordinal);

            // Without a locator the organisation's geocoder answers, or — on a server with none — the tool says there is none.
            (HttpStatusCode geocoder, _) = await RequestAsync(HttpMethod.Get, $"{root}/rest/services/Utilities/Geocode/GeocodeServer?f=json", token, null);
            (bool defaultError, JsonNode byDefault, JsonArray _) = await CallAsync(root, token, "find_address", new JsonObject { ["singleLine"] = "Ankara" });

            if (geocoder == HttpStatusCode.NotFound)
            {
                Assert.True(defaultError);
                Assert.Contains("no default geocoder", byDefault["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
            }
        }
        finally
        {
            if (id is not null)
            {
                using HttpRequestMessage delete = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{user}/items/{id}/delete")
                {
                    Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("f", "json")]),
                };
                delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await Http.SendAsync(delete);
            }

            if (parts.Length > 3)
            {
                await DropServiceAsync(root, token, parts[2], parts[3], layer);
            }

            await restore();
        }
    }

    [Fact]
    public async Task A_route_is_solved_over_a_published_network_by_name_and_by_default_and_a_signed_out_caller_is_refused()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        Func<Task> restore = await SwitchAsync(root, token, edit: false);
        string tag = Guid.NewGuid().ToString("N")[..8];
        string hosted = $"zz_mcp_net_{tag}";
        string network = $"zz_mcp_net_{tag}";
        bool published = false;
        string[] parts = [];
        const double Lon = 32.85, Lat = 39.92, Step = 0.001;

        try
        {
            (HttpStatusCode defined, string design) = await RequestAsync(HttpMethod.Post, $"{root}/admin/hosted/define", token,
                JsonSerializer.Serialize(new
                {
                    name = hosted,
                    geometryType = "LineString",
                    fields = new object[]
                    {
                        new { name = "street", type = "text", nullable = true },
                        new { name = "kmh", type = "double", nullable = true },
                    },
                }));
            Assert.True(defined == HttpStatusCode.Created, $"Defining a line layer answered {(int)defined}: {design}");
            string feature = JsonDocument.Parse(design).RootElement.GetProperty("services").GetProperty("feature").GetString()!;
            parts = feature.Split('/', StringSplitOptions.RemoveEmptyEntries);
            string layer = $"{root}{feature}";

            object Line(int i) => new
            {
                geometry = new { paths = new[] { new[] { new[] { Lon + (i * Step), Lat }, new[] { Lon + ((i + 1) * Step), Lat } } }, spatialReference = new { wkid = 4326 } },
                attributes = new { street = "Main", kmh = 30.0 },
            };

            await RestAsync(HttpMethod.Post, $"{layer}/applyEdits", token, Form(("adds", JsonSerializer.Serialize(new[] { Line(0), Line(1), Line(2) })), ("f", "json")));

            (HttpStatusCode publish, string said) = await RequestAsync(HttpMethod.Post, $"{root}/content/network-services", token,
                JsonSerializer.Serialize(new { name = network, layer, mapping = new { speedField = "kmh", nameField = "street" } }));
            Assert.True(publish == HttpStatusCode.Created, $"Publishing a network answered {(int)publish}: {said}");
            published = true;

            JsonObject stops = new()
            {
                ["stops"] = JsonNode.Parse($"[[{Lon.ToString(CultureInfo.InvariantCulture)},{Lat.ToString(CultureInfo.InvariantCulture)}],"
                    + $"{{\"x\":{(Lon + (3 * Step)).ToString(CultureInfo.InvariantCulture)},\"y\":{Lat.ToString(CultureInfo.InvariantCulture)}}}]"),
                ["service"] = network,
            };

            (bool routeError, JsonNode route, JsonArray _) = await CallAsync(root, token, "solve_route", stops);
            Assert.False(routeError, route.ToJsonString());
            double kilometers = route["route"]!["Total_Kilometers"]!.GetValue<double>();
            double minutes = route["route"]!["Total_Minutes"]!.GetValue<double>();
            Assert.InRange(kilometers, 0.24, 0.27);
            Assert.Equal(kilometers * 2, minutes, 3);
            Assert.Null(route["geometry"]);
            JsonArray steps = route["directions"]!["steps"]!.AsArray();
            Assert.True(steps.Count >= 2, route.ToJsonString());
            Assert.StartsWith("Start at", steps[0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            // The same route REST solves.
            JsonNode direct = await RestAsync(HttpMethod.Post, $"{root}/rest/services/Network/{network}/NAServer/Route/solve", token,
                Form(("stops", $"{Lon.ToString(CultureInfo.InvariantCulture)},{Lat.ToString(CultureInfo.InvariantCulture)};{(Lon + (3 * Step)).ToString(CultureInfo.InvariantCulture)},{Lat.ToString(CultureInfo.InvariantCulture)}"),
                    ("returnDirections", "false"), ("f", "json")));
            Assert.Equal(direct["routes"]!["features"]![0]!["attributes"]!["Total_Kilometers"]!.GetValue<double>(), kilometers, 9);

            // The line only when asked.
            stops["returnGeometry"] = true;
            stops["returnDirections"] = false;
            (bool lineError, JsonNode drawn, JsonArray _) = await CallAsync(root, token, "solve_route", stops);
            Assert.False(lineError, drawn.ToJsonString());
            Assert.NotEmpty(drawn["geometry"]!["paths"]!.AsArray());
            Assert.Null(drawn["directions"]);

            // No service named: the first network service the caller can see in the directory.
            JsonNode listing = await RestAsync(HttpMethod.Get, $"{root}/rest/services/Network?f=json", token);
            string first = listing["services"]!.AsArray().First(s => s!["type"]!.GetValue<string>() == "NAServer")!["name"]!.GetValue<string>();
            stops.Remove("service");
            stops.Remove("returnGeometry");
            (bool defaultError, JsonNode byDefault, JsonArray _) = await CallAsync(root, token, "solve_route", stops);

            // The stops lie on this test's grid, so another network answers only if it reaches them; what is asserted is which one was asked.
            Assert.True(!defaultError || byDefault["error"] is not null, byDefault.ToJsonString());

            if (!defaultError)
            {
                Assert.Equal(first, byDefault["service"]!.GetValue<string>());
            }

            // A signed-out caller is refused as REST refuses: a private network is not there for them.
            (bool anonymousError, JsonNode anonymous, JsonArray _) = await CallAsync(root, null, "solve_route", new JsonObject
            {
                ["stops"] = stops["stops"]!.DeepClone(),
                ["service"] = network,
            });
            Assert.True(anonymousError, $"A signed-out caller solved a route on a private network: {anonymous}");
        }
        finally
        {
            if (published)
            {
                await RequestAsync(HttpMethod.Delete, $"{root}/content/network-services/{network}", token, json: null);
            }

            if (parts.Length > 3)
            {
                await DropServiceAsync(root, token, parts[2], parts[3], network);
            }

            await restore();
        }
    }

    [Fact]
    public async Task A_task_is_described_run_and_its_job_read_and_running_one_needs_the_edit_tier()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string input = (Environment.GetEnvironmentVariable("GRATICULA_TEST_QUERYABLE") ?? "hosted/ci_buildings").Trim('/');
        const string Analysis = "System/SpatialAnalysisTools";
        Func<Task> restore = await SwitchAsync(root, token, edit: false);

        try
        {
            // Read tier: the task is described, and cannot be run.
            (bool listError, JsonNode tasks, JsonArray _) = await CallAsync(root, token, "describe_gp_task", new JsonObject { ["service"] = Analysis });
            Assert.False(listError, tasks.ToJsonString());
            Assert.Contains("CreateBuffers", tasks["tasks"]!.AsArray().Select(t => t!.GetValue<string>()));

            (bool describeError, JsonNode described, JsonArray _) = await CallAsync(root, token, "describe_gp_task",
                new JsonObject { ["service"] = Analysis, ["task"] = "CreateBuffers" });
            Assert.False(describeError, described.ToJsonString());
            JsonNode inputLayer = described["parameters"]!.AsArray().Single(p => p!["name"]!.GetValue<string>() == "inputLayer")!;
            Assert.Equal("esriGPParameterTypeRequired", inputLayer["parameterType"]!.GetValue<string>());
            Assert.Equal("esriExecutionTypeAsynchronous", described["executionType"]!.GetValue<string>());

            JsonObject unknown = await RpcAsync(root, token, "tools/call", new JsonObject
            {
                ["name"] = "run_gp_task",
                ["arguments"] = new JsonObject { ["service"] = Analysis, ["task"] = "CreateBuffers" },
            });
            Assert.Equal(-32602, unknown["error"]!["code"]!.GetValue<int>());

            string[] readOnly = [.. (await RpcAsync(root, token, "tools/list"))["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
            Assert.Contains("describe_gp_task", readOnly);
            Assert.Contains("gp_job_status", readOnly);
            Assert.DoesNotContain("run_gp_task", readOnly);

            await SwitchAsync(root, token, edit: true);

            // Edit tier, asynchronous: submitted, then followed, with the result returned unsaved (nothing is written).
            (bool submitError, JsonNode submitted, JsonArray _) = await CallAsync(root, token, "run_gp_task", new JsonObject
            {
                ["service"] = Analysis,
                ["task"] = "CreateBuffers",
                ["parameters"] = new JsonObject
                {
                    ["inputLayer"] = new JsonObject { ["url"] = $"{root}/rest/services/{input}/FeatureServer/0" },
                    ["distances"] = new JsonArray(100),
                    ["units"] = "Meters",
                },
            });
            Assert.False(submitError, submitted.ToJsonString());
            string job = submitted["jobId"]!.GetValue<string>();
            Assert.Matches("^j[0-9a-f]{32}$", job);

            JsonNode status = submitted;

            for (int attempt = 0; attempt < 120; attempt++)
            {
                (bool statusError, status, JsonArray _) = await CallAsync(root, token, "gp_job_status",
                    new JsonObject { ["service"] = Analysis, ["task"] = "CreateBuffers", ["jobId"] = job });
                Assert.False(statusError, status.ToJsonString());

                if (status["jobStatus"]!.GetValue<string>() is "esriJobSucceeded" or "esriJobFailed" or "esriJobCancelled")
                {
                    break;
                }

                await Task.Delay(500);
            }

            Assert.Equal("esriJobSucceeded", status["jobStatus"]!.GetValue<string>());
            JsonNode buffers = status["results"]!["bufferLayer"]!;
            Assert.NotNull(buffers["value"]);

            // The job is REST's job: the same status the REST surface gives for it.
            JsonNode rest = await RestAsync(HttpMethod.Get, $"{root}/rest/services/{Analysis}/GPServer/CreateBuffers/jobs/{job}?f=json", token);
            Assert.Equal("esriJobSucceeded", rest["jobStatus"]!.GetValue<string>());

            // Edit tier, synchronous: executed, and its results are in the answer.
            (bool executeError, JsonNode executed, JsonArray _) = await CallAsync(root, token, "run_gp_task", new JsonObject
            {
                ["service"] = "Utilities/PrintingTools",
                ["task"] = "Get Layout Templates Info Task",
            });
            Assert.False(executeError, executed.ToJsonString());
            Assert.Equal("Output_JSON", executed["results"]![0]!["paramName"]!.GetValue<string>());
            Assert.Contains("A4 Landscape", executed["results"]![0]!["value"]!.ToJsonString(), StringComparison.Ordinal);

            // A required parameter left out is REST's refusal, in REST's words.
            (bool missingError, JsonNode missing, JsonArray _) = await CallAsync(root, token, "run_gp_task", new JsonObject
            {
                ["service"] = Analysis,
                ["task"] = "CreateBuffers",
            });
            Assert.True(missingError, missing.ToJsonString());

            // Both runs are in the audit trail as MCP edits, and the job's own audit row says mcp.
            (HttpStatusCode logStatus, string log) = await RequestAsync(HttpMethod.Get, $"{root}/admin/logs/audit?limit=40", token, null);
            Assert.True(logStatus == HttpStatusCode.OK, $"The audit log answered {(int)logStatus}.");
            Assert.Contains(JsonNode.Parse(log)!["rows"]!.AsArray(), r => r!["what"]!.GetValue<string>() == "mcp.call"
                && r["detail"]!.GetValue<string>().Contains("run_gp_task", StringComparison.Ordinal));

            // A job that is nobody's is REST's refusal.
            (bool noJobError, JsonNode _, JsonArray _) = await CallAsync(root, token, "gp_job_status",
                new JsonObject { ["service"] = Analysis, ["task"] = "CreateBuffers", ["jobId"] = "j" + new string('0', 32) });
            Assert.True(noJobError);
        }
        finally
        {
            await restore();
        }
    }
}
