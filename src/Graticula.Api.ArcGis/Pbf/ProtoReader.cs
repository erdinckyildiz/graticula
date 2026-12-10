using System;
using System.Buffers.Binary;

namespace Graticula.Api.ArcGis.Pbf;

/// <summary>
/// The part of the Protocol Buffers wire format a geodatabase's contingent values need, read by hand — the
/// counterpart of <see cref="ProtoBuffer"/>, for the same reason: the format is public and small.
/// </summary>
/// <remarks>
/// <b>Every read is bounded by the bytes given</b>, and a field that runs past them, a varint longer than ten
/// bytes or a wire type the format does not define throws <see cref="FormatException"/>: the bytes come from an
/// archive somebody uploaded, so a short read is the archive's fault and never an index out of range here.
/// </remarks>
internal ref struct ProtoReader
{
    private readonly ReadOnlySpan<byte> _bytes;
    private int _at;

    /// <summary>Reads these bytes from the start.</summary>
    /// <param name="bytes">One message's bytes.</param>
    public ProtoReader(ReadOnlySpan<byte> bytes)
    {
        _bytes = bytes;
        _at = 0;
    }

    /// <summary>Whether every byte is read.</summary>
    public readonly bool AtEnd => _at >= _bytes.Length;

    /// <summary>The next field's number and wire type.</summary>
    /// <returns>The field number and the wire type.</returns>
    public (int Field, int Wire) Tag()
    {
        ulong tag = Varint();
        int field = (int)(tag >> 3);

        if (field <= 0)
        {
            throw new FormatException("a field numbered 0.");
        }

        return (field, (int)(tag & 7));
    }

    /// <summary>A varint.</summary>
    /// <returns>Its value.</returns>
    public ulong Varint()
    {
        ulong value = 0;

        for (int shift = 0; shift < 70; shift += 7)
        {
            if (_at >= _bytes.Length)
            {
                throw new FormatException("a varint runs past the end.");
            }

            byte b = _bytes[_at++];
            value |= (ulong)(b & 0x7F) << shift;

            if ((b & 0x80) == 0)
            {
                return value;
            }
        }

        throw new FormatException("a varint longer than ten bytes.");
    }

    /// <summary>A zigzag-encoded signed varint.</summary>
    /// <returns>Its value.</returns>
    public long SInt()
    {
        ulong raw = Varint();
        return (long)(raw >> 1) ^ -(long)(raw & 1);
    }

    /// <summary>A length-delimited field's bytes.</summary>
    /// <returns>The bytes.</returns>
    public ReadOnlySpan<byte> Bytes()
    {
        ulong length = Varint();

        if (length > (ulong)(_bytes.Length - _at))
        {
            throw new FormatException("a field runs past the end.");
        }

        ReadOnlySpan<byte> read = _bytes.Slice(_at, (int)length);
        _at += (int)length;
        return read;
    }

    /// <summary>A <c>double</c>.</summary>
    /// <returns>Its value.</returns>
    public double Double() => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Fixed(8)));

    /// <summary>A <c>float</c>.</summary>
    /// <returns>Its value.</returns>
    public float Float() => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(Fixed(4)));

    /// <summary>Passes over a field of this wire type.</summary>
    /// <param name="wire">The wire type its tag gave.</param>
    public void Skip(int wire)
    {
        switch (wire)
        {
            case 0:
                Varint();
                break;

            case 1:
                Fixed(8);
                break;

            case 2:
                Bytes();
                break;

            case 5:
                Fixed(4);
                break;

            default:
                throw new FormatException($"the wire type {wire}, which this reader does not read.");
        }
    }

    private ReadOnlySpan<byte> Fixed(int size)
    {
        if (_bytes.Length - _at < size)
        {
            throw new FormatException("a fixed-size field runs past the end.");
        }

        ReadOnlySpan<byte> read = _bytes.Slice(_at, size);
        _at += size;
        return read;
    }
}
