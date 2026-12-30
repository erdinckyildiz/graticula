using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Geocoding.Locators;

/// <summary>One address point, as a locator reads it from its layer through the field map (ADR-326 §5.1).</summary>
/// <param name="Id">The point's object id.</param>
/// <param name="Longitude">Where it is, WGS 84.</param>
/// <param name="Latitude">Where it is, WGS 84.</param>
public sealed record AddressPoint(long Id, double Longitude, double Latitude)
{
    /// <summary>The house number as the layer holds it.</summary>
    public string? HouseNumber { get; init; }

    /// <summary>The street.</summary>
    public string? Street { get; init; }

    /// <summary>The neighbourhood (mahalle).</summary>
    public string? Neighborhood { get; init; }

    /// <summary>The district (ilçe).</summary>
    public string? District { get; init; }

    /// <summary>The city (il).</summary>
    public string? City { get; init; }

    /// <summary>The postal code.</summary>
    public string? Postal { get; init; }

    /// <summary>The unit (daire).</summary>
    public string? Unit { get; init; }

    /// <summary>The whole address as one line, when the layer has a field for it.</summary>
    public string? FullAddress { get; init; }
}

/// <summary>
/// A point-address locator's index — ADR-326 §5.3 and §5.5: the points of one layer, their streets and localities, and
/// the words they are found by, held in memory.
/// </summary>
/// <remarks>
/// <para>
/// <b>Strings held once.</b> A street, a mahalle, an ilçe, an il and a postal code repeat across thousands of points;
/// each distinct one is kept once and the points refer to it by number, so a point costs a few dozen bytes beside its
/// own house number.
/// </para>
/// <para>
/// <b>Immutable once built</b>, so any number of requests read it at once without a lock; a rebuild makes a new one.
/// </para>
/// </remarks>
public sealed partial class AddressIndex
{
    // ------------------------------------------------------------------ strings and words

    private readonly string[] _strings;          // display strings, interned
    private readonly string[] _vocabulary;       // folded words, sorted ordinally
    private readonly Dictionary<string, int> _wordIds;
    private readonly int[][] _byLength;          // word ids by length, for the fuzzy scan

    // ------------------------------------------------------------------ names: a street name or a locality name

    private readonly AddressWord[][] _nameWords; // name id → its words (folded)
    private readonly int[][] _nameWordIds;       // name id → its word ids

    // ------------------------------------------------------------------ points (a structure of arrays)

    private readonly long[] _pointIds;
    private readonly double[] _x;
    private readonly double[] _y;
    private readonly int[] _house;               // string id of the canonical house number, or -1
    private readonly int[] _houseDisplay;        // string id of the house number as written, or -1
    private readonly int[] _unit;                // string id of the unit as written, or -1
    private readonly int[] _unitCanonical;       // string id of the canonical unit, or -1
    private readonly int[] _postal;              // string id, or -1
    private readonly int[] _street;              // group id, or -1
    private readonly int[] _full;                // full-address name id, or -1

    // ------------------------------------------------------------------ streets within their localities ("groups")

    private readonly int[] _groupName;           // name id of the street
    private readonly int[] _groupDisplay;        // string id of the street as written
    private readonly int[] _groupNeighborhood;   // locality id, or -1
    private readonly int[] _groupDistrict;       // locality id, or -1
    private readonly int[] _groupCity;           // locality id, or -1
    private readonly int[] _groupStart;          // first point (points are sorted by group)
    private readonly int[] _groupCount;
    private readonly int[] _groupMiddle;         // the point nearest the street's mean position
    private readonly int[][] _groupsOfName;      // street name id → groups

    // ------------------------------------------------------------------ localities

    private readonly GeocodePlaceKind[] _localityKind;   // Locality or Postcode
    private readonly LocalityLevel[] _localityLevel;
    private readonly int[] _localityName;                // name id
    private readonly int[] _localityDisplay;             // string id
    private readonly int[] _localityParent;              // locality id of the level above, or -1
    private readonly double[] _localityX;
    private readonly double[] _localityY;
    private readonly int[] _localityCount;
    private readonly GeocodeBox[] _localityBox;
    private readonly int[][] _localitiesOfName;          // name id → localities

    // ------------------------------------------------------------------ postings and the grid

    private readonly int[][] _streetNamesOfWord;  // word id → street name ids
    private readonly int[][] _localityNamesOfWord; // word id → locality name ids
    private readonly int[][] _fullNamesOfWord;    // word id → full-address ids

    // ------------------------------------------------------------------ full addresses, flat (D-527)

    private readonly int[] _fullStart;            // full-address id → first of its words in _fullWords; one more entry
    private readonly int[] _fullWords;            // word id × 2, + 1 for a street-type word
    private readonly int[] _fullPointStart;       // full-address id → first of its points in _fullPoints; one more entry
    private readonly int[] _fullPoints;           // points, by full address
    private readonly HashSet<string> _postalCodes;

