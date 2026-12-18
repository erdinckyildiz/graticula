using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// The response headers that hold when everything else has already gone wrong.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added by the §66 security gate, 2026-08-15, and the finding was the shape
/// of the gap rather than its size.</b> Attachment downloads carried
/// <c>nosniff</c>, a sandboxing <c>Content-Security-Policy</c> and
/// <c>Content-Disposition: attachment</c> — carefully, by hand, because somebody
/// thought hard about the one surface that serves arbitrary user bytes. **Every
/// other response carried none of them.** That is the characteristic result of
/// protecting surfaces one at a time: the one that was considered is safe and
/// the default is bare.
/// </para>
/// <para>
/// <b>The REST directory is the reason this is not cosmetic.</b> It renders
/// user-supplied layer names, field aliases and folder names into HTML, and the
/// person reading that page is an administrator holding every privilege the
/// server has. The encoding is tested and correct; a policy is what stands
/// between an encoding mistake and a stolen session.
/// </para>
/// <para>
/// <b><c>Referrer-Policy</c> is the one with a named reason in
/// <see href="../../docs/security.md">security.md</see>.</b> ArcGIS
/// compatibility puts a token in the query string, and that document lists where
/// it leaks: logs, proxies, browser history, and <c>Referer</c> headers sent to
/// third parties. It then gives four mitigations — log redaction, preferring the
/// header form, short lifetimes, revocability — and **not one of them closes the
/// <c>Referer</c> channel**, which a single header does.
/// </para>
/// <para>
/// <b>Nothing already set is overwritten.</b> The attachment path deliberately
/// sends a stricter policy than the general one, and a middleware that stamped
/// over it would quietly relax the only surface that had been thought about.
/// </para>
/// </remarks>
internal static class SecurityHeaders
{
    /// <summary>
    /// The policy for the browsable HTML surfaces.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Derived from what the pages actually contain, not copied from a
    /// checklist.</b> They load no external resource by design — that decision
    /// is in ADR-023, so that the directory is legible when it is the only thing
    /// working — and they contain no script at all, which is asserted by a test
    /// rather than believed.
    /// </para>
    /// <para>
    /// So: nothing may load, scripts are forbidden outright rather than
    /// restricted, inline styles are permitted because the page carries its own
    /// <c>&lt;style&gt;</c> block, and forms may only post back here. A page
    /// that later needs a script must change this line, which is the point.
    /// </para>
    /// </remarks>
    private const string HtmlPolicy =
        "default-src 'none'; "
        + "style-src 'unsafe-inline'; "
        + "img-src 'self' data:; "
        + "form-action 'self'; "
        + "frame-ancestors 'none'; "
        + "base-uri 'none'";

