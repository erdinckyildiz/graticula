using System;
using System.Collections.Generic;

namespace Graticula.Network;

/// <summary>
/// Service-area polygons as a buffer of the reached network — ADR-322 §5.5: the reached edges, cut at each break, stamped
/// onto a grid as every cell whose centre is within the trim distance, and the grid's outline traced into rings.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a grid and not a geometric buffer.</b> A union of buffers of thousands of segments is a topology operation
/// this project keeps behind a port (Tier 2) and runs out of process; the grid is a few dozen lines of our own, bounded
/// in memory, and its error is half a cell — a fifth of the trim distance by default. A straight street of length L
/// gives a stadium of <c>2·d·L + π·d²</c>, which the unit tests measure.
/// </para>
/// <para>
/// <b>Rings are Esri's way round</b>: outer rings clockwise and holes counter-clockwise (y up). Tracing each boundary
/// cell side with the inside on its right gives exactly that, and at a vertex where two cells touch only at a corner the
/// rightmost turn is taken, so two such cells stay two rings rather than one that crosses itself.
/// </para>
/// </remarks>
public static class ServiceAreaPolygons
{
    /// <summary>The most cells a grid may have; a coarser cell is used past it.</summary>
    public const int MaximumCells = 4_000_000;

    /// <summary>Builds one polygon per break.</summary>
    /// <param name="network">The network the pieces are on.</param>
    /// <param name="reached">The pieces reached within the largest break, with their costs.</param>
    /// <param name="breaks">The breaks, ascending.</param>
    /// <param name="distanceMeters">The trim distance: how far a polygon reaches from the network.</param>
    /// <param name="split">True for rings between breaks (each break's polygon excludes the smaller ones); false for disks.</param>
    /// <returns>Per break, its rings, each closed, longitude then latitude; an empty list where nothing was reached.</returns>
    public static IReadOnlyList<IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>>> Build(
        RoadNetwork network, IReadOnlyList<ReachedPiece> reached, IReadOnlyList<double> breaks, double distanceMeters, bool split)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(reached);
        ArgumentNullException.ThrowIfNull(breaks);

        if (!(distanceMeters > 0) || breaks.Count == 0 || breaks.Count > 250)
        {
            throw new ArgumentOutOfRangeException(nameof(distanceMeters), "A positive distance and 1 to 250 breaks.");
        }

        // Each piece cut into its stretches between breaks, each stretch in local metres with its break's class.
        List<(List<(double X, double Y)> Line, byte Class)> stretches = [];

        foreach (ReachedPiece piece in reached)
        {
            double lower = 0;

            for (int k = 0; k < breaks.Count; k++)
            {
                double upper = breaks[k];
                double lo = Math.Max(lower, piece.FromCost), hi = Math.Min(upper, piece.ToCost);

                // The stretch of the piece whose cost is in (lower, upper]; the first break also takes cost 0.
                if (hi > lo || (k == 0 && hi >= lo && piece.FromCost <= upper))
                {
                    double a = FractionAt(piece, lo), b = FractionAt(piece, hi);

                    if (Math.Abs(b - a) > 1e-12)
                    {
                        stretches.Add((network.LocalShape(piece.Edge, a, b), (byte)k));
                    }
                }

                lower = upper;
            }
        }

        List<IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>>> polygons = [];

