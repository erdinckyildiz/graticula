using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// <c>portals/{id}/settings</c> and its <c>update</c> — ADR-382: the banner and the two access notices, as ArcGIS's REST
/// reference writes them and the ArcGIS API for Python's <c>gis.org_settings</c> and <c>gis.admin.ux</c> read and send them.
/// </summary>
internal static partial class PortalEndpoints
{
    /// <summary>What a client sends that is not a setting.</summary>
    private static readonly HashSet<string> NotSettings = new(StringComparer.OrdinalIgnoreCase) { "f", "token", "culture" };

    private static void MapPortalSettings(WebApplication app)
    {
        // Anybody's to read: a portal shows its notice to whoever has not signed in.
        Discoverable(app, $"{Path}/portals/{{id}}/settings", PortalSettingsAsync).Governed(SharingGovernedExtensions.Public);
        app.MapPost($"{Path}/portals/{{id}}/settings/update", UpdatePortalSettingsAsync)
            .Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
    }

    private static bool Here(HttpContext context, string id) =>
        id.Equals("self", StringComparison.OrdinalIgnoreCase) || id.Equals(PortalId(context), StringComparison.OrdinalIgnoreCase);

    private static async Task<IResult> PortalSettingsAsync(HttpContext context, string id, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!Here(context, id))
        {
            return Unknown("Organization");
        }

        OrganizationNotices.Stored notices = OrganizationNotices.Read((await store.ReadAsync(OrganizationNotices.Setting, cancellation).ConfigureAwait(false))?.Value);
        ProjectAnnouncements announcements = context.RequestServices.GetRequiredService<ProjectAnnouncements>();

        return Results.Json(new
        {
            informationalBanner = notices.Banner,
            anonymousAccessNotice = notices.Anonymous,
            authenticatedAccessNotice = notices.Authenticated,
            portalConfigProperties = new { enterpriseAnnouncementEnabled = await announcements.WantedAsync(cancellation).ConfigureAwait(false) },
        });
    }

    private static async Task<IResult> UpdatePortalSettingsAsync(
        HttpContext context, string id, IServerSettingStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!Here(context, id))
        {
            return Unknown("Organization");
        }

        if (!context.Features.Get<RequestPrincipal>()!.Authorization.Allows(Privilege.AdminManageServer))
        {
            return PortalError(403, "The organization's settings are changed by an administrator who may manage the server.");
        }

        if (!context.Request.HasFormContentType)
        {
            return PortalError(400, "Send the settings as form fields.");
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        OrganizationNotices.Banner? banner = null;
        OrganizationNotices.Notice? anonymous = null, members = null;
        bool? announcements = null;
        string? wrong = null;

        foreach ((string name, string value) in form.Where(p => !NotSettings.Contains(p.Key)).Select(p => (p.Key, p.Value.ToString())))
        {
            wrong ??= name switch
            {
                "informationalBanner" => OrganizationNotices.Parse(value, name, out banner),
                "anonymousAccessNotice" => OrganizationNotices.Parse(value, name, out anonymous),
                "authenticatedAccessNotice" => OrganizationNotices.Parse(value, name, out members),
                "portalConfigProperties" => ConfigProperties(value, out announcements),
                _ => $"'{name}' is not a setting this portal has. It has informationalBanner, anonymousAccessNotice, authenticatedAccessNotice and "
                    + "portalConfigProperties.enterpriseAnnouncementEnabled.",
            };
        }

        if (wrong is not null)
        {
            return PortalError(400, wrong);
        }

        ProjectAnnouncements source = context.RequestServices.GetRequiredService<ProjectAnnouncements>();
        bool change = announcements is { } wanted && wanted != await source.WantedAsync(cancellation).ConfigureAwait(false);

        // One switch for the server, so its administrator's where it holds several organisations. Refused before anything is saved.
        if (change && !PortalAdminEndpoints.MayRead(context))
        {
            return PortalError(403, "Announcements are turned on and off for the whole server, by its system administrator.");
        }

        if (change && announcements is true && !source.Allowed)
        {
            return PortalError(409, PortalAdminEndpoints.NotAllowed);
        }

        if (await AdminEndpoints.ChangeNoticesAsync(context, store, audit, new OrganizationNotices.Stored(banner, anonymous, members), cancellation)
            .ConfigureAwait(false) is { } refusal)
        {
            return PortalError(400, refusal);
        }

        if (change)
        {
            await PortalAdminEndpoints.WantAsync(context, announcements!.Value, cancellation).ConfigureAwait(false);
        }

        return Results.Json(new { success = true });
    }

    private static string? ConfigProperties(string text, out bool? announcements)
    {
        announcements = null;

        try
        {
            if (JsonNode.Parse(text) is not JsonObject properties)
            {
                return "'portalConfigProperties' is not a JSON object.";
            }

            if (properties.FirstOrDefault(p => p.Key != "enterpriseAnnouncementEnabled").Key is { } unknown)
            {
                return $"'portalConfigProperties.{unknown}' is not a setting this portal has; it has enterpriseAnnouncementEnabled.";
            }

            announcements = properties["enterpriseAnnouncementEnabled"]?.GetValue<bool>();
            return null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return "'portalConfigProperties.enterpriseAnnouncementEnabled' is true or false.";
        }
    }
}
