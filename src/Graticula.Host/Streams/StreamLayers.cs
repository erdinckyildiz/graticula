using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Streams;

/// <summary>
/// The layers a stream's rules name, as its owner may use them — ADR-381 §5.7. A rule acts for the stream's owner whoever sent the
/// observation and whoever wrote the rule, so nobody reads or writes through a stream what its owner could not.
/// </summary>
internal sealed class StreamLayers(TimeProvider clock) : IDisposable
{
    /// <summary>The most polygons one layer may have to be looked in.</summary>
    public const int MostPolygons = 20_000;

    /// <summary>How long a layer's polygons are used before they are read again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);

    /// <summary>The most layers held on a node; the one read longest ago goes first.</summary>
    private const int MostHeld = 64;

    private readonly ConcurrentDictionary<(Guid Owner, string Service, int Layer, int Wkid), Read> _held = new();
    private readonly SemaphoreSlim _reading = new(4, 4);

    /// <inheritdoc/>
    public void Dispose() => _reading.Dispose();

    /// <summary>A layer's polygons, or why they could not be read.</summary>
    internal sealed record Read(DateTimeOffset At, IReadOnlyList<(StreamPlace Place, Geometry Shape)> Polygons, string? Problem);

    /// <summary>The stream's owner with the rights they have now, or null when the account is gone or disabled.</summary>
    public static async Task<RequestPrincipal?> OwnerAsync(IServiceProvider services, Document stream, CancellationToken cancellation) =>
        await services.GetRequiredService<IIdentityStore>().FindForLoginAsync(stream.OwnerName, cancellation).ConfigureAwait(false) is { } found && !found.Principal.IsDisabled
            ? await services.GetRequiredService<Authentication>().ForAsync(found.Principal, cancellation).ConfigureAwait(false) : null;

    /// <summary>A layer by its service and index, or why this person may not use it.</summary>
    /// <param name="services">The services.</param>
    /// <param name="who">Whose rights it is asked with.</param>
    /// <param name="named">The layer.</param>
    /// <param name="edit">Whether it is to be written to.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The layer, or the refusal.</returns>
    public static async Task<(PublishedLayer? Layer, string? Refusal)> FindAsync(
        IServiceProvider services, RequestPrincipal who, StreamLatest named, bool edit, CancellationToken cancellation)
    {
        string[] parts = (named.Service ?? string.Empty).Trim('/').Split('/', 2);
        (string? folder, string name) = parts.Length == 2 ? (parts[0], parts[1]) : (null, parts[0]);
        PublishedLayer? layer = name.Length == 0 ? null
            : (await services.GetRequiredService<CatalogFallback>().FindServiceAsync(folder, name, cancellation).ConfigureAwait(false))
                .Service?.Layers.FirstOrDefault(l => l.LayerIndex == named.Layer);

        if (layer is null || !LayerAccess.Evaluate(layer.Sharing, layer.Owner, who.Principal, who.Authorization, layer.SharedWith).IsAllowed())
        {
            return (null, $"The stream's owner sees no layer {named.Layer} in a service '{named.Service}'.");
        }

        if (!edit)
        {
            return (layer, null);
        }

        return !layer.Definition.IsHosted || !layer.Definition.HasIntegerIdentity
            ? (null, $"'{named.Service}' layer {named.Layer} is not a hosted layer with an object id, which a stream's rows are kept in.")
            : LayerAccess.MayEdit(layer.Owner, layer.Sharing, layer.SharedWith, who.Principal, who.Authorization) == LayerAccess.EditRight.None
                ? (null, $"The stream's owner may not edit '{named.Service}' layer {named.Layer}.")
                : (layer, null);
    }

