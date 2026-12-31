using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Graticula.Geocoding.Locators;

/// <summary>What a word of an address is, once read.</summary>
public enum AddressWordKind
{
    /// <summary>An ordinary word — a name, or a part of one.</summary>
    Word,

    /// <summary>A word naming a kind of street or place — <i>Caddesi</i>, <i>Sokak</i>, <i>Mahallesi</i>, <i>Street</i>.</summary>
    Type,

    /// <summary>
    /// A number not yet given a role: it may be part of a street's name (<i>1203. Sokak</i>), a postal code or the house
    /// number. The matcher decides, against the candidate (ADR-326 §5.4 (4)).
    /// </summary>
    Number,
}

/// <summary>One word of an address, in its compared form.</summary>
/// <param name="Text">The folded, canonical word: <c>cad</c> for <i>Caddesi</i>, <c>12a</c> for <i>12/A</i>.</param>
/// <param name="Kind">What it is.</param>
/// <param name="StreetSide">
/// Whether, in a request, the word stands just before a street-type word — <i>Malazgirt</i> in <i>Malazgirt Cad.</i> —
/// and so is more likely part of the street's name than of a locality's (ADR-326 §5.5).
/// </param>
public readonly record struct AddressWord(string Text, AddressWordKind Kind, bool StreetSide = false);

/// <summary>An address as a request gave it, read into its parts.</summary>
/// <param name="Words">The words left once the house number, the unit and the floor are taken out, in order.</param>
/// <param name="HouseNumber">The house number a marker named (<i>No:12</i>), canonical, or null.</param>
/// <param name="Unit">The unit a marker named (<i>Daire 3</i>, <i>Apt 4B</i>, <i>#4</i>), canonical, or null.</param>
public sealed record ParsedAddress(IReadOnlyList<AddressWord> Words, string? HouseNumber, string? Unit);

/// <summary>
/// The normaliser a point-address locator compares through — ADR-326 §5.4: Turkish-safe case folding, diacritics
/// removed, abbreviations made one token, house numbers in one form.
/// </summary>
/// <remarks>
/// <para>
/// <b>One function for both sides.</b> Every value the index holds and every request is read by this class, so
/// <i>Atatürk Cd.</i> in a request and <i>ATATÜRK CADDESİ</i> in a layer meet as <c>ataturk cad</c>.
/// </para>
/// <para>
/// <b>A table, not culture rules.</b> The server runs with invariant globalization, under which <c>I</c> lowers to
/// <c>i</c> and <c>İ</c> may become <c>i</c> followed by a combining dot; Turkish lowers <c>I</c> to <c>ı</c>. Folding
/// every one of <c>I</c>, <c>İ</c>, <c>ı</c> and <c>i</c> to <c>i</c>, and dropping the combining dot, makes the answer
/// the same whichever rule wrote the data and whichever the person typing assumed.
/// </para>
/// </remarks>
public static class AddressText
{
    /// <summary>Words naming a kind of street or place, each to its one token (ADR-326 §5.4 (3)).</summary>
    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        // Turkish
        ["cadde"] = "cad", ["caddesi"] = "cad", ["cad"] = "cad", ["cd"] = "cad", ["cadd"] = "cad",
        ["sokak"] = "sok", ["sokagi"] = "sok", ["sok"] = "sok", ["sk"] = "sok", ["sokaq"] = "sok",
        ["mahalle"] = "mah", ["mahallesi"] = "mah", ["mah"] = "mah", ["mh"] = "mah", ["mahal"] = "mah",
        ["bulvar"] = "blv", ["bulvari"] = "blv", ["blv"] = "blv", ["bulv"] = "blv", ["bul"] = "blv",
        ["meydan"] = "meydan", ["meydani"] = "meydan", ["myd"] = "meydan",
        ["apartman"] = "apt", ["apartmani"] = "apt", ["apt"] = "apt", ["ap"] = "apt",

