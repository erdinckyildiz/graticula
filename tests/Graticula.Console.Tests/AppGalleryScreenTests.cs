using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Console.Tests;

/// <summary>
/// Studio's Forms and Dashboards apps — ADR-353 condition 2: the galleries (Mine, Shared with me, search, the empty
/// state, New form's ways) and a form's Survey123 tabs (each tab's panel, its address, a reader's three).
/// </summary>
/// <remarks>
/// Forms are added through the API so the gallery and the page read the server; every write the page makes is trapped
/// by the harness. What a test adds it removes — the item, its services, its choice lists and the member it made.
/// </remarks>
public sealed class AppGalleryScreenTests : ConsoleTest
{
    [Fact]
    public async Task The_forms_gallery_lists_the_readers_forms_searches_them_and_offers_the_ways_to_make_one()
    {
        string formId = NewFormId();
        string item = await AddAsync(formId);

        try
        {
            (string token, _) = await SignInAsync();
            await OpenAsync("/studio/#/forms", token);
            await WaitForAsync(Shown("#view-apps") + $" && [...document.querySelectorAll('#agGrid h2 a')].some(a => a.textContent.includes('{formId}'))",
                "The Forms gallery did not list a form its reader owns.");
            Assert.Equal("Forms", await Browser.EvaluateAsync<string>("document.getElementById('agTitle').textContent"));
            Assert.Equal("agTitle", await Browser.EvaluateAsync<string>("document.activeElement.id"));
            Assert.Equal("mine", await Browser.EvaluateAsync<string>("document.querySelector('#agScopes [aria-current=page]').dataset.agScope"));

            // The card's ways in are the form page's tabs, each an address.
            string card = $"[...document.querySelectorAll('#agGrid > li')].find(li => li.textContent.includes('{formId}'))";
            string[] ways = await Browser.EvaluateAsync<string[]>($"[...{card}.querySelectorAll('.agacts .aglinks > a')].map(a => a.textContent.trim())") ?? [];
            Assert.Equal(["Overview", "Design", "Analyze", "Data", "Collaborate"], ways);
            Assert.EndsWith($"{item}?tab=analyze", await Browser.EvaluateAsync<string>($"[...{card}.querySelectorAll('.agacts .aglinks > a')][2].getAttribute('href')"));
            Assert.EndsWith($"{item}/design", await Browser.EvaluateAsync<string>($"[...{card}.querySelectorAll('.agacts .aglinks > a')][1].getAttribute('href')"));
            Assert.Contains("Not published", await Browser.EvaluateAsync<string>($"{card}.querySelector('.agstate').textContent"));

            // Search narrows the cards and says when nothing matches.
            await TypeAsync("#agFilter", "zz-no-such-form");
            await WaitForAsync("document.querySelectorAll('#agGrid > li').length === 0", "A search nothing matches left cards in the gallery.");
            Assert.Equal("No form matches “zz-no-such-form”.", await Browser.EvaluateAsync<string>("document.getElementById('agSays').textContent"));
            await TypeAsync("#agFilter", formId);
            await WaitForAsync("document.querySelectorAll('#agGrid > li').length === 1", "Searching for the form's own id did not find it alone.");
            await TypeAsync("#agFilter", "");

            // An administrator's second list is the organization's (ADR-362 §5.23), an address of its own, and the
            // reader's own form is not in it. The old address still reaches it.
            Assert.Equal("My organization", await Browser.EvaluateAsync<string>("document.querySelectorAll('#agScopes a')[1].textContent"));
            await ClickAsync("[data-ag-scope=organization]");
            await WaitForAsync("location.pathname.endsWith('/studio/forms/organization')"
                + " && document.querySelector('#agScopes [aria-current=page]')?.dataset.agScope === 'organization'",
                "My organization did not become the address /studio/forms/organization.");
            await WaitForAsync("!!document.getElementById('agGrid').children.length || (document.getElementById('agSays').textContent || '').length > 0",
                "My organization drew nothing at all.");
            Assert.DoesNotContain(formId, await Browser.EvaluateAsync<string>("document.getElementById('agGrid').textContent"));
            await ClickAsync("[data-ag-scope=mine]");
            await WaitForAsync("location.pathname.endsWith('/studio/forms')", "My forms did not come back to /studio/forms.");

            // New form: Survey123's New survey page cut to what this server makes; Escape goes back to the button.
            await ClickAsync("#agNew");
            await WaitForAsync(Shown("#agMakeHead") + " && document.activeElement?.id === 'agMakeHead'",
                "New form did not open its choices with focus on their heading.");
            string[] makes = await Browser.EvaluateAsync<string[]>("[...document.querySelectorAll('[data-ag-make]')].map(b => b.dataset.agMake)") ?? [];
            Assert.Contains("blank", makes);
            Assert.Contains("xlsform", makes);
            Assert.False(await Browser.EvaluateAsync<bool>("document.getElementById('agList').offsetParent !== null"), "The list is still shown under New form.");
            await Browser.EvaluateAsync<bool>("(document.getElementById('agMakeHead').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })), true)");
            await WaitForAsync(Shown("#agGrid") + " && document.activeElement?.id === 'agNew'", "Escape did not close New form and return to its button.");

            // Blank form opens New item on the form step with Blank chosen.
            await ClickAsync("#agNew");
            await ClickAsync("[data-ag-make=blank]");
            await WaitForAsync("document.getElementById('addItem').open && document.getElementById('formPathBlank')?.checked === true",
                "Blank form did not open New item on the form step with Blank chosen.");
            await Browser.EvaluateAsync<bool>("(document.getElementById('addItem').close(), true)");

            Assert.Empty(await WritesAsync());
            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await RemoveAsync(item, formId);
        }
    }