    private readonly long[] _cellKeys;            // sorted
    private readonly int[] _cellStart;            // into _cellPoints
    private readonly int[] _cellPoints;

    /// <summary>The size of a grid cell for reverse geocoding, in degrees.</summary>
    private const double Cell = 0.01;

    /// <summary>How many points the index holds.</summary>
    public int Count => _pointIds.Length;

    /// <summary>How many distinct streets — a street name within its mahalle, ilçe and il.</summary>
    public int StreetCount => _groupName.Length;

    /// <summary>How many localities: mahalleler, ilçeler, iller and postal codes.</summary>
    public int LocalityCount => _localityKind.Length;

    /// <summary>How many distinct words it finds things by.</summary>
    public int WordCount => _vocabulary.Length;

    /// <summary>The level of a locality.</summary>
    internal enum LocalityLevel
    {
        Neighborhood,
        District,
        City,
        Postal,
    }

    /// <summary>Builds an index from points.</summary>
    /// <param name="points">The points, in any order.</param>
    /// <returns>The index.</returns>
    public static AddressIndex Build(IEnumerable<AddressPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        Builder builder = new();

        foreach (AddressPoint point in points)
        {
            builder.Add(point);
        }

        return builder.Finish();
    }

    private AddressIndex(Builder b)
    {
        StreetTables streets = StreetTables.Of(b);
        _strings = [.. b.Strings];

        // Words: sorted, so a prefix is a range.
        string[] words = [.. b.WordIds.Keys];
        Array.Sort(words, StringComparer.Ordinal);
        int[] remap = new int[words.Length];
        _wordIds = new Dictionary<string, int>(words.Length, StringComparer.Ordinal);

        for (int i = 0; i < words.Length; i++)
        {
            _wordIds[words[i]] = i;
            remap[b.WordIds[words[i]]] = i;
        }

        _vocabulary = words;
        _byLength = BucketByLength(words);

        _nameWords = [.. b.NameWords];
        _nameWordIds = [.. b.NameWords.Select(ws => ws.Select(w => _wordIds[w.Text]).ToArray())];

        // Points sorted by street group, so a street's points are a range.
        int n = b.Points.Count;
        int[] order = [.. Enumerable.Range(0, n)];
        Array.Sort(order, (p, q) =>
        {
            int c = b.Points[p].Group.CompareTo(b.Points[q].Group);
            return c != 0 ? c : p.CompareTo(q);
        });

        _pointIds = new long[n];
        _x = new double[n];
        _y = new double[n];
        _house = new int[n];
        _houseDisplay = new int[n];
        _unit = new int[n];
        _unitCanonical = new int[n];
        _postal = new int[n];
        _street = new int[n];
        _full = new int[n];

        for (int i = 0; i < n; i++)
        {
            Builder.Row r = b.Points[order[i]];
            _pointIds[i] = r.Id;
            _x[i] = r.X;
            _y[i] = r.Y;
            _house[i] = r.House;
            _houseDisplay[i] = r.HouseDisplay;
            _unit[i] = r.Unit;
            _unitCanonical[i] = r.UnitCanonical;
            _postal[i] = r.Postal;
            _street[i] = r.Group;
            _full[i] = r.Full;
        }

        int groups = b.Groups.Count;
        _groupName = new int[groups];
        _groupDisplay = new int[groups];
        _groupNeighborhood = new int[groups];
        _groupDistrict = new int[groups];
        _groupCity = new int[groups];
        _groupStart = new int[groups];
        _groupCount = new int[groups];
        _groupMiddle = new int[groups];

        for (int g = 0; g < groups; g++)
        {
            Builder.Group group = b.Groups[g];
            _groupName[g] = group.Name;
            _groupDisplay[g] = group.Display;
            _groupNeighborhood[g] = group.Neighborhood;
            _groupDistrict[g] = group.District;
            _groupCity[g] = group.City;
            _groupStart[g] = -1;
        }

        for (int i = 0; i < n; i++)
        {
            int g = _street[i];

            if (g < 0)
            {
                continue;
            }

            if (_groupStart[g] < 0)
            {
                _groupStart[g] = i;
            }

            _groupCount[g]++;
        }

        for (int g = 0; g < groups; g++)
        {
            _groupMiddle[g] = Middle(_groupStart[g], _groupCount[g]);
        }

        List<int>[] groupsOfName = NewLists(b.NameWords.Count);

        for (int g = 0; g < groups; g++)
        {
            groupsOfName[_groupName[g]].Add(g);
        }

        _groupsOfName = [.. groupsOfName.Select(l => l.ToArray())];

        // Localities, placed at the mean of their points.
        int localities = b.Localities.Count;
        _localityKind = new GeocodePlaceKind[localities];
        _localityLevel = new LocalityLevel[localities];
        _localityName = new int[localities];
        _localityDisplay = new int[localities];
        _localityParent = new int[localities];
        _localityX = new double[localities];
        _localityY = new double[localities];
        _localityCount = new int[localities];
        _localityBox = new GeocodeBox[localities];
        List<int>[] localitiesOfName = NewLists(b.NameWords.Count);

        for (int l = 0; l < localities; l++)
        {
            Builder.Locality locality = b.Localities[l];
            _localityLevel[l] = locality.Level;
            _localityKind[l] = locality.Level == LocalityLevel.Postal ? GeocodePlaceKind.Postcode : GeocodePlaceKind.Locality;
            _localityName[l] = locality.Name;
            _localityDisplay[l] = locality.Display;
            _localityParent[l] = locality.Parent;
            _localityCount[l] = locality.Count;
            _localityX[l] = locality.Count > 0 ? locality.SumX / locality.Count : 0;
            _localityY[l] = locality.Count > 0 ? locality.SumY / locality.Count : 0;
            _localityBox[l] = new GeocodeBox(locality.West, locality.South, locality.East, locality.North);
            localitiesOfName[locality.Name].Add(l);
        }

        _localitiesOfName = [.. localitiesOfName.Select(l => l.ToArray())];

        // Postings, from each name's words.
        List<int>[] streetNamesOfWord = NewLists(words.Length);
        List<int>[] localityNamesOfWord = NewLists(words.Length);

        for (int name = 0; name < b.NameWords.Count; name++)
        {
            Builder.NameRole role = b.NameRoles[name];

            foreach (int word in _nameWordIds[name].Distinct())
            {
                if (role.HasFlag(Builder.NameRole.Street))
                {
                    streetNamesOfWord[word].Add(name);
                }

                if (role.HasFlag(Builder.NameRole.Locality))
                {
                    localityNamesOfWord[word].Add(name);
                }

            }
        }

        _streetNamesOfWord = [.. streetNamesOfWord.Select(l => l.ToArray())];
        _localityNamesOfWord = [.. localityNamesOfWord.Select(l => l.ToArray())];

        // Full addresses (D-527): their words renumbered into the sorted vocabulary, flat; their postings counted first
        // and filled second, so no list per word or per address is ever made.
        int fulls = b.FullStart.Count;
        _fullStart = new int[fulls + 1];
        _fullWords = new int[b.FullWords.Count];
        int[] postings = new int[words.Length];

        for (int f = 0; f < fulls; f++)
        {
            _fullStart[f] = b.FullStart[f];
        }

        _fullStart[fulls] = b.FullWords.Count;

        for (int k = 0; k < _fullWords.Length; k++)
        {
            int coded = b.FullWords[k];
            _fullWords[k] = (remap[coded >> 1] << 1) | (coded & 1);
        }

        for (int f = 0; f < fulls; f++)
        {
            for (int k = _fullStart[f]; k < _fullStart[f + 1]; k++)
            {
                if (!Repeats(_fullWords, _fullStart[f], k))
                {
                    postings[_fullWords[k] >> 1]++;
                }
            }
        }

        _fullNamesOfWord = new int[words.Length][];

        for (int w = 0; w < words.Length; w++)
        {
            _fullNamesOfWord[w] = postings[w] == 0 ? [] : new int[postings[w]];
            postings[w] = 0;
        }

        for (int f = 0; f < fulls; f++)
        {
            for (int k = _fullStart[f]; k < _fullStart[f + 1]; k++)
            {
                if (!Repeats(_fullWords, _fullStart[f], k))
                {
                    int w = _fullWords[k] >> 1;
                    _fullNamesOfWord[w][postings[w]++] = f;
                }
            }
        }

        _fullPointStart = new int[fulls + 1];

        for (int i = 0; i < n; i++)
        {
            if (_full[i] >= 0)
            {
                _fullPointStart[_full[i] + 1]++;
            }
        }

        for (int f = 0; f < fulls; f++)
        {
            _fullPointStart[f + 1] += _fullPointStart[f];
        }

        _fullPoints = new int[_fullPointStart[fulls]];
        int[] filled = new int[fulls];

        for (int i = 0; i < n; i++)
        {
            if (_full[i] >= 0)
            {
                _fullPoints[_fullPointStart[_full[i]] + filled[_full[i]]++] = i;
            }
        }
        _postalCodes = new HashSet<string>(b.PostalCodes, StringComparer.Ordinal);

        // The grid: points sorted by cell.
        long[] keys = new long[n];

        for (int i = 0; i < n; i++)
        {
            keys[i] = CellKey(_x[i], _y[i]);
        }

        int[] byCell = [.. Enumerable.Range(0, n)];
        Array.Sort(keys.ToArray(), byCell);
        List<long> cellKeys = [];
        List<int> cellStart = [];

        for (int i = 0; i < n; i++)
        {
            long key = keys[byCell[i]];

            if (cellKeys.Count == 0 || cellKeys[^1] != key)
            {
                cellKeys.Add(key);
                cellStart.Add(i);
            }
        }

        cellStart.Add(n);
        _cellKeys = [.. cellKeys];
        _cellStart = [.. cellStart];
        _cellPoints = byCell;

        // Streets (ADR-380).
        (_segmentIds, _segmentStart, _lineX, _lineY) = (streets.SegmentIds, streets.SegmentStart, streets.LineX, streets.LineY);
        _sideSegment = [.. streets.Sides.Select(s => s.Segment)];
        _sideWhich = [.. streets.Sides.Select(s => s.Which)];
        _sideFrom = [.. streets.Sides.Select(s => s.From)];
        _sideTo = [.. streets.Sides.Select(s => s.To)];
        _sideParity = [.. streets.Sides.Select(s => s.Parity)];
        _sidePostal = [.. streets.Sides.Select(s => s.Postal)];
        _sideGroup = [.. streets.Sides.Select(s => s.Group)];
        (_groupSideStart, _groupSideCount) = (streets.GroupSideStart, streets.GroupSideCount);
        (_segmentSideStart, _segmentSides) = SidesOfSegments(_sideSegment, _segmentIds.Length);
        _groupX = new double[groups];
        _groupY = new double[groups];
        _groupBox = new GeocodeBox[groups];
        PlaceGroups();
        _nodeX = [.. streets.Nodes.Select(e => e.X)];
        _nodeY = [.. streets.Nodes.Select(e => e.Y)];
        _nodeGroups = [.. streets.Nodes.Select(e => e.Groups)];
        _groupNodes = Turned(_nodeGroups, groups);
        (_segmentCellKeys, _segmentCellStart, _segmentCells) = Grid(Enumerable.Range(0, _segmentIds.Length).SelectMany(CellsOf));
        (_nodeCellKeys, _nodeCellStart, _nodeCells) = Grid(Enumerable.Range(0, _nodeX.Length).Select(i => (CellKey(_nodeX[i], _nodeY[i]), i)));
    }

