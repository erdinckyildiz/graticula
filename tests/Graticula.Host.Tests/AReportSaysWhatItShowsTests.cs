using System;
using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Host.Notifications;
using Graticula.Host.Reports;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>A scheduled report is read, or says why it is not one, and its mail says what it must — ADR-404.</summary>
public sealed class AReportSaysWhatItShowsTests
{
    private const string Layer = "\"layer\":{\"service\":\"/sites/works/\",\"layer\":2}";

    private static (ReportDefinition? Report, string? Why) Read(string part, string rest = "") => ReportDefinition.Read($$"""{"parts":[{"id":"p","title":"P",{{part}}}]{{rest}}}""");

    [Theory]
    [InlineData("\"kind\":\"sideways\"", "kind that is not known")]
    [InlineData("\"kind\":\"text\"", "needs 'text'")]
    [InlineData("\"kind\":\"numbers\",\"numbers\":[{}]", "needs 'layer'")]
    [InlineData("\"kind\":\"numbers\"," + Layer + ",\"numbers\":[{\"statistic\":\"sum\"}]", "names no field")]
    [InlineData("\"kind\":\"chart\"," + Layer + ",\"numbers\":[{}]", "needs 'by'")]
    [InlineData("\"kind\":\"chart\"," + Layer + ",\"numbers\":[{}],\"by\":\"a\",\"chart\":\"ring\"", "bar, column, line or pie")]
    [InlineData("\"kind\":\"table\"," + Layer + ",\"fields\":[\"a\"],\"during\":\"week\"", "needs 'dateField'")]
    [InlineData("\"kind\":\"map\",\"item\":\"x\"", "needs 'item'")]
    public void APartThatCannotBeKeptSaysWhy(string part, string why) => Assert.Contains(why, Read(part).Why, StringComparison.Ordinal);

    [Theory]
    [InlineData(",\"page\":{\"size\":\"b5\"}", "a4, a3 or letter")]
    [InlineData(",\"zone\":\"Mars/Olympus\"", "no time zone")]
    [InlineData(",\"to\":{\"addresses\":[\"a b@c.org\"]}", "not an e-mail address")]
    [InlineData(",\"schedule\":{\"every\":\"now and then\",\"at\":\"07:00\"}", "A report runs every")]
    public void AReportThatCannotBeKeptSaysWhy(string rest, string why) => Assert.Contains(why, Read("\"kind\":\"break\"", rest).Why, StringComparison.Ordinal);

    [Fact]
    public void AReportIsReadAsItIsWritten()
    {
        ReportDefinition report = Read(
            "\"kind\":\"table\"," + Layer + ",\"fields\":[\"a\",\"A\",\"b\"],\"most\":\"9999\",\"order\":\"b\",\"descending\":true",
            ",\"page\":{\"size\":\"a3\",\"orientation\":\"landscape\"},\"onlyWithData\":true,\"to\":{\"members\":[\"x\",\"X\"],\"groups\":[\"no\"],\"addresses\":[\"a@b.org\"],\"message\":\" m \"}").Report!;
        ReportPart part = report.Parts.Single();
        Assert.Equal(("sites/works", 2, "a,b", ReportDefinition.MostRows, true), (part.Layer!.Service, part.Layer.Layer, string.Join(',', part.Fields), part.Most, part.Descending));
        Assert.Equal(("a3", true, true, "m", 1, 0), (report.Paper, report.Landscape, report.OnlyWithData, report.Message, report.Members.Count, report.Groups.Count));
    }

    [Fact]
    public void ASubtypeIsCalledByItsName()
    {
        JsonObject layer = JsonNode.Parse("""
            {"typeIdField":"KIND","fields":[{"name":"kind","type":"esriFieldTypeInteger"},{"name":"form","type":"esriFieldTypeInteger"},{"name":"size","type":"esriFieldTypeInteger"}],
             "types":[{"id":1,"name":"Street","domains":{"form":{"type":"codedValue","codedValues":[{"code":1,"name":"Asphalt"},{"code":2,"name":"Stone"}]},"size":{"type":"inherited"}}},
                      {"id":2,"name":"Path","domains":{"form":{"type":"codedValue","codedValues":[{"code":1,"name":"Asphalt"},{"code":2,"name":"Earth"}]}}}]}
            """)!.AsObject();
        ReportMaker.NameTypes(layer);
        string Codes(int field) => string.Join(',', (layer["fields"]![field]!["domain"]?["codedValues"] as JsonArray ?? []).Select(c => $"{c!["code"]}:{c["name"]}"));
        // What two subtypes call differently is left as it is kept: which of them a row is, is not known here.
        Assert.Equal(("1:Street,2:Path", "1:Asphalt", ""), (Codes(0), Codes(1), Codes(2)));
    }

    [Fact]
    public void AFileIsNamedByItsReportAndItsDay() =>
        Assert.Equal("Yol  bakım 7 2027-01-02.pdf", ReportRunner.FileName("Yol: bakım/7.", new DateTimeOffset(2027, 1, 2, 6, 0, 0, TimeSpan.Zero)));

    [Theory]
    [InlineData("en")]
    [InlineData("tr")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("hi")]
    [InlineData("ar")]
    public void AMailWithAReportSaysWhoSendsIt(string language)
    {
        Mail member = MailText.Report(language, "a@b.org", "Ada", "T", "Line <one>\nLine two", "Grace & Co", 3, null, "https://x.org/studio/scheduled-report.html?id=1#run=2", true);
        Mail other = MailText.Report(language, "a@b.org", null, "T", null, "Grace & Co", 1, "12.5", null, false);

        foreach (Mail mail in new[] { member, other })
        {
            Assert.Contains("Grace &", mail.Text, StringComparison.Ordinal);
            Assert.Contains("Grace &amp; Co", mail.Html, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", mail.Text + mail.Html, StringComparison.Ordinal);
        }

        Assert.Contains("Line &lt;one&gt;", member.Html, StringComparison.Ordinal);
        Assert.Contains("#run=2", member.Text, StringComparison.Ordinal);
        Assert.Contains("12.5", other.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("href", other.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void ANoticeOfAReportSaysHowItWent()
    {
        string Said(JsonObject data) => MailText.Sentence("en", new Notification(Guid.Empty, NotificationKinds.Report, "/", 1, data, default, default, false));
        Assert.Contains("was made", Said(new() { ["item"] = "W" }), StringComparison.Ordinal);
        Assert.Contains("could not be made", Said(new() { ["item"] = "W", ["failed"] = "whole" }), StringComparison.Ordinal);
        Assert.Contains("Part of", Said(new() { ["item"] = "W", ["failed"] = "partly" }), StringComparison.Ordinal);
    }
}
