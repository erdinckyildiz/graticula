using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Network;

/// <summary>
/// How a network service reads its layer — ADR-322 §5.1: the fields for minutes or speed, one-way and street name, the
/// default speed and the snapping tolerance. Stored as the item's JSON.
/// </summary>
/// <param name="MinutesField">A field holding each street's travel time in minutes, or null.</param>
/// <param name="SpeedField">A field holding each street's speed, or null.</param>
/// <param name="SpeedUnits"><c>kmh</c> or <c>mph</c>.</param>
/// <param name="OneWayField">A field holding the one-way code, or null.</param>
/// <param name="NameField">A field holding the street name, or null.</param>
/// <param name="DefaultSpeedKmh">The speed of a street with no usable time; null for none.</param>
/// <param name="SnapToleranceMeters">Endpoints closer than this are one junction.</param>
internal sealed record NetworkMapping(
    string? MinutesField,
    string? SpeedField,
    string SpeedUnits,
    string? OneWayField,
    string? NameField,
    double? DefaultSpeedKmh,
    double SnapToleranceMeters)
{
    /// <summary>Whether the network offers a time cost.</summary>
    public bool TimeMapped => MinutesField is not null || SpeedField is not null || DefaultSpeedKmh is not null;

    /// <summary>The mapping as stored.</summary>
    public string ToJson() => new JsonObject
    {
        ["minutesField"] = MinutesField,
        ["speedField"] = SpeedField,
        ["speedUnits"] = SpeedUnits,
        ["oneWayField"] = OneWayField,
        ["nameField"] = NameField,
        ["defaultSpeedKmh"] = DefaultSpeedKmh,
        ["snapToleranceMeters"] = SnapToleranceMeters,
    }.ToJsonString();

    /// <summary>The mapping as a document for a client.</summary>
    public JsonObject ToNode() => (JsonNode.Parse(ToJson()) as JsonObject)!;

    /// <summary>Reads a stored mapping; a damaged one reads as length only.</summary>
    public static NetworkMapping Read(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonObject o)
            {
                return new NetworkMapping(
                    Text(o["minutesField"]), Text(o["speedField"]), Text(o["speedUnits"]) ?? "kmh", Text(o["oneWayField"]),
                    Text(o["nameField"]), Number(o["defaultSpeedKmh"]), Number(o["snapToleranceMeters"]) ?? 1);
            }
        }
        catch (JsonException)
        {
            // Falls through.
        }

        return new NetworkMapping(null, null, "kmh", null, null, null, 1);
    }

    /// <summary>
    /// Reads a mapping a client sent, checking each field against the layer's — or says why it cannot be used.
    /// </summary>
    /// <param name="sent">The request's mapping.</param>
    /// <param name="fields">The layer's fields: name and whether numeric.</param>
    /// <param name="mapping">The mapping, on success.</param>
    /// <returns>Null on success, or the refusal.</returns>
    public static string? TryParse(JsonObject? sent, IReadOnlyDictionary<string, bool> fields, out NetworkMapping? mapping)
    {
        mapping = null;
        sent ??= [];

        string? Field(string key, bool numeric, out string? refusal)
        {
            refusal = null;
            string? name = Text(sent[key]);

            if (name is null)
            {
                return null;
            }

            string? found = fields.Keys.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));

            if (found is null)
            {
                refusal = $"{key} names '{name}', which the layer does not have. Its fields: {string.Join(", ", fields.Keys)}.";
                return null;
            }

            if (numeric && !fields[found])
            {
                refusal = $"{key} names '{found}', which is not a number.";
                return null;
            }

            return found;
        }

        string? minutes = Field("minutesField", true, out string? why);

        if (why is not null)
        {
            return why;
        }

        string? speed = Field("speedField", true, out why);

        if (why is not null)
        {
            return why;
        }

        if (minutes is not null && speed is not null)
        {
            return "Map minutesField or speedField, not both: a street's time comes from one of them.";
        }

        string? oneWay = Field("oneWayField", false, out why);

        if (why is not null)
        {
            return why;
        }

        string? name = Field("nameField", false, out why);

        if (why is not null)
        {
            return why;
        }

        string units = (Text(sent["speedUnits"]) ?? "kmh").ToLowerInvariant();

        if (units is not ("kmh" or "mph"))
        {
            return "speedUnits is kmh or mph.";
        }

        double? fallback = Number(sent["defaultSpeedKmh"]);

        if (fallback is not null && fallback is not (> 0 and <= 300))
        {
            return "defaultSpeedKmh is above 0 and at most 300.";
        }

        double tolerance = Number(sent["snapToleranceMeters"]) ?? 1;

        if (tolerance is < 0 or > 50 || double.IsNaN(tolerance))
        {
            return "snapToleranceMeters is 0 to 50.";
        }

        mapping = new NetworkMapping(minutes, speed, units, oneWay, name, fallback, tolerance);
        return null;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static double? Number(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue(out double d) => d,
        JsonValue v when v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) => p,
        _ => null,
    };
}

