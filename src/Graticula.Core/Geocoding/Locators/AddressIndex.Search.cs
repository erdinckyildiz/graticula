using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Geocoding.Locators;

/// <summary>Finding addresses in the index — ADR-326 §5.5 — and the point nearest a position.</summary>
public sealed partial class AddressIndex
{
    /// <summary>The weight of an ordinary word of the request or of a name.</summary>
    private const double WordWeight = 1.0;

    /// <summary>The weight of a word naming a kind of street — <i>cad</i>, <i>sok</i>, <i>st</i>.</summary>
    private const double TypeWeight = 0.25;

    /// <summary>The weight of the house number.</summary>
    private const double HouseWeight = 1.5;

    /// <summary>The weight of the unit.</summary>
    private const double UnitWeight = 0.5;

    /// <summary>What a full-address word the request did not mention costs: a full address names the district and the city too.</summary>
    private const double FullMissingWeight = 0.25;

    /// <summary>The least a word must match by for a street or a locality to be a candidate on its strength.</summary>
    private const double AnchorSimilarity = 0.7;

    /// <summary>The most streets, localities or points one request scores, so a word every street carries cannot run away.</summary>
    private const int MaximumScored = 20_000;

    /// <summary>The most streets one request scores in full; past it, those the most request words agree with.</summary>
    private const int MaximumStreets = 2_000;

    /// <summary>The most words a prefix finds.</summary>
    private const int MaximumPrefix = 200;

    /// <summary>One candidate before it is written as a place.</summary>
    private readonly record struct Candidate(double Score, GeocodePlaceKind Kind, int Point, int Group, int Locality)
    {
        /// <summary>The side a number was put on; for one between two points, the lower neighbour's number.</summary>
        public int Side { get; init; } = -1;

        /// <summary>Where two streets meet.</summary>
        public int Node { get; init; } = -1;

        /// <summary>The street that crosses it; for a number between two points, the higher neighbour's number.</summary>
        public int Other { get; init; } = -1;

        /// <summary>Where a number was put.</summary>
        public double X { get; init; }

        /// <summary>Where a number was put.</summary>
        public double Y { get; init; }

        /// <summary>The number that was put there.</summary>
        public string? Number { get; init; }
    }

    /// <summary>Finds the places a request names, best first — ADR-326 §5.5.</summary>
    /// <param name="search">The request.</param>
    /// <returns>At most <see cref="GeocodeSearch.Limit"/> places, each with its <see cref="GeocodePlace.Score"/>.</returns>
    public IReadOnlyList<GeocodePlace> Search(GeocodeSearch search)
    {
        ArgumentNullException.ThrowIfNull(search);
        ParsedAddress asked = AddressText.Parse(search.Text);

        if (asked.Words.Count == 0 && asked.HouseNumber is null)
        {
            return [];
        }

        Dictionary<int, double>[] matches = new Dictionary<int, double>[asked.Words.Count];

        for (int i = 0; i < asked.Words.Count; i++)
        {
            matches[i] = Match(asked.Words[i], last: i == asked.Words.Count - 1);
        }

        double askedWeight = asked.Words.Sum(w => Weight(w.Kind)) + (asked.HouseNumber is null ? 0 : HouseWeight)
            + (asked.Unit is null ? 0 : UnitWeight);

        Dictionary<(int Point, int Group, int Locality, int Where), Candidate> best = [];

        void Keep(Candidate c)
        {
            if (c.Score <= 0)
            {
                return;
            }

            (int, int, int, int) key = c.Point >= 0 ? (c.Point, -1, -1, 0)
                : c.Node >= 0 ? (-1, Math.Min(_groupName[c.Group], _groupName[c.Other]), Math.Max(_groupName[c.Group], _groupName[c.Other]), 1 + c.Node)
                : c.Number is not null ? (-1, c.Group, -2 - (int)c.Kind, c.Side) : (-1, c.Group, c.Locality, -1);

            if (!best.TryGetValue(key, out Candidate had) || had.Score < c.Score)
            {
                best[key] = c;
            }
        }

        foreach (Candidate c in Streets(asked, matches, askedWeight, search))
        {
            Keep(c);
        }

        foreach (Candidate c in FullAddresses(asked, matches, askedWeight))
        {
            Keep(c);
        }

        foreach (Candidate c in Localities(asked, matches, askedWeight))
        {
            Keep(c);
        }

        foreach (Candidate c in Intersections(search.Text))
        {
            Keep(c);
        }

        if (_sideSegment.Length > 0)
        {
            OnlyOnce(best);
        }

        IEnumerable<Candidate> all = best.Values;

        if (search.Kinds is { Count: > 0 } wanted)
        {
            // A unit found is an address with a house number too: a filter that wants house numbers keeps it.
            all = all.Where(c => wanted.Contains(c.Kind) || (c.Kind == GeocodePlaceKind.Subaddress && wanted.Contains(GeocodePlaceKind.House)));
        }

        List<(Candidate C, double X, double Y)> placed = [.. all.Select(c => (c, PositionOf(c).X, PositionOf(c).Y))];

        if (search.Within is { } box)
        {
            placed = [.. placed.Where(p => p.X >= box.West && p.X <= box.East && p.Y >= box.South && p.Y <= box.North)];
        }

        (double X, double Y)? near = search.Near is { } at ? (at.Longitude, at.Latitude) : null;

        List<(Candidate C, double X, double Y)> ordered =
        [
            .. placed
                .OrderByDescending(p => p.C.Score)
                .ThenBy(p => Rank(p.C.Kind))
                .ThenBy(p => near is { } n ? ((p.X - n.X) * (p.X - n.X)) + ((p.Y - n.Y) * (p.Y - n.Y)) : 0)
                .ThenBy(p => p.C.Point >= 0 ? _pointIds[p.C.Point] : long.MaxValue)
                .Take(Math.Max(1, search.Limit)),
        ];

        List<GeocodePlace> places = new(ordered.Count);

        for (int i = 0; i < ordered.Count; i++)
        {
            bool tied = (i > 0 && ordered[i - 1].C.Score == ordered[i].C.Score)
                || (i + 1 < ordered.Count && ordered[i + 1].C.Score == ordered[i].C.Score);
            places.Add(Place(ordered[i].C, tied ? "T" : "M"));
        }

        return places;
    }

