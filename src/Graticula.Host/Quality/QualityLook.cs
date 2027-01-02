using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host.Quality;

/// <summary>What one rule came to.</summary>
/// <param name="Checked">How many features were looked at.</param>
/// <param name="Faults">Those that break it, each with a place where it has one.</param>
/// <param name="More">Whether there are more than were counted.</param>
/// <param name="Srid">What the places are in.</param>
internal sealed record QualityLooked(long Checked, IReadOnlyList<QualityFault> Faults, bool More, int Srid);

/// <summary>Looks at a layer for a rule, with the rights of one person — ADR-403 §5.3, §5.4.</summary>
/// <param name="services">The services.</param>
/// <param name="who">Whose rights layers are read with.</param>
internal sealed class QualityLook(IServiceProvider services, RequestPrincipal who)
{
    /// <summary>The most findings of one rule in one run.</summary>
    public const int MostFaults = 10_000;

    /// <summary>The most shapes of one layer that are compared with others.</summary>
    public const int MostShapes = 300_000;

    /// <summary>The most different values that are held to compare others with.</summary>
    public const int MostTold = 2_000_000;

    private const int Page = 20_000;

    /// <summary>A layer by its service and index, or why this person may not use it.</summary>
    public async Task<PublishedLayer> LayerAsync(QualityLayer named, bool edit, CancellationToken cancellation)
    {
        string[] parts = named.Service.Split('/', 2);
        (string? folder, string name) = parts.Length == 2 ? (parts[0], parts[1]) : (null, parts[0]);
        PublishedLayer? layer = (await services.GetRequiredService<CatalogFallback>().FindServiceAsync(folder, name, cancellation).ConfigureAwait(false))
            .Service?.LayerOrTable(named.Layer);

        return layer is null || !LayerAccess.Evaluate(layer.Sharing, layer.Owner, who.Principal, who.Authorization, layer.SharedWith).IsAllowed()
            ? throw new QualityException($"Whoever saved this check sees no layer {named.Layer} in a service '{named.Service}'.")
            : CapabilityCeilings.Refuses(layer, "Query") ? throw new QualityException($"The rows of '{named}' are not given out.")
            : !layer.Definition.HasIntegerIdentity ? throw new QualityException($"'{named}' has no whole-number id, by which its features could be told apart.")
            : edit && LayerAccess.MayEdit(layer.Owner, layer.Sharing, layer.SharedWith, who.Principal, who.Authorization) == LayerAccess.EditRight.None
                ? throw new QualityException($"Whoever saved this check may not edit '{named}', where its findings are kept.")
            : layer;
    }

