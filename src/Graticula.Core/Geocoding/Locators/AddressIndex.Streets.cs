using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Graticula.Geocoding.Locators;

/// <summary>Which numbers a side of a street has.</summary>
public enum AddressParity
{
    /// <summary>Not said: the ends of the range say it.</summary>
    Unknown,

    /// <summary>Odd numbers.</summary>
    Odd,

    /// <summary>Even numbers.</summary>
    Even,

    /// <summary>Both.</summary>
    Both,

    /// <summary>No numbers at all.</summary>
    None,
}

/// <summary>One side of a street segment: its numbers, as they run along the line, and where it lies (ADR-380 §5.2).</summary>
/// <param name="From">The number where the line begins.</param>
/// <param name="To">The number where it ends; it may be the lower one.</param>
public sealed record AddressSide(string? From, string? To)
{
    /// <summary>Which numbers it has.</summary>
    public AddressParity Parity { get; init; }

    /// <summary>The neighbourhood (mahalle).</summary>
    public string? Neighborhood { get; init; }

    /// <summary>The district (ilçe).</summary>
    public string? District { get; init; }

    /// <summary>The city (il).</summary>
    public string? City { get; init; }

    /// <summary>The postal code.</summary>
    public string? Postal { get; init; }
}

/// <summary>One piece of a street between two junctions, with the house numbers along it (ADR-380 §5.2).</summary>
/// <param name="Id">The feature's object id.</param>
/// <param name="Street">The street's name.</param>
/// <param name="Line">Its line: longitude and latitude, WGS 84.</param>
/// <param name="Left">What is on the left of the line as it is drawn, or on both sides where <paramref name="Right"/> is null.</param>
/// <param name="Right">What is on the right.</param>
public sealed record StreetSegment(long Id, string? Street, IReadOnlyList<(double X, double Y)> Line, AddressSide Left, AddressSide? Right);

/// <summary>Numbers along streets — ADR-380: where a number is between the ends of a range, where streets meet, and what number a place has.</summary>
public sealed partial class AddressIndex
{
    /// <summary>How far off the line a number is put, on its side.</summary>
    private const double OffsetMetres = 6;

    /// <summary>How far from the end of its segment a number is put at least, or a tenth of a shorter segment.</summary>
    private const double EndMetres = 8;

    /// <summary>The most a number may lie outside a range and still be put at its end.</summary>
    private const int MostOutside = 100;

    /// <summary>How near an address point must be for an interpolated number of the same street to give way to it.</summary>
    private const double SameAddressMetres = 500;

    /// <summary>How near an address point is taken before the street is.</summary>
    private const double PointBeforeStreetMetres = 50;

    private const byte Leftwards = 0, Rightwards = 1, Central = 2;

    // ------------------------------------------------------------------ segments

    private readonly long[] _segmentIds;
    private readonly int[] _segmentStart;        // into _lineX and _lineY; one more entry
    private readonly double[] _lineX;
    private readonly double[] _lineY;

    // ------------------------------------------------------------------ their sides, sorted by street

    private readonly int[] _sideSegment;
    private readonly byte[] _sideWhich;
    private readonly int[] _sideFrom;            // -1 for a side without numbers
    private readonly int[] _sideTo;
    private readonly AddressParity[] _sideParity;
    private readonly int[] _sidePostal;          // string id, or -1
    private readonly int[] _sideGroup;
    private readonly int[] _groupSideStart;
    private readonly int[] _groupSideCount;
    private readonly int[] _segmentSideStart;    // into _segmentSides; one more entry
    private readonly int[] _segmentSides;

    // ------------------------------------------------------------------ where a street is, by its points or its lines

    private readonly double[] _groupX;
    private readonly double[] _groupY;
    private readonly GeocodeBox[] _groupBox;

    // ------------------------------------------------------------------ junctions, and the segments' grid

    private readonly double[] _nodeX;
    private readonly double[] _nodeY;
    private readonly int[][] _nodeGroups;        // node → the streets that meet there
    private readonly int[][] _groupNodes;        // street → its nodes
    private readonly long[] _segmentCellKeys;
    private readonly int[] _segmentCellStart;
    private readonly int[] _segmentCells;
    private readonly long[] _nodeCellKeys;
    private readonly int[] _nodeCellStart;
    private readonly int[] _nodeCells;

