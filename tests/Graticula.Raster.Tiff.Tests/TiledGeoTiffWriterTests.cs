using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Coverages;
using Xunit;

namespace Graticula.Raster.Tiff.Tests;

/// <summary>
/// ADR-325 §5.6: a raster analysis result written tile by tile is a GeoTIFF the reader opens back — the same place,
/// reference, type, no-data value and values — including the part tiles at the right and bottom edges.
/// </summary>
public sealed class TiledGeoTiffWriterTests
{
    [Theory]
    [InlineData(SampleKind.Real32, 1, 3857, 40, 37)]
    [InlineData(SampleKind.Unsigned8, 1, 4326, 16, 16)]
    [InlineData(SampleKind.Signed16, 2, 3857, 33, 17)]
    [InlineData(SampleKind.Real32, 3, 4326, 20, 50)]
    public async Task Tiles_written_in_any_order_are_read_back_as_one_image(SampleKind kind, int bands, int srid, int width, int height)
    {
        const int Tile = 16;
        double Value(int x, int y, int b) => kind == SampleKind.Real32 ? (x * 1.5) + (y * 100) + b : ((x + (y * 3) + b) % 120);

        string path = Path.Combine(Path.GetTempPath(), $"graticula-tiled-{Guid.NewGuid():N}.tif");

        try
        {
            await using (FileStream file = new(path, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                TiledGeoTiffWriter writer = new(
                    file, width, height, bands, kind, Tile, 500000, 4400000, 2, 3, srid, srid == 4326, kind == SampleKind.Real32 ? double.NaN : 255);

                // Bottom row first, right to left: the directory, not the order, says where each tile is.
                for (int row = writer.TilesDown - 1; row >= 0; row--)
                {
                    for (int column = writer.TilesAcross - 1; column >= 0; column--)
                    {
                        int w = Math.Min(Tile, width - (column * Tile)), h = Math.Min(Tile, height - (row * Tile));
                        double[] samples = new double[w * h * bands];

                        for (int y = 0; y < h; y++)
                        {
                            for (int x = 0; x < w; x++)
                            {
                                for (int b = 0; b < bands; b++)
                                {
                                    samples[(((y * w) + x) * bands) + b] = Value((column * Tile) + x, (row * Tile) + y, b);
                                }
                            }
                        }

                        writer.WriteTile(column, row, new CoverageWindow(w, h, bands, samples));
                    }
                }

                writer.Finish();
            }

            using TiffCoverageReader reader = TiffCoverageReader.Open(path);

            Assert.Equal(srid, reader.Info.Srid);
            Assert.Equal(width, reader.Info.Width);
            Assert.Equal(height, reader.Info.Height);
            Assert.Equal(bands, reader.Info.Bands.Count);
            Assert.Equal(kind, reader.Info.Bands[0].Kind);
            Assert.Equal(500000, reader.Info.Extent.MinX, 6);
            Assert.Equal(4400000, reader.Info.Extent.MaxY, 6);
            Assert.Equal(500000 + (width * 2), reader.Info.Extent.MaxX, 6);

            if (kind == SampleKind.Real32)
            {
                Assert.True(reader.Info.Bands[0].NoData is { } nd && double.IsNaN(nd));
            }
            else
            {
                Assert.Equal(255, reader.Info.Bands[0].NoData);
            }

            CoverageWindow read = await reader.ReadAsync(0, 0, 0, width, height, CancellationToken.None);

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    for (int b = 0; b < bands; b++)
                    {
                        Assert.Equal(Value(x, y, b), read.At(x, y, b), 4);
                    }
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_value_nothing_was_worked_out_for_is_written_as_the_no_data_value()
    {
        string path = Path.Combine(Path.GetTempPath(), $"graticula-tiled-{Guid.NewGuid():N}.tif");

        try
        {
            await using (FileStream file = new(path, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                TiledGeoTiffWriter writer = new(file, 16, 16, 1, SampleKind.Real32, 16, 0, 0, 1, 1, 3857, false, float.MinValue);
                double[] samples = new double[256];
                samples[17] = double.NaN;
                writer.WriteTile(0, 0, new CoverageWindow(16, 16, 1, samples));
                writer.Finish();
            }

            using TiffCoverageReader reader = TiffCoverageReader.Open(path);
            Assert.Equal(float.MinValue, reader.Info.Bands[0].NoData);
            CoverageWindow read = await reader.ReadAsync(0, 0, 0, 16, 16, CancellationToken.None);
            Assert.Equal(float.MinValue, read.At(1, 1, 0));
            Assert.Equal(0, read.At(0, 0, 0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_tile_missing_at_the_end_is_refused_rather_than_written_as_zero()
    {
        using MemoryStream file = new();
        TiledGeoTiffWriter writer = new(file, 32, 16, 1, SampleKind.Real32, 16, 0, 0, 1, 1, 3857, false, null);
        writer.WriteTile(0, 0, new CoverageWindow(16, 16, 1, new double[256]));

        Assert.Throws<InvalidOperationException>(writer.Finish);
    }
}
