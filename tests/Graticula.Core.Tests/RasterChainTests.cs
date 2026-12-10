using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Graticula.Geometries;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>
/// ADR-325 condition 1: a GenerateRaster chain over small rasters whose answers are worked out by hand — Horn's slope on a
/// plane, a remap over it, a calculator over two grids, a clip — and the block arithmetic that must not change them.
/// </summary>
public sealed class RasterChainTests
{
    /// <summary>A raster held in memory, read as a file would be.</summary>
    private sealed class Held(CoverageInfo info, double[] samples) : ICoverageReader
    {
        public CoverageInfo Info { get; } = info;

        public Task<CoverageWindow> ReadAsync(int overview, int x, int y, int width, int height, CancellationToken cancellationToken)
        {
            int bands = Info.Bands.Count;
            double[] read = new double[width * height * bands];

            for (int j = 0; j < height; j++)
            {
                for (int i = 0; i < width; i++)
                {
                    for (int b = 0; b < bands; b++)
                    {
                        int c = x + i, r = y + j;
                        read[(((j * width) + i) * bands) + b] = c < 0 || r < 0 || c >= Info.Width || r >= Info.Height
                            ? Info.Bands[b].NoData ?? 0
                            : samples[(((r * Info.Width) + c) * bands) + b];
                    }
                }
            }

            return Task.FromResult(new CoverageWindow(width, height, bands, read));
        }

        public void Dispose()
        {
        }
    }

