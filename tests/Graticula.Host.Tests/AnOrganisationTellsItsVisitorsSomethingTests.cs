using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>ADR-382: what an organisation's banner and notices may be, and which of the project's announcements a server shows.</summary>
public sealed class AnOrganisationTellsItsVisitorsSomethingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static string File(params object[] announcements) => JsonSerializer.Serialize(new { announcements });

    private static long At(int days) => Now.AddDays(days).ToUnixTimeMilliseconds();

    private static string[] Shown(string file, string version = "2.0.23", string system = "linux") =>
        [.. ProjectAnnouncements.Concerning(file, version, system, Now).Select(a => a.Id)];

    [Fact]
    public void Only_what_concerns_this_server_now_is_shown_newest_first()
    {
        string file = File(
            new { announcementId = "old", title = "a", publicationDate = At(-3) },
            new { announcementId = "new", title = "a", publicationDate = At(-1) },
            new { announcementId = "tomorrow", title = "a", publicationDate = At(1) },
            new { announcementId = "past", title = "a", publicationDate = At(-9), expirationDate = At(-1) },
            new { announcementId = "repaired", title = "a", publicationDate = At(-2), before = "2.0.23" },
            new { announcementId = "affected", title = "a", publicationDate = At(-2), from = "2.0.0", before = "2.0.24" },
            new { announcementId = "windows", title = "a", publicationDate = At(-2), os = "windows" },
            new { announcementId = "new", title = "said twice", publicationDate = At(-1) },
            new { announcementId = "no/id", title = "a", publicationDate = At(-1) },
            new { title = "a", publicationDate = At(-1) },
            new { announcementId = "undated", title = "a" });

        Assert.Equal(["new", "affected", "old"], Shown(file));
        Assert.Contains("windows", Shown(file, system: "windows"));
        Assert.DoesNotContain("affected", Shown(file, "2.0.24"));
    }

    [Theory]
    [InlineData("https://graticula.com/x", true)]
    [InlineData("https://github.com/erdinckyildiz/graticula/releases", true)]
    [InlineData("https://github.com/somebody/else", false)]
    [InlineData("https://graticula.com.example.net/x", false)]
    [InlineData("http://graticula.com/x", false)]
    [InlineData("javascript:alert(1)", false)]
    public void An_announcement_sends_nobody_away_from_the_project(string link, bool kept)
    {
        ProjectAnnouncement one = ProjectAnnouncements.Concerning(
            File(new { announcementId = "a", title = "t", linkUrl = link, linkText = "Go", publicationDate = At(-1), severity = "shouting" }), "1.0", "linux", Now).Single();
        Assert.Equal(kept, one.LinkUrl is not null);
        Assert.Equal(kept, one.LinkText is not null);
        Assert.Equal("information", one.Severity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"announcements":{}}""")]
    [InlineData("""{"announcements":[1,null,"x",{"announcementId":5,"title":[],"publicationDate":"y"}]}""")]
    public void A_file_that_is_not_one_shows_nothing(string file) => Assert.Empty(Shown(file));

    [Fact]
    public void A_banner_is_a_line_of_text_and_two_colours()
    {
        Assert.Null(OrganizationNotices.Check(new OrganizationNotices.Banner(" a\nb ", "#FFF4CE", "Black", true), out OrganizationNotices.Banner? clean));
        Assert.Equal(new OrganizationNotices.Banner("a b", "#fff4ce", "black", true), clean);

        foreach (OrganizationNotices.Banner refused in (OrganizationNotices.Banner[])
            [new("", null, null, true), new("a", "url(//x)", null, true), new("a", "red;}", null, false), new(new string('a', 301), null, null, true)])
        {
            Assert.NotNull(OrganizationNotices.Check(refused, out _));
        }
    }

    [Fact]
    public void A_notice_that_is_on_has_words_and_one_that_is_off_need_not()
    {
        Assert.Null(OrganizationNotices.Check(new OrganizationNotices.Notice("t", "x", null, true), out OrganizationNotices.Notice? clean));
        Assert.Equal("acceptAndDecline", clean!.Buttons);
        Assert.Null(OrganizationNotices.Check(new OrganizationNotices.Notice(null, null, "okOnly", false), out _));
        Assert.NotNull(OrganizationNotices.Check(new OrganizationNotices.Notice("t", " ", "okOnly", true), out _));
        Assert.NotNull(OrganizationNotices.Check(new OrganizationNotices.Notice("t", "x", "yes", true), out _));
    }

    [Fact]
    public void The_pages_script_carries_only_what_is_on_and_no_text_ends_it()
    {
        Assert.StartsWith("/*", OrganizationNotices.Script(OrganizationNotices.None, "draw"), StringComparison.Ordinal);
        OrganizationNotices.Stored set = OrganizationNotices.None with { Banner = new("</script>\u2028\"", "#fff", "#000", true) };
        string script = OrganizationNotices.Script(set, "draw");
        Assert.DoesNotContain("</script>", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", script, StringComparison.Ordinal);
        Assert.Contains("\"anonymous\":null", script, StringComparison.Ordinal);
        Assert.Equal(set, OrganizationNotices.Read(OrganizationNotices.Write(set)));
    }
}
