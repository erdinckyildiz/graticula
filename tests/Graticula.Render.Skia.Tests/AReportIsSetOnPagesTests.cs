using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Graticula.Reports;
using SkiaSharp;
using Xunit;

namespace Graticula.Render.Skia.Tests;

/// <summary>A report is set on pages and written as a PDF whose text is text — ADR-404 §5.3.</summary>
public sealed class AReportIsSetOnPagesTests
{
    private static ReportDocument Report(bool arabic, params ReportBlock[] blocks) => new(
        595, 842, arabic ? "تقرير أسبوعي (12)" : "Weekly report", [arabic ? "من 1,234.5 إلى 12:30" : "1 January 2027"], "Graticula", arabic ? "ar" : "en", arabic,
        (page, all) => $"{page} / {all}", part => $"%{part * 100:0}", blocks);

    private static TableBlock Table(int rows) => new("Table", "A note", [new("Name", false), new("Number", true)],
        [.. Enumerable.Range(1, rows).Select(i => (IReadOnlyList<string>)[$"Row {i}", $"{i}"])]);

    private static byte[] Square()
    {
        using SKBitmap bitmap = new(32, 32);
        bitmap.Erase(new SKColor(0x7f, 0xa8, 0x6b));
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static (byte[] Pdf, int Pages) Draw(ReportDocument report)
    {
        SkiaPagedCanvasFactory factory = new();
        using IPagedCanvas count = factory.Png(report.Width, report.Height, 0, 1);
        int pages = ReportComposer.Draw(report, count, 0);
        using IPagedCanvas pdf = factory.Pdf(report.Width, report.Height, report.Title, report.Language);
        Assert.Equal(pages, ReportComposer.Draw(report, pdf, pages));
        return (pdf.Finish(), pages);
    }

    [Fact]
    public void ALongTableGoesOnOverPages()
    {
        (byte[] one, int short_) = Draw(Report(false, Table(3)));
        (byte[] many, int long_) = Draw(Report(false, Table(200)));
        Assert.Equal(1, short_);
        Assert.InRange(long_, 5, 7);
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(one, 0, 5), StringComparison.Ordinal);
        Assert.Contains("/ToUnicode", Encoding.Latin1.GetString(many), StringComparison.Ordinal);
    }

    [Fact]
    public void AShortTableIsNotCutInTwo()
    {
        // Filled so that the table's first rows would still have room, and its last would not.
        for (int lines = 30; lines < 60; lines++)
        {
            ReportDocument report = Report(false, new TextBlock(null, string.Join('\n', Enumerable.Range(1, lines))), Table(8));
            (_, int pages) = Draw(report);

            if (pages == 2)
            {
                (_, int longer) = Draw(Report(false, new TextBlock(null, string.Join('\n', Enumerable.Range(1, lines - 1))), Table(8)));
                Assert.Equal(1, longer);
                using IPagedCanvas first = new SkiaPagedCanvasFactory().Png(report.Width, report.Height, 1, 1);
                ReportComposer.Draw(report, first, pages);
                using SKBitmap shown = SKBitmap.Decode(first.Finish());
                // The heads of a table are on a ground of their own, and the first page has none.
                Assert.DoesNotContain(shown.Pixels, p => p is { Red: 0xf1, Green: 0xf4, Blue: 0xf7 });
                return;
            }
        }

        Assert.Fail("The table never went to a second page.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPartIsDrawn(bool arabic)
    {
        ChartValue[] values = [.. new[] { 12d, 30, -4, 18.5, 7 }.Select((v, i) => new ChartValue(arabic ? $"منطقة {i + 1}" : $"District {i + 1}", v, $"{v}"))];
        ReportDocument report = Report(arabic,
            new TextBlock("Text", string.Concat(Enumerable.Repeat(arabic ? "هذا نص عن Graticula Server 2 (v2.1) وعن 1,234 - 5,678 معلم (12%). " : "Words about what was done this week. ", 12))),
            new NumbersBlock("Numbers", null, [new("Open", "1,234"), new("Done", "98,765,432,109,876"), new("Late", "3")]),
            new ChartBlock("Bars", null, ReportChart.Bar, values, v => $"{v}"),
            new ChartBlock("Columns", "Note", ReportChart.Column, values, v => $"{v}"),
            new ChartBlock("Line", null, ReportChart.Line, [.. Enumerable.Range(0, 30).Select(i => new ChartValue($"{i}.1.", i == 9 ? null : i * i, $"{i * i}"))], v => $"{v}"),
            new ChartBlock("Pie", null, ReportChart.Pie, [.. values.Where(v => v.Value > 0)], v => $"{v}"),
            new ChartBlock("Months", "June is not over yet.", ReportChart.Column, [.. values.Select((v, i) => v with { Open = i == 4 })], v => $"{v}", "Number of records, by month"),
            new ChartBlock("Months", null, ReportChart.Line, [.. values.Select((v, i) => v with { Open = i == 4 })], v => $"{v}"),
            new PictureBlock("Map", null, Square(), 1100, 480, [new("Roads", null), new("Street", Square()), new("Path", Square()), new("Parcels", Square(), true)], 12_000, m => $"{m / 1000} km"),
            new BreakBlock(), Table(12), new BreakBlock());
        (byte[] pdf, int pages) = Draw(report);
        Assert.InRange(pages, 4, 7);

        if (Environment.GetEnvironmentVariable("REPORT_OUT") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, arabic ? "ar.pdf" : "en.pdf"), pdf);
        }

        using IPagedCanvas page = new SkiaPagedCanvasFactory().Png(595, 842, 2, 1.5);
        ReportComposer.Draw(report, page, pages);
        using SKBitmap shown = SKBitmap.Decode(page.Finish());
        Assert.Equal((893, 1263), (shown.Width, shown.Height));
        Assert.Contains(shown.Pixels, p => p.Blue > p.Red + 60);
    }
}
