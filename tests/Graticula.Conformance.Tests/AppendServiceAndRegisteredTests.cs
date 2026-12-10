using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-310: ArcGIS's <c>append</c> on the service, over several layers and answered with each layer's count; and the
/// layer-level <c>append</c> on a registered layer, JSON Lines among its formats.
/// </summary>
/// <remarks>
/// <b>Each test makes what it changes</b> under <c>zz_</c> names and removes it. The one exception is the registered
/// table, which belongs to the fixture: the features this test adds are deleted again through <c>applyEdits</c>, and
/// the service that publishes it is taken down without dropping anything.
/// </remarks>
[Collection("catalogue walk")]
public sealed class AppendServiceAndRegisteredTests : ArcGisClient
{
    private static string Points(params string[] names) =>
        """{"type":"FeatureCollection","features":["""
        + string.Join(",", names.Select((n, i) => string.Create(CultureInfo.InvariantCulture,
            $$$"""{"type":"Feature","geometry":{"type":"Point","coordinates":[{{{28.97 + (i * 0.001)}}},41.0]},"properties":{"name":"{{{n}}}"}}""")))
        + "]}";

    private static string Squares(params string[] names) =>
        """{"type":"FeatureCollection","features":["""
        + string.Join(",", names.Select((n, i) => string.Create(CultureInfo.InvariantCulture,
            $$$"""{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[{{{28.97 + (i * 0.001)}}},41.0],[{{{28.97 + (i * 0.001)}}},41.0002],[{{{28.9703 + (i * 0.001)}}},41.0002],[{{{28.9703 + (i * 0.001)}}},41.0],[{{{28.97 + (i * 0.001)}}},41.0]]]},"properties":{"name":"{{{n}}}"}}""")))
        + "]}";

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(
        string token, HttpMethod method, string url, HttpContent? content = null)
    {
        using HttpRequestMessage request = new(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await Http.SendAsync(request);

        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<string> UploadAsync(string service, string token, string text, string fileName)
    {
        using MultipartFormDataContent form = new();
        using ByteArrayContent bytes = new(Encoding.UTF8.GetBytes(text));

        form.Add(bytes, "file", fileName);
        form.Add(new StringContent("json"), "f");

        (HttpStatusCode status, string body) = await SendAsync(token, HttpMethod.Post, $"{service}/uploads/upload", form);

        Assert.True(status == HttpStatusCode.OK, $"uploads/upload answered {(int)status}: {body}");

        return JsonDocument.Parse(body).RootElement.GetProperty("item").GetProperty("itemID").GetString()!;
    }

    private Task<(HttpStatusCode Status, string Body)> PostFormAsync(string token, string url, Dictionary<string, string> fields) =>
        SendAsync(token, HttpMethod.Post, url, new FormUrlEncodedContent(fields));

    private async Task<int> CountAsync(string token, string service, int layer, string where = "1=1")
    {
        (HttpStatusCode status, string body) = await SendAsync(token, HttpMethod.Get,
            $"{service}/{layer}/query?where={Uri.EscapeDataString(where)}&returnCountOnly=true&f=json");

        Assert.True(status == HttpStatusCode.OK, $"Counting {service}/{layer} answered {(int)status}: {body}");

        return JsonDocument.Parse(body).RootElement.GetProperty("count").GetInt32();
    }

    private async Task DefineAsync(string token, string root, string name, string service)
    {
        string design = JsonSerializer.Serialize(new
        {
            name,
            geometryType = "Point",
            fields = new[] { new { name = "name", type = "Text" } },
            sharing = "private",
            serviceName = service,
        });

        (HttpStatusCode status, string body) = await SendAsync(
            token, HttpMethod.Post, $"{root}/admin/hosted/define", new StringContent(design, Encoding.UTF8, "application/json"));

        Assert.True(status is HttpStatusCode.Created or HttpStatusCode.OK, $"Defining '{name}' answered {(int)status}: {body}");
    }

    private async Task DropServiceAsync(string token, string root, string service) =>
        await SendAsync(token, HttpMethod.Delete, $"{root}/admin/featureservices/{service}?folder=hosted&drop=true");

    [Fact]
    public async Task The_service_level_append_writes_each_layer_and_answers_with_the_layers_array()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("No token: this test signs in.");
        string service = $"zz_svcapp_{Guid.NewGuid():N}"[..20];

        await DefineAsync(token, root, service + "_a", service);
        await DefineAsync(token, root, service + "_b", service);

        string address = $"{root}/rest/services/hosted/{service}/FeatureServer";

        try
        {
            // The service says it before it is asked, and only because the route works (below).
            (HttpStatusCode got, string document) = await SendAsync(token, HttpMethod.Get, $"{address}?f=json");
            Assert.True(got == HttpStatusCode.OK, document);
            JsonElement described = JsonDocument.Parse(document).RootElement;
            Assert.True(described.GetProperty("supportsAppend").GetBoolean(), "A hosted service does not say supportsAppend.");
            Assert.Equal("geojson,jsonl,shapefile,csv,excel", described.GetProperty("supportedAppendFormats").GetString());

            string id = await UploadAsync(address, token, Points("one", "two", "three").Replace("\"name\"", "\"label\""), "more.geojson");

            // Two layers and one file: the mappings have to say that is meant. Nothing is written.
            (HttpStatusCode unsaid, string unsaidBody) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0,1]", ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });
            Assert.True(unsaid == HttpStatusCode.BadRequest, $"Two layers without layerMappings answered {(int)unsaid}: {unsaidBody}");
            Assert.Contains("layerMappings", unsaidBody, StringComparison.Ordinal);
            Assert.Equal(0, await CountAsync(token, address, 0));
            Assert.Equal(0, await CountAsync(token, address, 1));

            // A layer the service does not have is refused before any write.
            (HttpStatusCode missing, string missingBody) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0,7]", ["layerMappings"] = "[{\"id\":0},{\"id\":7}]",
                ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });
            Assert.True(missing == HttpStatusCode.NotFound, $"A layer that is not there answered {(int)missing}: {missingBody}");
            Assert.Equal(0, await CountAsync(token, address, 0));

            // layerMappings names a layer that layers does not: refused as the reference describes the pair.
            (HttpStatusCode stray, _) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0]", ["layerMappings"] = "[{\"id\":1}]",
                ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });
            Assert.Equal(HttpStatusCode.BadRequest, stray);