    [Fact]
    public async Task A_forms_page_has_survey123s_tabs_each_an_address_showing_its_own_panel()
    {
        string formId = NewFormId();
        string item = await AddAsync(formId);

        try
        {
            (int published, string publication) = await AdminAsync(HttpMethod.Post, $"/admin/forms/{item}/publish", "{}");
            Assert.True(published == 200, $"Publishing answered {published}: {publication}");
            (string token, _) = await SignInAsync();

            await OpenAsync($"/studio/#/item/{item}?tab=analyze", token);
            // No one has answered yet, so Analyze counts none and says so.
            await WaitForAsync(Shown("#docFormAnalyze") + " && (document.getElementById('formAnalyzeCount')?.textContent || '').includes('Submissions: 0')",
                "?tab=analyze did not open Analyze with its count.");
            Assert.Equal(["Overview", "Design", "Analyze", "Data", "Collaborate", "Settings"],
                await Browser.EvaluateAsync<string[]>("[...document.querySelectorAll('#docTabs a')].map(a => a.textContent.trim())") ?? []);
            Assert.Equal("analyze", await Browser.EvaluateAsync<string>("document.querySelector('#docTabs [aria-current=page]').dataset.docTab"));
            Assert.EndsWith($"{item}/design", await Browser.EvaluateAsync<string>("[...document.querySelectorAll('#docTabs a')][1].getAttribute('href')"));
            Assert.Equal("Forms", await Browser.EvaluateAsync<string>("document.querySelector('#docCrumb a').textContent.trim()"));
            await AssertOnlyAsync("docFormAnalyze");

            await ClickAsync("[data-doc-tab=data]");
            await WaitForAsync(Shown("#docFormResults") + " && location.search === '?tab=data'", "Data did not show Results at ?tab=data.");
            await WaitForAsync(Shown("#formResultCount"), "Data showed no count of submissions.");
            await AssertOnlyAsync("docFormResults");
            Assert.Equal(0, await Browser.EvaluateAsync<int>("document.querySelectorAll('#docFormResults .formsum').length"));

            await ClickAsync("[data-doc-tab=collaborate]");
            await WaitForAsync(Shown("#docFormCollab") + " && " + Shown("#formCollabShare") + " && " + Shown("#formInbox")
                + " && location.search === '?tab=collaborate'",
                "Collaborate did not show who fills the form in, its Share and the Inbox.");
            await AssertOnlyAsync("docFormCollab");

            // Change who can fill it in… is the page's own Share.
            await ClickAsync("#formCollabShare");
            await WaitForAsync(Shown("input[name=formShareScope][value=public]"), "Change who can fill it in did not open the form's Share.");
            await Browser.EvaluateAsync<bool>("(document.querySelector('dialog[open]')?.close(), true)");

            await ClickAsync("[data-doc-tab=overview]");
            await WaitForAsync(Shown("#docForm") + " && location.search === ''", "Overview did not show the Form panel at the item's own address.");
            await AssertOnlyAsync("docForm");

            Assert.Empty(await WritesAsync());
            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await RemoveAsync(item, formId);
        }
    }

