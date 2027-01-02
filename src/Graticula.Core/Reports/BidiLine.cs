using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Graticula.Reports;

/// <summary>A part of a line read one way.</summary>
/// <param name="Text">What it says, in the order it is read.</param>
/// <param name="RightToLeft">Which way.</param>
public readonly record struct BidiRun(string Text, bool RightToLeft);

/// <summary>
/// The order a line that holds both directions stands in, by the Unicode bidirectional algorithm (UAX #9) — ADR-404 §5.3.
/// </summary>
/// <remarks>
/// <b>The implicit half of it</b>: letters, numbers with their separators and signs, paired brackets and what is neutral (rules W4 to W7, N0
/// to N2, I1, I2 and L2). A mark that embeds or isolates is taken out before, because nothing here writes one that a reader would miss.
/// </remarks>
public static class BidiLine
{
    private enum Kind : byte
    {
        Left, Right, Number, ArabicNumber, Between, Sign, Mark, Neutral,
    }

    private const string Brackets = "()[]{}«»‹›「」『』【】";

    /// <summary>Whether the first letter that has a direction is read from the right.</summary>
    public static bool IsRightToLeft(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.EnumerateRunes().Select(r => Of(r.Value)).FirstOrDefault(k => k is Kind.Left or Kind.Right, Kind.Left) == Kind.Right;
    }

