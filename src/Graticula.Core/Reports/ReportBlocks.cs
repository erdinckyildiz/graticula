using System;
using System.Collections.Generic;

namespace Graticula.Reports;

/// <summary>A part of a report with what it says already read: drawing it asks nobody anything — ADR-404 §5.3.</summary>
/// <param name="Title">What stands above it, or null.</param>
/// <param name="Note">What stands below it in small letters, or null.</param>
public abstract record ReportBlock(string? Title, string? Note);

/// <summary>Words somebody wrote, whose line ends are kept.</summary>
public sealed record TextBlock(string? Title, string Text) : ReportBlock(Title, null);

/// <summary>A number and what it is of.</summary>
public readonly record struct ReportNumber(string Label, string Value);

/// <summary>Numbers beside one another.</summary>
public sealed record NumbersBlock(string? Title, string? Note, IReadOnlyList<ReportNumber> Numbers) : ReportBlock(Title, Note);

/// <summary>How a chart is drawn.</summary>
public enum ReportChart
{
    /// <summary>Lying bars, one under another.</summary>
    Bar,

    /// <summary>Standing columns.</summary>
    Column,

    /// <summary>A line from value to value.</summary>
    Line,

    /// <summary>Slices of a whole.</summary>
    Pie,
}

/// <summary>A value of a chart.</summary>
/// <param name="Label">What it is of.</param>
/// <param name="Value">How much, or null where there is none.</param>
/// <param name="Shown">The value in words.</param>
/// <param name="Open">Whether it is of a time that is not over yet, which a reader would otherwise take for a fall.</param>
public readonly record struct ChartValue(string Label, double? Value, string Shown, bool Open = false);

/// <summary>A chart of one series.</summary>
/// <param name="Title">What stands above it.</param>
/// <param name="Note">What stands below it.</param>
/// <param name="Kind">How it is drawn.</param>
/// <param name="Values">Its values, in the order they are drawn.</param>
/// <param name="Axis">A number of its axis in words.</param>
/// <param name="Measure">What its numbers are, under a title of somebody's own, or null.</param>
public sealed record ChartBlock(string? Title, string? Note, ReportChart Kind, IReadOnlyList<ChartValue> Values, Func<double, string> Axis, string? Measure = null) : ReportBlock(Title, Note);

/// <summary>A column of a table.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Number">Whether it holds numbers, which stand at its end.</param>
public readonly record struct TableColumn(string Name, bool Number);

/// <summary>A table.</summary>
public sealed record TableBlock(string? Title, string? Note, IReadOnlyList<TableColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows) : ReportBlock(Title, Note);

/// <summary>A row of a map's legend.</summary>
/// <param name="Label">What the symbol stands for.</param>
/// <param name="Symbol">The symbol as a picture, or null for the name of a layer above its own rows.</param>
/// <param name="Whole">Whether it is a layer by itself and not one of the symbols of the layer named before it.</param>
public readonly record struct LegendLine(string Label, byte[]? Symbol, bool Whole = false);

/// <summary>A picture, as wide as the page allows.</summary>
/// <param name="Title">What stands above it.</param>
/// <param name="Note">What stands below it.</param>
/// <param name="Encoded">The picture.</param>
/// <param name="Width">Its width, in any unit.</param>
/// <param name="Height">Its height in the same.</param>
/// <param name="Legend">What its symbols stand for, where it is a map.</param>
/// <param name="Metres">How many metres of ground it is wide, where it is a map and that is known.</param>
/// <param name="Length">A length in metres in words, for the scale bar.</param>
public sealed record PictureBlock(
    string? Title, string? Note, byte[] Encoded, double Width, double Height, IReadOnlyList<LegendLine>? Legend = null, double Metres = 0, Func<double, string>? Length = null)
    : ReportBlock(Title, Note);

/// <summary>What follows begins on a page of its own.</summary>
public sealed record BreakBlock() : ReportBlock(null, null);

/// <summary>A report with everything it says.</summary>
/// <param name="Width">A page's width, in points.</param>
/// <param name="Height">Its height.</param>
/// <param name="Title">What it is called.</param>
/// <param name="Under">The lines below the title.</param>
/// <param name="Foot">What stands at the foot of every page.</param>
/// <param name="Language">The language it is written in, a BCP 47 tag.</param>
/// <param name="RightToLeft">Whether that language is read from the right.</param>
/// <param name="Page">How a page's number is said: the page and how many there are.</param>
/// <param name="Percent">How a part of a whole is said.</param>
/// <param name="Blocks">Its parts.</param>
public sealed record ReportDocument(
    double Width, double Height, string Title, IReadOnlyList<string> Under, string Foot, string Language, bool RightToLeft, Func<int, int, string> Page,
    Func<double, string> Percent, IReadOnlyList<ReportBlock> Blocks);
