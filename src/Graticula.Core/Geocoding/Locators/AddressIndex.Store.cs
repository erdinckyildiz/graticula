using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Graticula.Geocoding.Locators;

/// <summary>
/// The index written to a stream and read back — D-525: so a node that restarts reads what it built instead of building it
/// again from the layer's rows. The tables are written as they are held, each array its length and its bytes, so reading
/// is copying, not building.
/// </summary>
/// <remarks>
/// <b>Only what cannot be derived is written.</b> The word lookup, the words by length and each name's word ids are made
/// again from the vocabulary as it is read — a few milliseconds — so the file has one description of each thing.
/// </remarks>
public sealed partial class AddressIndex
{
    /// <summary>The file's first bytes, and its format: a reader refuses any other (D-525).</summary>
    private const string Magic = "GRATICULA-ADDRESS-INDEX";

    /// <summary>Bumped whenever what is written changes; an older file is then built again rather than misread.</summary>
    private const int Format = 3;

    /// <summary>Writes the index (D-525).</summary>
    /// <param name="stream">Where to.</param>
    public void Write(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using BinaryWriter w = new(stream, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Format);

        PutStrings(w, _strings);
        PutStrings(w, _vocabulary);

        w.Write(_nameWords.Length);

        foreach (AddressWord[] name in _nameWords)
        {
            w.Write(name.Length);

            foreach (AddressWord word in name)
            {
                w.Write(_wordIds[word.Text]);
                w.Write((byte)((int)word.Kind | (word.StreetSide ? 0x80 : 0)));
            }
        }

        Put(w, _pointIds);
        Put(w, _x);
        Put(w, _y);
        Put(w, _house);
        Put(w, _houseDisplay);
        Put(w, _unit);
        Put(w, _unitCanonical);
        Put(w, _postal);
        Put(w, _street);
        Put(w, _full);

        Put(w, _groupName);
        Put(w, _groupDisplay);
        Put(w, _groupNeighborhood);
        Put(w, _groupDistrict);
        Put(w, _groupCity);
        Put(w, _groupStart);
        Put(w, _groupCount);
        Put(w, _groupMiddle);
        PutLists(w, _groupsOfName);

        Put(w, _localityKind);
        Put(w, _localityLevel);
        Put(w, _localityName);
        Put(w, _localityDisplay);
        Put(w, _localityParent);
        Put(w, _localityX);
        Put(w, _localityY);
        Put(w, _localityCount);
        Put(w, _localityBox);
        PutLists(w, _localitiesOfName);

        PutLists(w, _streetNamesOfWord);
        PutLists(w, _localityNamesOfWord);
        PutLists(w, _fullNamesOfWord);
        Put(w, _fullStart);
        Put(w, _fullWords);
        Put(w, _fullPointStart);
        Put(w, _fullPoints);
        PutStrings(w, [.. _postalCodes]);

        Put(w, _cellKeys);
        Put(w, _cellStart);
        Put(w, _cellPoints);

        Put(w, _segmentIds);
        Put(w, _segmentStart);
        Put(w, _lineX);
        Put(w, _lineY);
        Put(w, _sideSegment);
        Put(w, _sideWhich);
        Put(w, _sideFrom);
        Put(w, _sideTo);
        Put(w, _sideParity);
        Put(w, _sidePostal);
        Put(w, _sideGroup);
        Put(w, _groupSideStart);
        Put(w, _groupSideCount);
        Put(w, _groupX);
        Put(w, _groupY);
        Put(w, _groupBox);
        Put(w, _nodeX);
        Put(w, _nodeY);
        PutLists(w, _nodeGroups);
        Put(w, _segmentCellKeys);
        Put(w, _segmentCellStart);
        Put(w, _segmentCells);
        w.Write(Magic);
    }

