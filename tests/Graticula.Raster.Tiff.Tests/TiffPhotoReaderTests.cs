using System;
using System.IO;
using BitMiracle.LibTiff.Classic;
using Graticula.Coverages;
using Graticula.Raster.Tiff;
using Xunit;

namespace Graticula.Raster.Tiff.Tests;

/// <summary>ADR-374: a TIFF photograph and a depth picture are read without a place on the ground.</summary>
public sealed class TiffPhotoReaderTests
{
    private static string Written(int width, int height, int bits, int samples, SampleFormat format, Func<int, byte[]> row)
    {
        string path = Path.Combine(Path.GetTempPath(), $"photo-{Guid.NewGuid():N}.tif");
        using BitMiracle.LibTiff.Classic.Tiff tiff = BitMiracle.LibTiff.Classic.Tiff.Open(path, "w");
        tiff.SetField(TiffTag.IMAGEWIDTH, width);
        tiff.SetField(TiffTag.IMAGELENGTH, height);
        tiff.SetField(TiffTag.BITSPERSAMPLE, bits);
        tiff.SetField(TiffTag.SAMPLESPERPIXEL, samples);
        tiff.SetField(TiffTag.SAMPLEFORMAT, format);
        tiff.SetField(TiffTag.PHOTOMETRIC, samples == 3 ? Photometric.RGB : Photometric.MINISBLACK);
        tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tiff.SetField(TiffTag.ROWSPERSTRIP, 1);

        for (int y = 0; y < height; y++)
        {
            tiff.WriteScanline(row(y), y);
        }

        return path;
    }

    [Fact]
    public void A_photograph_is_read_no_larger_than_asked_and_the_right_way_up()
    {
        string path = Written(40, 20, 8, 3, SampleFormat.UINT, y =>
        {
            byte[] line = new byte[120];
            for (int x = 0; x < 40; x++)
            {
                line[(x * 3) + (y < 10 ? 0 : 2)] = 255;
            }

            return line;
        });

        try
        {
            Photo photo = new TiffPhotoReader().Read(path, 10);
            Assert.Equal((10, 5), (photo.Width, photo.Height));
            Assert.Equal(255, photo.Pixels[0].R);
            Assert.Equal(255, photo.Pixels[^1].B);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_depth_picture_gives_its_distances_in_metres()
    {
        string path = Written(4, 2, 32, 1, SampleFormat.IEEEFP, y =>
        {
            byte[] line = new byte[16];
            Buffer.BlockCopy(new[] { 1.5f, 2f, (y * 10f) + 3, float.NaN }, 0, line, 0, 16);
            return line;
        });

        try
        {
            DepthPicture depth = new TiffPhotoReader().ReadDepth(path, 1024);
            Assert.Equal((4, 2), (depth.Width, depth.Height));
            Assert.Equal([1.5f, 2f, 3f], depth.Metres[..3]);
            Assert.Equal(13f, depth.Metres[6]);
            Assert.True(float.IsNaN(depth.Metres[3]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_that_is_not_a_TIFF_is_refused()
    {
        string path = Path.GetTempFileName();

        try
        {
            File.WriteAllText(path, "not a picture");
            Assert.Throws<InvalidDataException>(() => new TiffPhotoReader().Read(path, 10));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
