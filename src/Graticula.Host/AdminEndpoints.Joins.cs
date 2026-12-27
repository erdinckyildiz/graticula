using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// Hosted join views — ADR-368: a view whose rows are one hosted layer's with another's fields beside them.
/// </summary>
internal static partial class AdminEndpoints
{
    /// <summary>What <c>POST …/joins</c> reads. The service in the address is the one whose features the view shows.</summary>
    /// <param name="Name">The view's service name.</param>
    /// <param name="Layer">The layer whose features the view shows.</param>
    /// <param name="JoinService">The service of the joined layer; the same service when absent.</param>
    /// <param name="JoinFolder">Its folder; the same folder when absent.</param>
    /// <param name="JoinLayer">The joined layer or table.</param>
    /// <param name="Type"><c>left</c> or <c>inner</c>; left when absent.</param>
    /// <param name="Mode"><c>first</c>, <c>statistics</c> or <c>all</c>; first when absent.</param>
    /// <param name="On">The fields held equal.</param>
    /// <param name="TargetFields">The layer's own fields to show; all when absent.</param>
    /// <param name="Fields">The joined fields to show; all but its ids and the matched fields when absent.</param>
    /// <param name="Order">Which match is the first; the lowest object id when absent.</param>
    /// <param name="Statistics">The figures of a <c>statistics</c> join, beside the number of matches.</param>
    /// <param name="Definition">A filter over the view's fields, joined ones included.</param>
    /// <param name="Sharing">private, organization or public; private when absent.</param>
    internal sealed record JoinViewRequest(
        string? Name,
        int Layer,
        string? JoinService,
        string? JoinFolder,
        int JoinLayer,
        string? Type,
        string? Mode,
        JoinPair[]? On,
        string[]? TargetFields,
        JoinFieldAsked[]? Fields,
        JoinOrder[]? Order,
        JoinStatisticAsked[]? Statistics,
        string? Definition,
        string? Sharing);

    /// <summary>A joined field asked for; its name in the view is its own when that is free.</summary>
    /// <param name="Name">Its name in the joined layer.</param>
    /// <param name="As">Its name in the view.</param>
    internal sealed record JoinFieldAsked(string? Name, string? As);

    /// <summary>A figure asked for; its name is <c>type_field</c> when none is given.</summary>
    /// <param name="Type">sum, avg, min, max, stddev or count.</param>
    /// <param name="Field">The joined field.</param>
    /// <param name="As">Its name in the view.</param>
    internal sealed record JoinStatisticAsked(string? Type, string? Field, string? As);

    /// <summary>Most pairs of fields one join holds equal.</summary>
    private const int MostJoinPairs = 8;

