using System;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-275: the sites that may frame a scene's embed address are origins and nothing more, and only that address's
/// policy is widened to them.
/// </summary>
public sealed class EmbedOriginsTests
{
    [Fact]
    public void Origins_are_read_from_a_list_normalised_and_kept_once()
    {
        Assert.Equal(["https://maps.example.org", "http://intranet:8080"],
            HostSettings.ParseEmbedOrigins(" https://maps.example.org/, http://intranet:8080  https://MAPS.example.org"));
        Assert.Empty(HostSettings.ParseEmbedOrigins(null));
        Assert.Empty(HostSettings.ParseEmbedOrigins("  "));
    }

    [Theory]
    [InlineData("maps.example.org")]
    [InlineData("https://*.example.org")]
    [InlineData("https://maps.example.org/page")]
    [InlineData("https://maps.example.org/?x=1")]
    [InlineData("ftp://maps.example.org")]
    [InlineData("https://user@maps.example.org")]
    [InlineData("'self'")]
    public void Anything_but_an_origin_stops_the_server_naming_it(string named)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => HostSettings.ParseEmbedOrigins(named));
        Assert.Contains(named, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>ADR-362 §5.3: a form's own page is the second framable address, and nothing else under /forms/ is.</summary>
    [Theory]
    [InlineData("/forms/558fe8b1751b42a6a5d8a0fe21eee5c0", true)]
    [InlineData("/forms/558FE8B1751B42A6A5D8A0FE21EEE5C0/", true)]
    [InlineData("/forms/fill.html", true)]
    [InlineData("/forms/preview", false)]
    [InlineData("/forms/script-sandbox.html", false)]
    [InlineData("/forms/fill.js", false)]
    [InlineData("/forms/558fe8b1751b42a6a5d8a0fe21eee5c0/media/a.png", false)]
    [InlineData("/forms/558fe8b1751b42a6a5d8a0fe21eee5c", false)]
    [InlineData("/forms/558fe8b1751b42a6a5d8a0fe21eee5cg", false)]
    [InlineData("/studio/forms/558fe8b1751b42a6a5d8a0fe21eee5c0", false)]
    public void Only_a_forms_own_page_may_be_framed_among_the_form_client(string path, bool framable)
    {
        Assert.Equal(framable, SecurityHeaders.IsFormPage(new Microsoft.AspNetCore.Http.PathString(path)));
    }

    [Fact]
    public void A_forms_page_keeps_its_own_policy_when_framed()
    {
        string framable = SecurityHeaders.Framable(SecurityHeaders.FormsPolicy, ["https://maps.example.org"]);
        Assert.Contains("frame-ancestors https://maps.example.org;", framable, StringComparison.Ordinal);
        Assert.Contains("worker-src 'self'", framable, StringComparison.Ordinal);
        Assert.Contains("script-src 'self';", framable, StringComparison.Ordinal);
    }

    /// <summary>ADR-361 §5.34: an experience's Survey123 widget frames a form's page from this origin, with or without other sites.</summary>
    [Fact]
    public void A_forms_page_may_be_framed_by_this_origin_whether_or_not_a_site_is_named()
    {
        string alone = SecurityHeaders.FormPagePolicy([]);
        Assert.Contains("frame-ancestors 'self';", alone, StringComparison.Ordinal);
        Assert.DoesNotContain("frame-ancestors 'none'", alone, StringComparison.Ordinal);
        Assert.Equal(SecurityHeaders.FormsPolicy.Replace("frame-ancestors 'none'", string.Empty, StringComparison.Ordinal),
            alone.Replace("frame-ancestors 'self'", string.Empty, StringComparison.Ordinal));

        string named = SecurityHeaders.FormPagePolicy(["https://maps.example.org"]);
        Assert.Contains("frame-ancestors 'self' https://maps.example.org;", named, StringComparison.Ordinal);
        Assert.Contains("script-src 'self';", named, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_frame_ancestors_is_widened_and_nothing_when_no_site_is_named()
    {
        string policy = SecurityHeaders.ConsolePolicyFor("https://js.arcgis.com", []);

        Assert.Equal(policy, SecurityHeaders.Framable(policy, []));
        string framable = SecurityHeaders.Framable(policy, ["https://maps.example.org", "https://b.example"]);
        Assert.Contains("frame-ancestors https://maps.example.org https://b.example;", framable, StringComparison.Ordinal);
        Assert.DoesNotContain("frame-ancestors 'none'", framable, StringComparison.Ordinal);
        Assert.Equal(policy.Replace("frame-ancestors 'none'", string.Empty, StringComparison.Ordinal),
            framable.Replace("frame-ancestors https://maps.example.org https://b.example", string.Empty, StringComparison.Ordinal));
    }
}