    private static double Weight(AddressWordKind kind) => kind == AddressWordKind.Type ? TypeWeight : WordWeight;

    private static int Rank(GeocodePlaceKind kind) => kind switch
    {
        GeocodePlaceKind.Subaddress => 0,
        GeocodePlaceKind.House => 1,
        GeocodePlaceKind.StreetInt => 2,
        GeocodePlaceKind.PointAddressInt => 3,
        GeocodePlaceKind.StreetAddress => 4,
        GeocodePlaceKind.StreetAddressExt => 5,
        GeocodePlaceKind.Street => 6,
        GeocodePlaceKind.Postcode => 7,
        _ => 8,
    };

    /// <summary>The index's words a request word matches, each with how well: exactly, as a prefix, or fuzzily.</summary>
    private Dictionary<int, double> Match(AddressWord word, bool last)
    {
        Dictionary<int, double> found = [];
        string text = word.Text;

        if (_wordIds.TryGetValue(text, out int exact))
        {
            found[exact] = 1.0;
        }

        // Numbers and type words are matched as they are: 12 is not 13, and cad is not sok.
        if (word.Kind != AddressWordKind.Word)
        {
            return found;
        }

        if (last && text.Length >= 2)
        {
            int at = Array.BinarySearch(_vocabulary, text, StringComparer.Ordinal);
            int from = at >= 0 ? at : ~at;
            int taken = 0;

            for (int i = from; i < _vocabulary.Length && taken < MaximumPrefix
                && _vocabulary[i].StartsWith(text, StringComparison.Ordinal); i++, taken++)
            {
                double sim = 0.7 + (0.3 * text.Length / _vocabulary[i].Length);
                found[i] = Math.Max(found.GetValueOrDefault(i), sim);
            }
        }

        if (found.ContainsKey(exact) && _wordIds.ContainsKey(text))
        {
            return found;
        }

        int tolerance = AddressText.Tolerance(text.Length);

        if (tolerance == 0)
        {
            return found;
        }

        for (int length = Math.Max(1, text.Length - tolerance); length <= text.Length + tolerance && length < _byLength.Length; length++)
        {
            foreach (int id in _byLength[length])
            {
                string candidate = _vocabulary[id];

                // Cheap first: a fuzzy match keeps the first letter or the second.
                if (candidate[0] != text[0] && (candidate.Length < 2 || text.Length < 2 || candidate[1] != text[1]))
                {
                    continue;
                }

                int d = AddressText.Distance(text, candidate, tolerance);

                if (d <= tolerance)
                {
                    double sim = 1.0 - (0.15 * d);
                    found[id] = Math.Max(found.GetValueOrDefault(id), sim);
                }
            }
        }

        return found;
    }

