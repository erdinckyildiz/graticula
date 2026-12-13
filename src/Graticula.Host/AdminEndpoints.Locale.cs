using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>A change to the organisation's default language and number format — ADR-351. Empty or <c>auto</c> is the browser's.</summary>
internal sealed record LocaleRequest(string? Language, string? Numbers);

/// <summary>
/// Organization › Settings › General › Language and numbers — ADR-351: <c>GET</c>/<c>PUT /admin/settings/locale</c>
/// for the organisation's administrator, and <c>org-locale.js</c>, which every page loads before <c>i18n.js</c> and
/// anybody may read, because the sign-in page and a public form are in the organisation's language too.
/// </summary>
internal static partial class AdminEndpoints
{
    private static void MapOrganizationLocale(WebApplication app)
    {
        app.MapGet("/admin/settings/locale", LocaleSettingAsync);
        app.MapPut("/admin/settings/locale", SetLocaleSettingAsync);

        // The same bytes under every surface, as org-theme.css (ADR-034 condition 2). No file of this name exists in
        // wwwroot, so the file server falls through to it.
        foreach (string surface in (string[])["/server", "/studio", "/system"])
        {
            app.MapGet($"{surface}/org-locale.js", LocaleScriptAsync);
        }
    }

    private static object DescribeLocale(OrganizationLocale.Stored? locale, StoredSetting? stored) => new
    {
        language = locale?.Language ?? "auto",
        numbers = locale?.Numbers ?? "auto",
        changedAt = stored?.ChangedAt,
        languages = OrganizationLocale.Languages,
        numberStyles = OrganizationLocale.NumberStyles,
    };

    private static async Task LocaleSettingAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        StoredSetting? stored = await store.ReadAsync(OrganizationLocale.Setting, cancellation).ConfigureAwait(false);
        await Results.Json(DescribeLocale(OrganizationLocale.Read(stored?.Value), stored)).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task SetLocaleSettingAsync(
        HttpContext context, LocaleRequest request, IServerSettingStore store, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        if (OrganizationLocale.Check(request.Language, request.Numbers, out OrganizationLocale.Stored? locale) is { } refusal)
        {
            await AuditAsync(context, audit, "server.settings", OrganizationLocale.Setting,
                Detail(new { language = request.Language, numbers = request.Numbers }), succeeded: false, cancellation).ConfigureAwait(false);
            await Refuse(context, 400, refusal).ConfigureAwait(false);
            return;
        }

        StoredSetting? before = await store.ReadAsync(OrganizationLocale.Setting, cancellation).ConfigureAwait(false);
        OrganizationLocale.Stored? was = OrganizationLocale.Read(before?.Value);
        Guid? who = context.Features.Get<RequestPrincipal>()?.Principal.Id;

        await store.WriteAsync(OrganizationLocale.Setting, locale is null ? null : OrganizationLocale.Write(locale), who, cancellation)
            .ConfigureAwait(false);

        await AuditAsync(context, audit, "server.settings", OrganizationLocale.Setting,
            Detail(new
            {
                from = new { language = was?.Language ?? "auto", numbers = was?.Numbers ?? "auto" },
                to = new { language = locale?.Language ?? "auto", numbers = locale?.Numbers ?? "auto" },
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        StoredSetting? now = await store.ReadAsync(OrganizationLocale.Setting, cancellation).ConfigureAwait(false);
        await Results.Json(DescribeLocale(OrganizationLocale.Read(now?.Value), now)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The default as a script, asked about on every page load and answered 304 when nothing changed.</summary>
    private static async Task LocaleScriptAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        StoredSetting? stored = await store.ReadAsync(OrganizationLocale.Setting, cancellation).ConfigureAwait(false);
        string script = OrganizationLocale.Script(OrganizationLocale.Read(stored?.Value));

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