/// <summary>A built network and what it was built from.</summary>
/// <param name="Network">The graph.</param>
/// <param name="DataChangedAt">The layer's <c>DataChangedAt</c> when it was read.</param>
/// <param name="Mapping">The mapping it was built with.</param>
/// <param name="UnknownOneWay">Rows whose one-way code was not one of the known ones, read as both ways.</param>
internal sealed record BuiltNetwork(RoadNetwork Network, DateTimeOffset? DataChangedAt, string Mapping, int UnknownOneWay)
{
    /// <summary>When it was built, which the item page says beside its edge count.</summary>
    public DateTimeOffset BuiltAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// A registered layer's table version read before its rows (<see cref="RegisteredTableVersion"/>, D-510), or null for a
    /// hosted layer or a source that cannot say.
    /// </summary>
    public string? TableVersion { get; init; }
}

/// <summary>A layer that cannot be built into a network, with the sentence why.</summary>
internal sealed class NetworkBuildException(string message) : Exception(message);

/// <summary>
/// The networks of every network service, kept in memory — ADR-322 §5.2: built on first use, rebuilt when the layer's
/// rows changed (its <c>DataChangedAt</c>, or for a registered table its own version, D-510) or when asked, and answered
/// from the old graph while a new one builds.
/// </summary>
internal sealed partial class NetworkGraphs(ServiceContexts contexts, ILogger<NetworkGraphs> logger)
{
    /// <summary>The most edges a network may have — ADR-322 §5.2 (INFERRED c).</summary>
    public const int MaximumEdges = 2_000_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed class Entry
    {
        public Task<BuiltNetwork>? Current;
        public Task<BuiltNetwork>? Building;
        public readonly object Gate = new();
    }

