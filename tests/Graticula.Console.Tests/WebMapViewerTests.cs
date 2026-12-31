using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Console.Tests;

/// <summary>
/// The web map viewer — ADR-079 — opened on a saved map and asked whether it ran and drew its layers.
/// </summary>
/// <remarks>
/// <para>
/// <b>The same three questions <see cref="ViewerPageTests"/> asks of the other two viewers</b>, for
/// the same reason: a page with its own script is outside <see cref="EveryScreenTests"/>, and a parse
/// error in it leaves a static header over an empty panel with nothing to say why. So: the page threw
/// nothing, and the layer list its script fills is filled.
/// </para>
/// <para>
/// <b>The map is saved through the API, not through the page.</b> This harness answers every write the
/// page makes with an empty document and never sends it, so a map saved by clicking would not exist to
/// open. Saving is asserted by <c>WebMapEndpointTests</c>; this is about opening.
/// </para>
/// <para>
/// <b>One of its layers is one nobody can read</b>, because ADR-079 §3 says such a layer is shown as
/// <em>not available to you</em> rather than hidden, and a viewer that dropped it would pass every
/// other assertion here.
/// </para>
/// </remarks>
public sealed class WebMapViewerTests : ConsoleTest
{
    /// <summary>A client of its own, because the harness keeps its own private.</summary>
    private static readonly HttpClient Reader = new(new HttpClientHandler
    {
        // The suite's server presents a self-signed certificate, as the harness's own client allows.
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    private const string LayerNames =
        "[...document.querySelectorAll('#layerList > li[data-layer] .lhead .ltitle')].map(l => l.textContent.trim())";

    [Fact]
    public async Task A_saved_map_opens_draws_its_layers_and_names_the_one_it_cannot_read()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-079 console test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "readable", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Readable layer", visibility = true, opacity = 1 },
                    new
                    {
                        id = "unreadable",
                        layerType = "ArcGISFeatureLayer",
                        url = $"{Root}/rest/services/zz_adr079_nobody/FeatureServer/0",
                        title = "Nobody's layer",
                        visibility = true,
                        opacity = 1,
                    },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);

        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");

        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);

            await WaitForAsync(
                $"{LayerNames}.length === 2",
                "The layer list never showed the map's two layers. The script either did not run or did "
                + "not reach the document.");

            // <b>Both of the viewer's waiting words, because it has two.</b> A layer that has not been
            // asked for yet says *Waiting to load…* and one being read says *Loading…* — this waited for
            // the second alone, so it returned while the first was still on the screen and the assertion
            // below read a list nothing had resolved. Caught on CI 2026-09-23, and it is a wait that was
            // passing for the wrong reason rather than a new defect.
            await WaitForAsync(
                "!/Waiting to load|Loading/.test(document.getElementById('layerList').innerText)",
                "A layer is still loading after the wait; its document was never read.");

            string[] names = await Browser.EvaluateAsync<string[]>(LayerNames) ?? [];

            // Top of the list is top of the map, which is the document's last layer.
            Assert.Equal(["Nobody's layer", "Readable layer"], names);

            string said = await Browser.EvaluateAsync<string>(
                "document.getElementById('layerList').innerText") ?? string.Empty;

            Assert.Contains("Not available to you", said, StringComparison.Ordinal);

            Assert.Equal(
                "ADR-079 console test",
                (await Browser.EvaluateAsync<string>("document.getElementById('title').textContent") ?? "").Trim());

            await WaitForAsync(
                Shown("#layerList"),
                "The layer list is in the markup and not on screen.");

            // <b>The recurring defect: a redraw drops focus to the body.</b> Moving the readable layer up
            // redraws the list; the keyboard must still be on that layer's controls. Move up is in the layer's ⋯ menu
            // (ADR-259), which opens with the keyboard on its first action.
            await ClickAsync("#layerList button[data-act=menu][data-layer=readable]");
            await WaitForAsync("!document.getElementById('menu-readable').hidden && document.getElementById('menu-readable').contains(document.activeElement)",
                "The layer's ⋯ menu did not open with the keyboard in it.");
            await Browser.EvaluateAsync<string>(
                "(() => { const b = document.querySelector('#layerList button[data-act=up][data-layer=readable]'); b.focus(); b.click(); return 'ok'; })()");

            await WaitForAsync(
                "(document.activeElement && document.activeElement.dataset.layer) === 'readable'",
                "After moving a layer the keyboard focus was not on that layer any more — the redraw dropped it.");

            // <b>Save is on screen without opening the Map tab</b> — design review 2026-09-19.
            await WaitForAsync(
                Shown("#headSave"),
                "There is no Save in the header. A reader who changed the map had nothing on screen saying "
                + "how to keep it unless they opened the Map tab.");

            // <b>Add keeps the keyboard</b> — the pressed button was disabled, and focus fell to <body>.
            await Browser.EvaluateAsync<string>("(() => { document.getElementById('addLayer').click(); return 'ok'; })()");

            // <b>The first one a person could press</b>, not the first in the document: a service whose
            // features are already on the map offers its other kinds inside a closed disclosure, and a
            // button there cannot take focus. CI's fixture put that service first; this machine's did not.
            // <b>`offsetParent` does not say so</b> — measured 2026-09-19, a button inside a closed
            // `<details>` still has one in Chrome, which is how the first repair of this test failed again
            // in CI. Being outside every closed disclosure is the test that means *on screen*.
            const string VisibleAdd =
                "[...document.querySelectorAll('#addList button[data-add]')]"
                + ".find(b => !b.closest('details:not([open])') && b.getClientRects().length > 0)";

            await WaitForAsync(
                $"!!{VisibleAdd}",
                "The Add layer list never showed a service to add.");

            await Browser.EvaluateAsync<string>(
                $"(() => {{ const b = {VisibleAdd}; b.focus(); b.click(); return 'ok'; }})()");

            await WaitForAsync(
                "document.activeElement && document.activeElement !== document.body"
                + " && document.getElementById('addList').contains(document.activeElement)"
                + " && !document.querySelector('#addList [aria-disabled=true]')",
                "After Add the keyboard focus left the list it was in — dropped to the body by a disabled button.");

            string[] failures = await PageErrorsAsync();

            Assert.True(failures.Length == 0, "webmap.html threw:\n  " + string.Join("\n  ", failures));

            // Moving a layer is an edit to the map, not a write to the server. The picture a map without one is
            // given when somebody who may change it opens it (ADR-196's fallback, 2026-10-18) is the opening's, not
            // the move's, and lands whenever the capture finishes — two runs in three caught it here.
            Assert.DoesNotContain(await WritesAsync(),
                w => !(w.StartsWith("PUT", StringComparison.Ordinal) && w.Contains("/thumbnail", StringComparison.Ordinal)));
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>
    /// A map saved from ArcGIS Pro holds each service as a group layer, and it is drawn here: the group is opened as its
    /// layers, carrying the group's opacity, and the reader is told.
    /// </summary>
    /// <remarks>Written 2026-11-05 (ADR-079 condition 1): a map Pro shared with <i>Share › Web Map</i> opened here with
    /// nothing drawn and "GroupLayer is not one this viewer draws".</remarks>
    [Fact]
    public async Task A_group_layer_from_pro_is_drawn_as_its_layers()
    {
        (string token, string cookie) = await SignInAsync();
        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "Group layer console test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new
                    {
                        id = "group", layerType = "GroupLayer", title = "From Pro", visibility = true, opacity = 0.5,
                        layers = new object[]
                        {
                            new { id = "inner", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Inner", visibility = true, opacity = 1 },
                        },
                    },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);
        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);
            await WaitForAsync("!!wmState.doc && wmLayers().length > 0 && (wmRuntime.get(wmLayers()[0]) || {}).status === 'ok'",
                "The group's feature layer was not drawn.");

