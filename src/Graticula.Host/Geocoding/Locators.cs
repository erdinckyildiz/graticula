using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geocoding.Locators;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Geocoding;

/// <summary>
/// A point-address locator's definition — ADR-326 §5.1: the layer it is built from and its fields' roles. Kept as the
/// content of its item.
/// </summary>
/// <param name="Folder">The source service's folder, or null for the root.</param>
/// <param name="Service">The source service's name.</param>
/// <param name="Layer">The source layer's index in it.</param>
/// <param name="Fields">Each role to the layer field that fills it.</param>
internal sealed record LocatorDefinition(string? Folder, string Service, int Layer, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>The roles a field may be mapped to, in the order Studio lists them.</summary>
    public static IReadOnlyList<string> Roles { get; } =
        ["houseNumber", "street", "neighborhood", "district", "city", "postal", "unit", "fullAddress"];

    /// <summary>The definition from an item's content, or null with the reason.</summary>
    /// <param name="content">The content.</param>
    /// <param name="why">Why it could not be read.</param>
    /// <returns>The definition.</returns>
    public static LocatorDefinition? Read(byte[]? content, out string? why)
    {
        why = null;

        try
        {
            JsonNode? root = content is null ? null : JsonNode.Parse(content);
            string? service = root?["source"]?["service"]?.GetValue<string>();
            int? layer = root?["source"]?["layer"]?.GetValue<int>();

            if (service is null || layer is null || root?["fields"] is not JsonObject fields)
            {
                why = "The locator's definition is not one this server wrote: it names no source layer or no fields.";
                return null;
            }

            Dictionary<string, string> map = new(StringComparer.Ordinal);

            foreach ((string role, JsonNode? field) in fields)
            {
                if (field?.GetValue<string>() is { Length: > 0 } name)
                {
                    map[role] = name;
                }
            }

            return new LocatorDefinition(root?["source"]?["folder"]?.GetValue<string>(), service, layer.Value, map);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            why = "The locator's definition could not be read: " + e.Message;
            return null;
        }
    }

    /// <summary>The definition as its item keeps it.</summary>
    /// <returns>UTF-8 JSON.</returns>
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1,
        source = new { folder = Folder, service = Service, layer = Layer },
        fields = Fields,
    });

    /// <summary>Why a field map cannot make a point-address locator, or null when it can (ADR-326 §5.1).</summary>
    /// <param name="fields">The map.</param>
    /// <returns>The sentence, or null.</returns>
    public static string? Refusal(IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        if (fields.Keys.FirstOrDefault(role => !Roles.Contains(role)) is { } unknown)
        {
            return $"'{unknown}' is not a role a locator's field can have. The roles are {string.Join(", ", Roles)}.";
        }

        if (!fields.ContainsKey("street") && !fields.ContainsKey("fullAddress"))
        {
            return "Map the street field, or the full-address field: a point-address locator finds an address by its street.";
        }

        if (!fields.ContainsKey("houseNumber") && !fields.ContainsKey("fullAddress"))
        {
            return "Map the house-number field, or the full-address field: without either this would be a street locator, "
                + "which this server does not build (ADR-326 §5.8).";
        }

        return null;
    }
}