    /// <summary>
    /// The policy for the console, which is the one HTML surface that is script.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-08-16 after <see cref="HtmlPolicy"/> silently disabled the
    /// console for a day — D-44.</b> That policy's own comment said the pages
    /// "contain no script at all, which is asserted by a test rather than
    /// believed", and it was true of the three server-rendered pages it was
    /// written for. The console is a fourth HTML surface and it is nothing but
    /// script, so `default-src 'none'` with no `script-src` blocked its inline
    /// block and its map SDK together. It rendered — inline styles were
    /// permitted — and then every button did nothing, and its sign-in form fell
    /// back to a native GET that wrote the password into the URL.
    /// </para>
    /// <para>
    /// <b>Its script is a file, not an inline block, so this needs no
    /// `'unsafe-inline'`.</b> That was the reason for splitting `console.js` out:
    /// `script-src 'self'` is a real restriction where `'unsafe-inline'` is
    /// close to none.
    /// </para>
    /// <para>
    /// <b><c>style-src 'self'</c> was added 2026-08-17, and its absence was the
    /// same fault a second time.</b> The console's stylesheet moved out of the
    /// page into <c>console.css</c> so that two surfaces could not drift apart,
    /// and this policy permitted inline style but no stylesheet file — so the
    /// console served every rule and the browser applied none of them. Unstyled,
    /// it still rendered: `.view { display: none }` never arrived, so all five
    /// screens stacked into one page. Blocked resources are invisible from the
    /// server, which is what makes this class of fault cost a day each time.
    /// <c>'unsafe-inline'</c> stays because the page still carries a handful of
    /// inline <c>style</c> attributes.
    /// </para>
    /// <para>
    /// <b>The rest of the width is the map SDK, and it is a cost ADR-020 §4 did
    /// not record.</b> Choosing Esri's CDN over a vendored library was argued on
    /// redistribution grounds and on being the demanding real client; nobody
    /// noted that it also puts a third-party origin into this server's security
    /// policy. It is written out here rather than hidden behind a wildcard so
    /// that the cost is visible to whoever revisits that decision — and so that
    /// an air-gapped deployment (Q-15), which cannot reach the CDN at all, is
    /// visibly a different policy and not a broken one.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The console's policy, with the map SDK's origin written into every source it needs.
    /// </summary>
    /// <param name="mapSdkOrigin">
    /// Scheme, host and port of <c>Graticula:MapSdkUrl</c> — never a path, because a
    /// Content-Security-Policy source is an origin.
    /// </param>
    /// <returns>The policy.</returns>
    /// <remarks>
    /// <para>
    /// <b>Built rather than written, since [ADR-034](../../docs/adr/ADR-034-server-and-studio.md)
    /// condition 3.</b> The origin used to be a literal here and two more times in the pages, so
    /// an operator who pointed the SDK somewhere else would have been refused by a policy still
    /// naming Esri's — a blocked script, a page with a dead map, and nothing the server can see.
    /// The condition's word for that is *trap*; §5e's decision is that the setting and the
    /// policy move together, and this is the half that makes them.
    /// </para>
    /// <para>
    /// <b>The origin appears in five sources and each is needed.</b> `script-src` for the SDK
    /// itself, `style-src` for its theme, `font-src` for its icon font, `img-src` for the sprite
    /// sheets it fetches, and `connect-src` because its AMD loader fetches modules with XHR.
    /// Dropping any one of them produces a map that half works, which is harder to diagnose than
    /// one that does not load at all.
    /// </para>
    /// </remarks>
    internal static string ConsolePolicyFor(string mapSdkOrigin) => ConsolePolicyFor(mapSdkOrigin, []);

    /// <summary>
    /// The console's policy, widened by the origins an administrator allows styles to fetch from — ADR-094.
    /// </summary>
    /// <param name="mapSdkOrigin">The map SDK's origin.</param>
    /// <param name="styleOrigins">
    /// The allowed style origins in their normalised spelling — <c>https://host[:port]</c> or
    /// <c>https://*.host</c>, each already a valid policy source.
    /// </param>
    /// <returns>The policy.</returns>
    /// <remarks>
    /// <para>
    /// <b>A style the server serves and the console's own maps cannot draw is D-44 a third time.</b>
    /// The console's maps load a service's style through the SDK and fetch what it names from the
    /// page, so a style drawing a vendor's tiles would be served correctly and drawn blank here,
    /// with the refusal visible only in the browser's console. The list the style check admits is
    /// therefore the list this policy admits, spelled once.
    /// </para>
    /// <para>
    /// <b><c>connect-src</c> and <c>img-src</c>, and nothing else.</b> Tiles, TileJSON, glyphs and
    /// sprite indexes are fetched; a sprite picture may be loaded as an image. Nothing a style names
    /// is a script, a stylesheet or a frame, so no other directive widens.
    /// </para>
    /// </remarks>
    internal static string ConsolePolicyFor(string mapSdkOrigin, IReadOnlyList<string> styleOrigins)
    {
        string extra = styleOrigins is { Count: > 0 } ? " " + string.Join(' ', styleOrigins) : string.Empty;

        return ConsolePolicyWith(mapSdkOrigin, extra);
    }