    // ------------------------------------------------------------------------------------------------- streets

    private IEnumerable<Candidate> Streets(ParsedAddress asked, Dictionary<int, double>[] matches, double askedWeight, GeocodeSearch search)
    {
        // How many of the request's words each street carries — in its name or its localities — so that when a common
        // word names thousands of streets, the ones the rest of the request agrees with are the ones scored.
        Dictionary<int, double> groups = [];

        for (int i = 0; i < asked.Words.Count; i++)
        {
            if (asked.Words[i].Kind == AddressWordKind.Type)
            {
                continue;
            }

            foreach ((int word, double sim) in matches[i])
            {
                if (sim < AnchorSimilarity)
                {
                    continue;
                }

                foreach (int name in _streetNamesOfWord[word])
                {
                    foreach (int g in _groupsOfName[name])
                    {
                        groups[g] = groups.GetValueOrDefault(g) + sim;
                    }
                }
            }
        }

        if (groups.Count > MaximumStreets)
        {
            HashSet<int> localWords = [];

            for (int i = 0; i < asked.Words.Count; i++)
            {
                foreach ((int word, double sim) in matches[i])
                {
                    if (sim >= AnchorSimilarity)
                    {
                        localWords.Add(word);
                    }
                }
            }

            foreach (int g in groups.Keys.ToArray())
            {
                foreach (int l in (ReadOnlySpan<int>)[_groupNeighborhood[g], _groupDistrict[g], _groupCity[g]])
                {
                    if (l >= 0 && _nameWordIds[_localityName[l]].Any(localWords.Contains))
                    {
                        groups[g] += 1;
                    }
                }
            }
        }

        IEnumerable<int> chosen = groups.Count > MaximumStreets
            ? groups.OrderByDescending(kv => kv.Value).Take(MaximumStreets).Select(kv => kv.Key)
            : groups.Keys;

        foreach (int g in chosen)
        {
            foreach (Candidate c in ScoreStreet(g, asked, matches, askedWeight, search))
            {
                yield return c;
            }
        }
    }

    /// <summary>A target a request word can be given to: a word of the street's name or of one of its localities.</summary>
    private readonly record struct Target(int WordId, AddressWordKind Kind, bool Street);