    /// <summary>Makes a join view: whoever manages both services and may publish (ADR-368 §5.3).</summary>
    internal static async Task CreateJoinViewAsync(
        HttpContext context,
        string name,
        string? folder,
        JoinViewRequest request,
        IAdminCatalog catalog,
        PostgresLayerCatalog published,
        PostGisImporter importer,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        string viewName = (request.Name ?? string.Empty).Trim();

        if (!Regex.IsMatch(viewName, "^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$"))
        {
            await Refuse(context, 400,
                "'name' is the view's service name: letters, digits, '_' and '-', starting with a letter or digit, at "
                + "most 40.").ConfigureAwait(false);
            return;
        }

        if (await HostedDataEndpoints.NameTakenAsync(catalog, viewName, cancellation).ConfigureAwait(false)
            || await published.FindServiceAsync(at, viewName, cancellation).ConfigureAwait(false) is not null)
        {
            await Refuse(context, 409, $"A service or layer named '{viewName}' already exists. Choose another name.")
                .ConfigureAwait(false);
            return;
        }

        SharingScope sharing = HostedDataEndpoints.ParseSharing(request.Sharing);

        if (sharing == SharingScope.Public
            && !await Authorize.RequireAsync(context, Privilege.SharingShareToPublic).ConfigureAwait(false))
        {
            return;
        }

        if (await PlaceJoinAsync(
                context, name, at, viewName, sharing, request, catalog, published, importer, contexts, audit, cancellation)
                .ConfigureAwait(false) is not { } made)
        {
            return;
        }

        context.Response.StatusCode = StatusCodes.Status201Created;
        await Results.Json(new
        {
            name = viewName,
            folder = at,
            source = name,
            layers = new[] { made.LayerIndex },
            join = made.Said,
            matched = made.Matched,
            url = $"/rest/services/{(at is null ? "" : at + "/")}{viewName}/FeatureServer",
        }, statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks a join and makes its view, in a service that does not exist or holds nothing. Writes the refusal and answers
    /// null when it cannot.
    /// </summary>
    internal static async Task<(int LayerIndex, string LayerName, object Said, bool? Matched)?> PlaceJoinAsync(
        HttpContext context,
        string name,
        string? at,
        string viewName,
        SharingScope sharing,
        JoinViewRequest request,
        IAdminCatalog catalog,
        PostgresLayerCatalog published,
        PostGisImporter importer,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        string joinName = string.IsNullOrWhiteSpace(request.JoinService) ? name : request.JoinService.Trim();
        string? joinAt = request.JoinFolder is null ? at : string.IsNullOrWhiteSpace(request.JoinFolder) ? null : request.JoinFolder.Trim();

        // Both, because the view shows both: a join is not a way to read a layer somebody only shared.
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            || !await ManagesServiceAsync(context, published, at, name, "make a view of", cancellation).ConfigureAwait(false)
            || !await ManagesServiceAsync(context, published, joinAt, joinName, "join", cancellation).ConfigureAwait(false))
        {
            return null;
        }

        PublishedService source = (await published.FindServiceAsync(at, name, cancellation).ConfigureAwait(false))!;
        PublishedService other = (await published.FindServiceAsync(joinAt, joinName, cancellation).ConfigureAwait(false))!;

        if (await JoinableAsync(context, source, request.Layer).ConfigureAwait(false) is not { } target
            || await JoinableAsync(context, other, request.JoinLayer).ConfigureAwait(false) is not { } joined)
        {
            return null;
        }

        if (target.Id == joined.Id)
        {
            await Refuse(context, 400, "A layer is not joined to itself. Choose another layer or table.").ConfigureAwait(false);
            return null;
        }

        if (!string.Equals(target.ConnectionString, joined.ConnectionString, StringComparison.Ordinal))
        {
            await Refuse(context, 400,
                "The two layers are kept in different databases, and a join view is one database's to answer.").ConfigureAwait(false);
            return null;
        }

        (_, LayerDescription ours) = await contexts.GetAsync(target, cancellation).ConfigureAwait(false);
        (_, LayerDescription theirs) = await contexts.GetAsync(joined, cancellation).ConfigureAwait(false);
        (JoinDefinition? join, List<FieldDescription> shown, string? wrong) = ReadJoin(request, target, ours, joined, theirs);

        if (join is null)
        {
            await Refuse(context, 400, wrong!).ConfigureAwait(false);
            return null;
        }

        (ParsedWhere? parsed, string? why) = ParseViewFilter(shown, request.Definition);

        if (parsed is null)
        {
            await Refuse(context, 400, $"The filter could not be read. {why}").ConfigureAwait(false);
            return null;
        }

        string? written = string.IsNullOrWhiteSpace(request.Definition) ? null : request.Definition.Trim();
        bool perReader = ReaderFilters.Names(written);
        string table = "view_" + Guid.NewGuid().ToString("N")[..16];
        Guid? layerId = null;

        try
        {
            await importer.CreateViewAsync(
                target.Definition.TableName, table, target.Definition.IntegerIdentityColumn!, parsed.Value.Sql, parsed.Value.Parameters,
                cancellation, join: Relation(join, target, joined)).ConfigureAwait(false);
        }
        catch (JoinTooLargeException tooLarge)
        {
            await Refuse(context, 400, tooLarge.Message).ConfigureAwait(false);
            return null;
        }

        try
        {
            Guid placed = (await catalog.PublishLayerAsync(
                new LayerPublication(
                    viewName,
                    await HostedDataEndpoints.DatastoreIdAsync(catalog, cancellation).ConfigureAwait(false),
                    PostGisImporter.HostedSchema,
                    table,
                    target.Definition.GeometryColumn,
                    target.Definition.IdentityColumn,
                    target.Definition.IntegerIdentityColumn,
                    target.Definition.Srid,
                    target.GeometryType,
                    sharing,
                    ServiceName: viewName,
                    Folder: at),
                context.Features.Get<RequestPrincipal>()!.Principal.Id,
                cancellation).ConfigureAwait(false)).Id;
            layerId = placed;

            ImmutableArray<FieldOverride> overrides = OverridesOf(join, target, joined);

            if (!overrides.IsDefaultOrEmpty)
            {
                await catalog.SetFieldOverridesAsync(placed, overrides, cancellation).ConfigureAwait(false);
            }

            PublishedService view = (await published.FindServiceAsync(at, viewName, cancellation).ConfigureAwait(false))!;

            await catalog.MakeViewAsync(
                view.Id, source.Id, [(placed, target.LayerIndex, written)], cancellation, (other.Id, join)).ConfigureAwait(false);
            await catalog.SetServiceCapabilitiesAsync(
                viewName, at, new ServiceCapabilityLimits(null, perReader ? false : null, ["Query"], null), cancellation).ConfigureAwait(false);
            await catalog.SetEditingOfferedAsync(viewName, at, [], cancellation).ConfigureAwait(false);
        }
        catch
        {
            // Nothing half-made is left: the catalogue row first, because it reads the PostgreSQL view.
            if (layerId is { } half)
            {
                await catalog.UnpublishLayerAsync(half, CancellationToken.None).ConfigureAwait(false);
            }

            await importer.DropViewAsync(table, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await AuditAsync(context, audit, "service.join", viewName,
            Detail(new
            {
                source = name, folder = at, layer = target.LayerIndex, joins = joinName, joinsFolder = joinAt,
                joinsLayer = joined.LayerIndex, join.Mode, join.Type,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        return (target.LayerIndex, viewName, JoinSaid(join, other),
            await importer.JoinMatchesAsync(target.Definition.TableName, Relation(join, target, joined), cancellation).ConfigureAwait(false));
    }

    /// <summary>A hosted layer or table of a service that a join can read, or null when refused.</summary>
    private static async Task<PublishedLayer?> JoinableAsync(HttpContext context, PublishedService service, int index)
    {
        if (service.ViewOf is not null)
        {
            await Refuse(context, 400, $"'{service.Name}' is itself a view. Join its source instead.").ConfigureAwait(false);
            return null;
        }

        PublishedLayer? layer = service.LayersAndTables.FirstOrDefault(l => l.LayerIndex == index);

        if (layer is null)
        {
            await Refuse(context, 400, $"'{service.Name}' has no layer {index}.").ConfigureAwait(false);
            return null;
        }

        if (!layer.Definition.IsHosted || layer.Definition.IntegerIdentityColumn is null
            || !HostedDataEndpoints.AlterableSchema(true, layer.Definition.SchemaName))
        {
            await Refuse(context, 400,
                $"'{layer.Definition.Name}' is not a hosted layer. A join view reads two layers this server holds; import a "
                + "registered one first, or join the tables in its own database and publish the result.").ConfigureAwait(false);
            return null;
        }

        return layer;
    }

    /// <summary>The join as it will be kept, with the fields the view shows; or the sentence that refuses it.</summary>
    internal static (JoinDefinition? Join, List<FieldDescription> Shown, string? Wrong) ReadJoin(
        JoinViewRequest request, PublishedLayer target, LayerDescription ours, PublishedLayer joined, LayerDescription theirs)
    {
        string type = (request.Type ?? "left").Trim().ToLowerInvariant();
        string mode = (request.Mode ?? JoinDefinition.First).Trim().ToLowerInvariant();

        if (type is not ("left" or "inner"))
        {
            return (null, [], "'type' is left, which keeps a feature without a match, or inner, which leaves it out.");
        }

        if (mode is not (JoinDefinition.First or JoinDefinition.Summary or JoinDefinition.All))
        {
            return (null, [], "'mode' is first, one match for each feature; statistics, figures of its matches; or all, a row for each match.");
        }

        if (request.On is not { Length: > 0 and <= MostJoinPairs } asked)
        {
            return (null, [], $"'on' names the fields that must be equal: at least one pair, at most {MostJoinPairs}.");
        }

        static FieldDescription? Find(LayerDescription layer, string? field) =>
            layer.Fields.Where(f => string.Equals(f.Name, field?.Trim(), StringComparison.OrdinalIgnoreCase))
                .Cast<FieldDescription?>().FirstOrDefault();

        List<JoinPair> on = [];

        foreach (JoinPair pair in asked)
        {
            if (Find(ours, pair.Target) is not { } left)
            {
                return (null, [], $"'{target.Definition.Name}' has no field '{pair.Target}'.");
            }

            if (Find(theirs, pair.Join) is not { } right)
            {
                return (null, [], $"'{joined.Definition.Name}' has no field '{pair.Join}'.");
            }

            if (Family(left.Type) is not { } family || family != Family(right.Type))
            {
                return (null, [], $"'{left.Name}' and '{right.Name}' hold different kinds of value ({left.Type} and {right.Type}), so they "
                    + "are never equal. Choose two fields of one kind.");
            }

            on.Add(new JoinPair(left.Name, right.Name));
        }

        if (request.TargetFields?.FirstOrDefault(f => Find(ours, f) is null) is { } absent)
        {
            return (null, [], $"'{target.Definition.Name}' has no field '{absent}'.");
        }

        // A global id names one feature, and a join with every match repeats features (ADR-368 §5.2).
        string? global = mode == JoinDefinition.All ? GlobalIds.FieldOf(ours.Fields) : null;
        List<FieldDescription> own = [.. ours.Fields.Where(field => field.Name != global
            && (request.TargetFields is null
                || field.Name == target.Definition.IntegerIdentityColumn
                || field.Name == target.Definition.IdentityColumn
                || request.TargetFields.Contains(field.Name, StringComparer.OrdinalIgnoreCase)))];

        HashSet<string> names = new(own.Select(f => f.Name), StringComparer.OrdinalIgnoreCase) { "xmin" };

        if (target.Definition.GeometryColumn is { } shape)
        {
            names.Add(shape);
        }

        List<FieldDescription> shown = [.. own];
        List<JoinField> fields = [];
        List<JoinStatistic> figures = [];
        List<JoinOrder> order = [];

        if (mode == JoinDefinition.Summary)
        {
            if (request.Fields is { Length: > 0 })
            {
                return (null, [], "A statistics join shows figures of the matching rows, not their fields. Send 'statistics' instead of 'fields'.");
            }

            string counted = NameJoined(names, null, JoinDefinition.CountField).Name!;
            figures.Add(new JoinStatistic(JoinDefinition.CountOfRows, string.Empty, counted));
            shown.Add(new FieldDescription(counted, FieldType.Integer, false, null));

            foreach (JoinStatisticAsked figure in request.Statistics ?? [])
            {
                string function = (figure.Type ?? string.Empty).Trim().ToLowerInvariant();

                if (!PostGisJoin.Functions.ContainsKey(function))
                {
                    return (null, [], $"'{figure.Type}' is not a figure; {string.Join(", ", PostGisJoin.Functions.Keys)} are.");
                }

                if (Find(theirs, figure.Field) is not { } of)
                {
                    return (null, [], $"'{joined.Definition.Name}' has no field '{figure.Field}'.");
                }

                bool ordered = function is "min" or "max" && Family(of.Type) is "date" or "text";

                if (Family(of.Type) != "number" && !ordered && function != "count")
                {
                    return (null, [], $"'{of.Name}' does not hold numbers, so it has no {function}.");
                }

                (string? called, string? badName) = NameJoined(names, figure.As, $"{function}_{of.Name}");

                if (called is null)
                {
                    return (null, [], badName);
                }

                figures.Add(new JoinStatistic(function, of.Name, called));
                shown.Add(new FieldDescription(
                    called, function == "count" ? FieldType.Integer : function is "min" or "max" ? of.Type : FieldType.Double, true, null));
            }
        }
        else
        {
            if (request.Statistics is { Length: > 0 })
            {
                return (null, [], "Figures belong to a statistics join. Send 'mode': 'statistics', or 'fields' instead.");
            }

            string? theirGlobal = GlobalIds.FieldOf(theirs.Fields);
            IEnumerable<JoinFieldAsked> wanted = request.Fields
                ?? [.. theirs.Fields
                    .Where(f => f.Name != joined.Definition.IntegerIdentityColumn && f.Name != joined.Definition.IdentityColumn
                        && f.Name != theirGlobal && !on.Any(p => p.Join == f.Name))
                    .Select(f => new JoinFieldAsked(f.Name, null))];

            foreach (JoinFieldAsked field in wanted)
            {
                if (Find(theirs, field.Name) is not { } of)
                {
                    return (null, [], $"'{joined.Definition.Name}' has no field '{field.Name}'.");
                }

                // Under its own name a joined global id would be taken for the feature's.
                (string? called, string? badName) = NameJoined(
                    names, field.As, string.Equals(of.Name, GlobalIds.Column, StringComparison.OrdinalIgnoreCase) ? "joined_" + of.Name : of.Name);

                if (called is null)
                {
                    return (null, [], badName);
                }

                fields.Add(new JoinField(of.Name, called));
                shown.Add(new FieldDescription(called, of.Type, true, null));
            }
        }

        foreach (JoinOrder by in request.Order ?? [])
        {
            if (mode != JoinDefinition.First)
            {
                return (null, [], "'order' says which match is the first, so it belongs to a first join.");
            }

            if (Find(theirs, by.Field) is not { } of)
            {
                return (null, [], $"'{joined.Definition.Name}' has no field '{by.Field}'.");
            }

            order.Add(new JoinOrder(of.Name, by.Descending));
        }

        return (new JoinDefinition(joined.LayerIndex, type, mode, on, [.. own.Select(f => f.Name)], fields, order, figures), shown, null);
    }

    /// <summary>A joined field's name in the view: the one asked for, or its own with a number when that is taken.</summary>
    private static (string? Name, string? Wrong) NameJoined(HashSet<string> taken, string? asked, string own)
    {
        if (!string.IsNullOrWhiteSpace(asked))
        {
            string named = asked.Trim();

            if (!Regex.IsMatch(named, "^[A-Za-z_][A-Za-z0-9_]{0,62}$"))
            {
                return (null, $"'{named}' is not a field name: letters, digits and '_', starting with a letter, at most 63.");
            }

            return taken.Add(named) ? (named, null) : (null, $"Two fields would be called '{named}'. Give one of them another name.");
        }

        // PostgreSQL cuts a name at 63 bytes, silently: a long one is cut here, with room for the number.
        while (System.Text.Encoding.UTF8.GetByteCount(own) > 58)
        {
            own = own[..^1];
        }

        string free = own;

        for (int i = 1; !taken.Add(free); i++)
        {
            free = $"{own}_{i}";
        }

        return (free, null);
    }

    /// <summary>What a field's values can be compared with, or null for nothing.</summary>
    private static string? Family(FieldType type) => type switch
    {
        FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger or FieldType.Single or FieldType.Double => "number",
        FieldType.Text => "text",
        FieldType.Date => "date",
        FieldType.Guid => "guid",
        FieldType.Boolean => "boolean",
        _ => null,
    };

    /// <summary>The importer's words for a kept join.</summary>
    private static PostGisJoin Relation(JoinDefinition join, PublishedLayer target, PublishedLayer joined) => new(
        joined.Definition.TableName,
        joined.Definition.IntegerIdentityColumn!,
        Inner: !join.KeepsUnmatched,
        join.Mode,
        [.. join.On.Select(p => (p.Target, p.Join))],
        [.. new[] { target.Definition.IntegerIdentityColumn, target.Definition.IdentityColumn, target.Definition.GeometryColumn }
            .OfType<string>().Concat(join.TargetFields).Distinct(StringComparer.Ordinal)],
        [.. join.Fields.Select(f => (f.Name, f.As))],
        [.. join.Order.Select(o => (o.Field, o.Descending))],
        [.. join.Statistics.Select(s => (s.Type, s.Field, s.As))]);

    /// <summary>A view layer's join for the importer, or null when it joins nothing.</summary>
    private static async Task<PostGisJoin?> RelationOfAsync(
        PostgresLayerCatalog published, PublishedLayer view, PublishedLayer source, CancellationToken cancellation)
    {
        if (view.Join is not { } join
            || (await published.ListServicesAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(s => s.Id == view.ServiceId)?.Joins is not { } other)
        {
            return null;
        }

        PublishedLayer joined = (await published.ListAsync(cancellation).ConfigureAwait(false))
            .First(l => l.ServiceId == other && l.LayerIndex == join.Layer);

        return Relation(join, source, joined);
    }

    /// <summary>
    /// The field settings the view starts with: the layer's own, and the joined fields' labels and domains under their new
    /// names. A joined field records nothing about this layer's edits and is not its subtype. One hidden in its own layer
    /// stays hidden here, so a join does not show what its owner chose not to.
    /// </summary>
    private static ImmutableArray<FieldOverride> OverridesOf(JoinDefinition join, PublishedLayer target, PublishedLayer joined)
    {
        List<FieldOverride> all = target.FieldOverrides.IsDefault ? [] : [.. target.FieldOverrides.Where(o => join.TargetFields.Any(f => o.Matches(f)))];

        foreach (JoinField field in join.Fields)
        {
            foreach (FieldOverride given in joined.FieldOverrides.IsDefault ? [] : joined.FieldOverrides)
            {
                FieldOverride carried = given with { Column = field.As, Tracks = EditRole.None, Subtypes = null };

                if (given.Matches(field.Name) && carried.SaysSomething)
                {
                    all.Add(carried);
                }
            }
        }

        return [.. all];
    }

    /// <summary>Why a join view takes no edits, or null when the service is not one.</summary>
    internal static async Task<string?> JoinRefusalAsync(
        PostgresLayerCatalog published, string name, string? folder, CancellationToken cancellation) =>
        await published.FindServiceAsync(folder, name, cancellation).ConfigureAwait(false) is { Joins: not null }
            ? $"'{name}' joins two layers, so its rows are read only. Edit the layers it joins, and it shows the change."
            : null;

    /// <summary>A join as the administrative surface states it.</summary>
    private static object JoinSaid(JoinDefinition join, PublishedService? other) => new
    {
        service = other?.Name,
        folder = other?.Folder,
        layer = join.Layer,
        layerName = other?.LayersAndTables.FirstOrDefault(l => l.LayerIndex == join.Layer)?.Definition.Name,
        type = join.Type,
        mode = join.Mode,
        on = join.On.Select(p => new { target = p.Target, join = p.Join }),
        fields = join.Fields.Select(f => new { name = f.Name, @as = f.As }),
        order = join.Order.Select(o => new { field = o.Field, descending = o.Descending }),
        statistics = join.Statistics.Select(s => new { type = s.Type, field = s.Field, @as = s.As }),
    };
}