    /// <summary>Reads an index <see cref="Write"/> wrote; null when the stream is not one, or of another format (D-525).</summary>
    /// <param name="stream">Where from.</param>
    /// <returns>The index, or null.</returns>
    public static AddressIndex? Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        try
        {
            using BinaryReader r = new(stream, Encoding.UTF8, leaveOpen: true);

            if (r.ReadString() != Magic || r.ReadInt32() != Format)
            {
                return null;
            }

            return new AddressIndex(r);
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or InvalidDataException or FormatException
            or IndexOutOfRangeException or ArgumentException or OverflowException or OutOfMemoryException or KeyNotFoundException)
        {
            return null;
        }
    }

    private AddressIndex(BinaryReader r)
    {
        _strings = TakeStrings(r);
        _vocabulary = TakeStrings(r);
        _wordIds = new Dictionary<string, int>(_vocabulary.Length, StringComparer.Ordinal);

        for (int i = 0; i < _vocabulary.Length; i++)
        {
            _wordIds[_vocabulary[i]] = i;
        }

        _byLength = BucketByLength(_vocabulary);

        int names = Length(r);
        _nameWords = new AddressWord[names][];
        _nameWordIds = new int[names][];

        for (int n = 0; n < names; n++)
        {
            int length = Length(r);
            AddressWord[] words = new AddressWord[length];
            int[] ids = new int[length];

            for (int k = 0; k < length; k++)
            {
                ids[k] = r.ReadInt32();
                byte coded = r.ReadByte();
                words[k] = new AddressWord(_vocabulary[ids[k]], (AddressWordKind)(coded & 0x7f), (coded & 0x80) != 0);
            }

            _nameWords[n] = words;
            _nameWordIds[n] = ids;
        }

        _pointIds = Take<long>(r);
        _x = Take<double>(r);
        _y = Take<double>(r);
        _house = Take<int>(r);
        _houseDisplay = Take<int>(r);
        _unit = Take<int>(r);
        _unitCanonical = Take<int>(r);
        _postal = Take<int>(r);
        _street = Take<int>(r);
        _full = Take<int>(r);

        _groupName = Take<int>(r);
        _groupDisplay = Take<int>(r);
        _groupNeighborhood = Take<int>(r);
        _groupDistrict = Take<int>(r);
        _groupCity = Take<int>(r);
        _groupStart = Take<int>(r);
        _groupCount = Take<int>(r);
        _groupMiddle = Take<int>(r);
        _groupsOfName = TakeLists(r);

        _localityKind = Take<GeocodePlaceKind>(r);
        _localityLevel = Take<LocalityLevel>(r);
        _localityName = Take<int>(r);
        _localityDisplay = Take<int>(r);
        _localityParent = Take<int>(r);
        _localityX = Take<double>(r);
        _localityY = Take<double>(r);
        _localityCount = Take<int>(r);
        _localityBox = Take<GeocodeBox>(r);
        _localitiesOfName = TakeLists(r);

        _streetNamesOfWord = TakeLists(r);
        _localityNamesOfWord = TakeLists(r);
        _fullNamesOfWord = TakeLists(r);
        _fullStart = Take<int>(r);
        _fullWords = Take<int>(r);
        _fullPointStart = Take<int>(r);
        _fullPoints = Take<int>(r);
        _postalCodes = new HashSet<string>(TakeStrings(r), StringComparer.Ordinal);

        _cellKeys = Take<long>(r);
        _cellStart = Take<int>(r);
        _cellPoints = Take<int>(r);

        _segmentIds = Take<long>(r);
        _segmentStart = Take<int>(r);
        _lineX = Take<double>(r);
        _lineY = Take<double>(r);
        _sideSegment = Take<int>(r);
        _sideWhich = Take<byte>(r);
        _sideFrom = Take<int>(r);
        _sideTo = Take<int>(r);
        _sideParity = Take<AddressParity>(r);
        _sidePostal = Take<int>(r);
        _sideGroup = Take<int>(r);
        _groupSideStart = Take<int>(r);
        _groupSideCount = Take<int>(r);
        _groupX = Take<double>(r);
        _groupY = Take<double>(r);
        _groupBox = Take<GeocodeBox>(r);
        _nodeX = Take<double>(r);
        _nodeY = Take<double>(r);
        _nodeGroups = TakeLists(r);
        _segmentCellKeys = Take<long>(r);
        _segmentCellStart = Take<int>(r);
        _segmentCells = Take<int>(r);
        (_segmentSideStart, _segmentSides) = SidesOfSegments(_sideSegment, _segmentIds.Length);
        _groupNodes = Turned(_nodeGroups, _groupName.Length);
        (_nodeCellKeys, _nodeCellStart, _nodeCells) = Grid(Enumerable.Range(0, _nodeX.Length).Select(i => (CellKey(_nodeX[i], _nodeY[i]), i)));

        int n2 = _pointIds.Length;

        // What a truncated or mismatched file would leave inconsistent: refused rather than answered from.
        if (r.ReadString() != Magic
            || _x.Length != n2 || _y.Length != n2 || _house.Length != n2 || _street.Length != n2 || _full.Length != n2
            || _cellPoints.Length != n2 || _fullStart.Length == 0 || _fullPointStart.Length != _fullStart.Length
            || _streetNamesOfWord.Length != _vocabulary.Length || _fullNamesOfWord.Length != _vocabulary.Length
            || _segmentStart.Length != _segmentIds.Length + 1 || _lineX.Length != _segmentStart[^1] || _lineY.Length != _lineX.Length
            || _sideFrom.Length != _sideSegment.Length || _sideTo.Length != _sideSegment.Length || _sideWhich.Length != _sideSegment.Length
            || _groupSideStart.Length != _groupName.Length || _groupX.Length != _groupName.Length || _nodeGroups.Length != _nodeX.Length
            || _groupsOfName.Length != names || _localitiesOfName.Length != names)
        {
            throw new InvalidDataException("The address index file is not whole.");
        }
    }

    private static int Length(BinaryReader r)
    {
        int n = r.ReadInt32();
        return n < 0 ? throw new InvalidDataException("A negative length.") : n;
    }

    private static void PutStrings(BinaryWriter w, string[] values)
    {
        w.Write(values.Length);

        foreach (string value in values)
        {
            w.Write(value);
        }
    }

    private static string[] TakeStrings(BinaryReader r)
    {
        string[] values = new string[Length(r)];

        for (int i = 0; i < values.Length; i++)
        {
            values[i] = r.ReadString();
        }

        return values;
    }

    private static void Put<T>(BinaryWriter w, T[] values)
        where T : unmanaged
    {
        w.Write(values.Length);
        w.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private static T[] Take<T>(BinaryReader r)
        where T : unmanaged
    {
        T[] values = new T[Length(r)];
        Span<byte> bytes = MemoryMarshal.AsBytes(values.AsSpan());

        if (r.Read(bytes) is var got && got != bytes.Length)
        {
            // A stream may answer in parts; read until whole or ended.
            int at = got;

            while (at < bytes.Length)
            {
                int more = r.Read(bytes[at..]);

                if (more <= 0)
                {
                    throw new EndOfStreamException();
                }

                at += more;
            }
        }

        return values;
    }

    private static void PutLists(BinaryWriter w, int[][] lists)
    {
        // Flat: the lengths, then every value — one read each, not one per list.
        int[] lengths = [.. lists.Select(l => l.Length)];
        Put(w, lengths);
        w.Write(lengths.Sum(l => (long)l) is var total && total <= int.MaxValue ? (int)total : throw new InvalidDataException("Too many postings."));

        foreach (int[] list in lists)
        {
            w.Write(MemoryMarshal.AsBytes(list.AsSpan()));
        }
    }

    private static int[][] TakeLists(BinaryReader r)
    {
        int[] lengths = Take<int>(r);
        int[] all = new int[Length(r)];
        Span<byte> bytes = MemoryMarshal.AsBytes(all.AsSpan());
        int at = 0;

        while (at < bytes.Length)
        {
            int more = r.Read(bytes[at..]);

            if (more <= 0)
            {
                throw new EndOfStreamException();
            }

            at += more;
        }

        int[][] lists = new int[lengths.Length][];
        int from = 0;

        for (int i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] < 0 || from + lengths[i] > all.Length)
            {
                throw new InvalidDataException("A list past the file's values.");
            }

            lists[i] = lengths[i] == 0 ? [] : all[from..(from + lengths[i])];
            from += lengths[i];
        }

        return lists;
    }
}
