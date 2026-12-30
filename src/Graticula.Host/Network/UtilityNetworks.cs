using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network.Utility;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Network;

/// <summary>A request on a network that is not carried out; its sentence is the answer.</summary>
/// <param name="status">The HTTP status.</param>
/// <param name="message">The sentence.</param>
internal sealed class UtilityRefusedException(int status, string message) : Exception(message)
{
    /// <summary>The HTTP status.</summary>
    public int Status { get; } = status;
}

/// <summary>A network in one version of its service.</summary>
/// <param name="Service">The service, its layers read in the version.</param>
/// <param name="VersionId">The version, or the service's own id for the default.</param>
/// <param name="Definition">The network's description.</param>
/// <param name="ChangedAt">When the description was written.</param>
internal sealed record NetworkInVersion(PublishedService Service, Guid VersionId, UtilityDefinition Definition, DateTimeOffset ChangedAt)
{
    /// <summary>When a named version was last edited; without it the version's rows are read at each question.</summary>
    public DateTimeOffset? VersionModified { get; init; }

    /// <summary>Whether it is the default version.</summary>
    public bool IsDefault => VersionId == Service.Id;

    /// <summary>A layer of the service, in the version.</summary>
    /// <param name="id">Its number.</param>
    /// <returns>It, or null.</returns>
    public PublishedLayer? Layer(int? id) => id is { } index ? Service.LayerOrTable(index) : null;
}

/// <summary>A network as it was last validated.</summary>
/// <param name="Stamp">The name of that writing.</param>
/// <param name="Snapshot">What it was made of.</param>
/// <param name="Topology">The graph.</param>
/// <param name="BuiltAt">When.</param>
internal sealed record ValidatedNetwork(Guid Stamp, UtilitySnapshot Snapshot, UtilityTopology Topology, DateTimeOffset BuiltAt);

/// <summary>A network as its layers are now, beside what was validated.</summary>
/// <param name="Snapshot">What the layers hold.</param>
/// <param name="Dirty">What differs.</param>
internal sealed record PresentNetwork(UtilitySnapshot Snapshot, IReadOnlyList<DirtyElement> Dirty)
{
    /// <summary>The features that differ.</summary>
    public HashSet<Guid> DirtyIds { get; } = [.. Dirty.Select(d => d.GlobalId)];
}

/// <summary>One controller of a subnetwork: a row of the network's subnetworks table.</summary>
internal sealed record SubnetworkRow(
    long ObjectId, Guid GlobalId, string Subnetwork, string Controller, string DomainNetwork, string Tier, int SourceId, Guid FeatureId, int Terminal,
    int IsDirty, bool IsDeleted, DateTimeOffset? Updated, DateTimeOffset? Acknowledged, Guid? LineId);

/// <summary>What validating came to.</summary>
/// <param name="Moment">When.</param>
/// <param name="Full">Whether the whole network was validated.</param>
/// <param name="Errors">Whether any validated feature has an error.</param>
/// <param name="DirtyLeft">How many dirty areas are left.</param>
/// <param name="Subnetworks">The subnetworks that must be updated because of it.</param>
internal sealed record ValidationOutcome(DateTimeOffset Moment, bool Full, bool Errors, int DirtyLeft, IReadOnlyList<string> Subnetworks);