    /// <summary>A raster of <paramref name="width"/> × <paramref name="height"/> cells of <paramref name="cell"/> metres in EPSG:3857, its top-left at (0, 0).</summary>
    private static Held Grid(int width, int height, double cell, Func<int, int, double> value, int bands = 1)
    {
        double[] samples = new double[width * height * bands];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                for (int b = 0; b < bands; b++)
                {
                    samples[(((y * width) + x) * bands) + b] = value(x, y);
                }
            }
        }

        List<BandInfo> info = [];
        for (int b = 0; b < bands; b++) info.Add(new BandInfo(b, SampleKind.Real32, -9999, null, null));

        return new Held(new CoverageInfo(width, height, 3857, new Envelope(0, -height * cell, width * cell, 0), info, [], 256, 256), samples);
    }

    private static RasterChain Parse(string rasterFunction, string? functionArguments = null)
    {
        Assert.True(RasterChain.TryParse(rasterFunction, functionArguments, out RasterChain? chain, out string? error), error);
        return chain!;
    }

    private static async Task<CoverageWindow> RunAsync(RasterChain chain, IReadOnlyList<Held> inputs, int block = 0)
    {
        CoverageInfo first = inputs[0].Info;
        RasterGrid grid = new(0, 0, first.PixelWidth, first.PixelHeight, first.Width, first.Height, 3857, false);
        List<IRasterSource> sources = [.. System.Linq.Enumerable.Select(inputs, i => (IRasterSource)new RasterGridSource(i, grid))];
        (int, int, int, int) domain = (0, 0, first.Width, first.Height);

        Assert.True(chain.TryFit([.. System.Linq.Enumerable.Select(inputs, i => i.Info.Bands)], out IReadOnlyList<BandInfo>? bands, out string? why), why);

        if (block == 0)
        {
            return await chain.ComputeAsync(sources, grid, domain, 0, 0, first.Width, first.Height, CancellationToken.None);
        }

        // In blocks, pasted together: what each block computes must be what the whole computes.
        int count = bands!.Count;
        double[] all = new double[first.Width * first.Height * count];

        for (int y = 0; y < first.Height; y += block)
        {
            for (int x = 0; x < first.Width; x += block)
            {
                int w = Math.Min(block, first.Width - x), h = Math.Min(block, first.Height - y);
                CoverageWindow part = await chain.ComputeAsync(sources, grid, domain, x, y, w, h, CancellationToken.None);

                for (int j = 0; j < h; j++)
                {
                    Array.Copy(part.Samples, j * w * count, all, (((y + j) * first.Width) + x) * count, w * count);
                }
            }
        }

        return new CoverageWindow(first.Width, first.Height, count, all);
    }

    private const string Url = "{\"url\":\"https://h/rest/services/hosted/dem/ImageServer\"}";

    [Fact]
    public async Task Slope_of_a_plane_rising_one_cell_size_a_cell_is_45_degrees_inside_and_atan_one_half_on_the_edge()
    {
        // z rises 10 m per 10 m cell eastward. Inside, Horn's dz/dx = 4 × 10 / (8 × 10) × 2 = 1: atan(1) = 45°.
        // On the west and east edges the missing column repeats the edge, so the difference is half: atan(0.5) = 26.565°.
        Held dem = Grid(6, 6, 10, (x, _) => 100 + (10 * x));
        CoverageWindow slope = await RunAsync(Parse("Slope", $"{{\"Raster\":{Url}}}"), [dem]);

        Assert.Equal(45, slope.At(2, 2, 0), 6);
        Assert.Equal(45, slope.At(4, 0, 0), 6);
        Assert.Equal(Math.Atan(0.5) * 180 / Math.PI, slope.At(0, 3, 0), 6);
        Assert.Equal(Math.Atan(0.5) * 180 / Math.PI, slope.At(5, 3, 0), 6);
    }

    [Fact]
    public async Task Aspect_of_a_plane_rising_east_faces_west_and_a_flat_hillshade_is_255_cos_45()
    {
        Held dem = Grid(6, 6, 10, (x, _) => 100 + (10 * x));
        Assert.Equal(270, (await RunAsync(Parse("Aspect", $"{{\"Raster\":{Url}}}"), [dem])).At(3, 3, 0), 6);

        Held flat = Grid(6, 6, 10, (_, _) => 500);
        Assert.Equal(255 * Math.Cos(Math.PI / 4), (await RunAsync(Parse("Hillshade", $"{{\"Raster\":{Url}}}"), [flat])).At(3, 3, 0), 6);
    }

    [Fact]
    public async Task A_remap_over_a_slope_classes_the_inside_two_and_the_edge_one()
    {
        // The classic suitability step: Slope, then Remap 0–30 → 1, 30–90 → 2. Inside is 45° (2), the edge 26.6° (1).
        RasterChain chain = Parse(
            "{\"rasterFunction\":\"Remap\",\"rasterFunctionArguments\":{\"InputRanges\":[0,30,30,90],\"OutputValues\":[1,2],"
            + "\"Raster\":{\"rasterFunction\":\"Slope\",\"rasterFunctionArguments\":{\"Raster\":\"$$\"}}}}",
            $"{{\"Raster\":{Url}}}");
        Held dem = Grid(6, 6, 10, (x, _) => 100 + (10 * x));

        Assert.Equal(["Remap", "Slope"], chain.Names);
        Assert.Single(chain.Inputs);
        CoverageWindow classes = await RunAsync(chain, [dem]);

        Assert.Equal(2, classes.At(2, 2, 0));
        Assert.Equal(1, classes.At(0, 2, 0));
        Assert.Equal(1, classes.At(5, 2, 0));
    }

    [Fact]
    public async Task The_calculator_adds_a_coarser_grid_sampled_at_each_cells_centre()
    {
        // a: 6 × 6 cells of 10 m, value = column. b: 3 × 3 cells of 20 m over the same ground, value = 100 × (row × 3 + column).
        // Cell (3, 1) of a lies in cell (1, 0) of b: 3 + 100. Cell (5, 5) in (2, 2): 5 + 800.
        Held a = Grid(6, 6, 10, (x, _) => x);
        Held b = Grid(3, 3, 20, (x, y) => 100 * ((y * 3) + x));
        RasterChain chain = Parse(
            "{\"rasterFunction\":\"RasterCalculator\",\"rasterFunctionArguments\":{\"InputNames\":[\"a\",\"b\"],\"Expression\":\"a + b\","
            + "\"Rasters\":[{\"url\":\"https://h/rest/services/hosted/a/ImageServer\"},{\"url\":\"https://h/rest/services/hosted/b/ImageServer\"}]}}");

        Assert.Equal(2, chain.Inputs.Count);
        CoverageWindow sum = await RunAsync(chain, [a, b]);

        Assert.Equal(103, sum.At(3, 1, 0));
        Assert.Equal(805, sum.At(5, 5, 0));
        Assert.Equal(0, sum.At(0, 0, 0));
    }

    [Fact]
    public async Task The_calculator_has_no_value_where_an_input_has_none()
    {
        Held a = Grid(4, 4, 10, (x, y) => x == 1 && y == 1 ? -9999 : 2);
        RasterChain chain = Parse(
            "{\"rasterFunction\":\"RasterCalculator\",\"rasterFunctionArguments\":{\"InputNames\":[\"dem\"],\"Expression\":\"dem * 3 - 1\","
            + $"\"Rasters\":[{Url}]}}}}");
        CoverageWindow result = await RunAsync(chain, [a]);

        Assert.Equal(5, result.At(0, 0, 0));
        Assert.True(double.IsNaN(result.At(1, 1, 0)));
    }

    [Fact]
    public async Task A_clip_keeps_the_cells_whose_centres_lie_inside_the_polygon()
    {
        // The square from (0, -20) to (20, 0) covers the top-left 2 × 2 cells of 10 m.
        Held dem = Grid(4, 4, 10, (x, y) => (y * 4) + x);
        RasterChain chain = Parse(
            "{\"rasterFunction\":\"Clip\",\"rasterFunctionArguments\":{\"ClippingGeometry\":{\"rings\":[[[0,0],[20,0],[20,-20],[0,-20],[0,0]]]},"
            + "\"ClipType\":1,\"Raster\":\"$$\"}}",
            $"{{\"Raster\":{Url}}}");
        CoverageWindow clipped = await RunAsync(chain, [dem]);

        Assert.Equal(5, clipped.At(1, 1, 0));
        Assert.True(double.IsNaN(clipped.At(2, 2, 0)) || clipped.At(2, 2, 0) == -9999);
    }

    [Fact]
    public async Task A_chain_reaching_two_cells_computes_the_same_in_blocks_as_whole()
    {
        // Statistics (mean, 3 × 3) over Slope reaches two cells; blocks of 3 must agree with one block of 9 at every cell.
        Held dem = Grid(9, 9, 10, (x, y) => (x * x) + (3 * y) + (x * y % 5));
        RasterChain chain = Parse(
            "{\"rasterFunction\":\"Statistics\",\"rasterFunctionArguments\":{\"Type\":3,\"KernelColumns\":3,\"KernelRows\":3,"
            + "\"Raster\":{\"rasterFunction\":\"Slope\",\"rasterFunctionArguments\":{}}}}",
            $"{{\"Raster\":{Url}}}");

        Assert.Equal(2, chain.Root.Reach);
        CoverageWindow whole = await RunAsync(chain, [dem]);
        CoverageWindow blocks = await RunAsync(chain, [dem], block: 3);

        for (int i = 0; i < whole.Samples.Length; i++)
        {
            Assert.Equal(whole.Samples[i], blocks.Samples[i], 9);
        }
    }

    [Theory]
    [InlineData("<RasterFunctionTemplate/>", null, ".rft.xml")]
    [InlineData("<ImageryLayer url:\"https://h/rest/services/hosted/dem/ImageServer\">", null, "save(")]
    [InlineData("Slope", "{\"Raster\":{\"uri\":\"s3://x\"}}", "uri")]
    [InlineData("{\"rasterFunction\":\"Slope\",\"outputPixelType\":\"U8\",\"rasterFunctionArguments\":{\"Raster\":\"$$\"}}", "{\"Raster\":" + Url + "}", "outputPixelType U8")]
    [InlineData("{\"rasterFunction\":\"Slope\",\"rasterFunctionArguments\":{}}", "{\"Raster\":" + Url + ",\"ZFactor\":2}", "'ZFactor'")]
    [InlineData("{\"rasterFunction\":\"RasterCalculator\",\"rasterFunctionArguments\":{\"InputNames\":[\"a\"],\"Expression\":\"a + c\",\"Rasters\":[" + Url + "]}}", null, "'c'")]
    [InlineData("{\"rasterFunction\":\"RasterCalculator\",\"rasterFunctionArguments\":{\"InputNames\":[\"a\"],\"Expression\":\"a\",\"ExtentType\":1,\"Rasters\":[" + Url + "]}}", null, "ExtentType")]
    [InlineData("Curvature", "{\"Raster\":" + Url + "}", "Curvature")]
    [InlineData("{\"rasterFunction\":\"Slope\",\"rasterFunctionArguments\":{\"Raster\":\"$$\"}}", null, "no Raster")]
    [InlineData("{\"url\":\"https://h/rest/services/hosted/dem/ImageServer\"}", null, "no function")]
    public void What_is_not_applied_is_refused_by_name(string rasterFunction, string? functionArguments, string named)
    {
        Assert.False(RasterChain.TryParse(rasterFunction, functionArguments, out _, out string? error));
        Assert.Contains(named, error, StringComparison.Ordinal);
    }

    /// <summary>
    /// D-523: the ArcGIS API for Python's <c>ImageryLayer.save()</c> sends its chain with the inputs inside it and
    /// <c>functionArguments=null</c> — <c>json.dumps(None)</c> — which is no arguments, not a refusal.
    /// </summary>
    [Fact]
    public void Functionarguments_sent_as_json_null_are_no_arguments()
    {
        RasterChain chain = Parse("{\"rasterFunction\":\"Slope\",\"rasterFunctionArguments\":{\"Raster\":" + Url + "}}", "null");
        Assert.Single(chain.Inputs);
    }

    [Fact]
    public void A_surface_function_over_a_colour_image_is_refused_when_fitted()
    {
        RasterChain chain = Parse("Slope", $"{{\"Raster\":{Url}}}");
        Held rgb = Grid(4, 4, 10, (x, y) => x, bands: 3);

        Assert.False(chain.TryFit([rgb.Info.Bands], out _, out string? error));
        Assert.Contains("Slope", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_chain_longer_than_the_limit_is_refused()
    {
        string rule = "\"$$\"";

        for (int i = 0; i <= RasterChain.MaximumSteps; i++)
        {
            rule = $"{{\"rasterFunction\":\"Arithmetic\",\"rasterFunctionArguments\":{{\"Raster2\":1,\"Operation\":1,\"Raster\":{rule}}}}}";
        }

        Assert.False(RasterChain.TryParse(rule, $"{{\"Raster\":{Url}}}", out _, out string? error));
        Assert.Contains(RasterChain.MaximumSteps.ToString(System.Globalization.CultureInfo.InvariantCulture), error, StringComparison.Ordinal);
    }
}
