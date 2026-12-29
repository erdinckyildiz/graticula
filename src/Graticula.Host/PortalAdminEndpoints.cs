using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Platform.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host;

/// <summary>Whether the project's announcements are read — ADR-382 §5.3.</summary>
internal sealed record AnnouncementsRequest(bool Enabled);

/// <summary>
/// <c>/portaladmin/system/announcements</c>, as ArcGIS Enterprise 12.2's Portal Administrator API answers it — ADR-382 §5.4 — and
/// <c>/admin/announcements</c>, which the console draws from. The rest of <c>/portaladmin</c> is not here.
/// </summary>
/// <remarks>
/// <b>For whoever runs the server.</b> An announcement is about the software, so where a deployment holds several organisations it
/// is its system administrator's and not each organisation's.
/// </remarks>
internal static class PortalAdminEndpoints
{
    /// <summary>Why they cannot be turned on where the deployment turned everything of the kind off.</summary>
    internal const string NotAllowed = "This deployment is set to contact nobody (GRATICULA_TELEMETRY=off), so announcements stay off until that is changed.";

    private const string Refused = "Announcements are for an administrator of this server.";

    public static void MapPortalAdmin(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        foreach (string root in (string[])["/portaladmin/system/announcements", "/arcgis/portaladmin/system/announcements"])
        {
            app.MapMethods(root, ["GET", "HEAD", "POST"], ListAsync).Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
            app.MapMethods($"{root}/{{id}}", ["GET", "HEAD", "POST"], OneAsync).Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
            app.MapPost($"{root}/{{id}}/dismiss", DismissAsync).Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
        }

        app.MapGet("/admin/announcements", ConsoleAsync);
        app.MapPut("/admin/announcements", SetAsync);
        app.MapPost("/admin/announcements/{id}/dismiss", DismissAsync);
    }

    /// <summary>Whether the caller runs the server: may manage it, and is the system administrator where it holds several organisations.</summary>
    internal static bool MayRead(HttpContext context)
    {
        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        return current is not null && current.Authorization.Allows(Privilege.AdminManageServer) && (!TenantScope.MultiTenant || current.IsSystemAdministrator);
    }

    private static IResult Error(int code, string message) =>
        Results.Json(new { status = "error", messages = new[] { message }, code, error = new { code, message, details = Array.Empty<string>() } }, statusCode: code);

    private static IResult? Refuse(HttpContext context) =>
        MayRead(context) ? null
            : context.Features.Get<RequestPrincipal>() is not { } who || who.Principal.IsAnonymous ? Error(401, "Sign in to read announcements.") : Error(403, Refused);

    private static async Task<IResult> ListAsync(HttpContext context, ProjectAnnouncements source, CancellationToken cancellation) =>
        Refuse(context) ?? Results.Json(new
        {
            announcements = (await source.ListAsync(cancellation).ConfigureAwait(false))
                .Select(a => new { announcementId = a.Id, title = a.Title, publicationDate = a.Published.ToUnixTimeMilliseconds() }),
        });

    private static async Task<IResult> OneAsync(HttpContext context, string id, ProjectAnnouncements source, NpgsqlDataSource root, CancellationToken cancellation)
    {
        if (Refuse(context) is { } refused)
        {
            return refused;
        }

        return (await source.ListAsync(cancellation).ConfigureAwait(false)).FirstOrDefault(a => a.Id == id) is { } found
            ? Results.Json(Written(found, (await DismissedAsync(context, root, cancellation).ConfigureAwait(false)).Contains(id))) : Error(404, "There is no such announcement.");
    }

    private static object Written(ProjectAnnouncement a, bool dismissed) => new
    {
        announcementId = a.Id,
        title = a.Title,
        description = a.Description,
        linkText = a.LinkText,
        linkUrl = a.LinkUrl,
        severity = a.Severity,
        dismissed,
        publicationDate = a.Published.ToUnixTimeMilliseconds(),
        expirationDate = a.Expires?.ToUnixTimeMilliseconds(),
        translations = a.Translations,
    };

    private static async Task<IResult> ConsoleAsync(HttpContext context, ProjectAnnouncements source, NpgsqlDataSource root, CancellationToken cancellation)
    {
        if (Refuse(context) is { } refused)
        {
            return refused;
        }

        HashSet<string> dismissed = await DismissedAsync(context, root, cancellation).ConfigureAwait(false);
        return Results.Json(new
        {
            allowed = source.Allowed,
            enabled = await source.WantedAsync(cancellation).ConfigureAwait(false),
            readAt = (await source.ReadAtAsync(cancellation).ConfigureAwait(false))?.ToUnixTimeMilliseconds(),
            announcements = (await source.ListAsync(cancellation).ConfigureAwait(false)).Select(a => Written(a, dismissed.Contains(a.Id))),
        });
    }

    private static async Task<IResult> SetAsync(HttpContext context, AnnouncementsRequest request, ProjectAnnouncements source, NpgsqlDataSource root, CancellationToken cancellation)
    {
        if (Refuse(context) is { } refused)
        {
            return refused;
        }

        if (request.Enabled && !source.Allowed)
        {
            return Error(409, NotAllowed);
        }

        await WantAsync(context, request.Enabled, cancellation).ConfigureAwait(false);

        if (request.Enabled)
        {
            // Read now rather than tomorrow: whoever turns them on is looking.
            await source.TryFetchAsync(cancellation).ConfigureAwait(false);
        }

        return await ConsoleAsync(context, source, root, cancellation).ConfigureAwait(false);
    }

    /// <summary>Turns them on or off, and says who did.</summary>
    internal static async Task WantAsync(HttpContext context, bool enabled, CancellationToken cancellation)
    {
        IServerSettingStore store = context.RequestServices.GetRequiredService<IServerSettingStore>();
        StoredSetting? before = await store.WriteAsync(ProjectAnnouncements.Setting, enabled ? null : "off", context.Features.Get<RequestPrincipal>()?.Principal.Id, cancellation)
            .ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, context.RequestServices.GetRequiredService<IAuditLog>(), "server.settings", ProjectAnnouncements.Setting,
            AdminEndpoints.Detail(new { from = before?.Value ?? "on", to = enabled ? "on" : "off" }), succeeded: true, cancellation).ConfigureAwait(false);
    }

    private static async Task<IResult> DismissAsync(HttpContext context, string id, ProjectAnnouncements source, NpgsqlDataSource root, CancellationToken cancellation)
    {
        if (Refuse(context) is { } refused)
        {
            return refused;
        }

        if ((await source.ListAsync(cancellation).ConfigureAwait(false)).All(a => a.Id != id))
        {
            return Error(404, "There is no such announcement.");
        }

        await using NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand(
            "insert into announcement_dismissed (principal_id, announcement_id) values (@who, @id) on conflict do nothing");
        command.Parameters.AddWithValue("who", context.Features.Get<RequestPrincipal>()!.Principal.Id);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        return Results.Json(new { status = "success" });
    }

    private static async Task<HashSet<string>> DismissedAsync(HttpContext context, NpgsqlDataSource root, CancellationToken cancellation)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        await using NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand("select announcement_id from announcement_dismissed where principal_id = @who");
        command.Parameters.AddWithValue("who", context.Features.Get<RequestPrincipal>()!.Principal.Id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