/// <summary>
/// The utility and trace networks of hosted services: their descriptions, the graphs made from their layers, what was edited
/// since they were validated, and their subnetworks — ADR-370.
/// </summary>
/// <remarks>
/// <b>What is dirty is a difference, not a note</b>: the layers as they are now, against the snapshot the graph was built from.
/// So an edit by any door is found, an edit undone is clean again, and nothing has to be told that an edit was made.
/// </remarks>
internal sealed partial class UtilityNetworks(
    IUtilityNetworkStore store, ServiceContexts contexts, LayerConnections connections, TimeProvider clock, ILogger<UtilityNetworks> logger,
    SourceBreaker breaker)
{
    /// <summary>The most features a network holds here.</summary>
    public const int MaximumElements = 2_000_000;

    /// <summary>The number the network's own document has: no layer can take it, and ArcGIS's own tables begin after it.</summary>
    public const int NetworkLayerId = 500_000;

    private const int MostHeld = 8;
    private const int EditsAtOnce = 2_000;
    private const string Unknown = "Unknown";

    /// <summary>What a stored mesh subnetwork list is parted with.</summary>
    private const string Between = "::";

    private static readonly TimeSpan DescriptionLife = TimeSpan.FromSeconds(5);

    /// <summary>An edit's stamp may be written a moment before its rows; a reading younger than this is read again.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, UtilityNetworkRecord? Record, UtilityDefinition? Definition)> _known = new();
    private readonly ConcurrentDictionary<(Guid Service, Guid Version), (ValidatedNetwork Network, DateTimeOffset ChangedAt, long Used)> _held = new();
    private readonly ConcurrentDictionary<(Guid Service, Guid Version), (string Stamp, DateTimeOffset ReadAt, Guid Against, PresentNetwork Present, long Used)> _present = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<(Guid Service, Guid Version), string> _shown = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _drawing = new();
    private readonly AsyncLocal<EditNotes?> _notes = new();
    private long _uses;

    /// <summary>The store.</summary>
    public IUtilityNetworkStore Store => store;

    // ------------------------------------------------------------------------------------------------ the description

    /// <summary>A service's network, or null when it has none.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its description and when it was written.</returns>
    public async Task<(UtilityDefinition Definition, DateTimeOffset ChangedAt)?> FindAsync(Guid serviceId, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();

        bool read = _known.TryGetValue(serviceId, out (DateTimeOffset At, UtilityNetworkRecord? Record, UtilityDefinition? Definition) known);

        // Not asked while the store is known to be away: each reading would wait out its own connection.
        if (!read || (now - known.At > DescriptionLife && !breaker.IsTripped(SourceBreaker.PlatformStore)))
        {
            try
            {
                UtilityNetworkRecord? record = await store.FindAsync(serviceId, cancellation).ConfigureAwait(false);
                UtilityDefinition? definition = record is null ? null
                    : known.Record?.Definition == record.Definition ? known.Definition : UtilityDefinition.Read(record.Definition);
                known = (now, record, definition);
            }
            catch (Exception away) when (read && CatalogFallback.IsUnreachable(away))
            {
                // ADR-026: a public service is described while the store is away, by what was last read of it.
                breaker.Failed(SourceBreaker.PlatformStore, away);
                known.At = now;
            }

            _known[serviceId] = known;
        }

        return known is { Record: { } there, Definition: { } described } ? (described, there.ChangedAt) : null;
    }

    /// <summary>A service's network in the version its layers are read in.</summary>
    /// <param name="service">The service, as the request resolved it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, or null when the service has none.</returns>
    public async Task<NetworkInVersion?> OfAsync(PublishedService service, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(service);
        return await FindAsync(service.Id, cancellation).ConfigureAwait(false) is { } found
            ? new NetworkInVersion(service, service.LayersAndTables.Select(l => l.VersionId).FirstOrDefault(v => v is not null) ?? service.Id,
                found.Definition with
                {
                    LayerNames = service.LayersAndTables.GroupBy(l => l.LayerIndex).ToDictionary(l => l.Key, l => l.First().DisplayName),
                }, found.ChangedAt)
            : null;
    }

    /// <summary>Writes a service's network. What was validated of another description is forgotten.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="definition">The description.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task SaveAsync(Guid serviceId, UtilityDefinition definition, CancellationToken cancellation)
    {
        await store.SaveAsync(serviceId, definition.Write(), cancellation).ConfigureAwait(false);
        await store.DeleteTopologyAsync(serviceId, null, cancellation).ConfigureAwait(false);
        Forget(serviceId);
    }

    /// <summary>Forgets a service's network; its layers stay.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    public async Task DeleteAsync(Guid serviceId, CancellationToken cancellation)
    {
        await store.DeleteAsync(serviceId, cancellation).ConfigureAwait(false);
        Forget(serviceId);
    }

    private void Forget(Guid serviceId)
    {
        _known.TryRemove(serviceId, out _);

        foreach ((Guid Service, Guid Version) key in _held.Keys.Concat(_present.Keys).Concat(_shown.Keys).Where(k => k.Service == serviceId).Distinct())
        {
            _held.TryRemove(key, out _);
            _present.TryRemove(key, out _);
            _shown.TryRemove(key, out _);
        }
    }

    // ------------------------------------------------------------------------------------------------ the graph

    /// <summary>The network as it was last validated, or null when its topology is not enabled.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    /// <remarks>A version made before the topology was enabled has none of its own; the default's is its.</remarks>
    public async Task<ValidatedNetwork?> ValidatedAsync(NetworkInVersion network, CancellationToken cancellation) =>
        await HeldAsync(network, network.VersionId, cancellation).ConfigureAwait(false)
        ?? (network.IsDefault ? null : await HeldAsync(network, network.Service.Id, cancellation).ConfigureAwait(false));

    private async Task<ValidatedNetwork?> HeldAsync(NetworkInVersion network, Guid version, CancellationToken cancellation)
    {
        (Guid, Guid) key = (network.Service.Id, version);

        if (await store.StampAsync(network.Service.Id, version, cancellation).ConfigureAwait(false) is not { } stamp)
        {
            _held.TryRemove(key, out _);
            return null;
        }

        if (_held.TryGetValue(key, out (ValidatedNetwork Network, DateTimeOffset ChangedAt, long Used) held)
            && held.Network.Stamp == stamp && held.ChangedAt == network.ChangedAt)
        {
            _held[key] = held with { Used = Interlocked.Increment(ref _uses) };
            return held.Network;
        }

        if (await store.TopologyAsync(network.Service.Id, version, cancellation).ConfigureAwait(false) is not { } record)
        {
            return null;
        }

        UtilitySnapshot snapshot = UtilitySnapshot.Read(record.Body);
        ValidatedNetwork read = new(record.Stamp, snapshot, new UtilityTopology(network.Definition, snapshot), record.BuiltAt);
        Hold(key, read, network.ChangedAt);
        return read;
    }

    private void Hold((Guid, Guid) key, ValidatedNetwork network, DateTimeOffset changedAt)
    {
        _held[key] = (network, changedAt, Interlocked.Increment(ref _uses));

        foreach ((Guid, Guid) old in _held.OrderByDescending(h => h.Value.Used).Skip(MostHeld).Select(h => h.Key).ToArray())
        {
            _held.TryRemove(old, out _);
        }
    }

    /// <summary>The network, or a sentence saying that it must be enabled first.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public async Task<ValidatedNetwork> EnabledAsync(NetworkInVersion network, CancellationToken cancellation) =>
        await ValidatedAsync(network, cancellation).ConfigureAwait(false)
        ?? throw new UtilityRefusedException(409, $"The network topology of '{network.Service.QualifiedName}' is not enabled. Enable it first.");

    /// <summary>The network as its layers are now.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, and what differs from what was validated; nothing differs where nothing was.</returns>
    public async Task<PresentNetwork> PresentAsync(NetworkInVersion network, CancellationToken cancellation)
    {
        ValidatedNetwork? validated = await ValidatedAsync(network, cancellation).ConfigureAwait(false);
        string stamp = StampOf(network);
        (Guid, Guid) key = (network.Service.Id, network.VersionId);
        DateTimeOffset now = clock.GetUtcNow();
        UtilitySnapshot? read = null;
        DateTimeOffset readAt = now;

        if (_present.TryGetValue(key, out (string Stamp, DateTimeOffset ReadAt, Guid Against, PresentNetwork Present, long Used) held)
            && held.Stamp == stamp && Changed(network) is { } changed && held.ReadAt - changed > Settled)
        {
            if (held.Against == (validated?.Stamp ?? Guid.Empty))
            {
                _present[key] = held with { Used = Interlocked.Increment(ref _uses) };
                return held.Present;
            }

            (read, readAt) = (held.Present.Snapshot, held.ReadAt);
        }

        read ??= await ReadAsync(network, cancellation).ConfigureAwait(false);
        PresentNetwork present = new(read, validated?.Snapshot.Changed(read) ?? []);
        _present[key] = (stamp, readAt, validated?.Stamp ?? Guid.Empty, present, Interlocked.Increment(ref _uses));

        foreach ((Guid, Guid) old in _present.OrderByDescending(h => h.Value.Used).Skip(MostHeld).Select(h => h.Key).ToArray())
        {
            _present.TryRemove(old, out _);
        }

        return present;
    }

    /// <summary>When any of the network's layers last changed, or null where that is not known.</summary>
    private static DateTimeOffset? Changed(NetworkInVersion network) => network.IsDefault
        ? Members(network).Max(l => l.DataChangedAt) ?? DateTimeOffset.UnixEpoch
        : network.VersionModified;

    private static IEnumerable<PublishedLayer> Members(NetworkInVersion network) =>
        network.Definition.Sources.Where(s => s.Usage != NetworkUsage.SubnetLine).Select(s => (int?)s.LayerId)
            .Append(network.Definition.AssociationsLayerId).Select(network.Layer).OfType<PublishedLayer>();

    private static string StampOf(NetworkInVersion network) => network.IsDefault
        ? string.Join('|', Members(network).Select(l => $"{l.LayerIndex}:{l.DataChangedAt?.UtcTicks}:{l.SchemaChangedAt?.UtcTicks}")) + $"|{network.ChangedAt.UtcTicks}"
        : $"{network.VersionModified?.UtcTicks}|{network.ChangedAt.UtcTicks}";

    /// <summary>The next question reads the layers again: this request has written to them itself.</summary>
    /// <param name="network">The network.</param>
    public void Reread(NetworkInVersion network) => _present.TryRemove((network.Service.Id, network.VersionId), out _);

    // ------------------------------------------------------------------------------------------------ reading the layers

    /// <summary>Reads every feature and association of a network.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Them.</returns>
    public async Task<UtilitySnapshot> ReadAsync(NetworkInVersion network, CancellationToken cancellation)
    {
        UtilityDefinition definition = network.Definition;
        UtilitySnapshot read = new();

        foreach (NetworkSource source in definition.Sources.Where(s => s.Usage != NetworkUsage.SubnetLine))
        {
            if (network.Layer(source.LayerId) is not { } layer)
            {
                throw new UtilityRefusedException(409, $"The network names layer {source.LayerId}, which the service no longer has. Set the network up again.");
            }

            (string Name, int At)[] attributes =
            [
                .. definition.Attributes.Select((a, i) => (a.Fields.FirstOrDefault(f => f.SourceId == source.SourceId)?.Field ?? string.Empty, i))
                    .Where(a => a.Item1.Length > 0),
            ];

            await foreach (Row row in RowsAsync(layer,
                [source.GroupField, source.TypeField, source.PathField, source.FromTerminalField, source.ToTerminalField, source.FlowField,
                    source.SubnetworkField, .. attributes.Select(a => a.Name)], cancellation).ConfigureAwait(false))
            {
                if (row.GlobalId is not { } id)
                {
                    continue;
                }

                double[] values = new double[definition.Attributes.Count];
                Array.Fill(values, double.NaN);

                foreach ((string name, int at) in attributes)
                {
                    values[at] = Number(row[name]) ?? double.NaN;
                }

                (double[] coordinates, double length) = Shape(row.Geometry);
                read.Elements[id] = new UtilityElement
                {
                    SourceId = source.SourceId, GlobalId = id, ObjectId = row.ObjectId, Group = Whole(row[source.GroupField]),
                    Type = Whole(row[source.TypeField]), Coordinates = coordinates, Length = length, Path = Text(row[source.PathField]),
                    FromTerminal = Whole(row[source.FromTerminalField]), ToTerminal = Whole(row[source.ToTerminalField]),
                    Flow = Whole(row[source.FlowField]), Values = values, Subnetwork = Text(row[source.SubnetworkField]),
                };

                if (read.Elements.Count > MaximumElements)
                {
                    throw new UtilityRefusedException(409, $"The network has more than {MaximumElements:N0} features, which is the most a network holds here.");
                }
            }
        }

        if (network.Layer(definition.AssociationsLayerId) is { } associations)
        {
            await foreach (Row row in RowsAsync(associations,
                ["fromnetworksourceid", "fromglobalid", "fromterminalid", "tonetworksourceid", "toglobalid", "toterminalid", "associationtype",
                    "iscontentvisible", "percentalong"], cancellation).ConfigureAwait(false))
            {
                if (row.GlobalId is { } id && AsGuid(row["fromglobalid"]) is { } from && AsGuid(row["toglobalid"]) is { } to
                    && Whole(row["associationtype"]) is var kind && Enum.IsDefined((AssociationKind)kind))
                {
                    read.Associations[id] = new UtilityAssociation(
                        id, (AssociationKind)kind, Whole(row["fromnetworksourceid"]), from, Whole(row["fromterminalid"]),
                        Whole(row["tonetworksourceid"]), to, Whole(row["toterminalid"]), Number(row["percentalong"]) ?? 0, Whole(row["iscontentvisible"]) != 0)
                    {
                        ObjectId = row.ObjectId,
                    };
                }
            }
        }

        return read;
    }

    /// <summary>One row, its columns found by name whatever their case.</summary>
    internal sealed class Row(long objectId, Guid? globalId, Feature feature, Dictionary<string, int> columns)
    {
        /// <summary>Its object id.</summary>
        public long ObjectId => objectId;

        /// <summary>Its global id.</summary>
        public Guid? GlobalId => globalId;

        /// <summary>Its shape.</summary>
        public Geometry? Geometry => feature.Geometry;

        /// <summary>A column's value; null when the layer has no such column.</summary>
        public object? this[string? name] => name is not null && columns.TryGetValue(name, out int at) ? feature[at] : null;
    }

    /// <summary>An expression of ours, read against a layer's fields.</summary>
    internal static ParsedWhere Where(LayerDescription described, string where) =>
        WhereClause.TryParse(where, [.. described.Fields.Select(f => f.Name)], Graticula.Catalog.LayerDefinition.Quote, out ParsedWhere read, out string? wrong,
            described.Fields.ToDictionary(f => f.Name, f => f.Type)) ? read : throw new InvalidOperationException($"'{where}' could not be asked: {wrong}");

    /// <summary>A layer's rows, in the order of their object ids.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="wanted">The columns; those it does not have are passed over.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="only">Only these object ids, or null for all.</param>
    /// <param name="shapes">Whether their shapes are read.</param>
    /// <param name="srid">What the shapes are answered in, or null for what they are kept in.</param>
    /// <param name="box">Only those whose box meets this one, in what they are kept in; null for all.</param>
    /// <param name="where">Only those that answer this expression; null for all.</param>
    /// <param name="keep">Which of their heights and measures the shapes keep.</param>
    /// <returns>Them.</returns>
    public async IAsyncEnumerable<Row> RowsAsync(
        PublishedLayer layer, IEnumerable<string?> wanted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation,
        IReadOnlyList<long>? only = null, bool shapes = true, int? srid = null, Envelope? box = null, string? where = null,
        GeometryOrdinates keep = GeometryOrdinates.Z)
    {
        ArgumentNullException.ThrowIfNull(layer);
        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        string globalId = GlobalIds.FieldOf(described.Fields)
            ?? throw new UtilityRefusedException(409, $"Layer '{layer.DisplayName}' has no GlobalID field, which its layers here need.");
        HashSet<string> asked = new(wanted.OfType<string>(), StringComparer.OrdinalIgnoreCase) { globalId };
        string[] fields = [.. described.Fields.Select(f => f.Name).Where(asked.Contains)];
        string identity = layer.Definition.IdentityColumn;
        Dictionary<string, int>? columns = null;
        ParsedWhere? parsed = null;

        if (where is not null)
        {
            parsed = Where(described, where);
        }

        const int Chunk = 5_000;
        int page = only is null ? FeatureQuery.MaximumLimit : Chunk;

        for (int offset = 0; ; offset += page)
        {
            long[]? these = only?.Skip(offset).Take(page).ToArray();

            if (these is { Length: 0 })
            {
                yield break;
            }

            int count = 0;

            await foreach (Feature feature in source.ReadAsync(
                new FeatureQuery(page, fields: fields, offset: only is null ? offset : 0, includeGeometry: shapes && !layer.IsTable,
                    orderBy: [new Graticula.Features.SortKey(identity, false)], identities: these, outSrid: srid,
                    boundingBox: box, where: parsed) { KeepOrdinates = keep }, cancellation).ConfigureAwait(false))
            {
                count++;

                if (columns is null)
                {
                    columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                    for (int i = 0; i < feature.Schema.Count; i++)
                    {
                        columns[feature.Schema.Names[i]] = i;
                    }
                }

                yield return new Row(
                    long.TryParse(feature.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long oid) ? oid : 0,
                    AsGuid(feature[columns[globalId]]), feature, columns);
            }

            if (only is null && count < page)
            {
                yield break;
            }
        }
    }

    private static (double[] Coordinates, double Length) Shape(Geometry? geometry)
    {
        static double[] Of(XySequence s)
        {
            double[] all = new double[s.Count * 3];

            for (int i = 0; i < s.Count; i++)
            {
                double z = s.HasZ ? s.Z(i) : 0;
                (all[i * 3], all[(i * 3) + 1], all[(i * 3) + 2]) = (s.X(i), s.Y(i), double.IsNaN(z) ? 0 : z);
            }

            return all;
        }

        double length = geometry is null or { IsEmpty: true } ? 0 : GeometryMeasures.Length(geometry);

        // A network's line is one line: a second part of a shape is not joined to the first, as ArcGIS takes none such.
        return geometry switch
        {
            null or { IsEmpty: true } => ([], 0),
            Point p => ([p.X, p.Y, p.Z ?? 0], 0),
            MultiPoint { Parts.Count: > 0 } m => ([m.Parts[0].X, m.Parts[0].Y, m.Parts[0].Z ?? 0], 0),
            LineString l => (Of(l.Coordinates), length),
            MultiLineString { Parts.Count: 1 } m => (Of(m.Parts[0].Coordinates), length),
            MultiLineString m => (Of(m.Parts[0].Coordinates), GeometryMeasures.Length(m.Parts[0])),
            Polygon p => (Of(p.Shell.Coordinates), length),
            MultiPolygon m => (Of(m.Parts[0].Shell.Coordinates), length),
            _ => ([], 0),
        };
    }

    internal static double? Number(object? value) => value switch
    {
        null => null,
        double d => d,
        float f => f,
        bool b => b ? 1 : 0,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null,
        DateTimeOffset at => at.ToUnixTimeMilliseconds(),
        DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    internal static int Whole(object? value) => Number(value) is { } d && Math.Abs(d) < int.MaxValue ? (int)d : 0;

    internal static string? Text(object? value) => value?.ToString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    internal static Guid? AsGuid(object? value) => value switch
    {
        Guid id => id,
        string s when Guid.TryParse(s, out Guid id) => id,
        _ => null,
    };

    internal static DateTimeOffset? At(object? value) => value switch
    {
        DateTimeOffset at => at,
        DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)),
        long ms => DateTimeOffset.FromUnixTimeMilliseconds(ms),
        _ => null,
    };

    // ------------------------------------------------------------------------------------------------ enabling and validating

    /// <summary>Holds what is done to one network apart from anything else done to it by this server.</summary>
    /// <typeparam name="T">What it answers.</typeparam>
    /// <param name="network">The network.</param>
    /// <param name="work">What to do.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its answer.</returns>
    public async Task<T> AloneAsync<T>(NetworkInVersion network, Func<Task<T>> work, CancellationToken cancellation)
    {
        SemaphoreSlim gate = _gates.GetOrAdd(network.Service.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Builds the graph from the layers as they are.</summary>
    /// <param name="network">The network, in the default version.</param>
    /// <param name="most">The most errors that are borne, or null for any number.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done, and how many errors there are.</returns>
    public Task<(DateTimeOffset Moment, int Errors)> EnableAsync(NetworkInVersion network, int? most, CancellationToken cancellation) =>
        AloneAsync(network, async () =>
        {
            if (!network.IsDefault)
            {
                throw new UtilityRefusedException(400, "The network topology is enabled in the default version. Send no gdbVersion.");
            }

            Stopwatch took = Stopwatch.StartNew();
            bool first = (await store.MomentsAsync(network.Service.Id, network.VersionId, cancellation).ConfigureAwait(false)).Count == 0;
            UtilitySnapshot read = await ReadAsync(network, cancellation).ConfigureAwait(false);
            UtilityTopology topology = new(network.Definition, read);

            if (most is { } limit && topology.Errors.Count > limit)
            {
                throw new UtilityRefusedException(409,
                    $"The network has {topology.Errors.Count:N0} errors, more than the {limit:N0} that 'maxErrorCount' bears, so it was not enabled. "
                    + $"The first: {topology.Errors[0].Message}");
            }

            DateTimeOffset moment = clock.GetUtcNow();
            await KeepAsync(network, read, topology, moment, null, cancellation).ConfigureAwait(false);
            await store.NoteAsync(network.Service.Id, network.VersionId, new UtilityMoment("enableTopology", moment, took.ElapsedMilliseconds), cancellation)
                .ConfigureAwait(false);

            if (first)
            {
                await store.NoteAsync(network.Service.Id, network.VersionId,
                    new UtilityMoment("initialEnableTopology", moment, took.ElapsedMilliseconds), cancellation).ConfigureAwait(false);
            }

            await MarkAsync(network, null, cancellation).ConfigureAwait(false);
            await ShowDirtyAsync(network, cancellation).ConfigureAwait(false);
            Enabled(logger, network.Service.QualifiedName, topology.Elements.Length, topology.Associations.Count, topology.Errors.Count, took.ElapsedMilliseconds);
            return (moment, topology.Errors.Count);
        }, cancellation);

    /// <summary>Puts the graph away; traces need it enabled again.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done.</returns>
    public Task<DateTimeOffset> DisableAsync(NetworkInVersion network, CancellationToken cancellation) =>
        AloneAsync(network, async () =>
        {
            DateTimeOffset moment = clock.GetUtcNow();
            await store.DeleteTopologyAsync(network.Service.Id, null, cancellation).ConfigureAwait(false);
            await store.NoteAsync(network.Service.Id, network.VersionId, new UtilityMoment("disableTopology", moment, 0), cancellation).ConfigureAwait(false);
            await ShowDirtyAsync(network, cancellation).ConfigureAwait(false);
            return moment;
        }, cancellation);

    private async Task<ValidatedNetwork> KeepAsync(
        NetworkInVersion network, UtilitySnapshot snapshot, UtilityTopology topology, DateTimeOffset moment, Guid? from, CancellationToken cancellation)
    {
        Guid stamp = Guid.NewGuid();
        string? errors = topology.Errors.Count == 0 ? null
            : JsonSerializer.Serialize(topology.Errors.GroupBy(e => e.Code).ToDictionary(e => e.Key.ToString(), e => e.Count()));

        if (!await store.SaveTopologyAsync(network.Service.Id, network.VersionId,
                new UtilityTopologyRecord(snapshot.Write(), moment, stamp, errors), from, cancellation).ConfigureAwait(false))
        {
            throw new UtilityRefusedException(409, "The network was validated by someone else meanwhile. Nothing was changed; try again.");
        }

        ValidatedNetwork kept = new(stamp, snapshot, topology, moment);
        Hold((network.Service.Id, network.VersionId), kept, network.ChangedAt);
        return kept;
    }

    /// <summary>Takes the edited features into the graph.</summary>
    /// <param name="network">The network.</param>
    /// <param name="chosen">Which of the edited features, or null for all.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What it came to.</returns>
    public Task<ValidationOutcome> ValidateAsync(NetworkInVersion network, Func<DirtyElement, bool>? chosen, CancellationToken cancellation) =>
        AloneAsync(network, async () =>
        {
            Stopwatch took = Stopwatch.StartNew();
            ValidatedNetwork before = await EnabledAsync(network, cancellation).ConfigureAwait(false);
            bool own = network.IsDefault || await store.StampAsync(network.Service.Id, network.VersionId, cancellation).ConfigureAwait(false) is not null;
            PresentNetwork present = await PresentAsync(network, cancellation).ConfigureAwait(false);
            DirtyElement[] picked = [.. present.Dirty.Where(d => chosen?.Invoke(d) != false)];
            DateTimeOffset moment = clock.GetUtcNow();
            bool full = picked.Length == present.Dirty.Count;
            IReadOnlyList<string> touched = [];
            UtilityTopology topology = before.Topology;

            if (picked.Length > 0)
            {
                HashSet<Guid> ids = [.. picked.Select(d => d.GlobalId)];
                UtilitySnapshot merged = before.Snapshot.With(present.Snapshot, ids);
                topology = new UtilityTopology(network.Definition, merged);
                await KeepAsync(network, merged, topology, moment, own ? before.Stamp : null, cancellation).ConfigureAwait(false);
                touched = Touched(ids, before.Topology, topology, present.Snapshot);
                await MarkAsync(network, touched, cancellation).ConfigureAwait(false);
            }

            await store.NoteAsync(network.Service.Id, network.VersionId,
                new UtilityMoment(chosen is null ? "fullValidateTopology" : "partialValidateTopology", moment, took.ElapsedMilliseconds), cancellation)
                .ConfigureAwait(false);
            int left = await ShowDirtyAsync(network, cancellation).ConfigureAwait(false);
            HashSet<Guid> wrong = [.. topology.Errors.Select(e => e.GlobalId)];
            return new ValidationOutcome(moment, full, picked.Any(d => wrong.Contains(d.GlobalId)), left, touched);
        }, cancellation);

    /// <summary>The subnetworks an edit is in or beside, by the names their features have.</summary>
    private static IReadOnlyList<string> Touched(HashSet<Guid> ids, UtilityTopology before, UtilityTopology after, UtilitySnapshot now)
    {
        HashSet<Guid> near = [.. ids];

        foreach (UtilityTopology net in (UtilityTopology[])[before, after])
        {
            foreach (Guid id in ids)
            {
                if (!net.IndexOf.TryGetValue(id, out int element))
                {
                    continue;
                }

                IEnumerable<int> nodes = net.Sources[element].IsEdge
                    ? net.ArcsOf(element).SelectMany(a => new[] { net.From(a), net.To(a) }).Distinct() : net.NodesOf(element);

                foreach (int node in nodes)
                {
                    if (net.NodeElement(node) is >= 0 and int at)
                    {
                        near.Add(net.Elements[at].GlobalId);
                    }

                    foreach (int arc in net.ArcsAt(node))
                    {
                        if (net.ArcElement(arc) is >= 0 and int line)
                        {
                            near.Add(net.Elements[line].GlobalId);
                        }

                        if (net.NodeElement(net.Across(arc, node)) is >= 0 and int beyond)
                        {
                            near.Add(net.Elements[beyond].GlobalId);
                        }
                    }
                }
            }
        }

        return [.. near.Select(now.Elements.GetValueOrDefault).OfType<UtilityElement>().SelectMany(e => Names(e.Subnetwork)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>The subnetworks a feature's own field names.</summary>
    /// <param name="said">The field.</param>
    /// <returns>Them; none for <c>Unknown</c>.</returns>
    public static IEnumerable<string> Names(string? said) => (said ?? string.Empty).Split(Between, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(n => !n.Equals(Unknown, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Takes what one version has validated into another: after a reconcile a version has the default's features, and after a
    /// post the default has the version's, and either was validated where it came from.
    /// </summary>
    /// <param name="into">The network that took the rows.</param>
    /// <param name="from">Which version they came from.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is done.</returns>
    public Task AdoptAsync(NetworkInVersion into, Guid from, CancellationToken cancellation) => AloneAsync(into, async () =>
    {
        if (await HeldAsync(into, into.VersionId, cancellation).ConfigureAwait(false) is not { } own
            || await HeldAsync(into, from, cancellation).ConfigureAwait(false) is not { } theirs || own.Stamp == theirs.Stamp)
        {
            return false;
        }

        UtilitySnapshot now = await ReadAsync(into, cancellation).ConfigureAwait(false);
        HashSet<Guid> still = [.. own.Snapshot.Changed(now, theirs.Snapshot).Select(d => d.GlobalId)];
        HashSet<Guid> known = [.. own.Snapshot.Changed(now).Select(d => d.GlobalId).Where(id => !still.Contains(id))];

        if (known.Count > 0)
        {
            UtilitySnapshot merged = own.Snapshot.With(now, known);
            await KeepAsync(into, merged, new UtilityTopology(into.Definition, merged), clock.GetUtcNow(), own.Stamp, cancellation).ConfigureAwait(false);
        }

        await ShowDirtyAsync(into, cancellation).ConfigureAwait(false);
        return true;
    }, cancellation);

    /// <summary>A new version begins as the network was validated in the default.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task BeginAsync(Guid serviceId, Guid version, CancellationToken cancellation)
    {
        if (await FindAsync(serviceId, cancellation).ConfigureAwait(false) is not null
            && await store.TopologyAsync(serviceId, serviceId, cancellation).ConfigureAwait(false) is { } record)
        {
            await store.SaveTopologyAsync(serviceId, version, record with { Stamp = Guid.NewGuid() }, null, cancellation).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------------------------------------ the dirty areas layer

    /// <summary>Whether the edits a layer is asked for are ones a network keeps to itself.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>A sentence, or null.</returns>
    public async Task<string?> EditRefusalAsync(PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return await FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is not { } network ? null
            : network.Definition.DirtyAreasLayerId == layer.LayerIndex
                ? $"'{layer.DisplayName}' shows what the network has not validated, and the server writes it. Validate the network instead."
            : network.Definition.RulesLayerId == layer.LayerIndex
                ? $"'{layer.DisplayName}' shows the network's rules, and the server writes it. Change the network's set-up instead."
            : null;
    }

    /// <summary>Writes the rules table again from the description.</summary>
    /// <param name="network">The network, in the default version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task WriteRulesAsync(NetworkInVersion network, CancellationToken cancellation)
    {
        if (network.Layer(network.Definition.RulesLayerId) is not { } layer)
        {
            return;
        }

        List<long> gone = [];

        await foreach (Row row in RowsAsync(layer, ["ruletype"], cancellation, shapes: false).ConfigureAwait(false))
        {
            gone.Add(row.ObjectId);
        }

        await WriteAsync(layer,
        [
            .. network.Definition.Rules.Select(r =>
            {
                Dictionary<string, object?> one = new() { ["ruletype"] = (int)r.Kind };

                foreach ((string side, RuleSide? at) in ((string, RuleSide?)[])[("from", r.From), ("to", r.To), ("via", r.Via)])
                {
                    one[side + "networksourceid"] = at?.SourceId ?? 0;
                    one[side + "assetgroup"] = at?.Group ?? 0;
                    one[side + "assettype"] = at?.Type ?? 0;
                    one[side + "terminalid"] = at?.Terminal ?? 0;
                }

                return new FeatureAdd(one, null);
            }),
        ], [], gone, cancellation).ConfigureAwait(false);
    }

    /// <summary>Makes the dirty areas layer show what is dirty and what is wrong now.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>How many dirty areas there are.</returns>
    public async Task<int> ShowDirtyAsync(NetworkInVersion network, CancellationToken cancellation)
    {
        ValidatedNetwork? validated = await ValidatedAsync(network, cancellation).ConfigureAwait(false);
        PresentNetwork? present = validated is null ? null : await PresentAsync(network, cancellation).ConfigureAwait(false);

        if (network.Layer(network.Definition.DirtyAreasLayerId) is not { } layer)
        {
            return present?.Dirty.Count ?? 0;
        }

        Dictionary<(Guid Id, int Status, int Error), (int Source, string Message, UtilityElement? Before, UtilityElement? After)> wanted = [];

        foreach (DirtyElement d in present?.Dirty ?? [])
        {
            wanted[(d.GlobalId, d.Status, 0)] = (d.SourceId, string.Empty, d.Before, d.After);
        }

        foreach (UtilityError e in validated?.Topology.Errors ?? [])
        {
            // An edited feature is dirty; what was wrong with it before the edit is seen again when it is validated.
            if (!present!.DirtyIds.Contains(e.GlobalId))
            {
                wanted[(e.GlobalId, 0, (int)e.Code)] = (e.SourceId, e.Message, null, validated!.Snapshot.Elements.GetValueOrDefault(e.GlobalId));
            }
        }

        double wide = Math.Max(network.Definition.Tolerance * 10, 1e-9);
        Dictionary<(Guid, int, int), MultiPolygon?> areas = wanted.ToDictionary(w => w.Key, w => Around(wide, w.Value.Before, w.Value.After));
        string shown = $"{validated?.Stamp}|{wanted.Count}|{areas.Aggregate(0L, (sum, a) => unchecked(sum + HashCode.Combine(a.Key, a.Value?.Envelope)))}";
        (Guid, Guid) key = (network.Service.Id, network.VersionId);

        if (_shown.TryGetValue(key, out string? last) && last == shown)
        {
            return present?.Dirty.Count ?? 0;
        }

        // Two maps that ask at once would each write what is dirty.
        SemaphoreSlim gate = _drawing.GetOrAdd(network.Service.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            if (!_shown.TryGetValue(key, out last) || last != shown)
            {
                await DrawAsync(layer, wanted, areas, wide, cancellation).ConfigureAwait(false);
                _shown[key] = shown;
            }
        }
        finally
        {
            gate.Release();
        }

        return present?.Dirty.Count ?? 0;
    }

    private async Task DrawAsync(
        PublishedLayer layer, Dictionary<(Guid Id, int Status, int Error), (int Source, string Message, UtilityElement? Before, UtilityElement? After)> wanted,
        Dictionary<(Guid, int, int), MultiPolygon?> areas, double wide, CancellationToken cancellation)
    {
        // An area is the same one while it is about the same edit and where it was: a line that is moved twice has another.
        bool There((Guid, int, int) one, Envelope at) => areas.TryGetValue(one, out MultiPolygon? area) && (area?.Envelope ?? Envelope.Empty) is var b
            && b.IsEmpty == at.IsEmpty && (b.IsEmpty || (Math.Abs(b.MinX - at.MinX) < wide / 10 && Math.Abs(b.MinY - at.MinY) < wide / 10
                && Math.Abs(b.MaxX - at.MaxX) < wide / 10 && Math.Abs(b.MaxY - at.MaxY) < wide / 10));

        List<long> gone = [];
        HashSet<(Guid, int, int)> there = [];

        await foreach (Row row in RowsAsync(layer, ["guid", "status", "errorcode"], cancellation).ConfigureAwait(false))
        {
            (Guid, int, int) one = (AsGuid(row["guid"]) ?? Guid.Empty, Whole(row["status"]), Whole(row["errorcode"]));

            if (!There(one, row.Geometry?.Envelope ?? Envelope.Empty) || !there.Add(one))
            {
                gone.Add(row.ObjectId);
            }
        }

        DateTimeOffset now = clock.GetUtcNow();
        List<FeatureAdd> adds =
        [
            .. wanted.Where(w => !there.Contains(w.Key)).Select(w => new FeatureAdd(
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["guid"] = w.Key.Id, ["status"] = w.Key.Status, ["sourceid"] = w.Value.Source, ["errorcode"] = w.Key.Error,
                    ["errormessage"] = w.Value.Message, ["isretired"] = 0, ["creationdate"] = now,
                },
                areas[w.Key])),
        ];

        await WriteAsync(layer, adds, [], gone, cancellation).ConfigureAwait(false);
    }

    private static MultiPolygon? Around(double wide, UtilityElement? before, UtilityElement? after)
    {
        (double XMin, double YMin, double XMax, double YMax)? all = null;

        foreach (UtilityElement? e in (UtilityElement?[])[before, after])
        {
            if (e?.Box() is { } box)
            {
                all = all is { } a
                    ? (Math.Min(a.XMin, box.XMin), Math.Min(a.YMin, box.YMin), Math.Max(a.XMax, box.XMax), Math.Max(a.YMax, box.YMax)) : box;
            }
        }

        if (all is not { } b)
        {
            return null;
        }

        (double x1, double y1, double x2, double y2) = (b.XMin - wide, b.YMin - wide, b.XMax + wide, b.YMax + wide);
        return new MultiPolygon([new Polygon(new LinearRing(XySequence.Wrap([x1, y1, x2, y1, x2, y2, x1, y2, x1, y1])))]);
    }

    /// <summary>Takes note of what the work writes, as ArcGIS's operations answer it when they are asked to.</summary>
    /// <typeparam name="T">What the work answers.</typeparam>
    /// <param name="notes">Where.</param>
    /// <param name="work">The work.</param>
    /// <returns>Its answer.</returns>
    public async Task<T> NotingAsync<T>(EditNotes? notes, Func<Task<T>> work)
    {
        _notes.Value = notes;

        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            _notes.Value = null;
        }
    }

    /// <summary>Writes rows of one layer, some thousands at a time, or stops with what the layer said.</summary>
    /// <param name="layer">The layer, in its version.</param>
    /// <param name="adds">What to add.</param>
    /// <param name="updates">What to change.</param>
    /// <param name="deletes">What to take away.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The ids of what was added.</returns>
    public async Task<IReadOnlyList<EditResult>> WriteAsync(
        PublishedLayer layer, IReadOnlyList<FeatureAdd> adds, IReadOnlyList<FeatureUpdate> updates, IReadOnlyList<long> deletes, CancellationToken cancellation)
    {
        if (adds.Count + updates.Count + deletes.Count == 0)
        {
            return [];
        }

        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        HashSet<string> has = new(described.Fields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        IFeatureWriter writer = connections.WriterFor(layer, described.Fields, described.Tracking, described.Subtypes);
        List<EditResult> made = [];
        EditNotes? notes = _notes.Value;
        string? signs = Providers.PostGis.ReaderSession.Name;

        if (notes is not null)
        {
            await notes.BeforeAsync(layer, [.. updates.Select(u => u.Identity)], deletes).ConfigureAwait(false);
        }

        Dictionary<string, object?> Known(IReadOnlyDictionary<string, object?> all) =>
            all.Where(a => has.Contains(a.Key)).ToDictionary(a => described.Fields.First(f => f.Name.Equals(a.Key, StringComparison.OrdinalIgnoreCase)).Name, a => a.Value);

        async Task ApplyAsync(EditBatch batch)
        {
            EditOutcome outcome = await writer.ApplyAsync(batch, cancellation).ConfigureAwait(false);

            if (!outcome.AllSucceeded)
            {
                string why = outcome.Adds.Concat(outcome.Updates).Concat(outcome.Deletes).First(r => !r.Succeeded).Error ?? "it was refused";
                throw new UtilityRefusedException(409, $"'{layer.DisplayName}' could not be written: {why}");
            }

            made.AddRange(outcome.Adds);
        }

        foreach (long[] some in deletes.Chunk(EditsAtOnce))
        {
            await ApplyAsync(new EditBatch([], [], some, Editor: signs)).ConfigureAwait(false);
        }

        foreach (FeatureAdd[] some in adds.Select(a => a with { Attributes = Known(a.Attributes) }).Chunk(EditsAtOnce))
        {
            await ApplyAsync(new EditBatch(some, [], [], Editor: signs, KeepsGlobalIds: some[0].Attributes.Keys.Any(k => k.Equals(GlobalIds.Column, StringComparison.OrdinalIgnoreCase))))
                .ConfigureAwait(false);
        }

        foreach (FeatureUpdate[] some in updates.Select(u => u with { Attributes = Known(u.Attributes) }).Where(u => u.Attributes.Count > 0 || u.Geometry is not null).Chunk(EditsAtOnce))
        {
            await ApplyAsync(new EditBatch([], some, [], Editor: signs)).ConfigureAwait(false);
        }

        if (notes is not null)
        {
            await notes.AfterAsync(layer, [.. made.Select(m => m.Identity)], [.. updates.Select(u => u.Identity)]).ConfigureAwait(false);
        }

        return made;
    }

    [LoggerMessage(EventId = 2796, Level = LogLevel.Information,
        Message = "Network of {Service} enabled: {Elements} features, {Associations} associations, {Errors} errors, in {Ms} ms.")]
    private static partial void Enabled(ILogger logger, string service, int elements, int associations, int errors, long ms);
}
