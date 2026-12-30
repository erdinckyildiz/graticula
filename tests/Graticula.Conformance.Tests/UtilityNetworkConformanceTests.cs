using System;
using System.Collections.Generic;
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
/// A hosted service becomes a utility network — ADR-370: it is set up over its own layers, says so as ArcGIS's services do,
/// traces, notices an edit, validates it, and names a subnetwork.
/// </summary>
/// <remarks><b>It creates what it changes</b>: a service under a <c>zz_</c> name, deleted at the end.</remarks>
[Collection("catalogue walk")]
public sealed class UtilityNetworkConformanceTests : ArcGisClient
{
    private const int Devices = 3, Lines = 4;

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

    private static string Field(string name, string type) => $$"""{"name":"{{name}}","type":"esriFieldType{{type}}","nullable":true}""";

    private static string Definition(int devices, int lines) => $$"""
        {"definition":{"name":"Small","tolerance":0.01,
          "domainNetworks":[{"id":1,"name":"Electric"}],"tiers":[{"id":1,"name":"Medium","rank":1}],
          "terminalConfigurations":[{"id":1,"name":"In and out","directional":false,
            "terminals":[{"id":2,"name":"In","upstream":true},{"id":3,"name":"Out","upstream":false}]}],
          "attributes":[{"id":1,"name":"Status","whole":true,"fields":[{"sourceId":{{Devices}},"field":"status"}]}],
          "sources":[
            {"sourceId":{{Devices}},"layerId":{{devices}},"usage":"device","typeField":"kind","subnetworkField":"subnetworkname","connectedField":"isconnected",
              "groups":[{"code":0,"name":"Devices","types":[{"code":1,"name":"Source"},{"code":2,"name":"Switch","terminalConfigurationId":1},{"code":3,"name":"Load"}]}]},
            {"sourceId":{{Lines}},"layerId":{{lines}},"usage":"line","fromTerminalField":"fromterminal","toTerminalField":"toterminal","subnetworkField":"subnetworkname"} ] } }
        """;

    [Fact]
    public async Task A_hosted_service_is_set_up_traced_edited_validated_and_named()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");

        string name = $"zz_un_{Guid.NewGuid().ToString("N")[..8]}";
        string features = $"/rest/services/hosted/{name}/FeatureServer", network = $"/rest/services/hosted/{name}/UtilityNetworkServer";
        JsonElement me = await AskAsync(root, token!, HttpMethod.Get, "/sharing/rest/community/self?f=json");
        await AskAsync(root, token!, HttpMethod.Post, $"/sharing/rest/content/users/{me.GetProperty("username").GetString()}/createService",
            Form(("outputType", "featureService"), ("createParameters",
                $$"""{"name":"{{name}}","capabilities":"Query,Create,Update,Delete,Editing","spatialReference":{"wkid":3857} }""")));