/// <summary>The settings point-address locators run under — ADR-326 §5.3, §5.6.</summary>
/// <param name="MaximumPoints">The most points one locator indexes; a layer with more is refused.</param>
/// <param name="RegisteredMaxAge">How old a registered layer's index may be before a request rebuilds it.</param>
/// <param name="MaxBatchSize">The most records one <c>geocodeAddresses</c> request geocodes.</param>
/// <param name="Idle">How long an index nobody has asked is kept on a node before it is let go (D-525).</param>
internal sealed record LocatorSettings(int MaximumPoints, TimeSpan RegisteredMaxAge, int MaxBatchSize, TimeSpan Idle = default)
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Graticula:Locators";

    /// <summary>The defaults.</summary>
    public static LocatorSettings Default { get; } = new(2_000_000, TimeSpan.FromMinutes(60), 1000, TimeSpan.FromHours(24));

    /// <summary>The batch size a client is advised to send.</summary>
    public int SuggestedBatchSize => Math.Min(MaxBatchSize, 150);

    /// <summary>Reads the settings; an unusable value refuses to start with the key named (D-171).</summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The settings.</returns>
    public static LocatorSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        int Whole(string key, int fallback, int least, int most)
        {
            if (configuration[$"{Section}:{key}"] is not { Length: > 0 } raw)
            {
                return fallback;
            }

            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < least || value > most)
            {
                throw new InvalidOperationException(
                    $"{Section}:{key} is '{raw}'; it must be a whole number from {least} to {most}.");
            }

            return value;
        }

        return new LocatorSettings(
            Whole("MaximumPoints", Default.MaximumPoints, 1, 20_000_000),
            TimeSpan.FromMinutes(Whole("RegisteredMaxAgeMinutes", (int)Default.RegisteredMaxAge.TotalMinutes, 1, 7 * 24 * 60)),
            Whole("MaxBatchSize", Default.MaxBatchSize, 1, 10_000),
            TimeSpan.FromMinutes(Whole("IdleMinutes", (int)Default.Idle.TotalMinutes, 1, 30 * 24 * 60)));
    }
}

/// <summary>What a locator's index is doing, as its item page and Studio show it.</summary>
/// <param name="State"><c>none</c>, <c>building</c>, <c>built</c> or <c>failed</c>.</param>
/// <param name="Points">How many points it holds.</param>
/// <param name="Streets">How many streets.</param>
/// <param name="Localities">How many localities.</param>
/// <param name="Words">How many distinct words.</param>
/// <param name="BuiltAt">When it was built.</param>
/// <param name="BuildMilliseconds">How long the build took, reading the layer included.</param>
/// <param name="Error">Why the last build failed, or null.</param>
/// <param name="Rebuilding">Whether a rebuild is running behind the index that answers.</param>
internal sealed record LocatorIndexState(
    string State, int Points, int Streets, int Localities, int Words, DateTimeOffset? BuiltAt, long BuildMilliseconds,
    string? Error, bool Rebuilding);