    private static string ConsolePolicyWith(string mapSdkOrigin, string extra) =>
        "default-src 'none'; "
        // <b>'wasm-unsafe-eval', and not 'unsafe-eval' — ADR-269, 2026-11-05.</b> The map SDK decodes a scene layer's
        // Draco geometry in WebAssembly, and without this source every Draco-compressed scene layer — Pro writes all of
        // them so — loaded, fetched its nodes and drew nothing, the compile refused in the console. This source admits
        // compiling WebAssembly and nothing else: `eval` and `new Function` stay refused.
        + $"script-src 'self' {mapSdkOrigin} 'wasm-unsafe-eval'; "
        + $"style-src 'self' 'unsafe-inline' {mapSdkOrigin}; "
        + $"img-src 'self' data: blob: {mapSdkOrigin} https://tile.openstreetmap.org{extra}; "
        // <b>blob:, since 2026-11-07 (ADR-280 condition 5).</b> The map SDK's Editor reads a 3D model the person
        // chose through a blob: address of that file, and with connect-src refusing it every upload said "an error
        // occurred while fetching a linked resource" after the server had kept the model. A blob: address names
        // bytes this page already holds; admitting it lets nothing leave the page that could not already.
        + $"connect-src 'self' blob: {mapSdkOrigin} https://tile.openstreetmap.org{extra}; "
        // <b>'self', since 2026-12-16 — ADR-359.</b> Studio's own typeface, IBM Plex, is served from /studio/fonts/.
        + $"font-src 'self' {mapSdkOrigin}; "
        + "worker-src blob:; "

        // <b>'self', since 2026-11-09 — ADR-287 §5.8.</b> The form designer shows its preview in a frame of
        // /forms/preview. 'self' admits only this origin, and every other page here refuses to be framed
        // (frame-ancestors 'none', X-Frame-Options DENY) — so what can actually load in a frame is that preview.
        + "frame-src 'self'; "
        + "form-action 'self'; "
        + "frame-ancestors 'none'; "

        // <b>'self', not 'none', since 2026-10-17</b>: the page names its surface in `<base href>` so that what it
        // loads by a relative path is found at any depth of a screen address (`/studio/user/root`). Only this
        // origin may be named, so an injected `<base>` still cannot send a relative load anywhere else.
        + "base-uri 'self'";

    /// <summary>
    /// The policy for everything else, which is a document rather than a page.
    /// </summary>
    /// <remarks>
    /// A JSON document, a tile or a glyph range has no business loading
    /// anything, and a browser told to render one directly should be unable to
    /// do anything with it.
    /// </remarks>
    private const string DocumentPolicy = "default-src 'none'; frame-ancestors 'none'";

    /// <summary>
    /// The form client's policy — ADR-287 §5.4 and §5.5, 2026-11-09.
    /// </summary>
    /// <remarks>
    /// <b>Its own, not the console's.</b> The page under <c>/forms/</c> is script like the console, but it loads no map
    /// SDK and no third-party origin, and it needs three things the console's policy refuses: a service worker from
    /// this origin (<c>worker-src 'self'</c>, where the console admits only <c>blob:</c>), its web app manifest
    /// (<c>manifest-src</c>), and previews of the photos, recordings and videos a person has just captured, which are
    /// <c>blob:</c> addresses of bytes the page already holds (<c>img-src</c>, <c>media-src</c>). Without this the form
    /// fell under <see cref="HtmlPolicy"/>, which forbids every script, and the page drew nothing.
    /// </remarks>
    internal const string FormsPolicy =
        "default-src 'none'; "
        + "script-src 'self'; "
        + "style-src 'self'; "

        // <b>OpenStreetMap's tiles, since 2026-11-09 — ADR-287 §5.15.</b> A location question draws its map over the
        // same ground Studio's previews use; a tile is an image and nothing else is admitted from there.
        // <b>And OpenTopoMap's, since 2026-11-15</b>, because the publisher chooses the ground (§5.15): the second of
        // the three a form can name (osm, topo, none). A policy that names origins cannot take a publisher's own address,
        // which is why there are three.
        + "img-src 'self' data: blob: https://tile.openstreetmap.org https://tile.opentopomap.org; "
        + "media-src 'self' blob:; "
        + "connect-src 'self'; "
        + "worker-src 'self'; "
        + "manifest-src 'self'; "

