using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>A change to the organisation's banner and notices — ADR-382; what is left out stays as it is.</summary>
internal sealed record NoticesRequest(OrganizationNotices.Banner? Banner, OrganizationNotices.Notice? Anonymous, OrganizationNotices.Notice? Members);

/// <summary>
/// Organization › Settings › Banner and notices — ADR-382: <c>GET</c>/<c>PUT /admin/settings/notices</c> for the
/// organisation's administrator, and <c>org-notices.js</c>, which every page loads and anybody may read, because the
/// sign-in page is where a notice matters most.
/// </summary>
internal static partial class AdminEndpoints
{
    /// <summary>The drawing code, from <c>wwwroot/org-notices-draw.js</c>; read once.</summary>
    private static readonly Lazy<string> NoticesDraw = new(() =>
    {
        string path = Path.Combine(AppContext.BaseDirectory, "wwwroot", "org-notices-draw.js");
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    });

    private static void MapOrganizationNotices(WebApplication app)
    {
        app.MapGet("/admin/settings/notices", NoticesSettingAsync);
        app.MapPut("/admin/settings/notices", SetNoticesSettingAsync);

        // The same bytes under every surface, as org-locale.js (ADR-034 condition 2).
        foreach (string surface in (string[])["/server", "/studio", "/system"])
        {
            app.MapGet($"{surface}/org-notices.js", NoticesScriptAsync);
        }
    }

    private static object DescribeNotices(StoredSetting? stored)
    {
        OrganizationNotices.Stored notices = OrganizationNotices.Read(stored?.Value);
        return new { banner = notices.Banner, anonymous = notices.Anonymous, members = notices.Authenticated, changedAt = stored?.ChangedAt };
    }

    private static async Task NoticesSettingAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        await Results.Json(DescribeNotices(await store.ReadAsync(OrganizationNotices.Setting, cancellation).ConfigureAwait(false)))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task SetNoticesSettingAsync(
        HttpContext context, NoticesRequest request, IServerSettingStore store, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        if (await ChangeNoticesAsync(context, store, audit, new OrganizationNotices.Stored(request.Banner, request.Anonymous, request.Members), cancellation)
            .ConfigureAwait(false) is { } refusal)
        {
            await Refuse(context, 400, refusal).ConfigureAwait(false);
            return;
        }

        await Results.Json(DescribeNotices(await store.ReadAsync(OrganizationNotices.Setting, cancellation).ConfigureAwait(false)))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Stores what is named of the three and leaves the rest, whichever door it came through; the refusal, or null.</summary>
    internal static async Task<string?> ChangeNoticesAsync(
        HttpContext context, IServerSettingStore store, IAuditLog audit, OrganizationNotices.Stored asked, CancellationToken cancellation)
    {
        OrganizationNotices.Banner? banner = null;
        OrganizationNotices.Notice? anonymous = null, members = null;

        string? refusal = asked.Banner is { } b ? OrganizationNotices.Check(b, out banner) : null;
        refusal ??= asked.Anonymous is { } a ? OrganizationNotices.Check(a, out anonymous) : null;
        refusal ??= asked.Authenticated is { } m ? OrganizationNotices.Check(m, out members) : null;

        if (refusal is not null)
        {
            return refusal;
        }

        OrganizationNotices.Stored before = OrganizationNotices.Read((await store.ReadAsync(OrganizationNotices.Setting, cancellation).ConfigureAwait(false))?.Value);
        OrganizationNotices.Stored now = new(banner ?? before.Banner, anonymous ?? before.Anonymous, members ?? before.Authenticated);
        Guid? who = context.Features.Get<RequestPrincipal>()?.Principal.Id;
        await store.WriteAsync(OrganizationNotices.Setting, now == OrganizationNotices.None ? null : OrganizationNotices.Write(now), who, cancellation).ConfigureAwait(false);

        // What was shown and to whom is the point of the record: an organisation is asked what its users had accepted.
        await AuditAsync(context, audit, "server.settings", OrganizationNotices.Setting, Detail(new { from = before, to = now }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        return null;
    }

    /// <summary>What to draw, asked about on every page load and answered 304 when nothing changed.</summary>
    private static async Task NoticesScriptAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        StoredSetting? stored = await store.ReadAsync(OrganizationNotices.Setting, cancellation).ConfigureAwait(false);
        string script = OrganizationNotices.Script(OrganizationNotices.Read(stored?.Value), NoticesDraw.Value);
        string tag = $"\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script)))[..16]}\"";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.ETag = tag;

        if (context.Request.Headers.IfNoneMatch == tag)
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        context.Response.ContentType = "text/javascript; charset=utf-8";
        await context.Response.WriteAsync(script, cancellation).ConfigureAwait(false);
    }
}
