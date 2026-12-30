using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// A join view as ArcGIS's <c>addToDefinition</c> writes one — ADR-368 §5.5: a view layer whose
/// <c>viewLayerDefinition</c> holds a <c>table</c>, and that table's one <c>relatedTables</c> entry.
/// </summary>
internal static partial class ArcGisAdminEndpoints
{
    private static bool NamesATable(JsonElement layer) =>
        layer.GetProperty("adminLayerInfo").GetProperty("viewLayerDefinition").TryGetProperty("table", out JsonElement table)
        && table.ValueKind == JsonValueKind.Object;

    /// <summary>The join of an empty service, through Studio's own door.</summary>
    private static async Task<IReadOnlyList<(int Id, string Name)>?> AddJoinLayerAsync(
        HttpContext context, PublishedService service, List<JsonElement> entries, CancellationToken cancellation)
    {
        if (entries.Count != 1 || service.LayersAndTables.Count > 0)
        {
            await RefuseAsync(context, 400,
                "A join view here holds one layer, in a service that holds none yet. Make a service for each join. Nothing was added.")
                .ConfigureAwait(false);
            return null;
        }

        (AdminEndpoints.JoinViewRequest? request, string source, string? wrong) = ReadJoinLayer(entries[0]);

        if (request is null)
        {
            await RefuseAsync(context, 400, wrong + " Nothing was added.").ConfigureAwait(false);
            return null;
        }

        IServiceProvider services = context.RequestServices;
        (int LayerIndex, string LayerName, object Said, bool? Matched)? placed = null;

        (int status, string? message) = await PortalEndpoints.InnerStatusAsync(context, async () =>
            placed = await AdminEndpoints.PlaceJoinAsync(
                context, source, service.Folder, service.Name, service.Sharing, request,
                services.GetRequiredService<IAdminCatalog>(), services.GetRequiredService<PostgresLayerCatalog>(),
                services.GetRequiredService<PostGisImporter>(), services.GetRequiredService<ServiceContexts>(),
                services.GetRequiredService<IAuditLog>(), cancellation).ConfigureAwait(false)).ConfigureAwait(false);

        if (placed is not { } made)
        {
            await RefuseAsync(context, status is >= 400 ? status : 400, message ?? "The join view was not made.").ConfigureAwait(false);
            return null;
        }

        return [(made.LayerIndex, made.LayerName)];
    }