    /// <summary>How many street segments the index holds.</summary>
    public int SegmentCount => _segmentIds.Length;

    /// <summary>How many places where differently named streets meet.</summary>
    public int IntersectionCount => _nodeX.Length;

    /// <summary>Builds an index from address points, street segments or both.</summary>
    /// <param name="points">The points, in any order.</param>
    /// <param name="segments">The segments, in any order.</param>
    /// <returns>The index.</returns>
    public static AddressIndex Build(IEnumerable<AddressPoint> points, IEnumerable<StreetSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(segments);
        Builder builder = new();

        foreach (AddressPoint point in points)
        {
            builder.Add(point);
        }

        foreach (StreetSegment segment in segments)
        {
            builder.Add(segment);
        }

        return builder.Finish();
    }

    /// <summary>What the builder keeps of segments, made into the arrays that are read.</summary>
    private sealed class StreetTables
    {
        public required long[] SegmentIds { get; init; }

        public required int[] SegmentStart { get; init; }

        public required double[] LineX { get; init; }

        public required double[] LineY { get; init; }

        public required Builder.Side[] Sides { get; init; }

        public required int[] GroupSideStart { get; init; }

        public required int[] GroupSideCount { get; init; }

        public required List<(double X, double Y, int[] Groups)> Nodes { get; init; }

        public static StreetTables Of(Builder b)
        {
            Builder.Side[] sides = [.. b.Sides.OrderBy(s => s.Group).ThenBy(s => s.Segment).ThenBy(s => s.Which)];
            int[] first = new int[b.Groups.Count], count = new int[b.Groups.Count];

            for (int i = sides.Length - 1; i >= 0; i--)
            {
                first[sides[i].Group] = i;
                count[sides[i].Group]++;
            }

            // Ends of segments within a decimetre or so of each other are one junction.
            Dictionary<(long, long), (double X, double Y, HashSet<int> Groups)> ends = [];
            ILookup<int, int> groupsOf = sides.ToLookup(s => s.Segment, s => s.Group);

            for (int s = 0; s < b.SegmentIds.Count; s++)
            {
                foreach (int at in (ReadOnlySpan<int>)[b.SegmentStart[s], (s + 1 < b.SegmentStart.Count ? b.SegmentStart[s + 1] : b.LineX.Count) - 1])
                {
                    (long, long) key = ((long)Math.Round(b.LineX[at] * 1e6), (long)Math.Round(b.LineY[at] * 1e6));

                    if (!ends.TryGetValue(key, out (double X, double Y, HashSet<int> Groups) end))
                    {
                        ends[key] = end = (b.LineX[at], b.LineY[at], []);
                    }

                    end.Groups.UnionWith(groupsOf[s]);
                }
            }

            return new StreetTables
            {
                SegmentIds = [.. b.SegmentIds], SegmentStart = [.. b.SegmentStart, b.LineX.Count], LineX = [.. b.LineX], LineY = [.. b.LineY],
                Sides = sides, GroupSideStart = first, GroupSideCount = count,
                Nodes = [.. ends.Values.Where(e => e.Groups.Select(g => b.Groups[g].Name).Distinct().Skip(1).Any())
                    .OrderBy(e => e.X).ThenBy(e => e.Y).Select(e => (e.X, e.Y, e.Groups.Order().ToArray()))],
            };
        }
    }

    private static int[][] Turned(int[][] lists, int count)
    {
        List<int>[] turned = NewLists(count);

        for (int i = 0; i < lists.Length; i++)
        {
            foreach (int to in lists[i])
            {
                turned[to].Add(i);
            }
        }

        return [.. turned.Select(l => l.ToArray())];
    }

    /// <summary>Things in the grid's cells: sorted keys, where each cell begins, and what is in it.</summary>
    private static (long[] Keys, int[] Start, int[] Things) Grid(IEnumerable<(long Cell, int Thing)> all)
    {
        (long Cell, int Thing)[] sorted = [.. all.Distinct().OrderBy(a => a.Cell).ThenBy(a => a.Thing)];
        List<long> keys = [];
        List<int> start = [];

        for (int i = 0; i < sorted.Length; i++)
        {
            if (keys.Count == 0 || keys[^1] != sorted[i].Cell)
            {
                keys.Add(sorted[i].Cell);
                start.Add(i);
            }
        }

        start.Add(sorted.Length);
        return ([.. keys], [.. start], [.. sorted.Select(s => s.Thing)]);
    }

