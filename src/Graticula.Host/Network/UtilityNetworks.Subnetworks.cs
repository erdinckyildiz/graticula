using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network.Utility;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Network;

/// <content>Subnetworks: their controllers, and what updating them writes — ADR-370 §5.4.</content>
internal sealed partial class UtilityNetworks
{
    private static readonly string[] SubnetworkColumns =
    [
        "subnetworkname", "subnetworkcontrollername", "domainnetworkname", "tiername", "featuresourceid", "featureglobalid", "featureterminalid",
        "isdirty", "isdeleted", "lastupdatesubnetwork", "lastackexportsubnetwork", "subnetlineglobalid",
    ];

    /// <summary>The controllers of a network's subnetworks, deleted ones among them.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Them; none for a network without a subnetworks table.</returns>
    public async Task<IReadOnlyList<SubnetworkRow>> SubnetworksAsync(NetworkInVersion network, CancellationToken cancellation)
    {
        List<SubnetworkRow> rows = [];

        if (network.Layer(network.Definition.SubnetworksLayerId) is not { } table)
        {
            return rows;
        }

        await foreach (Row row in RowsAsync(table, SubnetworkColumns, cancellation).ConfigureAwait(false))
        {
            if (AsGuid(row["featureglobalid"]) is { } feature)
            {
                rows.Add(new SubnetworkRow(
                    row.ObjectId, row.GlobalId ?? Guid.Empty, Text(row["subnetworkname"]) ?? Unknown, Text(row["subnetworkcontrollername"]) ?? string.Empty,
                    Text(row["domainnetworkname"]) ?? string.Empty, Text(row["tiername"]) ?? string.Empty, Whole(row["featuresourceid"]), feature,
                    Whole(row["featureterminalid"]), Whole(row["isdirty"]), Whole(row["isdeleted"]) != 0, At(row["lastupdatesubnetwork"]),
                    At(row["lastackexportsubnetwork"]), AsGuid(row["subnetlineglobalid"])));
            }
        }

        return rows;
    }

    /// <summary>The controllers a trace starts from.</summary>
    /// <param name="network">The network.</param>
    /// <param name="rows">The table's rows.</param>
    /// <returns>Those that are not deleted and whose tier the network has.</returns>
    public static IReadOnlyList<UtilityController> Controllers(NetworkInVersion network, IEnumerable<SubnetworkRow> rows) =>
        [.. rows.Where(r => !r.IsDeleted).Select(r => (Row: r, Tier: network.Definition.Tier(r.DomainNetwork, r.Tier))).Where(r => r.Tier is not null)
            .Select(r => new UtilityController(r.Row.FeatureId, r.Row.Terminal, r.Tier!.Id, r.Row.Subnetwork, r.Row.Controller))];

    /// <summary>Notes that subnetworks must be updated.</summary>
    /// <param name="network">The network.</param>
    /// <param name="names">Which, or null for all.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    private async Task MarkAsync(NetworkInVersion network, IReadOnlyList<string>? names, CancellationToken cancellation)
    {
        if (names is { Count: 0 } || network.Layer(network.Definition.SubnetworksLayerId) is not { } table)
        {
            return;
        }

        IReadOnlyList<SubnetworkRow> rows = await SubnetworksAsync(network, cancellation).ConfigureAwait(false);
        await WriteAsync(table, [], [.. rows.Where(r => r.IsDirty == 0 && names?.Contains(r.Subnetwork, StringComparer.Ordinal) != false)
            .Select(r => new FeatureUpdate(r.ObjectId, new Dictionary<string, object?> { ["isdirty"] = 1 }, null))], [], cancellation).ConfigureAwait(false);
        await MarkLinesAsync(network, names, cancellation).ConfigureAwait(false);
    }

