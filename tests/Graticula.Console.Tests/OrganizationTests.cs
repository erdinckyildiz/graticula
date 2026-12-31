using System;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Console.Tests;

/// <summary>
/// Studio's Organization — ADR-189: Members and Settings across the top, and Settings a column of short pages down
/// its left, as Portal's Organization is. Members, roles, sign-in, apps and the map settings came from Server, and
/// their old addresses land here.
/// </summary>
public sealed class OrganizationTests : ConsoleTest
{
    private const string Lit =
        "[...document.querySelectorAll('#tabs a[aria-current]')].map(a => a.dataset.tab).join(',')";

    private const string Top =
        "[...document.querySelectorAll('.view.on > nav.orgstrip a')]"
        + ".map(a => (a.getAttribute('aria-current') ? '*' : '') + a.textContent.trim()).join(' ')";

    private const string Side =
        "[...document.querySelectorAll('.view.on > nav.subpages a')]"
        + ".map(a => (a.getAttribute('aria-current') ? '*' : '') + a.textContent.trim()).join('|')";

    [Fact]
    public async Task Studios_bar_is_home_content_map_scene_groups_and_organization()
    {
        (string token, _) = await SignInAsync();

        await OpenAsync("/studio/#/content", token);

        await WaitForAsync("document.querySelectorAll('#tabs a').length > 0", "Studio drew no section bar.");

        // ADR-360: Home first, as Portal's bar has it.
        Assert.Equal("Home,Content,Map,Scene,Groups,Organization", await Browser.EvaluateAsync<string>(
            "[...document.querySelectorAll('#tabs a')].map(a => a.textContent.trim()).join(',')"));

        NothingWentWrong(await PageErrorsAsync());
    }

    [Theory]
    // ADR-372: Collaborations between servers, for an administrator of a server of one organization too.
    // Utility services went to System and General came first — ADR-221 §5.3 and §5.5.
    [InlineData("members", "view-members", "*Members Settings", "")]
    [InlineData("general", "view-general", "Members *Settings", "*General|Theme|Map|Geocoding|AI assistants|Member roles|Security|Collaborations|Webhooks")]
    // ADR-350: the organization's colours and logo, after General.
    [InlineData("orgtheme", "view-orgtheme", "Members *Settings", "General|*Theme|Map|Geocoding|AI assistants|Member roles|Security|Collaborations|Webhooks")]
    [InlineData("orgsettings", "view-orgsettings", "Members *Settings", "General|Theme|*Map|Geocoding|AI assistants|Member roles|Security|Collaborations|Webhooks")]
    // D-529: the organization's locator order.
    [InlineData("orggeocoding", "view-orggeocoding", "Members *Settings", "General|Theme|Map|*Geocoding|AI assistants|Member roles|Security|Collaborations|Webhooks")]
    // 2026-12-14: the assistant and AI clients (MCP), out of General onto a page of their own.
    [InlineData("orgai", "view-orgai", "Members *Settings", "General|Theme|Map|Geocoding|*AI assistants|Member roles|Security|Collaborations|Webhooks")]
    [InlineData("roles", "view-roles", "Members *Settings", "General|Theme|Map|Geocoding|AI assistants|*Member roles|Security|Collaborations|Webhooks")]
    [InlineData("signin", "view-signin", "Members *Settings", "General|Theme|Map|Geocoding|AI assistants|Member roles|*Security|Collaborations|Webhooks")]
    [InlineData("apps", "view-signin", "Members *Settings", "General|Theme|Map|Geocoding|AI assistants|Member roles|*Security|Collaborations|Webhooks")]
    // ADR-266 condition 2: Webhooks last, for the administrator the portal's webhooks API answers.
    [InlineData("webhooks", "view-webhooks", "Members *Settings", "General|Theme|Map|Geocoding|AI assistants|Member roles|Security|Collaborations|*Webhooks")]
    public async Task Each_page_marks_its_place_in_the_strip_and_the_column(string screen, string view, string top, string side)
    {
        (string token, _) = await SignInAsync();

        await OpenAsync($"/studio/#/{screen}", token);

        await WaitForAsync(
            $"document.getElementById('{view}')?.classList.contains('on')",
            $"#/{screen} did not open {view}.");

        Assert.Equal("members", await Browser.EvaluateAsync<string>(Lit));
        Assert.Equal(top, await Browser.EvaluateAsync<string>(Top));
        Assert.Equal(side, await Browser.EvaluateAsync<string>(Side));

        NothingWentWrong(await PageErrorsAsync());
    }

    [Fact]
    public async Task A_servers_old_address_for_a_moved_page_opens_it_in_studio()
    {
        (string token, _) = await SignInAsync();

        await OpenAsync("/server/#/roles", token);

        await WaitForAsync(
            "location.pathname.startsWith('/studio') && document.getElementById('view-roles')?.classList.contains('on')",
            "/server/#/roles did not land on Studio's Member roles.");

        NothingWentWrong(await PageErrorsAsync());
    }

    [Fact]
    public async Task The_column_moves_between_the_settings_pages()
    {
        (string token, _) = await SignInAsync();

        await OpenAsync("/studio/#/orgsettings", token);

        await WaitForAsync(
            "document.querySelectorAll('.view.on > nav.subpages a').length === 9",
            "Settings drew no column of nine pages (Geocoding joined it, D-529; AI assistants, 2026-12-14; Theme, ADR-350; Collaborations, ADR-372).");

        await ClickAsync(".view.on > nav.subpages a[href$='/roles']");

        await WaitForAsync(
            "document.getElementById('view-roles')?.classList.contains('on')",
            "Pressing Member roles did not open it.");

        Assert.Contains("*Member roles", await Browser.EvaluateAsync<string>(Side) ?? string.Empty, StringComparison.Ordinal);

        NothingWentWrong(await PageErrorsAsync());
    }
}