        if (stretches.Count == 0)
        {
            for (int k = 0; k < breaks.Count; k++)
            {
                polygons.Add([]);
            }

            return polygons;
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;

        foreach ((List<(double X, double Y)> line, _) in stretches)
        {
            foreach ((double x, double y) in line)
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        double d = distanceMeters;
        minX -= 2 * d;
        minY -= 2 * d;
        maxX += 2 * d;
        maxY += 2 * d;
        double cell = d / 5;

        if ((maxX - minX) / cell * ((maxY - minY) / cell) > MaximumCells)
        {
            cell = Math.Sqrt((maxX - minX) * (maxY - minY) / MaximumCells);
        }

        int nx = (int)Math.Ceiling((maxX - minX) / cell), ny = (int)Math.Ceiling((maxY - minY) / cell);
        byte[] grid = new byte[nx * ny];
        Array.Fill(grid, byte.MaxValue);

        foreach ((List<(double X, double Y)> line, byte cls) in stretches)
        {
            for (int i = 0; i + 1 < line.Count; i++)
            {
                Stamp(grid, nx, ny, minX, minY, cell, line[i], line[i + 1], d, cls);
            }

            if (line.Count == 1)
            {
                Stamp(grid, nx, ny, minX, minY, cell, line[0], line[0], d, cls);
            }
        }

        for (int k = 0; k < breaks.Count; k++)
        {
            byte target = (byte)k;
            bool Inside(int cx, int cy)
            {
                if (cx < 0 || cy < 0 || cx >= nx || cy >= ny)
                {
                    return false;
                }

                byte v = grid[(cy * nx) + cx];
                return v != byte.MaxValue && (split ? v == target : v <= target);
            }

            List<IReadOnlyList<(double Lon, double Lat)>> rings = [];

            foreach (List<(int X, int Y)> ring in Trace(nx, ny, Inside))
            {
                List<(double Lon, double Lat)> lonLat = new(ring.Count);

                foreach ((int ix, int iy) in ring)
                {
                    lonLat.Add(network.FromLocal(minX + (ix * cell), minY + (iy * cell)));
                }

                rings.Add(lonLat);
            }

            polygons.Add(rings);
        }

        return polygons;
    }

    /// <summary>The signed area of a ring in a local metric frame, positive when clockwise (y up) — for tests and checks.</summary>
    /// <param name="network">The network whose frame is used.</param>
    /// <param name="ring">The ring, longitude then latitude.</param>
    /// <returns>Square metres; negative for a counter-clockwise ring.</returns>
    public static double ClockwiseArea(RoadNetwork network, IReadOnlyList<(double Lon, double Lat)> ring)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(ring);
        double sum = 0;

        for (int i = 0; i + 1 < ring.Count; i++)
        {
            (double x1, double y1) = network.ToLocal(ring[i].Lon, ring[i].Lat);
            (double x2, double y2) = network.ToLocal(ring[i + 1].Lon, ring[i + 1].Lat);
            sum += (x1 * y2) - (x2 * y1);
        }

        return -sum / 2;
    }

    private static double FractionAt(ReachedPiece piece, double cost)
    {
        if (cost <= piece.FromCost)
        {
            return piece.FromFraction;
        }

        if (cost >= piece.ToCost)
        {
            return piece.ToFraction;
        }

        double span = piece.ToCost - piece.FromCost;
        return span <= 0 ? piece.FromFraction : piece.FromFraction + ((piece.ToFraction - piece.FromFraction) * (cost - piece.FromCost) / span);
    }

    private static void Stamp(
        byte[] grid, int nx, int ny, double minX, double minY, double cell, (double X, double Y) p, (double X, double Y) q, double d, byte cls)
    {
        int cx0 = Math.Max(0, (int)Math.Floor((Math.Min(p.X, q.X) - d - minX) / cell));
        int cx1 = Math.Min(nx - 1, (int)Math.Floor((Math.Max(p.X, q.X) + d - minX) / cell));
        int cy0 = Math.Max(0, (int)Math.Floor((Math.Min(p.Y, q.Y) - d - minY) / cell));
        int cy1 = Math.Min(ny - 1, (int)Math.Floor((Math.Max(p.Y, q.Y) + d - minY) / cell));
        double dx = q.X - p.X, dy = q.Y - p.Y, len2 = (dx * dx) + (dy * dy), d2 = d * d;

        for (int cy = cy0; cy <= cy1; cy++)
        {
            double y = minY + ((cy + 0.5) * cell);

            for (int cx = cx0; cx <= cx1; cx++)
            {
                double x = minX + ((cx + 0.5) * cell);
                double t = len2 > 0 ? Math.Clamp((((x - p.X) * dx) + ((y - p.Y) * dy)) / len2, 0, 1) : 0;
                double ex = p.X + (t * dx) - x, ey = p.Y + (t * dy) - y;

                if ((ex * ex) + (ey * ey) <= d2)
                {
                    int at = (cy * nx) + cx;

                    if (grid[at] > cls)
                    {
                        grid[at] = cls;
                    }
                }
            }
        }
    }