    [Fact]
    public async Task A_reader_finds_a_shared_form_under_Shared_with_me_and_has_three_tabs()
    {
        string run = Guid.NewGuid().ToString("N")[..8];
        string formId = "zz_fgal_" + run;
        string reader = "zz_fgr_" + run;
        string item = await AddAsync(formId);
        bool memberMade = false;

        try
        {
            (int shared, string sharing) = await AdminAsync(HttpMethod.Put, $"/admin/forms/{item}/sharing", "{\"sharing\":\"organization\"}");
            Assert.True(shared == 200, $"Sharing answered {shared}: {sharing}");
            string readerToken = await MemberAsync(reader);
            memberMade = true;

            await OpenAsync("/studio/#/forms/shared", readerToken);
            string card = $"[...document.querySelectorAll('#agGrid > li')].find(li => li.textContent.includes('{formId}'))";
            await WaitForAsync($"!!{card}", "A form shared with the organization is not under a member's Shared with me.");
            // A member is shown only what is shared with them, so their second list keeps that name (ADR-362 §5.23).
            Assert.Equal("Shared with me", await Browser.EvaluateAsync<string>("document.querySelector('#agScopes [aria-current=page]')?.textContent"));
            Assert.Equal(["Overview", "Analyze", "Data"],
                await Browser.EvaluateAsync<string[]>($"[...{card}.querySelectorAll('.agacts .aglinks > a')].map(a => a.textContent.trim())") ?? []);

            await OpenAsync($"/studio/#/item/{item}", readerToken);
            await WaitForAsync("document.querySelectorAll('#docTabs a').length > 0", "A reader's form page drew no tabs.");
            Assert.Equal(["Overview", "Analyze", "Data"],
                await Browser.EvaluateAsync<string[]>("[...document.querySelectorAll('#docTabs a')].map(a => a.textContent.trim())") ?? []);

            // An address a reader may not use falls back to Overview rather than to an empty page.
            await OpenAsync($"/studio/#/item/{item}?tab=collaborate", readerToken);
            await WaitForAsync("document.querySelector('#docTabs [aria-current=page]')?.dataset.docTab === 'overview'",
                "A reader sent to Collaborate was not given Overview.");
            Assert.False(await Browser.EvaluateAsync<bool>(Shown("#docFormCollab")), "A reader is shown Collaborate.");

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await RemoveAsync(item, formId);

            if (memberMade)
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/members/{reader}");
            }
        }
    }

    /// <summary>
    /// Forms is closed to a viewer — owner decision 2026-12-19, ADR-362 §5.24. The gallery says why and lists nothing,
    /// the launcher does not offer Forms, and a form shared with the organization is an item's page without Forms' tabs.
    /// </summary>
    [Fact]
    public async Task Forms_is_closed_to_a_viewer()
    {
        string run = Guid.NewGuid().ToString("N")[..8];
        string formId = "zz_fgv_" + run;
        string viewer = "zz_fgv_" + run;
        string item = await AddAsync(formId);
        bool memberMade = false;

        try
        {
            (int shared, string sharing) = await AdminAsync(HttpMethod.Put, $"/admin/forms/{item}/sharing", "{\"sharing\":\"organization\"}");
            Assert.True(shared == 200, $"Sharing answered {shared}: {sharing}");
            string token = await MemberAsync(viewer, role: "viewer");
            memberMade = true;

            await OpenAsync("/studio/#/forms", token);
            await WaitForAsync("(document.getElementById('agSays')?.textContent || '').includes('may only view')",
                "The Forms gallery did not tell a viewer it is closed to them.");
            Assert.Equal(0, await Browser.EvaluateAsync<int>("document.querySelectorAll('#agGrid > li').length"));
            Assert.False(await Browser.EvaluateAsync<bool>(Shown("#agNew")), "A viewer is offered New form.");
            Assert.False(await Browser.EvaluateAsync<bool>(Shown("#agScopes")), "A viewer is offered the gallery's lists.");
            await WaitForAsync("!!document.querySelector('#aplSheet [data-apl=dashboard]') && !!document.querySelector('#aplSheet [data-apl=form]')?.closest('li')?.hidden",
                "The launcher still offers Forms to a viewer.");
            Assert.False(await Browser.EvaluateAsync<bool>(Shown("#agAbout")), "A viewer is shown the gallery's description of an app closed to them.");

            await OpenAsync($"/studio/#/item/{item}", token);
            await WaitForAsync("document.querySelectorAll('#docTabs a').length > 0", "A viewer's form page drew no tabs.");
            Assert.Equal(["Overview"],
                await Browser.EvaluateAsync<string[]>("[...document.querySelectorAll('#docTabs a')].map(a => a.textContent.trim())") ?? []);
            Assert.False(await Browser.EvaluateAsync<bool>(Shown("#docFormResults")), "A viewer is shown the form's results.");
            // ux review 53: the page offered to open a form the server then refused, and told a reader to write its summary.
            Assert.Equal(0, await Browser.EvaluateAsync<int>("document.querySelectorAll('#formOpen').length"));
            Assert.Equal("No summary.", await Browser.EvaluateAsync<string>("document.querySelector('#docAbout p .hint')?.textContent.trim()"));

            NothingWentWrong(await PageErrorsAsync());
        }
        finally
        {
            await RemoveAsync(item, formId);

            if (memberMade)
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/members/{viewer}");
            }
        }
    }

    [Fact]
    public async Task The_dashboards_gallery_opens_and_New_dashboard_is_New_items_dashboard_step()
    {
        (string token, _) = await SignInAsync();
        await OpenAsync("/studio/#/dashboards", token);
        await WaitForAsync(Shown("#view-apps") + " && document.getElementById('agTitle').textContent === 'Dashboards'"
            + " && (document.querySelectorAll('#agGrid > li').length > 0)",
            "The Dashboards gallery did not open with its cards or its empty state.");
        Assert.Equal("New dashboard", await Browser.EvaluateAsync<string>("document.getElementById('agNew').textContent"));
        Assert.EndsWith("/studio/dashboards/organization",
            await Browser.EvaluateAsync<string>("new URL(document.querySelector('[data-ag-scope=organization]').href).pathname"));

        await ClickAsync("#agNew");
        await WaitForAsync("document.getElementById('addItem').open", "New dashboard did not open New item.");
        await Browser.EvaluateAsync<bool>("(document.getElementById('addItem').close(), true)");

        Assert.Empty(await WritesAsync());
        NothingWentWrong(await PageErrorsAsync());
    }

    // ----------------------------------------------------------------------------------------------------- the helpers

    /// <summary>Of a form's four panels, only this one is on screen.</summary>
    private async Task AssertOnlyAsync(string panel)
    {
        string[] shown = await Browser.EvaluateAsync<string[]>(
            "['docForm', 'docFormResults', 'docFormAnalyze', 'docFormCollab'].filter(id => { const e = document.getElementById(id);"
            + " return !!e && e.getClientRects().length > 0; })") ?? [];
        Assert.Equal([panel], shown);
    }

    private async Task TypeAsync(string selector, string text)
    {
        string quoted = JsonSerializer.Serialize(selector);
        string value = JsonSerializer.Serialize(text);
        bool typed = await Browser.EvaluateAsync<bool>(
            $"(() => {{ const e = document.querySelector({quoted}); if (!e) return false; e.focus(); "
            + $"e.value = {value}; e.dispatchEvent(new Event('input', {{ bubbles: true }})); return true; }})()");
        Assert.True(typed, $"There is no box matching '{selector}' on this screen.");
    }

    private static string NewFormId() => "zz_fgal_" + Guid.NewGuid().ToString("N")[..8];

    private static JsonObject Sheet(string name, string[] columns, params string[][] rows) => new()
    {
        ["name"] = name,
        ["columns"] = new JsonArray([.. columns.Select(c => (JsonNode?)c)]),
        ["rows"] = new JsonArray([.. rows.Select(r => (JsonNode?)new JsonArray([.. r.Select(c => (JsonNode?)c)]))]),
    };

    /// <summary>A form with a location, a name and a choice, added through the API.</summary>
    private async Task<string> AddAsync(string formId)
    {
        JsonObject model = new()
        {
            ["format"] = "xlsform/1",
            ["sheets"] = new JsonArray(
                Sheet("survey", ["type", "name", "label"],
                    ["geopoint", "konum", "Konum"], ["text", "ad", "Bina adı"], ["select_one hasar", "hasar", "Hasar"]),
                Sheet("choices", ["list_name", "name", "label"], ["hasar", "yok", "Yok"], ["hasar", "agir", "Ağır"]),
                Sheet("settings", ["form_title", "form_id"], ["Galeri", formId])),
        };
        (int status, string body) = await AdminAsync(HttpMethod.Post, "/admin/forms",
            new JsonObject { ["title"] = "Galeri " + formId, ["model"] = model }.ToJsonString());
        Assert.True(status == 201, $"Adding the form answered {status}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
    }

    private async Task RemoveAsync(string item, string formId)
    {
        foreach (string service in new[] { formId + "_inbox", formId + "_submit", formId })
        {
            await AdminAsync(HttpMethod.Delete, $"/admin/featureservices/{service}?folder=hosted&drop=true");
        }

        (int status, string body) = await AdminAsync(HttpMethod.Get, "/admin/domains");

        if (status == 200 && JsonNode.Parse(body) is { } domains)
        {
            foreach (JsonNode? domain in (domains["domains"] as JsonArray ?? []).Where(d => ((string?)d?["name"])?.StartsWith(formId, StringComparison.Ordinal) == true))
            {
                await AdminAsync(HttpMethod.Delete, $"/admin/domains/{(string?)domain!["id"]}");
            }
        }

        await AdminAsync(HttpMethod.Delete, $"/content/documents/{item}");
    }

    /// <summary>A member with the user role, signed in with the password they chose: a reader who is not the owner.</summary>
    private async Task<string> MemberAsync(string name, string role = "user")
    {
        (int made, string answer) = await AdminAsync(HttpMethod.Post, "/admin/members", JsonSerializer.Serialize(new { name, role }));
        Assert.True(made == 201, $"Making {name} answered {made}.");
        string issued = JsonDocument.Parse(answer).RootElement.GetProperty("password").GetString()!;

        (int s, string b) = await AsAsync(null, HttpMethod.Post, "/rest/auth/login", new { name, password = issued });
        Assert.True(s == 200, $"Signing in as {name} answered {s}.");
        string first = JsonDocument.Parse(b).RootElement.GetProperty("token").GetString()!;

        string chosen = "Zz" + Guid.NewGuid().ToString("N")[..20] + "!7";
        (s, _) = await AsAsync(first, HttpMethod.Post, "/rest/auth/password", new { currentPassword = issued, newPassword = chosen });
        Assert.True(s is >= 200 and < 300, $"Replacing {name}'s issued password answered {s}.");

        (s, b) = await AsAsync(null, HttpMethod.Post, "/rest/auth/login", new { name, password = chosen });
        Assert.True(s == 200, $"Signing in again as {name} answered {s}.");
        return JsonDocument.Parse(b).RootElement.GetProperty("token").GetString()!;
    }

    private async Task<(int Status, string Body)> AsAsync(string? token, HttpMethod method, string path, object? body = null)
    {
        using HttpRequestMessage request = new(method, new Uri($"{Root}{path}"));

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
