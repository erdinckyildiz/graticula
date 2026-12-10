using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// A refusal of a signed-in ArcGIS client is answered as ArcGIS answers one: HTTP 200, with the code in the body's
/// <c>error</c> — ADR-329, D-563.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> The ArcGIS API for Python sends every request of a password sign-in with its token in
/// <c>X-Esri-Authorization</c>, and answers any HTTP status from 400 to 499 by sending the same request again with the
/// header removed (observed on the wire, ADR-325 §4). The second request has no identity and is refused for that, so
/// the member read <i>User does not exist</i>, <i>sign in</i> or <c>KeyError: 'jobId'</c> instead of the real reason.
/// ArcGIS itself answers its refusals with HTTP 200: measured 2026-12-10 on ArcGIS Online's portal and on a public
/// ArcGIS Server, for an unknown item, an unknown user, an unknown route, a refused write, a bad query, a bad edit and
/// an unknown job (ADR-329 §4).
/// </para>
/// <para>
/// <b>Narrow on purpose.</b> Only a request whose caller is signed in <i>and</i> sent the token in
/// <c>X-Esri-Authorization</c> — the channel whose removal is the defect — and only on the ArcGIS JSON faces:
/// <c>/sharing/rest</c> (not OAuth 2.0, whose errors RFC 6749 sends as 400, nor <c>generateToken</c>),
/// <c>/rest/services</c> (not the OGC faces under it, ADR-049, nor a tile) and <c>/rest/admin/services</c>.
/// An anonymous caller keeps every status it had: the Maps SDK's sign-in prompt (ADR-321 §5.5), 498 and 499,
/// and every monitor watching for them. Studio sends <c>Authorization: Bearer</c> and reads <c>response.ok</c>, so it
/// is untouched. Only the status changes: the body, and every decision behind it, are the handler's.
/// </para>
/// <para>
/// <b>A route that does not exist</b> is already answered in the envelope (V-53, Program.cs), and so is changed here
/// like any other refusal.
/// </para>
/// </remarks>
internal static class SignedInRefusals
{
    /// <summary>The header whose token the client drops when it resends.</summary>
    internal const string EsriHeader = "X-Esri-Authorization";

    /// <summary>Whether a request's refusals are answered with HTTP 200.</summary>
    /// <param name="context">The request.</param>
    /// <returns>Whether the caller is signed in by <c>X-Esri-Authorization</c> on an ArcGIS JSON face.</returns>
    internal static bool Applies(HttpContext context) =>
        context.Request.Headers.ContainsKey(EsriHeader)
        && context.Features.Get<RequestPrincipal>() is { Principal.IsAnonymous: false }
        && OnArcGisFace(context.Request.Path);

    /// <summary>Whether a path is on a face whose refusals ArcGIS answers with HTTP 200.</summary>
    /// <param name="path">The request's path.</param>
    /// <returns>Whether it is.</returns>
    internal static bool OnArcGisFace(PathString path)
    {
        if (path.StartsWithSegments("/sharing/rest", StringComparison.OrdinalIgnoreCase, out PathString below))
        {
            return !below.StartsWithSegments("/oauth2", StringComparison.OrdinalIgnoreCase)
                && !below.StartsWithSegments("/generateToken", StringComparison.OrdinalIgnoreCase);
        }

        if (path.StartsWithSegments("/rest/services", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/rest/admin/services", StringComparison.OrdinalIgnoreCase))
        {
            string text = path.Value ?? string.Empty;

            foreach (string face in OtherVocabularies)
            {
                if (text.Contains(face, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    /// <summary>Path parts of the faces that refuse in their own vocabulary or are not JSON documents.</summary>
    private static readonly string[] OtherVocabularies = ["/WMSServer", "/WFSServer", "/WCSServer", "/WMTS", "/KmlServer", "/tile/", "/tiles/"];

    /// <summary>The middleware.</summary>
    /// <param name="context">The request.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <returns>A task.</returns>
    internal static async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (!context.Request.Headers.ContainsKey(EsriHeader) || !OnArcGisFace(context.Request.Path))
        {
            await next().ConfigureAwait(false);
            return;
        }

        context.Response.OnStarting(() =>
        {
            HttpResponse response = context.Response;

            if (response.StatusCode is >= 400 and <= 499
                && IsJson(response.ContentType)
                && Applies(context))
            {
                response.StatusCode = StatusCodes.Status200OK;
            }

            return Task.CompletedTask;
        });

        await next().ConfigureAwait(false);
    }

    private static bool IsJson(string? contentType) =>
        contentType is not null && contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);
}
