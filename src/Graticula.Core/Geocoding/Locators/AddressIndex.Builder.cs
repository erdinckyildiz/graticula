using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Geocoding.Locators;

/// <summary>The index's builder: interns, groups and counts in one pass over the points.</summary>
public sealed partial class AddressIndex
{
    /// <summary>Gathers points into the tables <see cref="AddressIndex"/> is made of.</summary>
    internal sealed class Builder
    {
        /// <summary>What a name is used as; a name can be several.</summary>
        [Flags]
        internal enum NameRole
        {
            None = 0,
            Street = 1,
            Locality = 2,
        }

        internal sealed record Row(
            long Id, double X, double Y, int House, int HouseDisplay, int Unit, int UnitCanonical, int Postal, int Group, int Full);

        internal sealed record Group(int Name, int Display, int Neighborhood, int District, int City);

        internal sealed class Locality(LocalityLevel level, int name, int display, int parent)
        {
            public LocalityLevel Level { get; } = level;

            public int Name { get; } = name;

            public int Display { get; } = display;

            public int Parent { get; } = parent;

            public int Count { get; set; }

            public double SumX { get; set; }

            public double SumY { get; set; }

            public double West { get; set; } = double.MaxValue;

            public double South { get; set; } = double.MaxValue;

            public double East { get; set; } = double.MinValue;

            public double North { get; set; } = double.MinValue;

            public void Take(double x, double y)
            {
                Count++;
                SumX += x;
                SumY += y;
                West = Math.Min(West, x);
                South = Math.Min(South, y);
                East = Math.Max(East, x);
                North = Math.Max(North, y);
            }
        }

        /// <summary>One side of a segment, for the street it belongs to.</summary>
        internal readonly record struct Side(int Segment, byte Which, int From, int To, AddressParity Parity, int Postal, int Group);

        public List<long> SegmentIds { get; } = [];

        public List<int> SegmentStart { get; } = [];

        public List<double> LineX { get; } = [];

        public List<double> LineY { get; } = [];

        public List<Side> Sides { get; } = [];

        public List<string> Strings { get; } = [];

        public Dictionary<string, int> WordIds { get; } = new(StringComparer.Ordinal);

        public List<AddressWord[]> NameWords { get; } = [];

        public List<NameRole> NameRoles { get; } = [];

        public List<Row> Points { get; } = [];

        public List<Group> Groups { get; } = [];

        public List<Locality> Localities { get; } = [];

        public HashSet<string> PostalCodes { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Full addresses, each held as its words alone — D-527: a full address is nearly always one point's own, so the
        /// word records, arrays and strings a street name carries cost a full-address layer nine times the memory.
        /// <see cref="FullStart"/>[f] is where full address f's words begin in <see cref="FullWords"/>; each is a
        /// builder word id times two, plus one for a street-type word.
        /// </summary>
        public List<int> FullStart { get; } = [];

        /// <summary>The words of every full address, one after another (<see cref="FullStart"/>).</summary>
        public List<int> FullWords { get; } = [];

        private readonly Dictionary<string, int> _fullIds = new(StringComparer.Ordinal);

        private readonly Dictionary<string, int> _stringIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _nameIds = new(StringComparer.Ordinal);
        private readonly Dictionary<(int, int, int, int), int> _groupIds = [];
        private readonly Dictionary<(LocalityLevel, int, int), int> _localityIds = [];

        private int Intern(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return -1;
            }

            string trimmed = value.Trim();

            if (!_stringIds.TryGetValue(trimmed, out int id))
            {
                id = Strings.Count;
                Strings.Add(trimmed);
                _stringIds[trimmed] = id;
            }

            return id;
        }

        /// <summary>The name id of a text's words, used as <paramref name="role"/>; -1 for a text with no words.</summary>
        private int Name(string? text, NameRole role)
        {
            IReadOnlyList<AddressWord> words = AddressText.NameWords(text);

            if (words.Count == 0)
            {
                return -1;
            }

            string key = string.Join(' ', words.Select(w => w.Text));

            if (!_nameIds.TryGetValue(key, out int id))
            {
                id = NameWords.Count;
                NameWords.Add([.. words]);
                NameRoles.Add(NameRole.None);
                _nameIds[key] = id;

                foreach (AddressWord word in words)
                {
                    WordIds.TryAdd(word.Text, WordIds.Count);
                }
            }

            NameRoles[id] |= role;
            return id;
        }

        /// <summary>The full-address id of a text, -1 for a text with no words (D-527).</summary>
        private int Full(string text)
        {
            IReadOnlyList<AddressWord> words = AddressText.NameWords(text);

            if (words.Count == 0)
            {
                return -1;
            }

            string key = string.Join(' ', words.Select(w => w.Text));

            if (!_fullIds.TryGetValue(key, out int id))
            {
                id = FullStart.Count;
                FullStart.Add(FullWords.Count);
                _fullIds[key] = id;

                foreach (AddressWord word in words)
                {
                    if (!WordIds.TryGetValue(word.Text, out int wordId))
                    {
                        wordId = WordIds.Count;
                        WordIds[word.Text] = wordId;
                    }

                    FullWords.Add((wordId * 2) + (word.Kind == AddressWordKind.Type ? 1 : 0));
                }
            }

            return id;
        }

