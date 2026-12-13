using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>A change to the organisation's theme — ADR-350.</summary>
/// <param name="Palette">A preset's key or <c>custom</c>; null keeps the one stored.</param>
/// <param name="Header">The bar's colour, for <c>custom</c>.</param>
/// <param name="Action">The buttons' colour, for <c>custom</c>.</param>
/// <param name="Logo">A new logo as a data address; null keeps the one stored.</param>
/// <param name="RemoveLogo">True to remove the logo.</param>
internal sealed record ThemeRequest(string? Palette, string? Header, string? Action, string? Logo, bool? RemoveLogo);

/// <summary>
/// Organization › Settings › Theme — ADR-350: <c>GET</c>/<c>PUT /admin/settings/theme</c> for the organisation's
/// administrator, and the two addresses every Studio page loads, <c>/studio/org-theme.css</c> and
/// <c>/studio/org-logo.img</c>, which anybody may read because the sign-in page wears the organisation's colours too.
/// </summary>
internal static partial class AdminEndpoints
{
    /// <summary>The rules the theme's properties are read by, from <c>wwwroot/org-theme-rules.css</c>; read once.</summary>
    private static readonly Lazy<string> ThemeRules = new(() =>
    {
        string path = Path.Combine(AppContext.BaseDirectory, "wwwroot", "org-theme-rules.css");
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    });

    private static void MapOrganizationTheme(WebApplication app)
    {
        app.MapGet("/admin/settings/theme", ThemeSettingAsync);
        app.MapPut("/admin/settings/theme", SetThemeSettingAsync);

        // Under every surface, as surface.js is, because the console's page names its surface in <base href>; only
        // Studio's answers with a theme (ADR-350 §3). No file of either name exists in wwwroot, so the file server
        // falls through to these.
        foreach (string surface in (string[])["/server", "/studio", "/system"])
        {
            bool studio = surface == "/studio";
            app.MapGet($"{surface}/org-theme.css", (HttpContext context, IServerSettingStore store, CancellationToken cancellation) =>
                ThemeCssAsync(context, store, studio, cancellation));
            app.MapGet($"{surface}/org-logo.img", ThemeLogoAsync);
        }
    }

    private static object DescribeTheme(OrganizationTheme.Stored? theme, StoredSetting? stored, StoredSetting? logo) => new
    {
        palette = theme?.Palette ?? "graticula",
        header = theme?.Header ?? OrganizationTheme.Default.Header,
        action = theme?.Action ?? OrganizationTheme.Default.Action,
        logo = logo is null ? null : $"/studio/org-logo.img?v={logo.ChangedAt.ToUnixTimeMilliseconds()}",
        changedAt = stored?.ChangedAt,
        presets = OrganizationTheme.Presets.Select(p => new { key = p.Key, name = p.Name, header = p.Header, action = p.Action }),
        logoLimit = OrganizationTheme.LogoLimit,
    };

