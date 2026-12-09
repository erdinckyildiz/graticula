using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Graticula.Features;

namespace Graticula.Host;

/// <summary>
/// The minimal EXIF reader behind <see cref="IExifReader"/> — D-462. A JPEG's first APP1 segment that starts
/// <c>Exif\0\0</c>, its TIFF header, IFD0, the Exif sub-IFD and the GPS IFD, and of those only the tags listed below.
/// </summary>
/// <remarks>
/// <para>
/// <b>The layout is the published one</b>: JPEG markers and segment lengths (ITU-T T.81 Annex B), the APP1 Exif
/// segment and its TIFF structure — byte order, IFD entries of tag, type, count and value-or-offset, offsets from the TIFF
/// header — and the tag numbers, from the Exif 2.32 specification (CIPA DC-008,
/// <see href="https://www.cipa.jp/std/documents/download_e.html?DC-008-Translation-2019-E"/>). Nothing else is read:
/// no maker notes, no thumbnails, no XMP.
/// </para>
/// <para>
/// <b>The group names are <c>INFERRED</c></b>: ArcGIS's reference says <c>exifInfo</c> is an array of
/// <c>{name, tags: [{name, description, value}]}</c> (Maps SDK <c>ExifInfo</c> and <c>ExifTag</c>) and names no group;
/// these are the names the EXIF directories are commonly given (<c>Exif IFD0</c>, <c>Exif SubIFD</c>, <c>GPS</c>).
/// A GPS latitude or longitude's value is signed decimal degrees, its reference applied (<c>INFERRED</c>).
/// </para>
/// <para>
/// <b>Bounded</b>: it reads only the bytes it is given, at most <see cref="HeadBytes"/>, and an offset outside them or
/// a loop of IFDs ends the reading rather than throwing.
/// </para>
/// </remarks>
internal sealed class JpegExifReader : IExifReader
{
    /// <summary>One instance; it holds nothing.</summary>
    public static readonly JpegExifReader Instance = new();

    /// <summary>An APP1 segment is at most 64 KB, and it comes after at most a few small segments.</summary>
    public int HeadBytes => 128 * 1024;

    private static readonly Dictionary<ushort, string> Ifd0Tags = new()
    {
        [0x010E] = "ImageDescription", [0x010F] = "Make", [0x0110] = "Model", [0x0112] = "Orientation",
        [0x011A] = "XResolution", [0x011B] = "YResolution", [0x0128] = "ResolutionUnit", [0x0131] = "Software",
        [0x0132] = "DateTime", [0x013B] = "Artist", [0x8298] = "Copyright",
    };

    private static readonly Dictionary<ushort, string> ExifTags = new()
    {
        [0x829A] = "ExposureTime", [0x829D] = "FNumber", [0x8827] = "ISOSpeedRatings", [0x9003] = "DateTimeOriginal",
        [0x9004] = "DateTimeDigitized", [0x9010] = "OffsetTime", [0x9011] = "OffsetTimeOriginal", [0x920A] = "FocalLength",
        [0xA002] = "PixelXDimension", [0xA003] = "PixelYDimension", [0xA405] = "FocalLengthIn35mmFilm",
        [0xA434] = "LensModel",
    };

    private static readonly Dictionary<ushort, string> GpsTags = new()
    {
        [0x0001] = "GPSLatitudeRef", [0x0002] = "GPSLatitude", [0x0003] = "GPSLongitudeRef", [0x0004] = "GPSLongitude",
        [0x0005] = "GPSAltitudeRef", [0x0006] = "GPSAltitude", [0x0007] = "GPSTimeStamp", [0x0010] = "GPSImgDirectionRef",
        [0x0011] = "GPSImgDirection", [0x001D] = "GPSDateStamp",
    };

    /// <inheritdoc/>
    public IReadOnlyList<ExifGroup>? Read(ReadOnlySpan<byte> head)
    {
        if (Tiff(head) is not { } tiff)
        {
            return null;
        }

        try
        {
            return ReadTiff(tiff);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A length that runs past the bytes given: what was read before it is not trusted either.
            return null;
        }
    }

