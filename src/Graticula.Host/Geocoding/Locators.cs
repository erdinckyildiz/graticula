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
/// <param name="Points">Its address points, or null for a locator of streets alone.</param>
/// <param name="Streets">Its street lines with house numbers along them (ADR-380), or null for a locator of points alone.</param>
internal sealed record LocatorDefinition(LocatorSource? Points, LocatorSource? Streets)
{
    /// <summary>The layers it is built from, the points first.</summary>
    public IEnumerable<LocatorSource> Sources => new[] { Points, Streets }.OfType<LocatorSource>();

    /// <summary>The roles a field of address points may be mapped to, in the order Studio lists them.</summary>
    public static IReadOnlyList<string> PointRoles { get; } =
        ["houseNumber", "street", "neighborhood", "district", "city", "postal", "unit", "fullAddress"];

    /// <summary>The roles a field of street lines may be mapped to (ADR-380 §5.1). A side's own field stands before the one for both sides.</summary>
    public static IReadOnlyList<string> StreetRoles { get; } =
    [
        "street", "fromLeft", "toLeft", "fromRight", "toRight", "parityLeft", "parityRight", "neighborhood", "neighborhoodRight", "district", "districtRight",
        "city", "cityRight", "postal", "postalRight",
    ];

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
            LocatorDefinition read = new(SourceIn(root), SourceIn(root?["streets"]));

            if (read.Points is null && read.Streets is null)
            {
                why = "The locator's definition is not one this server wrote: it names no source layer or no fields.";
                return null;
            }

            return read;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            why = "The locator's definition could not be read: " + e.Message;
            return null;
        }
    }

    private static LocatorSource? SourceIn(JsonNode? of)
    {
        string? service = of?["source"]?["service"]?.GetValue<string>();
        int? layer = of?["source"]?["layer"]?.GetValue<int>();

        if (service is null || layer is null || of?["fields"] is not JsonObject fields)
        {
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

        return new LocatorSource(of?["source"]?["folder"]?.GetValue<string>(), service, layer.Value, map);
    }

    /// <summary>The definition as its item keeps it: the points where they have been since the first version, the streets beside them.</summary>
    /// <returns>UTF-8 JSON.</returns>
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = Streets is null ? 1 : 2,
        source = Points is null ? null : new { folder = Points.Folder, service = Points.Service, layer = Points.Layer },
        fields = Points?.Fields,
        streets = Streets is null ? null : new { source = new { folder = Streets.Folder, service = Streets.Service, layer = Streets.Layer }, fields = Streets.Fields },
    });

    /// <summary>Why a field map cannot make address points, or null when it can (ADR-326 §5.1).</summary>
    /// <param name="fields">The map.</param>
    /// <returns>The sentence, or null.</returns>
    public static string? RefusalOfPoints(IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        if (Unknown(fields, PointRoles) is { } unknown)
        {
            return unknown;
        }

        if (!fields.ContainsKey("street") && !fields.ContainsKey("fullAddress"))
        {
            return "Map the street field, or the full-address field: a locator finds an address point by its street.";
        }

        if (!fields.ContainsKey("houseNumber") && !fields.ContainsKey("fullAddress"))
        {
            return "Map the house-number field, or the full-address field: an address point is found by its number. For streets without points, give a layer of street lines.";
        }

        return null;
    }

    /// <summary>Why a field map cannot make streets, or null when it can (ADR-380 §5.1).</summary>
    /// <param name="fields">The map.</param>
    /// <returns>The sentence, or null.</returns>
    public static string? RefusalOfStreets(IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        if (Unknown(fields, StreetRoles) is { } unknown)
        {
            return unknown;
        }

        if (!fields.ContainsKey("street"))
        {
            return "Map the street name field of the street lines.";
        }

        foreach ((string from, string to, string side) in new[] { ("fromLeft", "toLeft", "left"), ("fromRight", "toRight", "right") })
        {
            if (fields.ContainsKey(from) != fields.ContainsKey(to))
            {
                return $"Map both ends of the {side} side's house numbers, or neither.";
            }
        }

        if (fields.ContainsKey("fromLeft") && !fields.ContainsKey("fromRight") && fields.Keys.FirstOrDefault(k => k.EndsWith("Right", StringComparison.Ordinal)) is { } right)
        {
            return $"'{right}' is of the right side alone, and the street lines have one range for both. Map the right side's house numbers too, or leave it out.";
        }

        // One range may stand for both sides, and then it is the left one: the right alone would say that the left has none.
        return fields.ContainsKey("fromRight") && !fields.ContainsKey("fromLeft")
            ? "Map the left side's house numbers too. When the street lines have one range for both sides, map it as the left side's." : null;
    }

    private static string? Unknown(IReadOnlyDictionary<string, string> fields, IReadOnlyList<string> roles) =>
        fields.Keys.FirstOrDefault(role => !roles.Contains(role)) is { } unknown
            ? $"'{unknown}' is not a role a field of this layer can have. The roles are {string.Join(", ", roles)}." : null;
}

