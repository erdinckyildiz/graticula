using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Graticula.Cartography;
using Graticula.Cartography.Printing;

namespace Graticula.Reports;

/// <summary>
/// Sets a report on pages — ADR-404 §5.3: what stands where, what goes to the next page, and how a chart is drawn.
/// </summary>
/// <remarks>
/// <b>Everything is placed from the side the language is read from</b>, and <see cref="Left"/> turns that into a place on the page, so a
/// report in Arabic is the same report mirrored and no part of this has a second way of being drawn.
/// </remarks>
public sealed class ReportComposer
{
    private const double Margin = 42, Gap = 18, FootHeight = 30;

    private static readonly Rgba Ink = new(0x1d, 0x27, 0x33, 255), Quiet = new(0x4a, 0x56, 0x65, 255), Rule = new(0xd5, 0xdb, 0xe2, 255), Shade = new(0xf1, 0xf4, 0xf7, 255);

    /// <summary>The colours a dashboard's charts have, so that one started from a dashboard looks like it.</summary>
    private static readonly Rgba[] Inks =
    [
        new(0x1f, 0x5f, 0xa8, 255), new(0xb8, 0x42, 0x2e, 255), new(0x2f, 0x7a, 0x55, 255), new(0x92, 0x62, 0x0d, 255),
        new(0x6b, 0x3f, 0xa0, 255), new(0x0b, 0x61, 0x57, 255), new(0xa6, 0x3a, 0x6b, 255), new(0x4d, 0x5b, 0x70, 255),
    ];

    private static readonly TextLook
        Big = new(20, Ink, true), Head = new(12.5, Ink, true), Body = new(10, Ink), Small = new(8.5, Quiet), Cell = new(8.5, Ink), CellHead = new(8.5, Ink, true), Number = new(20, Ink, true);

    private readonly IPagedCanvas _on;
    private readonly ReportDocument _report;
    private readonly int _pages;
    private int _page;
    private double _y;

    private ReportComposer(IPagedCanvas on, ReportDocument report, int pages) => (_on, _report, _pages) = (on, report, pages);

    /// <summary>The most slices a pie is cut in: one more colour would be one of those before it.</summary>
    public static int MostSlices => Inks.Length;

    private double Wide => _report.Width - (2 * Margin);

    private double End => _report.Height - Margin - FootHeight;

