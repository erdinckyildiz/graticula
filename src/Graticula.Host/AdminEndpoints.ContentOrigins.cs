using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// System › Settings › Sites in stories and apps — ADR-384 §5.4: which other sites' pages, pictures and videos a story, an
/// experience or a dashboard may show inside itself.
/// </summary>
internal static partial class AdminEndpoints
{
    private static void MapContentOrigins(WebApplication app)
    {
        app.MapGet("/admin/settings/content-origins", ContentOriginsAsync);
        app.MapPut("/admin/settings/content-origins", SetContentOriginsAsync);

        // Anybody may read it: the same list is in the security policy of every page it is for, and a page has to know
        // it to draw a link in place of a frame the browser would refuse without a word.
        app.MapGet("/studio/content-origins.json", async (HttpContext context, ContentOriginList origins, CancellationToken cancellation) =>
        {
            IReadOnlyList<StyleOrigin> allowed = await origins.CurrentAsync(cancellation).ConfigureAwait(false);
            context.Response.Headers.CacheControl = "no-cache";
            await Results.Json(new { origins = allowed.Select(o => o.Text) }).ExecuteAsync(context).ConfigureAwait(false);
        });
    }

    private static async Task ContentOriginsAsync(HttpContext context, ContentOriginList origins, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        await Results.Json(DescribeContentOrigins(await origins.ReadAsync(cancellation).ConfigureAwait(false)))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Replaces the list, whole, as the style sources' is replaced.</summary>
    private static async Task SetContentOriginsAsync(
        HttpContext context, StyleOriginsRequest request, ContentOriginList origins, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        if (!StyleOrigins.TryParseList(request.Origins, out IReadOnlyList<StyleOrigin> parsed, out string? refusal))
        {
            await AuditAsync(context, audit, "server.settings", ContentOriginList.Name,
                Detail(new { origins = request.Origins }), succeeded: false, cancellation).ConfigureAwait(false);
            await Refuse(context, 400, refusal!).ConfigureAwait(false);
            return;
        }

        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        IReadOnlyList<StyleOrigin> before = await origins.SetAsync(parsed, current?.Principal.Id, cancellation).ConfigureAwait(false);

        await AuditAsync(context, audit, "server.settings", ContentOriginList.Name,
            Detail(new { from = before.Select(o => o.Text), to = parsed.Select(o => o.Text) }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        await Results.Json(DescribeContentOrigins(await origins.ReadAsync(cancellation).ConfigureAwait(false)))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    private static object DescribeContentOrigins(OriginList.Reading reading) => new
    {
        origins = reading.Origins.Select(o => o.Text),
        most = StyleOrigins.MostOrigins,
        changedAt = reading.ChangedAt,
    };
}
