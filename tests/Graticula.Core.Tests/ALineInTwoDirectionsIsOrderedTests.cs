using System.Linq;
using Graticula.Reports;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>A line that holds both directions stands as UAX #9 says. ABC is read from the left, and the Hebrew letters from the right.</summary>
public sealed class ALineInTwoDirectionsIsOrderedTests
{
    /// <summary>The line as it is seen, every part that is read from the right turned round.</summary>
    private static string Seen(string text) => string.Concat(BidiLine.Order(text, BidiLine.IsRightToLeft(text))
        .Select(r => r.RightToLeft ? string.Concat(r.Text.Reverse().Select(c => c switch { '(' => ')', ')' => '(', _ => c })) : r.Text));

    [Theory]
    [InlineData("abc 1,234.5 def", "abc 1,234.5 def")]
    [InlineData("אבג 1,234.5 דהו", "והד 1,234.5 גבא")]
    [InlineData("אבג Server 2 (v2.1) דהו", "והד Server 2 (v2.1) גבא")]
    [InlineData("אבג (12%).", ".(12%) גבא")]
    [InlineData("אבג 10 - 20 דהו", "והד 20 - 10 גבא")]
    [InlineData("name: אבג 12", "name: 12 גבא")]
    [InlineData("abc (אבג) def", "abc (גבא) def")]
    [InlineData("12:30", "12:30")]
    public void ItStandsAsItIsRead(string text, string seen) => Assert.Equal(seen, Seen(text));

    [Fact]
    public void AnAxisHasRoundNumbers()
    {
        Assert.Equal([0, 10, 20, 30], ReportTicks(0, 30));
        Assert.Equal([-10, 0, 10, 20, 30], ReportTicks(-4, 30));
        Assert.Equal([0, 1], ReportTicks(0, 0));
    }

    private static double[] ReportTicks(double least, double most) => ReportComposer.Ticks(least, most);
}