    /// <summary>A layer's rows, in the order of their ids.</summary>
    public async IAsyncEnumerable<Feature> RowsAsync(
        PublishedLayer layer, string? where, IReadOnlyList<string> fields, bool shapes, int? srid, [EnumeratorCancellation] CancellationToken cancellation)
    {
        (IFeatureSource source, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
        string id = layer.Definition.IntegerIdentityColumn!;
        long last = long.MinValue;

        while (true)
        {
            string paged = string.Create(CultureInfo.InvariantCulture, $"{id} > {last}");
            ParsedWhere parsed = Where(described, string.IsNullOrWhiteSpace(where) ? last == long.MinValue ? null : paged : last == long.MinValue ? where : $"({where}) AND {paged}") ?? default;
            int count = 0;

            await foreach (Feature row in source.ReadAsync(
                new FeatureQuery(Page, fields: fields, includeGeometry: shapes, orderBy: [new Graticula.Features.SortKey(id, false)], outSrid: srid, where: string.IsNullOrWhiteSpace(where) && last == long.MinValue ? null : parsed),
                cancellation).ConfigureAwait(false))
            {
                count++;
                last = long.Parse(row.Id, CultureInfo.InvariantCulture);
                yield return row;
            }

            if (count < Page)
            {
                yield break;
            }
        }
    }

    private static ParsedWhere? Where(LayerDescription described, string? text, string? at = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        Dictionary<string, FieldType> types = described.Fields.ToDictionary(f => f.Name, f => f.Type, StringComparer.Ordinal);

        if (WhereClause.TryParse(text, [.. types.Keys], LayerDefinition.Quote, out ParsedWhere where, out string? why, types))
        {
            return where;
        }

        // The commonest mistake is a name, which is said without what the parser adds for whoever calls it.
        Match name = Regex.Match(why ?? string.Empty, "^'([^']+)' is not a field of this layer\\.");
        throw new QualityException(name.Success ? $"This layer has no field named '{name.Groups[1].Value}'." : $"The condition cannot be read: {why}") { At = at };
    }

    /// <summary>Whether a rule's conditions can be read, each by itself, so that a refusal names the one it is about.</summary>
    /// <exception cref="QualityException">One of them cannot.</exception>
    public async Task ConditionsAsync(QualityRule rule, CancellationToken cancellation)
    {
        ServiceContexts contexts = services.GetRequiredService<ServiceContexts>();
        PublishedLayer layer = await LayerAsync(rule.Layer, edit: false, cancellation).ConfigureAwait(false);
        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        _ = Where(described, rule.Where, "where");
        _ = Where(described, rule.Expression, "expression");

        if (rule.Against is { } named && !string.IsNullOrWhiteSpace(rule.AgainstWhere))
        {
            PublishedLayer against = await LayerAsync(named, edit: false, cancellation).ConfigureAwait(false);
            (_, LayerDescription theirs) = await contexts.GetAsync(against, cancellation).ConfigureAwait(false);
            _ = Where(theirs, rule.AgainstWhere, "againstWhere");
        }
    }

    /// <summary>A field as the layer spells it.</summary>
    private static string Spelled(LayerDescription described, string field, QualityLayer layer) =>
        described.Fields.Select(f => f.Name).FirstOrDefault(f => f == field) ?? described.Fields.Select(f => f.Name).FirstOrDefault(f => f.Equals(field, StringComparison.OrdinalIgnoreCase))
            ?? throw new QualityException($"'{layer}' has no field '{field}'.");

    /// <summary>What a rule comes to now.</summary>
    /// <exception cref="QualityException">The rule cannot be done.</exception>
    public async Task<QualityLooked> LookAsync(QualityRule rule, int most, CancellationToken cancellation)
    {
        await ConditionsAsync(rule, cancellation).ConfigureAwait(false);
        PublishedLayer layer = await LayerAsync(rule.Layer, edit: false, cancellation).ConfigureAwait(false);
        (_, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
        rule = rule with
        {
            Field = rule.Field is { } field ? Spelled(described, field, rule.Layer) : null,
            Fields = [.. rule.Fields.Select(f => Spelled(described, f, rule.Layer))],
            Other = rule.Other is { } other ? Spelled(described, other, rule.Layer) : null,
        };

        return rule.OfShape ? await ShapesAsync(rule, layer, most, cancellation).ConfigureAwait(false) : await ValuesAsync(rule, layer, described, most, cancellation).ConfigureAwait(false);
    }

    private async Task<QualityLooked> ValuesAsync(QualityRule rule, PublishedLayer layer, LayerDescription described, int most, CancellationToken cancellation)
    {
        HashSet<string>? there = null;

        if (rule.Kind == "related")
        {
            PublishedLayer against = await LayerAsync(rule.Against!, edit: false, cancellation).ConfigureAwait(false);
            (_, LayerDescription theirs) = await services.GetRequiredService<ServiceContexts>().GetAsync(against, cancellation).ConfigureAwait(false);
            string key = Spelled(theirs, rule.AgainstField!, rule.Against!);
            there = new(StringComparer.Ordinal);

            await foreach (Feature row in RowsAsync(against, rule.AgainstWhere, [key], shapes: false, null, cancellation).ConfigureAwait(false))
            {
                if (QualityValues.Said(QualityValues.Plain(row[key])) is { } value && there.Add(value) && there.Count > MostTold)
                {
                    throw new QualityException($"'{rule.Against}' has more than {MostTold:N0} different values in '{key}'.");
                }
            }
        }

        string? where = rule.Kind != "expression" ? rule.Where : rule.Where is { } about ? $"({about}) AND ({rule.Expression})" : rule.Expression;
        string[] fields = [.. new[] { rule.Field, rule.Other }.OfType<string>().Concat(rule.Fields).Distinct(StringComparer.Ordinal)];
        QualityValues look = new(rule, described, there);
        List<QualityFault> faults = [];
        long count = 0;
        bool more = false;

        // For an expression only the wrong ones are read, so how many there are beside them is asked for.
        await foreach (Feature row in RowsAsync(layer, where, fields, shapes: false, null, cancellation).ConfigureAwait(false))
        {
            count++;

            foreach (QualityFault fault in look.Look(row))
            {
                if (faults.Count < most)
                {
                    faults.Add(fault);
                }
                else
                {
                    more = true;
                }
            }

            if (more && count > 1_000_000)
            {
                break;
            }
        }

        return new QualityLooked(count, await PlacedAsync(layer, faults, cancellation).ConfigureAwait(false), more, layer.Definition.Srid);
    }

    /// <summary>The faults with the places of their features.</summary>
    private async Task<IReadOnlyList<QualityFault>> PlacedAsync(PublishedLayer layer, List<QualityFault> faults, CancellationToken cancellation)
    {
        if (layer.GeometryType is null || faults.Count == 0)
        {
            return faults;
        }

        (IFeatureSource source, _) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
        Dictionary<string, Point> places = new(StringComparer.Ordinal);

        foreach (string[] some in faults.Where(f => f.Place is null).Select(f => f.Feature).Distinct(StringComparer.Ordinal).Chunk(1000))
        {
            long[] ids = [.. some.Select(s => long.Parse(s, CultureInfo.InvariantCulture))];

            await foreach (Feature row in source.ReadAsync(new FeatureQuery(ids.Length, fields: [], identities: ids, outSrid: layer.Definition.Srid), cancellation).ConfigureAwait(false))
            {
                if (row.Geometry is { IsEmpty: false } shape && GeometryMeasures.Anchor(shape) is { IsEmpty: false } place)
                {
                    places[row.Id] = place;
                }
            }
        }

        return [.. faults.Select(f => f.Place is null && places.TryGetValue(f.Feature, out Point? at) ? f with { Place = at } : f)];
    }

    private async Task<QualityLooked> ShapesAsync(QualityRule rule, PublishedLayer layer, int most, CancellationToken cancellation)
    {
        int srid = layer.Definition.Srid;

        if (layer.GeometryType is not { } kind)
        {
            throw new QualityException($"'{rule.Layer}' is a table: its rows are nowhere.");
        }

        bool lines = kind is GeometryKind.LineString or GeometryKind.MultiLineString;

        if (rule.Kind == "loose" && !lines)
        {
            throw new QualityException($"'{rule.Layer}' holds no lines, and only a line has ends.");
        }

        if (rule.Kind == "size" && kind is GeometryKind.Point or GeometryKind.MultiPoint)
        {
            throw new QualityException($"'{rule.Layer}' holds points, which have no size.");
        }

        QualityShapes shapes = new(services.GetRequiredService<IGeometryEngine>(), srid,
            await SpatialUnits.OfAsync(services.GetRequiredKeyedService<NpgsqlDataSource>(Program.DatastorePool), srid, cancellation).ConfigureAwait(false));

        if (rule.Kind is "empty" or "size")
        {
            List<QualityFault> faults = [];
            long count = 0;
            bool more = false;
            double? least = rule.Min is { } min ? double.Parse(min, CultureInfo.InvariantCulture) : null, largest = rule.Max is { } max ? double.Parse(max, CultureInfo.InvariantCulture) : null;

            await foreach (Feature row in RowsAsync(layer, rule.Where, [], shapes: true, srid, cancellation).ConfigureAwait(false))
            {
                count++;
                bool empty = row.Geometry is not { IsEmpty: false };
                double? size = rule.Kind == "size" && !empty ? shapes.Size(row.Geometry!) : null;

                if (rule.Kind == "empty" ? !empty : size is not { } is_ || ((least is null || is_ >= least) && (largest is null || is_ <= largest)))
                {
                    continue;
                }

                if (faults.Count == most)
                {
                    more = true;
                    break;
                }

                faults.Add(new QualityFault(row.Id, size is { } s ? s.ToString(s < 10 ? "0.###" : "0.#", CultureInfo.InvariantCulture) : null, null, empty ? null : GeometryMeasures.Anchor(row.Geometry!)));
            }

            return new QualityLooked(count, faults, more, srid);
        }

        List<QualityShapes.Shape> own = await ReadAsync(layer, rule.Layer, rule.Where, srid, cancellation).ConfigureAwait(false);
        List<QualityShapes.Shape>? against = null;

        if (rule.Against is { } named)
        {
            PublishedLayer theirs = await LayerAsync(named, edit: false, cancellation).ConfigureAwait(false);

            if (theirs.GeometryType is not { } theirKind)
            {
                throw new QualityException($"'{named}' is a table: its rows are nowhere.");
            }

            if (rule.Kind == "within" && rule.Distance == 0 && theirKind is not (GeometryKind.Polygon or GeometryKind.MultiPolygon))
            {
                throw new QualityException($"'{named}' holds no areas that anything could be inside.");
            }

            against = await ReadAsync(theirs, named, rule.AgainstWhere, srid, cancellation).ConfigureAwait(false);
        }

        (List<QualityFault> found, bool cut) = await shapes.LookAsync(rule, own, against, most, cancellation).ConfigureAwait(false);
        return new QualityLooked(own.Count, found, cut, srid);
    }

    private async Task<List<QualityShapes.Shape>> ReadAsync(PublishedLayer layer, QualityLayer named, string? where, int srid, CancellationToken cancellation)
    {
        List<QualityShapes.Shape> shapes = [];

        await foreach (Feature row in RowsAsync(layer, where, [], shapes: true, srid, cancellation).ConfigureAwait(false))
        {
            if (row.Geometry is not { IsEmpty: false } shape)
            {
                continue;
            }

            if (shapes.Count == MostShapes)
            {
                throw new QualityException($"'{named}' has more than {MostShapes:N0} features to compare. Say which ones the rule is about.");
            }

            shapes.Add(new QualityShapes.Shape(row.Id, shape, shape.Envelope));
        }

        return shapes;
    }
}
