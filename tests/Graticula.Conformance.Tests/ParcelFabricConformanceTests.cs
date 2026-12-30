using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A hosted service becomes a parcel fabric — ADR-371: its owner sets it up, polygons that are there become parcels with their lines
/// and corners, two of them are merged as ArcGIS Pro asks for it, and a line that goes missing is found by the validation.
/// </summary>
/// <remarks><b>It creates what it changes</b>: a service under a <c>zz_</c> name, deleted at the end.</remarks>
[Collection("catalogue walk")]
public sealed class ParcelFabricConformanceTests : ArcGisClient
{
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

    private static string Square(int column) =>
        $$"""{"rings":[[[{{500000 + (column * 20)}},4540000],[{{500000 + (column * 20)}},4540020],[{{500020 + (column * 20)}},4540020],[{{500020 + (column * 20)}},4540000],[{{500000 + (column * 20)}},4540000]]],"spatialReference":{"wkid":5254} }""";

    [Fact]
    public async Task A_hosted_service_is_set_up_loaded_merged_and_validated()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");

        string name = $"zz_pf_{Guid.NewGuid().ToString("N")[..8]}";
        string features = $"/rest/services/hosted/{name}/FeatureServer", admin = $"/admin/services/{name}/parcels";
        JsonElement me = await AskAsync(root, token!, HttpMethod.Get, "/sharing/rest/community/self?f=json");
        await AskAsync(root, token!, HttpMethod.Post, $"/sharing/rest/content/users/{me.GetProperty("username").GetString()}/createService",
            Form(("outputType", "featureService"), ("createParameters",
                $$"""{"name":"{{name}}","capabilities":"Query,Create,Update,Delete,Editing","spatialReference":{"wkid":5254} }""")));

