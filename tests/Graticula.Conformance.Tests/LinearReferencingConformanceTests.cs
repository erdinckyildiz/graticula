using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A hosted service becomes a linear referencing system — ADR-378: its owner sets it up, a road is made out of centerlines as Pipeline
/// Referencing's clients ask for it, an event lies on it, and measures and places are translated into each other.
/// </summary>
/// <remarks><b>It creates what it changes</b>: a service under a <c>zz_</c> name, deleted at the end.</remarks>
[Collection("catalogue walk")]
public sealed class LinearReferencingConformanceTests : ArcGisClient
{
    private const long Y2000 = 946684800000, Y2010 = 1262304000000, Y2020 = 1577836800000;

    private async Task<JsonElement> AskAsync(string root, string token, HttpMethod method, string path, HttpContent? content = null, bool may = false)
    {
        using HttpRequestMessage request = new(method, $"{root}{path}") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(may || (response.IsSuccessStatusCode && !body.Contains("\"error\":{", StringComparison.Ordinal)),
            $"{path} answered {(int)response.StatusCode}: {body[..Math.Min(body.Length, 600)]}");
        return JsonDocument.Parse(body.Length == 0 ? "{}" : body).RootElement.Clone();
    }

    private static StringContent Json(string value) => new(value, Encoding.UTF8, "application/json");

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new([.. fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)), new("f", "json")]);

    [Fact]
    public async Task A_road_is_made_measured_and_retired_and_its_events_follow()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");

        string name = $"zz_lr_{Guid.NewGuid().ToString("N")[..8]}";
        string features = $"/rest/services/hosted/{name}/FeatureServer", admin = $"/admin/services/{name}/lrs?folder=hosted";
        string server = $"/rest/services/hosted/{name}/MapServer/exts/LRServer";
        JsonElement me = await AskAsync(root, token!, HttpMethod.Get, "/sharing/rest/community/self?f=json");
        await AskAsync(root, token!, HttpMethod.Post, $"/sharing/rest/content/users/{me.GetProperty("username").GetString()}/createService",
            Form(("outputType", "featureService"), ("createParameters",
                $$"""{"name":"{{name}}","capabilities":"Query,Create,Update,Delete,Editing","spatialReference":{"wkid":5254} }""")));

        try
        {
            // Degrees do not measure a road.
            JsonElement refused = await AskAsync(root, token!, HttpMethod.Post, admin, Json("""{"wkid":4326,"networks":[{"name":"Roads"}]}"""), may: true);
            Assert.True(refused.TryGetProperty("error", out _));

            await AskAsync(root, token!, HttpMethod.Post, admin, Json("""
                {"wkid":5254,"name":"Roads","networks":[{"name":"All Roads","makesRouteIds":false,"unit":"Meters","precision":3}],
                 "events":[{"name":"Speed Limit","network":"All Roads","isLine":true},{"name":"Crashes","network":"All Roads"}]}
                """));

            JsonElement[] layers = [.. (await AskAsync(root, token!, HttpMethod.Get, $"{features}?f=json")).GetProperty("layers").EnumerateArray()];
            int Layer(string title) => layers.Single(l => l.GetProperty("name").GetString() == title).GetProperty("id").GetInt32();
            (int roads, int limits, int crashes) = (Layer("All Roads"), Layer("Speed Limit"), Layer("Crashes"));

            // The map service says it has the extension, and the extension says what it holds.
            Assert.Contains("LRServer", (await AskAsync(root, token!, HttpMethod.Get, $"/rest/services/hosted/{name}/MapServer?f=json")).GetProperty("supportedExtensions").GetString(), StringComparison.Ordinal);
            JsonElement described = await AskAsync(root, token!, HttpMethod.Get, $"{server}/layers?f=json");
            Assert.Equal(roads, described.GetProperty("networkLayers")[0].GetProperty("id").GetInt32());
            int centerlines = described.GetProperty("centerlineLayers")[0].GetProperty("id").GetInt32();

            JsonElement drawn = await AskAsync(root, token!, HttpMethod.Post, $"{features}/{centerlines}/addFeatures", Form(("features", """
                [{"geometry":{"paths":[[[500000,4540000],[500100,4540000]]],"spatialReference":{"wkid":5254} } },
                 {"geometry":{"paths":[[[500200,4540000],[500100,4540000]]],"spatialReference":{"wkid":5254} } }]
                """)));
            string lines = string.Join(',', drawn.GetProperty("addResults").EnumerateArray().Select(a => a.GetProperty("objectId").GetInt64()));

            Task<JsonElement> EditAsync(int layer, string edit, bool may = false) =>
                AskAsync(root, token!, HttpMethod.Post, $"{server}/applyEdits", Form(("edits", $$"""[{"id":{{layer}},{{edit}}}]""")), may);

            async Task<JsonElement[]> RowsAsync(int layer, string where = "1=1") =>
                [.. (await AskAsync(root, token!, HttpMethod.Post, $"{features}/{layer}/query",
                    Form(("where", where), ("outFields", "*"), ("returnM", "true"), ("orderByFields", "objectid")))).GetProperty("features").EnumerateArray()];

            // Two lines drawn towards each other make one road of two hundred metres.
            await EditAsync(roads, $$"""
                "createRoute":{"centerlineObjectIds":[{{lines}}],"fromMeasure":0,"attributes":{"RouteId":"R1","RouteName":"One","FromDate":{{Y2000}} } }
                """);
            JsonElement[] path = [.. Assert.Single(await RowsAsync(roads)).GetProperty("geometry").GetProperty("paths")[0].EnumerateArray()];
            Assert.Equal((0d, 200d), (path[0][2].GetDouble(), path[^1][2].GetDouble()));

            await EditAsync(limits, $$"""
                "adds":[{"attributes":{"EventId":"S1","RouteId":"R1","FromDate":{{Y2000}},"FromMeasure":20,"ToMeasure":180} }]
                """);
            await EditAsync(crashes, $$"""
                "adds":[{"attributes":{"EventId":"C1","RouteId":"R1","FromDate":{{Y2000}},"Measure":50} }]
                """);
            Assert.Equal(500050, Assert.Single(await RowsAsync(crashes)).GetProperty("geometry").GetProperty("x").GetDouble(), 3);
            Assert.True((await EditAsync(crashes, $$"""
                "adds":[{"attributes":{"EventId":"C2","RouteId":"R1","FromDate":{{Y2000}},"Measure":500} }]
                """, may: true)).ToString().Contains("error", StringComparison.OrdinalIgnoreCase));

            // A route is edited by the route edits alone.
            string feature = Assert.Single(await RowsAsync(roads)).GetProperty("attributes").GetProperty("objectid").GetRawText();
            JsonElement direct = await AskAsync(root, token!, HttpMethod.Post, $"{features}/{roads}/deleteFeatures", Form(("objectIds", feature)), may: true);
            Assert.DoesNotContain("\"success\":true", direct.ToString(), StringComparison.Ordinal);
            Assert.Single(await RowsAsync(roads));

            // Measures and places.
            JsonElement place = (await AskAsync(root, token!, HttpMethod.Post, $"{server}/networkLayers/{roads}/measureToGeometry",
                Form(("locations", """[{"routeId":"R1","measure":150},{"routeId":"R9","measure":1}]""")))).GetProperty("locations");
            Assert.Equal("esriLocatingOK", place[0].GetProperty("status").GetString());
            Assert.Equal(500150, place[0].GetProperty("geometry").GetProperty("x").GetDouble(), 3);
            Assert.Equal("esriLocatingCannotFindRoute", place[1].GetProperty("status").GetString());
            JsonElement found = (await AskAsync(root, token!, HttpMethod.Post, $"{server}/networkLayers/{roads}/geometryToMeasure",
                Form(("locations", """[{"geometry":{"x":500030,"y":4540002} }]"""), ("tolerance", "5")))).GetProperty("locations")[0];
            Assert.Equal(30, found.GetProperty("results")[0].GetProperty("measure").GetDouble(), 3);

            // The second half goes in 2010. What was before stays, and the events follow when they are asked to.
            await EditAsync(roads, $$"""
                "retireRoute":{"routeId":"R1","retireDate":{{Y2010}},"fromMeasure":100,"toMeasure":200}
                """);
            Assert.Equal(2, (await RowsAsync(roads)).Length);
            JsonElement done = await AskAsync(root, token!, HttpMethod.Post, $"{server}/networkLayers/{roads}/applyEventBehaviors", Form());
            string job = done.GetProperty("statusURL").GetString()!;
            Assert.Equal("esriJobSucceeded", (await AskAsync(root, token!, HttpMethod.Get, $"{job[job.IndexOf("/rest/", StringComparison.Ordinal)..]}?f=json")).GetProperty("status").GetString());

            async Task<string> AtAsync(long moment) => string.Join(' ', (await RowsAsync(limits))
                .Select(r => r.GetProperty("attributes")).Where(a =>
                    (a.GetProperty("fromdate").ValueKind == JsonValueKind.Null || a.GetProperty("fromdate").GetInt64() <= moment)
                    && (a.GetProperty("todate").ValueKind == JsonValueKind.Null || a.GetProperty("todate").GetInt64() > moment))
                .Select(a => string.Create(CultureInfo.InvariantCulture, $"{a.GetProperty("frommeasure").GetDouble():0}-{a.GetProperty("tomeasure").GetDouble():0}")));
            Assert.Equal("20-180", await AtAsync(Y2000));
            Assert.NotEqual("20-180", await AtAsync(Y2020));

            // Taken away, every layer stays.
            await AskAsync(root, token!, HttpMethod.Delete, admin);
            Assert.Equal(2, (await RowsAsync(roads)).Length);
            Assert.DoesNotContain("LRServer", (await AskAsync(root, token!, HttpMethod.Get, $"/rest/services/hosted/{name}/MapServer?f=json")).ToString(), StringComparison.Ordinal);
        }
        finally
        {
            await AskAsync(root, token!, HttpMethod.Delete, $"/admin/featureservices/{name}?folder=hosted&drop=true", may: true);
        }
    }
}