            (HttpStatusCode appended, string body) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0,1]",
                ["layerMappings"] =
                    "[{\"id\":0,\"sourceTableName\":\"more\",\"fieldMappings\":[{\"name\":\"name\",\"source\":\"label\"}]},"
                    + "{\"id\":1,\"fieldMappings\":[{\"name\":\"name\",\"source\":\"label\"}]}]",
                ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });

            Assert.True(appended == HttpStatusCode.OK, $"service append answered {(int)appended}: {body}");

            JsonElement said = JsonDocument.Parse(body).RootElement;

            Assert.Equal("Completed", said.GetProperty("status").GetString());
            Assert.Equal("append", said.GetProperty("operationName").GetString());
            Assert.Equal(6, said.GetProperty("recordCount").GetInt32());

            JsonElement[] layers = [.. said.GetProperty("layers").EnumerateArray()];

            Assert.Equal(2, layers.Length);
            Assert.Equal([0, 1], layers.Select(l => l.GetProperty("id").GetInt32()));
            Assert.All(layers, l =>
            {
                Assert.Equal(3, l.GetProperty("recordCount").GetInt32());
                Assert.Equal(0, l.GetProperty("attachmentCount").GetInt32());
                Assert.False(string.IsNullOrEmpty(l.GetProperty("layerName").GetString()));
            });

            // What a client sees afterwards, and the mapping that put 'label' into 'name'.
            Assert.Equal(3, await CountAsync(token, address, 0, "name IS NOT NULL"));
            Assert.Equal(3, await CountAsync(token, address, 1, "name IS NOT NULL"));

            // The upload is spent by one append, as the layer's is.
            (HttpStatusCode again, _) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0]", ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });
            Assert.Equal(HttpStatusCode.BadRequest, again);

            // A service of one layer needs no layers at all, and a stranger who cannot publish is refused.
            string second = await UploadAsync(address, token, Points("four"), "four.geojson");
            (HttpStatusCode anonymous, _) = await SendAsync("not-a-token", HttpMethod.Post, $"{address}/append",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["appendUploadId"] = second, ["appendUploadFormat"] = "geojson" }));
            Assert.True((int)anonymous is 401 or 403 or 404 or 498,
                $"A bad token answered {(int)anonymous}.");
            Assert.Equal(3, await CountAsync(token, address, 0));
        }
        finally
        {
            await DropServiceAsync(token, root, service);
        }
    }

    [Fact]
    public async Task A_service_level_append_into_hosted_layers_commits_all_of_them_or_none()
    {
        // D-464: the layers of a hosted service are tables of one datastore, written in one transaction. The second
        // layer's column is an integer and the file's value is text, so the second fails — and the first, written before
        // it, is rolled back with it.
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("No token: this test signs in.");
        string service = $"zz_svctx_{Guid.NewGuid():N}"[..20];

        await DefineAsync(token, root, service + "_a", service);
        string design = JsonSerializer.Serialize(new
        {
            name = service + "_b",
            geometryType = "Point",
            fields = new[] { new { name = "num", type = "Integer" } },
            sharing = "private",
            serviceName = service,
        });
        (HttpStatusCode defined, string definedBody) = await SendAsync(
            token, HttpMethod.Post, $"{root}/admin/hosted/define", new StringContent(design, Encoding.UTF8, "application/json"));
        Assert.True(defined is HttpStatusCode.Created or HttpStatusCode.OK, $"Defining the integer layer answered {(int)defined}: {definedBody}");

        string address = $"{root}/rest/services/hosted/{service}/FeatureServer";

        try
        {
            string id = await UploadAsync(address, token, Points("one", "two"), "words.geojson");
            (HttpStatusCode refused, string body) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0,1]",
                ["layerMappings"] = "[{\"id\":0},{\"id\":1,\"fieldMappings\":[{\"name\":\"num\",\"source\":\"name\"}]}]",
                ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });

            Assert.True(refused == HttpStatusCode.BadRequest, $"A value that does not fit the second layer answered {(int)refused}: {body}");
            Assert.Contains("no layer was written", body, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, await CountAsync(token, address, 0));
            Assert.Equal(0, await CountAsync(token, address, 1));

            // The same file into the first layer alone is written: what failed was the second layer, not the file.
            string again = await UploadAsync(address, token, Points("one", "two"), "words.geojson");
            (HttpStatusCode ok, string okBody) = await PostFormAsync(token, $"{address}/append", new()
            {
                ["layers"] = "[0]", ["layerMappings"] = "[{\"id\":0}]",
                ["appendUploadId"] = again, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });
            Assert.True(ok == HttpStatusCode.OK, $"The first layer alone answered {(int)ok}: {okBody}");
            Assert.Equal(2, await CountAsync(token, address, 0));
        }
        finally
        {
            await DropServiceAsync(token, root, service);
        }
    }

    [Fact]
    public async Task A_JSON_Lines_file_is_appended_to_a_hosted_layer_and_a_bad_line_is_named()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("No token: this test signs in.");
        string service = $"zz_jsonl_{Guid.NewGuid():N}"[..20];

        await DefineAsync(token, root, service, service);

        string address = $"{root}/rest/services/hosted/{service}/FeatureServer";

        try
        {
            string lines = string.Join("\n",
                JsonDocument.Parse(Points("l1", "l2", "l3")).RootElement.GetProperty("features").EnumerateArray()
                    .Select(f => f.GetRawText())) + "\n\n";

            string id = await UploadAsync(address, token, lines, "rows.jsonl");

            (HttpStatusCode appended, string body) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = id, ["appendUploadFormat"] = "jsonl", ["f"] = "json",
            });

            Assert.True(appended == HttpStatusCode.OK, $"jsonl append answered {(int)appended}: {body}");
            Assert.Equal(3, JsonDocument.Parse(body).RootElement.GetProperty("recordCount").GetInt32());
            Assert.Equal(3, await CountAsync(token, address, 0));

            string broken = await UploadAsync(address, token, lines.Split('\n')[0] + "\n{not json}\n", "broken.jsonl");

            (HttpStatusCode refused, string refusedBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = broken, ["appendUploadFormat"] = "jsonl", ["f"] = "json",
            });

            Assert.True(refused == HttpStatusCode.BadRequest, $"A bad line answered {(int)refused}: {refusedBody}");
            Assert.Contains("Line 2", refusedBody, StringComparison.Ordinal);
            Assert.Equal(3, await CountAsync(token, address, 0));

            // D-467: a line in ArcGIS's shape is refused by name, not read as a feature with no properties.
            string esri = await UploadAsync(address, token,
                lines.Split('\n')[0] + "\n{\"attributes\":{\"name\":\"e1\"},\"geometry\":{\"x\":32.8,\"y\":39.9}}\n", "esri.jsonl");

            (HttpStatusCode esriRefused, string esriBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = esri, ["appendUploadFormat"] = "jsonl", ["f"] = "json",
            });

            Assert.True(esriRefused == HttpStatusCode.BadRequest, $"An ArcGIS JSON line answered {(int)esriRefused}: {esriBody}");
            Assert.Contains("Line 2", esriBody, StringComparison.Ordinal);
            Assert.Contains("ArcGIS JSON feature", esriBody, StringComparison.Ordinal);
            Assert.Equal(3, await CountAsync(token, address, 0));
        }
        finally
        {
            await DropServiceAsync(token, root, service);
        }
    }

    /// <summary>
    /// ADR-310: a CSV of addresses appended with <c>appendSourceInfo</c> <c>locationType: address</c>. Refused naming the key
    /// to set when there is no geocoder; with one, the located rows are written, the unlocated one is reported by its row
    /// number and a bad template is refused before the engine is asked.
    /// </summary>
    [Fact]
    public async Task A_csv_of_addresses_is_appended_by_the_geocoder_and_the_unlocated_row_is_reported()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("No token: this test signs in.");
        string service = $"zz_addrapp_{Guid.NewGuid():N}"[..20];

        await DefineAsync(token, root, service, service);

        string address = $"{root}/rest/services/hosted/{service}/FeatureServer";

        (HttpStatusCode locator, _) = await SendAsync(token, HttpMethod.Get, $"{root}/rest/services/Utilities/Geocode/GeocodeServer?f=json");
        bool geocoder = locator == HttpStatusCode.OK;

        try
        {
            string csv = "name,addr,city\nKizilay,Kizilay,Ankara\nNowhere,Zzzzz Qqqqq,\nKizilay two,Kizilay Ankara,\n";
            string id = await UploadAsync(address, token, csv, "addresses.csv");

            (HttpStatusCode appended, string body) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = id, ["appendUploadFormat"] = "csv", ["f"] = "json",
                ["appendSourceInfo"] = "{\"type\":\"csv\",\"locationType\":\"address\",\"addressFields\":{\"Address\":\"addr\",\"City\":\"city\"}}",
            });

            if (!geocoder)
            {
                Assert.True(appended == HttpStatusCode.BadRequest, $"Addresses with no geocoder answered {(int)appended}: {body}");
                Assert.Contains("Graticula:Geocoding:PhotonUrl", body, StringComparison.Ordinal);
                Assert.Equal(0, await CountAsync(token, address, 0));
                return;
            }

            Assert.True(appended == HttpStatusCode.OK, $"append by address answered {(int)appended}: {body}");

            JsonElement said = JsonDocument.Parse(body).RootElement;
            JsonElement report = said.GetProperty("geocoding");

            Assert.Equal(2, said.GetProperty("recordCount").GetInt32());
            Assert.Equal(3, report.GetProperty("rows").GetInt32());
            Assert.Equal(2, report.GetProperty("matchedCount").GetInt32());
            Assert.Equal(1, report.GetProperty("unmatchedCount").GetInt32());
            Assert.Equal([2], report.GetProperty("unmatchedRows").EnumerateArray().Select(r => r.GetInt32()));
            Assert.Equal(2, await CountAsync(token, address, 0));

            // A template that names a column the table does not have is refused before the engine is asked.
            string second = await UploadAsync(address, token, csv, "addresses.csv");

            (HttpStatusCode wrong, string wrongBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = second, ["appendUploadFormat"] = "csv", ["f"] = "json",
                ["appendSourceInfo"] = "{\"locationType\":\"address\",\"addressTemplate\":\"{street}\"}",
            });

            Assert.True(wrong == HttpStatusCode.BadRequest, $"A template naming no column answered {(int)wrong}: {wrongBody}");
            Assert.Contains("street", wrongBody, StringComparison.Ordinal);
            Assert.Equal(2, await CountAsync(token, address, 0));
        }
        finally
        {
            await DropServiceAsync(token, root, service);
        }
    }

    [Fact]
    public async Task A_registered_layer_is_appended_to_through_its_writer_upserted_by_a_field_and_truncate_is_refused()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("No token: this test signs in.");
        string registered = $"zz_regapp_{Guid.NewGuid():N}"[..20];

        string address = $"{root}/rest/services/{registered}/FeatureServer";

        // One of the fixture's free tables, which have an `objectid` and a polygon column. Published with the object id
        // named, as a registered layer is published to be edited through ArcGIS.
        bool found = false;
        string last = "none";
        string? datastore = await DatastoreIdAsync();

        Assert.False(datastore is null, "No datastore data source is registered.");

        for (int skip = 0; skip < 80 && !found; skip++)
        {
            if (await FreeTableAsync(skip) is not { } free) break;

            if (free.Schema != "cifree") continue;

            (int published, string publishBody) = await AdminAsync(HttpMethod.Post, "/admin/publish", JsonSerializer.Serialize(new
            {
                name = registered,
                sharing = "private",
                nodes = new[]
                {
                    new
                    {
                        layer = new
                        {
                            name = registered, dataSourceId = datastore, schemaName = free.Schema, tableName = free.Table,
                            geometryColumn = free.Geometry, geometryType = free.Type, identityColumn = free.Identity,
                            objectIdColumn = free.Identity, srid = free.Srid,
                        },
                    },
                },
            }));

            Assert.True(published is 200 or 201, $"Publishing a registered layer answered {published}: {publishBody}");

            (HttpStatusCode served, string servedBody) = await SendAsync(token, HttpMethod.Get, $"{address}/0/query?where=1%3D1&returnCountOnly=true&f=json");
            found = served == HttpStatusCode.OK;
            last = $"{free.Schema}.{free.Table} {(int)served}: {servedBody}";

            if (!found) await UnpublishAsync(registered, registered);
        }

        Assert.True(found, "The fixture has no free table the ArcGIS surface serves; the last was " + last);
        string tag = "regapp-" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            // The layer says it takes an append — the caller may add features and the source takes writes.
            (_, string layerBody) = await SendAsync(token, HttpMethod.Get, $"{address}/0?f=json");
            JsonElement layer = JsonDocument.Parse(layerBody).RootElement;
            Assert.True(layer.GetProperty("supportsAppend").GetBoolean(), $"A writable registered layer does not say supportsAppend: {layerBody}");
            Assert.Contains("jsonl", layer.GetProperty("supportedAppendFormats").GetString()!, StringComparison.Ordinal);

            int before = await CountAsync(token, address, 0);

            string id = await UploadAsync(address, token, Squares(tag + "-a", tag + "-b"), "more.geojson");

            (HttpStatusCode appended, string body) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = id, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });

            Assert.True(appended == HttpStatusCode.OK, $"append to a registered layer answered {(int)appended}: {body}");

            JsonElement said = JsonDocument.Parse(body).RootElement;
            Assert.Equal("Completed", said.GetProperty("status").GetString());
            Assert.Equal(2, said.GetProperty("recordCount").GetInt32());
            Assert.Equal(before + 2, await CountAsync(token, address, 0));
            Assert.Equal(2, await CountAsync(token, address, 0, $"name LIKE '{tag}%'"));

            // JSON Lines too — the same reader, the same writer.
            string lines = string.Join("\n", JsonDocument.Parse(Squares(tag + "-c")).RootElement.GetProperty("features")
                .EnumerateArray().Select(f => f.GetRawText()));
            string jsonl = await UploadAsync(address, token, lines, "rows.jsonl");

            (HttpStatusCode viaLines, string linesBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = jsonl, ["appendUploadFormat"] = "jsonl", ["f"] = "json",
            });

            Assert.True(viaLines == HttpStatusCode.OK, $"jsonl append to a registered layer answered {(int)viaLines}: {linesBody}");
            Assert.Equal(3, await CountAsync(token, address, 0, $"name LIKE '{tag}%'"));

            // A table is the database owner's to empty: refused, and nothing moves.
            string again = await UploadAsync(address, token, Squares(tag + "-d"), "again.geojson");

            (HttpStatusCode refused, string refusedBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = again, ["appendUploadFormat"] = "geojson", ["truncateExisting"] = "true", ["f"] = "json",
            });

            Assert.True(refused == HttpStatusCode.BadRequest, $"truncateExisting on a registered layer answered {(int)refused}: {refusedBody}");
            Assert.Contains("truncateExisting", refusedBody, StringComparison.Ordinal);
            Assert.Equal(before + 3, await CountAsync(token, address, 0));

            // D-465: an upsert matched on name updates the feature it finds — its object id kept, its shape the file's — and
            // adds the row nothing holds, in one batch.
            async Task<(long Id, double X)> FeatureAAsync()
            {
                (_, string one) = await SendAsync(token, HttpMethod.Get,
                    $"{address}/0/query?where={Uri.EscapeDataString($"name = '{tag}-a'")}&outFields=*&returnGeometry=true&outSR=4326&f=json");
                JsonElement feature = JsonDocument.Parse(one).RootElement.GetProperty("features")[0];
                long oid = feature.GetProperty("attributes").EnumerateObject()
                    .First(a => string.Equals(a.Name, layer.GetProperty("objectIdField").GetString(), StringComparison.OrdinalIgnoreCase)).Value.GetInt64();
                return (oid, feature.GetProperty("geometry").GetProperty("rings")[0][0][0].GetDouble());
            }

            (long idBefore, double xBefore) = await FeatureAAsync();
            string upserted = await UploadAsync(address, token, Squares(tag + "-u", tag + "-a"), "upsert.geojson");

            (HttpStatusCode upsert, string upsertBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = upserted, ["appendUploadFormat"] = "geojson", ["upsert"] = "true",
                ["upsertMatchingField"] = "name", ["f"] = "json",
            });

            Assert.True(upsert == HttpStatusCode.OK, $"upsert into a registered layer answered {(int)upsert}: {upsertBody}");
            Assert.Equal(2, JsonDocument.Parse(upsertBody).RootElement.GetProperty("recordCount").GetInt32());
            Assert.Equal(before + 4, await CountAsync(token, address, 0));
            (long idAfter, double xAfter) = await FeatureAAsync();
            Assert.Equal(idBefore, idAfter);
            Assert.True(Math.Abs(xAfter - xBefore - 0.001) < 1e-6, $"The matched feature kept its shape: x {xBefore} then {xAfter}.");

            // A key the file holds twice is refused, and nothing moves.
            string twice = await UploadAsync(address, token, Squares(tag + "-a", tag + "-a"), "twice.geojson");

            (HttpStatusCode ambiguous, string ambiguousBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = twice, ["appendUploadFormat"] = "geojson", ["upsert"] = "true",
                ["upsertMatchingField"] = "name", ["f"] = "json",
            });

            Assert.True(ambiguous == HttpStatusCode.BadRequest, $"A repeated key answered {(int)ambiguous}: {ambiguousBody}");
            Assert.Equal(before + 4, await CountAsync(token, address, 0));

            // A file whose geometry is not the layer's is refused by the writer, and the layer is as it was.
            string wrong = await UploadAsync(address, token, Points(tag + "-e"), "points.geojson");

            (HttpStatusCode mismatch, string mismatchBody) = await PostFormAsync(token, $"{address}/0/append", new()
            {
                ["appendUploadId"] = wrong, ["appendUploadFormat"] = "geojson", ["f"] = "json",
            });

            Assert.True(mismatch == HttpStatusCode.BadRequest, $"Points into a polygon layer answered {(int)mismatch}: {mismatchBody}");
            Assert.Equal(before + 4, await CountAsync(token, address, 0));
        }
        finally
        {
            // The table is the fixture's: take back what was added, then the service.
            (_, string ids) = await SendAsync(token, HttpMethod.Get,
                $"{address}/0/query?where={Uri.EscapeDataString($"name LIKE '{tag}%'")}&returnIdsOnly=true&f=json");

            try
            {
                string[] objectIds = [.. JsonDocument.Parse(ids).RootElement.GetProperty("objectIds").EnumerateArray().Select(i => i.GetInt64().ToString(CultureInfo.InvariantCulture))];

                if (objectIds.Length > 0)
                {
                    await PostFormAsync(token, $"{address}/0/deleteFeatures", new() { ["objectIds"] = string.Join(",", objectIds), ["f"] = "json" });
                }
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // The query did not answer ids; the unpublish below still runs.
            }

            await UnpublishAsync(registered, registered);
        }
    }
}