        try
        {
            string layer = $$"""
                {"layers":[{"id":0,"name":"{{name}}_deeds","type":"Feature Layer","geometryType":"esriGeometryPolygon",
                  "extent":{"xmin":500000,"ymin":4540000,"xmax":500100,"ymax":4540100,"spatialReference":{"wkid":5254} },
                  "fields":[{"name":"name","type":"esriFieldTypeString","length":40,"nullable":true}]}]}
                """;
            await AskAsync(root, token!, HttpMethod.Post, $"/rest/admin/services/hosted/{name}/FeatureServer/addToDefinition", Form(("addToDefinition", layer)));
            string adds = string.Join(',', Enumerable.Range(0, 3).Select(i => $$"""{"geometry":{{Square(i)}},"attributes":{"name":"1/{{i + 1}}"} }"""));
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/0/addFeatures", Form(("features", $"[{adds}]")));

            // A fabric without a parcel type is not made; one over the layer that is there is.
            JsonElement refused = await AskAsync(root, token!, HttpMethod.Post, $"{admin}?folder=hosted", Json("""{"name":"Town","types":[]}"""), may: true);
            Assert.Contains("parcel types", refused.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            JsonElement made = await AskAsync(root, token!, HttpMethod.Post, $"{admin}?folder=hosted",
                Json("""{"name":"Town","types":[{"name":"Lot","administrative":false,"strata":false,"polygonLayerId":0}]}"""));
            JsonElement definition = made.GetProperty("definition");
            int lots = definition.GetProperty("types")[0].GetProperty("polygonLayerId").GetInt32(), lines = definition.GetProperty("types")[0].GetProperty("lineLayerId").GetInt32();
            int points = definition.GetProperty("pointsLayerId").GetInt32(), records = definition.GetProperty("recordsLayerId").GetInt32();
            Assert.Equal(0, lots);

            // The service says it has a fabric, and where its layers are.
            JsonElement service = await AskAsync(root, token!, HttpMethod.Get, $"{features}?f=json");
            int own = service.GetProperty("controllerDatasetLayers").GetProperty("parcelLayerId").GetInt32();
            JsonElement parcelLayer = await AskAsync(root, token!, HttpMethod.Get, $"{features}/{own}?f=json");
            Assert.Equal("Parcel Layer", parcelLayer.GetProperty("type").GetString());
            JsonElement elements = await AskAsync(root, token!, HttpMethod.Post, $"{features}/queryDataElements", Form(("layers", $"[{own}]")));
            Assert.Equal("esriDTParcelDataset", elements.GetProperty("layerDataElements")[0].GetProperty("dataElement").GetProperty("datasetType").GetString());

            // The polygons become parcels: the sides that neighbours share are there once.
            await AskAsync(root, token!, HttpMethod.Post, $"{admin}/load?folder=hosted", Json($$"""{"polygonLayerId":{{lots}},"record":"Plan 1"}"""));

            JsonElement load = default;

            for (int i = 0; i < 100; i++)
            {
                load = (await AskAsync(root, token!, HttpMethod.Get, $"{admin}?folder=hosted")).GetProperty("load");

                if (load.GetProperty("status").GetString() is "done" or "failed" or "stopped")
                {
                    break;
                }

                await Task.Delay(200);
            }

            Assert.Equal("done", load.GetProperty("status").GetString());

            async Task<int> CountAsync(int layer, string where = "1=1") =>
                (await AskAsync(root, token!, HttpMethod.Post, $"{features}/{layer}/query", Form(("where", where), ("returnCountOnly", "true")))).GetProperty("count").GetInt32();

            async Task<JsonElement[]> RowsAsync(int layer, string where = "1=1") =>
                [.. (await AskAsync(root, token!, HttpMethod.Post, $"{features}/{layer}/query", Form(("where", where), ("outFields", "*"), ("returnGeometry", "false"), ("orderByFields", "objectid"))))
                    .GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes"))];

            Assert.Equal((3, 10, 8, 1), (await CountAsync(lots), await CountAsync(lines), await CountAsync(points), await CountAsync(records)));

            async Task<int> ErrorsAsync() => (await AskAsync(root, token!, HttpMethod.Post, $"/rest/services/hosted/{name}/ValidationServer/evaluate",
                Form(("evaluationType", """["topologyRules"]""")))).GetProperty("errorsIdentified").GetInt32();
            Assert.Equal(0, await ErrorsAsync());

            // Two lots become one, and stay as historic ones.
            JsonElement[] three = await RowsAsync(lots);
            string Id(int i) => three[i].GetProperty("globalid").GetString()!;
            JsonElement merged = await AskAsync(root, token!, HttpMethod.Post, $"/rest/services/hosted/{name}/ParcelFabricServer/merge", Form(
                ("parentParcels", $$"""[{"id":"{{Id(0)}}","layerId":{{lots}}},{"id":"{{Id(1)}}","layerId":{{lots}}}]"""), ("record", (await RowsAsync(records))[0].GetProperty("globalid").GetString()!),
                ("targetParcelType", $"{lots}"),
                ("attributeOverrides", """{"type":"PropertySet","propertySetItems":["name","1/4"]}""")));
            Assert.True(merged.GetProperty("success").GetBoolean());
            Assert.Equal((2, 2), (await CountAsync(lots, "isretired IS NULL OR isretired <> 1"), await CountAsync(lots, "isretired = 1")));
            Assert.Equal(1, await CountAsync(lots, "name = '1/4'"));
            Assert.Equal(0, await ErrorsAsync());

            // A boundary line goes missing: it is noticed as an edit, and found by the validation.
            int gone = (await RowsAsync(lines, "isretired IS NULL OR isretired <> 1"))[^1].GetProperty("objectid").GetInt32();
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/{lines}/deleteFeatures", Form(("objectIds", $"{gone}")));
            Assert.True(await CountAsync(definition.GetProperty("dirtyAreasLayerId").GetInt32()) > 0);
            Assert.True(await ErrorsAsync() > 0);

            // A parcel that covers another is found too, and the layers that the fabric keeps for itself are told apart from data.
            string twice = $$"""[{"geometry":{{Square(2)}},"attributes":{"name":"1/9"} }]""";
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/{lots}/addFeatures", Form(("features", twice)));
            await ErrorsAsync();
            Assert.Equal(1, await CountAsync(definition.GetProperty("polygonErrorsLayerId").GetInt32(), "ruletype = 3"));

            // Made historic by a plain edit of its flag, it is held against nobody.
            int covering = (await RowsAsync(lots, "name = '1/9'"))[0].GetProperty("objectid").GetInt32();
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/{lots}/updateFeatures",
                Form(("features", $$$"""[{"attributes":{"objectid":{{{covering}}},"isretired":1} }]""")));
            await ErrorsAsync();
            Assert.Equal(0, await CountAsync(definition.GetProperty("polygonErrorsLayerId").GetInt32(), "ruletype = 3"));
            JsonElement[] listed = [.. (await AskAsync(root, token!, HttpMethod.Get, "/admin/layers")).GetProperty("layers").EnumerateArray().Where(l => l.GetProperty("service").GetString() == name)];
            string? Kept(int layer) => listed.Single(l => l.GetProperty("layerIndex").GetInt32() == layer).GetProperty("keptByServer").GetString();
            Assert.Equal(("work", "records", null), (Kept(definition.GetProperty("dirtyAreasLayerId").GetInt32()), Kept(records), Kept(lots)));

            // Taken away, every layer stays.
            await AskAsync(root, token!, HttpMethod.Delete, $"{admin}?folder=hosted");
            Assert.Equal(5, await CountAsync(lots));
            Assert.False((await AskAsync(root, token!, HttpMethod.Get, $"{features}?f=json")).TryGetProperty("controllerDatasetLayers", out _));
        }
        finally
        {
            await AskAsync(root, token!, HttpMethod.Delete, $"/admin/featureservices/{name}?folder=hosted&drop=true", may: true);
        }
    }
}
