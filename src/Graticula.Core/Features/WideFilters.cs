using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;

namespace Graticula.Features;

/// <summary>
/// A filter box larger than the layer's projection can hold — 2026-12-28.
/// </summary>
/// <remarks>
/// A map opened on the whole world asks a layer for everything in it. For a layer in a state plane or a UTM zone that box
/// was moved into the layer's reference by its four corners, which lie on the far side of the earth from the projection's
/// middle: the corners came back as a sliver of nowhere, no feature was in it, and the map stayed empty although the layer
/// was in the middle of what was asked. So a box that spans more than <see cref="WideDegrees"/> is not moved as it is.
/// PostGIS moves the features to the box instead, and the engines that cannot are given the part of the box the layer is in.
/// </remarks>
public static class WideFilters
{
    /// <summary>How many degrees a box may span and still be moved into a projection by its outline.</summary>
    private const double WideDegrees = 20;

    /// <summary>What one degree of longitude is in Web Mercator.</summary>
    private const double MercatorDegree = 20037508.342789244 / 180;

    private const int StepsPerSide = 32;

    private static readonly TimeSpan Remembered = TimeSpan.FromMinutes(1);

    private static readonly ConditionalWeakTable<IFeatureSummaries, Known> Extents = [];

    private sealed class Known(int srid, Envelope? extent, long at)
    {
        public int Srid { get; } = srid;

        public Envelope? Extent { get; } = extent;

        public long At { get; } = at;
    }

    /// <summary>Whether a filter is too large to be moved into the layer's reference.</summary>
    /// <param name="box">The filter's box.</param>
    /// <param name="from">Its reference.</param>
    /// <param name="layerSrid">The layer's.</param>
    /// <returns>True for one in degrees or Web Mercator that spans too much, on a layer in neither.</returns>
    public static bool IsWide(Envelope box, int from, int layerSrid)
    {
        bool degrees = AxisOrder.IsGeographic(from);

        if (from == layerSrid || box.IsEmpty || (!degrees && !EngineRelations.IsWebMercator(from))
            || AxisOrder.IsGeographic(layerSrid) || EngineRelations.IsWebMercator(layerSrid))
        {
            return false;
        }

        double most = degrees ? WideDegrees : WideDegrees * MercatorDegree;
        return box.Width > most || box.Height > most;
    }

    /// <summary>
    /// A wide box cut to where the layer is, in the reference it came in; any other filter as it came. For a provider that
    /// moves the filter to the layer and not the features to the filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="from">Its reference.</param>
    /// <param name="layerSrid">The layer's.</param>
    /// <param name="layer">The layer, asked where it is; the answer is remembered for a minute.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The filter to move.</returns>
    public static async Task<Geometry> WithinAsync(
        Geometry filter, int from, int layerSrid, IFeatureSummaries layer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(layer);
        Envelope box = filter.Envelope;

        if (!IsWide(box, from, layerSrid) || !IsBox(filter, box))
        {
            return filter;
        }

        if (!Extents.TryGetValue(layer, out Known? known) || known.Srid != from || Environment.TickCount64 - known.At > Remembered.TotalMilliseconds)
        {
            (Envelope? found, _) = await layer.ExtentAsync(new FeatureQuery(1, outSrid: from), cancellationToken).ConfigureAwait(false);
            known = new Known(from, found, Environment.TickCount64);
            Extents.AddOrUpdate(layer, known);
        }

        if (known.Extent is not { IsEmpty: false } extent)
        {
            return filter;
        }

        // A little more than the layer's own box, so that what lies on its edge is in it after the move.
        double unit = AxisOrder.IsGeographic(from) ? 1 : MercatorDegree;
        double more = (0.01 * unit) + (0.001 * Math.Max(extent.Width, extent.Height));
        double left = Math.Max(box.MinX, extent.MinX - more), right = Math.Min(box.MaxX, extent.MaxX + more);
        double bottom = Math.Max(box.MinY, extent.MinY - more), top = Math.Min(box.MaxY, extent.MaxY + more);

        // Nothing in common: a box beside the layer, which is in the projection and holds none of it.
        return left >= right || bottom >= top
            ? Outline(extent.MinX - (3 * more), extent.MinY - (3 * more), extent.MinX - (2 * more), extent.MinY - (2 * more))
            : Outline(left, bottom, right, top);
    }

    private static bool IsBox(Geometry filter, Envelope box)
    {
        if (filter is not Polygon { Holes.Count: 0 } polygon)
        {
            return false;
        }

        XySequence shell = polygon.Shell.Coordinates;

        for (int i = 0; i < shell.Count; i++)
        {
            if ((shell.X(i) != box.MinX && shell.X(i) != box.MaxX) || (shell.Y(i) != box.MinY && shell.Y(i) != box.MaxY))
            {
                return false;
            }
        }

        return shell.Count == 5;
    }

    /// <summary>A box with enough corners that its sides bend with the projection.</summary>
    private static Polygon Outline(double left, double bottom, double right, double top)
    {
        List<double> all = [];

        void Side(double x0, double y0, double x1, double y1)
        {
            for (int i = 0; i < StepsPerSide; i++)
            {
                all.Add(x0 + ((x1 - x0) * i / StepsPerSide));
                all.Add(y0 + ((y1 - y0) * i / StepsPerSide));
            }
        }

        Side(left, bottom, right, bottom);
        Side(right, bottom, right, top);
        Side(right, top, left, top);
        Side(left, top, left, bottom);
        all.Add(left);
        all.Add(bottom);
        return new Polygon(new LinearRing(XySequence.Wrap([.. all])));
    }
}