    /// <summary>The polygons of the layers a stream's rules look in, read now or in the last minute.</summary>
    /// <param name="services">The services.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="definition">Its definition, in whose reference the polygons are read.</param>
    /// <param name="layers">The layers.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The polygons, and what is wrong with the layers that could not be read.</returns>
    public async Task<(IStreamPlaces Places, IReadOnlyList<string> Problems)> PlacesAsync(
        IServiceProvider services, Document stream, StreamDefinition definition, IEnumerable<StreamLatest> layers, CancellationToken cancellation)
    {
        Dictionary<(string, int), Read> read = [];
        List<string> problems = [];

        foreach (StreamLatest layer in layers.Distinct())
        {
            (Guid, string, int, int) key = (stream.Owner, layer.Service, layer.Layer, definition.Wkid);

            if (!_held.TryGetValue(key, out Read? held) || clock.GetUtcNow() - held.At > Fresh)
            {
                await _reading.WaitAsync(cancellation).ConfigureAwait(false);

                try
                {
                    // Another batch may have read it while this one waited.
                    if (!_held.TryGetValue(key, out held) || clock.GetUtcNow() - held.At > Fresh)
                    {
                        _held[key] = held = await ReadAsync(services, stream, definition.Wkid, layer, cancellation).ConfigureAwait(false);

                        foreach (var old in _held.OrderByDescending(h => h.Value.At).Skip(MostHeld).ToList())
                        {
                            _held.TryRemove(old.Key, out _);
                        }
                    }
                }
                finally
                {
                    _reading.Release();
                }
            }

            read[(layer.Service, layer.Layer)] = held;

            if (held.Problem is { } problem)
            {
                problems.Add(problem);
            }
        }

        return (new Held(read), problems);
    }

    private async Task<Read> ReadAsync(IServiceProvider services, Document stream, int wkid, StreamLatest named, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();

        try
        {
            if (await OwnerAsync(services, stream, cancellation).ConfigureAwait(false) is not { } owner)
            {
                return new Read(now, [], "The stream's owner is disabled or gone, so no layer is read for it.");
            }

            (PublishedLayer? layer, string? refused) = await FindAsync(services, owner, named, edit: false, cancellation).ConfigureAwait(false);

            if (layer is null)
            {
                return new Read(now, [], refused);
            }

            if (NotPolygons(layer, named) is { } wrong)
            {
                return new Read(now, [], wrong);
            }

            (IFeatureSource source, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
            string[] fields = [.. described.Fields.Select(f => f.Name)];
            List<(StreamPlace, Geometry)> polygons = [];

            await foreach (Feature row in source.ReadAsync(
                new FeatureQuery(MostPolygons + 1, fields: fields, outSrid: wkid, filterSrid: wkid), cancellation).ConfigureAwait(false))
            {
                if (row.Geometry is not { IsEmpty: false } shape)
                {
                    continue;
                }

                if (polygons.Count == MostPolygons)
                {
                    return new Read(now, [], $"'{named.Service}' layer {named.Layer} has more than {MostPolygons:N0} polygons; a stream looks in a layer of fewer.");
                }

                Dictionary<string, object?> values = new(StringComparer.OrdinalIgnoreCase);

                foreach (string field in fields)
                {
                    values[field] = row[field] switch
                    {
                        DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)),
                        short or int => Convert.ToInt64(row[field], System.Globalization.CultureInfo.InvariantCulture),
                        float or decimal => Convert.ToDouble(row[field], System.Globalization.CultureInfo.InvariantCulture),
                        var other => other,
                    };
                }

                polygons.Add((new StreamPlace(row.Id, values), shape));
            }

            return new Read(now, polygons, null);
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            return new Read(now, [], $"'{named.Service}' layer {named.Layer} could not be read: {failed.Message}");
        }
    }

    /// <summary>Why a layer cannot be looked in, or null when it holds polygons.</summary>
    public static string? NotPolygons(PublishedLayer layer, StreamLatest named) =>
        layer.GeometryType is GeometryKind.Polygon or GeometryKind.MultiPolygon ? null : $"'{named.Service}' layer {named.Layer} does not hold polygons.";

    private sealed class Held(Dictionary<(string, int), Read> read) : IStreamPlaces
    {
        public IReadOnlyList<StreamPlace>? At(StreamLatest layer, Geometry geometry)
        {
            if (!read.TryGetValue((layer.Service, layer.Layer), out Read? held) || held.Problem is not null)
            {
                return null;
            }

            Envelope box = geometry.Envelope;
            List<StreamPlace> found = [];

            foreach ((StreamPlace place, Geometry shape) in held.Polygons)
            {
                Envelope area = shape.Envelope;

                if (area.MinX <= box.MaxX && area.MaxX >= box.MinX && area.MinY <= box.MaxY && area.MaxY >= box.MinY && GeometryPredicates.Intersects(geometry, shape))
                {
                    found.Add(place);
                }
            }

            return found;
        }

        public StreamPlace? Of(StreamLatest layer, string id) =>
            read.TryGetValue((layer.Service, layer.Layer), out Read? held) ? held.Polygons.FirstOrDefault(p => p.Place.Id == id).Place : null;
    }
}
