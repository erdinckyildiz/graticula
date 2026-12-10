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
/// <b>Nearest neighbour unless the run asks otherwise</b>, for the reason <see cref="CoverageWarp"/> gives: this server
/// cannot tell a continuous surface from a classified one by the file, and the average of two classes is a class that
/// does not exist. A run's <c>resamplingMethod</c> of <c>BILINEAR</c> or <c>CUBIC</c> is the caller saying it is a
/// surface (D-521, <see cref="GridSampler"/>).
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
    private readonly RasterResampling _method;

    /// <summary>Reads an image in another reference onto a grid.</summary>
    /// <param name="reader">The image, opened.</param>
    /// <param name="grid">The chain's grid, in its own reference.</param>
    /// <param name="projector">Carries the grid's positions into the image's reference.</param>
    /// <param name="method">How the image is sampled at each carried position (D-521).</param>
    public WarpedGridSource(ICoverageReader reader, RasterGrid grid, IProjector projector, RasterResampling method = RasterResampling.Nearest)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(projector);
        _reader = reader;
        _info = reader.Info;
        _grid = grid;
        _projector = projector;
        _method = method;
    }

    /// <inheritdoc/>
    public IReadOnlyList<BandInfo> Bands => _info.Bands;

    /// <inheritdoc/>
    public async Task<CoverageWindow> ReadAsync(int x, int y, int width, int height, CancellationToken cancellationToken)
    {
        if (width <= 0 || height <= 0)
        {
            return new CoverageWindow(width, height, _info.Bands.Count, Array.Empty<double>());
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

        // Each cell's centre on the image, in its pixels, continuous; sampled there by the run's method.
        double[] columns = new double[width * height];
        double[] rows = new double[width * height];

        for (int j = 0; j < height; j++)
        {
            for (int i = 0; i < width; i++)
            {
                (double gx, double gy) = warp.Ground(i + 0.5, j + 0.5);
                int at = (j * width) + i;
                columns[at] = (gx - _info.Extent.MinX) / _info.PixelWidth;
                rows[at] = (_info.Extent.MaxY - gy) / _info.PixelHeight;
            }
        }

        // How many of the image's cells one grid cell spans, at the window's middle: what resolution is read.
        (double cx, double cy) = warp.Ground(width / 2.0, height / 2.0);
        (double ax, double ay) = warp.Ground((width / 2.0) + 1, height / 2.0);
        (double dx, double dy) = warp.Ground(width / 2.0, (height / 2.0) + 1);
        double scale = Math.Max(
            Math.Sqrt(Square((ax - cx) / _info.PixelWidth) + Square((ay - cy) / _info.PixelHeight)),
            Math.Sqrt(Square((dx - cx) / _info.PixelWidth) + Square((dy - cy) / _info.PixelHeight)));

        return await GridSampler.SampleAsync(
            _reader, columns, rows, width, height, _method, double.IsFinite(scale) ? scale : 1, cancellationToken).ConfigureAwait(false);
    }

    private static double Square(double v) => v * v;
}