    /// <summary>ArcGIS's join as this server's, or the sentence that says what it cannot be.</summary>
    internal static (AdminEndpoints.JoinViewRequest? Request, string Source, string? Wrong) ReadJoinLayer(JsonElement layer)
    {
        JsonElement table = layer.GetProperty("adminLayerInfo").GetProperty("viewLayerDefinition").GetProperty("table");

        static string? Text(JsonElement of, string name) =>
            of.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static int? Number(JsonElement of, string name) =>
            of.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : null;

        static string[] Names(JsonElement of, string name) =>
            of.TryGetProperty(name, out JsonElement value)
                ? value.ValueKind == JsonValueKind.Array
                    ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
                    : value.ValueKind == JsonValueKind.String
                        ? value.GetString()!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        : []
                : [];

        // A list of fields, or null for "*" and for nothing said.
        static List<(string Name, string Source, string? Statistic)>? Fields(JsonElement of) =>
            of.TryGetProperty("sourceLayerFields", out JsonElement value) && value.ValueKind == JsonValueKind.Array
                ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object).Select(v =>
                    (Text(v, "name") ?? Text(v, "source") ?? string.Empty, Text(v, "source") ?? Text(v, "name") ?? string.Empty, Text(v, "statisticType")))]
                : null;

        if (Text(table, "sourceServiceName") is not { Length: > 0 } source || Number(table, "sourceLayerId") is not { } sourceLayer)
        {
            return (null, string.Empty, "'table' names the layer it shows: sourceServiceName and sourceLayerId.");
        }

        if (!table.TryGetProperty("relatedTables", out JsonElement related) || related.ValueKind != JsonValueKind.Array || related.GetArrayLength() != 1)
        {
            return (null, source, "'table' has one entry in relatedTables here: a join view joins one layer or table.");
        }

        JsonElement other = related[0];

        if (Text(other, "sourceServiceName") is not { Length: > 0 } joined || Number(other, "sourceLayerId") is not { } joinedLayer)
        {
            return (null, source, "'relatedTables' names what is joined: sourceServiceName and sourceLayerId.");
        }

        string[] parents = Names(other, "parentKeyFields");
        string[] keys = Names(other, "keyFields");

        if (parents.Length == 0 || parents.Length != keys.Length)
        {
            return (null, source, "'parentKeyFields' and 'keyFields' name the fields that must be equal, as many in one as in the other.");
        }

        string? spatial = layer.GetProperty("adminLayerInfo").GetProperty("viewLayerDefinition").TryGetProperty("filter", out JsonElement area)
            && area.ValueKind != JsonValueKind.Null ? "filter" : null;

        if (spatial is not null)
        {
            return (null, source, "A view here is filtered by its rows (viewDefinitionQuery), not by an area; viewLayerDefinition's filter is not taken.");
        }

        List<(string Name, string Source, string? Statistic)>? own = Fields(table);
        List<(string Name, string Source, string? Statistic)>? theirs = Fields(other);

        if (own?.FirstOrDefault(f => !string.Equals(f.Name, f.Source, StringComparison.OrdinalIgnoreCase)) is { Name: { Length: > 0 } } renamed)
        {
            return (null, source, $"'{renamed.Source}' would be called '{renamed.Name}': the fields of the layer a join view shows keep their names here, and a joined field may take another. Rename the joined one.");
        }

        string mode = JoinDefinition.All;
        List<JoinOrder> order = [];

        if (other.TryGetProperty("topFilter", out JsonElement top) && top.ValueKind == JsonValueKind.Object)
        {
            if (Number(top, "topCount") is { } count and not 1)
            {
                return (null, source, $"'topFilter' keeps the first match here, and topCount is {count}. Leave topFilter out for every match.");
            }

            mode = JoinDefinition.First;

            foreach (string by in Names(top, "orderByFields"))
            {
                string[] words = by.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                order.Add(new JoinOrder(words[0], words.Length > 1 && words[1].Equals("DESC", StringComparison.OrdinalIgnoreCase)));
            }
        }

        AdminEndpoints.JoinStatisticAsked[]? figures = null;

        if (theirs?.Any(f => f.Statistic is not null) == true)
        {
            mode = JoinDefinition.Summary;
            order.Clear();
            figures = [.. theirs.Where(f => f.Statistic is not null).Select(f => new AdminEndpoints.JoinStatisticAsked(f.Statistic, f.Source, f.Name))];
        }

        string? filter = Text(layer, "viewDefinitionQuery");

        return (new AdminEndpoints.JoinViewRequest(
            null, sourceLayer, joined, null, joinedLayer,
            string.Equals(Text(other, "type"), "INNER", StringComparison.OrdinalIgnoreCase) ? "inner" : "left",
            mode,
            [.. parents.Zip(keys, (p, k) => new JoinPair(p, k))],
            own is null ? null : [.. own.Select(f => f.Source)],
            figures is not null ? null : theirs is null ? null : [.. theirs.Select(f => new AdminEndpoints.JoinFieldAsked(f.Source, f.Name))],
            [.. order], figures, filter, null), source, null);
    }

    /// <summary>A kept join as ArcGIS's administrative document writes it.</summary>
    private static object JoinDocument(PublishedService source, PublishedLayer layer, PublishedService joined, JoinDefinition join) => new
    {
        table = new
        {
            name = source.Name,
            sourceServiceName = source.Name,
            sourceLayerId = layer.LayerIndex,
            sourceLayerFields = join.TargetFields.Select(f => new { name = f, source = f }),
            relatedTables = new[]
            {
                new
                {
                    name = joined.Name,
                    sourceServiceName = joined.Name,
                    sourceLayerId = join.Layer,
                    sourceLayerFields = join.Mode == JoinDefinition.Summary
                        ? join.Statistics.Where(s => s.Type != JoinDefinition.CountOfRows).Select(s => (object)new { name = s.As, source = s.Field, statisticType = s.Type })
                        : join.Fields.Select(f => (object)new { name = f.As, source = f.Name }),
                    type = join.KeepsUnmatched ? "LEFT" : "INNER",
                    parentKeyFields = join.On.Select(p => p.Target),
                    keyFields = join.On.Select(p => p.Join),
                    topFilter = join.Mode != JoinDefinition.First ? null : new
                    {
                        groupByFields = string.Join(",", join.On.Select(p => p.Join)),
                        orderByFields = string.Join(",", join.Order.Select(o => o.Field + (o.Descending ? " DESC" : " ASC"))),
                        topCount = 1,
                    },
                },
            },
            materialized = false,
        },
    };
}