        private int LocalityOf(LocalityLevel level, string? text, int parent)
        {
            int name = Name(text, NameRole.Locality);

            if (name < 0)
            {
                return -1;
            }

            if (!_localityIds.TryGetValue((level, name, parent), out int id))
            {
                id = Localities.Count;
                Localities.Add(new Locality(level, name, Intern(text), parent));
                _localityIds[(level, name, parent)] = id;
            }

            return id;
        }

        private int GroupOf(int street, string? written, int neighborhood, int district, int city)
        {
            (int, int, int, int) key = (street, neighborhood, district, city);

            if (!_groupIds.TryGetValue(key, out int group))
            {
                group = Groups.Count;
                Groups.Add(new Group(street, Intern(written), neighborhood, district, city));
                _groupIds[key] = group;
            }

            return group;
        }

        /// <summary>A number of a range as it is compared: the digits it begins with, or -1.</summary>
        private static int NumberOf(string? written) =>
            AddressText.HouseNumber(written) is { } house && int.TryParse(AddressText.BaseNumber(house), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : -1;

        /// <summary>Adds one piece of a street: a street without a name or a line that goes nowhere is no use to a request (ADR-380 §5.3).</summary>
        /// <param name="segment">It.</param>
        public void Add(StreetSegment segment)
        {
            (double X, double Y)[] line = [.. segment.Line.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))];

            if (line.Length < 2 || line.Distinct().Count() < 2 || Name(segment.Street, NameRole.Street) is not (>= 0 and int street))
            {
                return;
            }

            int id = SegmentIds.Count;
            SegmentIds.Add(segment.Id);
            SegmentStart.Add(LineX.Count);
            LineX.AddRange(line.Select(p => p.X));
            LineY.AddRange(line.Select(p => p.Y));

            foreach ((AddressSide side, byte which) in segment.Right is { } right ? new[] { (segment.Left, Leftwards), (right, Rightwards) } : [(segment.Left, Central)])
            {
                int city = LocalityOf(LocalityLevel.City, side.City, -1);
                int district = LocalityOf(LocalityLevel.District, side.District, city);
                int neighborhood = LocalityOf(LocalityLevel.Neighborhood, side.Neighborhood, district >= 0 ? district : city);
                string? postal = string.IsNullOrWhiteSpace(side.Postal) ? null : side.Postal.Trim();
                int postalLocality = postal is null ? -1 : LocalityOf(LocalityLevel.Postal, postal, -1);

                if (postal is not null)
                {
                    PostalCodes.Add(AddressText.Fold(postal).Replace(" ", string.Empty, StringComparison.Ordinal));
                }

                foreach (int l in (ReadOnlySpan<int>)[city, district, neighborhood, postalLocality])
                {
                    if (l >= 0)
                    {
                        Localities[l].Take(line[line.Length / 2].X, line[line.Length / 2].Y);
                    }
                }

                (int from, int to) = (NumberOf(side.From), NumberOf(side.To));

                // One end alone is a range of one number; nothing, or 0 to 0, is a side without numbers.
                (from, to) = (from < 0 ? to : from, to < 0 ? from : to);

                if ((from <= 0 && to <= 0) || side.Parity == AddressParity.None)
                {
                    (from, to) = (-1, -1);
                }

                AddressParity parity = side.Parity != AddressParity.Unknown ? side.Parity
                    : from < 0 || (from - to) % 2 != 0 ? AddressParity.Both : from % 2 == 0 ? AddressParity.Even : AddressParity.Odd;
                Sides.Add(new Side(id, which, from, to, parity, Intern(postal), GroupOf(street, segment.Street, neighborhood, district, city)));
            }
        }

        public void Add(AddressPoint point)
        {
            if (!double.IsFinite(point.Longitude) || !double.IsFinite(point.Latitude))
            {
                return;
            }

            int city = LocalityOf(LocalityLevel.City, point.City, -1);
            int district = LocalityOf(LocalityLevel.District, point.District, city);
            int neighborhood = LocalityOf(LocalityLevel.Neighborhood, point.Neighborhood, district >= 0 ? district : city);

            string? postalText = string.IsNullOrWhiteSpace(point.Postal) ? null : point.Postal.Trim();
            int postalLocality = -1;

            if (postalText is not null)
            {
                postalLocality = LocalityOf(LocalityLevel.Postal, postalText, -1);
                PostalCodes.Add(AddressText.Fold(postalText).Replace(" ", string.Empty, StringComparison.Ordinal));
            }

            foreach (int l in (ReadOnlySpan<int>)[city, district, neighborhood, postalLocality])
            {
                if (l >= 0)
                {
                    Localities[l].Take(point.Longitude, point.Latitude);
                }
            }

            int street = Name(point.Street, NameRole.Street);
            int group = street >= 0 ? GroupOf(street, point.Street, neighborhood, district, city) : -1;

            string? house = AddressText.HouseNumber(point.HouseNumber);
            string? unit = AddressText.HouseNumber(point.Unit);
            // The full address is the way in for a point whose street is not filled; where the street is, the parts say
            // the same thing, and indexing every full address cost nine times the memory and a tail of slow requests
            // for no point the parts did not already find (benchmarks/locator-index, 2026-12-08).
            int full = street >= 0 || string.IsNullOrWhiteSpace(point.FullAddress) ? -1 : Full(point.FullAddress!);

            Points.Add(new Row(
                point.Id,
                point.Longitude,
                point.Latitude,
                Intern(house),
                Intern(point.HouseNumber),
                Intern(point.Unit),
                Intern(unit),
                Intern(postalText),
                group,
                full));
        }

        public AddressIndex Finish() => new(this);
    }
}