    /// <summary>Whether the word at <paramref name="k"/> came earlier in the same full address.</summary>
    private static bool Repeats(int[] coded, int start, int k)
    {
        for (int j = start; j < k; j++)
        {
            if (coded[j] >> 1 == coded[k] >> 1)
            {
                return true;
            }
        }

        return false;
    }

    private static (int[] Start, int[] Sides) SidesOfSegments(int[] segmentOfSide, int segments)
    {
        int[] start = new int[segments + 1];

        foreach (int s in segmentOfSide)
        {
            start[s + 1]++;
        }

        for (int s = 0; s < segments; s++)
        {
            start[s + 1] += start[s];
        }

        return (start, [.. Enumerable.Range(0, segmentOfSide.Length).OrderBy(i => segmentOfSide[i])]);
    }

    private static List<int>[] NewLists(int count)
    {
        List<int>[] lists = new List<int>[count];

        for (int i = 0; i < count; i++)
        {
            lists[i] = [];
        }

        return lists;
    }

    private static int[][] BucketByLength(string[] words)
    {
        int longest = words.Length == 0 ? 0 : words.Max(w => w.Length);
        List<int>[] buckets = NewLists(longest + 1);

        for (int i = 0; i < words.Length; i++)
        {
            buckets[words[i].Length].Add(i);
        }

        return [.. buckets.Select(l => l.ToArray())];
    }

    /// <summary>The point of a range nearest the range's mean position — where a street is put when no number is asked.</summary>
    private int Middle(int start, int count)
    {
        if (count <= 0)
        {
            return -1;
        }

        double mx = 0, my = 0;

        for (int i = start; i < start + count; i++)
        {
            mx += _x[i];
            my += _y[i];
        }

        mx /= count;
        my /= count;
        int best = start;
        double bestD = double.MaxValue;

        for (int i = start; i < start + count; i++)
        {
            double d = ((_x[i] - mx) * (_x[i] - mx)) + ((_y[i] - my) * (_y[i] - my));

            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }

        return best;
    }

    private static long CellKey(double x, double y)
    {
        long cx = (long)Math.Floor(x / Cell);
        long cy = (long)Math.Floor(y / Cell);
        return (cx << 32) ^ (cy & 0xffffffffL);
    }

    private string? S(int id) => id >= 0 ? _strings[id] : null;
}
