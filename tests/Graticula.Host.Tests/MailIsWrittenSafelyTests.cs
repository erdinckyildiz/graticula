using System;
using System.Text.Json.Nodes;
using Graticula.Host.Notifications;
using Graticula.Platform.Secrets;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>ADR-400 §5.1 and §5.4: what a mail's settings refuse, and what a mail says in every language Studio has.</summary>
public sealed class MailIsWrittenSafelyTests
{
    private static readonly MailSettings Good = new(true, "mail.example.com", 587, "starttls", "u", null, 0, "gis@example.com", "GIS", "https://maps.example.com");

    [Fact]
    public void Settings_that_are_whole_are_ready() => Assert.True(Good.Ready, Good.Wrong);

    [Fact]
    public void A_password_is_never_sent_in_the_clear()
    {
        Assert.NotNull((Good with { Security = "none" }).Wrong);
        Assert.Null((Good with { Security = "none", User = null }).Wrong);
    }

    [Theory]
    [InlineData("")]
    [InlineData("maps.example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://u:p@maps.example.com")]
    [InlineData("https://maps.example.com/")]
    [InlineData("https://maps.example.com/?a=1")]
    [InlineData("https://maps.example.com/#a")]
    public void A_site_address_that_a_link_cannot_begin_with_is_refused(string address) => Assert.NotNull((Good with { Address = address }).Wrong);

    [Theory]
    [InlineData("a@b.example", true)]
    [InlineData("a", false)]
    [InlineData("a@", false)]
    [InlineData("@b", false)]
    [InlineData("a@b@c", false)]
    [InlineData("a@b.example\r\nBcc: c@d.example", false)]
    [InlineData("a@b.example, c@d.example", false)]
    [InlineData("A <a@b.example>", false)]
    public void Only_one_bare_address_is_an_address(string text, bool one) => Assert.Equal(one, MailSettings.IsAddress(text));

    [Fact]
    public void A_password_is_kept_sealed_and_comes_back()
    {
        SecretProtector protector = new(1, SecretProtector.GenerateKey());
        MailSettings kept = Good.WithPassword(protector, "the secret");
        Assert.DoesNotContain("the secret", kept.ToJson(), StringComparison.Ordinal);
        Assert.Equal("the secret", MailSettings.Parse(kept.ToJson()).Password(protector));
        Assert.Null(kept.WithPassword(protector, null).SealedPassword);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData(null)]
    public void What_cannot_be_read_sends_nothing(string? stored) => Assert.False(MailSettings.Parse(stored).Ready);

    /// <summary>A translation with a place missing would leave a name out of a sentence, or end the send with an error.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("tr")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("hi")]
    [InlineData("ar")]
    [InlineData("xx")]
    public void Every_mail_says_what_it_must_in_every_language(string language)
    {
        MailMember member = Member();

        foreach (string purpose in new[] { "invite", "verify", "reset" })
        {
            Mail mail = MailText.Account(language, purpose, "Water & Roads", member, "https://maps.example.com/studio/account.html#abc");
            Assert.Contains("zz_user", mail.Text, StringComparison.Ordinal);
            Assert.Contains("Water & Roads", mail.Text, StringComparison.Ordinal);
            Assert.Contains("account.html#abc", mail.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("<b>", mail.Html, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", mail.Text + mail.Subject, StringComparison.Ordinal);
        }

        foreach ((string kind, string[] said) in new[]
        {
            (NotificationKinds.Task, new[] { "S-t", "J-b" }), (NotificationKinds.Failed, ["S-t", "J-b"]), (NotificationKinds.Alert, ["A-l", "T-r"]),
            (NotificationKinds.Records, ["I-m", "7"]), (NotificationKinds.Comment, ["W-o", "I-m"]),
        })
        {
            string sentence = MailText.Sentence(language, Told(kind));

            foreach (string part in said)
            {
                Assert.Contains(part, sentence, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void A_name_is_text_in_a_mail_and_not_markup()
    {
        Mail mail = MailText.Digest("en", "<b>Org</b>", new MailDue(Guid.NewGuid(), Guid.NewGuid(), "<i>Ann</i>", "a@b.example", [Told(NotificationKinds.Comment)]), "https://maps.example.com");
        Assert.DoesNotContain("<b>", mail.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<i>", mail.Html, StringComparison.Ordinal);
        Assert.Contains("https://maps.example.com/studio/item.html", mail.Text, StringComparison.Ordinal);
    }

    private static MailMember Member() => new(Guid.NewGuid(), Guid.NewGuid(), "zz_user", "Ann", "a@b.example", false, true);

    private static Notification Told(string kind) => new(Guid.NewGuid(), kind, "/studio/item.html", 7, new JsonObject
    {
        ["step"] = "S-t", ["job"] = "J-b", ["alert"] = "A-l", ["track"] = "T-r", ["item"] = "I-m", ["who"] = "W-o",
    }, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, false);
}
