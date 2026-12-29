using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Host.Geocoding;
using Graticula.Host.Mcp;
using Graticula.Platform.Postgres;
using Graticula.Platform.Tenancy;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// A setting an organisation's administrator may change is stored per organisation — ADR-204 §5d, ADR-344 §5.4.1.
/// </summary>
/// <remarks>
/// <b>Twice on 2026-12-11.</b> <c>/admin/settings/mcp</c> and <c>/admin/settings/locators</c> were on the tenant
/// administrator's allowlist (<see cref="TenantRouting.OrganisationOwn"/>), so each organisation's administrator could
/// change them, and their values were stored once for the deployment: one organisation turning MCP's edit tier off, or
/// reordering its geocoders, did it for all of them. The allowlist and the store's list of organisational settings were
/// two lists of one fact (D-46). This holds them together: every settings path on the allowlist must be named here with
/// the settings it writes, and each of those must be stored per organisation.
/// </remarks>
public sealed class AnOrganisationsSettingIsKeptPerOrganisationTests
{
    private static readonly Guid Venture = new("20000000-0000-0000-0000-0000000003a1");

    /// <summary>Each settings path an organisation's administrator may write, and the stored settings behind it.</summary>
    private static readonly Dictionary<string, string[]> Written = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/admin/settings/basemaps"] = [BasemapGallery.GalleryName, BasemapGallery.DefaultName],
        ["/admin/settings/item-comments"] = [PortalEndpoints.CommentsSetting],
        ["/admin/settings/locators"] = [GeocodeServerEndpoints.LocatorOrderSetting],
        ["/admin/settings/mcp"] = [McpEndpoints.Setting],
        ["/admin/settings/assistant"] = [Graticula.Host.Assistant.AssistantSettings.Name],
        ["/admin/settings/theme"] = [OrganizationTheme.Setting, OrganizationTheme.LogoSetting],
        ["/admin/settings/locale"] = [OrganizationLocale.Setting],
        ["/admin/settings/notices"] = [OrganizationNotices.Setting],
    };

    [Fact]
    public void Every_settings_path_an_organisation_administers_is_named_here()
    {
        string[] allowed = [.. TenantRouting.OrganisationOwn.Where(p => p.StartsWith("/admin/settings/", StringComparison.OrdinalIgnoreCase))];
        string[] unnamed = [.. allowed.Where(p => !Written.ContainsKey(p))];

        Assert.True(unnamed.Length == 0,
            $"{string.Join(", ", unnamed)} is on the tenant administrator's allowlist and not named in this test. Say which settings it writes, "
            + "and make each one organisational in PostgresServerSettingStore, or one organisation's change will be every organisation's.");
    }

    [Fact]
    public void Every_setting_behind_them_is_stored_per_organisation()
    {
        using (TenantScope.Enter(Venture))
        {
            string[] shared = [.. Written.Values.SelectMany(v => v).Where(s => PostgresServerSettingStore.Scoped(s) == s)];

            Assert.True(shared.Length == 0,
                $"{string.Join(", ", shared)} can be changed by an organisation's administrator and is stored once for the deployment. "
                + "Add it to PostgresServerSettingStore.Organisational.");
        }
    }
}
