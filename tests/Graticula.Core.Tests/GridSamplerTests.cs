using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Geometries;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>
/// D-521: <c>resamplingMethod</c>'s three methods, worked by hand over a plane whose value is <c>100 × row + column</c>
/// — bilinear and cubic convolution both reproduce a plane exactly, so the answer at a point between centres is the plane's
/// own value there — and the resolution a coarse grid reads.
/// </summary>
public sealed class GridSamplerTests
{
    /// <summary>8 × 8 cells, <c>100 × row + column</c>; an overview of 4 × 4 answering <c>1000 + …</c>.</summary>
    private sealed class Plane(double? noData = null) : ICoverageReader
    {
        public CoverageInfo Info { get; } = new(
            8, 8, 3857, new Envelope(0, 0, 8, 8), [new BandInfo(0, SampleKind.Real32, noData, null, null)], [new OverviewInfo(1, 4, 4)], 256, 256);

        public int LastLevel { get; private set; } = -1;

        public Task<CoverageWindow> ReadAsync(int overview, int x, int y, int width, int height, CancellationToken cancellationToken)
        {
            LastLevel = overview;
            double[] read = new double[width * height];

            for (int j = 0; j < height; j++)
            {
                for (int i = 0; i < width; i++)
                {
                    read[(j * width) + i] = (overview == 0 ? 0 : 1000) + (100 * (y + j)) + x + i;
                }
            }

            return Task.FromResult(new CoverageWindow(width, height, 1, read));
        }

        public void Dispose()
        {
        }
    }

    private static async Task<double> AtAsync(ICoverageReader image, double column, double row, RasterResampling method, double scale = 1) =>
        (await GridSampler.SampleAsync(image, [column], [row], 1, 1, method, scale, CancellationToken.None)).Samples[0];

    [Fact]
    public async Task Nearest_takes_the_cell_the_position_is_in()
    {
        using Plane plane = new();
        Assert.Equal(101, await AtAsync(plane, 1.0, 1.0, RasterResampling.Nearest));
        Assert.Equal(304, await AtAsync(plane, 4.9, 3.2, RasterResampling.Nearest));
    }

    [Fact]
    public async Task Bilinear_and_cubic_answer_the_plane_between_its_centres()
    {
        using Plane plane = new();

        // (1, 1) is the corner shared by cells (0,0), (1,0), (0,1) and (1,1): the plane there is 100 × 0.5 + 0.5.
        Assert.Equal(50.5, await AtAsync(plane, 1.0, 1.0, RasterResampling.Bilinear), 9);

        // (3.75, 4.25): centres at c + 0.5, so 3.25 columns and 3.75 rows past the first centre.
        Assert.Equal(378.25, await AtAsync(plane, 3.75, 4.25, RasterResampling.Bilinear), 9);
        Assert.Equal(378.25, await AtAsync(plane, 3.75, 4.25, RasterResampling.Cubic), 9);
    }

    [Fact]
    public void Cubic_weights_sum_to_one_and_pass_through_the_centres()
    {
        Span<double> w = stackalloc double[4];

        foreach (double t in (double[])[0, 0.25, 0.5, 0.9])
        {
            GridSampler.Cubic(t, w);
            Assert.Equal(1, w[0] + w[1] + w[2] + w[3], 12);
        }

        GridSampler.Cubic(0, w);
        Assert.Equal([0, 1, 0, 0], w.ToArray());
    }

    [Fact]
    public async Task A_cell_with_no_value_is_not_averaged_in()
    {
        // Cell (0, 0) holds 0, the band's no-data value: bilinear beside it takes the nearest cell instead.
        using Plane plane = new(noData: 0);
        Assert.Equal(101, await AtAsync(plane, 1.0, 1.0, RasterResampling.Bilinear));
        Assert.Equal(101, await AtAsync(plane, 1.0, 1.0, RasterResampling.Cubic));
    }

    [Fact]
    public async Task Off_the_image_there_is_no_value()
    {
        using Plane plane = new();
        Assert.True(double.IsNaN(await AtAsync(plane, -0.1, 2, RasterResampling.Bilinear)));
        Assert.True(double.IsNaN(await AtAsync(plane, 2, 8.0, RasterResampling.Cubic)));
    }

    [Fact]
    public async Task A_grid_two_cells_coarse_reads_the_overview_and_a_finer_one_the_image()
    {
        using Plane plane = new();

        // Position (5, 3) in full pixels is (2.5, 1.5) on the overview: its cell (2, 1), 1000 + 102.
        Assert.Equal(1102, await AtAsync(plane, 5, 3, RasterResampling.Nearest, scale: 2));
        Assert.Equal(1, plane.LastLevel);
        Assert.Equal(305, await AtAsync(plane, 5, 3, RasterResampling.Nearest, scale: 1.5));
        Assert.Equal(0, plane.LastLevel);
    }
}