/// <summary>
/// Each locator's index on this node, built from its layer and rebuilt when the layer changes — ADR-326 §5.3.
/// </summary>
/// <remarks>
/// <para>
/// <b>Keyed by a stamp</b>: a hosted layer's recorded change times (migration 127) and the definition's own time. A
/// registered layer's table is written where this server cannot see, so its index is rebuilt when the table's own
/// version moves — <see cref="RegisteredTableVersion"/>, PostgreSQL's write counters for the table, read on each request
/// (D-526, repaid 2026-12-10) — and by age only where the source has no version to give.
/// </para>
/// <para>
/// <b>Rebuilt behind the old one.</b> While a rebuild runs, the index it replaces answers; only a locator with no index
/// yet makes its request wait. One build at a time per locator.
/// </para>
/// </remarks>
internal sealed partial class LocatorIndexes(
    CatalogFallback catalog, ServiceContexts contexts, LocatorSettings settings, TimeProvider time, ILogger<LocatorIndexes> logger)
{
    private sealed class Entry
    {
        public IndexGeocoder? Index { get; set; }

        public string? Stamp { get; set; }

        public string? TableVersion { get; set; }

        public DateTimeOffset BuiltAt { get; set; }

        public long BuildMilliseconds { get; set; }

        public string? Error { get; set; }

        public Task<(IndexGeocoder? Index, int Status, string? Why)>? Building { get; set; }

        public object Gate { get; } = new();

        public DateTimeOffset LastAsked { get; set; }
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _sweptTicks;

    /// <summary>How often, at most, a request looks for idle indexes to let go (D-525).</summary>
    internal static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    /// <summary>The settings.</summary>
    public LocatorSettings Settings => settings;

    /// <summary>
    /// The locator's index, built or rebuilt as its stamp says; null with a status and a sentence when it cannot be.
    /// </summary>
    /// <param name="document">The locator's item.</param>
    /// <param name="definition">Its definition.</param>
    /// <param name="force">Rebuild now and wait for it, whatever the stamp says.</param>
    /// <param name="cancellation">The caller's; a rebuild started behind an index runs to its end regardless.</param>
    /// <returns>The index, or the refusal.</returns>
    public async Task<(IndexGeocoder? Index, int Status, string? Why)> GetAsync(
        Document document, LocatorDefinition definition, bool force, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(definition);

        (PublishedLayer? layer, int status, string? why) = await LayerAsync(definition, cancellation).ConfigureAwait(false);

        if (layer is null)
        {
            return (null, status, why);
        }

        string stamp = StampOf(layer, document);
        Entry entry = Track(document.Id);
        Task<(IndexGeocoder? Index, int Status, string? Why)> building;

        // D-526: a registered table's own version, where its source can say; null for a hosted layer or one that cannot.
        string? version = await RegisteredTableVersion.OfAsync(contexts, layer, cancellation).ConfigureAwait(false);

        lock (entry.Gate)
        {
            bool stale = entry.Index is null || entry.Stamp != stamp || (!layer.Definition.IsHosted && RegisteredStale(entry, version));

            if (!force && !stale)
            {
                return (entry.Index, 200, null);
            }

            building = entry.Building ??= Task.Run(() => BuildAsync(entry, document.Id, definition, stamp), CancellationToken.None);

            // An index that answers while the next is built: the request does not wait (ADR-326 §5.3).
            if (!force && entry.Index is { } serving)
            {
                return (serving, 200, null);
            }
        }

        return await building.WaitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a registered layer's index is behind its table: its version moved, where the source has one (D-526);
    /// otherwise it is older than <see cref="LocatorSettings.RegisteredMaxAge"/>.
    /// </summary>
    private bool RegisteredStale(Entry entry, string? version) =>
        version is not null
            ? !string.Equals(version, entry.TableVersion, StringComparison.Ordinal)
            : time.GetUtcNow() - entry.BuiltAt > settings.RegisteredMaxAge;

    /// <summary>What a locator's index is doing on this node.</summary>
    /// <param name="id">The locator's id.</param>
    /// <returns>Its state.</returns>
    public LocatorIndexState StateOf(string id)
    {
        if (!_entries.TryGetValue(id, out Entry? entry))
        {
            return new LocatorIndexState("none", 0, 0, 0, 0, null, 0, null, false);
        }

        lock (entry.Gate)
        {
            AddressIndex? index = entry.Index?.Index;
            string state = index is not null ? "built" : entry.Building is not null ? "building" : entry.Error is not null ? "failed" : "none";
            return new LocatorIndexState(
                state, index?.Count ?? 0, index?.StreetCount ?? 0, index?.LocalityCount ?? 0, index?.WordCount ?? 0,
                index is null ? null : entry.BuiltAt, entry.BuildMilliseconds, entry.Error, index is not null && entry.Building is not null);
        }
    }

    /// <summary>
    /// The entry a request for a locator uses, marked as asked now; and, at most once a <see cref="SweepEvery"/>, every
    /// other index nobody has asked for <see cref="LocatorSettings.Idle"/> is let go (D-525). A deleted locator's index
    /// goes the same way, since nothing asks for it again. One being built is kept until its build ends.
    /// </summary>
    /// <param name="id">The locator's id.</param>
    /// <returns>Its entry.</returns>
    private Entry Track(string id)
    {
        DateTimeOffset now = time.GetUtcNow();
        Entry entry = _entries.GetOrAdd(id, _ => new Entry());
        lock (entry.Gate)
        {
            entry.LastAsked = now;
        }

        long last = Interlocked.Read(ref _sweptTicks);
        TimeSpan idle = settings.Idle > TimeSpan.Zero ? settings.Idle : LocatorSettings.Default.Idle;
        if (now.UtcTicks - last >= SweepEvery.Ticks && Interlocked.CompareExchange(ref _sweptTicks, now.UtcTicks, last) == last)
        {
            foreach ((string other, Entry held) in _entries)
            {
                bool gone;
                lock (held.Gate)
                {
                    gone = held.Building is null && now - held.LastAsked > idle;
                }

                if (gone && _entries.TryRemove(new KeyValuePair<string, Entry>(other, held)))
                {
                    Evicted(logger, other, idle.TotalMinutes);
                }
            }
        }

        return entry;
    }

    /// <summary>How many locators have an index entry on this node — for the tests.</summary>
    internal int Held => _entries.Count;

    /// <summary>Marks a locator asked, as a request does before it reads the index (and sweeps as it does).</summary>
    /// <param name="id">The locator's id.</param>
    internal void Asked(string id) => Track(id);

    /// <summary>Forgets a locator's index — when its item is gone.</summary>
    /// <param name="id">The locator's id.</param>
    public void Forget(string id) => _entries.TryRemove(id, out _);

    /// <summary>The stamp an index is built against: what changes when the layer's rows or the definition change.</summary>
    internal static string StampOf(PublishedLayer layer, Document document) =>
        layer.Definition.IsHosted
            ? FormattableString.Invariant($"{layer.DataChangedAt?.UtcTicks}|{layer.SchemaChangedAt?.UtcTicks}|{document.Modified.UtcTicks}")
            : FormattableString.Invariant($"registered|{document.Modified.UtcTicks}");

    /// <summary>The definition's layer, or a status and the sentence saying why it cannot be read.</summary>
    internal async Task<(PublishedLayer? Layer, int Status, string? Why)> LayerAsync(
        LocatorDefinition definition, CancellationToken cancellation)
    {
        CatalogAnswer answer = await catalog.FindServiceAsync(definition.Folder, definition.Service, cancellation).ConfigureAwait(false);

        if (answer.Service is not { } service)
        {
            return answer.Blind
                ? (null, 503, "The platform store cannot be reached, so the layer this locator is built from cannot be read. Try again shortly.")
                : (null, 503, "The layer this locator is built from is no longer published. Its owner can choose another layer with Edit fields on its item page.");
        }

        if (service.LayerOrTable(definition.Layer) is not { } layer)
        {
            return (null, 503, $"The service this locator is built from has no layer {definition.Layer} any more.");
        }

        return (layer, 200, null);
    }

    private async Task<(IndexGeocoder? Index, int Status, string? Why)> BuildAsync(
        Entry entry, string id, LocatorDefinition definition, string stamp)
    {
        Stopwatch watch = Stopwatch.StartNew();

        try
        {
            // D-526: the table's version before its rows, so an edit during the read leaves this build behind it.
            string? version = (await LayerAsync(definition, CancellationToken.None).ConfigureAwait(false)).Layer is { } layer
                ? await RegisteredTableVersion.OfAsync(contexts, layer, CancellationToken.None).ConfigureAwait(false)
                : null;
            (AddressIndex? index, int status, string? why) = await ReadAsync(definition, CancellationToken.None).ConfigureAwait(false);
            watch.Stop();

            lock (entry.Gate)
            {
                entry.Building = null;

                if (index is null)
                {
                    entry.Error = why;
                    return entry.Index is { } kept ? (kept, 200, null) : (null, status, why);
                }

                entry.Index = new IndexGeocoder(index);
                entry.Stamp = stamp;
                entry.TableVersion = version;
                entry.BuiltAt = time.GetUtcNow();
                entry.BuildMilliseconds = watch.ElapsedMilliseconds;
                entry.Error = null;
                Built(logger, id, index.Count, watch.ElapsedMilliseconds);
                return (entry.Index, 200, null);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            lock (entry.Gate)
            {
                entry.Building = null;
                entry.Error = "The index could not be built: " + e.Message;
                BuildFailed(logger, id, e.Message);
                return entry.Index is { } kept ? (kept, 200, null) : (null, 503, entry.Error);
            }
        }
    }

    /// <summary>Reads the layer's points through the field map and builds the index — ADR-326 §5.3.</summary>
    internal async Task<(AddressIndex? Index, int Status, string? Why)> ReadAsync(LocatorDefinition definition, CancellationToken cancellation)
    {
        (PublishedLayer? layer, int status, string? why) = await LayerAsync(definition, cancellation).ConfigureAwait(false);

        if (layer is null)
        {
            return (null, status, why);
        }

        if (layer.GeometryType is not (GeometryKind.Point or GeometryKind.MultiPoint))
        {
            return (null, 400, "A point-address locator is built from a point layer, one point per address; this layer is not one.");
        }

        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        Dictionary<string, string> actual = new(StringComparer.Ordinal);

        foreach ((string role, string field) in definition.Fields)
        {
            if (described.Fields.FirstOrDefault(f => f.Name.Equals(field, StringComparison.OrdinalIgnoreCase)) is not { Name: { } name })
            {
                return (null, 400, $"The {role} field, '{field}', is not a field of the layer any more.");
            }

            actual[role] = name;
        }

        long count = await source.CountUpToAsync(new FeatureQuery(1), settings.MaximumPoints + 1L, cancellation).ConfigureAwait(false);

        if (count > settings.MaximumPoints)
        {
            return (null, 400,
                $"The layer has more than {settings.MaximumPoints} points, the most one locator indexes "
                + "(Graticula:Locators:MaximumPoints). Nothing was indexed rather than part of it.");
        }

        string[] asked = [.. actual.Values.Distinct(StringComparer.Ordinal)];
        string? Text(Feature feature, string role) =>
            actual.TryGetValue(role, out string? name) && feature[name] is { } value
                ? Convert.ToString(value, CultureInfo.InvariantCulture)
                : null;

        List<AddressPoint> points = new((int)Math.Min(count, settings.MaximumPoints));
        int page = FeatureQuery.MaximumLimit;

        for (int offset = 0; ; offset += page)
        {
            int read = 0;

            await foreach (Feature feature in source
                .ReadAsync(new FeatureQuery(page, fields: asked, offset: offset, outSrid: 4326), cancellation).ConfigureAwait(false))
            {
                read++;
                Point? at = feature.Geometry switch
                {
                    Point { IsEmpty: false } p => p,
                    MultiPoint { IsEmpty: false } m => m.Parts[0],
                    _ => null,
                };

                if (at is null || !long.TryParse(feature.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long oid))
                {
                    continue;
                }

                points.Add(new AddressPoint(oid, at.X, at.Y)
                {
                    HouseNumber = Text(feature, "houseNumber"),
                    Street = Text(feature, "street"),
                    Neighborhood = Text(feature, "neighborhood"),
                    District = Text(feature, "district"),
                    City = Text(feature, "city"),
                    Postal = Text(feature, "postal"),
                    Unit = Text(feature, "unit"),
                    FullAddress = Text(feature, "fullAddress"),
                });
            }

            if (read < page || points.Count >= settings.MaximumPoints)
            {
                break;
            }
        }

        return (AddressIndex.Build(points), 200, null);
    }

    [LoggerMessage(EventId = 2590, Level = LogLevel.Information,
        Message = "Locator {Id}: index of {Points} points built in {Milliseconds} ms. ADR-326.")]
    private static partial void Built(ILogger logger, string id, int points, long milliseconds);

    [LoggerMessage(EventId = 2592, Level = LogLevel.Information,
        Message = "Locator {Id}: its index was let go, nobody having asked for it in {Minutes} minutes; the next request builds it again. D-525.")]
    private static partial void Evicted(ILogger logger, string id, double minutes);

    [LoggerMessage(EventId = 2591, Level = LogLevel.Warning,
        Message = "Locator {Id}: the index could not be built: {Reason} ADR-326.")]
    private static partial void BuildFailed(ILogger logger, string id, string reason);
}
