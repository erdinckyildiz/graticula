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

            int group = -1;
            int street = Name(point.Street, NameRole.Street);

            if (street >= 0)
            {
                (int, int, int, int) key = (street, neighborhood, district, city);

                if (!_groupIds.TryGetValue(key, out group))
                {
                    group = Groups.Count;
                    Groups.Add(new Group(street, Intern(point.Street), neighborhood, district, city));
                    _groupIds[key] = group;
                }
            }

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