    /// <summary>The organisation's theme, its presets and its logo's address — for its administrator.</summary>
    private static async Task ThemeSettingAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        StoredSetting? stored = await store.ReadAsync(OrganizationTheme.Setting, cancellation).ConfigureAwait(false);
        StoredSetting? logo = await store.ReadAsync(OrganizationTheme.LogoSetting, cancellation).ConfigureAwait(false);
        await Results.Json(DescribeTheme(OrganizationTheme.Read(stored?.Value), stored, logo)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Stores the organisation's theme, its logo, or both; Graticula's own theme is stored as nothing.</summary>
    private static async Task SetThemeSettingAsync(
        HttpContext context, ThemeRequest request, IServerSettingStore store, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        StoredSetting? stored = await store.ReadAsync(OrganizationTheme.Setting, cancellation).ConfigureAwait(false);
        OrganizationTheme.Stored? before = OrganizationTheme.Read(stored?.Value);
        OrganizationTheme.Stored? theme = before;

        if (request.Palette is not null)
        {
            if (OrganizationTheme.Check(request.Palette, request.Header, request.Action, out theme) is { } refusal)
            {
                await AuditAsync(context, audit, "server.settings", OrganizationTheme.Setting,
                    Detail(new { palette = request.Palette, header = request.Header, action = request.Action }), succeeded: false, cancellation)
                    .ConfigureAwait(false);
                await Refuse(context, 400, refusal).ConfigureAwait(false);
                return;
            }
        }

        string? logoValue = null;
        if (request.Logo is not null && request.RemoveLogo is not true)
        {
            if (OrganizationTheme.CheckLogo(request.Logo, out string type, out byte[] bytes, out _) is { } refusal)
            {
                await Refuse(context, 400, refusal).ConfigureAwait(false);
                return;
            }

            // Stored as the type the bytes are, not the type the browser claimed.
            logoValue = $"data:{type};base64,{Convert.ToBase64String(bytes)}";
        }

        Guid? who = context.Features.Get<RequestPrincipal>()?.Principal.Id;

        if (request.Palette is not null)
        {
            await store.WriteAsync(OrganizationTheme.Setting, theme is null ? null : OrganizationTheme.Write(theme), who, cancellation)
                .ConfigureAwait(false);
        }

        if (logoValue is not null || request.RemoveLogo is true)
        {
            await store.WriteAsync(OrganizationTheme.LogoSetting, logoValue, who, cancellation).ConfigureAwait(false);
        }

        await AuditAsync(context, audit, "server.settings", OrganizationTheme.Setting,
            Detail(new
            {
                from = before?.Palette ?? "graticula",
                to = theme?.Palette ?? "graticula",
                header = theme?.Header,
                action = theme?.Action,
                logo = request.RemoveLogo is true ? "removed" : logoValue is null ? "kept" : "replaced",
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        StoredSetting? now = await store.ReadAsync(OrganizationTheme.Setting, cancellation).ConfigureAwait(false);
        StoredSetting? logo = await store.ReadAsync(OrganizationTheme.LogoSetting, cancellation).ConfigureAwait(false);
        await Results.Json(DescribeTheme(OrganizationTheme.Read(now?.Value), now, logo)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The stylesheet every Studio page loads: empty for Graticula's own theme, the organisation's colours otherwise.
    /// Asked about on every page load and answered 304 when nothing changed, as the console's own stylesheet is.
    /// </summary>
    private static async Task ThemeCssAsync(HttpContext context, IServerSettingStore store, bool studio, CancellationToken cancellation)
    {
        string css;

        if (!studio)
        {
            css = "/* Server and System keep the product's own look (ADR-350 section 3). */\n";
        }
        else
        {
            StoredSetting? stored = await store.ReadAsync(OrganizationTheme.Setting, cancellation).ConfigureAwait(false);
            StoredSetting? logo = await store.ReadAsync(OrganizationTheme.LogoSetting, cancellation).ConfigureAwait(false);
            (string, int)? shown = null;

            if (logo is not null && OrganizationTheme.CheckLogo(logo.Value, out _, out _, out int width) is null)
            {
                shown = ($"/studio/org-logo.img?v={logo.ChangedAt.ToUnixTimeMilliseconds()}", width);
            }

            css = OrganizationTheme.Css(OrganizationTheme.Read(stored?.Value), shown, ThemeRules.Value);
        }

        string tag = $"\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(css)))[..16]}\"";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.ETag = tag;

        if (context.Request.Headers.IfNoneMatch == tag)
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        context.Response.ContentType = "text/css; charset=utf-8";
        await context.Response.WriteAsync(css, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// The organisation's logo. Its address carries the time it was set, so it is kept for a year and a new logo is a
    /// new address; 404 when there is none.
    /// </summary>
    private static async Task ThemeLogoAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        StoredSetting? logo = await store.ReadAsync(OrganizationTheme.LogoSetting, cancellation).ConfigureAwait(false);

        if (logo is null || OrganizationTheme.CheckLogo(logo.Value, out string type, out byte[] bytes, out _) is not null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.Headers.CacheControl = context.Request.Query.ContainsKey("v")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.ContentType = type;
        await context.Response.Body.WriteAsync(bytes, cancellation).ConfigureAwait(false);
    }
}