    /// <summary>The outline of the cells inside, as closed rings of grid corners, collinear corners removed.</summary>
    private static List<List<(int X, int Y)>> Trace(int nx, int ny, Func<int, int, bool> inside)
    {
        // Directed boundary sides with the inside on the right (y up): top eastward, right southward, bottom westward,
        // left northward.
        List<(int Sx, int Sy, int Ex, int Ey)> sides = [];
        Dictionary<long, List<int>> starting = [];

        void Side(int sx, int sy, int ex, int ey)
        {
            int index = sides.Count;
            sides.Add((sx, sy, ex, ey));
            long key = Key(sx, sy);

            if (!starting.TryGetValue(key, out List<int>? list))
            {
                starting[key] = list = [];
            }

            list.Add(index);
        }

        for (int cy = 0; cy < ny; cy++)
        {
            for (int cx = 0; cx < nx; cx++)
            {
                if (!inside(cx, cy))
                {
                    continue;
                }

                if (!inside(cx, cy + 1))
                {
                    Side(cx, cy + 1, cx + 1, cy + 1);
                }

                if (!inside(cx + 1, cy))
                {
                    Side(cx + 1, cy + 1, cx + 1, cy);
                }

                if (!inside(cx, cy - 1))
                {
                    Side(cx + 1, cy, cx, cy);
                }

                if (!inside(cx - 1, cy))
                {
                    Side(cx, cy, cx, cy + 1);
                }
            }
        }

        bool[] used = new bool[sides.Count];
        List<List<(int X, int Y)>> rings = [];

        for (int first = 0; first < sides.Count; first++)
        {
            if (used[first])
            {
                continue;
            }

            List<(int X, int Y)> ring = [];
            int current = first;
            (int sx0, int sy0, _, _) = sides[first];

            while (true)
            {
                used[current] = true;
                (int sx, int sy, int ex, int ey) = sides[current];
                ring.Add((sx, sy));

                if (ex == sx0 && ey == sy0)
                {
                    break;
                }

                int dx = ex - sx, dy = ey - sy;
                int next = -1, rank = int.MaxValue;

                foreach (int candidate in starting[Key(ex, ey)])
                {
                    if (used[candidate])
                    {
                        continue;
                    }

                    (int csx, int csy, int cex, int cey) = sides[candidate];
                    int ndx = cex - csx, ndy = cey - csy;

                    // Right of (dx, dy) is (dy, -dx); prefer right, then straight, then left.
                    int r = (ndx == dy && ndy == -dx) ? 0 : (ndx == dx && ndy == dy) ? 1 : 2;

                    if (r < rank)
                    {
                        rank = r;
                        next = candidate;
                    }
                }

                if (next < 0)
                {
                    break;
                }

                current = next;
            }

            rings.Add(Simplify(ring));
        }

        return rings;
    }

    /// <summary>Removes corners that lie on a straight run, and closes the ring.</summary>
    private static List<(int X, int Y)> Simplify(List<(int X, int Y)> ring)
    {
        List<(int X, int Y)> kept = [];
        int n = ring.Count;

        for (int i = 0; i < n; i++)
        {
            (int px, int py) = ring[(i - 1 + n) % n];
            (int x, int y) = ring[i];
            (int qx, int qy) = ring[(i + 1) % n];

            if (((x - px) * (qy - y)) - ((y - py) * (qx - x)) != 0)
            {
                kept.Add((x, y));
            }
        }

        if (kept.Count > 0)
        {
            kept.Add(kept[0]);
        }

        return kept;
    }

    private static long Key(int x, int y) => ((long)x << 32) | (uint)y;
}