    /// <summary>A line's parts from the left.</summary>
    public static IReadOnlyList<BidiRun> Order(string text, bool rightToLeft)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length == 0)
        {
            return [];
        }

        Kind[] kinds = new Kind[text.Length];

        for (int i = 0; i < text.Length; i++)
        {
            kinds[i] = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? Of(char.ConvertToUtf32(text, i)) : char.IsLowSurrogate(text[i]) && i > 0 ? kinds[i - 1] : Of(text[i]);
        }

        if (!rightToLeft && !kinds.Contains(Kind.Right) && !kinds.Contains(Kind.ArabicNumber))
        {
            return [new BidiRun(text, false)];
        }

        Kind side = rightToLeft ? Kind.Right : Kind.Left;
        Weak(kinds, side);
        Pairs(text, kinds, side);
        Neutral(kinds, side);

        // Levels: numbers and what is read from the left stand one deeper among what is read from the right.
        int[] levels = [.. kinds.Select(k => rightToLeft ? (k == Kind.Right ? 1 : 2) : k == Kind.Left ? 0 : k == Kind.Right ? 1 : 2)];
        List<(int From, int To)> runs = [];

        for (int i = 1, from = 0; i <= text.Length; i++)
        {
            if (i == text.Length || levels[i] != levels[from])
            {
                runs.Add((from, i));
                from = i;
            }
        }

        // L2: from the deepest level to the first odd one, what stands together at that level or deeper is turned round.
        for (int level = levels.Max(); level >= 1; level--)
        {
            for (int i = 0; i < runs.Count; i++)
            {
                int j = i;

                while (j < runs.Count && levels[runs[j].From] >= level)
                {
                    j++;
                }

                if (j - i > 1)
                {
                    runs.Reverse(i, j - i);
                }

                i = Math.Max(i, j);
            }
        }

        return [.. runs.Select(r => new BidiRun(text[r.From..r.To], levels[r.From] % 2 == 1))];
    }

    private static Kind Of(int codePoint)
    {
        if (codePoint is (>= 0x0660 and <= 0x0669) or 0x066B or 0x066C)
        {
            return Kind.ArabicNumber;
        }

        switch (codePoint)
        {
            case '+' or '-' or '.' or ',' or ':' or '/' or 0x00A0 or 0x202F or 0x2212 or 0x2019:
                return Kind.Between;
            case '%' or '#' or '°' or 0x2030 or 0x066A:
                return Kind.Sign;
        }

        UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(codePoint);
        return category switch
        {
            UnicodeCategory.CurrencySymbol => Kind.Sign,
            UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark => Kind.Mark,
            UnicodeCategory.DecimalDigitNumber when codePoint is < 0x80 or (>= 0x06F0 and <= 0x06F9) => Kind.Number,
            _ when codePoint is (>= 0x0590 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF) =>
                category is UnicodeCategory.OtherPunctuation or UnicodeCategory.MathSymbol ? Kind.Neutral : Kind.Right,
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber => Kind.Left,
            _ => Kind.Neutral,
        };
    }

    private static void Weak(Kind[] kinds, Kind side)
    {
        for (int i = 0; i < kinds.Length; i++)
        {
            // W1: a mark belongs to what it stands on.
            if (kinds[i] == Kind.Mark)
            {
                kinds[i] = i == 0 ? side : kinds[i - 1];
            }
        }

        for (int i = 0; i < kinds.Length; i++)
        {
            // W4: one separator between two numbers is a part of them.
            if (kinds[i] == Kind.Between)
            {
                kinds[i] = i > 0 && i < kinds.Length - 1 && kinds[i - 1] == kinds[i + 1] && kinds[i - 1] is Kind.Number or Kind.ArabicNumber && kinds[i + 1] is Kind.Number or Kind.ArabicNumber
                    ? kinds[i - 1] : Kind.Neutral;
            }
        }

        // W5: signs beside a number are a part of it.
        for (int i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] == Kind.Sign)
            {
                int to = i;

                while (to < kinds.Length && kinds[to] == Kind.Sign)
                {
                    to++;
                }

                bool near = (i > 0 && kinds[i - 1] == Kind.Number) || (to < kinds.Length && kinds[to] == Kind.Number);
                Array.Fill(kinds, near ? Kind.Number : Kind.Neutral, i, to - i);
                i = to - 1;
            }
        }

        // W7: a number after words read from the left is a part of them.
        Kind last = side;

        for (int i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] is Kind.Left or Kind.Right)
            {
                last = kinds[i];
            }
            else if (kinds[i] == Kind.Number && last == Kind.Left)
            {
                kinds[i] = Kind.Left;
            }
        }
    }

    private static Kind Reads(Kind kind) => kind is Kind.Number or Kind.ArabicNumber ? Kind.Right : kind;

    /// <summary>N0: both brackets of a pair go with what is between them.</summary>
    private static void Pairs(string text, Kind[] kinds, Kind side)
    {
        List<(int At, int Which)> open = [];
        List<(int From, int To)> pairs = [];

        for (int i = 0; i < text.Length; i++)
        {
            int which = Brackets.IndexOf(text[i], StringComparison.Ordinal);

            if (which >= 0 && which % 2 == 0)
            {
                open.Add((i, which));
            }
            else if (which >= 0 && open.FindLastIndex(o => o.Which == which - 1) is >= 0 and var at)
            {
                pairs.Add((open[at].At, i));
                open.RemoveRange(at, open.Count - at);
            }
        }

        foreach ((int from, int to) in pairs.OrderBy(p => p.From))
        {
            bool same = false, other = false;

            for (int i = from + 1; i < to; i++)
            {
                if (Reads(kinds[i]) is Kind.Left or Kind.Right)
                {
                    same |= Reads(kinds[i]) == side;
                    other |= Reads(kinds[i]) != side;
                }
            }

            if (same || other)
            {
                Kind before = side;

                for (int i = from - 1; i >= 0; i--)
                {
                    if (Reads(kinds[i]) is Kind.Left or Kind.Right)
                    {
                        before = Reads(kinds[i]);
                        break;
                    }
                }

                kinds[from] = kinds[to] = same ? side : before != side ? before : side;
            }
        }
    }

    /// <summary>N1 and N2: what is neutral goes with both its neighbours where they agree, and with the line where they do not.</summary>
    private static void Neutral(Kind[] kinds, Kind side)
    {
        for (int i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] == Kind.Neutral)
            {
                int to = i;

                while (to < kinds.Length && kinds[to] == Kind.Neutral)
                {
                    to++;
                }

                Kind before = i == 0 ? side : Reads(kinds[i - 1]), after = to == kinds.Length ? side : Reads(kinds[to]);
                Array.Fill(kinds, before == after ? before : side, i, to - i);
                i = to - 1;
            }
        }
    }
}