        // English
        ["street"] = "st", ["st"] = "st", ["str"] = "st",
        ["avenue"] = "ave", ["ave"] = "ave", ["av"] = "ave",
        ["road"] = "rd", ["rd"] = "rd",
        ["boulevard"] = "blv", ["blvd"] = "blv",
        ["drive"] = "dr", ["dr"] = "dr",
        ["lane"] = "ln", ["ln"] = "ln",
        ["square"] = "meydan", ["sq"] = "meydan",
        ["apartment"] = "apt",
    };

    /// <summary>Words after which a number is the house number.</summary>
    private static readonly HashSet<string> HouseMarkers = new(StringComparer.Ordinal) { "no", "nr", "numara", "number", "num" };

    /// <summary>Words after which a number is a unit. <c>d</c> counts only when a number follows.</summary>
    private static readonly HashSet<string> UnitMarkers = new(StringComparer.Ordinal) { "daire", "unit", "suite", "ste", "#", "flat" };

    /// <summary>Words after which a number is a floor, dropped with it. <c>k</c> counts only when a number follows.</summary>
    private static readonly HashSet<string> FloorMarkers = new(StringComparer.Ordinal) { "kat", "floor", "fl" };

    /// <summary>
    /// A text lower-cased and stripped of its diacritics, Turkish-safe; characters other than letters are kept as they
    /// are.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The folded text.</returns>
    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder folded = new(text.Length);

        foreach (char c in text)
        {
            AppendFolded(folded, c);
        }

        return folded.ToString();
    }

    /// <summary>One character folded onto <paramref name="into"/>; a combining mark is dropped.</summary>
    private static void AppendFolded(StringBuilder into, char c)
    {
        // Combining diacritical marks (U+0300–U+036F): what a decomposed İ, é or ş leaves behind.
        if (c is >= '̀' and <= 'ͯ')
        {
            return;
        }

        switch (c)
        {
            case 'I' or 'İ' or 'ı' or 'i' or 'Í' or 'í' or 'Ì' or 'ì' or 'Î' or 'î' or 'Ï' or 'ï':
                into.Append('i');
                return;
            case 'Ç' or 'ç' or 'Ć' or 'ć' or 'Č' or 'č':
                into.Append('c');
                return;
            case 'Ğ' or 'ğ':
                into.Append('g');
                return;
            case 'Ö' or 'ö' or 'Ó' or 'ó' or 'Ò' or 'ò' or 'Ô' or 'ô' or 'Õ' or 'õ' or 'Ø' or 'ø':
                into.Append('o');
                return;
            case 'Ş' or 'ş' or 'Ś' or 'ś' or 'Š' or 'š' or 'Ș' or 'ș':
                into.Append('s');
                return;
            case 'Ü' or 'ü' or 'Ú' or 'ú' or 'Ù' or 'ù' or 'Û' or 'û':
                into.Append('u');
                return;
            case 'Â' or 'â' or 'Á' or 'á' or 'À' or 'à' or 'Ä' or 'ä' or 'Ã' or 'ã' or 'Å' or 'å' or 'Ā' or 'ā':
                into.Append('a');
                return;
            case 'É' or 'é' or 'È' or 'è' or 'Ê' or 'ê' or 'Ë' or 'ë' or 'Ē' or 'ē' or 'Ę' or 'ę':
                into.Append('e');
                return;
            case 'Ñ' or 'ñ' or 'Ń' or 'ń':
                into.Append('n');
                return;
            case 'Ž' or 'ž' or 'Ź' or 'ź' or 'Ż' or 'ż':
                into.Append('z');
                return;
            case 'Ł' or 'ł':
                into.Append('l');
                return;
            case 'ß':
                into.Append("ss");
                return;
            default:
                into.Append(char.ToLowerInvariant(c));
                return;
        }
    }

    /// <summary>
    /// The raw tokens of a text: folded, punctuation made a space, <c>/</c> and <c>-</c> kept only inside a house number,
    /// a marker glued to its number (<i>No:12</i>, <i>D5</i>) split from it, and a single letter after a number joined to
    /// it (<i>12 A</i>).
    /// </summary>
    private static List<string> Tokens(string text)
    {
        StringBuilder spaced = new(text.Length + 8);

        foreach (char c in text)
        {
            if (c == '#')
            {
                spaced.Append(" # ");
            }
            else if (char.IsLetterOrDigit(c) || c is '/' or '-' || c is >= '̀' and <= 'ͯ')
            {
                AppendFolded(spaced, c);
            }
            else
            {
                spaced.Append(' ');
            }
        }

        List<string> tokens = [];

        foreach (string raw in spaced.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Contains('/', StringComparison.Ordinal) || raw.Contains('-', StringComparison.Ordinal))
            {
                if (IsHouseNumberShape(raw))
                {
                    tokens.Add(raw);
                    continue;
                }

                foreach (string part in raw.Split(['/', '-'], StringSplitOptions.RemoveEmptyEntries))
                {
                    AddSplitting(tokens, part);
                }

                continue;
            }

            AddSplitting(tokens, raw);
        }

        // "12 A" — a single letter after a number is its suffix, unless the letter is a marker a number follows (D 3, K 2).
        List<string> joined = new(tokens.Count);

        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];

            if (joined.Count > 0 && token.Length == 1 && char.IsAsciiLetter(token[0])
                && IsDigits(joined[^1])
                && !((token is "d" or "k") && i + 1 < tokens.Count && StartsWithDigit(tokens[i + 1])))
            {
                joined[^1] += token;
                continue;
            }

            joined.Add(token);
        }

        return joined;
    }

    /// <summary>Adds a token, splitting a marker glued to its number: <i>no12</i>, <i>d5</i>, <i>k3</i>.</summary>
    private static void AddSplitting(List<string> tokens, string token)
    {
        foreach (string marker in (ReadOnlySpan<string>)["numara", "daire", "kat", "no", "nr", "d", "k"])
        {
            if (token.Length > marker.Length && token.StartsWith(marker, StringComparison.Ordinal) && char.IsAsciiDigit(token[marker.Length]))
            {
                tokens.Add(marker);
                tokens.Add(token[marker.Length..]);
                return;
            }
        }

        tokens.Add(token);
    }

    private static bool IsDigits(string s)
    {
        if (s.Length == 0)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWithDigit(string s) => s.Length > 0 && char.IsAsciiDigit(s[0]);

    /// <summary>An English ordinal: <i>5th</i>, <i>21st</i>, <i>2nd</i>, <i>3rd</i>.</summary>
    private static bool IsOrdinal(string s) =>
        s.Length > 2 && IsDigits(s[..^2]) && s[^2..] is "st" or "nd" or "rd" or "th";

    /// <summary>
    /// Whether a token has a house number's shape: digits, optionally a letter or two (<i>12a</i>), or digits, a
    /// <c>/</c> or <c>-</c>, and a letter or two or a few digits (<i>12/a</i>, <i>12-3</i>).
    /// </summary>
    private static bool IsHouseNumberShape(string s)
    {
        int i = 0;

        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
        }

        if (i == 0)
        {
            return false;
        }

        if (i == s.Length)
        {
            return true;
        }

        if (s[i] is '/' or '-')
        {
            string rest = s[(i + 1)..];
            return (rest.Length is 1 or 2 && IsLetters(rest)) || (rest.Length is >= 1 and <= 4 && IsDigits(rest));
        }

        string suffix = s[i..];
        return suffix.Length is 1 or 2 && IsLetters(suffix) && !IsOrdinal(s);
    }

    private static bool IsLetters(string s)
    {
        foreach (char c in s)
        {
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A house number in its one compared form: <i>12/A</i>, <i>12A</i>, <i>12-A</i> → <c>12a</c>; <i>12/3</i> →
    /// <c>12/3</c>; leading zeros dropped; null for a value that is not a house number.
    /// </summary>
    /// <param name="raw">The value as written, in a layer or a request.</param>
    /// <returns>The canonical number, or null.</returns>
    public static string? HouseNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        List<string> tokens = Tokens(raw);

        // A value a layer holds as "No: 12/A" or "12 A" reads as one number.
        string? found = null;

        foreach (string token in tokens)
        {
            if (HouseMarkers.Contains(token))
            {
                continue;
            }

            if (found is null && IsHouseNumberShape(token))
            {
                found = token;
                continue;
            }

            // Anything else in a house-number field — "12 Blok B" — is kept whole rather than guessed at.
            return Fold(raw).Trim();
        }

        return found is null ? null : CanonicalNumber(found);
    }

    /// <summary>The canonical form of a token that has a house number's shape.</summary>
    private static string CanonicalNumber(string token)
    {
        int i = 0;

        while (i < token.Length && char.IsAsciiDigit(token[i]))
        {
            i++;
        }

        string digits = token[..i].TrimStart('0');

        if (digits.Length == 0)
        {
            digits = "0";
        }

        if (i == token.Length)
        {
            return digits;
        }

        if (token[i] is '/' or '-')
        {
            string rest = token[(i + 1)..];
            return IsLetters(rest) ? digits + rest : digits + "/" + rest.TrimStart('0');
        }

        return digits + token[i..];
    }

    /// <summary>
    /// The part of a canonical house number before its suffix: <c>12</c> for <c>12a</c> and for <c>12/3</c>.
    /// </summary>
    /// <param name="canonical">A canonical house number.</param>
    /// <returns>Its base number, or the value itself when it does not begin with a digit.</returns>
    public static string BaseNumber(string canonical)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        int i = 0;

        while (i < canonical.Length && char.IsAsciiDigit(canonical[i]))
        {
            i++;
        }

        return i == 0 ? canonical : canonical[..i];
    }

    /// <summary>
    /// The words of a name a layer holds — a street, a mahalle, a city — for the index: every token a word, numbers too
    /// (<i>1203. Sokak</i> is a street whose name is a number), type words as their token.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>Its words.</returns>
    public static IReadOnlyList<AddressWord> NameWords(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return [];
        }

        List<AddressWord> words = [];

        List<string> tokens = Tokens(name);

        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            bool numberNext = i + 1 < tokens.Count && IsHouseNumberShape(tokens[i + 1]);

            // Markers say what the next number is; in a name they carry nothing of their own (No:12, D:3, Kat 2).
            if (token == "#" || HouseMarkers.Contains(token) || UnitMarkers.Contains(token) || FloorMarkers.Contains(token)
                || (token is "d" or "k" && numberNext))
            {
                continue;
            }

            if (IsHouseNumberShape(token))
            {
                words.Add(new AddressWord(CanonicalNumber(token), AddressWordKind.Word));
            }
            else if (Types.TryGetValue(token, out string? type))
            {
                words.Add(new AddressWord(type, AddressWordKind.Type));
            }
            else
            {
                words.Add(new AddressWord(Ordinal(token), AddressWordKind.Word));
            }
        }

        NameTheStreet(words);
        return words;
    }

    /// <summary>
    /// <i>Lane Street</i>, <i>Avenue Road</i>: a street whose name is itself a kind of street. Of two street types side by
    /// side with no name before them, the first is the name. Without this such a street has no word to be found by; found
    /// 2026-12-31 on San Francisco's Lane Street (ADR-380 condition 4). One rule for both sides, as everything here is.
    /// </summary>
    private static void NameTheStreet(List<AddressWord> words)
    {
        for (int i = 0; i + 1 < words.Count; i++)
        {
            if (words[i].Kind == AddressWordKind.Type && !IsLocalityType(words[i].Text)
                && words[i + 1].Kind == AddressWordKind.Type && !IsLocalityType(words[i + 1].Text)
                && !words.GetRange(0, i).Exists(w => w.Kind == AddressWordKind.Word))
            {
                words[i] = words[i] with { Kind = AddressWordKind.Word };
                return;
            }
        }
    }

    /// <summary>English ordinals written as words, as their numbers — <i>Fifth Avenue</i> is <i>5th Ave</i>.</summary>
    private static readonly Dictionary<string, string> OrdinalWords = new(StringComparer.Ordinal)
    {
        ["first"] = "1", ["second"] = "2", ["third"] = "3", ["fourth"] = "4", ["fifth"] = "5",
        ["sixth"] = "6", ["seventh"] = "7", ["eighth"] = "8", ["ninth"] = "9", ["tenth"] = "10",
    };

    /// <summary>An English ordinal as its number (<i>5th</i>, <i>Fifth</i> → <c>5</c>); any other token as it is.</summary>
    private static string Ordinal(string token) =>
        IsOrdinal(token) ? token[..^2] : OrdinalWords.TryGetValue(token, out string? number) ? number : token;

    /// <summary>
    /// A request read into its parts: the house number and unit its markers name, a floor dropped, and every other word —
    /// a number with no marker kept as a <see cref="AddressWordKind.Number"/> for the matcher to place.
    /// </summary>
    /// <param name="text">The request, as one line.</param>
    /// <returns>Its parts.</returns>
    public static ParsedAddress Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<string> tokens = Tokens(text);
        List<AddressWord> words = [];
        string? house = null;
        string? unit = null;

        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            string? next = i + 1 < tokens.Count ? tokens[i + 1] : null;
            bool numberNext = next is not null && IsHouseNumberShape(next);

            if (HouseMarkers.Contains(token) && numberNext)
            {
                house ??= CanonicalNumber(next!);
                i++;
                continue;
            }

            if ((UnitMarkers.Contains(token) || token == "d") && numberNext)
            {
                unit ??= CanonicalNumber(next!);
                i++;
                continue;
            }

            // "Apt 4" is a unit; "Gül Apt." names a building and stays a type word.
            if (Types.TryGetValue(token, out string? type) && type == "apt" && numberNext)
            {
                unit ??= CanonicalNumber(next!);
                i++;
                continue;
            }

            if ((FloorMarkers.Contains(token) || token == "k") && numberNext)
            {
                i++;
                continue;
            }

            if (HouseMarkers.Contains(token) || UnitMarkers.Contains(token) || FloorMarkers.Contains(token))
            {
                // A marker with nothing after it carries nothing.
                continue;
            }

            if (Types.TryGetValue(token, out type) || (type = MisspeltType(token)) is not null)
            {
                words.Add(new AddressWord(type, AddressWordKind.Type));
            }
            else if (IsHouseNumberShape(token))
            {
                words.Add(new AddressWord(CanonicalNumber(token), AddressWordKind.Number));
            }
            else
            {
                words.Add(new AddressWord(Ordinal(token), AddressWordKind.Word));
            }
        }

        NameTheStreet(words);

        // The words just before a street-type word are the street's: "Malazgirt Cad. Çarşı" names Malazgirt the street.
        for (int i = words.Count - 1; i >= 0; i--)
        {
            if (words[i].Kind != AddressWordKind.Type || IsLocalityType(words[i].Text))
            {
                continue;
            }

            for (int j = i - 1; j >= 0 && j >= i - 3 && words[j].Kind != AddressWordKind.Type; j--)
            {
                words[j] = words[j] with { StreetSide = true };
            }
        }

        return new ParsedAddress(words, house, unit);
    }

    /// <summary>Whether a type token names a locality rather than a street — <c>mah</c>, and <c>apt</c> a building.</summary>
    private static bool IsLocalityType(string token) => token is "mah" or "apt";

    /// <summary>
    /// The type token a misspelt street-type word stands for — <i>Cadesi</i>, <i>Caddei</i>, <i>Swkak</i> — or null. Only
    /// the spelled-out words of five letters or more are tried, within one edit, two from seven letters, so a name is
    /// not taken for a type.
    /// </summary>
    private static string? MisspeltType(string token)
    {
        if (token.Length < 5 || !IsLetters(token))
        {
            return null;
        }

        int most = token.Length >= 7 ? 2 : 1;

        foreach ((string written, string type) in Types)
        {
            if (written.Length >= 5 && Distance(token, written, most) <= most && written[0] == token[0])
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>
    /// The edit distance between two words with adjacent transpositions counted as one (optimal string alignment), or
    /// <paramref name="most"/> + 1 as soon as it is known to exceed <paramref name="most"/>.
    /// </summary>
    /// <param name="a">One word.</param>
    /// <param name="b">The other.</param>
    /// <param name="most">The largest distance of interest.</param>
    /// <returns>The distance, at most <paramref name="most"/> + 1.</returns>
    public static int Distance(string a, string b, int most)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (Math.Abs(a.Length - b.Length) > most)
        {
            return most + 1;
        }

        int n = a.Length, m = b.Length;
        Span<int> previous2 = m + 1 <= 64 ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> previous = m + 1 <= 64 ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> current = m + 1 <= 64 ? stackalloc int[m + 1] : new int[m + 1];

        for (int j = 0; j <= m; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= n; i++)
        {
            current[0] = i;
            int rowBest = current[0];

            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int value = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    value = Math.Min(value, previous2[j - 2] + 1);
                }

                current[j] = value;
                rowBest = Math.Min(rowBest, value);
            }

            if (rowBest > most)
            {
                return most + 1;
            }

            Span<int> spare = previous2;
            previous2 = previous;
            previous = current;
            current = spare;
        }

        return Math.Min(previous[m], most + 1);
    }

    /// <summary>The edit distance a word of this length may be matched within — ADR-326 §5.5.</summary>
    /// <param name="length">The word's length.</param>
    /// <returns>0 up to three letters, 1 up to five, 2 from six.</returns>
    public static int Tolerance(int length) => length <= 3 ? 0 : length <= 5 ? 1 : 2;

    /// <summary>A stable 64-bit hash of a text, as hexadecimal — for keys that must survive a rebuild.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Sixteen hexadecimal digits.</returns>
    public static string StableHash(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ulong hash = 14695981039346656037UL;

        foreach (char c in text)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
