using System;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Coverages;

/// <summary>
/// How an image's values are read at positions that are not its own cell centres — Esri's raster analysis
/// <c>resamplingMethod</c>, whose three values and their meaning are documented at
/// https://developers.arcgis.com/rest/services-reference/enterprise/resampling-method/ (D-521).
/// </summary>
public enum RasterResampling
{
    /// <summary><c>NEAREST</c>, the default: the value of the closest cell.</summary>
    Nearest,

    /// <summary><c>BILINEAR</c>: a distance-weighted average of the four nearest cell centres.</summary>
    Bilinear,

    /// <summary><c>CUBIC</c>: a smooth curve through the sixteen nearest cell centres (cubic convolution, a = −0.5).</summary>
    Cubic,
}

/// <summary>
/// Reads an image at arbitrary positions given in its own pixels — the one place a chain's grid sources sample (D-521):
/// <see cref="RasterGridSource"/> for an image in the grid's reference, <see cref="WarpedGridSource"/> for one in another.
/// </summary>
/// <remarks>
/// <para>
/// <b>One read a window.</b> The positions' footprint, widened by the kernel's reach, is read once from the chosen
/// resolution and every position is sampled from it.
/// </para>
/// <para>
/// <b>A coarse grid reads a coarse resolution.</b> When one output cell spans at least two of the image's cells, the
/// coarsest overview whose cell is no larger than the output's is read instead of the full image, as an image service
/// draws a small-scale request — so an input far finer than the grid is no longer read whole under each block.
/// INFERRED: the same resolution choice for every method, nearest included.
/// </para>
/// <para>
/// <b>No value is never averaged.</b> A position off the image has no value (NaN). Where bilinear or cubic would take a
/// cell with no value (the band's no-data value, or NaN) into its sum, the position takes the nearest cell's value
/// instead, so an edge of no data is neither smeared nor shrunk. INFERRED, as GDAL and most readers do something like it.
/// </para>
/// </remarks>
public static class GridSampler
{
    /// <summary>Samples an image at positions in its full-resolution pixels (a cell's centre at <c>c + 0.5</c>).</summary>
    /// <param name="reader">The image.</param>
    /// <param name="columns">Each position's column, continuous; NaN for no position.</param>
    /// <param name="rows">Each position's row, continuous; NaN for no position.</param>
    /// <param name="width">Positions across: the result's width.</param>
    /// <param name="height">Positions down.</param>
    /// <param name="method">How to sample.</param>
    /// <param name="scale">How many of the image's full-resolution cells one result cell spans, for the resolution read.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The values, bands interleaved by pixel, NaN where a position is off the image.</returns>
    public static async Task<CoverageWindow> SampleAsync(
        ICoverageReader reader,
        double[] columns,
        double[] rows,
        int width,
        int height,
        RasterResampling method,
        double scale,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);

        CoverageInfo info = reader.Info;
        int bands = info.Bands.Count;
        double[] samples = new double[width * height * bands];
        Array.Fill(samples, double.NaN);

        // The resolution: full, or the coarsest overview no coarser than one result cell.
        int level = 0;
        double fx = 1, fy = 1;
        int levelWidth = info.Width, levelHeight = info.Height;

        if (scale >= 2)
        {
            foreach (OverviewInfo overview in info.Overviews)
            {
                double ox = (double)info.Width / overview.Width, oy = (double)info.Height / overview.Height;

                if (Math.Max(ox, oy) <= scale * 1.0001 && overview.Width > 0 && overview.Height > 0)
                {
                    level = overview.Index;
                    (fx, fy, levelWidth, levelHeight) = (ox, oy, overview.Width, overview.Height);
                }
            }
        }

        int reach = method switch { RasterResampling.Nearest => 0, RasterResampling.Bilinear => 1, _ => 2 };
        int minC = int.MaxValue, minR = int.MaxValue, maxC = int.MinValue, maxR = int.MinValue;
        int count = width * height;
        bool[] inside = new bool[count];

