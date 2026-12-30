using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Geocoding.Locators;

/// <summary>
/// A point-address locator's index as the geocoding port — ADR-326 §5.2: the second <see cref="IGeocoder"/>, beside
/// ADR-258's Photon adapter.
/// </summary>
/// <param name="index">The index.</param>
/// <param name="defaultRadiusMeters">How far <c>reverseGeocode</c> looks when the request names no distance.</param>
public sealed class IndexGeocoder(AddressIndex index, double defaultRadiusMeters = IndexGeocoder.DefaultRadiusMeters) : IGeocoder
{
    /// <summary>How far a reverse geocode looks by default: 100 m (ADR-326 §5.9 (7), INFERRED).</summary>
    public const double DefaultRadiusMeters = 100;

    /// <summary>The farthest a reverse geocode looks: 50 km.</summary>
    public const double MaximumRadiusMeters = 50_000;

    /// <summary>The index it answers from.</summary>
    public AddressIndex Index { get; } = index ?? throw new ArgumentNullException(nameof(index));

    /// <inheritdoc/>
    public Task<IReadOnlyList<GeocodePlace>> SearchAsync(GeocodeSearch search, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Index.Search(search));
    }

    /// <inheritdoc/>
    public Task<GeocodePlace?> ReverseAsync(
        double longitude, double latitude, double? radiusMeters, string? language, IReadOnlySet<GeocodePlaceKind>? kinds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        double radius = Math.Min(MaximumRadiusMeters, radiusMeters ?? defaultRadiusMeters);
        return Task.FromResult(Index.Reverse(longitude, latitude, radius, kinds));
    }
}