    /// <summary>A subnetwork's line says that it is old, where its layer has the field; updating the subnetwork clears it.</summary>
    private async Task MarkLinesAsync(NetworkInVersion network, IReadOnlyList<string>? names, CancellationToken cancellation)
    {
        foreach (PublishedLayer lines in network.Definition.Sources.Where(s => s.Usage == NetworkUsage.SubnetLine).Select(s => network.Layer(s.LayerId)).OfType<PublishedLayer>())
        {
            if ((await contexts.GetAsync(lines, cancellation).ConfigureAwait(false)).Description.Find("isdirty") is null)
            {
                continue;
            }

            Dictionary<string, (long ObjectId, Guid Id)> there = await DrawingsAsync(lines, cancellation).ConfigureAwait(false);
            await WriteAsync(lines, [], [.. there.Where(t => names?.Contains(t.Key, StringComparer.Ordinal) != false)
                .Select(t => new FeatureUpdate(t.Value.ObjectId, new Dictionary<string, object?> { ["isdirty"] = 1 }, null))], [], cancellation).ConfigureAwait(false);
        }
    }

    private static NetworkTier TierOf(NetworkInVersion network, string? domain, string? tier) => network.Definition.Tier(domain, tier)
        ?? throw new UtilityRefusedException(400, network.Definition.Tiers.Count == 0
            ? "The network has no tiers, so it has no subnetworks."
            : $"The network has no tier '{tier}'{(string.IsNullOrEmpty(domain) ? string.Empty : $" in '{domain}'")}. It has: {string.Join(", ", network.Definition.Tiers.Select(t => t.Name))}.");

    /// <summary>How a tier's subnetworks are traced.</summary>
    /// <param name="network">The network.</param>
    /// <param name="tier">The tier.</param>
    /// <param name="subnetwork">The subnetwork.</param>
    /// <param name="said">The configuration a request sent in place of the tier's, or null.</param>
    /// <returns>The configuration.</returns>
    public static TraceConfiguration TraceOf(NetworkInVersion network, NetworkTier tier, string? subnetwork, JsonElement? said = null)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(tier);