        for (int at = 0; at < count; at++)
        {
            double c = columns[at] / fx, r = rows[at] / fy;

            if (!double.IsFinite(c) || !double.IsFinite(r) || c < 0 || r < 0 || c >= levelWidth || r >= levelHeight)
            {
                continue;
            }

            inside[at] = true;
            int ci = (int)Math.Floor(c), ri = (int)Math.Floor(r);
            minC = Math.Min(minC, ci - reach);
            maxC = Math.Max(maxC, ci + reach);
            minR = Math.Min(minR, ri - reach);
            maxR = Math.Max(maxR, ri + reach);
        }

        if (minC > maxC)
        {
            return new CoverageWindow(width, height, bands, samples);
        }

        minC = Math.Max(0, minC);
        minR = Math.Max(0, minR);
        maxC = Math.Min(levelWidth - 1, maxC);
        maxR = Math.Min(levelHeight - 1, maxR);
        CoverageWindow read = await reader.ReadAsync(level, minC, minR, maxC - minC + 1, maxR - minR + 1, cancellationToken)
            .ConfigureAwait(false);

        double?[] noData = new double?[bands];

        for (int b = 0; b < bands; b++)
        {
            noData[b] = info.Bands[b].NoData;
        }

        Span<double> wx = stackalloc double[4];
        Span<double> wy = stackalloc double[4];

        for (int at = 0; at < count; at++)
        {
            if (!inside[at])
            {
                continue;
            }

            double c = columns[at] / fx, r = rows[at] / fy;
            int nc = Math.Clamp((int)Math.Floor(c), minC, maxC), nr = Math.Clamp((int)Math.Floor(r), minR, maxR);

            if (method == RasterResampling.Nearest)
            {
                for (int b = 0; b < bands; b++)
                {
                    samples[(at * bands) + b] = read.At(nc - minC, nr - minR, b);
                }

                continue;
            }

            // Centres at c + 0.5: the kernel's first column and the fraction past it.
            double u = c - 0.5, v = r - 0.5;
            int c0 = (int)Math.Floor(u), r0 = (int)Math.Floor(v);
            double tu = u - c0, tv = v - r0;
            int taps;
            int first;

            if (method == RasterResampling.Bilinear)
            {
                taps = 2;
                first = 0;
                (wx[0], wx[1]) = (1 - tu, tu);
                (wy[0], wy[1]) = (1 - tv, tv);
            }
            else
            {
                taps = 4;
                first = -1;
                Cubic(tu, wx);
                Cubic(tv, wy);
            }

            for (int b = 0; b < bands; b++)
            {
                double sum = 0;
                bool whole = true;

                for (int j = 0; j < taps && whole; j++)
                {
                    int rr = Math.Clamp(r0 + first + j, 0, levelHeight - 1);

                    for (int i = 0; i < taps; i++)
                    {
                        int cc = Math.Clamp(c0 + first + i, 0, levelWidth - 1);
                        double value = read.At(cc - minC, rr - minR, b);

                        if (double.IsNaN(value) || (noData[b] is { } nd && value == nd))
                        {
                            whole = false;
                            break;
                        }

                        sum += wx[i] * wy[j] * value;
                    }
                }

                samples[(at * bands) + b] = whole ? sum : read.At(nc - minC, nr - minR, b);
            }
        }

        return new CoverageWindow(width, height, bands, samples);
    }

    /// <summary>Keys' cubic convolution weights, a = −0.5, for the four taps at −1, 0, 1, 2 from a fraction t.</summary>
    public static void Cubic(double t, Span<double> weights)
    {
        const double A = -0.5;

        static double Near(double x) => ((A + 2) * x * x * x) - ((A + 3) * x * x) + 1;
        static double Far(double x) => (A * x * x * x) - (5 * A * x * x) + (8 * A * x) - (4 * A);

        weights[0] = Far(1 + t);
        weights[1] = Near(t);
        weights[2] = Near(1 - t);
        weights[3] = Far(2 - t);
    }
}