    /// <summary>Draws a report and says how many pages it has.</summary>
    /// <param name="report">The report.</param>
    /// <param name="canvas">What it is drawn on.</param>
    /// <param name="pages">How many pages it has, where that is known: the foot of a page says it.</param>
    public static int Draw(ReportDocument report, IPagedCanvas canvas, int pages)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(canvas);
        ReportComposer made = new(canvas, report, pages);
        made.All();
        return made._page;
    }

    // ------------------------------------------------------------------------------------------------------ the page

    /// <summary>The left edge on the page of something <paramref name="width"/> wide that begins at <paramref name="from"/>.</summary>
    private double Left(double from, double width = 0) => _report.RightToLeft ? _report.Width - Margin - from - width : Margin + from;

    private void Next()
    {
        _on.NewPage();
        _page++;
        _y = Margin;
        double foot = _report.Height - Margin;
        string page = _report.Page(_page, _pages);
        double taken = _on.Measure(page, Small);
        Line([(0, foot - 14), (Wide, foot - 14)], 0.5, Rule);
        Say(Fit(_report.Foot, Small, Wide - taken - 20), Small, 0, foot);
        Say(page, Small, Wide - taken, foot);
    }

    private void Room(double height)
    {
        if (_y + height > End && _y > Margin)
        {
            Next();
        }
    }

    private void Say(string text, TextLook look, double from, double baseline, bool? right = null)
    {
        if (text.Length > 0)
        {
            _on.Write(text, look, Left(from, _on.Measure(text, look)), baseline, right ?? BidiLine.IsRightToLeft(text));
        }
    }

    private void SayEnd(string text, TextLook look, double to, double baseline) => Say(text, look, to - _on.Measure(text, look), baseline);

    private void Box(double from, double y, double width, double height, Rgba colour) => _on.Fill(Left(from, width), y, width, height, colour);

    private void Line((double X, double Y)[] points, double width, Rgba colour) => _on.Stroke([.. points.Select(p => (Left(p.X), p.Y))], width, colour);

    /// <summary>A line's text cut to a width, with the mark that says so.</summary>
    private string Fit(string text, TextLook look, double width)
    {
        if (_on.Measure(text, look) <= width)
        {
            return text;
        }

        StringInfo letters = new(text);
        int low = 0, high = letters.LengthInTextElements;

        while (low < high)
        {
            int middle = (low + high + 1) / 2;

            if (_on.Measure(letters.SubstringByTextElements(0, middle) + "…", look) <= width)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return (low == 0 ? string.Empty : letters.SubstringByTextElements(0, low).TrimEnd()) + "…";
    }

    /// <summary>Text in lines of a width, broken between words, and inside one that is longer than a line.</summary>
    private List<string> Lines(string text, TextLook look, double width, int most = int.MaxValue)
    {
        List<string> lines = [];

        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = string.Empty;

            foreach (string word in paragraph.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                string rest = word, with = line.Length == 0 ? word : line + " " + word;

                if (_on.Measure(with, look) <= width)
                {
                    line = with;
                    continue;
                }

                if (line.Length > 0)
                {
                    lines.Add(line);
                }

                while (_on.Measure(rest, look) > width && rest.Length > 1)
                {
                    string part = Fit(rest, look, width).TrimEnd('…');
                    part = part.Length == 0 ? new StringInfo(rest).SubstringByTextElements(0, 1) : part;
                    lines.Add(part);
                    rest = rest[part.Length..];

                    if (lines.Count > most)
                    {
                        break;
                    }
                }

                line = rest;
            }

            lines.Add(line);

            if (lines.Count > most)
            {
                break;
            }
        }

        if (lines.Count > most)
        {
            string last = lines[most - 1];
            lines = lines[..most];
            lines[^1] = Fit(last + " …", look, width);
        }

        return lines;
    }

    private void Paragraph(string text, TextLook look, double leading, double width)
    {
        foreach (string one in text.ReplaceLineEndings("\n").Split('\n'))
        {
            bool right = BidiLine.IsRightToLeft(one);

            foreach (string line in Lines(one, look, width))
            {
                Room(leading);
                _y += leading;
                Say(line, look, 0, _y - (leading * 0.28), right);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------ the report

    private void All()
    {
        Next();
        Paragraph(_report.Title, Big, 25, Wide);
        _y += 2;

        foreach (string line in _report.Under)
        {
            Paragraph(line, Small, 12.5, Wide);
        }

        _y += 6;
        Line([(0, _y), (Wide, _y)], 1, Ink);
        _y += Gap;

        for (int i = 0; i < _report.Blocks.Count; i++)
        {
            ReportBlock block = _report.Blocks[i];

            if (block is BreakBlock)
            {
                // A break at the top of a page, or after everything, would leave an empty page.
                if (_y > Margin && i < _report.Blocks.Count - 1)
                {
                    Next();
                }

                continue;
            }

            // A heading does not stand alone at the foot of a page.
            Room((block.Title is null ? 0 : 20) + Least(block));

            if (block.Title is { } title)
            {
                Paragraph(title, Head, 17, Wide);
                _y += 5;
            }

            if (block is ChartBlock { Measure: { } measure })
            {
                _y -= 3;
                Paragraph(measure, Small, 12, Wide);
                _y += 5;
            }

            switch (block)
            {
                case TextBlock text:
                    Paragraph(text.Text, Body, 14.5, Wide);
                    break;
                case NumbersBlock numbers:
                    Numbers(numbers);
                    break;
                case ChartBlock { Values.Count: > 0 } chart:
                    Chart(chart);
                    break;
                case TableBlock { Rows.Count: > 0 } table:
                    Table(table);
                    break;
                case PictureBlock picture:
                    Picture(picture);
                    break;
            }

            if (block.Note is { } note)
            {
                _y += 3;
                Paragraph(note, Small, 12, Wide);
            }

            _y += Gap;
        }
    }

    private double Least(ReportBlock block) => block switch
    {
        NumbersBlock => 52,
        ChartBlock { Kind: ReportChart.Bar } => 54,
        ChartBlock { Values.Count: > 0 } => ChartHeight,
        // A short table is read at once, and is not cut in two.
        TableBlock { Rows.Count: > 0 and <= 8 } table when Lay(table) is var laid && laid.Height < End - Margin - 60 => laid.Height + (table.Note is null ? 0 : 15),
        TableBlock => 54,
        PictureBlock picture => PictureSize(picture).Height + LegendHeight(picture),
        _ => 30,
    };

    private void Numbers(NumbersBlock block)
    {
        const double Least = 118, Between = 10;
        int across = Math.Clamp((int)((Wide + Between) / (Least + Between)), 1, Math.Max(1, block.Numbers.Count));
        across = Math.Min(across, block.Numbers.Count == 4 && across == 3 ? 2 : across);
        double width = (Wide - ((across - 1) * Between)) / across;

        foreach (ReportNumber[] row in block.Numbers.Chunk(across))
        {
            List<string>[] labels = [.. row.Select(n => Lines(n.Label, Small, width - 20, 2))];
            double height = 40 + (labels.Max(l => l.Count) * 11.5);
            Room(height);

            for (int i = 0; i < row.Length; i++)
            {
                double from = i * (width + Between);
                Box(from, _y, width, height, Shade);
                // A number is never cut: a wrong one would be read. It is written smaller.
                TextLook look = Number;

                while (_on.Measure(row[i].Value, look) > width - 20 && look.Size > 7)
                {
                    look = look with { Size = look.Size - 1 };
                }

                Say(row[i].Value, look, from + 10, _y + 27);

                for (int l = 0; l < labels[i].Count; l++)
                {
                    Say(labels[i][l], Small, from + 10, _y + 41 + (l * 11.5));
                }
            }

            _y += height + Between;
        }

        _y -= Between;
    }

    private (double Width, double Height) PictureSize(PictureBlock picture)
    {
        double ratio = picture.Width > 0 && picture.Height > 0 ? picture.Height / picture.Width : 0.6, most = End - Margin - 44 - LegendHeight(picture);
        return Wide * ratio <= most ? (Wide, Wide * ratio) : (most / ratio, most);
    }

    private void Picture(PictureBlock picture)
    {
        (double width, double height) = PictureSize(picture);
        Room(height);
        double from = (Wide - width) / 2;
        _on.Picture(picture.Encoded, Left(from, width), _y, width, height);
        Line([(from, _y), (from + width, _y), (from + width, _y + height), (from, _y + height), (from, _y)], 0.5, Rule);
        ScaleBar(picture, Left(from, width), _y + height, width);
        _y += height;
        Legend(picture);
    }

    /// <summary>How long a length of the map is on the ground, in its lower left corner: a map is not mirrored with the page.</summary>
    private void ScaleBar(PictureBlock picture, double left, double foot, double width)
    {
        if (!(picture.Metres > 0) || picture.Length is not { } said || width < 120)
        {
            return;
        }

        double metres = PageComposer.NiceLength(picture.Metres * Math.Min(0.22, 110 / width));
        double bar = metres / picture.Metres * width;
        string text = said(metres);
        double panel = Math.Max(bar, _on.Measure(text, Small)) + 12, x = left + 8, y = foot - 8;

        if (!(bar > 1))
        {
            return;
        }

        _on.Fill(x, y - 20, panel, 20, new Rgba(255, 255, 255, 225));
        _on.Write(text, Small with { Colour = Ink }, x + 6, y - 10.5, BidiLine.IsRightToLeft(text));
        _on.Stroke([(x + 6, y - 8), (x + 6, y - 4), (x + 6 + bar, y - 4), (x + 6 + bar, y - 8)], 1.1, Ink);
    }

    private const double LegendLeading = 15, Symbol = 11;

    /// <summary>A legend's rows beside one another: which line each stands on, and where.</summary>
    private List<(LegendLine Row, string Label, double From, int Line)> LegendLines(PictureBlock picture)
    {
        List<(LegendLine, string, double, int)> placed = [];
        double at = 0;
        int line = 0;
        bool under = false;

        foreach (LegendLine row in picture.Legend ?? [])
        {
            double before = row.Symbol is null ? 0 : Symbol + 5;
            string label = Fit(row.Label, row.Symbol is null ? CellHead : Cell, Math.Min(Wide - before, 220));
            double taken = before + _on.Measure(label, row.Symbol is null ? CellHead : Cell);

            // A layer's name above its own rows begins a line, so that they are not taken for the rows of the layer before it.
            if (at > 0 && (row.Symbol is null || (row.Whole && under) || at + taken > Wide))
            {
                (at, line) = (0, line + 1);
            }

            under = !row.Whole;
            placed.Add((row, label, at, line));
            at += taken + 16;
        }

        return placed;
    }

    private double LegendHeight(PictureBlock picture) => LegendLines(picture) is { Count: > 0 } rows ? 6 + ((rows[^1].Line + 1) * LegendLeading) : 0;

    private void Legend(PictureBlock picture)
    {
        foreach ((LegendLine row, string label, double from, int line) in LegendLines(picture))
        {
            double foot = _y + 6 + ((line + 1) * LegendLeading) - 4;

            if (row.Symbol is { } symbol)
            {
                _on.Picture(symbol, Left(from, Symbol), foot - Symbol + 2, Symbol, Symbol);
                Say(label, Cell, from + Symbol + 5, foot);
            }
            else
            {
                Say(label, CellHead, from, foot);
            }
        }

        _y += LegendHeight(picture);
    }

    // ------------------------------------------------------------------------------------------------------ a table

    private const double Pad = 5, Leading = 11.5;

    private static double High(List<string>[] cells) => (cells.Max(c => c.Count) * Leading) + 7;

    /// <summary>A table's words in the lines of its columns, and how high it is where it is not cut.</summary>
    private (double[] Widths, double[] Before, List<string>[] Heads, List<string>[][] Rows, double Height) Lay(TableBlock table)
    {
        int columns = table.Columns.Count;
        double[] wants = new double[columns];

        // Words that begin where a column of numbers ends stand apart from it: "2" and "39" side by side read as 239.
        double[] before = [.. table.Columns.Select((c, i) => Pad + (i > 0 && table.Columns[i - 1].Number && !c.Number ? 14 : 0))];

        for (int c = 0; c < columns; c++)
        {
            wants[c] = _on.Measure(table.Columns[c].Name, CellHead);

            foreach (IReadOnlyList<string> row in table.Rows.Take(200))
            {
                wants[c] = Math.Max(wants[c], _on.Measure(row[c].Length > 120 ? row[c][..120] : row[c], Cell));
            }

            wants[c] = Math.Min(wants[c], Wide * 0.6) + before[c] + Pad;
        }

        double[] widths = Share(wants, Wide, 34);
        List<string>[] heads = [.. table.Columns.Select((c, i) => Lines(c.Name, CellHead, widths[i] - before[i] - Pad, 3))];
        List<string>[][] rows = [.. table.Rows.Select(row => row.Select((v, c) => Lines(v, Cell, widths[c] - before[c] - Pad, 4)).ToArray())];
        return (widths, before, heads, rows, High(heads) + rows.Sum(High));
    }

    private void Table(TableBlock table)
    {
        (double[] widths, double[] before, List<string>[] heads, List<string>[][] rows, _) = Lay(table);
        int columns = table.Columns.Count;

        void Row(List<string>[] cells, TextLook look, bool head, double after = 0)
        {
            double height = High(cells);

            if (!head && _y + height + after > End)
            {
                Next();
                Row(heads, CellHead, true);
            }

            if (head)
            {
                Box(0, _y, widths.Sum(), height, Shade);
            }

            double from = 0;

            for (int c = 0; c < columns; c++)
            {
                for (int l = 0; l < cells[c].Count; l++)
                {
                    double line = _y + 11.5 + (l * Leading);

                    if (table.Columns[c].Number)
                    {
                        SayEnd(cells[c][l], look, from + widths[c] - Pad, line);
                    }
                    else
                    {
                        Say(cells[c][l], look, from + before[c], line);
                    }
                }

                from += widths[c];
            }

            _y += height;
            Line([(0, _y), (widths.Sum(), _y)], 0.5, Rule);
        }

        Row(heads, CellHead, true);

        for (int i = 0; i < rows.Length; i++)
        {
            // The last row does not begin a page alone: the one before it goes with it.
            Row(rows[i], Cell, false, i > 0 && i == rows.Length - 2 ? High(rows[i + 1]) : 0);
        }
    }

    /// <summary>
    /// What each column gets of a width: what it wants where there is room, and the widest give first where there is not, so that a narrow
    /// column of numbers is not broken for a long text beside it.
    /// </summary>
    private static double[] Share(double[] wants, double width, double least)
    {
        if (wants.Sum() <= width)
        {
            // A little room is given to all; a table of two short columns is not stretched across the page.
            double spare = Math.Min((width - wants.Sum()) / wants.Length, 24);
            return [.. wants.Select(w => w + spare)];
        }

        double low = 0, high = wants.Max();

        for (int i = 0; i < 40; i++)
        {
            double middle = (low + high) / 2;
            (low, high) = wants.Sum(w => Math.Min(w, Math.Max(middle, least))) > width ? (low, middle) : (middle, high);
        }

        double[] shared = [.. wants.Select(w => Math.Min(w, Math.Max(low, least)))];
        double sum = shared.Sum();
        return sum > width ? [.. shared.Select(w => w * width / sum)] : shared;
    }

    // ------------------------------------------------------------------------------------------------------ a chart

    private const double ChartHeight = 190;

    private void Chart(ChartBlock chart)
    {
        switch (chart.Kind)
        {
            case ReportChart.Bar:
                Bars(chart);
                break;
            case ReportChart.Pie:
                Pie(chart);
                break;
            default:
                Columns(chart);
                break;
        }
    }

    private void Bars(ChartBlock chart)
    {
        const double Each = 17;
        double least = Math.Min(0, chart.Values.Min(v => v.Value ?? 0)), most = Math.Max(0, chart.Values.Max(v => v.Value ?? 0));
        double span = most - least <= 0 ? 1 : most - least;
        double names = Math.Min(chart.Values.Max(v => _on.Measure(v.Label, Cell)), Wide * 0.36), says = chart.Values.Max(v => _on.Measure(v.Shown, Cell));
        double from = names + 8, room = Math.Max(20, Wide - from - says - 8 - (least < 0 ? says + 6 : 0)), zero = from + (least < 0 ? says + 6 : 0) + (-least / span * room);

        foreach (ChartValue value in chart.Values)
        {
            Room(Each);
            double v = value.Value ?? 0, length = Math.Abs(v) / span * room, line = _y + 11.5;
            SayEnd(Fit(value.Label, Cell, names), Cell, names, line);
            Box(v < 0 ? zero - length : zero, _y + 3, Math.Max(length, 0.5), Each - 6, Inks[0]);

            if (v < 0)
            {
                SayEnd(value.Shown, Cell, zero - length - 5, line);
            }
            else
            {
                Say(value.Shown, Cell, zero + length + 5, line);
            }

            _y += Each;
        }
    }

    /// <summary>Round numbers of an axis that hold a range: 0, 20, 40 and not 0, 17, 34.</summary>
    public static double[] Ticks(double least, double most, int about = 4)
    {
        (least, most) = (Math.Min(0, least), Math.Max(0, most));

        if (!(most - least > 0))
        {
            return [0, 1];
        }

        double raw = (most - least) / about, power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = new[] { 1, 2, 2.5, 5, 10 }.Select(s => s * power).First(s => s >= raw * 0.999);
        int first = (int)Math.Floor((least / step) + 1e-9), last = (int)Math.Ceiling((most / step) - 1e-9);
        return [.. Enumerable.Range(first, last - first + 1).Select(i => i * step)];
    }

    private void Columns(ChartBlock chart)
    {
        Room(ChartHeight);
        IReadOnlyList<ChartValue> values = chart.Values;
        double[] ticks = Ticks(values.Min(v => v.Value ?? 0), values.Max(v => v.Value ?? 0));
        string[] marks = [.. ticks.Select(chart.Axis)];
        double axis = marks.Max(m => _on.Measure(m, Small)) + 8, top = _y + 14, bottom = _y + ChartHeight - 22, each = (Wide - axis) / values.Count;
        double Height(double v) => bottom - ((v - ticks[0]) / (ticks[^1] - ticks[0]) * (bottom - top));

        for (int i = 0; i < ticks.Length; i++)
        {
            double at = Height(ticks[i]);
            Line([(axis, at), (Wide, at)], 0.5, ticks[i] == 0 ? Quiet : Rule);
            SayEnd(marks[i], Small, axis - 6, at + 3);
        }

        double widest = values.Max(v => _on.Measure(v.Shown, Small));
        bool say = widest <= each - 2;
        // Names that do not fit beside one another are left out evenly, never written over one another.
        double name = Math.Min(values.Max(v => _on.Measure(v.Label, Small)), 90);
        int step = Math.Max(1, (int)Math.Ceiling((name + 6) / each));

        // Few columns with long names keep them all, cut: a name missing under a column says nothing at all.
        if (chart.Kind == ReportChart.Column && values.Count <= 8)
        {
            step = 1;
        }

        List<(double X, double Y)> line = [];

        // Where a line comes down and goes up again, the number stands below it: above, the line runs through it.
        bool Dips(int i) => chart.Kind == ReportChart.Line && (i == 0 || values[i - 1].Value > values[i].Value) && (i == values.Count - 1 || values[i + 1].Value > values[i].Value);

        void Draw(bool open = false)
        {
            if (open && line.Count > 1)
            {
                Dashes(line[^2], line[^1]);
                line.RemoveAt(line.Count - 1);
            }

            if (line.Count > 1)
            {
                Line([.. line], 1.8, Inks[0]);
            }

            line.Clear();
        }

        for (int i = 0; i < values.Count; i++)
        {
            double middle = axis + (each * (i + 0.5));

            if (values[i].Value is { } v)
            {
                double at = Height(v), zero = Height(0);

                if (chart.Kind == ReportChart.Column)
                {
                    double width = Math.Min(each * 0.7, 44);
                    double from = middle - (width / 2), high = Math.Min(at, zero), tall = Math.Max(Math.Abs(at - zero), 0.5);
                    Box(from, high, width, tall, values[i].Open ? Pale : Inks[0]);

                    if (values[i].Open)
                    {
                        Line([(from, high), (from + width, high), (from + width, high + tall), (from, high + tall), (from, high)], 0.8, Inks[0]);
                    }
                }
                else
                {
                    line.Add((middle, at));

                    if (values.Count <= 60)
                    {
                        _on.Slice(Left(middle), at, 2.4, 0, 360, Inks[0]);
                    }
                }

                if (say)
                {
                    Say(values[i].Shown, Small, middle - (_on.Measure(values[i].Shown, Small) / 2), (v < 0 || Dips(i) ? at + 11 : at - 4));
                }
            }
            else
            {
                Draw();
            }

            if (i % step == 0)
            {
                string label = Fit(values[i].Label, Small, Math.Max((each * step) - 4, 12));
                double half = _on.Measure(label, Small) / 2;
                Say(label, Small, Math.Clamp(middle - half, 0, Math.Max(0, Wide - (2 * half))), bottom + 14);
            }
        }

        Draw(values[^1].Open);
        _y += ChartHeight;
    }

    /// <summary>What a value of a time that is not over yet is filled with.</summary>
    private static readonly Rgba Pale = new(0xd3, 0xe0, 0xef, 255);

    private void Dashes((double X, double Y) from, (double X, double Y) to)
    {
        double long_ = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        (double X, double Y) At(double way) => (from.X + ((to.X - from.X) * way / long_), from.Y + ((to.Y - from.Y) * way / long_));

        for (double way = 0; way < long_; way += 7)
        {
            Line([At(way), At(Math.Min(way + 4, long_))], 1.8, Inks[0]);
        }
    }

    private void Pie(ChartBlock chart)
    {
        double all = chart.Values.Sum(v => Math.Max(0, v.Value ?? 0));
        double height = Math.Max(ChartHeight, chart.Values.Count * 16);
        Room(height);
        double radius = (ChartHeight / 2) - 8, x = radius + 4, y = _y + (height / 2), turned = 0;
        double legend = (2 * radius) + 28, line = y - (chart.Values.Count * 8);

        for (int i = 0; i < chart.Values.Count; i++)
        {
            double part = all > 0 ? Math.Max(0, chart.Values[i].Value ?? 0) / all : 0;

            if (part > 0)
            {
                // In a mirrored page the slices begin at the top and go round the other way.
                double from = _report.RightToLeft ? 360 - turned - (part * 360) : turned;
                _on.Slice(Left(x), y, radius, from, part * 360, Inks[i % Inks.Length]);
                turned += part * 360;
            }

            string says = $"{chart.Values[i].Shown} ({_report.Percent(part)})";
            double taken = _on.Measure(says, Cell);
            Box(legend, line + 3, 9, 9, Inks[i % Inks.Length]);
            string label = Fit(chart.Values[i].Label, Cell, Wide - legend - 16 - taken - 14);
            Say(label, Cell, legend + 15, line + 11);
            Say(says, Cell with { Colour = Quiet }, legend + 15 + _on.Measure(label, Cell) + 8, line + 11);
            line += 16;
        }

        // Slices are told apart by a line between them, not by colour alone.
        double at = 0;

        foreach (ChartValue value in chart.Values.Where(v => v.Value > 0 && all > 0 && v.Value < all))
        {
            double turn = (_report.RightToLeft ? -at : at) * Math.PI / 180;
            _on.Stroke([(Left(x), y), (Left(x) + (Math.Sin(turn) * radius), y - (Math.Cos(turn) * radius))], 1.2, Rgba.White);
            at += value.Value!.Value / all * 360;
        }

        _y += height;
    }
}