            Assert.Equal(1, await Browser.EvaluateAsync<int>("wmLayers().length"));
            Assert.Equal("inner", await Browser.EvaluateAsync<string>("wmLayers()[0].id"));
            Assert.Equal(0.5, await Browser.EvaluateAsync<double>("wmLayers()[0].opacity"));
            Assert.False(await Browser.EvaluateAsync<bool>("document.getElementById('layerList').textContent.includes('not one this viewer draws')"),
                "The layer list still says the group is not drawn.");
            // Said once when it opens, and kept beside the list until the map is saved.
            await WaitForAsync("document.body.textContent.includes('Group layer “From Pro” is shown as its layer, and saving the map replaces the group with it.')",
                "The reader was not told the group was opened as its layer.");
            Assert.True(await Browser.EvaluateAsync<bool>("!document.getElementById('groupNote').hidden && document.getElementById('groupNote').textContent.includes('replaces its group layers')"),
                "The layer list does not say what saving will do to the group.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>
    /// ADR-077 condition 5: a feature layer with no pop-up is saved with one, as ArcGIS's map viewer saves it, because
    /// ArcGIS Field Maps builds its collection form from the pop-up and refused every form of a layer that had none.
    /// </summary>
    [Fact]
    public async Task A_feature_layer_without_a_popup_is_saved_with_one_for_field_apps()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-077 default pop-up",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "bare", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Bare layer", visibility = true, opacity = 1 },
                    new { id = "off", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "No pop-ups", visibility = true, opacity = 1, popupEnabled = false },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);
        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);

            await WaitForAsync("wmLayers().length === 2 && !!document.querySelector('#layerList button[data-act=select][data-layer=bare]')",
                "The map's feature layer did not reach the layer list.");
            await WaitForAsync("(() => { const r = wmRuntime.get(wmLayers()[0]); return !!(r && r.info && r.info.fields); })()",
                "The layer's fields were never read.");

            await Browser.EvaluateAsync<bool>("""
                (() => {
                  const inner = window.fetch;
                  window.__bodies = [];
                  window.fetch = (input, init) => {
                    if (init && typeof init.body === 'string') window.__bodies.push(init.body);
                    return inner(input, init);
                  };
                  wmMarkDirty();
                  return true;
                })()
                """);

            await ClickAsync("#headSave");

            await WaitForAsync("(window.__bodies || []).some(b => b.includes('operationalLayers'))", "Saving the map sent no document.");

            string sent = await Browser.EvaluateAsync<string>("window.__bodies.find(b => b.includes('operationalLayers'))") ?? "{}";
            JsonElement layers = JsonDocument.Parse(sent).RootElement.GetProperty("document").GetProperty("operationalLayers");

            JsonElement popup = layers[0].GetProperty("popupInfo");
            Assert.True(popup.GetProperty("fieldInfos").GetArrayLength() > 0, $"The default pop-up lists no fields: {popup}");
            Assert.All(popup.GetProperty("fieldInfos").EnumerateArray(), f => Assert.True(f.GetProperty("visible").GetBoolean()));

            // A layer whose pop-ups were turned off keeps them off.
            Assert.False(layers[1].TryGetProperty("popupInfo", out _), "A layer with pop-ups turned off was given one.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>ADR-104: a layer is styled in the map, saved in its document, and can become the layer's default.</summary>
    [Fact]
    public async Task A_layer_is_styled_in_the_map_and_can_become_its_default()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-104 console test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "styled", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Styled layer", visibility = true, opacity = 1 },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);

        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");

        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);

            await WaitForAsync("!!document.querySelector('#layerList button[data-act=select][data-layer=styled]')",
                "A feature layer on the map offers no Style.");

            await OpenLayerToolAsync("style", "styled");

            await WaitForAsync("!!document.getElementById('styHow-styled')", "Style did not open the layer's style panel.");

            await Browser.EvaluateAsync<bool>(
                "(() => { const s = document.getElementById('styHow-styled'); s.value = 'single'; s.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");

            await WaitForAsync("!!document.getElementById('styColour-styled')", "One colour did not offer a colour.");

            await Browser.EvaluateAsync<bool>("(() => { document.getElementById('styColour-styled').value = '#aa3377'; return true; })()");

            await ClickAsync("#layerTool button[data-act=styleApply][data-layer=styled]");

            await WaitForAsync(
                "(wmLayers()[0].layerDefinition || {}).drawingInfo?.renderer?.type === 'simple'",
                "Apply did not put the map's own renderer in the map's document.");

            // Saved with the map, where ArcGIS clients read it. <b>The body is read by wrapping fetch here</b>,
            // because the harness records a write's method and address and, for a JSON body, nothing else — and
            // what this asserts is precisely what the body carries.
            await Browser.EvaluateAsync<bool>("""
                (() => {
                  const inner = window.fetch;
                  window.__bodies = [];
                  window.fetch = (input, init) => {
                    if (init && typeof init.body === 'string') window.__bodies.push(init.body);
                    return inner(input, init);
                  };
                  return true;
                })()
                """);

            await ClickAsync("#headSave");

            await WaitForAsync(
                "(window.__bodies || []).some(b => b.includes('drawingInfo'))",
                "Saving the map did not send the layer's style in its document.");

            // The layer's default, from the map: the same drawingInfo, to the layer's symbology.
            await WaitForAsync("!!document.querySelector('#layerTool button[data-act=styleDefault][data-layer=styled]')",
                "A styled layer offers no Save as the layer's default to a role that may publish.");

            await ClickAsync("#layerTool button[data-act=styleDefault][data-layer=styled]");

            await WaitForAsync(
                "(window.__writes || []).some(w => w.startsWith('PUT') && w.includes('/symbology'))",
                "Save as the layer's default did not send the style to the layer.");

            await WaitForAsync(
                "!(wmLayers()[0].layerDefinition || {}).drawingInfo",
                "After becoming the default, the map kept its own copy instead of following the layer.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    private static readonly int[] Red = [200, 30, 30, 255];

    /// <summary>ADR-104: a map reopened with a layer styled by value opens its Style on that, not on one colour.</summary>
    [Fact]
    public async Task A_reopened_maps_style_panel_starts_from_the_style_it_has()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-104 reopened",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new
                    {
                        id = "byvalue", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "By value", visibility = true, opacity = 1,
                        layerDefinition = new
                        {
                            drawingInfo = new
                            {
                                renderer = new
                                {
                                    type = "uniqueValue", field1 = "objectid",
                                    uniqueValueInfos = new object[]
                                    {
                                        new { value = "1", label = "One", symbol = new { type = "esriSMS", style = "esriSMSCircle", color = Red, size = 8 } },
                                    },
                                },
                            },
                        },
                    },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);

        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");

        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);

            await WaitForAsync("!!document.querySelector('#layerList button[data-act=select][data-layer=byvalue]')",
                "The styled layer offers no Style.");

            await OpenLayerToolAsync("style", "byvalue");

            await WaitForAsync("document.getElementById('styHow-byvalue')?.value === 'unique'",
                "The Style panel of a layer styled by value opened on another kind, where one Apply would replace it.");

            string legend = await Browser.EvaluateAsync<string>("document.querySelector('#sty-byvalue .lslegend')?.innerText || ''") ?? "";

            Assert.Contains("One", legend, StringComparison.Ordinal);

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>A web map has its own item page: what it holds with the way to each layer, sharing, and delete.</summary>
    [Fact]
    public async Task A_web_map_has_an_item_page_with_its_layers_and_its_sharing()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "Item page test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "one", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Its layer", visibility = true, opacity = 1 },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);

        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");

        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/#/map/{id}", token, cookie);

            await WaitForAsync(
                "document.getElementById('mapTitle').textContent === 'Item page test'"
                + " && !!document.querySelector('#mapLayers a[href*=\"/service/\"]')"
                + " && !!document.querySelector('#mapActions a[href*=\"webmap.html?id=\"]')",
                "The map's item page did not show its title, its layer with the way to that layer's item, and Open in Map Viewer.");

            await ClickAsync("#mapShareOpen");

            await WaitForAsync("document.getElementById('mapShare').open", "Share did not open.");

            await Browser.EvaluateAsync<bool>("(() => { const r = document.querySelector('input[name=mapShareScope][value=organization]'); r.checked = true; r.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");

            await ClickAsync("#mapShareSave");

            await WaitForAsync(
                $"(window.__writes || []).some(w => w.startsWith('PUT') && w.includes('/content/webmaps/{id}'))",
                "Saving the map's sharing sent nothing.");

            // Delete protection, as a service has it, on the map's Settings tab: the box sends the protection, and Delete
            // waits for it.
            await ClickAsync("#mapTabs a[data-map-tab=\"settings\"]");
            await WaitForAsync(Shown("#mapProtect"), "The map's Settings tab offers no delete protection.");
            await ClickAsync("#mapProtect");
            await WaitForAsync(
                $"(window.__writes || []).some(w => w.startsWith('PUT') && w.includes('/content/webmaps/{id}/protection'))",
                "Protect from deletion sent nothing.");

            // Groups: the fourth scope, with the groups this user may put it in (ADR-079 condition 4). The test
            // makes the group it offers — the fixture has none on CI, and a test that leaned on a leftover group
            // passed locally and failed there (2026-10-01).
            (int grouped, string groupBody) = await AdminAsync(HttpMethod.Post, "/admin/groups",
                JsonSerializer.Serialize(new { name = $"zz_mapshare_{id[..8]}" }));
            Assert.True(grouped is 200 or 201, $"Making a group answered {grouped}: {groupBody}");

            await OpenAsync($"/studio/#/map/{id}", token, cookie);
            await WaitForAsync("!!document.getElementById('mapShareOpen')", "The map's item page did not come back.");

            await ClickAsync("#mapShareOpen");

            await WaitForAsync("document.getElementById('mapShare').open", "Share did not open again.");

            await Browser.EvaluateAsync<bool>(
                "(() => { const r = document.querySelector('input[name=mapShareScope][value=group]'); r.checked = true; r.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");

            await WaitForAsync(
                "!document.getElementById('mapShareGroups').hidden && !!document.querySelector('[data-map-group]')",
                "Choosing Groups did not list the groups the map may go into.");

            await Browser.EvaluateAsync<bool>(
                "(() => { const b = document.querySelector('[data-map-group]'); b.checked = true; b.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");

            await ClickAsync("#mapShareSave");

            await WaitForAsync(
                $"(window.__writes || []).some(w => w.startsWith('PUT') && w.includes('/maps/{id}'))",
                "Sharing the map into a group sent nothing to the group.");

            // ADR-119: a description, edited with the title and summary.
            // A fresh page: the share's save redraws this one, and an edit opened under it would be drawn over.
            await OpenAsync($"/studio/#/map/{id}", token, cookie);
            await WaitForAsync("!!document.getElementById('mapEditOpen')", "The map's page offers no way to edit it.");
            await ClickAsync("#mapEditOpen");
            await WaitForAsync("!!document.getElementById('mapEditDescription')", "Editing a map offers no description.");
            await Browser.EvaluateAsync<bool>("(document.getElementById('mapEditDescription').value = 'What it is for.', true)");
            await ClickAsync("#mapEditSave");
            await WaitForAsync(
                $"(window.__writes || []).some(w => w.startsWith('PUT') && w.includes('/content/webmaps/{id}/description'))",
                "Saving the map's details did not send its description.");

            // And the Map Viewer takes the map's picture — a flat colour is not sent, a view of features is
            // (asserted in A_layer_is_labelled_in_the_map_and_drawn_from_it).
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);
            await WaitForAsync("typeof wmSendThumbnail === 'function' && !!wmMap.getSize()", "The Map Viewer did not open the map.");
            // A map with no picture is given one when its manager opens it, and that send can take up to three seconds;
            // it is let finish before the writes are counted, or it lands among this call's (CI, 2026-11-05).
            await Browser.EvaluateAsync<bool>("(window.__opened = Date.now(), true)");
            await WaitForAsync("wmState.meta.thumbnail || Date.now() - window.__opened > 3500", "The map's own picture never settled.");
            await Browser.EvaluateAsync<bool>($"(window.__writes = [], window.__thumb = null, wmSendThumbnail('{id}').then(r => window.__thumb = r), true)");
            await WaitForAsync("window.__thumb !== null", "Taking the map's picture never finished.");
            // It finishes even though this map holds a layer it cannot read, whose drawing never completes; and it
            // sends a picture only when there is one.
            string thumb = await Browser.EvaluateAsync<string>("window.__thumb") ?? "";
            Assert.True(thumb is "taken" or "empty", $"Taking the picture ended '{thumb}'.");
            Assert.Equal(thumb == "taken", (await WritesAsync()).Any(w => w.Contains("/thumbnail", StringComparison.Ordinal)));

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/admin/groups/zz_mapshare_{id[..8]}");
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>ADR-110: a layer's pop-up is set in the map — a title with a field in it, the fields shown.</summary>
    [Fact]
    public async Task A_layers_pop_up_is_set_in_the_map_and_drawn_from_it()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-110 console test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "pops", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Popped", visibility = true, opacity = 1 },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);

        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");

        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);

            await WaitForAsync("!!document.querySelector('#layerList button[data-act=select][data-layer=pops]')",
                "A feature layer offers no Pop-up.");

            await OpenLayerToolAsync("popup", "pops");

            await WaitForAsync("document.querySelectorAll('#pop-pops [data-pop-field]').length > 0",
                "The Pop-up panel lists none of the layer's fields.");

            // ADR-122: typing text chooses Text, and a field goes in where the cursor is.
            Assert.True(await Browser.EvaluateAsync<bool>("""
                (() => {
                  const area = document.getElementById('popText-pops');
                  area.value = 'Seen ';
                  area.dispatchEvent(new Event('input', { bubbles: true }));
                  area.setSelectionRange(5, 5);
                  return document.querySelector('input[name="popMode-pops"][value=text]').checked
                    && document.getElementById('pop-pops').classList.contains('popmode-text');
                })()
                """), "Typing text in the pop-up did not choose Text.");
            await ClickAsync("#pop-pops [data-act=popInsert]");
            Assert.Matches(@"^Seen \{[^}]+\}$", await Browser.EvaluateAsync<string>("document.getElementById('popText-pops').value") ?? "");

            // <b>And it survives a redraw it did not ask for.</b> The layer list is redrawn whenever a thumbnail or a
            // count arrives, and it used to draw the panel from the saved pop-up — so the text above was gone one CI
            // run in six (v1.0.366), and a reader loses what they were writing. Forced here rather than waited for.
            string kept = await Browser.EvaluateAsync<string>("""
                (() => {
                  wmDrawLayerList();
                  return document.getElementById('popText-pops').value
                    + '|' + document.querySelector('input[name="popMode-pops"][value=text]').checked
                    + '|' + document.getElementById('pop-pops').classList.contains('popmode-text');
                })()
                """) ?? "";
            Assert.Matches(@"^Seen \{[^}]+\}\|true\|true$", kept);
            await Browser.EvaluateAsync<bool>("""
                (() => {
                  const r = document.querySelector('input[name="popMode-pops"][value=fields]');
                  r.checked = true; r.dispatchEvent(new Event('change', { bubbles: true }));
                  return true;
                })()
                """);

            // Only the first field, and a title made of it.
            string first = await Browser.EvaluateAsync<string>("""
                (() => {
                  const boxes = [...document.querySelectorAll('#pop-pops [data-pop-field]')];
                  boxes.forEach((b, i) => b.checked = i === 0);
                  document.getElementById('popTitle-pops').value = 'Feature {' + boxes[0].dataset.popField + '}';
                  return boxes[0].dataset.popField;
                })()
                """) ?? "";

            // A field that is not there is said, and nothing is applied.
            await Browser.EvaluateAsync<bool>("(() => { const t = document.getElementById('popTitle-pops'); t.dataset.good = t.value; t.value = 'X {nosuchfield}'; return true; })()");

            await ClickAsync("#layerTool button[data-act=popupApply][data-layer=pops]");

            await WaitForAsync(
                "/nosuchfield/.test(document.getElementById('popSays-pops')?.textContent || '') && !wmLayers()[0].popupInfo",
                "A title naming a field the layer does not have was applied, or not said.");

            // <b>Set and applied in one turn of the page's event loop.</b> The layer list is redrawn from the
            // layer's state by forty-odd callers, and a redraw between setting the boxes and a separate click put
            // the panel back to every field: Apply then wrote all of them visible and the wait below never held.
            // CI failed here that way, the last time on 2026-10-12, and passed on re-runs.
            await Browser.EvaluateAsync<bool>($$"""
                (() => {
                  const boxes = [...document.querySelectorAll('#pop-pops [data-pop-field]')];
                  boxes.forEach((b, i) => b.checked = i === 0);
                  document.getElementById('popTitle-pops').value = 'Feature {{{first}}}';
                  document.querySelector('#layerTool button[data-act=popupApply][data-layer=pops]').click();
                  return true;
                })()
                """);

            await WaitForAsync("!!wmLayers()[0].popupInfo && wmLayers()[0].popupInfo.fieldInfos.filter(f => f.visible).length === 1",
                "Apply did not put the pop-up in the map's document.");

            string drawn = await Browser.EvaluateAsync<string>(
                $"wmPopupMarkup(wmLayers()[0], {{ '{first}': 'seven', other: 'hidden' }}, null)") ?? "";

            Assert.Contains("Feature seven", drawn, StringComparison.Ordinal);
            Assert.DoesNotContain("hidden", drawn, StringComparison.Ordinal);

            // ADR-118: a number and a date in the format the pop-up gives them.
            string formatted = await Browser.EvaluateAsync<string>("""
                wmPopupMarkup(
                  { popupInfo: { fieldInfos: [
                    { fieldName: 'n', label: 'N', visible: true, format: { places: 2, digitSeparator: true } },
                    { fieldName: 'd', label: 'D', visible: true, format: { dateFormat: 'longMonthDayYear' } } ] } },
                  { n: 1234567.891, d: Date.UTC(1997, 11, 21, 12) },
                  { fields: [{ name: 'n', type: 'esriFieldTypeDouble' }, { name: 'd', type: 'esriFieldTypeDate' }] })
                """) ?? "";

            Assert.Contains("1,234,567.89", formatted, StringComparison.Ordinal);
            Assert.Contains("December 21, 1997", formatted, StringComparison.Ordinal);

            // ADR-122: text with its fields filled in, drawn as text; an image only from a web address.
            string text = await Browser.EvaluateAsync<string>("""
                wmPopupMarkup(
                  { popupInfo: { description: 'Seen by {who}\n<b>{n}</b>', fieldInfos: [],
                    mediaInfos: [{ type: 'image', value: { sourceURL: '{pic}' } }] } },
                  { who: 'Ayşe', n: 3, pic: 'https://example.org/a.jpg' }, { fields: [] })
                """) ?? "";
            Assert.Contains("Seen by Ayşe<br>&lt;b&gt;3&lt;/b&gt;", text, StringComparison.Ordinal);
            Assert.Contains("<img class=\"pimage\" src=\"https://example.org/a.jpg\"", text, StringComparison.Ordinal);

            string unsafeImage = await Browser.EvaluateAsync<string>("""
                wmPopupMarkup(
                  { popupInfo: { fieldInfos: [], mediaInfos: [{ type: 'image', value: { sourceURL: '{pic}' } }] } },
                  { pic: 'javascript:alert(1)' }, { fields: [] })
                """) ?? "";
            Assert.DoesNotContain("<img", unsafeImage, StringComparison.Ordinal);

            // D-569: a pop-up Map Viewer wrote as elements is drawn from them — a text element as a safe subset of
            // HTML with its fields escaped, a fields element without a list of its own as every attribute.
            string elements = await Browser.EvaluateAsync<string>("""
                wmPopupMarkup(
                  { popupInfo: { popupElements: [
                    { type: 'text', text: '<p onclick="x()">Seen by <b>{who}</b></p><script>alert(1)</script>' },
                    { type: 'fields' } ] } },
                  { who: 'Ayşe <i>' }, { fields: [] })
                """) ?? "";
            Assert.Contains("<p>Seen by <b>Ayşe &lt;i&gt;</b></p>", elements, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", elements, StringComparison.Ordinal);
            Assert.DoesNotContain("onclick", elements, StringComparison.Ordinal);
            Assert.Contains("<th scope=\"row\" translate=\"no\">who</th>", elements, StringComparison.Ordinal);

            // An unformatted date is still a date, not milliseconds.
            string plain = await Browser.EvaluateAsync<string>(
                "wmFormatValue(Date.UTC(1997, 11, 21, 12), null, 'esriFieldTypeDate')") ?? "";
            Assert.Matches(@"^12/2\d/1997 \d{1,2}:\d{2} (AM|PM)$", plain);

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>ADR-117: a layer is labelled in the map with a field's value, written where ArcGIS clients read it.</summary>
    [Fact]
    public async Task A_layer_is_labelled_in_the_map_and_drawn_from_it()
    {
        (string token, string cookie) = await SignInAsync();

        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-117 console test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "labs", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Labelled", visibility = true, opacity = 1 },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);
        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);

            await WaitForAsync("!!document.querySelector('#layerList button[data-act=select][data-layer=labs]')",
                "A feature layer offers no Labels.");
            await OpenLayerToolAsync("labels", "labs");
            await WaitForAsync("document.querySelectorAll('#labField-labs option').length > 0",
                "The Labels panel offers none of the layer's fields.");

            // Show labels starts unticked on a layer with none — it said labels were drawn when they were not (ADR-259's
            // desktop review, 2026-11-04) — and a change still takes effect at once, ticking it.
            Assert.False(await Browser.EvaluateAsync<bool>("document.getElementById('labOn-labs').checked"),
                "A layer with no labels opens the panel with Show labels ticked, though nothing is labelled.");

            string field = await Browser.EvaluateAsync<string>("""
                (() => {
                  const size = document.getElementById('labSize-labs');
                  size.value = '12';
                  size.dispatchEvent(new Event('change', { bubbles: true }));
                  return document.getElementById('labField-labs').value;
                })()
                """) ?? "";

            await WaitForAsync(
                "wmLayers()[0].showLabels === true && wmLayers()[0].layerDefinition.drawingInfo.labelingInfo[0].symbol.font.size === 12",
                "Apply did not put the labels in the map's document.");

            Assert.Equal(field, await Browser.EvaluateAsync<string>("wmLabelOf(wmLayers()[0]).field"));
            Assert.Contains(field, await Browser.EvaluateAsync<string>(
                "wmLayers()[0].layerDefinition.drawingInfo.labelingInfo[0].labelExpressionInfo.expression") ?? "",
                StringComparison.Ordinal);

            // The label is drawn by its own decluttered layer over the same features, so a symbol cannot crowd it out.
            Assert.True(await Browser.EvaluateAsync<bool>("wmRuntime.get(wmLayers()[0]).ol instanceof ol.layer.Group"),
                "The labels are not a layer of their own.");
            Assert.True(await Browser.EvaluateAsync<bool>($$"""
                (() => {
                  const f = new ol.Feature({ geometry: new ol.geom.Point([0, 0]), '{{field}}': 'Ankara' });
                  const style = wmLabelStyle(wmLabelOf(wmLayers()[0]))(f, 1);
                  return !!style && style.getText().getText() === 'Ankara';
                })()
                """), "The labelled style does not draw the field's value.");

            // ADR-131: the labels show between two scales — written as ArcGIS writes them, and drawn only there.
            await Browser.EvaluateAsync<bool>(
                "(() => { const f = document.getElementById('labFrom-labs'); f.value = '300000'; f.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");
            await WaitForAsync("!!document.getElementById('labTo-labs')", "The Labels panel did not come back after the change.");
            await Browser.EvaluateAsync<bool>(
                "(() => { const t = document.getElementById('labTo-labs'); t.value = '20000'; t.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");
            await WaitForAsync(
                "(() => { const i = wmLayers()[0].layerDefinition.drawingInfo.labelingInfo[0]; return i.minScale === 300000 && i.maxScale === 20000; })()",
                "The labels' scale range was not written into the map.");
            await WaitForAsync(
                "(() => { const g = wmRuntime.get(wmLayers()[0]).ol; const l = g.getLayers && g.getLayers().item(1); return !!l && l.getMaxResolution() < 100 && l.getMinResolution() > 1; })()",
                "The label layer is drawn at every scale despite its range.");

            // ADR-119: the picture taken of this view is of something — the layer's features — not one flat colour.
            await ClickAsync("#layerList button[data-act=zoom][data-layer=labs]");
            await WaitForAsync(
                "(() => { const o = wmRuntime.get(wmLayers()[0]).ol; const src = o.getSource(); return src.getFeatures().length > 0; })()",
                "The layer drew no features to take a picture of.");
            await Browser.EvaluateAsync<bool>($"(window.__thumb = null, wmSendThumbnail('{id}').then(r => window.__thumb = r), true)");
            await WaitForAsync("window.__thumb !== null", "Taking the map's picture never finished.");
            Assert.Equal("taken", await Browser.EvaluateAsync<string>("window.__thumb"));

            await ClickAsync("#layerTool button[data-act=labelsReset][data-layer=labs]");
            await WaitForAsync("!wmLayers()[0].showLabels && !((wmLayers()[0].layerDefinition || {}).drawingInfo || {}).labelingInfo",
                "Remove labels left them in the document.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>ADR-121: a point layer is drawn as a heat map, or sized by a number, written as ArcGIS writes them.</summary>
    [Fact]
    public async Task A_point_layer_is_drawn_as_a_heat_map_or_sized_by_a_number()
    {
        (string token, string cookie) = await SignInAsync();
        string name = $"zz_heat_{Guid.NewGuid():N}"[..16];

        using (MultipartFormDataContent form = new())
        {
            form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(
                """{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Point","coordinates":[32.85,39.93]},"properties":{"n":1}},{"type":"Feature","geometry":{"type":"Point","coordinates":[32.86,39.94]},"properties":{"n":50}},{"type":"Feature","geometry":{"type":"Point","coordinates":[32.87,39.95]},"properties":{"n":100}}]}""")),
                "file", "pts.geojson");
            form.Add(new StringContent(name), "name");
            using HttpRequestMessage upload = new(HttpMethod.Post, new Uri($"{Root}/admin/hosted/import")) { Content = form };
            upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage made = await Http.SendAsync(upload);
            Assert.True(made.IsSuccessStatusCode, $"Importing the points answered {(int)made.StatusCode}: {await made.Content.ReadAsStringAsync()}");
        }

        string document = JsonSerializer.Serialize(new
        {
            title = "ADR-121 console test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "pts", layerType = "ArcGISFeatureLayer", url = $"{Root}/rest/services/hosted/{name}/FeatureServer/0", title = "Points", visibility = true, opacity = 1 },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);
        Assert.True(status == 201, $"Saving the map answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);
            await WaitForAsync("!!document.querySelector('#layerList button[data-act=select][data-layer=pts]')", "The layer offers no Style.");
            await OpenLayerToolAsync("style", "pts");

            async Task ChooseAsync(string how)
            {
                await WaitForAsync($"!!document.querySelector('#styHow-pts option[value={how}]')", $"Style offers no '{how}' for a point layer.");
                await Browser.EvaluateAsync<bool>($"(() => {{ const s = document.getElementById('styHow-pts'); s.value = '{how}'; s.dispatchEvent(new Event('change', {{ bubbles: true }})); return true; }})()");
            }

            await ChooseAsync("heat");
            await WaitForAsync("!!document.getElementById('styRadius-pts')", "Heat map asks for no radius.");
            await ClickAsync("#layerTool button[data-act=styleApply][data-layer=pts]");
            await WaitForAsync("wmLayers()[0].layerDefinition.drawingInfo.renderer.type === 'heatmap'", "Apply wrote no heat map.");
            Assert.True(await Browser.EvaluateAsync<bool>("wmRuntime.get(wmLayers()[0]).ol instanceof ol.layer.Heatmap"),
                "The heat map is not drawn as one.");

            await ChooseAsync("size");
            await WaitForAsync("!!document.getElementById('styMin-pts')", "Size asks for no range.");
            await ClickAsync("#layerTool button[data-act=styleApply][data-layer=pts]");
            await WaitForAsync(
                "(wmLayers()[0].layerDefinition.drawingInfo.renderer.visualVariables || []).some(v => v.type === 'sizeInfo' && v.maxDataValue === 100)",
                "Apply wrote no size by number, or not the layer's own range.");

            // The largest value draws the largest symbol.
            Assert.True(await Browser.EvaluateAsync<bool>("""
                (() => {
                  const r = wmRendererStyle({ drawingInfo: wmLayers()[0].layerDefinition.drawingInfo }, '#000');
                  const small = r.style(new ol.Feature({ n: 1 })).getImage().getRadius();
                  const large = r.style(new ol.Feature({ n: 100 })).getImage().getRadius();
                  return large > small;
                })()
                """), "A larger value does not draw a larger symbol.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
            await AdminAsync(HttpMethod.Delete, $"/admin/featureservices/{name}?folder=hosted&drop=true");
        }
    }

    [Fact]
    public async Task A_layers_table_opens_under_the_map_and_a_bookmark_is_kept_with_it()
    {
        // ADR-130: the attribute table and the bookmarks Map Viewer authors use to hand a map over.
        (string token, string cookie) = await SignInAsync();
        string layerUrl = await AnyFeatureLayerUrlAsync(token);

        string document = JsonSerializer.Serialize(new
        {
            title = "Table and bookmarks test",
            sharing = "private",
            document = new
            {
                operationalLayers = new object[]
                {
                    new { id = "t", layerType = "ArcGISFeatureLayer", url = layerUrl, title = "Tabled", visibility = true, opacity = 1 },
                },
                baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" },
                version = "2.31",
            },
        });

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", document);
        Assert.True(status == 201, $"Saving the map answered {status}: {body}");
        string id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);
            await WaitForAsync("!!document.querySelector('#layerList [data-act=table]')",
                "A feature layer's row offers no table.");

            // Every feature, not only those in view, so the test does not depend on where the map opened.
            await ClickAsync("#layerList [data-act=table]");
            await WaitForAsync("!document.getElementById('tablePanel').hidden", "Table did not open under the map.");
            await Browser.EvaluateAsync<bool>(
                "(() => { const b = document.getElementById('tableByExtent'); b.checked = false; b.dispatchEvent(new Event('change')); return true; })()");
            await WaitForAsync(@"/ of [0-9,]+\.$|, filtered\.$/.test(document.getElementById('tableStatus').textContent)"
                + " && document.querySelectorAll('#tableGrid tbody tr').length > 0",
                "The table never listed the layer's features with a count.");

            // A row takes the map to its feature, and stays chosen: the move is the table's own and does not start it over.
            await ClickAsync("#tableGrid tbody tr");
            await WaitForAsync("wmHighlight.getSource().getFeatures().length === 1", "A row did not outline its feature on the map.");
            await WaitForAsync("document.querySelector('#tableGrid tr[aria-selected=true]') === document.activeElement",
                "The chosen row was not kept, focused, after the map went to it.");

            await ClickAsync("#tableClose");
            await WaitForAsync("document.getElementById('tablePanel').hidden", "The table did not close.");

            // A bookmark of this view, kept in the map's document.
            // Bookmarks are a tab of their own, and Enter in the name adds one rather than saving the map.
            await ClickAsync("#tab-bookmarks");
            await Browser.EvaluateAsync<bool>("(window.__writes = [], document.getElementById('bookmarkName').value = 'Here', true)");
            await Browser.EvaluateAsync<bool>(
                "(() => { const i = document.getElementById('bookmarkName'); i.focus(); i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })); return true; })()");
            await WaitForAsync("(wmState.doc.bookmarks || []).length === 1 && wmState.doc.bookmarks[0].name === 'Here'"
                + " && Number.isFinite(wmState.doc.bookmarks[0].extent.xmin) && wmState.dirty",
                "Adding a bookmark did not keep it in the map's document as a change.");
            Assert.Contains("Here", await Browser.EvaluateAsync<string>("document.getElementById('bookmarkList').innerText") ?? "", StringComparison.Ordinal);

            // The picture a map without one is given when it is opened (ADR-196's fallback) lands whenever its capture
            // finishes, and that may be now; it is the opening's write, not the bookmark's (2026-11-04, one run in three).
            Assert.DoesNotContain(await WritesAsync(),
                w => !(w.StartsWith("PUT", StringComparison.Ordinal) && w.Contains("/thumbnail", StringComparison.Ordinal)));
            await ClickAsync("#bookmarkList [data-unbookmark]");
            await WaitForAsync("(wmState.doc.bookmarks || []).length === 0", "Removing the bookmark left it in the document.");

            // ADR-133: the view as a page — an A4 sheet with the map, its title and a legend — and as a PNG.
            await ClickAsync("#tab-print");
            Assert.Equal("Table and bookmarks test", await Browser.EvaluateAsync<string>("document.getElementById('printTitle').value"));
            // Drawn again for the paper: an A4 sheet, the map back at its own size afterwards, and a scale of the paper.
            await Browser.EvaluateAsync<bool>(
                "(window.__page = null, window.__size = wmMap.getSize().join(), wmComposePage().then(m => window.__page = m), true)");
            await WaitForAsync("window.__page !== null", "Composing the print page never finished.");
            Assert.True(await Browser.EvaluateAsync<bool>(
                "window.__page.page.width === 1754 && window.__page.page.height === 1240 && window.__page.scale > 0"
                + " && wmMap.getSize().join() === window.__size"),
                "The print page was not an A4 landscape sheet with a scale, or the map was left at the paper's size.");
            await ClickAsync("#printPng");
            await WaitForAsync("document.getElementById('printStatus').textContent.includes('downloaded')",
                "Download PNG did not make the page into a file.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    [Fact]
    public async Task A_layer_with_time_gets_a_time_slider_that_filters_what_is_drawn()
    {
        // ADR-132: the seeded observations layer has a time field, so the map offers its time window.
        (string token, string cookie) = await SignInAsync();
        await OpenAsync("/studio/webmap.html?service=hosted%2Fci_observations", token, cookie);

        await WaitForAsync("!document.getElementById('timeBar').hidden && document.getElementById('timeSaid').textContent === 'All time'",
            "A map with a time-enabled layer offers no time slider.");

        // The start moved halfway, as a reader drags it: the layer is asked for that time and the move is kept.
        await Browser.EvaluateAsync<bool>(
            "(() => { const s = document.getElementById('timeStart'); s.value = String(Math.floor(Number(s.max) / 2));"
            + " s.dispatchEvent(new Event('input')); s.dispatchEvent(new Event('change')); return true; })()");
        await WaitForAsync(
            @"performance.getEntriesByType('resource').some(e => e.name.includes('/ci_observations/FeatureServer/') && /[?&]time=\d+(%2C|,)\d+/.test(e.name))",
            "Moving the window did not ask the layer for that time.");
        Assert.True(await Browser.EvaluateAsync<bool>(
            "(() => { const t = ((wmState.doc.widgets || {}).timeSlider || {}).properties; return !!t && t.currentTimeExtent[0] > t.startTime && wmState.dirty; })()"),
            "The window was not kept in the map's document as a change.");

        await WaitForAsync("document.getElementById('layerList').innerText.includes('Time: only features between')",
            "The layer's row does not say it is narrowed to the time window.");

        // Play from the whole span walks a narrower window rather than doing nothing.
        await ClickAsync("#timeAll");
        await WaitForAsync("document.getElementById('timeSaid').textContent === 'All time'", "Show all time did not show all of it.");
        await ClickAsync("#timePlay");
        await WaitForAsync(
            "document.getElementById('timeSaid').textContent !== 'All time' && document.getElementById('timePlay').textContent === 'Pause'",
            "Play from the whole span did not start a window.");
        await ClickAsync("#timePlay");

        NothingWentWrong(await PageErrorsAsync());
    }

    [Fact]
    public async Task A_features_attributes_are_edited_in_its_card()
    {
        // ADR-134: the card a click opens offers Edit on a layer that can be updated; the form sends applyEdits.
        (string token, string cookie) = await SignInAsync();
        await OpenAsync("/studio/webmap.html?service=hosted%2Fci_parcels", token, cookie);
        await WaitForAsync("!!wmState.doc && wmLayers().length > 0 && (wmRuntime.get(wmLayers()[0]) || {}).status === 'ok'",
            "The parcels did not load.");

        // A click inside the first parcel, wherever it is.
        await Browser.EvaluateAsync<bool>(
            "(window.__asked = null, wmFetch(wmLayers()[0].url + '/query?where=1%3D1&outFields=objectid&returnGeometry=true&outSR=3857&resultRecordCount=1&f=json')"
            + ".then(p => { const f = WM_ESRI.readFeatures(p)[0]; const g = f.getGeometry();"
            + " const at = g.getInteriorPoint ? g.getInteriorPoint().getCoordinates().slice(0, 2) : ol.extent.getCenter(g.getExtent());"
            + " wmFit(g.getExtent()); return wmIdentify(at); }).then(() => window.__asked = true), true)");
        await WaitForAsync("window.__asked === true && !!document.querySelector('#identify [data-edit]')",
            "The card of an editable layer's feature offers no Edit.");

        await ClickAsync("#identify [data-edit]");
        await WaitForAsync("!!document.querySelector('#identify form.editform [data-field]')", "Edit did not open the attribute form.");
        Assert.True(await Browser.EvaluateAsync<bool>("document.activeElement === document.querySelector('#identify [data-field]')"),
            "The form did not take the focus.");

        // Nothing changed is said, not sent.
        await Browser.EvaluateAsync<bool>("(window.__writes = [], true)");
        await ClickAsync("#identify form.editform button[type=submit]");
        await WaitForAsync("document.getElementById('editSays').textContent.includes('Nothing has changed')", "An unchanged form was not told so.");
        Assert.Empty(await WritesAsync());

        // A whole-number field given a fraction is said under the field, and nothing is sent.
        await Browser.EvaluateAsync<bool>(
            "(() => { const i = document.querySelector('#identify [data-field=area_m2]'); window.__area = i.value; i.value = '1.5'; return true; })()");
        await ClickAsync("#identify form.editform button[type=submit]");
        await WaitForAsync(
            "document.querySelector('#identify [data-field=area_m2]').getAttribute('aria-invalid') === 'true'"
            + " && document.getElementById('edit-area_m2-says').textContent.includes('whole number')"
            + " && document.activeElement === document.querySelector('#identify [data-field=area_m2]')",
            "A fraction in a whole-number field was not said on the field.");
        Assert.Empty(await WritesAsync());
        await Browser.EvaluateAsync<bool>(
            "(() => { document.querySelector('#identify [data-field=area_m2]').value = window.__area; return true; })()");

        await Browser.EvaluateAsync<bool>(
            "(() => { const i = document.querySelector('#identify [data-field=parcel]'); i.value = i.value + ' (edited)'; return true; })()");
        await ClickAsync("#identify form.editform button[type=submit]");
        await WaitForAsync("window.__writes.some(w => w.startsWith('POST') && w.includes('/FeatureServer/0/applyEdits'))",
            "Saving the form did not send the change to the layer's applyEdits.");

        NothingWentWrong(await PageErrorsAsync());
    }

    [Fact]
    public async Task A_feature_is_drawn_and_added_and_another_is_deleted()
    {
        // ADR-134 condition 2: Add on a layer that offers Create draws a shape and opens the new feature's form; Delete
        // on a card asks and sends the delete.
        (string token, string cookie) = await SignInAsync();
        await OpenAsync("/studio/webmap.html?service=hosted%2Fci_observations", token, cookie);
        await WaitForAsync("!!document.querySelector('#layerList [data-act=addFeature]')", "A layer that offers Create offers no Add.");

        await ClickAsync("#layerList [data-act=addFeature]");
        await WaitForAsync("!!wmAdding.draw", "Add did not start drawing.");

        // Placed from the sketch bar, as a keyboard reader places it — and the map's own click that follows a placing
        // click does not take the form away (design review 2026-10-01: the form vanished 150 ms after it opened).
        await WaitForAsync("!document.getElementById('sketchBar').hidden && document.activeElement === document.getElementById('sketchPlace')",
            "Drawing a point offers no way to place it without a mouse.");
        await ClickAsync("#sketchPlace");
        await WaitForAsync(
            "document.querySelector('#identify .top b')?.textContent.startsWith('New feature') && !!document.querySelector('#identify [data-field=station]')",
            "Placing the point did not open the new feature's form.");
        await Browser.EvaluateAsync<bool>(
            "(wmMap.dispatchEvent({ type: 'singleclick', coordinate: wmMap.getView().getCenter(), originalEvent: {} }), true)");
        await Browser.EvaluateAsync<bool>("new Promise(r => setTimeout(() => r(true), 300))");
        Assert.True(await Browser.EvaluateAsync<bool>(
            "!document.getElementById('identify').hidden && !!document.querySelector('#identify form.editform') && document.querySelector('#identify button[type=submit]').textContent === 'Create'"),
            "The new feature's form was taken away by the click that placed it, or its button is not Create.");

        await Browser.EvaluateAsync<bool>(
            "(window.__writes = [], document.querySelector('#identify [data-field=station]').value = 'Test station', true)");
        await ClickAsync("#identify form.editform button[type=submit]");
        await WaitForAsync("window.__writes.some(w => w.startsWith('POST') && w.includes('/FeatureServer/0/applyEdits'))",
            "Saving the new feature sent nothing to applyEdits.");

        // A feature the card shows is deleted after the reader says yes.
        await Browser.EvaluateAsync<bool>(
            "(window.__asked = null, wmFetch(wmLayers()[0].url + '/query?where=1%3D1&outFields=objectid&returnGeometry=true&outSR=3857&resultRecordCount=1&f=json')"
            + ".then(p => { const g = WM_ESRI.readFeatures(p)[0].getGeometry(); wmFit(ol.extent.buffer(g.getExtent(), 50));"
            + " return wmIdentify(g.getCoordinates()); }).then(() => window.__asked = true), true)");
        await WaitForAsync("window.__asked === true && !!document.querySelector('#identify [data-delete]')",
            "The card of a layer that offers Delete offers no Delete.");
        await Browser.EvaluateAsync<bool>("(window.__writes = [], window.__confirmed = [], true)");
        await ClickAsync("#identify [data-delete]");
        await WaitForAsync("window.__confirmed.some(m => m.startsWith('Delete ')) && window.__writes.some(w => w.startsWith('POST') && w.includes('/applyEdits'))",
            "Delete did not ask and then send the delete.");

        NothingWentWrong(await PageErrorsAsync());
    }

    [Fact]
    public async Task Attributes_are_edited_in_the_table_and_saved_together()
    {
        // ADR-134 condition 3: Edit in table makes the editable cells controls; changed rows go in one applyEdits.
        (string token, string cookie) = await SignInAsync();
        await OpenAsync("/studio/webmap.html?service=hosted%2Fci_parcels", token, cookie);
        await WaitForAsync("!!document.querySelector('#layerList [data-act=table]')", "The parcels did not load.");
        await ClickAsync("#layerList [data-act=table]");
        await Browser.EvaluateAsync<bool>(
            "(() => { const b = document.getElementById('tableByExtent'); b.checked = false; b.dispatchEvent(new Event('change')); return true; })()");
        await WaitForAsync("document.querySelectorAll('#tableGrid tbody tr').length > 1 && !document.getElementById('tableEdit').hidden",
            "The table of an editable layer offers no Edit in table.");

        await ClickAsync("#tableEdit");
        await WaitForAsync("!!document.querySelector('#tableGrid [data-cell][data-field=parcel]') && document.activeElement.matches('[data-cell]')",
            "Edit in table did not make the cells controls, or did not take the focus into them.");

        // Two rows changed: both marked, counted, and sent in one request.
        await Browser.EvaluateAsync<bool>(
            "(() => { window.__writes = []; for (const i of [...document.querySelectorAll('#tableGrid [data-field=parcel]')].slice(0, 2)) {"
            + " i.value = i.value + ' x'; i.dispatchEvent(new Event('input', { bubbles: true })); } return true; })()");
        await WaitForAsync("document.getElementById('tableSave').textContent === 'Save 2 rows' && document.querySelectorAll('#tableGrid td.changed').length === 2",
            "The changed cells were not marked and counted.");

        // A fraction in a whole-number cell is marked and keeps Save unavailable while it is there (ADR-312 fourth render,
        // m1), and is said in the table's status once the cell is left (m2) — not on the first keystroke.
        await Browser.EvaluateAsync<bool>(
            "(() => { const i = document.querySelector('#tableGrid [data-field=area_m2]'); i.value = '1.5'; i.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
        await WaitForAsync("document.querySelector('#tableGrid [data-field=area_m2]').getAttribute('aria-invalid') === 'true'"
            + " && document.getElementById('tableSave').disabled", "A fraction in a whole-number cell did not stop the save.");
        await Browser.EvaluateAsync<bool>(
            "(() => { document.querySelector('#tableGrid [data-field=area_m2]').dispatchEvent(new Event('change', { bubbles: true })); return true; })()");
        await WaitForAsync("document.getElementById('tableStatus').textContent.includes('whole number')", "A fraction in a whole-number cell was not said when left.");
        Assert.Empty(await WritesAsync());

        await Browser.EvaluateAsync<bool>(
            "(() => { const i = document.querySelector('#tableGrid [data-field=area_m2]'); i.value = i.defaultValue; i.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
        // The server refuses one of the two: its report stays, its cell stays typed, marked and focused.
        await Browser.EvaluateAsync<bool>(
            "(() => { const real = wmFetch; window.__realFetch = real;"
            + " const ids = wmTableChanges().map(c => wmTable.rows[c.index].attributes.objectid);"
            + " wmFetch = async (url, o) => url.includes('/applyEdits') ? { updateResults: [{ objectId: ids[0], success: true },"
            + " { objectId: ids[1], success: false, error: { description: 'parcel must be unique' } }] } : real(url, o); return true; })()");
        await ClickAsync("#tableSave");
        await WaitForAsync("document.getElementById('tableStatus').textContent.startsWith('1 of 2 saved.')"
            + " && document.activeElement.matches('[data-cell][aria-invalid=true]') && document.activeElement.value.endsWith(' x')",
            "A partly refused save did not keep the refused cell typed, marked and focused, or lost its report.");
        await Browser.EvaluateAsync<bool>("(wmFetch = window.__realFetch, true)");

        await ClickAsync("#tableSave");
        await WaitForAsync("window.__writes.filter(w => w.startsWith('POST') && w.includes('/FeatureServer/0/applyEdits')).length === 1",
            "The changed rows were not sent together in one applyEdits.");

        NothingWentWrong(await PageErrorsAsync());
    }

    /// <summary>
    /// The mouse wheel zooms the map on first open, and again after a click in the side panel.
    /// </summary>
    /// <remarks>
    /// <b>A real wheel event through the browser, not a call to the view</b>, because the defect was in
    /// which events OpenLayers listens to: <c>#map</c> has a <c>tabindex</c>, OpenLayers' default
    /// ignores the wheel on such a target until it has focus, and the owner had to drag the map before
    /// the wheel did anything — 2026-10-04. Focus is put somewhere else first, as a reader who has just
    /// clicked a tab leaves it.
    /// </remarks>
    [Fact]
    public async Task The_wheel_zooms_the_map_without_the_map_being_clicked_first()
    {
        (string token, string cookie) = await SignInAsync();

        await OpenAsync("/studio/webmap.html", token, cookie);

        await WaitForAsync("typeof wmMap === 'object' && !!wmMap.getSize() && wmMap.getSize()[0] > 0",
            "The map never got a size.");

        await Browser.EvaluateAsync<bool>("(document.getElementById('tool-search').focus(), true)");

        double before = await Browser.EvaluateAsync<double>("wmMap.getView().getZoom()");

        double[] centre = await Browser.EvaluateAsync<double[]>(
            "(() => { const r = document.getElementById('map').getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2]; })()")
            ?? [];

        await Browser.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x = centre[0], y = centre[1] });

        for (int i = 0; i < 3; i++)
        {
            await Browser.CallAsync("Input.dispatchMouseEvent", new
            {
                type = "mouseWheel", x = centre[0], y = centre[1], deltaX = 0, deltaY = -300,
            });
        }

        await WaitForAsync($"wmMap.getView().getZoom() > {before.ToString(System.Globalization.CultureInfo.InvariantCulture)} + 0.5",
            "Three turns of the wheel over the map did not zoom it while the focus was elsewhere.");

        NothingWentWrong(await PageErrorsAsync());
    }

    /// <summary>Saves a map through the API, with one layer or none, and answers its id.</summary>
    private async Task<string> SaveMapAsync(string token, string title, string sharing, bool withLayer)
    {
        object[] layers = withLayer
            ? [new { id = "one", layerType = "ArcGISFeatureLayer", url = await AnyFeatureLayerUrlAsync(token), title = "One", visibility = true, opacity = 1 }]
            : [];

        (int status, string body) = await AdminAsync(HttpMethod.Post, "/content/webmaps", JsonSerializer.Serialize(new
        {
            title,
            sharing,
            document = new { operationalLayers = layers, baseMap = new { baseMapLayers = Array.Empty<object>(), title = "None" }, version = "2.31" },
        }));

        Assert.True(status == 201, $"Saving the map through the API answered {status}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>
    /// Removing the last layer says so in the header, with what is left, and Zoom to all has nothing to zoom to.
    /// </summary>
    /// <remarks>
    /// ADR-079 condition 2's review (2026-10-14): after both layers were removed the header still said <i>2 layers.</i>
    /// while the list said the map had none — the page's own summary line contradicting the map.
    /// </remarks>
    [Fact]
    public async Task Removing_the_last_layer_leaves_a_header_that_says_so()
    {
        (string token, string cookie) = await SignInAsync();
        string id = await SaveMapAsync(token, "zz header after remove", "private", withLayer: true);

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);
            await WaitForAsync("!!document.querySelector('#layerList button[data-act=remove][data-layer=one]')",
                "The map's layer offers no Remove.");
            Assert.Equal("false", await Browser.EvaluateAsync<string>("document.getElementById('frameAll').getAttribute('aria-disabled')"));

            await ClickAsync("#layerList button[data-act=remove][data-layer=one]");

            await WaitForAsync("/was removed\\. This map has no layers yet\\./.test(document.getElementById('status')?.textContent || '')",
                "The header did not say the layer was removed and that the map now has none.");
            Assert.Equal("true", await Browser.EvaluateAsync<string>("document.getElementById('frameAll').getAttribute('aria-disabled')"));
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>
    /// A signed-out reader of a public map is shown the map and what it is, not the editor's controls.
    /// </summary>
    /// <remarks>
    /// ADR-079 condition 2's review: Style, Pop-up and Labels opened panels a reader cannot keep, <i>Saved</i> said
    /// something a reader cannot do, and the Map tab was a form whose Save was greyed out.
    /// </remarks>
    [Fact]
    public async Task A_signed_out_reader_reads_the_map_rather_than_an_editor_they_cannot_use()
    {
        (string token, _) = await SignInAsync();
        string id = await SaveMapAsync(token, "zz reader about", "public", withLayer: true);

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}");
            await WaitForAsync("document.body.classList.contains('reader') && !!document.querySelector('#layerList li[data-layer=one]')",
                "The public map did not open for a signed-out reader.");

            foreach (string selector in new[]
                     {
                         "#tool-style", "#tool-popup", "#tool-labels", "#tool-filter",
                         "#mapTitle", "#mapSave",
                     })
            {
                Assert.False(await Browser.EvaluateAsync<bool>(Shown(selector)), $"A signed-out reader is shown {selector}.");
            }

            Assert.Equal("About", (await Browser.EvaluateAsync<string>("document.getElementById('tab-map').textContent") ?? "").Trim());
            await ClickAsync("#tab-map");
            await WaitForAsync(Shown("#mapReadOnly"), "The About tab shows the reader nothing about the map.");
            Assert.Contains("zz reader about", await Browser.EvaluateAsync<string>("document.getElementById('mapReadOnly').textContent") ?? "",
                StringComparison.Ordinal);
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>A map that is not there hides the tab strip, as its own code says it should.</summary>
    /// <remarks>ADR-079's review: <c>#tabs</c> has its own <c>display</c>, so <c>hidden</c> alone left it standing under
    /// the not-found page.</remarks>
    [Fact]
    public async Task A_map_that_is_not_there_shows_no_tabs()
    {
        await OpenAsync($"/studio/webmap.html?id={Guid.NewGuid():N}");
        await WaitForAsync("document.getElementById('tabs').hidden", "A map that is not there did not hide its tabs.");
        Assert.False(await Browser.EvaluateAsync<bool>(Shown("#tabs")), "The tab strip is hidden and still drawn.");
    }

    /// <summary>A saved map's item page gives its link and a way to copy it.</summary>
    /// <remarks>ADR-079's review: Share could make a map public and nothing on the page said where it was.</remarks>
    [Fact]
    public async Task A_saved_maps_item_page_gives_its_link()
    {
        (string token, _) = await SignInAsync();
        string id = await SaveMapAsync(token, "zz map link", "public", withLayer: false);

        try
        {
            await OpenAsync($"/studio/#/map/{id}", token);
            await WaitForAsync(Shown("#mapLink") + " && " + Shown("#mapCopyLink"), "The map's item page gives no link to copy.");
            Assert.EndsWith($"/studio/webmap.html?id={id}", await Browser.EvaluateAsync<string>("document.getElementById('mapLink').value") ?? "",
                StringComparison.Ordinal);

            // One word per scope, the Share dialog's (ADR-079's review): the pill said *public*, the viewer *Anyone with
            // the link (public)* and Share *Everyone (public)*.
            Assert.Equal("Everyone (public)", (await Browser.EvaluateAsync<string>(
                "document.querySelector('#mapSide .pill.p-public').textContent") ?? "").Trim());
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>
    /// With no service to add, Add layer offers no filter, says where to publish one with a link, and keeps the focus
    /// on that sentence.
    /// </summary>
    /// <remarks>
    /// ADR-079's review, on a first-run server: the keyboard landed in a filter with nothing to filter, and <i>My
    /// content</i> was named without a way to reach it. The fixture has services, so the page is told it has none.
    /// </remarks>
    [Fact]
    public async Task Add_layer_with_nothing_to_add_says_where_to_publish_one()
    {
        (string token, string cookie) = await SignInAsync();

        await OpenAsync("/studio/webmap.html", token, cookie);
        await WaitForAsync(Shown("#addLayer"), "A new map offers no Add layer.");
        await Browser.EvaluateAsync<bool>("(wmAddItems = [], true)");
        await Browser.EvaluateAsync<bool>("(document.getElementById('addLayer').focus(), true)");
        await ClickAsync("#addLayer");

        await WaitForAsync("!!document.querySelector('#addStatus a[href=\"/studio/content\"]')",
            "With nothing to add, Add layer did not link to where a service is published.");
        Assert.False(await Browser.EvaluateAsync<bool>(Shown("#addFilter")), "With nothing to add, the filter is still offered.");
        Assert.Equal("addStatus", await Browser.EvaluateAsync<string>("document.activeElement && document.activeElement.id"));
        // Said once: Add is its own panel (ADR-259), so Layers' own empty sentence is not on screen beside it.
        Assert.False(await Browser.EvaluateAsync<bool>(Shown("#layerList")), "Layers' sentence is shown beside Add's.");
    }

    /// <summary>
    /// Add layer pressed before the page has read its map still answers.
    /// </summary>
    /// <remarks>
    /// CI's console run, 2026-10-15: the test above pressed Add layer while the page was still waiting for the portal,
    /// the click handler read <c>null.operationalLayers</c> and rejected, and the panel said nothing. A faster machine
    /// never pressed early enough. The moment is made here rather than waited for: the map document is taken away,
    /// as it is before start-up sets it.
    /// </remarks>
    [Fact]
    public async Task Add_layer_pressed_before_the_map_is_read_still_answers()
    {
        (string token, string cookie) = await SignInAsync();

        await OpenAsync("/studio/webmap.html", token, cookie);
        await WaitForAsync(Shown("#addLayer"), "A new map offers no Add layer.");
        await Browser.EvaluateAsync<bool>("(wmState.doc = null, wmAddItems = [], true)");
        await ClickAsync("#addLayer");

        await WaitForAsync("!!document.querySelector('#addStatus a[href=\"/studio/content\"]')",
            "Add layer pressed before the map was read did not answer.");
    }

    /// <summary>Enter on the focused map asks what is at its centre, as a click asks at a point.</summary>
    /// <remarks>
    /// ADR-079 condition 2's review (2026-10-14): the map could be focused and panned with the arrows, and nothing let a
    /// keyboard ask what was under it.
    /// </remarks>
    [Fact]
    public async Task Enter_on_the_map_asks_what_is_at_its_centre()
    {
        (string token, string cookie) = await SignInAsync();
        string id = await SaveMapAsync(token, "zz keyboard identify", "private", withLayer: true);

        try
        {
            await OpenAsync($"/studio/webmap.html?id={id}", token, cookie);
            await WaitForAsync("!!document.querySelector('#layerList li[data-layer=one]')", "The map did not open with its layer.");

            await Browser.EvaluateAsync<bool>("""
                (() => {
                  const map = document.getElementById('map');
                  map.focus();
                  map.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
                  return true;
                })()
                """);

            await WaitForAsync(
                "/Asking \\d+ layer|No feature or imagery layer/.test(document.getElementById('status')?.textContent || '')"
                + " || !document.getElementById('identify').hidden",
                "Enter on the focused map asked nothing.");
        }
        finally
        {
            await AdminAsync(HttpMethod.Delete, $"/content/webmaps/{id}");
        }
    }

    /// <summary>The address of some feature layer this server publishes.</summary>
    private async Task<string> AnyFeatureLayerUrlAsync(string token)
    {
        (string Folder, string[] Services)[] folders = await FoldersWithServicesAsync();
        HashSet<string> images = await ImageServicesAsync();

        foreach (string service in folders.SelectMany(f => f.Services).Where(s => !images.Contains(s)))
        {
            string at = $"{Root}/rest/services/{service}/FeatureServer";

            using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"{at}?f=json"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using HttpResponseMessage response = await Reader.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                continue;
            }

            using JsonDocument described = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            if (described.RootElement.TryGetProperty("layers", out JsonElement layers)
                && layers.ValueKind == JsonValueKind.Array
                && layers.EnumerateArray().FirstOrDefault(l =>
                    !(l.TryGetProperty("type", out JsonElement t) && t.GetString() == "Group Layer")) is
                    { ValueKind: JsonValueKind.Object } layer)
            {
                return $"{at}/{layer.GetProperty("id").GetInt32()}";
            }
        }

        Assert.Fail("No feature layer is published, so there is nothing to put on the map.");
        return string.Empty;
    }
}
