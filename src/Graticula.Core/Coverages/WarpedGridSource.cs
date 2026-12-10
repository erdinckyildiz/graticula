using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Cartography;
using Graticula.Geometries;

namespace Graticula.Coverages;

/// <summary>
/// An image in another reference read onto a chain's grid — D-521: each window's cell centres carried into the image's
/// reference and sampled there, nearest neighbour, as an image service draws a request in another reference.
/// </summary>
/// <remarks>
/// <para>
/// <b>The warp is <see cref="CoverageWarp"/>'s</b>: a control grid of about one point per sixty-four cells, projected by
/// <see cref="IProjector"/> in one batch a window and interpolated between, with the error measured in
/// <c>benchmarks/raster-warp</c> (ADR-043 condition 2). Projecting every cell centre would be exact, and would send a
/// quarter of a million coordinates to the projection engine for each 512-cell block.
/// </para>
/// <para>
/// <b>Nearest neighbour, for the reason <see cref="CoverageWarp"/> gives</b>: this server cannot tell a continuous
/// surface from a classified one by the file, and the average of two classes is a class that does not exist.
/// </para>
/// <para>
/// <b>Off the image, or where the projection has no answer, a cell has no value</b> — NaN, as
/// <see cref="RasterGridSource"/> answers past an image's edge.
/// </para>
/// </remarks>
public sealed class WarpedGridSource : IRasterSource
{
    private readonly ICoverageReader _reader;
    private readonly CoverageInfo _info;
    private readonly RasterGrid _grid;
    private readonly IProjector _projector;

    /// <summary>Reads an image in another reference onto a grid.</summary>
    /// <param name="reader">The image, opened.</param>
    /// <param name="grid">The chain's grid, in its own reference.</param>
    /// <param name="projector">Carries the grid's positions into the image's reference.</param>
    public WarpedGridSource(ICoverageReader reader, RasterGrid grid, IProjector projector)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(projector);
        _reader = reader;
        _info = reader.Info;
        _grid = grid;
        _projector = projector;
    }

    /// <inheritdoc/>
    public IReadOnlyList<BandInfo> Bands => _info.Bands;

    /// <inheritdoc/>
    public async Task<CoverageWindow> ReadAsync(int x, int y, int width, int height, CancellationToken cancellationToken)
    {
        int bands = _info.Bands.Count;
        double[] samples = new double[width * height * bands];
        Array.Fill(samples, double.NaN);

        if (width <= 0 || height <= 0)
        {
            return new CoverageWindow(width, height, bands, samples);
        }

        // The window's ground, edge to edge, in the grid's reference; its control points carried into the image's.
        Envelope window = new(
            _grid.Left + (x * _grid.PixelWidth),
            _grid.Top - ((y + height) * _grid.PixelHeight),
            _grid.Left + ((x + width) * _grid.PixelWidth),
            _grid.Top - (y * _grid.PixelHeight));
        int steps = CoverageWarp.StepsFor(width, height);
        Point[] control = CoverageWarp.ControlPoints(window, width, height, steps);
        (IReadOnlyList<Geometry> projected, _) = await _projector
            .ProjectAsync(control, _grid.Srid, _info.Srid, cancellationToken).ConfigureAwait(false);

        double[] groundX = new double[control.Length];
        double[] groundY = new double[control.Length];

        for (int i = 0; i < control.Length; i++)
        {
            (groundX[i], groundY[i]) = i < projected.Count && projected[i] is Point p ? (p.X, p.Y) : (double.NaN, double.NaN);
        }

        CoverageWarp warp = new(width, height, steps, groundX, groundY);

        // Each cell's centre on the image, and the image's window that holds them all.
        int[] columns = new int[width * height];
        int[] rows = new int[width * height];
        int minC = int.MaxValue, minR = int.MaxValue, maxC = int.MinValue, maxR = int.MinValue;

        for (int j = 0; j < height; j++)
        {
            for (int i = 0; i < width; i++)
            {
                (double gx, double gy) = warp.Ground(i + 0.5, j + 0.5);
                int at = (j * width) + i;
                double c = Math.Floor((gx - _info.Extent.MinX) / _info.PixelWidth);
                double r = Math.Floor((_info.Extent.MaxY - gy) / _info.PixelHeight);

                if (!double.IsFinite(c) || !double.IsFinite(r) || c < 0 || r < 0 || c >= _info.Width || r >= _info.Height)
                {
                    columns[at] = -1;
                    continue;
                }

                columns[at] = (int)c;
                rows[at] = (int)r;
                minC = Math.Min(minC, columns[at]);
                maxC = Math.Max(maxC, columns[at]);
                minR = Math.Min(minR, rows[at]);
                maxR = Math.Max(maxR, rows[at]);
            }
        }

        if (minC > maxC)
        {
            return new CoverageWindow(width, height, bands, samples);
        }

        CoverageWindow read = await _reader.ReadAsync(0, minC, minR, maxC - minC + 1, maxR - minR + 1, cancellationToken)
            .ConfigureAwait(false);

        for (int at = 0; at < columns.Length; at++)
        {
            if (columns[at] < 0)
            {
                continue;
            }

            for (int b = 0; b < bands; b++)
            {
                samples[(at * bands) + b] = read.At(columns[at] - minC, rows[at] - minR, b);
            }
        }

        return new CoverageWindow(width, height, bands, samples);
    }
}