    /// <summary>
    /// The network of a service, built or rebuilt as needed. A layer changed since the graph was built starts a rebuild;
    /// until it finishes the old graph answers.
    /// </summary>
    /// <param name="service">The service.</param>
    /// <param name="layer">Its layer, read now.</param>
    /// <param name="force">True to rebuild whatever the layer says, and wait for it.</param>
    /// <param name="cancellation">Cancellation of the request; a build runs on regardless, for the next one.</param>
    /// <returns>The network.</returns>
    public async Task<BuiltNetwork> GetAsync(NetworkService service, PublishedLayer layer, bool force, CancellationToken cancellation)
    {
        Entry entry = _entries.GetOrAdd(service.Id, _ => new Entry());
        Task<BuiltNetwork>? current, building;

        // D-510: a registered table edited outside this server moves its own version, which DataChangedAt never sees.
        string? version = await RegisteredTableVersion.OfAsync(contexts, layer, cancellation).ConfigureAwait(false);

        lock (entry.Gate)
        {
            current = entry.Current;
            bool stale = current is { IsCompletedSuccessfully: true }
                && (current.Result.DataChangedAt != layer.DataChangedAt || current.Result.Mapping != service.Mapping
                    || (version is not null && !string.Equals(version, current.Result.TableVersion, StringComparison.Ordinal)));
            bool failed = current is { IsFaulted: true } or { IsCanceled: true };

            if ((current is null || stale || failed || force) && entry.Building is null)
            {
                Task<BuiltNetwork> started = Task.Run(() => BuildAsync(service, layer, CancellationToken.None), CancellationToken.None);
                entry.Building = started;
                _ = started.ContinueWith(
                    done =>
                    {
                        lock (entry.Gate)
                        {
                            if (done.IsCompletedSuccessfully || entry.Current is not { IsCompletedSuccessfully: true })
                            {
                                entry.Current = done;
                            }

                            entry.Building = null;
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            building = entry.Building;
        }

        // The old graph answers while a new one builds, unless asked to wait or there is nothing usable yet.
        if (!force && current is { IsCompletedSuccessfully: true })
        {
            return current.Result;
        }

        return await (building ?? current!).WaitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Keeps a network built at publish, so the first solve does not build it again.</summary>
    public void Seed(string serviceId, BuiltNetwork built)
    {
        Entry entry = _entries.GetOrAdd(serviceId, _ => new Entry());

        lock (entry.Gate)
        {
            entry.Current = Task.FromResult(built);
        }
    }

    /// <summary>The network a service has in memory now, without building one, or null.</summary>
    /// <param name="serviceId">The service's item id.</param>
    /// <returns>The last network built, or null when none has been built since this node started.</returns>
    public BuiltNetwork? Peek(string serviceId)
    {
        if (!_entries.TryGetValue(serviceId, out Entry? entry))
        {
            return null;
        }

        lock (entry.Gate)
        {
            return entry.Current is { IsCompletedSuccessfully: true } done ? done.Result : null;
        }
    }

    /// <summary>Forgets a service's network, when the service is deleted.</summary>
    public void Forget(string serviceId) => _entries.TryRemove(serviceId, out _);

    /// <summary>Reads the layer and builds its network.</summary>
    internal async Task<BuiltNetwork> BuildAsync(NetworkService service, PublishedLayer layer, CancellationToken cancellation)
    {
        NetworkMapping mapping = NetworkMapping.Read(service.Mapping);

        // Before the rows: an edit during the read leaves this graph behind the table and the next solve rebuilds (D-510).
        string? version = await RegisteredTableVersion.OfAsync(contexts, layer, cancellation).ConfigureAwait(false);
        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        List<string> fields = [];

        foreach (string? f in new[] { mapping.MinutesField, mapping.SpeedField, mapping.OneWayField, mapping.NameField })
        {
            if (f is not null)
            {
                string? found = described.Fields.Select(d => d.Name).FirstOrDefault(n => string.Equals(n, f, StringComparison.OrdinalIgnoreCase));

                if (found is null)
                {
                    throw new NetworkBuildException($"The layer no longer has the field '{f}' this network service maps. Publish it again.");
                }

                if (!fields.Contains(found, StringComparer.Ordinal))
                {
                    fields.Add(found);
                }
            }
        }

        List<NetworkSegment> segments = [];
        int unknown = 0;
        int page = FeatureQuery.MaximumLimit;
        string identity = layer.Definition.IdentityColumn;

        for (int offset = 0; ; offset += page)
        {
            int read = 0;

            await foreach (Feature feature in source.ReadAsync(
                new FeatureQuery(page, fields: fields, offset: offset, orderBy: [new Graticula.Features.SortKey(identity, false)], outSrid: 4326),
                cancellation).ConfigureAwait(false))
            {
                read++;
                long oid = long.TryParse(feature.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : offset + read;
                EdgeTravel travel = EdgeTravel.Both;

                if (mapping.OneWayField is { } oneWay)
                {
                    travel = RoadNetwork.OneWay(Value(feature, oneWay), out bool known);
                    unknown += known ? 0 : 1;
                }

                double? minutes = mapping.MinutesField is { } m ? Number(Value(feature, m)) : null;
                double? speed = mapping.SpeedField is { } s ? Number(Value(feature, s)) : null;

                if (speed is not null && mapping.SpeedUnits == "mph")
                {
                    speed *= 1.609344;
                }

                string? name = mapping.NameField is { } n ? Value(feature, n)?.ToString() : null;

                foreach (IReadOnlyList<(double, double)> part in Parts(feature.Geometry))
                {
                    segments.Add(new NetworkSegment(part, oid, travel, minutes, speed, name));
                }

                if (segments.Count > MaximumEdges)
                {
                    throw new NetworkBuildException(
                        $"The layer has more than {MaximumEdges:N0} line parts; a network here holds at most that many (ADR-322 §5.2).");
                }
            }

            if (read < page)
            {
                break;
            }
        }

        RoadNetwork network = RoadNetwork.Build(
            segments, new NetworkBuildOptions(mapping.SnapToleranceMeters, mapping.DefaultSpeedKmh, mapping.TimeMapped));

        Built(logger, service.Name, network.EdgeCount, network.JunctionCount, network.Report.Parts, network.Report.Milliseconds);

        return new BuiltNetwork(network, layer.DataChangedAt, service.Mapping, unknown) { TableVersion = version };

        static object? Value(Feature feature, string field)
        {
            for (int i = 0; i < feature.Schema.Count; i++)
            {
                if (string.Equals(feature.Schema.Names[i], field, StringComparison.OrdinalIgnoreCase))
                {
                    return feature[i];
                }
            }

            return null;
        }
    }

    private static double? Number(object? value) => value switch
    {
        null => null,
        double d => d,
        float f => f,
        decimal m => (double)m,
        int i => i,
        long l => l,
        short s => s,
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) => p,
        IConvertible c => TryConvert(c),
        _ => null,
    };

    private static double? TryConvert(IConvertible value)
    {
        try
        {
            return value.ToDouble(CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static IEnumerable<IReadOnlyList<(double, double)>> Parts(Geometry? geometry)
    {
        switch (geometry)
        {
            case LineString line when !line.IsEmpty:
                yield return Coordinates(line);
                break;
            case MultiLineString lines:
                foreach (LineString part in lines.Parts)
                {
                    if (!part.IsEmpty)
                    {
                        yield return Coordinates(part);
                    }
                }

                break;
        }
    }

    private static List<(double, double)> Coordinates(LineString line)
    {
        List<(double, double)> points = new(line.Coordinates.Count);

        for (int i = 0; i < line.Coordinates.Count; i++)
        {
            points.Add((line.Coordinates.X(i), line.Coordinates.Y(i)));
        }

        return points;
    }

    [LoggerMessage(EventId = 2795, Level = LogLevel.Information,
        Message = "Network service {Service}: {Edges} edges, {Junctions} junctions, {Parts} parts, built in {Ms} ms.")]
    private static partial void Built(ILogger logger, string service, int edges, int junctions, int parts, long ms);
}
