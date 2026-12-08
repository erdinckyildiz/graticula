using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Graticula.Coverages;

/// <summary>
/// Writes a GeoTIFF tile by tile onto a stream — ADR-325 §5.6: a raster analysis result, which is larger than memory
/// should hold at once, written as its blocks are computed.
/// </summary>
/// <remarks>
/// <para>
/// <b>Written here, beside <see cref="GeoTiffWriter"/>, for its reason</b>: what is written is small and fixed — square
/// tiles, interleaved by pixel, deflate-compressed, the three GeoTIFF tags a reader needs to place it and GDAL's
/// no-data tag. The tiles go out as they come; only their offsets and lengths are kept, and the directory that names
/// them is written last, its address patched into the header.
/// </para>
/// <para>
/// <b>Classic TIFF, so 4 GB.</b> A result past that is refused by <see cref="WriteTile"/> rather than written with
/// offsets that wrap: ADR-325's output ceiling keeps a 32-bit result well under it even uncompressed.
/// </para>
/// </remarks>
public sealed class TiledGeoTiffWriter
{
    private readonly Stream _stream;
    private readonly int _width;
    private readonly int _height;
    private readonly int _bands;
    private readonly SampleKind _kind;
    private readonly int _tile;
    private readonly int _bytes;
    private readonly ushort _format;
    private readonly double _minX;
    private readonly double _maxY;
    private readonly double _pixelWidth;
    private readonly double _pixelHeight;
    private readonly int _srid;
    private readonly bool _geographic;
    private readonly double? _noData;
    private readonly uint[] _offsets;
    private readonly uint[] _lengths;
    private readonly long _start;
    private bool _finished;

