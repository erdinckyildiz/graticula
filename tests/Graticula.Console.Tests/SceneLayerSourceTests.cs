using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Console.Tests;

/// <summary>
/// ADR-270 §5.4: a scene layer made here is related to the feature layer it was made from — the Maps SDK finds it as the
/// scene layer's associated layer — and is made again from it in place, from Studio's page of the scene layer.
/// </summary>
public sealed class SceneLayerSourceTests : ConsoleTest
{
    private async Task DrawInSoftwareAsync() =>
        await Browser.CallAsync("Page.addScriptToEvaluateOnNewDocument", new
        {
            source = "(() => { const get = HTMLCanvasElement.prototype.getContext; HTMLCanvasElement.prototype.getContext = function (type, attrs) {"
                + " if (attrs && typeof attrs === 'object') attrs = { ...attrs, failIfMajorPerformanceCaveat: false };"
                + " return get.call(this, type, attrs); }; })();",
        });

    private async Task<string> MakeAsync()
    {
        (int status, string body) = await AdminAsync(
            HttpMethod.Post, "/content/scenes",
            """{"service":"ci_buildings","folder":"hosted","layer":0,"heightField":"floors","heightScale":3,"title":"zz console scene source"}""");
        Assert.True(status == 201, $"Making the scene layer answered {status}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>The scene layer says where it came from, is related to it as Service2Service, and the SDK finds it.</summary>
    [Fact]
    public async Task A_made_scene_layer_names_its_feature_layer_and_the_sdk_finds_it()
    {
        (string token, string cookie) = await SignInAsync();
        string id = await MakeAsync();

        try
        {
            (int status, string source) = await AdminAsync(HttpMethod.Get, $"/content/scenes/{id}/source");
            Assert.Equal(200, status);
            JsonElement said = JsonDocument.Parse(source).RootElement;
            Assert.Equal("hosted/ci_buildings", said.GetProperty("service").GetString());
            Assert.Equal("floors", said.GetProperty("heightField").GetString());
            Assert.True(said.GetProperty("exists").GetBoolean());

            (status, string related) = await AdminAsync(HttpMethod.Get,
                $"/sharing/rest/content/items/{id}/relatedItems?relationshipType=Service2Service&direction=reverse&f=json");
            Assert.Equal(200, status);
            JsonElement[] items = JsonDocument.Parse(related).RootElement.GetProperty("relatedItems").EnumerateArray().ToArray();
            Assert.Single(items);
            Assert.Equal("Feature Service", items[0].GetProperty("type").GetString());
            Assert.Contains("ci_buildings", items[0].GetProperty("url").GetString());

            // The Maps SDK, given the scene layer by its item, finds the feature layer through that relationship — it asks
            // for it going reverse, from the scene layer back to its origin.
            await DrawInSoftwareAsync();
            await OpenAsync($"/studio/scene.html?layer={System.Uri.EscapeDataString($"{Root}/rest/services/hosted/{id}/SceneServer")}&title=zz", token, cookie);
            await WaitForAsync("typeof scState !== 'undefined' && scState.opened === true && scState.scene.layers.length === 1"
                + " && scState.scene.layers.getItemAt(0).loadStatus === 'loaded'", "The scene layer did not open by its item.");
            Assert.Equal(id, await Browser.EvaluateAsync<string>("scState.scene.layers.getItemAt(0).portalItem?.id"));
            await WaitForAsync("!!scState.scene.layers.getItemAt(0).associatedLayer",
                "The Maps SDK found no associated feature layer for the scene layer.");
            Assert.Contains("ci_buildings", await Browser.EvaluateAsync<string>("scState.scene.layers.getItemAt(0).associatedLayer.url") ?? string.Empty);

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{id}");
        }
    }

    /// <summary>Studio's page of the scene layer says what it was made from, and Rebuild makes it again in place.</summary>
    [Fact]
    public async Task Rebuild_makes_the_scene_layer_again_in_place_from_studio()
    {
        (string token, string cookie) = await SignInAsync();
        string id = await MakeAsync();

        try
        {
            (int _, string before) = await AdminAsync(HttpMethod.Get, $"/sharing/rest/content/items/{id}?f=json");
            long modified = JsonDocument.Parse(before).RootElement.GetProperty("modified").GetInt64();

            await OpenAsync($"/studio/#/item/{id}", token, cookie);
            await WaitForAsync("!document.getElementById('docScene')?.hidden && /Made from/.test(document.getElementById('docScene').textContent)",
                "The scene layer's page did not say what it was made from.");
            Assert.Contains("hosted/ci_buildings", await Browser.EvaluateAsync<string>("document.getElementById('docScene').textContent"));
            // Made again from its layer, so a file put in by hand is not offered: the next Rebuild would overwrite it.
            Assert.False(await Browser.EvaluateAsync<bool>("!!document.getElementById('docReplace') && !document.getElementById('docReplace').hidden"),
                "A scene layer made from a layer offered Replace file beside Rebuild.");

            await Browser.EvaluateAsync<bool>("(window.__letWritesTo = ['/rebuild'], true)");
            await ClickAsync("#docSceneRebuild");
            await WaitForAsync("/was rebuilt with 8 buildings/.test(document.getElementById('docSays').textContent)", "Rebuild did not say it rebuilt the layer.");
            // ADR-277 §5.2: made from the package this server wrote, and the layer unchanged, nothing is written again.
            Assert.Contains("nothing had changed", await Browser.EvaluateAsync<string>("document.getElementById('docSays').textContent") ?? string.Empty);

            (int status, string after) = await AdminAsync(HttpMethod.Get, $"/sharing/rest/content/items/{id}?f=json");
            Assert.Equal(200, status);
            Assert.True(JsonDocument.Parse(after).RootElement.GetProperty("modified").GetInt64() > modified, "The rebuilt package did not replace the old one.");

            // Served from the new package: the scene layer still answers.
            (status, _) = await AdminAsync(HttpMethod.Get, $"/rest/services/hosted/{id}/SceneServer/layers/0?f=json");
            Assert.Equal(200, status);

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{id}");
        }
    }

    /// <summary>A package uploaded rather than made here has no source, and Rebuild is refused with the reason.</summary>
    [Fact]
    public async Task A_package_not_made_here_has_no_source_to_rebuild_from()
    {
        string id = await MakeAsync();

        try
        {
            // Its source removed, it is a package like any uploaded one.
            (string token, _) = await SignInAsync();
            using HttpRequestMessage remove = new(HttpMethod.Post, new System.Uri($"{Root}/sharing/rest/content/users/ci/items/{id}/removeResources"))
            {
                Content = new FormUrlEncodedContent(new System.Collections.Generic.Dictionary<string, string>
                {
                    ["resource"] = "graticula/scene-source.json", ["f"] = "json",
                }),
            };
            remove.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage removed = await Http.SendAsync(remove);
            string said = await removed.Content.ReadAsStringAsync();
            Assert.True(removed.IsSuccessStatusCode && !said.Contains("\"error\""), $"removeResources answered {(int)removed.StatusCode}: {said}");

            int status;

            (status, string refused) = await AdminAsync(HttpMethod.Post, $"/content/scenes/{id}/rebuild");
            Assert.Equal(409, status);
            Assert.Contains("not made by this server", refused);
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{id}");
        }
    }

    /// <summary>
    /// ADR-277: a scene layer whose owner asked is made again on its own after its layer changes — Enterprise's scheduled
    /// rebuild — and Studio's page says when it was and with how many features.
    /// </summary>
    [Fact]
    public async Task A_scene_layer_is_rebuilt_on_its_own_after_its_layer_changes()
    {
        (string token, string cookie) = await SignInAsync();
        string editable = (Environment.GetEnvironmentVariable("GRATICULA_TEST_EDITABLE") ?? "hosted/ci_editable").Trim('/');
        string folder = editable.Contains('/') ? editable[..editable.IndexOf('/')] : string.Empty;
        string name = editable[(editable.IndexOf('/') + 1)..];
        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/scenes",
            JsonSerializer.Serialize(new { service = name, folder, layer = 0, title = "zz console scene auto rebuild" }));
        Assert.True(status == 201, $"Making the point scene layer answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
        long added = 0;

        try
        {
            await OpenAsync($"/studio/#/item/{id}", token, cookie);
            await WaitForAsync("!!document.getElementById('docSceneAuto')", "The scene layer's page offered no automatic rebuild.");
            await Browser.EvaluateAsync<bool>("(window.__letWritesTo = ['/source'], true)");
            await ClickAsync("#docSceneAuto");
            await WaitForAsync("/rebuilt on its own when the layer changes/.test(document.getElementById('docSays').textContent)",
                "Turning the automatic rebuild on was not said.");

            (status, string source) = await AdminAsync(HttpMethod.Get, $"/content/scenes/{id}/source");
            Assert.Equal(200, status);
            Assert.True(JsonDocument.Parse(source).RootElement.GetProperty("autoRebuild").GetBoolean());

            // The layer changes: one point more.
            using (HttpRequestMessage edit = new(HttpMethod.Post, new Uri($"{Root}/rest/services/{editable}/FeatureServer/0/applyEdits"))
            {
                Content = new FormUrlEncodedContent(new System.Collections.Generic.Dictionary<string, string>
                {
                    ["adds"] = "[{\"geometry\":{\"x\":29.01,\"y\":41.01,\"spatialReference\":{\"wkid\":4326}},\"attributes\":{\"label\":\"zz auto rebuild\"}}]",
                    ["f"] = "json",
                }),
            })
            {
                edit.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage edited = await Http.SendAsync(edit);
                JsonElement result = JsonDocument.Parse(await edited.Content.ReadAsStringAsync()).RootElement.GetProperty("addResults")[0];
                Assert.True(result.GetProperty("success").GetBoolean(), result.GetRawText());
                added = result.GetProperty("objectId").GetInt64();
            }

            // The sweep looks every few seconds on a test server (Graticula:SceneRebuildSeconds); allow it a minute.
            JsonElement automatic = default;
            for (int waited = 0; waited < 60; waited++)
            {
                (_, source) = await AdminAsync(HttpMethod.Get, $"/content/scenes/{id}/source");
                if (JsonDocument.Parse(source).RootElement.TryGetProperty("lastAutomatic", out automatic) && automatic.ValueKind == JsonValueKind.Object)
                {
                    break;
                }

                await Task.Delay(1000);
            }

            Assert.True(automatic.ValueKind == JsonValueKind.Object, "The scene layer was not rebuilt on its own within a minute of its layer changing.");
            Assert.True(automatic.GetProperty("made").GetBoolean(), automatic.GetRawText());

            await OpenAsync($"/studio/#/item/{id}", token, cookie);
            await WaitForAsync("/Last rebuilt on its own/.test(document.getElementById('docSceneAutomatic')?.textContent || '')",
                "Studio's page did not say the scene layer was rebuilt on its own.");
            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            if (added > 0)
            {
                using HttpRequestMessage undo = new(HttpMethod.Post, new Uri($"{Root}/rest/services/{editable}/FeatureServer/0/applyEdits"))
                {
                    Content = new FormUrlEncodedContent(new System.Collections.Generic.Dictionary<string, string> { ["deletes"] = added.ToString(System.Globalization.CultureInfo.InvariantCulture), ["f"] = "json" }),
                };
                undo.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage _ = await Http.SendAsync(undo);
            }

            await AdminAsync(HttpMethod.Delete, $"/content/documents/{id}");
        }
    }
    /// <summary>
    /// ADR-276 condition 3: Edit, in a scene holding a scene layer its owner made here, edits the layer it was made from,
    /// kept out of the scene's own list, and offers to rebuild the scene layer after an edit.
    /// </summary>
    [Fact]
    public async Task A_scene_layer_is_edited_through_its_features_and_rebuilt_from_the_scene()
    {
        (string token, string cookie) = await SignInAsync();
        string editable = (Environment.GetEnvironmentVariable("GRATICULA_TEST_EDITABLE") ?? "hosted/ci_editable").Trim('/');
        string folder = editable.Contains('/') ? editable[..editable.IndexOf('/')] : string.Empty;
        string name = editable[(editable.IndexOf('/') + 1)..];
        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/scenes",
            JsonSerializer.Serialize(new { service = name, folder, layer = 0, title = "zz console scene edit through" }));
        Assert.True(status == 201, $"Making the point scene layer answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await DrawInSoftwareAsync();
            await OpenAsync($"/studio/scene.html?layer={System.Uri.EscapeDataString($"{Root}/rest/services/hosted/{id}/SceneServer")}&title=zz", token, cookie);
            await WaitForAsync("typeof scState !== 'undefined' && scState.opened === true && scState.scene.layers.length === 1"
                + " && scState.scene.layers.getItemAt(0).loadStatus === 'loaded'", "The scene layer did not open.");
            await WaitForAsync("!!document.querySelector('#tools [data-group=edit]') && !document.querySelector('#tools [data-group=edit]').hidden",
                "A scene layer made from an editable layer did not offer Edit to its owner.");
            await Browser.EvaluateAsync<bool>("(window.__letWritesTo = ['/applyEdits', '/rebuild'], true)");
            await ClickAsync("#tools [data-group=edit]");
            await WaitForAsync("scState.tool === 'edit' && !!document.querySelector('#toolPanel .sc-tool')", "Edit did not open the editor.");
            Assert.True(await Browser.EvaluateAsync<bool>("scState.tools.edit.layerInfos.some(i => i.enabled && i.layer.scSourceOf === scState.scene.layers.getItemAt(0))"),
                "The editor was not offered the scene layer's own feature layer.");
            Assert.True(await Browser.EvaluateAsync<bool>("document.querySelectorAll('#layerList > li').length === 1"),
                "The editor's feature layer was listed among the scene's layers: " + await Browser.EvaluateAsync<string>("[...document.querySelectorAll('#layerList > li')].map(li => li.dataset.layer + ':' + li.textContent.trim().slice(0, 60)).join(' | ')"));

            await Browser.EvaluateAsync<bool>("(Promise.resolve().then(() => { const l = scLeaves(true).find(l => l.scSourceOf);"
                + " return l.applyEdits({ addFeatures: [{ geometry: { x: 29.02, y: 41.02, spatialReference: { wkid: 4326 } }, attributes: { label: 'zz edit through' } }] }); })"
                + ".then(r => window.__edited = r.addFeatureResults[0], e => window.__edited = { error: e.message }), true)");
            await WaitForAsync("!!window.__edited", "The edit was not answered.");
            Assert.True(await Browser.EvaluateAsync<bool>("!window.__edited.error && window.__edited.objectId > 0"),
                "The edit through the scene layer was refused: " + await Browser.EvaluateAsync<string>("JSON.stringify(window.__edited)"));

            await WaitForAsync("!!document.querySelector('#toolPanel [data-rebuild] button')", "No rebuild was offered after the edit.");
            await ClickAsync("#toolPanel [data-rebuild] button");
            await WaitForAsync("/was rebuilt/.test(document.querySelector('#toolPanel [data-rebuild]').textContent)",
                "The scene layer was not rebuilt from the scene: " + await Browser.EvaluateAsync<string>("document.querySelector('#toolPanel [data-rebuild]')?.textContent || ''"));
            await WaitForAsync("scLeaves().length === 1 && !!scLeaves()[0].customParameters?.built && scLeaves()[0].loadStatus === 'loaded'",
                "The rebuilt scene layer was not put back in its place.");
            Assert.True(await Browser.EvaluateAsync<bool>("scState.tool === 'edit' && scLeaves(true).find(l => l.scSourceOf).scSourceOf === scLeaves()[0]"),
                "Edit did not stay open on the rebuilt scene layer.");

            await Browser.EvaluateAsync<bool>("(scLeaves(true).find(l => l.scSourceOf).applyEdits({ deleteFeatures: [{ objectId: window.__edited.objectId }] })"
                + ".then(r => window.__removed = r.deleteFeatureResults[0]), true)");
            await WaitForAsync("!!window.__removed && !window.__removed.error", "The feature the test added was not removed.");

            await ClickAsync("#tools [data-group=edit]");
            await WaitForAsync("scState.tool === null && !scLeaves(true).some(l => l.scSourceOf)", "Closing Edit left the feature layer in the scene.");
            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{id}");
        }
    }
    /// <summary>
    /// ADR-280: a 3D object layer is created from the scene with its scene layer; the Maps SDK places a model in it through
    /// the scene layer, the server keeps it and says it changed, Rebuild puts it in the scene layer, and deleting it takes
    /// it out again.
    /// </summary>
    [Fact(Skip = "ADR-366 condition 3: placing a 3D model from the browser was the ArcGIS Maps SDK's Mesh, and is not built on CesiumJS")]
    public async Task A_3d_object_layer_takes_a_model_from_the_scene_and_its_scene_layer_is_rebuilt_with_it()
    {
        (string token, string cookie) = await SignInAsync();
        string? meshId = null, sceneId = null;
        try
        {
            await DrawInSoftwareAsync();
            await OpenAsync("/studio/scene.html", token, cookie);
            await WaitForAsync("typeof scState !== 'undefined' && scState.opened === true", "The scene viewer did not open.");
            await Browser.EvaluateAsync<bool>("(window.__letWritesTo = ['/content/meshes', '/applyEdits', '/uploadAssets', '/rebuild'], true)");
            await Browser.EvaluateAsync<bool>("(document.getElementById('createLayer').open = true, document.getElementById('createName').value = 'zz_models',"
                + " document.getElementById('createKind').value = 'mesh', true)");
            await ClickAsync("#createGo");
            await WaitForAsync("scLeaves().length === 1 && scLeaves()[0].loadStatus === 'loaded' && !!scLeaves()[0].scSource?.mesh",
                "Creating a 3D object layer did not add its scene layer: " + await Browser.EvaluateAsync<string>("document.getElementById('addSaid').textContent"));
            meshId = await Browser.EvaluateAsync<string>("scLeaves()[0].scSource.mesh");
            sceneId = await Browser.EvaluateAsync<string>("scLeaves()[0].scSource.id");

            (int status, string layer) = await AdminAsync(HttpMethod.Get, $"/rest/services/meshes/{meshId}/FeatureServer/0?f=json");
            Assert.Equal(200, status);
            Assert.Equal("esriGeometryMultiPatch", JsonDocument.Parse(layer).RootElement.GetProperty("geometryType").GetString());

            // The SDK finds the 3D object layer from the scene layer's item, as a mesh layer it can edit.
            await WaitForAsync("!!scLeaves()[0].associatedLayer && scLeaves()[0].associatedLayer.loaded && scLeaves()[0].associatedLayer.geometryType === 'mesh'",
                "The Maps SDK did not find the 3D object layer behind the scene layer.");
            await WaitForAsync("scState.tool === 'edit'", "Edit was not opened on the new layer.");
            Assert.True(await Browser.EvaluateAsync<bool>("scState.tools.edit.layerInfos.some(i => i.enabled && i.layer === scLeaves()[0])"),
                "The editor was not offered the 3D object layer's scene layer.");
            // ADR-280 condition 5: the Editor's Create list offers the layer, from its template, for a person to place a model.
            await WaitForAsync("/Create features[\\s\\S]*zz_models/.test(document.getElementById('toolPanel').innerText)",
                "The Editor offered nothing to create in the 3D object layer.");

            // A 10 by 20 by 10 m box placed through the scene layer, as the SDK's editor places a model.
            await Browser.EvaluateAsync<bool>("(scRequire(['esri/geometry/Mesh', 'esri/geometry/Point', 'esri/Graphic']).then(([Mesh, Point, Graphic]) => {"
                + " const mesh = Mesh.createBox(new Point({ longitude: 29.01, latitude: 41.01, z: 0 }), { size: { width: 10, height: 20, depth: 10 } });"
                + " return scLeaves()[0].applyEdits({ addFeatures: [new Graphic({ geometry: mesh, attributes: { name: 'zz box' } })] }); })"
                + ".then(r => window.__placed = r.addFeatureResults[0], e => window.__placed = { error: e.message }), true)");
            await WaitForAsync("!!window.__placed", "Placing the model was not answered.");
            Assert.True(await Browser.EvaluateAsync<bool>("!window.__placed.error && window.__placed.objectId > 0"),
                "The model was refused: " + await Browser.EvaluateAsync<string>("JSON.stringify(window.__placed)"));

            (status, string features) = await AdminAsync(HttpMethod.Get, $"/rest/services/meshes/{meshId}/FeatureServer/0/query3D?where=1%3D1&outFields=*&f=json");
            Assert.Equal(200, status);
            JsonElement feature = JsonDocument.Parse(features).RootElement.GetProperty("features")[0];
            Assert.Equal("zz box", feature.GetProperty("attributes").GetProperty("name").GetString());
            Assert.Equal(29.01, feature.GetProperty("attributes").GetProperty("ESRI3DO_OX").GetDouble(), 6);
            Assert.Equal(1, feature.GetProperty("assetMaps").GetArrayLength());
            Assert.Equal(20, feature.GetProperty("geometry").GetProperty("zmax").GetDouble() - feature.GetProperty("geometry").GetProperty("zmin").GetDouble(), 1);

            string gens = Uri.EscapeDataString("[{\"id\":0,\"serverGen\":1}]");
            (status, string changes) = await AdminAsync(HttpMethod.Get,
                $"/rest/services/meshes/{meshId}/FeatureServer/extractChanges?layers=%5B0%5D&layerServerGens={gens}&returnIdsOnly=true&f=json");
            Assert.Equal(200, status);
            Assert.Equal(1, JsonDocument.Parse(changes).RootElement.GetProperty("edits")[0].GetProperty("objectIds").GetProperty("adds").GetArrayLength());

            // Rebuild: the scene layer holds the box.
            (status, string rebuilt) = await AdminAsync(HttpMethod.Post, $"/content/scenes/{sceneId}/rebuild");
            Assert.True(status == 200, rebuilt);
            Assert.Equal(1, JsonDocument.Parse(rebuilt).RootElement.GetProperty("features").GetInt32());
            (status, string page) = await AdminAsync(HttpMethod.Get, $"/rest/services/hosted/{sceneId}/SceneServer/layers/0/nodepages/0?f=json");
            Assert.Equal(200, status);
            Assert.True(JsonDocument.Parse(page).RootElement.GetProperty("nodes").GetArrayLength() >= 2, "The rebuilt scene layer has no node holding the model.");

            // Deleted through the scene layer, by its GlobalID, and gone from the store.
            await Browser.EvaluateAsync<bool>("(scLeaves()[0].applyEdits({ deleteFeatures: [{ objectId: window.__placed.objectId, globalId: window.__placed.globalId }] })"
                + ".then(r => window.__gone = r.deleteFeatureResults[0], e => window.__gone = { error: e.message }), true)");
            await WaitForAsync("!!window.__gone", "Deleting the model was not answered.");
            Assert.True(await Browser.EvaluateAsync<bool>("!window.__gone.error"), await Browser.EvaluateAsync<string>("JSON.stringify(window.__gone)"));
            (status, string count) = await AdminAsync(HttpMethod.Get, $"/rest/services/meshes/{meshId}/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json");
            Assert.Equal(0, JsonDocument.Parse(count).RootElement.GetProperty("count").GetInt32());
            NothingWentWrong(await PageErrorsAsync());

            // Its item in Studio: a page like any item's, naming what it is.
            await OpenAsync($"/studio/#/item/{meshId}", token, cookie);
            await WaitForAsync("/zz_models/.test(document.body.innerText)", "Studio did not open the 3D object layer's item.");
            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            if (sceneId is not null) await AdminAsync(HttpMethod.Delete, $"/content/documents/{sceneId}");
            if (meshId is not null) await AdminAsync(HttpMethod.Delete, $"/content/documents/{meshId}");
        }
    }
    /// <summary>
    /// ADR-280 condition 1's rest and ADR-276 condition 1: a model placed in a 3D object layer through its scene layer is
    /// drawn by the Maps SDK before any rebuild, over a cache that does not hold it; moved, it is drawn where it was moved
    /// to and not where it was; and Rebuild puts it in the scene layer at its new place.
    /// </summary>
    /// <remarks>
    /// <b>Drawn</b> is the SDK's own hit test at the model's place on the screen: it answers a feature of the scene layer
    /// only where one is drawn there. The scene layer is empty when it is made, so a hit before Rebuild is the edit drawn
    /// over the cache.
    /// </remarks>
    [Fact(Skip = "ADR-366 condition 3: placing a 3D model from the browser was the ArcGIS Maps SDK's Mesh, and is not built on CesiumJS")]
    public async Task A_model_is_drawn_before_a_rebuild_and_moved_into_its_scene_layer()
    {
        (string token, string cookie) = await SignInAsync();
        string? meshId = null, sceneId = null;
        try
        {
            await DrawInSoftwareAsync();
            await OpenAsync("/studio/scene.html", token, cookie);
            await WaitForAsync("typeof scState !== 'undefined' && scState.opened === true", "The scene viewer did not open.");
            await Browser.EvaluateAsync<bool>("(window.__letWritesTo = ['/content/meshes', '/applyEdits', '/uploadAssets', '/rebuild'], true)");
            await Browser.EvaluateAsync<bool>("(document.getElementById('createLayer').open = true, document.getElementById('createName').value = 'zz_drawn',"
                + " document.getElementById('createKind').value = 'mesh', true)");
            await ClickAsync("#createGo");
            await WaitForAsync("scLeaves().length === 1 && scLeaves()[0].loadStatus === 'loaded' && !!scLeaves()[0].scSource?.mesh",
                "Creating a 3D object layer did not add its scene layer: " + await Browser.EvaluateAsync<string>("document.getElementById('addSaid').textContent"));
            meshId = await Browser.EvaluateAsync<string>("scLeaves()[0].scSource.mesh");
            sceneId = await Browser.EvaluateAsync<string>("scLeaves()[0].scSource.id");
            await WaitForAsync("!!scLeaves()[0].associatedLayer && scLeaves()[0].associatedLayer.loaded", "The SDK did not find the 3D object layer.");

            // Close above the place, looking down at an angle, with nothing in the way.
            await Browser.EvaluateAsync<bool>("scState.view.goTo({ center: [29.0105, 41.01], zoom: 19, tilt: 30 }, { animate: false }).then(() => true)");

            // Whether the scene layer draws a feature at a longitude and latitude, 10 m up: the SDK's own hit test, asked
            // until it says so or twenty seconds pass (the view draws asynchronously).
            const string DrawnAt = "(async (lon, lat, want) => { const [Point] = await scRequire(['esri/geometry/Point']); const layer = scLeaves()[0];"
                + " for (let i = 0; i < 100; i++) { await new Promise(r => setTimeout(r, 200)); if (scState.view.updating) continue;"
                + " const at = scState.view.toScreen(new Point({ longitude: lon, latitude: lat, z: 10 })); if (!at) continue;"
                + " const hit = await scState.view.hitTest(at); const drawn = hit.results.some(r => r.graphic && r.graphic.layer === layer);"
                + " if (drawn === want) return drawn; } return !want; })";

            Assert.False(await Browser.EvaluateAsync<bool>($"{DrawnAt}(29.01, 41.01, false)"), "The empty scene layer drew something at the model's place.");

            // A 10 by 20 by 10 m box placed through the scene layer, as the SDK's editor places a model.
            await Browser.EvaluateAsync<bool>("(scRequire(['esri/geometry/Mesh', 'esri/geometry/Point', 'esri/Graphic']).then(([Mesh, Point, Graphic]) => {"
                + " const mesh = Mesh.createBox(new Point({ longitude: 29.01, latitude: 41.01, z: 0 }), { size: { width: 10, height: 20, depth: 10 } });"
                + " return scLeaves()[0].applyEdits({ addFeatures: [new Graphic({ geometry: mesh, attributes: { name: 'zz drawn' } })] }); })"
                + ".then(r => window.__placed = r.addFeatureResults[0], e => window.__placed = { error: e.message }), true)");
            await WaitForAsync("!!window.__placed", "Placing the model was not answered.");
            Assert.True(await Browser.EvaluateAsync<bool>("!window.__placed.error && window.__placed.objectId > 0"),
                "The model was refused: " + await Browser.EvaluateAsync<string>("JSON.stringify(window.__placed)"));

            // Drawn at once, from the edit, though the scene layer's cache holds nothing.
            Assert.True(await Browser.EvaluateAsync<bool>($"{DrawnAt}(29.01, 41.01, true)"),
                "The placed model was not drawn over the cache before a rebuild.");

            // Moved about 85 m east, as the editor moves a model: the same feature, its geometry placed anew.
            await Browser.EvaluateAsync<bool>("(scRequire(['esri/geometry/Mesh', 'esri/geometry/Point', 'esri/Graphic']).then(([Mesh, Point, Graphic]) => {"
                + " const mesh = Mesh.createBox(new Point({ longitude: 29.011, latitude: 41.01, z: 0 }), { size: { width: 10, height: 20, depth: 10 } });"
                + " return scLeaves()[0].applyEdits({ updateFeatures: [new Graphic({ geometry: mesh, attributes: { objectid: window.__placed.objectId, globalid: window.__placed.globalId, name: 'zz moved' } })] }); })"
                + ".then(r => window.__moved = r.updateFeatureResults[0], e => window.__moved = { error: e.message }), true)");
            await WaitForAsync("!!window.__moved", "Moving the model was not answered.");
            Assert.True(await Browser.EvaluateAsync<bool>("!window.__moved.error"), "The move was refused: " + await Browser.EvaluateAsync<string>("JSON.stringify(window.__moved)"));

            (int status, string features) = await AdminAsync(HttpMethod.Get, $"/rest/services/meshes/{meshId}/FeatureServer/0/query3D?where=1%3D1&outFields=*&f=json");
            Assert.Equal(200, status);
            JsonElement feature = JsonDocument.Parse(features).RootElement.GetProperty("features")[0];
            Assert.Equal("zz moved", feature.GetProperty("attributes").GetProperty("name").GetString());
            JsonElement box = feature.GetProperty("geometry");
            double middle = (box.GetProperty("xmin").GetDouble() + box.GetProperty("xmax").GetDouble()) / 2;
            Assert.True(Math.Abs(middle - 29.011) < 0.0002, $"The moved model's extent is centred at {middle}, not near 29.011: {box.GetRawText()}");

            // The move brought a new asset map and no delete of the old: the feature keeps one, the new.
            Assert.Equal(1, feature.GetProperty("assetMaps").GetArrayLength());

            // Measured 2026-11-20 on SDK 5.2: a moved model is not drawn where it was. Nor is it drawn where it went until
            // the scene layer is rebuilt (twenty seconds of hit tests found nothing there, and the SDK asked the server for
            // nothing after the update), so that half is recorded in ADR-280 rather than asserted.
            Assert.False(await Browser.EvaluateAsync<bool>($"{DrawnAt}(29.01, 41.01, false)"), "The moved model was still drawn where it had been.");

            // Rebuild: the scene layer holds the model at its new place.
            (status, string rebuilt) = await AdminAsync(HttpMethod.Post, $"/content/scenes/{sceneId}/rebuild");
            Assert.True(status == 200, rebuilt);
            Assert.Equal(1, JsonDocument.Parse(rebuilt).RootElement.GetProperty("features").GetInt32());
            (status, string page) = await AdminAsync(HttpMethod.Get, $"/rest/services/hosted/{sceneId}/SceneServer/layers/0/nodepages/0?f=json");
            Assert.Equal(200, status);
            double[] centres = [.. JsonDocument.Parse(page).RootElement.GetProperty("nodes").EnumerateArray()
                .Select(n => n.GetProperty("obb").GetProperty("center")[0].GetDouble())];
            Assert.True(centres.Length >= 2 && centres.All(x => Math.Abs(x - 29.011) < 0.0002),
                $"The rebuilt scene layer's nodes are not centred at the moved model: {string.Join(", ", centres)}");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            if (sceneId is not null) await AdminAsync(HttpMethod.Delete, $"/content/documents/{sceneId}");
            if (meshId is not null) await AdminAsync(HttpMethod.Delete, $"/content/documents/{meshId}");
        }
    }

    /// <summary>
    /// ADR-282 and ADR-283: a 3D object layer converts a model it is given as OBJ, COLLADA, FBX, IFC or USD to glb, keeps it under the hash of what was uploaded,
    /// and places it by an asset map naming that hash; a file the converter cannot read is refused with its reason.
    /// </summary>
    [Fact]
    public async Task A_3d_object_layer_converts_obj_collada_and_fbx_models_and_refuses_one_it_cannot_read()
    {
        (string token, _) = await SignInAsync();
        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/meshes", """{"title":"zz_converted"}""");
        Assert.True(status == 201, body);
        JsonElement made = JsonDocument.Parse(body).RootElement;
        string meshId = made.GetProperty("id").GetString()!, sceneId = made.GetProperty("scene").GetProperty("id").GetString()!;
        string root = $"/rest/services/meshes/{meshId}/FeatureServer";

        async Task<JsonElement> PostAsync(string path, System.Collections.Generic.Dictionary<string, string> form)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{Root}{path}")) { Content = new FormUrlEncodedContent(form) };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage response = await Http.SendAsync(request);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        }

        try
        {
            (status, string layer) = await AdminAsync(HttpMethod.Get, $"{root}/0?f=json");
            Assert.Contains("3D_obj", JsonDocument.Parse(layer).RootElement.GetProperty("infoFor3D").GetProperty("editFormats").GetRawText(), StringComparison.Ordinal);

            // A 10 × 20 × 4 m box, written by hand as OBJ.
            const string Obj = "v -5 0 -2\nv 5 0 -2\nv 5 20 -2\nv -5 20 -2\nv -5 0 2\nv 5 0 2\nv 5 20 2\nv -5 20 2\n"
                + "f 1 3 2\nf 1 4 3\nf 5 6 7\nf 5 7 8\nf 1 5 8\nf 1 8 4\nf 2 3 7\nf 2 7 6\nf 4 8 7\nf 4 7 3\nf 1 2 6\nf 1 6 5\n";
            byte[] obj = Encoding.ASCII.GetBytes(Obj);
            string sourceHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(obj));
            JsonElement uploaded = await PostAsync($"{root}/0/uploadAssets", new()
            {
                ["assets"] = JsonSerializer.Serialize(new[] { new { assetType = "3D_obj", assetData = Convert.ToBase64String(obj) } }), ["f"] = "json",
            });
            JsonElement result = uploaded.GetProperty("uploadResults")[0];
            Assert.True(result.GetProperty("success").GetBoolean(), result.GetRawText());
            Assert.Equal(sourceHash, result.GetProperty("assetHash").GetString());

            string gid = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}";
            JsonElement edited = await PostAsync($"{root}/0/applyEdits", new()
            {
                ["useGlobalIds"] = "true", ["f"] = "json",
                ["adds"] = JsonSerializer.Serialize(new[] { new { attributes = new Dictionary<string, object> { ["globalid"] = gid, ["name"] = "zz obj", ["ESRI3DO_OX"] = 29.02, ["ESRI3DO_OY"] = 41.02, ["ESRI3DO_OZ"] = 0.0 } } }),
                ["assetMaps"] = JsonSerializer.Serialize(new { adds = new[] { new { globalId = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}", parentGlobalId = gid, assetName = "box.glb", assetHash = sourceHash } } }),
            });
            Assert.True(edited.GetProperty("addResults")[0].GetProperty("success").GetBoolean(), edited.GetRawText());

            (status, string features) = await AdminAsync(HttpMethod.Get, $"{root}/0/query?where=1%3D1&f=json");
            JsonElement geometry = JsonDocument.Parse(features).RootElement.GetProperty("features")[0].GetProperty("geometry");
            Assert.Equal(20, geometry.GetProperty("zmax").GetDouble() - geometry.GetProperty("zmin").GetDouble(), 1);

            (status, string rebuilt) = await AdminAsync(HttpMethod.Post, $"/content/scenes/{sceneId}/rebuild");
            Assert.True(status == 200, rebuilt);
            Assert.Equal(1, JsonDocument.Parse(rebuilt).RootElement.GetProperty("features").GetInt32());

            // COLLADA and FBX (ASCII) are converted by the same path (ADR-282 condition 1): the same box, in each — the FBX's
            // a hundredth the size, since it declares centimetres and is converted to metres (ADR-282 §5.5,
            // AnFbxIsConvertedToMetresTests).
            DirectoryInfo? repository = new(AppContext.BaseDirectory);
            while (repository is not null && repository.GetFiles("*.sln").Length == 0) repository = repository.Parent;
            // IFC by IfcConvert and USD, as text and zipped, by usd2glb (ADR-283 conditions 2 and 3): our own wall and box.
            string editFormats = JsonDocument.Parse(layer).RootElement.GetProperty("infoFor3D").GetProperty("editFormats").GetRawText();
            foreach (string offered in new[] { "3D_ifc", "3D_usda", "3D_usdz" })
            {
                Assert.True(editFormats.Contains(offered, StringComparison.Ordinal), $"{offered} is not offered: {editFormats}");
            }

            foreach ((string type, string file) in new[] { ("3D_dae", "box.dae"), ("3D_fbx", "box-ascii.fbx"), ("3D_ifc", "wall.ifc"), ("3D_usda", "box.usda"), ("3D_usdz", "box.usdz") })
            {
                byte[] model = File.ReadAllBytes(Path.Combine(repository!.FullName, "tests", "Graticula.Console.Tests", "corpus", file));
                JsonElement converted = (await PostAsync($"{root}/0/uploadAssets", new()
                {
                    ["assets"] = JsonSerializer.Serialize(new[] { new { assetType = type, assetData = Convert.ToBase64String(model) } }), ["f"] = "json",
                })).GetProperty("uploadResults")[0];
                Assert.True(converted.GetProperty("success").GetBoolean(), $"{file}: {converted.GetRawText()}");
                Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(model)), converted.GetProperty("assetHash").GetString());
            }

            JsonElement refused = (await PostAsync($"{root}/0/uploadAssets", new()
            {
                ["assets"] = JsonSerializer.Serialize(new[] { new { assetType = "3D_fbx", assetData = Convert.ToBase64String(Encoding.ASCII.GetBytes("not a model at all")) } }), ["f"] = "json",
            })).GetProperty("uploadResults")[0];
            Assert.False(refused.GetProperty("success").GetBoolean());
            Assert.Contains("could not be converted", refused.GetProperty("error").GetProperty("description").GetString() ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{sceneId}");
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{meshId}");
        }
    }

    /// <summary>
    /// ADR-282 condition 2's run with real models (2026-12-09): a model inside the 64 MB a model may be, but above
    /// Kestrel's default request body of 30,000,000 bytes, is kept both ways it may come — inline as base64 assetData,
    /// and as an upload item sent whole — where both were cut off with an unhandled exception, a dropped connection
    /// instead of an answer. A 32 MB glb of our own: its base64 is 43 MB.
    /// </summary>
    [Fact]
    public async Task A_model_above_the_default_request_body_is_kept_inline_and_as_an_upload_item()
    {
        (string token, _) = await SignInAsync();
        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/meshes", """{"title":"zz_large_model"}""");
        Assert.True(status == 201, body);
        JsonElement made = JsonDocument.Parse(body).RootElement;
        string meshId = made.GetProperty("id").GetString()!, sceneId = made.GetProperty("scene").GetProperty("id").GetString()!;
        string root = $"/rest/services/meshes/{meshId}/FeatureServer";

        async Task<(int Status, string Body)> SendAsync(string path, HttpContent content)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"{Root}{path}")) { Content = content };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage response = await Http.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        try
        {
            byte[] glb = LargeGlb(2_000_000);
            Assert.True(glb.Length > 30_000_000, $"the model is {glb.Length:N0} bytes, not above Kestrel's default");
            string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(glb));

            using MultipartFormDataContent whole = new() { { new ByteArrayContent(glb), "file", "large.glb" } };
            (status, body) = await SendAsync($"{root}/uploads/upload", whole);
            Assert.True(status == 200, $"{status}: {body}");
            string item = JsonDocument.Parse(body).RootElement.GetProperty("item").GetProperty("itemID").GetString()!;

            (status, body) = await SendAsync($"{root}/0/uploadAssets", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["assets"] = JsonSerializer.Serialize(new[] { new { assetType = "3D_glb", assetUploadId = item } }), ["f"] = "json",
            }));
            JsonElement byItem = JsonDocument.Parse(body).RootElement.GetProperty("uploadResults")[0];
            Assert.True(byItem.GetProperty("success").GetBoolean(), byItem.GetRawText());
            Assert.Equal(hash, byItem.GetProperty("assetHash").GetString());

            (status, body) = await SendAsync($"{root}/0/uploadAssets", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["assets"] = JsonSerializer.Serialize(new[] { new { assetType = "3D_glb", assetData = Convert.ToBase64String(glb) } }), ["f"] = "json",
            }));
            Assert.True(status == 200, $"{status}: {body[..Math.Min(body.Length, 300)]}");
            JsonElement inline = JsonDocument.Parse(body).RootElement.GetProperty("uploadResults")[0];
            Assert.True(inline.GetProperty("success").GetBoolean(), inline.GetRawText());
            Assert.Equal(hash, inline.GetProperty("assetHash").GetString());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{sceneId}");
            await AdminAsync(HttpMethod.Delete, $"/content/documents/{meshId}");
        }
    }

    private static readonly int[] LargeRoot = [0];
    private static readonly double[] LargeMin = [0, 0, 0];
    private static readonly double[] LargeMax = [100, 10, 100];

    /// <summary>A glb of <paramref name="vertices"/> points on a 100 m square, every three of them a triangle, indexed.</summary>
    private static byte[] LargeGlb(int vertices)
    {
        vertices -= vertices % 3;
        byte[] bin = new byte[(vertices * 12) + (vertices * 4)];
        Random random = new(1209);
        for (int i = 0; i < vertices; i++)
        {
            BitConverter.TryWriteBytes(bin.AsSpan(i * 12), (float)(random.NextDouble() * 100));
            BitConverter.TryWriteBytes(bin.AsSpan((i * 12) + 4), (float)(random.NextDouble() * 10));
            BitConverter.TryWriteBytes(bin.AsSpan((i * 12) + 8), (float)(random.NextDouble() * 100));
            BitConverter.TryWriteBytes(bin.AsSpan((vertices * 12) + (i * 4)), (uint)i);
        }

        string json = JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            scene = 0,
            scenes = new[] { new { nodes = LargeRoot } },
            nodes = new[] { new { mesh = 0 } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 }, indices = 1 } } } },
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count = vertices, type = "VEC3", min = LargeMin, max = LargeMax },
                new { bufferView = 1, componentType = 5125, count = vertices, type = "SCALAR" },
            },
            bufferViews = new[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = vertices * 12 },
                new { buffer = 0, byteOffset = vertices * 12, byteLength = vertices * 4 },
            },
            buffers = new[] { new { byteLength = bin.Length } },
        });
        byte[] jsonChunk = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) / 4 * 4));
        using MemoryStream glb = new();
        using BinaryWriter writer = new(glb);
        writer.Write(0x46546C67u);
        writer.Write(2u);
        writer.Write((uint)(12 + 8 + jsonChunk.Length + 8 + bin.Length));
        writer.Write((uint)jsonChunk.Length);
        writer.Write(0x4E4F534Au);
        writer.Write(jsonChunk);
        writer.Write((uint)bin.Length);
        writer.Write(0x004E4942u);
        writer.Write(bin);
        return glb.ToArray();
    }

    /// <summary>
    /// ADR-280 condition 5: a person places a model with the Maps SDK's Editor — its file chosen in the browser's dialog
    /// (here, the product's own tree from the gallery), a click where it stands, and Create — and the 3D object layer
    /// keeps it with its asset map, through the upload items, the asset table and applyEdits the Editor was measured using.
    /// </summary>
    [Fact(Skip = "ADR-366 condition 3: placing a 3D model from the browser was the ArcGIS Maps SDK's Mesh, and is not built on CesiumJS")]
    public async Task A_person_places_a_model_with_the_editor_and_the_layer_keeps_it()
    {
        (string token, string cookie) = await SignInAsync();
        string? meshId = null, sceneId = null;
        try
        {
            await DrawInSoftwareAsync();
            await OpenAsync("/studio/scene.html", token, cookie);
            await WaitForAsync("typeof scState !== 'undefined' && scState.opened === true", "The scene viewer did not open.");
            await Browser.EvaluateAsync<bool>("(window.__letWritesTo = ['/content/meshes', '/uploads', '/uploadAssets', '/applyEdits'], true)");
            await Browser.EvaluateAsync<bool>("(document.getElementById('createLayer').open = true, document.getElementById('createName').value = 'zz_placed',"
                + " document.getElementById('createKind').value = 'mesh', true)");
            await ClickAsync("#createGo");
            await WaitForAsync("scLeaves().length === 1 && !!scLeaves()[0].scSource?.mesh && scState.tool === 'edit'", "The 3D object layer was not made with Edit open.");
            meshId = await Browser.EvaluateAsync<string>("scLeaves()[0].scSource.mesh");
            sceneId = await Browser.EvaluateAsync<string>("scLeaves()[0].scSource.id");
            await WaitForAsync("/Create features[\\s\\S]*zz_placed/.test(document.getElementById('toolPanel').innerText)", "The Editor offered nothing to create.");

            // The browser's file dialog, answered with the gallery's tree as the file the person chose.
            await Browser.EvaluateAsync<bool>("(HTMLInputElement.prototype.__click = HTMLInputElement.prototype.click, HTMLInputElement.prototype.click = function () {"
                + " if (this.type !== 'file') return this.__click(); const input = this;"
                + " fetch('/studio/symbols/tree.glb').then(r => r.blob()).then(b => { const dt = new DataTransfer(); dt.items.add(new File([b], 'tree.glb', { type: 'model/gltf-binary' }));"
                + " input.files = dt.files; input.dispatchEvent(new Event('change', { bubbles: true })); }); }, true)");
            await MouseClickAsync(await DeepRectAsync("c => c.tagName.toLowerCase() === 'calcite-icon' && c.getAttribute('icon') === 'upload-to'"));
            await WaitForAsync("/Click in the scene to place the model/.test(document.getElementById('toolPanel').innerText)",
                "The Editor did not take the model: " + await Browser.EvaluateAsync<string>("document.getElementById('toolPanel').innerText.slice(0, 200)"));

            // The model is made ready to show under the pointer before the view moves (measured: moved at once, the Editor
            // asked to zoom in and took no click).
            await Task.Delay(8000);
            // Close to where it will stand, and a click there.
            // Close enough that a 6 m tree is many pixels across: further out the Editor asks to zoom in and takes no click
            // (CI run 42297749160, at zoom 18 in its smaller window).
            await Browser.EvaluateAsync<bool>("(scState.view.goTo({ center: [29.01, 41.01], zoom: 21, tilt: 45 }, { animate: false }), true)");
            await WaitForAsync("/Click in the scene to place the model/.test(document.getElementById('toolPanel').innerText)",
                "Close to the place, the Editor did not ask for the click: " + await Browser.EvaluateAsync<string>("document.getElementById('toolPanel').innerText.slice(0, 200)"));
            await Task.Delay(2000);
            string view = await Browser.EvaluateAsync<string>("JSON.stringify(document.getElementById('viewDiv').getBoundingClientRect())") ?? "{}";
            const string Placed = "/\\bCreate\\b/.test(document.getElementById('toolPanel').innerText) || /Rebuild/.test(document.getElementById('toolPanel').innerText)";
            // A click the Editor does not take while its preview is still being drawn is clicked again, as a person
            // would (CI run 42302982644: one click, no form, on the runner's slower software rendering).
            // Each attempt comes to the point as a pointer does, over a few moves, waits for the view to finish drawing,
            // hovers longer than the last and lands a little aside of it (CI run 42345957498: three clicks on one point,
            // each after a single move, and none taken).
            JsonElement area = JsonDocument.Parse(view).RootElement;
            double cx = area.GetProperty("x").GetDouble() + (area.GetProperty("width").GetDouble() / 2);
            double cy = area.GetProperty("y").GetDouble() + (area.GetProperty("height").GetDouble() / 2);
            for (int attempt = 0; attempt < 5 && !await Browser.EvaluateAsync<bool>(Placed); attempt++)
            {
                double x = cx + ((attempt % 2 == 0 ? 1 : -1) * 15 * attempt), y = cy + (10 * attempt);
                for (int step = 4; step >= 0; step--)
                {
                    await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x = x - (step * 12), y = y - (step * 8) });
                    await Task.Delay(150);
                }

                for (int waited = 0; waited < 20 && await Browser.EvaluateAsync<bool>("!!scState.view.updating"); waited++)
                {
                    await Task.Delay(250);
                }

                await Task.Delay(1500 + (1000 * attempt));
                await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
                await Task.Delay(300);
                await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
                await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
                for (int waited = 0; waited < 20 && !await Browser.EvaluateAsync<bool>(Placed); waited++)
                {
                    await Task.Delay(500);
                }
            }

            Assert.True(await Browser.EvaluateAsync<bool>(Placed),
                "Placing the model did not lead to its form: " + await Browser.EvaluateAsync<string>("document.getElementById('toolPanel').innerText.slice(0, 200)"));
            string create = await DeepRectAsync("c => (c.tagName.toLowerCase() === 'calcite-button' || c.tagName.toLowerCase() === 'button') && /^\\s*Create\\s*$/.test(c.textContent || '')");
            if (create.Length > 0)
            {
                await MouseClickAsync(create);
            }

            int count = 0;
            for (int waited = 0; waited < 30 && count == 0; waited++)
            {
                (_, string answered) = await AdminAsync(HttpMethod.Get, $"/rest/services/meshes/{meshId}/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json");
                count = JsonDocument.Parse(answered).RootElement.GetProperty("count").GetInt32();
                if (count == 0)
                {
                    await Task.Delay(1000);
                }
            }

            Assert.Equal(1, count);
            (_, string features) = await AdminAsync(HttpMethod.Get, $"/rest/services/meshes/{meshId}/FeatureServer/0/query3D?where=1%3D1&outFields=*&f=json");
            JsonElement feature = JsonDocument.Parse(features).RootElement.GetProperty("features")[0];
            Assert.Equal(29.01, feature.GetProperty("attributes").GetProperty("ESRI3DO_OX").GetDouble(), 3);
            Assert.Equal(41.01, feature.GetProperty("attributes").GetProperty("ESRI3DO_OY").GetDouble(), 3);
            Assert.Equal(1, feature.GetProperty("assetMaps").GetArrayLength());
            await WaitForAsync("!!document.querySelector('#toolPanel [data-rebuild]')", "No rebuild was offered after the model was placed.");
        }
        finally
        {
            if (sceneId is not null) await AdminAsync(HttpMethod.Delete, $"/content/documents/{sceneId}");
            if (meshId is not null) await AdminAsync(HttpMethod.Delete, $"/content/documents/{meshId}");
        }
    }

    /// <summary>The rectangle of the first element in the tool panel, shadow roots included, that the test picks.</summary>
    private async Task<string> DeepRectAsync(string picks) =>
        await Browser.EvaluateAsync<string>("(() => { const pick = " + picks + "; const find = n => { for (const c of n.children || []) { if (pick(c)) return c;"
            + " const r = (c.shadowRoot && find(c.shadowRoot)) || find(c); if (r) return r; } return null; };"
            + " const el = find(document.getElementById('toolPanel')); return el ? JSON.stringify(el.getBoundingClientRect()) : ''; })()") ?? string.Empty;

    /// <summary>A person's click in the middle of a rectangle, as the browser's input sends it.</summary>
    private async Task MouseClickAsync(string rect)
    {
        Assert.False(string.IsNullOrEmpty(rect), "There was nothing to click.");
        JsonElement r = JsonDocument.Parse(rect).RootElement;
        double x = r.GetProperty("x").GetDouble() + (r.GetProperty("width").GetDouble() / 2), y = r.GetProperty("y").GetDouble() + (r.GetProperty("height").GetDouble() / 2);
        await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
        // The Editor shows the model under the pointer before it takes a click (measured).
        await Task.Delay(1500);
        await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
        await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
    }
}