    /// <summary>The cells a segment passes, found by walking it in steps of half a cell; a search looks one cell further around.</summary>
    private IEnumerable<(long Cell, int Thing)> CellsOf(int segment)
    {
        for (int i = _segmentStart[segment]; i < _segmentStart[segment + 1]; i++)
        {
            yield return (CellKey(_lineX[i], _lineY[i]), segment);

            if (i + 1 < _segmentStart[segment + 1])
            {
                double dx = _lineX[i + 1] - _lineX[i], dy = _lineY[i + 1] - _lineY[i];
                int steps = (int)Math.Min(10_000, Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / (Cell / 2)));

                for (int k = 1; k < steps; k++)
                {
                    yield return (CellKey(_lineX[i] + (dx * k / steps), _lineY[i] + (dy * k / steps)), segment);
                }
            }
        }
    }

    /// <summary>Where each street is, when no number is asked, and how far it goes.</summary>
    private void PlaceGroups()
    {
        for (int g = 0; g < _groupName.Length; g++)
        {
            double w = double.MaxValue, s = double.MaxValue, e = double.MinValue, n = double.MinValue, mx = 0, my = 0;
            int points = _groupCount[g], sides = _groupSideCount[g];

            void Take(double x, double y) => (w, s, e, n) = (Math.Min(w, x), Math.Min(s, y), Math.Max(e, x), Math.Max(n, y));

            for (int i = _groupStart[g]; i < _groupStart[g] + points; i++)
            {
                Take(_x[i], _y[i]);
            }

            List<(double X, double Y)> middles = [];

            for (int i = _groupSideStart[g]; i < _groupSideStart[g] + sides; i++)
            {
                int segment = _sideSegment[i];

                for (int v = _segmentStart[segment]; v < _segmentStart[segment + 1]; v++)
                {
                    Take(_lineX[v], _lineY[v]);
                }

                (double x, double y) = Along(segment, 0.5, Central, inset: false);
                middles.Add((x, y));
                mx += x;
                my += y;
            }

            _groupBox[g] = new GeocodeBox(w, s, e, n);
            (_groupX[g], _groupY[g]) = middles.Count > 0
                ? middles.MinBy(m => ((m.X - (mx / middles.Count)) * (m.X - (mx / middles.Count))) + ((m.Y - (my / middles.Count)) * (m.Y - (my / middles.Count))))
                : (_x[_groupMiddle[g]], _y[_groupMiddle[g]]);
        }
    }

    // ------------------------------------------------------------------------------------------ along a segment

    /// <summary>A place at a part of a segment's length, beside the line on the side of a number.</summary>
    private (double X, double Y) Along(int segment, double part, byte which, bool inset = true)
    {
        int from = _segmentStart[segment], to = _segmentStart[segment + 1] - 1;
        double perY = 111_320.0, perX = perY * Math.Max(0.01, Math.Cos(_lineY[from] * Math.PI / 180)), length = 0;

        double Step(int i) => Math.Sqrt(Math.Pow((_lineX[i + 1] - _lineX[i]) * perX, 2) + Math.Pow((_lineY[i + 1] - _lineY[i]) * perY, 2));

        for (int i = from; i < to; i++)
        {
            length += Step(i);
        }

        double keep = inset ? Math.Min(EndMetres, length / 10) : 0, at = Math.Clamp(part * length, keep, Math.Max(keep, length - keep));

        for (int i = from; i < to; i++)
        {
            double step = Step(i);

            if (at <= step || i == to - 1)
            {
                double t = step > 0 ? Math.Min(1, at / step) : 0, dx = (_lineX[i + 1] - _lineX[i]) * perX, dy = (_lineY[i + 1] - _lineY[i]) * perY;
                double x = _lineX[i] + ((_lineX[i + 1] - _lineX[i]) * t), y = _lineY[i] + ((_lineY[i + 1] - _lineY[i]) * t);

                // Left of a line that runs along (dx, dy) is (-dy, dx).
                double off = which == Central || step <= 0 ? 0 : which == Leftwards ? OffsetMetres : -OffsetMetres;
                return (x - (dy / Math.Max(step, 1e-9) * off / perX), y + (dx / Math.Max(step, 1e-9) * off / perY));
            }

            at -= step;
        }

        return (_lineX[from], _lineY[from]);
    }

    private static bool Fits(AddressParity parity, int number) => parity switch
    {
        AddressParity.Odd => number % 2 != 0,
        AddressParity.Even => number % 2 == 0,
        AddressParity.None => false,
        _ => true,
    };

    /// <summary>
    /// Where a number is on a street's sides: in a range with the right parity, in one whose parity is the other, or — when asked — past the
    /// nearest end of one, by no more than the range is long and never more than <see cref="MostOutside"/>.
    /// </summary>
    private List<(int Side, double Part, GeocodePlaceKind Kind, double Weight)> OnSides(int g, int number, bool outside)
    {
        List<(int Side, double Part, GeocodePlaceKind Kind, double Weight)> fits = [], crossed = [];
        (int Side, double Part, int Off) nearest = (-1, 0, int.MaxValue);

        for (int i = _groupSideStart[g]; i < _groupSideStart[g] + _groupSideCount[g]; i++)
        {
            int from = _sideFrom[i], to = _sideTo[i];

            if (from < 0)
            {
                continue;
            }

            int low = Math.Min(from, to), high = Math.Max(from, to);
            bool fit = Fits(_sideParity[i], number);

            if (number >= low && number <= high)
            {
                (fit ? fits : crossed).Add((i, from == to ? 0.5 : (double)(number - from) / (to - from), GeocodePlaceKind.StreetAddress, fit ? 1.0 : 0.8));
            }
            else if (outside && fit)
            {
                int off = number < low ? low - number : number - high;

                if (off < nearest.Off && off <= Math.Clamp(high - low, 10, MostOutside))
                {
                    nearest = (i, number < low == from <= to ? 0 : 1, off);
                }
            }
        }

        List<(int Side, double Part, GeocodePlaceKind Kind, double Weight)> found = fits.Count > 0 ? fits : crossed;

        if (found.Count == 0 && nearest.Side >= 0)
        {
            found.Add((nearest.Side, nearest.Part, GeocodePlaceKind.StreetAddressExt, 0.5));
        }

        return found.Count > 5 ? found[..5] : found;
    }

    /// <summary>A number that is missing among a street's points, between its two neighbours of the same parity (ADR-380 §5.4).</summary>
    private (double X, double Y, int Low, int High)? BetweenPoints(int g, int number)
    {
        int low = -1, high = -1, lowAt = 0, highAt = 0;

        for (int i = _groupStart[g]; i < _groupStart[g] + _groupCount[g]; i++)
        {
            if (S(_house[i]) is not { } house || !int.TryParse(AddressText.BaseNumber(house), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || (n - number) % 2 != 0)
            {
                continue;
            }

            if (n < number && n > lowAt)
            {
                (low, lowAt) = (i, n);
            }
            else if (n > number && (high < 0 || n < highAt))
            {
                (high, highAt) = (i, n);
            }
        }

        // Neighbours that are far apart say nothing of what is between them.
        if (low < 0 || high < 0 || Metres(_x[low], _y[low], _x[high], _y[high]) > SameAddressMetres)
        {
            return null;
        }

        double t = (double)(number - lowAt) / (highAt - lowAt);
        return (_x[low] + ((_x[high] - _x[low]) * t), _y[low] + ((_y[high] - _y[low]) * t), lowAt, highAt);
    }

    // ---------------------------------------------------------------------------------------------- junctions

    /// <summary>The words that stand between the two streets of an intersection, as a locator says them to its clients.</summary>
    public static IReadOnlyList<string> Connectors { get; } = ["&", "@", "|", "+", "and", "at", "ile", "ve"];

    /// <summary>The two halves of a request for an intersection, for every connector in it.</summary>
    private static IEnumerable<(string First, string Second)> Halves(string text)
    {
        string[] words = text.Replace("&", " & ", StringComparison.Ordinal).Replace("@", " @ ", StringComparison.Ordinal).Replace("|", " | ", StringComparison.Ordinal)
            .Replace("+", " + ", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries);

        for (int i = 1; i < words.Length - 1; i++)
        {
            if (Connectors.Contains(words[i], StringComparer.OrdinalIgnoreCase))
            {
                // "… ile … kesişimi": what the two make together is no part of either name.
                yield return (string.Join(' ', words[..i]), string.Join(' ', words[(i + 1)..].Where(w => !AddressText.Fold(w).StartsWith("kesisim", StringComparison.Ordinal)
                    && !AddressText.Fold(w).StartsWith("kavsag", StringComparison.Ordinal) && !AddressText.Fold(w).Equals("kosesi", StringComparison.Ordinal))));
            }
        }
    }

    private IEnumerable<Candidate> Intersections(string text)
    {
        if (_nodeX.Length == 0)
        {
            yield break;
        }

        foreach ((string first, string second) in Halves(text))
        {
            ParsedAddress a = AddressText.Parse(first), b = AddressText.Parse(second);
            // A street that is called by a number has it as its name here: no house stands where two streets meet.
            AddressWord[] words = [.. a.Words.Concat(b.Words).Select(w => w.Kind == AddressWordKind.Number ? w with { Kind = AddressWordKind.Word } : w)];

            if (a.Words.Count == 0 || b.Words.Count == 0 || a.HouseNumber is not null || b.HouseNumber is not null)
            {
                continue;
            }

            Dictionary<int, double>[] matches = [.. words.Select((w, i) => Match(w, last: i == words.Length - 1))];
            HashSet<int> one = StreetsBy(matches[..a.Words.Count], words[..a.Words.Count]), other = StreetsBy(matches[a.Words.Count..], words[a.Words.Count..]);
            ParsedAddress asked = new(words, null, null);
            double weight = words.Sum(w => Weight(w.Kind));
            HashSet<(int, int, int)> seen = [];

            foreach (int g in one.Take(MaximumStreets))
            {
                foreach (int node in _groupNodes[g])
                {
                    foreach (int h in _nodeGroups[node])
                    {
                        if (_groupName[h] == _groupName[g] || !other.Contains(h) || !seen.Add((node, _groupName[g], _groupName[h])))
                        {
                            continue;
                        }

                        List<Target> targets = [.. TargetsOf(_groupName[g], true), .. TargetsOf(_groupName[h], true)];
                        int named = targets.Count;

                        foreach (int l in new[] { _groupNeighborhood[g], _groupDistrict[g], _groupCity[g], _groupNeighborhood[h] }.Where(l => l >= 0).Distinct())
                        {
                            targets.AddRange(TargetsOf(_localityName[l], false));
                        }

                        (_, bool[] taken, double matched) = Assign(asked, matches, targets);
                        double missing = 0;

                        for (int t = 0; t < named; t++)
                        {
                            missing += taken[t] ? 0 : Weight(targets[t].Kind);
                        }

                        yield return new Candidate(Score(matched, weight + missing), GeocodePlaceKind.StreetInt, -1, g, -1) { Node = node, Other = h };
                    }
                }
            }
        }
    }

    private IEnumerable<Target> TargetsOf(int name, bool street) => _nameWordIds[name].Select((id, k) => new Target(id, _nameWords[name][k].Kind, street));

    /// <summary>The streets whose name has one of the words.</summary>
    private HashSet<int> StreetsBy(Dictionary<int, double>[] matches, AddressWord[] words)
    {
        HashSet<int> found = [];

        for (int i = 0; i < words.Length; i++)
        {
            if (words[i].Kind != AddressWordKind.Type)
            {
                foreach (int name in matches[i].Where(m => m.Value >= AnchorSimilarity).SelectMany(m => _streetNamesOfWord[m.Key]))
                {
                    found.UnionWith(_groupsOfName[name]);
                }
            }
        }

        return found;
    }

    // -------------------------------------------------------------------------------------------- the answers

    private GeocodePlace StreetPlace(Candidate c, string status)
    {
        int g = c.Group;
        (string? neighborhood, string? district, string? city) = LocalitiesOf(g);
        GeocodePlace place = new(c.X, c.Y, c.Kind, null)
        {
            Street = S(_groupDisplay[g]), Neighborhood = neighborhood, District = district, City = city, Score = c.Score, Status = status, HouseNumber = c.Number,
        };

        if (c.Kind == GeocodePlaceKind.StreetInt)
        {
            return place with
            {
                Longitude = _nodeX[c.Node], Latitude = _nodeY[c.Node], CrossStreet = S(_groupDisplay[c.Other]),
                Key = "I" + AddressText.StableHash(string.Create(CultureInfo.InvariantCulture, $"{NameText(_groupName[g])}|{NameText(_groupName[c.Other])}|{_nodeX[c.Node]:F6}|{_nodeY[c.Node]:F6}")),
            };
        }

        if (c.Kind == GeocodePlaceKind.PointAddressInt)
        {
            return place with
            {
                AddNumFrom = c.Side.ToString(CultureInfo.InvariantCulture), AddNumTo = c.Other.ToString(CultureInfo.InvariantCulture),
                Postcode = S(_postal[_groupMiddle[g]]), Key = "N" + AddressText.StableHash($"{GroupKey(g)}|{c.Number}"),
            };
        }

        return place with
        {
            AddNumFrom = _sideFrom[c.Side] < 0 ? null : _sideFrom[c.Side].ToString(CultureInfo.InvariantCulture),
            AddNumTo = _sideTo[c.Side] < 0 ? null : _sideTo[c.Side].ToString(CultureInfo.InvariantCulture),
            Side = _sideWhich[c.Side] switch { Leftwards => "L", Rightwards => "R", _ => null },
            Postcode = S(_sidePostal[c.Side]),
            Key = string.Create(CultureInfo.InvariantCulture, $"R{_segmentIds[_sideSegment[c.Side]]}{"LRB"[_sideWhich[c.Side]]}{AddressText.HouseNumber(c.Number)}"),
        };
    }

    private string GroupKey(int g) => string.Join('|', NameText(_groupName[g]), Key(_groupNeighborhood[g]), Key(_groupDistrict[g]), Key(_groupCity[g]));

    /// <summary>
    /// Drops a number on a street's range where the same number of the same street has a point of its own near it: two layers may call
    /// the places around it by other names, and it is one address.
    /// </summary>
    private void OnlyOnce(Dictionary<(int, int, int, int), Candidate> best)
    {
        (int Name, string Number, double X, double Y)[] exact = [.. best.Values
            .Where(c => c.Point >= 0 && c.Kind is GeocodePlaceKind.House or GeocodePlaceKind.Subaddress && _street[c.Point] >= 0 && _house[c.Point] >= 0)
            .Select(c => (_groupName[_street[c.Point]], S(_house[c.Point])!, _x[c.Point], _y[c.Point]))];

        foreach (((int, int, int, int) key, Candidate c) in best.ToArray())
        {
            if (c.Kind is GeocodePlaceKind.StreetAddress or GeocodePlaceKind.StreetAddressExt or GeocodePlaceKind.PointAddressInt
                && exact.Any(p => p.Name == _groupName[c.Group] && p.Number == AddressText.HouseNumber(c.Number) && Metres(p.X, p.Y, c.X, c.Y) <= SameAddressMetres))
            {
                best.Remove(key);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------- reverse

    /// <summary>The number on the street nearest a position, or the street itself where it has no numbers there.</summary>
    private (GeocodePlace Place, double Metres)? NearestStreet(double longitude, double latitude, double radius, bool numbers, bool names)
    {
        double perY = 111_320.0, perX = perY * Math.Max(0.01, Math.Cos(latitude * Math.PI / 180));
        (int Segment, double Metres, double Part, bool Left) best = (-1, double.MaxValue, 0, false);

        foreach (int segment in Near(_segmentCellKeys, _segmentCellStart, _segmentCells, longitude, latitude, radius, further: 1).Distinct())
        {
            bool has = _segmentSides[_segmentSideStart[segment].._segmentSideStart[segment + 1]].Any(s => _sideFrom[s] >= 0);

            if (!(has ? numbers : names) && !names)
            {
                continue;
            }

            double before = 0, length = 0, off = double.MaxValue, at = 0;
            bool left = false;

            for (int i = _segmentStart[segment]; i < _segmentStart[segment + 1] - 1; i++)
            {
                double dx = (_lineX[i + 1] - _lineX[i]) * perX, dy = (_lineY[i + 1] - _lineY[i]) * perY, px = (longitude - _lineX[i]) * perX, py = (latitude - _lineY[i]) * perY;
                double step = Math.Sqrt((dx * dx) + (dy * dy)), t = step > 0 ? Math.Clamp(((px * dx) + (py * dy)) / (step * step), 0, 1) : 0;
                double d = Math.Sqrt(Math.Pow(px - (dx * t), 2) + Math.Pow(py - (dy * t), 2));

                if (d < off)
                {
                    (off, at, left) = (d, before + (t * step), (dx * py) - (dy * px) > 0);
                }

                before += step;
            }

            length = before;

            if (off <= radius && off < best.Metres)
            {
                best = (segment, off, length > 0 ? at / length : 0, left);
            }
        }

        if (best.Segment < 0)
        {
            return null;
        }

        int[] sides = _segmentSides[_segmentSideStart[best.Segment].._segmentSideStart[best.Segment + 1]];
        byte wanted = best.Left ? Leftwards : Rightwards;
        int side = sides.OrderByDescending(s => _sideWhich[s] == wanted || _sideWhich[s] == Central).ThenByDescending(s => _sideFrom[s] >= 0).First();

        // The other side's numbers are no answer for this one, but they are better than none.
        if (numbers && _sideFrom[side] < 0 && sides.FirstOrDefault(s => _sideFrom[s] >= 0, -1) is var numbered and >= 0)
        {
            side = numbered;
        }

        if (!numbers || _sideFrom[side] < 0)
        {
            return names ? (Place(new Candidate(100, GeocodePlaceKind.Street, -1, _sideGroup[side], -1), "M") with
            {
                Longitude = Along(best.Segment, best.Part, Central, inset: false).X, Latitude = Along(best.Segment, best.Part, Central, inset: false).Y, Score = null, Status = null,
            }, best.Metres) : null;
        }

        int from = _sideFrom[side], to = _sideTo[side], low = Math.Min(from, to), high = Math.Max(from, to), number = (int)Math.Round(from + ((to - from) * best.Part));

        if (!Fits(_sideParity[side], number))
        {
            number = number + 1 <= high ? number + 1 : Math.Max(low, number - 1);
        }

        (double x, double y) = Along(best.Segment, best.Part, _sideWhich[side]);
        return (Place(new Candidate(100, GeocodePlaceKind.StreetAddress, -1, _sideGroup[side], -1)
        {
            Side = side, X = x, Y = y, Number = number.ToString(CultureInfo.InvariantCulture),
        }, "M") with { Score = null, Status = null }, best.Metres);
    }

    private GeocodePlace? NearestIntersection(double longitude, double latitude, double radius)
    {
        int best = -1;
        double metres = double.MaxValue;

        foreach (int node in Near(_nodeCellKeys, _nodeCellStart, _nodeCells, longitude, latitude, radius, further: 0))
        {
            double d = Metres(longitude, latitude, _nodeX[node], _nodeY[node]);

            if (d <= radius && d < metres)
            {
                (best, metres) = (node, d);
            }
        }

        if (best < 0)
        {
            return null;
        }

        int one = _nodeGroups[best][0], other = _nodeGroups[best].First(g => _groupName[g] != _groupName[one]);
        return StreetPlace(new Candidate(100, GeocodePlaceKind.StreetInt, -1, one, -1) { Node = best, Other = other }, "M") with { Score = null, Status = null };
    }

    /// <summary>What a grid has in the cells around a position.</summary>
    private static IEnumerable<int> Near(long[] keys, int[] start, int[] things, double longitude, double latitude, double radius, int further)
    {
        double dLat = radius / 111_320.0, dLon = radius / (111_320.0 * Math.Max(0.01, Math.Cos(latitude * Math.PI / 180)));
        long x0 = (long)Math.Floor((longitude - dLon) / Cell) - further, x1 = (long)Math.Floor((longitude + dLon) / Cell) + further;
        long y0 = (long)Math.Floor((latitude - dLat) / Cell) - further, y1 = (long)Math.Floor((latitude + dLat) / Cell) + further;

        for (long cx = x0; cx <= x1; cx++)
        {
            for (long cy = y0; cy <= y1; cy++)
            {
                int at = Array.BinarySearch(keys, (cx << 32) ^ (cy & 0xffffffffL));

                for (int k = at < 0 ? 0 : start[at]; at >= 0 && k < start[at + 1]; k++)
                {
                    yield return things[k];
                }
            }
        }
    }
}
