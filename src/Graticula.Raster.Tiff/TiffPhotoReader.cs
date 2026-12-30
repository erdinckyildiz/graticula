using System;
using System.IO;
using BitMiracle.LibTiff.Classic;
using Graticula.Cartography;
using Graticula.Coverages;

namespace Graticula.Raster.Tiff;

/// <summary>Photographs and depth pictures from a TIFF — ADR-374.</summary>
public sealed class TiffPhotoReader : IPhotoReader
{
    /// <summary>The most pixels one picture is decoded to in memory.</summary>
    private const long MostPixels = 80_000_000;

    /// <inheritdoc/>
    public Photo Read(string path, int most)
    {
        using BitMiracle.LibTiff.Classic.Tiff tiff = Open(path);
        (int width, int height) = Choose(tiff, most);
        int[] raster = new int[width * height];

        if (!tiff.ReadRGBAImageOriented(width, height, raster, Orientation.TOPLEFT))
        {
            throw new InvalidDataException("The TIFF's compression or pixel type is not one this server reads.");
        }

        (int w, int h) = Fit(width, height, most);
        Rgba[] pixels = new Rgba[w * h];

        // The mean of the pixels under each: a photograph drawn from one pixel in ten shimmers.
        for (int y = 0; y < h; y++)
        {
            int top = (int)((long)y * height / h), bottom = Math.Max(top + 1, (int)((long)(y + 1) * height / h));

            for (int x = 0; x < w; x++)
            {
                int left = (int)((long)x * width / w), right = Math.Max(left + 1, (int)((long)(x + 1) * width / w));
                long r = 0, g = 0, b = 0, a = 0, n = 0;

                for (int j = top; j < bottom; j++)
                {
                    for (int i = left; i < right; i++)
                    {
                        int pixel = raster[(j * width) + i];
                        r += BitMiracle.LibTiff.Classic.Tiff.GetR(pixel);
                        g += BitMiracle.LibTiff.Classic.Tiff.GetG(pixel);
                        b += BitMiracle.LibTiff.Classic.Tiff.GetB(pixel);
                        a += BitMiracle.LibTiff.Classic.Tiff.GetA(pixel);
                        n++;
                    }
                }

                pixels[(y * w) + x] = new Rgba((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
            }
        }

        return new Photo(w, h, pixels);
    }

    /// <inheritdoc/>
    public DepthPicture ReadDepth(string path, int most)
    {
        using BitMiracle.LibTiff.Classic.Tiff tiff = Open(path);
        (int width, int height) = Choose(tiff, most);
        int bits = Field(tiff, TiffTag.BITSPERSAMPLE, 1);
        int bands = Field(tiff, TiffTag.SAMPLESPERPIXEL, 1);
        SampleFormat format = (SampleFormat)Field(tiff, TiffTag.SAMPLEFORMAT, (int)SampleFormat.UINT);

        if (bands != 1 || !((format == SampleFormat.IEEEFP && bits is 32 or 64) || (format is SampleFormat.UINT or SampleFormat.INT && bits is 16 or 32)))
        {
            throw new InvalidDataException("A depth picture has one band of 16 or 32 bit whole numbers, or of 32 or 64 bit floating point numbers.");
        }

        double none = tiff.GetField((TiffTag)42113) is { Length: > 1 } said
            && double.TryParse(said[1].ToString().TrimEnd('\0'), System.Globalization.CultureInfo.InvariantCulture, out double declared)
                ? declared : double.NaN;

        (int w, int h) = Fit(width, height, most);
        float[] metres = new float[w * h];
        int bytes = bits / 8;

        bool tiled = tiff.IsTiled();
        int across = tiled ? Field(tiff, TiffTag.TILEWIDTH, width) : width;
        int down = tiled ? Field(tiff, TiffTag.TILELENGTH, height) : Math.Min(height, Math.Max(1, Field(tiff, TiffTag.ROWSPERSTRIP, height)));
        byte[] part = new byte[tiled ? tiff.TileSize() : tiff.StripSize()];
        int held = -1;

        for (int y = 0; y < h; y++)
        {
            int row = (int)((long)y * height / h);

            for (int x = 0; x < w; x++)
            {
                int column = (int)((long)x * width / w);
                int index = tiled ? tiff.ComputeTile(column, row, 0, 0) : tiff.ComputeStrip(row, 0);

                if (index != held)
                {
                    held = index;
                    Array.Clear(part);
                    int read = tiled ? tiff.ReadEncodedTile(index, part, 0, part.Length) : tiff.ReadEncodedStrip(index, part, 0, part.Length);

                    if (read < 0)
                    {
                        throw new InvalidDataException("The depth picture could not be read.");
                    }
                }

                int at = (((row % down) * across) + (column % across)) * bytes;
                double value = (format, bits) switch
                {
                    (SampleFormat.IEEEFP, 32) => BitConverter.ToSingle(part, at),
                    (SampleFormat.IEEEFP, _) => BitConverter.ToDouble(part, at),
                    (SampleFormat.INT, 16) => BitConverter.ToInt16(part, at),
                    (SampleFormat.INT, _) => BitConverter.ToInt32(part, at),
                    (_, 16) => BitConverter.ToUInt16(part, at),
                    _ => BitConverter.ToUInt32(part, at),
                };

                metres[(y * w) + x] = value > 0 && value != none && double.IsFinite(value) ? (float)value : float.NaN;
            }
        }

        return new DepthPicture(w, h, metres);
    }

    private static BitMiracle.LibTiff.Classic.Tiff Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        BitMiracle.LibTiff.Classic.Tiff.SetErrorHandler(new TiffCoverageReader.Quiet());
        return BitMiracle.LibTiff.Classic.Tiff.Open(path, "r") ?? throw new InvalidDataException("The file is not a TIFF.");
    }

    /// <summary>Turns to the smallest page of the same picture that is at least as large as asked, or to the largest.</summary>
    private static (int Width, int Height) Choose(BitMiracle.LibTiff.Classic.Tiff tiff, int most)
    {
        int width = Field(tiff, TiffTag.IMAGEWIDTH, 0), height = Field(tiff, TiffTag.IMAGELENGTH, 0);

        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The TIFF does not say how large it is.");
        }

        short chosen = 0, pages = tiff.NumberOfDirectories();
        (int Width, int Height) best = (width, height);

        for (short page = 1; page < pages; page++)
        {
            if (!tiff.SetDirectory(page))
            {
                break;
            }

            int w = Field(tiff, TiffTag.IMAGEWIDTH, 0), h = Field(tiff, TiffTag.IMAGELENGTH, 0);
            bool mask = (Field(tiff, TiffTag.SUBFILETYPE, 0) & (int)FileType.MASK) != 0;

            // An overview has the picture's own proportions; a page that has not is another picture.
            if (!mask && Math.Max(w, h) >= most && w < best.Width
                && Math.Abs(((double)w / Math.Max(1, h)) - ((double)width / height)) < 0.05)
            {
                (chosen, best) = (page, (w, h));
            }
        }

        tiff.SetDirectory(chosen);

        return (long)best.Width * best.Height <= MostPixels
            ? best
            : throw new InvalidDataException(
                $"The picture is {best.Width} by {best.Height} pixels and has no overview. One larger than {MostPixels / 1_000_000} "
                + "million pixels needs overviews: save it as a cloud optimized GeoTIFF.");
    }

    private static (int Width, int Height) Fit(int width, int height, int most)
    {
        double by = Math.Min(1, (double)most / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * by)), Math.Max(1, (int)Math.Round(height * by)));
    }

    private static int Field(BitMiracle.LibTiff.Classic.Tiff tiff, TiffTag tag, int otherwise) =>
        tiff.GetField(tag) is { Length: > 0 } value ? value[0].ToInt() : otherwise;
}