    /// <summary>The TIFF structure inside a JPEG's Exif APP1 segment, or empty when there is none in the bytes given.</summary>
    private static byte[]? Tiff(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        int at = 2;
        while (at + 4 <= jpeg.Length)
        {
            if (jpeg[at] != 0xFF)
            {
                return null;
            }

            byte marker = jpeg[at + 1];
            if (marker == 0xFF)
            {
                at++; // fill byte
                continue;
            }

            // Start of scan or end of image: no Exif came before the picture.
            if (marker is 0xDA or 0xD9)
            {
                return null;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 2)..]);
            if (length < 2 || at + 2 + length > jpeg.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> body = jpeg.Slice(at + 4, length - 2);
            if (marker == 0xE1 && body.Length > 14 && body[..6].SequenceEqual("Exif\0\0"u8))
            {
                return body[6..].ToArray();
            }

            at += 2 + length;
        }

        return null;
    }

    private static List<ExifGroup>? ReadTiff(byte[] tiff)
    {
        bool little;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I')
        {
            little = true;
        }
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M')
        {
            little = false;
        }
        else
        {
            return null;
        }

        Reader r = new(tiff, little);
        if (r.U16(2) != 42)
        {
            return null;
        }

        List<ExifGroup> groups = [];
        HashSet<long> seen = [];
        (List<ExifTag> ifd0, long exifAt, long gpsAt) = Ifd(r, r.U32(4), Ifd0Tags, seen);
        if (ifd0.Count > 0)
        {
            groups.Add(new ExifGroup("Exif IFD0", ifd0));
        }

        if (exifAt > 0)
        {
            (List<ExifTag> exif, _, _) = Ifd(r, exifAt, ExifTags, seen);
            if (exif.Count > 0)
            {
                groups.Add(new ExifGroup("Exif SubIFD", exif));
            }
        }

        if (gpsAt > 0)
        {
            (List<ExifTag> gps, _, _) = Ifd(r, gpsAt, GpsTags, seen);
            if (gps.Count > 0)
            {
                groups.Add(new ExifGroup("GPS", Signed(gps)));
            }
        }

        return groups.Count > 0 ? groups : null;
    }

    /// <summary>One IFD's wanted tags, and the offsets of the Exif and GPS IFDs it points to.</summary>
    private static (List<ExifTag> Tags, long ExifAt, long GpsAt) Ifd(Reader r, long at, Dictionary<ushort, string> wanted, HashSet<long> seen)
    {
        List<ExifTag> tags = [];
        long exifAt = 0, gpsAt = 0;
        if (at < 8 || at + 2 > r.Length || !seen.Add(at))
        {
            return (tags, 0, 0);
        }

        int count = r.U16(at);
        for (int i = 0; i < count; i++)
        {
            long entry = at + 2 + (12L * i);
            if (entry + 12 > r.Length)
            {
                break;
            }

            ushort tag = r.U16(entry);
            ushort type = r.U16(entry + 2);
            long n = r.U32(entry + 4);

            if (tag == 0x8769)
            {
                exifAt = r.U32(entry + 8);
                continue;
            }

            if (tag == 0x8825)
            {
                gpsAt = r.U32(entry + 8);
                continue;
            }

            if (!wanted.TryGetValue(tag, out string? name) || Value(r, type, n, entry + 8) is not { } value)
            {
                continue;
            }

            tags.Add(new ExifTag(name, Describe(name, value), value));
        }

        return (tags, exifAt, gpsAt);
    }

    /// <summary>A tag's value: ASCII as text, one integer as a long, one rational as a double, several as an array.</summary>
    private static object? Value(Reader r, ushort type, long count, long field)
    {
        int size = type switch { 1 or 2 or 7 => 1, 3 => 2, 4 or 9 => 4, 5 or 10 => 8, _ => 0 };
        if (size == 0 || count <= 0 || count > 4096)
        {
            return null;
        }

        long bytes = size * count;
        long at = bytes <= 4 ? field : r.U32(field);
        if (at < 0 || at + bytes > r.Length)
        {
            return null;
        }

        if (type == 2)
        {
            string text = Encoding.ASCII.GetString(r.Bytes, (int)at, (int)count).TrimEnd('\0', ' ');
            return text.Length == 0 ? null : text;
        }

        if (type == 7)
        {
            // UNDEFINED is read only where it is text in practice (none of the tags read is); its bytes are skipped.
            return null;
        }

        object[] values = new object[count];
        for (int i = 0; i < count; i++)
        {
            long p = at + (size * i);
            // Each arm boxed as itself: a switch whose arms are long and double would make every one a double.
            values[i] = type switch
            {
                1 => (object)(long)r.Bytes[p],
                3 => (long)r.U16(p),
                4 => (long)r.U32(p),
                9 => (long)(int)r.U32(p),
                5 => r.U32(p + 4) == 0 ? 0d : r.U32(p) / (double)r.U32(p + 4),
                _ => (int)r.U32(p + 4) == 0 ? 0d : (int)r.U32(p) / (double)(int)r.U32(p + 4),
            };
        }

        return count == 1 ? values[0] : values;
    }

    /// <summary>The GPS group with its latitude and longitude as signed decimal degrees, their references applied.</summary>
    private static List<ExifTag> Signed(List<ExifTag> gps)
    {
        string? latRef = gps.Find(t => t.Name == "GPSLatitudeRef")?.Value as string;
        string? lonRef = gps.Find(t => t.Name == "GPSLongitudeRef")?.Value as string;
        List<ExifTag> signed = [];
        foreach (ExifTag tag in gps)
        {
            if (tag.Name is "GPSLatitude" or "GPSLongitude" && tag.Value is object[] { Length: 3 } dms
                && dms[0] is double d && dms[1] is double m && dms[2] is double s)
            {
                double degrees = d + (m / 60) + (s / 3600);
                bool negative = tag.Name == "GPSLatitude" ? latRef == "S" : lonRef == "W";
                degrees = negative ? -degrees : degrees;
                string described = string.Create(CultureInfo.InvariantCulture,
                    $"{d:0}° {m:0}' {s:0.##}\" {(tag.Name == "GPSLatitude" ? latRef : lonRef)}").TrimEnd();
                signed.Add(new ExifTag(tag.Name, described, Math.Round(degrees, 8)));
                continue;
            }

            signed.Add(tag);
        }

        return signed;
    }

    private static string Describe(string name, object value) => value switch
    {
        string text => text,
        double number when name == "ExposureTime" && number > 0 && number < 1 =>
            string.Create(CultureInfo.InvariantCulture, $"1/{Math.Round(1 / number):0} sec"),
        double number when name == "FNumber" => string.Create(CultureInfo.InvariantCulture, $"f/{number:0.0}"),
        double number when name is "FocalLength" => string.Create(CultureInfo.InvariantCulture, $"{number:0.#} mm"),
        double number => number.ToString("0.####", CultureInfo.InvariantCulture),
        long whole when name == "Orientation" => whole switch
        {
            1 => "Top, left side (Horizontal / normal)",
            3 => "Bottom, right side (Rotate 180)",
            6 => "Right side, top (Rotate 90 CW)",
            8 => "Left side, bottom (Rotate 270 CW)",
            _ => whole.ToString(CultureInfo.InvariantCulture),
        },
        long whole => whole.ToString(CultureInfo.InvariantCulture),
        object[] many => string.Join(" ", Array.ConvertAll(many, v => Convert.ToString(v, CultureInfo.InvariantCulture))),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>The TIFF bytes in their byte order.</summary>
    private sealed class Reader(byte[] bytes, bool little)
    {
        public byte[] Bytes { get; } = bytes;

        public long Length => Bytes.Length;

        public ushort U16(long at) => little
            ? BinaryPrimitives.ReadUInt16LittleEndian(Bytes.AsSpan((int)at, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan((int)at, 2));

        public uint U32(long at) => little
            ? BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan((int)at, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan((int)at, 4));
    }
}