        // <b>Since 2026-12-16 — ADR-359.</b> The form is drawn in Studio's typeface, served from /studio/fonts/.
        + "font-src 'self'; "

        // <b>'self', since 2026-11-17 — ADR-287 §5.27.</b> A form's scripts (pulldata("@javascript")) run in a frame of
        // /forms/script-sandbox.html with sandbox="allow-scripts", an opaque origin the page cannot be reached from and
        // that cannot reach the page. 'self' admits only this origin, and every other page here refuses to be framed
        // (frame-ancestors 'none', X-Frame-Options DENY) — so what can actually load in a frame is that sandbox, or a
        // form's own page, which this origin may frame since ADR-361 §5.34.
        + "frame-src 'self'; "
        + "form-action 'self'; "
        + "frame-ancestors 'none'; "
        + "base-uri 'self'";

    /// <summary>The page a form's scripts run in (ADR-287 §5.27), served from <c>wwwroot/forms</c> with its own headers.</summary>
    internal const string FormScriptSandboxFile = "script-sandbox.html";

    /// <summary>
    /// The script sandbox's policy, built from the page itself: its one inline block admitted by hash and no other script,
    /// no connection of any kind (<c>default-src 'none'</c> covers <c>connect-src</c>, so neither the page nor a worker it
    /// starts can fetch), workers from <c>blob:</c> only, and framed by this origin alone — ADR-287 §5.27.
    /// </summary>
    /// <param name="page">The text of <c>script-sandbox.html</c>.</param>
    /// <returns>The policy, or a policy that admits no script at all when the page holds no script block.</returns>
    internal static string FormScriptSandboxPolicy(string page)
    {
        ArgumentNullException.ThrowIfNull(page);

        // An HTML parser reads CR LF as LF before it hashes a script (HTML's input stream preprocessing), and a checkout on
        // Windows writes CR LF: the hash is of the text the browser sees.
        string text = page.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        int open = text.IndexOf("<script>", StringComparison.Ordinal);
        int close = open < 0 ? -1 : text.IndexOf("</script>", open, StringComparison.Ordinal);
        string scripts = "'none'";

        if (open >= 0 && close > open)
        {
            byte[] digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text[(open + "<script>".Length)..close]));
            scripts = "'sha256-" + Convert.ToBase64String(digest) + "'";
        }

        return "default-src 'none'; script-src " + scripts + "; worker-src blob:; base-uri 'none'; form-action 'none'; frame-ancestors 'self'";
    }

    /// <summary>The form page as the designer's preview — the one address framed, and only by this origin (ADR-287 §5.8).</summary>
    internal const string FormPreviewPath = "/forms/preview";

    private static bool IsFormClient(PathString path) =>
        path.StartsWithSegments("/forms", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A form's own page, <c>/forms/{id}</c> — the second address the operator's sites may frame, since 2026-12-18
    /// (ADR-362 §5.3): Survey123's <i>Embed in website</i>. Only the page itself: the preview, the script sandbox and
    /// every other file under <c>/forms/</c> keep their own answer.
    /// <para>
    /// <b>And <c>/forms/fill.html</c>, which is the same document.</b> The form's service worker answers a visit to
    /// <c>/forms/{id}</c> with its stored copy of <c>fill.html</c>, headers and all, so a frame that loaded once was
    /// refused on its second load while that copy said <c>frame-ancestors 'none'</c> (measured 2026-12-18).
    /// </para>
    /// </summary>
    /// <param name="path">The request path.</param>
    /// <returns>True for <c>/forms/fill.html</c>, and for <c>/forms/</c> followed by a 32-character item id, with or
    /// without a closing slash.</returns>
    internal static bool IsFormPage(PathString path)
    {
        string text = path.Value ?? string.Empty;
        if (text.Equals("/forms/fill.html", StringComparison.OrdinalIgnoreCase)) return true;
        if (!text.StartsWith("/forms/", StringComparison.OrdinalIgnoreCase)) return false;
        ReadOnlySpan<char> id = text.AsSpan("/forms/".Length).TrimEnd('/');
        if (id.Length != 32) return false;
        foreach (char c in id)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a path belongs to one of the two application surfaces.
    /// </summary>
    /// <remarks>
    /// <b>Two paths since ADR-034, and this is the one place that knows the list.</b> The
    /// application was `/console` and is now `/server` and `/studio`; a policy that named one
    /// of them would leave the other served under the document policy — no `script-src`, no
    /// `style-src 'self'` — which is D-44 exactly, twice over. The check is a helper rather
    /// than a repeated literal for that reason.
    /// </remarks>
    /// <param name="path">The request path.</param>
    /// <returns>True for a surface.</returns>
    private static bool IsSurface(PathString path) =>
        path.StartsWithSegments("/server", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/studio", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/system", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The one address another site may frame: a scene's embed view (ADR-275). Everything else stays unframable.
    /// </summary>
    internal const string EmbedPath = "/studio/scene-embed.html";

    /// <summary>
    /// A form's own page's policy (<see cref="IsFormPage"/>): the form client's, framable by this origin and by the sites the
    /// operator names. This origin since 2026-12-18 — ADR-361 §5.34, an experience's Survey123 widget frames the page, and
    /// a page this server serves gains nothing by refusing a frame of its own origin, which can already do anything the
    /// page can (INFERRED (vv)).
    /// </summary>
    /// <param name="embedOrigins">The operator's sites (<c>Graticula:EmbedOrigins</c>).</param>
    /// <returns>The policy.</returns>
    internal static string FormPagePolicy(IReadOnlyList<string> embedOrigins) =>
        FormsPolicy.Replace("frame-ancestors 'none'", "frame-ancestors 'self'" + string.Concat((embedOrigins ?? []).Select(o => " " + o)), StringComparison.Ordinal);

    /// <summary>A policy's <c>frame-ancestors</c> widened to the operator's list, for the embed address only.</summary>
    internal static string Framable(string policy, IReadOnlyList<string> embedOrigins) =>
        embedOrigins.Count == 0 ? policy
            : policy.Replace("frame-ancestors 'none'", "frame-ancestors " + string.Join(' ', embedOrigins), StringComparison.Ordinal);

    /// <summary>Stamps the headers on every response.</summary>
    /// <param name="app">The application.</param>
    /// <param name="https">Whether this server requires HTTPS, for HSTS.</param>
    /// <param name="mapSdkOrigin">
    /// Where the console's map SDK is fetched from — <c>Graticula:MapSdkUrl</c>'s origin.
    /// </param>
    /// <param name="embedOrigins">The sites that may frame the embed address (ADR-275); none frames anything otherwise.</param>
    public static void UseSecurityHeaders(this WebApplication app, bool https, string mapSdkOrigin, IReadOnlyList<string>? embedOrigins = null)
    {
        IReadOnlyList<string> embedders = embedOrigins ?? [];
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapSdkOrigin);

        string consolePolicy = ConsolePolicyFor(mapSdkOrigin);

        app.Use(async (context, next) =>
        {
            // <b>A surface's policy names the allowed style origins — ADR-094.</b> Read before the
            // pipeline runs, because the hook below cannot wait on a store; the list is held for thirty
            // seconds, so this is a memory read on almost every request and a store read on the rest.
            string surfacePolicy = consolePolicy;

            if (IsSurface(context.Request.Path)
                && context.RequestServices.GetService(typeof(StyleOriginList)) is StyleOriginList styleOrigins)
            {
                IReadOnlyList<Graticula.Api.ArcGis.StyleOrigin> allowed =
                    await styleOrigins.CurrentAsync(context.RequestAborted).ConfigureAwait(false);

                if (allowed.Count > 0)
                {
                    surfacePolicy = ConsolePolicyFor(mapSdkOrigin, [.. allowed.Select(o => o.Text)]);
                }
            }

            // <b>On starting, not here.</b> Headers set before the pipeline runs
            // would be written even on a response the endpoint replaced, and
            // headers set after it are too late — the response may already be on
            // the wire. This is the one hook that fires exactly once, just
            // before the first byte.
            context.Response.OnStarting(() =>
            {
                IHeaderDictionary headers = context.Response.Headers;

                Set(headers, "X-Content-Type-Options", "nosniff");

                // no-referrer rather than same-origin: the thing being protected
                // is a credential in the URL, and same-origin still sends the
                // full URL to ourselves — into our own access log, by a second
                // route that the log redaction does not cover.
                //
                // <b>Except on the console, and the reason is measured rather than
                // assumed.</b> A tile service asked for identification and got
                // none, so it served a 256×256 PNG reading "Access blocked" in
                // place of every tile — the same URL answers with the real tile
                // when a Referer is present. That was tested directly: no Referer
                // gives a 6.9 KB warning image, our origin as Referer gives a
                // 40 KB map.
                //
                // `strict-origin-when-cross-origin` sends the **origin only** —
                // no path, no query — so the credential this header exists to
                // protect still cannot leave. What a third party learns is that
                // this server exists, which it learns from the request anyway.
                Set(headers, "Referrer-Policy",
                    IsSurface(context.Request.Path)
                        ? "strict-origin-when-cross-origin"
                        : "no-referrer");

                // X-Frame-Options as well as frame-ancestors, because they are
                // not the same age and not every proxy and browser in a
                // ten-year-old estate honours the newer one.
                // ADR-275: the embed address, framed by the operator's sites, says so in frame-ancestors alone —
                // X-Frame-Options cannot name a list, and a browser that reads both obeys the stricter.
                bool formPage = IsFormPage(context.Request.Path);
                bool embed = embedders.Count > 0
                    && (context.Request.Path.Equals(EmbedPath, StringComparison.OrdinalIgnoreCase) || formPage);

                // ADR-287 §5.8: the form designer frames the form page's preview, from this origin and no other.
                bool preview = context.Request.Path.Equals(FormPreviewPath, StringComparison.OrdinalIgnoreCase);

                // ADR-361 §5.34: an experience's Survey123 widget frames a form's own page from this origin, so that page
                // is framable by this origin whether or not the operator names other sites.
                if (preview || (formPage && !embed))
                {
                    Set(headers, "X-Frame-Options", "SAMEORIGIN");
                }
                else if (!embed)
                {
                    Set(headers, "X-Frame-Options", "DENY");
                }

                bool html = headers.ContentType.ToString()
                    .StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

                // <b>By path, not by content type, and the console is the reason
                // the distinction exists.</b> Three of the four HTML surfaces
                // here genuinely carry no script and their policy should keep
                // saying so; the fourth is an application. Deciding on content
                // type alone is what produced one policy for four pages with
                // different needs — and the page that needed something else broke
                // silently, because a blocked script logs nothing the server can
                // see.
                bool console = IsSurface(context.Request.Path);

                Set(headers, "Content-Security-Policy",
                    formPage ? FormPagePolicy(embedders)
                    : embed ? Framable(surfacePolicy, embedders) : console ? surfacePolicy
                    : preview ? FormsPolicy.Replace("frame-ancestors 'none'", "frame-ancestors 'self'", StringComparison.Ordinal)
                    : IsFormClient(context.Request.Path) ? FormsPolicy : html ? HtmlPolicy : DocumentPolicy);

                if (https)
                {
                    // Two years, and no preload directive. Preloading is a
                    // decision about somebody's domain that this server has no
                    // business taking on their behalf, and it is close to
                    // irreversible.
                    Set(headers, "Strict-Transport-Security", "max-age=63072000; includeSubDomains");
                }

                return Task.CompletedTask;
            });

            await next(context).ConfigureAwait(false);
        });
    }

    /// <summary>Sets a header only if the response has not already spoken.</summary>
    private static void Set(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name))
        {
            headers[name] = value;
        }
    }
}