    /// <summary>
    /// A street's candidates: the street itself (<c>StreetName</c>), and the address point the request's house number
    /// names on it when there is one — both, so a filter for either finds it (ADR-326 §5.5).
    /// </summary>
    private List<Candidate> ScoreStreet(int g, ParsedAddress asked, Dictionary<int, double>[] matches, double askedWeight, GeocodeSearch search)
    {
        List<Target> targets = [];
        AddressWord[] streetWords = _nameWords[_groupName[g]];
        int[] streetIds = _nameWordIds[_groupName[g]];

        for (int k = 0; k < streetIds.Length; k++)
        {
            targets.Add(new Target(streetIds[k], streetWords[k].Kind, Street: true));
        }

        foreach (int l in (ReadOnlySpan<int>)[_groupNeighborhood[g], _groupDistrict[g], _groupCity[g]])
        {
            if (l < 0)
            {
                continue;
            }

            int name = _localityName[l];

            for (int k = 0; k < _nameWordIds[name].Length; k++)
            {
                targets.Add(new Target(_nameWordIds[name][k], _nameWords[name][k].Kind, Street: false));
            }
        }

        (bool[] used, bool[] taken, double matched) = Assign(asked, matches, targets);

        bool anchored = false;
        double missing = 0;

        for (int t = 0; t < targets.Count; t++)
        {
            if (!targets[t].Street)
            {
                continue;
            }

            if (taken[t] && targets[t].Kind != AddressWordKind.Type)
            {
                anchored = true;
            }

            if (!taken[t])
            {
                missing += Weight(targets[t].Kind);
            }
        }

        if (!anchored)
        {
            return [];
        }

        int start = _groupStart[g], count = _groupCount[g];
        string? house = asked.HouseNumber;
        double extraAsked = 0;

        // Numbers the street's name did not take: a postal code of this street, then the house number.
        for (int i = 0; i < asked.Words.Count; i++)
        {
            if (used[i] || asked.Words[i].Kind != AddressWordKind.Number)
            {
                continue;
            }

            string number = asked.Words[i].Text;

            if (_postalCodes.Contains(number) && (HasPostal(start, count, number) || SideHasPostal(g, number)))
            {
                used[i] = true;
                matched += WordWeight;
                continue;
            }

            if (house is null)
            {
                house = number;
                used[i] = true;

                // Asked as a number word (weight 1); as the house number it weighs what a house number weighs.
                extraAsked += HouseWeight - WordWeight;
            }
        }

        int point = -1;
        GeocodePlaceKind kind = GeocodePlaceKind.Street;
        double streetMatched = matched;

        if (house is not null)
        {
            string baseNumber = AddressText.BaseNumber(house);
            int exactAt = -1, unitAt = -1, baseAt = -1;

            for (int i = start; i < start + count; i++)
            {
                string? h = S(_house[i]);

                if (h is null)
                {
                    continue;
                }

                if (h == house)
                {
                    if (exactAt < 0)
                    {
                        exactAt = i;
                    }

                    if (asked.Unit is not null && S(_unitCanonical[i]) == asked.Unit)
                    {
                        unitAt = i;
                        break;
                    }
                }
                else if (baseAt < 0 && AddressText.BaseNumber(h) == baseNumber)
                {
                    baseAt = i;
                }
            }

            if (unitAt >= 0)
            {
                point = unitAt;
                kind = GeocodePlaceKind.Subaddress;
                matched += HouseWeight + UnitWeight;
            }
            else if (exactAt >= 0)
            {
                point = exactAt;
                kind = GeocodePlaceKind.House;
                matched += HouseWeight;
            }
            else if (baseAt >= 0)
            {
                point = baseAt;
                kind = GeocodePlaceKind.House;
                matched += 0.8 * HouseWeight;
            }
        }

        double of = askedWeight + extraAsked + missing;
        List<Candidate> found = [new Candidate(Score(streetMatched, of), GeocodePlaceKind.Street, -1, g, -1)];

        if (kind != GeocodePlaceKind.Street)
        {
            found.Add(new Candidate(Score(matched, of), kind, point, g, -1));
        }

        // A number that has a point of its own is there, and nowhere else on its street (ADR-380 §5.4).
        if (house is null || (point >= 0 && S(_house[point]) == house)
            || !int.TryParse(AddressText.BaseNumber(house), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int asNumber))
        {
            return found;
        }

        // Letters after the number (12a) are not in a range: the number is found, the letter is not.
        double whole = AddressText.BaseNumber(house) == house ? 1.0 : 0.8;

        // Between two numbered points comes before along the street's range, and one answer is enough (ADR-380 §5.4).
        bool put = false;

        if (search.BetweenPoints && point < 0 && (search.Kinds is not { Count: > 0 } wanted || wanted.Contains(GeocodePlaceKind.PointAddressInt))
            && BetweenPoints(g, asNumber) is { } between)
        {
            put = true;
            found.Add(new Candidate(Score(streetMatched + (whole * HouseWeight), of), GeocodePlaceKind.PointAddressInt, -1, g, -1)
            {
                X = between.X, Y = between.Y, Side = between.Low, Other = between.High, Number = house,
            });
        }

        foreach ((int side, double part, GeocodePlaceKind how, double weight) in put ? [] : OnSides(g, asNumber, search.OutOfRange))
        {
            (double x, double y) = Along(_sideSegment[side], part, _sideWhich[side]);
            found.Add(new Candidate(Score(streetMatched + (weight * whole * HouseWeight), of), how, -1, g, -1) { X = x, Y = y, Side = side, Number = house });
        }

        return found;
    }

