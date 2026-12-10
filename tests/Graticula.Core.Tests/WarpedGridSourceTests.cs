using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Geometries;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>
/// D-521: an image in another reference is read onto a chain's grid by carrying each cell's centre into the image's
/// reference. The projector here is a known linear map rather than a datum, so the answer is worked out by hand and the
/// test is of the warp's arithmetic and sampling, not of PROJ.
/// </summary>
public sealed class WarpedGridSourceTests
{
    /// <summary>Maps (x, y) in any reference to (x / 10 + 100, y / 10 + 50); counts its batches.</summary>
    private sealed class ScalingProjector : IProjector
    {
        public int Calls { get; private set; }

        public Task<(IReadOnlyList<Graticula.Geometries.Geometry> Projected, ProjectionProvenance Provenance)> ProjectAsync(
            IReadOnlyList<Graticula.Geometries.Geometry> geometries, int fromSrid, int toSrid, CancellationToken cancellationToken)
        {
            Calls++;
            List<Graticula.Geometries.Geometry> moved = [];

            foreach (Graticula.Geometries.Geometry geometry in geometries)
            {
                Envelope at = geometry.Envelope;
                moved.Add(new Point((at.MinX / 10) + 100, (at.MinY / 10) + 50));
            }

            return Task.FromResult<(IReadOnlyList<Graticula.Geometries.Geometry>, ProjectionProvenance)>((moved, new ProjectionProvenance("scaling stub", null)));
        }

        public Task<IReadOnlyList<Graticula.Geometries.Geometry>?> ProjectToDefinitionAsync(
            IReadOnlyList<Graticula.Geometries.Geometry> geometries, int fromSrid, string definition, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Graticula.Geometries.Geometry>?>(null);

        public Task<IReadOnlyList<Graticula.Geometries.Geometry>> GeneralizeAsync(
            IReadOnlyList<Graticula.Geometries.Geometry> geometries, int fromSrid, int toSrid, double tolerance, CancellationToken cancellationToken) =>
            throw new NotSupportedException("this test does not simplify");

        public Task<bool> KnowsAsync(int srid, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<Envelope?> DomainOfAsync(int srid, CancellationToken cancellationToken) => Task.FromResult<Envelope?>(null);

        public Task<IReadOnlyList<KnownReference>> ReferencesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownReference>>([]);

        public Task<ProjectionProvenance> DescribeAsync(int fromSrid, int toSrid, CancellationToken cancellationToken) =>
            throw new NotSupportedException("this test does not ask about datums");
    }

    /// <summary>8 × 8 cells of 0.5 units, its top-left at (100, 50), each <c>100 × row + column</c>.</summary>
    private sealed class Image : ICoverageReader
    {
        public CoverageInfo Info { get; } = new(8, 8, 4326, new Envelope(100, 46, 104, 50), [new BandInfo(0, SampleKind.Real32, null, null, null)], [], 256, 256);

        public Task<CoverageWindow> ReadAsync(int overview, int x, int y, int width, int height, CancellationToken cancellationToken)
        {
            double[] read = new double[width * height];

            for (int j = 0; j < height; j++)
            {
                for (int i = 0; i < width; i++)
                {
                    read[(j * width) + i] = (100 * (y + j)) + x + i;
                }
            }

            return Task.FromResult(new CoverageWindow(width, height, 1, read));
        }

        public void Dispose()
        {
        }
    }

    // The chain's grid: 5 × 4 cells of 10 m in EPSG:3857, its top-left at (0, 0). Cell (i, j)'s centre, (5 + 10i, -5 - 10j),
    // lands at (100.5 + i, 49.5 - j) on the image: column 2i + 1, row 2j + 1. Column 4 lands at 104.5, past the image.
    private static readonly RasterGrid Grid = new(0, 0, 10, 10, 5, 4, 3857, false);

    [Fact]
    public async Task Each_cell_is_the_image_cell_its_centre_lands_in_and_nothing_past_the_image()
    {
        ScalingProjector projector = new();
        WarpedGridSource source = new(new Image(), Grid, projector);

        CoverageWindow read = await source.ReadAsync(0, 0, 5, 4, CancellationToken.None);

        for (int j = 0; j < 4; j++)
        {
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal((100 * ((2 * j) + 1)) + (2 * i) + 1, read.At(i, j, 0));
            }

            Assert.True(double.IsNaN(read.At(4, j, 0)), $"Row {j}'s last cell is past the image and read {read.At(4, j, 0)}.");
        }

        Assert.Equal(1, projector.Calls);
    }

    [Fact]
    public async Task A_window_read_on_its_own_reads_what_the_whole_reads_there()
    {
        WarpedGridSource source = new(new Image(), Grid, new ScalingProjector());

        CoverageWindow whole = await source.ReadAsync(0, 0, 5, 4, CancellationToken.None);
        CoverageWindow part = await source.ReadAsync(1, 2, 2, 2, CancellationToken.None);

        for (int j = 0; j < 2; j++)
        {
            for (int i = 0; i < 2; i++)
            {
                Assert.Equal(whole.At(1 + i, 2 + j, 0), part.At(i, j, 0));
            }
        }
    }

    [Fact]
    public async Task A_window_reaching_past_the_grid_reads_the_image_beyond_it()
    {
        // A chain's margin reads a cell west of the grid: its centre, (-5, -5), lands at (99.5, 49.5), off the image.
        WarpedGridSource source = new(new Image(), Grid, new ScalingProjector());

        CoverageWindow read = await source.ReadAsync(-1, 0, 2, 1, CancellationToken.None);

        Assert.True(double.IsNaN(read.At(0, 0, 0)));
        Assert.Equal(101, read.At(1, 0, 0));
    }
}
