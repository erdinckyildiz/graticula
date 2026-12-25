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
/// ADR-270 §5.4: a scene layer made here is related to the feature layer it was made from — Scene Viewer finds it as the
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

    /// <summary>The scene layer says where it came from, is related to it as Service2Service, and Scene Viewer finds it.</summary>
    [Fact]
    public async Task A_made_scene_layer_names_its_feature_layer_and_scene_viewer_finds_it()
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

            // Scene Viewer, given the scene layer by its item, finds the feature layer through that relationship — it asks
            // for it going reverse, from the scene layer back to its origin.
            await DrawInSoftwareAsync();
            await OpenAsync($"/studio/scene.html?layer={System.Uri.EscapeDataString($"{Root}/rest/services/hosted/{id}/SceneServer")}&title=zz", token, cookie);
            await WaitForAsync("typeof scState !== 'undefined' && scState.opened === true && scState.scene.layers.length === 1"
                + " && scState.scene.layers.getItemAt(0).loadStatus === 'loaded'", "The scene layer did not open by its item.");
            Assert.Equal(id, await Browser.EvaluateAsync<string>("scState.scene.layers.getItemAt(0).portalItem?.id"));
            await WaitForAsync("!!scState.scene.layers.getItemAt(0).associatedLayer",
                "Scene Viewer found no associated feature layer for the scene layer.");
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