    private bool SideHasPostal(int g, string folded)
    {
        for (int i = _groupSideStart[g]; i < _groupSideStart[g] + _groupSideCount[g]; i++)
        {
            if (S(_sidePostal[i]) is { } p && AddressText.Fold(p).Replace(" ", string.Empty, StringComparison.Ordinal) == folded)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasPostal(int start, int count, string folded)
    {
        for (int i = start; i < start + count; i++)
        {
            if (S(_postal[i]) is { } p && AddressText.Fold(p).Replace(" ", string.Empty, StringComparison.Ordinal) == folded)
            {
                return true;
            }
        }

        return false;
    }

    private static double Score(double matched, double of) =>
        of <= 0 ? 0 : Math.Round(Math.Min(100.0, 100.0 * matched / of), 2);

    /// <summary>
    /// Gives each request word to at most one target and each target to at most one word, the best-matching pairs first,
    /// a street word before a locality word when they match alike.
    /// </summary>
    private static (bool[] Used, bool[] Taken, double Matched) Assign(
        ParsedAddress asked, Dictionary<int, double>[] matches, List<Target> targets)
    {
        List<(int Word, int Target, double Sim)> pairs = [];

        for (int i = 0; i < asked.Words.Count; i++)
        {
            for (int t = 0; t < targets.Count; t++)
            {
                if (matches[i].TryGetValue(targets[t].WordId, out double sim))
                {
                    pairs.Add((i, t, sim));
                }
            }
        }

        pairs.Sort((a, b) =>
        {
            int c = b.Sim.CompareTo(a.Sim);
            return c != 0 ? c : targets[b.Target].Street.CompareTo(targets[a.Target].Street);
        });

        bool[] used = new bool[asked.Words.Count];
        bool[] taken = new bool[targets.Count];
        double matched = 0;

        foreach ((int word, int target, double sim) in pairs)
        {
            if (used[word] || taken[target])
            {
                continue;
            }

            used[word] = true;
            taken[target] = true;

            // A word written as the street's name, given to a locality, counts for less (ADR-326 §5.5).
            double placed = asked.Words[word].StreetSide && !targets[target].Street ? 0.85 : 1.0;
            matched += sim * placed * Weight(asked.Words[word].Kind);
        }

        return (used, taken, matched);
    }

    // ------------------------------------------------------------------------------------------- full addresses

    private IEnumerable<Candidate> FullAddresses(ParsedAddress asked, Dictionary<int, double>[] matches, double askedWeight)
    {
        if (_fullPoints.Length == 0)
        {
            yield break;
        }

        // Candidates from the rarest anchoring word, so a word every address carries does not make every address one. Its
        // rarity is the length of its postings, read before any set is gathered: gathering every word's set to find the
        // smallest was most of a full-address layer's slow tail (D-527).
        int rarest = -1;
        long fewest = long.MaxValue;

        for (int i = 0; i < asked.Words.Count; i++)
        {
            if (asked.Words[i].Kind == AddressWordKind.Type)
            {
                continue;
            }

            long size = 0;

            foreach ((int word, double sim) in matches[i])
            {
                if (sim >= AnchorSimilarity)
                {
                    size += _fullNamesOfWord[word].Length;
                }
            }

            if (size > 0 && size < fewest)
            {
                fewest = size;
                rarest = i;
            }
        }

        if (rarest < 0)
        {
            yield break;
        }

        HashSet<int> names = [];

        foreach ((int word, double sim) in matches[rarest])
        {
            if (sim >= AnchorSimilarity)
            {
                names.UnionWith(_fullNamesOfWord[word]);
            }
        }

        // The marked house number and unit are words of a full address too.
        List<AddressWord> words = [.. asked.Words];
        List<Dictionary<int, double>> wordMatches = [.. matches];

        foreach (string? extra in (ReadOnlySpan<string?>)[asked.HouseNumber, asked.Unit])
        {
            if (extra is not null)
            {
                words.Add(new AddressWord(extra, AddressWordKind.Number));
                wordMatches.Add(_wordIds.TryGetValue(extra, out int id) ? new Dictionary<int, double> { [id] = 1.0 } : []);
            }
        }

        IEnumerable<int> chosen = names;

        if (names.Count > MaximumStreets)
        {
            // As for streets: when the rarest word is still common, the addresses the most of the request's other words
            // agree with are the ones scored (D-527), where an arbitrary 20,000 of them were.
            Dictionary<int, double> agree = new(names.Count);

            foreach (int name in names)
            {
                agree[name] = 0;
            }

            for (int i = 0; i < words.Count; i++)
            {
                if (i == rarest || words[i].Kind == AddressWordKind.Type)
                {
                    continue;
                }

                foreach ((int word, double sim) in wordMatches[i])
                {
                    if (sim < AnchorSimilarity)
                    {
                        continue;
                    }

                    foreach (int name in _fullNamesOfWord[word])
                    {
                        if (agree.TryGetValue(name, out double had))
                        {
                            agree[name] = had + sim;
                        }
                    }
                }
            }

            chosen = agree.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(MaximumStreets).Select(kv => kv.Key);
        }

        ParsedAddress all = new(words, null, null);
        Dictionary<int, double>[] allMatches = [.. wordMatches];
        int houseAt = words.Count - (asked.Unit is null ? 1 : 2);

        foreach (int name in chosen)
        {
            List<Target> targets = new(_fullStart[name + 1] - _fullStart[name]);

            for (int k = _fullStart[name]; k < _fullStart[name + 1]; k++)
            {
                int coded = _fullWords[k];
                targets.Add(new Target(coded >> 1, (coded & 1) == 1 ? AddressWordKind.Type : AddressWordKind.Word, Street: true));
            }

            (_, bool[] taken, double matched) = Assign(all, allMatches, targets);

            if (asked.HouseNumber is not null && taken.Length > 0)
            {
                // The house number counts as a house number, not a word.
                if (allMatches[houseAt].Count > 0
                    && targets.Select((t, k) => (t, k)).Any(p => taken[p.k] && allMatches[houseAt].ContainsKey(p.t.WordId)))
                {
                    matched += HouseWeight - WordWeight;
                }
            }

            double missing = 0;

            for (int t = 0; t < targets.Count; t++)
            {
                if (!taken[t])
                {
                    missing += FullMissingWeight * Weight(targets[t].Kind);
                }
            }

            double score = Score(matched, askedWeight + missing);

            for (int at = _fullPointStart[name]; at < _fullPointStart[name + 1]; at++)
            {
                yield return new Candidate(score, GeocodePlaceKind.House, _fullPoints[at], -1, -1);
            }
        }
    }

    // ----------------------------------------------------------------------------------------------- localities

    private IEnumerable<Candidate> Localities(ParsedAddress asked, Dictionary<int, double>[] matches, double askedWeight)
    {
        HashSet<int> localities = [];

        for (int i = 0; i < asked.Words.Count && localities.Count < MaximumScored; i++)
        {
            if (asked.Words[i].Kind == AddressWordKind.Type)
            {
                continue;
            }

            foreach ((int word, double sim) in matches[i])
            {
                if (sim < AnchorSimilarity)
                {
                    continue;
                }

                foreach (int name in _localityNamesOfWord[word])
                {
                    foreach (int l in _localitiesOfName[name])
                    {
                        localities.Add(l);
                    }
                }
            }
        }

        foreach (int l in localities)
        {
            List<Target> targets = [];
            int own = _localityName[l];

            for (int k = 0; k < _nameWordIds[own].Length; k++)
            {
                targets.Add(new Target(_nameWordIds[own][k], _nameWords[own][k].Kind, Street: true));
            }

            for (int parent = _localityParent[l]; parent >= 0; parent = _localityParent[parent])
            {
                int name = _localityName[parent];

                for (int k = 0; k < _nameWordIds[name].Length; k++)
                {
                    targets.Add(new Target(_nameWordIds[name][k], _nameWords[name][k].Kind, Street: false));
                }
            }

            (_, bool[] taken, double matched) = Assign(asked, matches, targets);
            bool anchored = false;
            double missing = 0;

            for (int t = 0; t < targets.Count; t++)
            {
                if (targets[t].Street && taken[t] && targets[t].Kind != AddressWordKind.Type)
                {
                    anchored = true;
                }

                // A locality's own type word (Mahallesi) is not missed: "Kavaklıdere" names the mahalle whole.
                if (targets[t].Street && !taken[t] && targets[t].Kind != AddressWordKind.Type)
                {
                    missing += WordWeight;
                }
            }

            if (anchored)
            {
                yield return new Candidate(
                    Score(matched, askedWeight + missing), _localityKind[l], -1, -1, l);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------- the answer

    private (double X, double Y) PositionOf(Candidate c) =>
        c.Point >= 0 ? (_x[c.Point], _y[c.Point])
        : c.Node >= 0 ? (_nodeX[c.Node], _nodeY[c.Node])
        : c.Number is not null ? (c.X, c.Y)
        : c.Group >= 0 ? (_groupX[c.Group], _groupY[c.Group])
        : (_localityX[c.Locality], _localityY[c.Locality]);

    /// <summary>The display names of a street's or a point's mahalle, ilçe and il.</summary>
    private (string? Neighborhood, string? District, string? City) LocalitiesOf(int group) =>
        group < 0
            ? (null, null, null)
            : (Display(_groupNeighborhood[group]), Display(_groupDistrict[group]), Display(_groupCity[group]));

    private string? Display(int locality) => locality >= 0 ? S(_localityDisplay[locality]) : null;

    private GeocodePlace Place(Candidate c, string status)
    {
        (double x, double y) = PositionOf(c);

        if (c.Point >= 0)
        {
            int p = c.Point;
            int g = _street[p];
            (string? neighborhood, string? district, string? city) = LocalitiesOf(g);

            return new GeocodePlace(x, y, c.Kind, "P" + _pointIds[p].ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                HouseNumber = S(_houseDisplay[p]),
                Street = g >= 0 ? S(_groupDisplay[g]) : null,
                Neighborhood = neighborhood,
                District = district,
                City = city,
                Postcode = S(_postal[p]),
                Unit = S(_unit[p]),
                Name = g < 0 && _full[p] >= 0 ? FullText(p) : null,
                Score = c.Score,
                Status = status,
            };
        }

        if (c.Node >= 0 || c.Number is not null)
        {
            return StreetPlace(c, status);
        }

        if (c.Group >= 0)
        {
            int g = c.Group;
            (string? neighborhood, string? district, string? city) = LocalitiesOf(g);
            GeocodeBox box = Pad(_groupBox[g], 0.0005);

            return new GeocodePlace(x, y, GeocodePlaceKind.Street, "S" + AddressText.StableHash(GroupKey(g)))
            {
                Street = S(_groupDisplay[g]),
                Neighborhood = neighborhood,
                District = district,
                City = city,
                Extent = box,
                Score = c.Score,
                Status = status,
            };
        }

        int l = c.Locality;
        string? own = Display(l);
        GeocodePlace place = new(x, y, _localityKind[l], "L" + AddressText.StableHash(Key(l)))
        {
            Name = _localityKind[l] == GeocodePlaceKind.Postcode ? null : own,
            Postcode = _localityKind[l] == GeocodePlaceKind.Postcode ? own : null,
            Extent = Pad(_localityBox[l], 0.002),
            Score = c.Score,
            Status = status,
        };

        // A mahalle is said with its ilçe and il, an ilçe with its il.
        for (int parent = _localityParent[l]; parent >= 0; parent = _localityParent[parent])
        {
            place = _localityLevel[parent] switch
            {
                LocalityLevel.District => place with { District = Display(parent) },
                LocalityLevel.City => place with { City = Display(parent) },
                _ => place,
            };
        }

        return _localityLevel[l] switch
        {
            LocalityLevel.Neighborhood => place with { Neighborhood = own },
            LocalityLevel.District => place with { District = own },
            LocalityLevel.City => place with { City = own },
            _ => place,
        };
    }

    private string NameText(int name) => string.Join(' ', _nameWords[name].Select(w => w.Text));

    /// <summary>A locality's stable key: its level, its words and its parents'.</summary>
    private string Key(int locality)
    {
        if (locality < 0)
        {
            return string.Empty;
        }

        List<string> parts = [];

        for (int l = locality; l >= 0; l = _localityParent[l])
        {
            parts.Add(_localityLevel[l] + ":" + NameText(_localityName[l]));
        }

        return string.Join('/', parts);
    }

    private string? FullText(int point)
    {
        int f = _full[point];

        if (f < 0)
        {
            return null;
        }

        string[] words = new string[_fullStart[f + 1] - _fullStart[f]];

        for (int k = 0; k < words.Length; k++)
        {
            words[k] = _vocabulary[_fullWords[_fullStart[f] + k] >> 1];
        }

        return string.Join(' ', words);
    }

    private static GeocodeBox Pad(GeocodeBox box, double pad) =>
        new(box.West - pad, box.South - pad, box.East + pad, box.North + pad);

    // ------------------------------------------------------------------------------------------------- reverse

    /// <summary>
    /// The address of a position, within a distance — ADR-326 §5.6, ADR-380 §5.6: a point that is near, else the number on the nearest
    /// street, else a point that is farther. An intersection only where one is asked for.
    /// </summary>
    /// <param name="longitude">Longitude, WGS 84.</param>
    /// <param name="latitude">Latitude, WGS 84.</param>
    /// <param name="radiusMeters">How far to look.</param>
    /// <param name="kinds">The kinds wanted, or null for an address of either sort.</param>
    /// <returns>The place, or null when there is none that near.</returns>
    public GeocodePlace? Reverse(double longitude, double latitude, double radiusMeters, IReadOnlySet<GeocodePlaceKind>? kinds = null)
    {
        if (!(radiusMeters > 0))
        {
            return null;
        }

        bool any = kinds is not { Count: > 0 };
        (GeocodePlace Place, double Metres)? point = any || kinds!.Contains(GeocodePlaceKind.House) || kinds.Contains(GeocodePlaceKind.Subaddress)
            ? NearestPoint(longitude, latitude, radiusMeters) : null;

        if (point is { } near && near.Metres <= PointBeforeStreetMetres)
        {
            return near.Place;
        }

        if (!any && kinds!.Contains(GeocodePlaceKind.StreetInt) && NearestIntersection(longitude, latitude, radiusMeters) is { } meeting)
        {
            return meeting;
        }

        return (_segmentIds.Length > 0 && (any || kinds!.Contains(GeocodePlaceKind.StreetAddress) || kinds.Contains(GeocodePlaceKind.Street))
            ? NearestStreet(longitude, latitude, radiusMeters, any || kinds!.Contains(GeocodePlaceKind.StreetAddress), any || kinds!.Contains(GeocodePlaceKind.Street)) : null)
            is { } street && (point is null || street.Metres < point.Value.Metres) ? street.Place : point?.Place;
    }

    private (GeocodePlace Place, double Metres)? NearestPoint(double longitude, double latitude, double radiusMeters)
    {
        if (_pointIds.Length == 0)
        {
            return null;
        }

        const double MetresPerDegree = 111_320.0;
        double dLat = radiusMeters / MetresPerDegree;
        double dLon = radiusMeters / (MetresPerDegree * Math.Max(0.01, Math.Cos(latitude * Math.PI / 180)));

        long x0 = (long)Math.Floor((longitude - dLon) / Cell), x1 = (long)Math.Floor((longitude + dLon) / Cell);
        long y0 = (long)Math.Floor((latitude - dLat) / Cell), y1 = (long)Math.Floor((latitude + dLat) / Cell);

        int bestPoint = -1;
        double bestMetres = double.MaxValue;

        for (long cx = x0; cx <= x1; cx++)
        {
            for (long cy = y0; cy <= y1; cy++)
            {
                int at = Array.BinarySearch(_cellKeys, (cx << 32) ^ (cy & 0xffffffffL));

                if (at < 0)
                {
                    continue;
                }

                for (int k = _cellStart[at]; k < _cellStart[at + 1]; k++)
                {
                    int p = _cellPoints[k];
                    double metres = Metres(longitude, latitude, _x[p], _y[p]);

                    if (metres <= radiusMeters && (metres < bestMetres || (metres == bestMetres && _pointIds[p] < _pointIds[bestPoint])))
                    {
                        bestMetres = metres;
                        bestPoint = p;
                    }
                }
            }
        }

        if (bestPoint < 0)
        {
            return null;
        }

        GeocodePlaceKind kind = _house[bestPoint] >= 0 ? GeocodePlaceKind.House : GeocodePlaceKind.Street;
        return (Place(new Candidate(100, kind, bestPoint, -1, -1), "M") with { Kind = kind, Score = null, Status = null }, bestMetres);
    }

    /// <summary>The great-circle distance between two positions, in metres.</summary>
    private static double Metres(double lon1, double lat1, double lon2, double lat2)
    {
        const double Radius = 6_371_008.8;
        double r = Math.PI / 180;
        double dLat = (lat2 - lat1) * r, dLon = (lon2 - lon1) * r;
        double a = (Math.Sin(dLat / 2) * Math.Sin(dLat / 2))
            + (Math.Cos(lat1 * r) * Math.Cos(lat2 * r) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2));
        return 2 * Radius * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