/// <summary>A layer a locator is built from, and what its fields hold.</summary>
/// <param name="Folder">The source service's folder, or null for the root.</param>
/// <param name="Service">The source service's name.</param>
/// <param name="Layer">The source layer's index in it.</param>
/// <param name="Fields">Each role to the layer field that fills it.</param>
internal sealed record LocatorSource(string? Folder, string Service, int Layer, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>The service with its folder, as people write it.</summary>
    public string QualifiedName => string.IsNullOrEmpty(Folder) ? Service : $"{Folder}/{Service}";
}

/// <summary>The settings point-address locators run under — ADR-326 §5.3, §5.6.</summary>
/// <param name="MaximumPoints">The most points one locator indexes, and the most street lines; a layer with more is refused.</param>
/// <param name="RegisteredMaxAge">How old a registered layer's index may be before a request rebuilds it.</param>
/// <param name="MaxBatchSize">The most records one <c>geocodeAddresses</c> request geocodes.</param>
/// <param name="Idle">How long an index nobody has asked is kept on a node before it is let go (D-525).</param>
/// <param name="Persist">Whether a built index is also written to this node's disk and read back after a restart (D-525).</param>
/// <param name="IndexDirectory">Where; null until the host names it, under its StatePath.</param>
internal sealed record LocatorSettings(
    int MaximumPoints, TimeSpan RegisteredMaxAge, int MaxBatchSize, TimeSpan Idle = default, bool Persist = true, string? IndexDirectory = null)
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
            TimeSpan.FromMinutes(Whole("IdleMinutes", (int)Default.Idle.TotalMinutes, 1, 30 * 24 * 60)),
            Switch("PersistIndexes", Default.Persist));

        bool Switch(string key, bool fallback) =>
            configuration[$"{Section}:{key}"] is not { Length: > 0 } raw ? fallback
            : bool.TryParse(raw, out bool value) ? value
            : throw new InvalidOperationException($"{Section}:{key} is '{raw}'; it must be true or false.");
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
/// <param name="Segments">How many street lines with a name.</param>
/// <param name="Intersections">How many places where two streets meet.</param>
/// <param name="Rebuilding">Whether a rebuild is running behind the index that answers.</param>
internal sealed record LocatorIndexState(
    string State, int Points, int Streets, int Localities, int Words, DateTimeOffset? BuiltAt, long BuildMilliseconds,
    string? Error, bool Rebuilding, int Segments = 0, int Intersections = 0);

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

        public bool FromDisk { get; set; }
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

        (IReadOnlyList<PublishedLayer>? layers, int status, string? why) = await LayersAsync(definition, cancellation).ConfigureAwait(false);

        if (layers is null)
        {
            return (null, status, why);
        }

        string stamp = StampOf(layers, document);
        bool registered = layers.Any(l => !l.Definition.IsHosted);
        Entry entry = Track(document.Id);
        Task<(IndexGeocoder? Index, int Status, string? Why)> building;

        // D-526: a registered table's own version, where its source can say; null for a hosted layer or one that cannot.
        string? version = await VersionOfAsync(layers, cancellation).ConfigureAwait(false);

        lock (entry.Gate)
        {
            bool stale = entry.Index is null || entry.Stamp != stamp || (registered && RegisteredStale(entry, version));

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
                index is null ? null : entry.BuiltAt, entry.BuildMilliseconds, entry.Error, index is not null && entry.Building is not null,
                index?.SegmentCount ?? 0, index?.IntersectionCount ?? 0);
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
                    Discard(other);
                }
            }

            SweepFiles(now, idle);
        }

        return entry;
    }

    // ------------------------------------------------------------------ the index on this node's disk (D-525)

    /// <summary>What a kept index's file is called: the locator's id, which is a document id of hex digits.</summary>
    private string? FileOf(string id) =>
        settings.Persist && settings.IndexDirectory is { } directory && id.Length > 0 && id.All(char.IsAsciiLetterOrDigit)
            ? System.IO.Path.Combine(directory, id + ".index")
            : null;

    /// <summary>Removes a locator's kept index — let go, or the locator deleted.</summary>
    private void Discard(string id)
    {
        if (FileOf(id) is { } file)
        {
            try
            {
                System.IO.File.Delete(file);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                // Read by a load at this moment, or not this server's to remove: the next sweep looks again.
            }
        }
    }

    /// <summary>
    /// Removes kept indexes nobody has read or written for longer than the idle limit and that no entry holds: a locator
    /// deleted while the server was down, or one never asked for since it started.
    /// </summary>
    private void SweepFiles(DateTimeOffset now, TimeSpan idle)
    {
        if (!settings.Persist || settings.IndexDirectory is not { } directory || !System.IO.Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (string file in System.IO.Directory.EnumerateFiles(directory, "*.index"))
            {
                string id = System.IO.Path.GetFileNameWithoutExtension(file);

                if (!_entries.ContainsKey(id) && now.UtcDateTime - System.IO.File.GetLastWriteTimeUtc(file) > idle)
                {
                    Discard(id);
                }
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            // The directory is the node's; a sweep that cannot list it tries again a minute later.
        }
    }

    /// <summary>
    /// The index this node kept before it last stopped, when it is still the layer's: the same stamp, and for a registered
    /// table the same version — or, where its source has none, younger than the age limit (D-525). Null otherwise.
    /// </summary>
    internal (AddressIndex Index, DateTimeOffset BuiltAt, long Milliseconds)? Kept(string id, string stamp, string? version)
    {
        if (FileOf(id) is not { } file || !System.IO.File.Exists(file))
        {
            return null;
        }

        try
        {
            using System.IO.FileStream stream = new(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read, 1 << 16);
            using System.IO.BinaryReader header = new(stream, System.Text.Encoding.UTF8, leaveOpen: true);

            if (header.ReadString() != KeptHeader)
            {
                return null;
            }

            string keptStamp = header.ReadString();
            string keptVersion = header.ReadString();
            DateTimeOffset builtAt = new(header.ReadInt64(), TimeSpan.Zero);
            long milliseconds = header.ReadInt64();
            bool registered = keptStamp.StartsWith("registered|", StringComparison.Ordinal);

            if (!string.Equals(keptStamp, stamp, StringComparison.Ordinal)
                || (registered && (version is not null
                    ? !string.Equals(version, keptVersion, StringComparison.Ordinal)
                    : time.GetUtcNow() - builtAt > settings.RegisteredMaxAge)))
            {
                return null;
            }

            if (AddressIndex.Read(new System.IO.BufferedStream(stream, 1 << 20)) is not { } index)
            {
                return null;
            }

            stream.Close();
            System.IO.File.SetLastWriteTimeUtc(file, time.GetUtcNow().UtcDateTime);
            return (index, builtAt, milliseconds);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Writes a built index beside the others, whole or not at all: a file of its own, renamed into place.</summary>
    internal void Keep(string id, AddressIndex index, string stamp, string? version, DateTimeOffset builtAt, long milliseconds)
    {
        if (FileOf(id) is not { } file)
        {
            return;
        }

        string writing = file + "." + Guid.NewGuid().ToString("N") + ".writing";

        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);

            using (System.IO.FileStream stream = new(writing, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None, 1 << 20))
            {
                using (System.IO.BinaryWriter header = new(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    header.Write(KeptHeader);
                    header.Write(stamp);
                    header.Write(version ?? string.Empty);
                    header.Write(builtAt.UtcTicks);
                    header.Write(milliseconds);
                }

                index.Write(stream);
            }

            System.IO.File.Move(writing, file, overwrite: true);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            KeepFailed(logger, id, e.Message);

            try
            {
                System.IO.File.Delete(writing);
            }
            catch (Exception again) when (again is System.IO.IOException or UnauthorizedAccessException)
            {
                // Nothing more to do: a stray .writing file is no index anything reads.
            }
        }
    }

    /// <summary>The kept file's own first words, before the index's.</summary>
    private const string KeptHeader = "graticula-locator-kept/1";

    /// <summary>Whether the index a request reads was read from this node's disk rather than built — for the tests.</summary>
    internal bool LoadedFromDisk(string id) => _entries.TryGetValue(id, out Entry? e) && e.FromDisk;

    /// <summary>How many locators have an index entry on this node — for the tests.</summary>
    internal int Held => _entries.Count;

    /// <summary>Marks a locator asked, as a request does before it reads the index (and sweeps as it does).</summary>
    /// <param name="id">The locator's id.</param>
    internal void Asked(string id) => Track(id);

    /// <summary>Forgets a locator's index — when its item is gone.</summary>
    /// <param name="id">The locator's id.</param>
    public void Forget(string id)
    {
        _entries.TryRemove(id, out _);
        Discard(id);
    }

    /// <summary>The stamp an index is built against: what changes when the layers' rows or the definition change.</summary>
    internal static string StampOf(IReadOnlyList<PublishedLayer> layers, Document document) =>
        (layers.Any(l => !l.Definition.IsHosted) ? "registered|" : string.Empty)
        + string.Concat(layers.Where(l => l.Definition.IsHosted).Select(l => FormattableString.Invariant($"{l.DataChangedAt?.UtcTicks}|{l.SchemaChangedAt?.UtcTicks}|")))
        + FormattableString.Invariant($"{document.Modified.UtcTicks}");

    /// <summary>The versions of the registered tables among the layers; null when there is none, or when one of them has none to give.</summary>
    private async Task<string?> VersionOfAsync(IReadOnlyList<PublishedLayer> layers, CancellationToken cancellation)
    {
        List<string> all = [];

        foreach (PublishedLayer layer in layers.Where(l => !l.Definition.IsHosted))
        {
            if (await RegisteredTableVersion.OfAsync(contexts, layer, cancellation).ConfigureAwait(false) is not { } version)
            {
                return null;
            }

            all.Add(version);
        }

        return all.Count == 0 ? null : string.Join('|', all);
    }

    /// <summary>The layers of the definition, the points first, or a status and the sentence saying why one cannot be read.</summary>
    internal async Task<(IReadOnlyList<PublishedLayer>? Layers, int Status, string? Why)> LayersAsync(LocatorDefinition definition, CancellationToken cancellation)
    {
        List<PublishedLayer> all = [];

        foreach (LocatorSource source in definition.Sources)
        {
            (PublishedLayer? layer, int status, string? why) = await LayerAsync(source, cancellation).ConfigureAwait(false);

            if (layer is null)
            {
                return (null, status, why);
            }

            all.Add(layer);
        }

        return (all, 200, null);
    }

    /// <summary>A source's layer, or a status and the sentence saying why it cannot be read.</summary>
    internal async Task<(PublishedLayer? Layer, int Status, string? Why)> LayerAsync(
        LocatorSource source, CancellationToken cancellation)
    {
        CatalogAnswer answer = await catalog.FindServiceAsync(source.Folder, source.Service, cancellation).ConfigureAwait(false);

        if (answer.Service is not { } service)
        {
            return answer.Blind
                ? (null, 503, "The platform store cannot be reached, so the layer this locator is built from cannot be read. Try again shortly.")
                : (null, 503, "A layer this locator is built from is no longer published. Its owner can choose another layer with Edit fields on its item page.");
        }

        if (service.LayerOrTable(source.Layer) is not { } layer)
        {
            return (null, 503, $"'{source.QualifiedName}', which this locator is built from, has no layer {source.Layer} any more.");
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
            string? version = (await LayersAsync(definition, CancellationToken.None).ConfigureAwait(false)).Layers is { } layers
                ? await VersionOfAsync(layers, CancellationToken.None).ConfigureAwait(false)
                : null;

            // D-525: the first index after a start, or after one was let go, is read from this node's disk when what was
            // kept is still the layer's — its stamp, and a registered table's version.
            bool empty;

            lock (entry.Gate)
            {
                empty = entry.Index is null;
            }

            if (empty && Kept(id, stamp, version) is { } onDisk)
            {
                watch.Stop();

                lock (entry.Gate)
                {
                    entry.Building = null;
                    entry.Index = new IndexGeocoder(onDisk.Index);
                    entry.Stamp = stamp;
                    entry.TableVersion = version;
                    entry.BuiltAt = onDisk.BuiltAt;
                    entry.BuildMilliseconds = onDisk.Milliseconds;
                    entry.Error = null;
                    entry.FromDisk = true;
                    ReadFromDisk(logger, id, onDisk.Index.Count, onDisk.Index.SegmentCount, watch.ElapsedMilliseconds);
                    return (entry.Index, 200, null);
                }
            }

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
                entry.FromDisk = false;
                Built(logger, id, index.Count, index.SegmentCount, watch.ElapsedMilliseconds);
            }

            // Kept for the next start (D-525); the request this build answers does not wait for the write.
            DateTimeOffset builtAt = entry.BuiltAt;
            _ = Task.Run(() => Keep(id, index, stamp, version, builtAt, watch.ElapsedMilliseconds), CancellationToken.None);
            return (entry.Index, 200, null);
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

    /// <summary>Reads the layers through their field maps and builds the index — ADR-326 §5.3, ADR-380 §5.2.</summary>
    internal async Task<(AddressIndex? Index, int Status, string? Why)> ReadAsync(LocatorDefinition definition, CancellationToken cancellation)
    {
        List<AddressPoint> points = [];
        List<StreetSegment> segments = [];

        if (definition.Points is { } at
            && await RowsAsync(at, lines: false, (oid, shape, text) =>
                {
                    Point? place = shape switch
                    {
                        Point { IsEmpty: false } p => p,
                        MultiPoint { IsEmpty: false } m => m.Parts[0],
                        _ => null,
                    };

                    if (place is not null)
                    {
                        points.Add(new AddressPoint(oid, place.X, place.Y)
                        {
                            HouseNumber = text("houseNumber"),
                            Street = text("street"),
                            Neighborhood = text("neighborhood"),
                            District = text("district"),
                            City = text("city"),
                            Postal = text("postal"),
                            Unit = text("unit"),
                            FullAddress = text("fullAddress"),
                        });
                    }
                }, cancellation).ConfigureAwait(false) is { } refused)
        {
            return (null, refused.Status, refused.Why);
        }

        if (definition.Streets is { } along
            && await RowsAsync(along, lines: true, (oid, shape, text) =>
                {
                    bool sided = along.Fields.Keys.Any(k => k.EndsWith("Right", StringComparison.Ordinal));
                    segments.Add(new StreetSegment(oid, text("street"), LineOf(shape), Side("Left"), sided ? Side("Right") : null));

                    // A locality that has no field of its own for the right side is that of both.
                    AddressSide Side(string which)
                    {
                        string? Local(string role) => which == "Right" && along.Fields.ContainsKey(role + "Right") ? text(role + "Right") : text(role);
                        return new AddressSide(text("from" + which), text("to" + which))
                        {
                            Parity = ParityOf(text("parity" + which)),
                            Neighborhood = Local("neighborhood"),
                            District = Local("district"),
                            City = Local("city"),
                            Postal = Local("postal"),
                        };
                    }
                }, cancellation).ConfigureAwait(false) is { } off)
        {
            return (null, off.Status, off.Why);
        }

        return (AddressIndex.Build(points, segments), 200, null);
    }

    /// <summary>The words a street layer says a side's numbers with; anything else leaves the ends of the range to say it.</summary>
    internal static AddressParity ParityOf(string? said) => said?.Trim().ToUpperInvariant() switch
    {
        "O" or "ODD" => AddressParity.Odd,
        "E" or "EVEN" => AddressParity.Even,
        "B" or "BOTH" or "M" or "MIXED" => AddressParity.Both,
        "Z" or "ZERO" or "N" or "NONE" => AddressParity.None,
        _ => AddressParity.Unknown,
    };

    /// <summary>A street line's places in their order; the parts of one with several follow each other, as its numbers do.</summary>
    private static List<(double X, double Y)> LineOf(Geometry? shape)
    {
        List<(double X, double Y)> all = [];

        foreach (LineString part in shape switch
        {
            LineString one => [one],
            MultiLineString several => several.Parts,
            _ => (IEnumerable<LineString>)[],
        })
        {
            for (int i = 0; i < part.Coordinates.Count; i++)
            {
                all.Add((part.Coordinates.X(i), part.Coordinates.Y(i)));
            }
        }

        return all;
    }

    /// <summary>Every row of a source with its values by their roles; the refusal when the layer cannot be this source.</summary>
    private async Task<(int Status, string Why)?> RowsAsync(
        LocatorSource source, bool lines, Action<long, Geometry?, Func<string, string?>> row, CancellationToken cancellation)
    {
        (PublishedLayer? layer, int status, string? why) = await LayerAsync(source, cancellation).ConfigureAwait(false);

        if (layer is null)
        {
            return (status, why!);
        }

        if (NotOfItsKind(layer, lines) is { } wrong)
        {
            return (400, wrong);
        }

        (IFeatureSource features, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        Dictionary<string, string> actual = new(StringComparer.Ordinal);

        foreach ((string role, string field) in source.Fields)
        {
            if (described.Fields.FirstOrDefault(f => f.Name.Equals(field, StringComparison.OrdinalIgnoreCase)) is not { Name: { } name })
            {
                return (400, $"The {role} field, '{field}', is not a field of '{layer.Definition.Name}' any more.");
            }

            actual[role] = name;
        }

        long count = await features.CountUpToAsync(new FeatureQuery(1), settings.MaximumPoints + 1L, cancellation).ConfigureAwait(false);

        if (count > settings.MaximumPoints)
        {
            return (400,
                $"'{layer.Definition.Name}' has more than {settings.MaximumPoints} {(lines ? "street lines" : "points")}, the most one locator indexes "
                + "(Graticula:Locators:MaximumPoints). Nothing was indexed rather than part of it.");
        }

        string[] asked = [.. actual.Values.Distinct(StringComparer.Ordinal)];
        int page = FeatureQuery.MaximumLimit;
        long all = 0;

        for (int offset = 0; ; offset += page)
        {
            int read = 0;

            await foreach (Feature feature in features
                .ReadAsync(new FeatureQuery(page, fields: asked, offset: offset, outSrid: 4326), cancellation).ConfigureAwait(false))
            {
                read++;

                if (long.TryParse(feature.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long oid))
                {
                    row(oid, feature.Geometry, role => actual.TryGetValue(role, out string? name) && feature[name] is { } value
                        ? Convert.ToString(value, CultureInfo.InvariantCulture) : null);
                }
            }

            all += read;

            if (read < page || all >= settings.MaximumPoints)
            {
                return null;
            }
        }
    }

    /// <summary>Why a layer cannot hold address points, or street lines; null when it can.</summary>
    internal static string? NotOfItsKind(PublishedLayer layer, bool lines) =>
        lines
            ? layer.GeometryType is GeometryKind.LineString or GeometryKind.MultiLineString ? null
                : $"'{layer.Definition.Name}' is not a line layer. The streets of a locator are lines, one for each piece of a street."
            : layer.GeometryType is GeometryKind.Point or GeometryKind.MultiPoint ? null
                : $"'{layer.Definition.Name}' is not a point layer. Address points are one point for each address.";

    [LoggerMessage(EventId = 2590, Level = LogLevel.Information,
        Message = "Locator {Id}: index of {Points} points and {Segments} street lines built in {Milliseconds} ms. ADR-326.")]
    private static partial void Built(ILogger logger, string id, int points, int segments, long milliseconds);

    [LoggerMessage(EventId = 2592, Level = LogLevel.Information,
        Message = "Locator {Id}: its index was let go, nobody having asked for it in {Minutes} minutes; the next request builds it again. D-525.")]
    private static partial void Evicted(ILogger logger, string id, double minutes);

    [LoggerMessage(EventId = 2593, Level = LogLevel.Information,
        Message = "Locator {Id}: index of {Points} points and {Segments} street lines read from this node's disk in {Milliseconds} ms, its layer unchanged since it was built. D-525.")]
    private static partial void ReadFromDisk(ILogger logger, string id, int points, int segments, long milliseconds);

    [LoggerMessage(EventId = 2594, Level = LogLevel.Warning,
        Message = "Locator {Id}: the index could not be kept on this node's disk: {Reason} The next start builds it again. D-525.")]
    private static partial void KeepFailed(ILogger logger, string id, string reason);

    [LoggerMessage(EventId = 2591, Level = LogLevel.Warning,
        Message = "Locator {Id}: the index could not be built: {Reason} ADR-326.")]
    private static partial void BuildFailed(ILogger logger, string id, string reason);
}