        return TraceConfiguration.Read(said ?? ArcGisDataElement.RulesOf(tier).Trace) with
        {
            DomainNetwork = network.Definition.DomainNetworks.FirstOrDefault(d => d.Id == tier.DomainNetworkId)?.Name, Tier = tier.Name, Subnetwork = subnetwork,
        };
    }

    /// <summary>Makes a device's terminal a controller of a subnetwork.</summary>
    /// <param name="network">The network.</param>
    /// <param name="source">The device's class.</param>
    /// <param name="feature">The device.</param>
    /// <param name="terminal">Its terminal.</param>
    /// <param name="controller">The controller's name.</param>
    /// <param name="subnetwork">The subnetwork, or null for a name of its own.</param>
    /// <param name="tierName">The tier.</param>
    /// <param name="description">Its description.</param>
    /// <param name="notes">Its notes.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done.</returns>
    public Task<DateTimeOffset> ControlAsync(
        NetworkInVersion network, int source, Guid feature, int terminal, string controller, string? subnetwork, string tierName, string? description,
        string? notes, CancellationToken cancellation) => AloneAsync(network, async () =>
    {
        ValidatedNetwork validated = await EnabledAsync(network, cancellation).ConfigureAwait(false);
        PublishedLayer table = network.Layer(network.Definition.SubnetworksLayerId)
            ?? throw new UtilityRefusedException(409, "The network has no subnetworks table.");
        NetworkTier tier = TierOf(network, null, tierName);
        NetworkSource device = network.Definition.Source(source) is { Usage: NetworkUsage.Device or NetworkUsage.JunctionObject } found ? found
            : throw new UtilityRefusedException(400, $"Network source {source} is not a class of devices.");

        if (!validated.Topology.IndexOf.TryGetValue(feature, out int element) || validated.Topology.Elements[element].SourceId != source)
        {
            throw new UtilityRefusedException(404, $"The network has no validated feature {GlobalIds.Braced(feature)} in source {source}. Validate it first.");
        }

        UtilityElement it = validated.Topology.Elements[element];
        TerminalConfiguration terminals = validated.Topology.TerminalsOf(element);

        if (terminals.Terminals.All(t => t.Id != terminal))
        {
            throw new UtilityRefusedException(400, $"The device has no terminal {terminal}. It has: {string.Join(", ", terminals.Terminals.Select(t => $"{t.Id} ({t.Name})"))}.");
        }

        IReadOnlyList<int[]> allowed = ArcGisDataElement.RulesOf(tier).Controllers;

        if (allowed.Count > 0 && !allowed.Any(a => a[0] == it.Group && a[1] == it.Type))
        {
            throw new UtilityRefusedException(400, $"This kind of device may not control a subnetwork of the tier '{tier.Name}'.");
        }

        if (string.IsNullOrWhiteSpace(controller) || controller.Trim().Length > 64)
        {
            throw new UtilityRefusedException(400, "'subnetworkControllerName' has 1 to 64 characters.");
        }

        string name = string.IsNullOrWhiteSpace(subnetwork) ? GlobalIds.Braced(Guid.NewGuid()) : subnetwork.Trim();

        if (name.Length > 64 || name.Contains(Between, StringComparison.Ordinal) || name.Equals(Unknown, StringComparison.OrdinalIgnoreCase))
        {
            throw new UtilityRefusedException(400, $"'subnetworkName' has at most 64 characters, and neither '{Between}' nor the name '{Unknown}'.");
        }

        IReadOnlyList<SubnetworkRow> rows = await SubnetworksAsync(network, cancellation).ConfigureAwait(false);

        if (rows.FirstOrDefault(r => !r.IsDeleted && r.FeatureId == feature && r.Terminal == terminal) is { } already)
        {
            throw new UtilityRefusedException(409, $"The terminal already controls '{already.Subnetwork}'.");
        }

        if (rows.FirstOrDefault(r => !r.IsDeleted && r.Controller.Equals(controller.Trim(), StringComparison.OrdinalIgnoreCase)) is not null)
        {
            throw new UtilityRefusedException(409, $"Another subnetwork controller is called '{controller.Trim()}'.");
        }

        if (rows.FirstOrDefault(r => !r.IsDeleted && r.Subnetwork.Equals(name, StringComparison.Ordinal)) is { } same
            && !same.Tier.Equals(tier.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new UtilityRefusedException(409, $"The subnetwork '{name}' is in the tier '{same.Tier}'.");
        }

        DateTimeOffset now = clock.GetUtcNow();
        AssetGroup? group = device.Groups.FirstOrDefault(g => g.Code == it.Group);
        await WriteAsync(table,
        [
            new FeatureAdd(new Dictionary<string, object?>
            {
                ["subnetworkname"] = name, ["subnetworkcontrollername"] = controller.Trim(), ["tiername"] = tier.Name, ["tierrank"] = tier.Rank,
                ["tiertopologytype"] = tier.Mesh ? 2 : 1,
                ["domainnetworkname"] = network.Definition.DomainNetworks.FirstOrDefault(d => d.Id == tier.DomainNetworkId)?.Name,
                ["featureglobalid"] = feature, ["featuresourceid"] = source, ["featureterminalid"] = terminal,
                ["featureassetgroup"] = group?.Name, ["featureassettype"] = group?.Types.FirstOrDefault(t => t.Code == it.Type)?.Name,
                ["isdirty"] = 1, ["isdeleted"] = 0, ["description"] = Cut(description), ["notes"] = Cut(notes), ["creationdate"] = now,
            }, null),
        ], [], [], cancellation).ConfigureAwait(false);
        await SayControllerAsync(network, device, it.ObjectId, tier, $"{terminals.Terminals.First(t => t.Id == terminal).Name}/{controller.Trim()}", cancellation)
            .ConfigureAwait(false);
        await ShowDirtyAsync(network, cancellation).ConfigureAwait(false);
        return now;
    }, cancellation);

    private static string? Cut(string? text) => text is { Length: > 512 } ? text[..512] : text;

    /// <summary>What a device says of itself, where its layer has the fields ArcGIS's network classes have.</summary>
    private async Task SayControllerAsync(
        NetworkInVersion network, NetworkSource source, long objectId, NetworkTier? tier, string? controller, CancellationToken cancellation)
    {
        if (network.Layer(source.LayerId) is { } layer)
        {
            await WriteAsync(layer, [], [new FeatureUpdate(objectId, new Dictionary<string, object?>
            {
                ["issubnetworkcontroller"] = controller is null ? 0 : 1, ["subnetworkcontrollername"] = controller ?? Unknown,
                ["tiername"] = tier?.Id ?? 0, ["tierrank"] = tier?.Rank ?? 0,
            }, null)], [], cancellation).ConfigureAwait(false);
            Reread(network);
        }
    }

    /// <summary>Takes a controller away: its row is kept, deleted, until the subnetwork is exported and acknowledged.</summary>
    /// <param name="network">The network.</param>
    /// <param name="feature">The device.</param>
    /// <param name="terminal">Its terminal.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done.</returns>
    public Task<DateTimeOffset> UncontrolAsync(NetworkInVersion network, Guid feature, int terminal, CancellationToken cancellation) =>
        AloneAsync(network, async () =>
        {
            IReadOnlyList<SubnetworkRow> rows = await SubnetworksAsync(network, cancellation).ConfigureAwait(false);
            SubnetworkRow row = rows.FirstOrDefault(r => !r.IsDeleted && r.FeatureId == feature && r.Terminal == terminal)
                ?? throw new UtilityRefusedException(404, $"Terminal {terminal} of {GlobalIds.Braced(feature)} controls no subnetwork.");
            PublishedLayer table = network.Layer(network.Definition.SubnetworksLayerId)!;

            // The subnetwork's other controllers must be updated too.
            await WriteAsync(table, [], [.. rows.Where(r => r.Subnetwork == row.Subnetwork).Select(r => new FeatureUpdate(r.ObjectId,
                r.ObjectId == row.ObjectId ? new Dictionary<string, object?> { ["isdirty"] = 1, ["isdeleted"] = 1 } : new Dictionary<string, object?> { ["isdirty"] = 1 },
                null))], [], cancellation).ConfigureAwait(false);
            await MarkLinesAsync(network, [row.Subnetwork], cancellation).ConfigureAwait(false);

            if (network.Definition.Source(row.SourceId) is { } source
                && (await PresentAsync(network, cancellation).ConfigureAwait(false)).Snapshot.Elements.GetValueOrDefault(feature) is { } element
                && !rows.Any(r => !r.IsDeleted && r.FeatureId == feature && r.Terminal != terminal))
            {
                await SayControllerAsync(network, source, element.ObjectId, null, null, cancellation).ConfigureAwait(false);
            }

            await ShowDirtyAsync(network, cancellation).ConfigureAwait(false);
            return clock.GetUtcNow();
        }, cancellation);

    /// <summary>Traces a tier's subnetworks and writes what they are: each feature's subnetwork, their lines and their sums.</summary>
    /// <param name="network">The network.</param>
    /// <param name="domain">The domain network.</param>
    /// <param name="tierName">The tier.</param>
    /// <param name="only">One subnetwork, or null for all of the tier.</param>
    /// <param name="goOn">Whether the rest is updated when one fails.</param>
    /// <param name="said">A configuration in place of the tier's, or null.</param>
    /// <param name="force">Whether subnetworks that are clean are updated too.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done, how many were updated and what failed.</returns>
    public Task<(DateTimeOffset Moment, int Updated, IReadOnlyList<(string Name, string Message)> Failures)> UpdateAsync(
        NetworkInVersion network, string? domain, string? tierName, string? only, bool goOn, JsonElement? said, bool force, CancellationToken cancellation) =>
        AloneAsync(network, async () =>
        {
            Stopwatch took = Stopwatch.StartNew();
            NetworkTier tier = TierOf(network, domain, tierName);
            ValidatedNetwork validated = await EnabledAsync(network, cancellation).ConfigureAwait(false);
            PublishedLayer table = network.Layer(network.Definition.SubnetworksLayerId)
                ?? throw new UtilityRefusedException(409, "The network has no subnetworks table.");
            IReadOnlyList<SubnetworkRow> rows = await SubnetworksAsync(network, cancellation).ConfigureAwait(false);
            SubnetworkRow[] ofTier = [.. rows.Where(r => ReferenceEquals(network.Definition.Tier(r.DomainNetwork, r.Tier), tier))];
            string[] names = [.. ofTier.Where(r => force || r.IsDirty != 0).Select(r => r.Subnetwork).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

            if (only is not null)
            {
                if (!ofTier.Any(r => r.Subnetwork == only))
                {
                    throw new UtilityRefusedException(404, $"The tier '{tier.Name}' has no subnetwork '{only}'.");
                }

                names = [.. names.Where(n => n == only)];
            }

            PresentNetwork present = await PresentAsync(network, cancellation).ConfigureAwait(false);
            HashSet<Guid> dirty = [.. present.DirtyIds, .. validated.Topology.Errors.Select(e => e.GlobalId)];
            IReadOnlyList<UtilityController> controllers = Controllers(network, rows);
            Dictionary<Guid, SortedSet<string>> named = [];
            List<(string Name, string Message)> failures = [];
            List<FeatureUpdate> changed = [];
            List<FeatureAdd> lines = [];
            List<FeatureUpdate> redrawn = [];
            List<long> erased = [];
            NetworkSource? drawn = network.Definition.Sources.FirstOrDefault(s => s.Usage == NetworkUsage.SubnetLine && s.DomainNetworkId == tier.DomainNetworkId);
            PublishedLayer? drawing = network.Layer(drawn?.LayerId);
            Dictionary<string, (long ObjectId, Guid Id)> drawings = await DrawingsAsync(drawing, cancellation).ConfigureAwait(false);
            GeometryOrdinates keeps = drawing is null ? GeometryOrdinates.None
                : (await contexts.GetAsync(drawing, cancellation).ConfigureAwait(false)).Description.StoredOrdinates;
            DateTimeOffset now = clock.GetUtcNow();

            SortedSet<string> NamesOf(UtilityElement e) => named.TryGetValue(e.GlobalId, out SortedSet<string>? there) ? there
                : named[e.GlobalId] = new SortedSet<string>(Names(e.Subnetwork), StringComparer.Ordinal);

            // Which features had each name, found once: a tier may have hundreds of subnetworks.
            ILookup<string, UtilityElement> had = present.Snapshot.Elements.Values.Where(e => e.Subnetwork is not null)
                .SelectMany(e => Names(e.Subnetwork).Select(n => (n, e))).ToLookup(p => p.n, p => p.e, StringComparer.Ordinal);

            foreach (string name in names)
            {
                cancellation.ThrowIfCancellationRequested();
                SubnetworkRow[] mine = [.. ofTier.Where(r => r.Subnetwork == name)];
                TraceResult? found = null;

                if (mine.Any(r => !r.IsDeleted))
                {
                    try
                    {
                        found = UtilityTracer.Run(validated.Topology, new TraceRequest
                        {
                            Type = TraceType.Subnetwork, Configuration = TraceOf(network, tier, name, said), Controllers = controllers, Dirty = dirty,
                        });

                        if (found.Inconsistent.Count > 0)
                        {
                            throw new TraceException($"The subnetwork has {found.Inconsistent.Count} features that are edited or in error. Validate the network, "
                                + "and put right what is wrong, before the subnetwork is updated.");
                        }
                    }
                    catch (TraceException failed) when (goOn || only is not null || names.Length == 1)
                    {
                        if (!goOn)
                        {
                            throw new UtilityRefusedException(409, $"'{name}' was not updated: {failed.Message}");
                        }

                        failures.Add((name, failed.Message));
                        changed.AddRange(mine.Select(r => new FeatureUpdate(r.ObjectId, new Dictionary<string, object?> { ["isdirty"] = 2 }, null)));
                        continue;
                    }
                    catch (TraceException failed)
                    {
                        throw new UtilityRefusedException(409, $"'{name}' was not updated, and nothing else was: {failed.Message}");
                    }
                }

                HashSet<Guid> inside = [.. (found?.Elements ?? []).Where(e => e.Element >= 0).Select(e => validated.Topology.Elements[e.Element].GlobalId)];

                foreach (UtilityElement e in had[name].Where(e => !inside.Contains(e.GlobalId)))
                {
                    NamesOf(e).Remove(name);
                }

                foreach (Guid id in inside)
                {
                    if (present.Snapshot.Elements.TryGetValue(id, out UtilityElement? e))
                    {
                        NamesOf(e).Add(name);
                    }
                }

                Guid? line = null;

                if (drawing is not null)
                {
                    MultiLineString? shape = found is null ? null : Drawn(network, tier, validated.Topology, found, keeps);

                    if (shape is null)
                    {
                        if (drawings.TryGetValue(name, out (long ObjectId, Guid Id) old))
                        {
                            erased.Add(old.ObjectId);
                        }
                    }
                    else
                    {
                        Dictionary<string, object?> says = new() { ["subnetworkname"] = name, ["tiername"] = tier.Id, ["tierrank"] = tier.Rank, ["lastupdatesubnetwork"] = now, ["isdirty"] = 0 };

                        foreach (TraceFunctionResult sum in found!.Functions.Where(f => f.Function.Summary is not null))
                        {
                            says[sum.Function.Summary!.ToLowerInvariant()] = double.IsNaN(sum.Result) ? null : sum.Result;
                        }

                        if (drawings.TryGetValue(name, out (long ObjectId, Guid Id) old))
                        {
                            line = old.Id;
                            redrawn.Add(new FeatureUpdate(old.ObjectId, says, shape));
                        }
                        else
                        {
                            line = Guid.NewGuid();
                            says[GlobalIds.Column] = line;
                            lines.Add(new FeatureAdd(says, shape));
                        }
                    }
                }

                changed.AddRange(mine.Select(r => new FeatureUpdate(r.ObjectId,
                    new Dictionary<string, object?> { ["isdirty"] = 0, ["lastupdatesubnetwork"] = now, ["subnetlineglobalid"] = line }, null)));
            }

            foreach (IGrouping<int, UtilityElement> layer in named.Keys.Select(id => present.Snapshot.Elements[id]).GroupBy(e => e.SourceId))
            {
                if (network.Definition.Source(layer.Key) is { SubnetworkField: { } field } source && network.Layer(source.LayerId) is { } at)
                {
                    await WriteAsync(at, [],
                    [
                        .. layer.Select(e => (e.ObjectId, Before: e.Subnetwork, After: named[e.GlobalId] is { Count: > 0 } some ? string.Join(Between, some) : Unknown))
                            .Where(e => (e.Before ?? Unknown) != e.After)
                            .Select(e => new FeatureUpdate(e.ObjectId, new Dictionary<string, object?> { [field] = e.After }, null)),
                    ], [], cancellation).ConfigureAwait(false);
                }
            }

            if (drawing is not null)
            {
                await WriteAsync(drawing, lines, redrawn, erased, cancellation).ConfigureAwait(false);
            }

            await WriteAsync(table, [], changed, [], cancellation).ConfigureAwait(false);
            Reread(network);
            await store.NoteAsync(network.Service.Id, network.VersionId, new UtilityMoment("updateSubnetwork", now, took.ElapsedMilliseconds), cancellation)
                .ConfigureAwait(false);
            return (now, names.Length - failures.Count, (IReadOnlyList<(string, string)>)failures);
        }, cancellation);

    private async Task<Dictionary<string, (long ObjectId, Guid Id)>> DrawingsAsync(PublishedLayer? layer, CancellationToken cancellation)
    {
        Dictionary<string, (long, Guid)> all = new(StringComparer.Ordinal);

        if (layer is not null)
        {
            await foreach (Row row in RowsAsync(layer, ["subnetworkname"], cancellation, shapes: false).ConfigureAwait(false))
            {
                if (Text(row["subnetworkname"]) is { } name && row.GlobalId is { } id)
                {
                    all.TryAdd(name, (row.ObjectId, id));
                }
            }
        }

        return all;
    }

    /// <summary>A subnetwork's line: the parts of its lines that the trace passed, those of the tier's kinds.</summary>
    private static MultiLineString? Drawn(NetworkInVersion network, NetworkTier tier, UtilityTopology topology, TraceResult found, GeometryOrdinates keeps)
    {
        HashSet<(int, int)> kinds = [.. ArcGisDataElement.RulesOf(tier).Lines.Select(l => (l[0], l[1]))];
        List<LineString> parts = [];

        foreach (TracedElement at in found.Elements.Where(e => e is { Element: >= 0, Arc: >= 0 } && topology.Kind(e.Arc) == ArcKind.Edge))
        {
            UtilityElement e = topology.Elements[at.Element];

            if (network.Definition.Source(e.SourceId)?.Usage == NetworkUsage.Line && (kinds.Count == 0 || kinds.Contains((e.Group, e.Type)))
                && Part(e, at.From, at.To, keeps) is { } part)
            {
                parts.Add(part);
            }
        }

        return parts.Count == 0 ? null : new MultiLineString(parts);
    }

    /// <summary>A part of a line, between two places along it.</summary>
    /// <param name="line">The line.</param>
    /// <param name="from">0 to 1.</param>
    /// <param name="to">0 to 1.</param>
    /// <param name="keeps">The ordinates of the layer it is written to; an answer has heights where there are any.</param>
    /// <returns>It, or null when it has no length.</returns>
    public static LineString? Part(UtilityElement line, double from, double to, GeometryOrdinates? keeps = null)
    {
        ArgumentNullException.ThrowIfNull(line);
        double[] c = line.Coordinates;
        int count = line.Count;

        if (count < 2 || to <= from)
        {
            return null;
        }

        double total = 0;
        double[] along = new double[count];

        for (int i = 1; i < count; i++)
        {
            total += Math.Sqrt(Math.Pow(c[i * 3] - c[(i - 1) * 3], 2) + Math.Pow(c[(i * 3) + 1] - c[((i - 1) * 3) + 1], 2));
            along[i] = total;
        }

        if (total <= 0)
        {
            return null;
        }

        (double begin, double end) = (Math.Max(0, from) * total, Math.Min(1, to) * total);
        List<double> xy = [], z = [];

        void Add(double x, double y, double h)
        {
            if (xy.Count < 2 || xy[^2] != x || xy[^1] != y)
            {
                xy.Add(x);
                xy.Add(y);
                z.Add(h);
            }
        }

        void At(double where)
        {
            int i = Array.FindIndex(along, 1, a => a >= where);
            i = i < 0 ? count - 1 : i;
            double step = along[i] - along[i - 1], t = step <= 0 ? 0 : (where - along[i - 1]) / step;
            Add(c[(i - 1) * 3] + ((c[i * 3] - c[(i - 1) * 3]) * t), c[((i - 1) * 3) + 1] + ((c[(i * 3) + 1] - c[((i - 1) * 3) + 1]) * t),
                c[((i - 1) * 3) + 2] + ((c[(i * 3) + 2] - c[((i - 1) * 3) + 2]) * t));
        }

        At(begin);

        for (int i = 1; i < count - 1; i++)
        {
            if (along[i] > begin && along[i] < end)
            {
                Add(c[i * 3], c[(i * 3) + 1], c[(i * 3) + 2]);
            }
        }

        At(end);
        bool high = keeps?.HasFlag(GeometryOrdinates.Z) ?? z.Exists(h => h != 0);
        double[]? m = keeps?.HasFlag(GeometryOrdinates.M) == true ? [.. Enumerable.Repeat(double.NaN, z.Count)] : null;
        return xy.Count < 4 ? null : new LineString(XySequence.Wrap([.. xy], high ? [.. z] : null, m));
    }

    /// <summary>Writes, on every feature, whether a subnetwork's controller can be reached from it.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done, and how many features changed.</returns>
    public Task<(DateTimeOffset Moment, int Changed)> ConnectAsync(NetworkInVersion network, CancellationToken cancellation) => AloneAsync(network, async () =>
    {
        Stopwatch took = Stopwatch.StartNew();
        ValidatedNetwork validated = await EnabledAsync(network, cancellation).ConfigureAwait(false);
        UtilityTopology net = validated.Topology;
        bool[] reached = new bool[net.NodeCount];
        Queue<int> next = new();

        foreach (UtilityController c in Controllers(network, await SubnetworksAsync(network, cancellation).ConfigureAwait(false)))
        {
            if (net.IndexOf.TryGetValue(c.GlobalId, out int element) && net.Node(element, c.Terminal) is >= 0 and int node && !reached[node])
            {
                reached[node] = true;
                next.Enqueue(node);
            }
        }

        while (next.TryDequeue(out int node))
        {
            foreach (int arc in net.ArcsAt(node))
            {
                int across = net.Across(arc, node);

                if (!reached[across])
                {
                    reached[across] = true;
                    next.Enqueue(across);
                }
            }
        }

        HashSet<Guid> connected = [];

        for (int i = 0; i < net.Elements.Length; i++)
        {
            if (net.Sources[i].IsEdge ? net.ArcsOf(i).Any(a => reached[net.From(a)] || reached[net.To(a)]) : net.NodesOf(i).Any(n => reached[n]))
            {
                connected.Add(net.Elements[i].GlobalId);
            }
        }

        int changed = 0;

        foreach (NetworkSource source in network.Definition.Sources.Where(s => s.ConnectedField is not null && (s.IsEdge || s.IsJunction)))
        {
            if (network.Layer(source.LayerId) is not { } layer)
            {
                continue;
            }

            List<FeatureUpdate> updates = [];

            await foreach (Row row in RowsAsync(layer, [source.ConnectedField], cancellation, shapes: false).ConfigureAwait(false))
            {
                int now = row.GlobalId is { } id && connected.Contains(id) ? 1 : 2;

                if (Whole(row[source.ConnectedField]) != now)
                {
                    updates.Add(new FeatureUpdate(row.ObjectId, new Dictionary<string, object?> { [source.ConnectedField!] = now }, null));
                }
            }

            changed += updates.Count;
            await WriteAsync(layer, [], updates, [], cancellation).ConfigureAwait(false);
        }

        DateTimeOffset moment = clock.GetUtcNow();
        await store.NoteAsync(network.Service.Id, network.VersionId, new UtilityMoment("updateIsConnected", moment, took.ElapsedMilliseconds), cancellation)
            .ConfigureAwait(false);
        return (moment, changed);
    }, cancellation);

    /// <summary>Notes that a subnetwork was exported and taken note of; the rows of its deleted controllers go.</summary>
    /// <param name="network">The network.</param>
    /// <param name="rows">The subnetwork's rows.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task AcknowledgeAsync(NetworkInVersion network, IReadOnlyList<SubnetworkRow> rows, CancellationToken cancellation)
    {
        PublishedLayer table = network.Layer(network.Definition.SubnetworksLayerId)!;
        DateTimeOffset now = clock.GetUtcNow();
        await WriteAsync(table, [], [.. rows.Where(r => !r.IsDeleted).Select(r => new FeatureUpdate(r.ObjectId, new Dictionary<string, object?> { ["lastackexportsubnetwork"] = now }, null))],
            [.. rows.Where(r => r.IsDeleted).Select(r => r.ObjectId)], cancellation).ConfigureAwait(false);
    }
}