        try
        {
            const string Extent = """{"xmin":0,"ymin":0,"xmax":100,"ymax":100,"spatialReference":{"wkid":3857}}""";
            string layers = $$"""
                {"layers":[
                  {"id":0,"name":"{{name}}_d","type":"Feature Layer","geometryType":"esriGeometryPoint","extent":{{Extent}},"fields":[{{Field("kind", "Integer")}},{{Field("status", "Integer")}}]},
                  {"id":1,"name":"{{name}}_l","type":"Feature Layer","geometryType":"esriGeometryPolyline","extent":{{Extent}},"fields":[{{Field("fromterminal", "Integer")}},{{Field("toterminal", "Integer")}}]}]}
                """;
            await AskAsync(root, token!, HttpMethod.Post, $"/rest/admin/services/hosted/{name}/FeatureServer/addToDefinition", Form(("addToDefinition", layers)));

            // A layer of points is not a layer of lines, and nothing is made of a network that says so.
            JsonElement refused = await AskAsync(root, token!, HttpMethod.Post, $"/admin/services/{name}/network?folder=hosted", Json(Definition(1, 0)), may: true);
            Assert.Contains("needs a layer of", refused.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

            JsonElement made = await AskAsync(root, token!, HttpMethod.Post, $"/admin/services/{name}/network?folder=hosted", Json(Definition(0, 1)));
            JsonElement definition = made.GetProperty("definition");

            // The service says it has a network, and where its layers are.
            JsonElement service = await AskAsync(root, token!, HttpMethod.Get, $"{features}?f=json");
            int own = service.GetProperty("controllerDatasetLayers").GetProperty("utilityNetworkLayerId").GetInt32();
            JsonElement layer = await AskAsync(root, token!, HttpMethod.Get, $"{features}/{own}?f=json");
            Assert.Equal("Utility Network Layer", layer.GetProperty("type").GetString());
            int dirty = layer.GetProperty("systemLayers").GetProperty("dirtyAreasLayerId").GetInt32();
            Assert.Equal(definition.GetProperty("associationsLayerId").GetInt32(), layer.GetProperty("systemLayers").GetProperty("associationsTableId").GetInt32());
            JsonElement elements = await AskAsync(root, token!, HttpMethod.Get, $"{features}/queryDataElements?layers=[{own}]&f=json");
            Assert.Equal("Small", elements.GetProperty("layerDataElements")[0].GetProperty("dataElement").GetProperty("name").GetString());

            static string Point(int kind, double x, double y) => FormattableString.Invariant(
                $$$"""{"attributes":{"kind":{{{kind}}},"status":0},"geometry":{"x":{{{x}}},"y":{{{y}}}}}""");
            static string Line(int from, int to, string path) =>
                $$$"""{"attributes":{"fromterminal":{{{from}}},"toterminal":{{{to}}}},"geometry":{"paths":[{{{path}}}]}}""";
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/0/applyEdits",
                Form(("adds", $"[{Point(1, 0, 0)},{Point(2, 10, 0)},{Point(3, 20, 5)},{Point(3, 20, -5)}]")));
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/1/applyEdits", Form(("adds",
                $"[{Line(0, 2, "[[0,0],[10,0]]")},{Line(3, 0, "[[10,0],[15,0]]")},{Line(0, 0, "[[15,0],[20,5]]")},{Line(0, 0, "[[15,0],[20,-5]]")}]")));

            await AskAsync(root, token!, HttpMethod.Post, $"{network}/enableTopology", Form());
            JsonElement devices = await AskAsync(root, token!, HttpMethod.Get, $"{features}/0/query?where=1%3D1&outFields=*&orderByFields=objectid&f=json");
            string[] ids = [.. devices.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("attributes").GetProperty("globalid").GetString()!)];

            async Task<int> ReachedAsync(string type, string start, int terminal, string configuration)
            {
                JsonElement answer = await AskAsync(root, token!, HttpMethod.Post, $"{network}/trace", Form(("traceType", type),
                    ("traceLocations", $$"""[{"traceLocationType":"startingPoint","globalId":"{{start}}","terminalId":{{terminal}}}]"""), ("traceConfiguration", configuration)));
                return answer.GetProperty("traceResults").GetProperty("elements").EnumerateArray().Select(e => e.GetProperty("globalId").GetString()).Distinct().Count();
            }

            Assert.Equal(8, await ReachedAsync("connected", ids[2], 1, "{}"));

            // The switch is opened: the network knows that it is not what it was, and a trace that asks for it says so.
            await AskAsync(root, token!, HttpMethod.Post, $"{features}/0/applyEdits",
                Form(("updates", """[{"attributes":{"objectid":2,"status":1}}]""")));
            Assert.Equal(1, (await AskAsync(root, token!, HttpMethod.Get, $"{features}/{dirty}/query?where=1%3D1&returnCountOnly=true&f=json")).GetProperty("count").GetInt32());
            JsonElement valid = await AskAsync(root, token!, HttpMethod.Post, $"{network}/validateNetworkTopology", Form());
            Assert.Equal(0, valid.GetProperty("dirtyAreaCount").GetInt32());
            const string Stops = """{"conditionBarriers":[{"name":"Status","type":"networkAttribute","operator":"equal","value":1,"combineUsingOr":false,"isSpecificValue":true}]}""";
            Assert.Equal(6, await ReachedAsync("connected", ids[2], 1, Stops));

            // The source controls a subnetwork, whose name is written on everything it feeds.
            await AskAsync(root, token!, HttpMethod.Post, $"{network}/enableSubnetworkController", Form(("networkSourceId", $"{Devices}"),
                ("featureGlobalId", ids[0]), ("terminalId", "1"), ("subnetworkControllerName", "Source 1"), ("subnetworkName", "S1"), ("tierName", "Medium")));
            await AskAsync(root, token!, HttpMethod.Post, $"{network}/validateNetworkTopology", Form());
            await AskAsync(root, token!, HttpMethod.Post, $"{network}/updateSubnetwork",
                Form(("domainNetworkName", "Electric"), ("tierName", "Medium"), ("subnetworkName", "S1")));
            Assert.Equal(4, (await AskAsync(root, token!, HttpMethod.Get, $"{features}/1/query?where=subnetworkname%3D%27S1%27&returnCountOnly=true&f=json"))
                .GetProperty("count").GetInt32());

            // What the server writes is not a client's to edit.
            JsonElement notTheirs = await AskAsync(root, token!, HttpMethod.Post, $"{features}/{dirty}/applyEdits", Form(("deletes", "1")), may: true);
            Assert.Equal(400, notTheirs.GetProperty("error").GetProperty("code").GetInt32());

            // Taken down, the layers stay and the service says nothing of a network.
            await AskAsync(root, token!, HttpMethod.Delete, $"/admin/services/{name}/network?folder=hosted");
            Assert.False((await AskAsync(root, token!, HttpMethod.Get, $"{features}?f=json")).TryGetProperty("controllerDatasetLayers", out _));
        }
        finally
        {
            await AskAsync(root, token!, HttpMethod.Delete, $"/admin/featureservices/{name}?folder=hosted&drop=true", may: true);
        }
    }
}