    /// <summary>Starts a file: writes its header, with the directory's address to be filled in by <see cref="Finish"/>.</summary>
    /// <param name="stream">Where it is written: writable and seekable, positioned where the file starts.</param>
    /// <param name="width">Its width in pixels.</param>
    /// <param name="height">Its height in pixels.</param>
    /// <param name="bands">Values a pixel.</param>
    /// <param name="kind">The type each value is written as.</param>
    /// <param name="tileSize">A tile's side in pixels: a multiple of 16, as TIFF asks.</param>
    /// <param name="minX">The ground X of the left edge.</param>
    /// <param name="maxY">The ground Y of the top edge.</param>
    /// <param name="pixelWidth">A pixel's width in ground units.</param>
    /// <param name="pixelHeight">A pixel's height in ground units, positive.</param>
    /// <param name="srid">The EPSG code of the ground.</param>
    /// <param name="geographic">Whether that code is a geographic system rather than a projected one.</param>
    /// <param name="noData">The value that means nothing was measured, or null.</param>
    public TiledGeoTiffWriter(
        Stream stream,
        int width,
        int height,
        int bands,
        SampleKind kind,
        int tileSize,
        double minX,
        double maxY,
        double pixelWidth,
        double pixelHeight,
        int srid,
        bool geographic,
        double? noData)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bands);

        if (tileSize <= 0 || tileSize % 16 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tileSize), tileSize, "A TIFF tile's side is a multiple of 16.");
        }

        if (srid is <= 0 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(srid), srid, "A GeoTIFF carries an EPSG code of at most 65535.");
        }

        if (!stream.CanSeek || !stream.CanWrite)
        {
            throw new ArgumentException("The directory is written last and its address patched in: the stream must seek.", nameof(stream));
        }

        _stream = stream;
        _width = width;
        _height = height;
        _bands = bands;
        _kind = kind;
        _tile = tileSize;
        (_bytes, _format) = Layout(kind);
        _minX = minX;
        _maxY = maxY;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        _srid = srid;
        _geographic = geographic;
        _noData = noData;
        _offsets = new uint[TilesAcross * TilesDown];
        _lengths = new uint[_offsets.Length];
        _start = stream.Position;

        Span<byte> header = stackalloc byte[8];
        "II"u8.CopyTo(header);
        BitConverter.TryWriteBytes(header[2..], (ushort)42);
        BitConverter.TryWriteBytes(header[4..], 0u);
        stream.Write(header);
    }

    /// <summary>How many tiles across.</summary>
    public int TilesAcross => (_width + _tile - 1) / _tile;

    /// <summary>How many tiles down.</summary>
    public int TilesDown => (_height + _tile - 1) / _tile;

    /// <summary>Writes one tile. Tiles may come in any order; each is written once.</summary>
    /// <param name="column">The tile's column, from the left.</param>
    /// <param name="row">The tile's row, from the top.</param>
    /// <param name="window">
    /// Its values, band-interleaved by pixel: as wide and high as the tile, or smaller at the right and bottom edges,
    /// where the rest of the tile is filled with no value.
    /// </param>
    public void WriteTile(int column, int row, CoverageWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ObjectDisposedException.ThrowIf(_finished, this);

        if (column < 0 || column >= TilesAcross || row < 0 || row >= TilesDown)
        {
            throw new ArgumentOutOfRangeException(nameof(column), $"There is no tile {column}, {row}.");
        }

        if (window.Bands != _bands || window.Width > _tile || window.Height > _tile)
        {
            throw new ArgumentException("A tile is at most the tile's side and has the file's bands.", nameof(window));
        }

        int index = (row * TilesAcross) + column;

        if (_lengths[index] != 0)
        {
            throw new InvalidOperationException($"Tile {column}, {row} was already written.");
        }

        double fill = _noData ?? 0;
        byte[] raw = new byte[_tile * _tile * _bands * _bytes];

        for (int y = 0; y < _tile; y++)
        {
            for (int x = 0; x < _tile; x++)
            {
                for (int b = 0; b < _bands; b++)
                {
                    double v = x < window.Width && y < window.Height ? window.Samples[(((y * window.Width) + x) * _bands) + b] : fill;
                    Put(raw.AsSpan(((((y * _tile) + x) * _bands) + b) * _bytes, _bytes), v);
                }
            }
        }

        using MemoryStream packed = new();

        using (ZLibStream deflate = new(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(raw);
        }

        long at = _stream.Position - _start;

        if (at + packed.Length > uint.MaxValue)
        {
            throw new InvalidDataException("The result would pass 4 GB, which a classic TIFF cannot address.");
        }

        _offsets[index] = (uint)at;
        _lengths[index] = (uint)packed.Length;
        packed.Position = 0;
        packed.CopyTo(_stream);
    }

    /// <summary>Writes the directory and patches its address into the header. Every tile must have been written.</summary>
    public void Finish()
    {
        ObjectDisposedException.ThrowIf(_finished, this);

        if (Array.IndexOf(_lengths, 0u) is var missing and >= 0)
        {
            throw new InvalidOperationException($"Tile {missing % TilesAcross}, {missing / TilesAcross} was never written.");
        }

        _finished = true;

        // The extra data the directory points at, then the directory, each aligned to a word.
        using MemoryStream extra = new();
        using BinaryWriter e = new(extra);
        long baseAt = Align(_stream.Position - _start);

        long Here() => baseAt + extra.Position;

        uint Put16(IReadOnlyList<ushort> values)
        {
            uint at = (uint)Here();
            foreach (ushort v in values) e.Write(v);
            Pad(e);
            return at;
        }

        uint Put32(IReadOnlyList<uint> values)
        {
            uint at = (uint)Here();
            foreach (uint v in values) e.Write(v);
            Pad(e);
            return at;
        }

        uint PutDoubles(IReadOnlyList<double> values)
        {
            uint at = (uint)Here();
            foreach (double v in values) e.Write(v);
            return at;
        }

        ushort bits = (ushort)(_bytes * 8);
        ushort[] bitsPerSample = [.. System.Linq.Enumerable.Repeat(bits, _bands)];
        ushort[] sampleFormat = [.. System.Linq.Enumerable.Repeat(_format, _bands)];
        ushort[] keys =
        [
            1, 1, 0, 3,
            1024, 0, 1, _geographic ? (ushort)2 : (ushort)1,
            1025, 0, 1, 1,
            _geographic ? (ushort)2048 : (ushort)3072, 0, 1, (ushort)_srid,
        ];
        byte[] nodataText = _noData is { } nd
            ? Encoding.ASCII.GetBytes((double.IsNaN(nd) ? "nan" : nd.ToString("R", CultureInfo.InvariantCulture)) + "\0")
            : [];
        int extraSamples = _bands - 1;

        uint bitsAt = _bands > 2 ? Put16(bitsPerSample) : 0;
        uint formatAt = _bands > 2 ? Put16(sampleFormat) : 0;
        uint extraAt = extraSamples > 2 ? Put16(new ushort[extraSamples]) : 0;
        uint offsetsAt = _offsets.Length > 1 ? Put32(_offsets) : _offsets[0];
        uint lengthsAt = _lengths.Length > 1 ? Put32(_lengths) : _lengths[0];
        uint scaleAt = PutDoubles([_pixelWidth, _pixelHeight, 0]);
        uint tieAt = PutDoubles([0, 0, 0, _minX, _maxY, 0]);
        uint keysAt = Put16(keys);
        uint nodataAt = (uint)Here();
        e.Write(nodataText);
        Pad(e);
        e.Flush();

        List<(ushort Tag, ushort Type, uint Count, uint Value)> tags =
        [
            (256, 4, 1, (uint)_width),
            (257, 4, 1, (uint)_height),
            (258, 3, (uint)_bands, _bands == 1 ? bits : _bands == 2 ? (uint)(bits | (bits << 16)) : bitsAt),
            (259, 3, 1, 8),
            (262, 3, 1, 1),
            (277, 3, 1, (uint)_bands),
            (284, 3, 1, 1),
            (322, 4, 1, (uint)_tile),
            (323, 4, 1, (uint)_tile),
            (324, 4, (uint)_offsets.Length, offsetsAt),
            (325, 4, (uint)_lengths.Length, lengthsAt),
        ];

        if (extraSamples > 0)
        {
            tags.Add((338, 3, (uint)extraSamples, extraSamples <= 2 ? 0 : extraAt));
        }

        tags.AddRange(
        [
            (339, 3, (uint)_bands, _bands == 1 ? _format : _bands == 2 ? (uint)(_format | (_format << 16)) : formatAt),
            (33550, 12, 3, scaleAt),
            (33922, 12, 6, tieAt),
            (34735, 3, (uint)keys.Length, keysAt),
        ]);

        if (nodataText.Length > 0)
        {
            tags.Add((42113, 2, (uint)nodataText.Length, nodataText.Length <= 4 ? Inline(nodataText) : nodataAt));
        }

        long directoryAt = baseAt + extra.Length;

        if (directoryAt + 2 + (tags.Count * 12) + 4 > uint.MaxValue)
        {
            throw new InvalidDataException("The result would pass 4 GB, which a classic TIFF cannot address.");
        }

        using BinaryWriter w = new(_stream, Encoding.ASCII, leaveOpen: true);

        while (_stream.Position - _start < baseAt)
        {
            w.Write((byte)0);
        }

        extra.Position = 0;
        extra.CopyTo(_stream);
        w.Write((ushort)tags.Count);

        foreach ((ushort tag, ushort type, uint count, uint value) in tags)
        {
            w.Write(tag);
            w.Write(type);
            w.Write(count);

            if (type == 3 && count == 1)
            {
                w.Write((ushort)value);
                w.Write((ushort)0);
            }
            else
            {
                w.Write(value);
            }
        }

        w.Write(0u);
        w.Flush();

        long end = _stream.Position;
        _stream.Position = _start + 4;
        w.Write((uint)directoryAt);
        w.Flush();
        _stream.Position = end;
    }

    private void Put(Span<byte> at, double v)
    {
        // A value nothing could be worked out for is written as the file's no-data value, when it has one that is a number.
        if (double.IsNaN(v) && _noData is { } absent && !double.IsNaN(absent))
        {
            v = absent;
        }

        switch (_kind)
        {
            case SampleKind.Unsigned8: at[0] = double.IsNaN(v) ? (byte)0 : (byte)Math.Clamp(Math.Round(v), 0, 255); break;
            case SampleKind.Signed16: BitConverter.TryWriteBytes(at, double.IsNaN(v) ? (short)0 : (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue)); break;
            case SampleKind.Unsigned16: BitConverter.TryWriteBytes(at, double.IsNaN(v) ? (ushort)0 : (ushort)Math.Clamp(Math.Round(v), 0, ushort.MaxValue)); break;
            case SampleKind.Signed32: BitConverter.TryWriteBytes(at, double.IsNaN(v) ? 0 : (int)Math.Clamp(Math.Round(v), int.MinValue, int.MaxValue)); break;
            case SampleKind.Real32: BitConverter.TryWriteBytes(at, (float)v); break;
            default: BitConverter.TryWriteBytes(at, v); break;
        }
    }

    private static (int Bytes, ushort Format) Layout(SampleKind kind) => kind switch
    {
        SampleKind.Unsigned8 => (1, 1),
        SampleKind.Signed16 => (2, 2),
        SampleKind.Unsigned16 => (2, 1),
        SampleKind.Signed32 => (4, 2),
        SampleKind.Real32 => (4, 3),
        _ => (8, 3),
    };

    private static long Align(long at) => (at + 7) & ~7L;

    private static void Pad(BinaryWriter w)
    {
        while (w.BaseStream.Position % 4 != 0)
        {
            w.Write((byte)0);
        }
    }

    private static uint Inline(byte[] text)
    {
        byte[] four = new byte[4];
        text.CopyTo(four, 0);
        return BitConverter.ToUInt32(four);
    }
}
