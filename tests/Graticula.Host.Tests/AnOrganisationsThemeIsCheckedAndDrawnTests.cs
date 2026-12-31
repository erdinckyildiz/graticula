using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-350: an organisation's theme — what may be stored, and what each choice draws. Pure: <see cref="OrganizationTheme"/>
/// decides both without a server.
/// </summary>
public sealed class AnOrganisationsThemeIsCheckedAndDrawnTests
{
    private const string Rules = "/* intro */\n/* @bar */\n#main > header { background: var(--org-bar); }\n/* @logo */\n#brand .mark { width: var(--org-logo-w); }\n";

    [Fact]
    public void Graticulas_own_theme_is_stored_as_nothing_and_draws_nothing()
    {
        Assert.Null(OrganizationTheme.Check("graticula", null, null, out OrganizationTheme.Stored? clean));
        Assert.Null(clean);

        string css = OrganizationTheme.Css(null, null, Rules);
        Assert.DoesNotContain("{", css, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("forest", "#172924", "#0f6d5f")]
    [InlineData("navy", "#20344b", "#25598c")]
    [InlineData("charcoal", "#2b2e31", "#464c53")]
    public void A_preset_is_stored_with_its_own_colours_whatever_colours_came_with_it(string key, string header, string action)
    {
        Assert.Null(OrganizationTheme.Check(key, "#ff0000", "#00ff00", out OrganizationTheme.Stored? clean));
        Assert.Equal(new OrganizationTheme.Stored(key, header, action), clean);
    }

    [Theory]
    [InlineData("#7fd0ff")]   // light blue, 1.7:1 on white
    [InlineData("#ffcc00")]   // yellow
    [InlineData("#ffffff")]
    public void A_buttons_colour_white_text_cannot_be_read_on_is_refused(string action)
    {
        string? refusal = OrganizationTheme.Check("custom", "#20344b", action, out OrganizationTheme.Stored? clean);
        Assert.NotNull(refusal);
        Assert.Contains("4.5:1", refusal, StringComparison.Ordinal);
        Assert.Null(clean);
    }

    [Theory]
    [InlineData("custom", "20344b", "#25598c")]
    [InlineData("custom", "#20344b", "blue")]
    [InlineData("purple", "#20344b", "#25598c")]
    public void A_colour_or_a_theme_that_is_not_one_is_refused(string palette, string header, string action) =>
        Assert.NotNull(OrganizationTheme.Check(palette, header, action, out _));

    [Fact]
    public void A_custom_theme_round_trips_through_the_store_in_lower_case()
    {
        Assert.Null(OrganizationTheme.Check("Custom", "#AA3300", "#1F4E79", out OrganizationTheme.Stored? clean));
        Assert.Equal(new OrganizationTheme.Stored("custom", "#aa3300", "#1f4e79"), OrganizationTheme.Read(OrganizationTheme.Write(clean!)));
    }

    [Fact]
    public void A_stored_value_that_no_longer_passes_is_read_as_graticulas_own()
    {
        Assert.Null(OrganizationTheme.Read("{\"palette\":\"custom\",\"header\":\"#000000\",\"action\":\"#ffff00\"}"));
        Assert.Null(OrganizationTheme.Read("not json"));
    }

    [Theory]
    [InlineData("#172924")]
    [InlineData("#ffffff")]
    [InlineData("#20344b")]
    [InlineData("#e0e0e0")]
    [InlineData("#808080")]
    public void The_text_drawn_on_any_bar_clears_aa_and_so_does_its_quieter_text(string header)
    {
        Assert.True(OrganizationTheme.TryParse(header, out OrganizationTheme.Rgb bar));
        OrganizationTheme.Rgb ink = OrganizationTheme.BestInk(bar);
        OrganizationTheme.Rgb muted = OrganizationTheme.Toward(ink, bar, 4.5, from: 0.55);

        Assert.True(OrganizationTheme.Contrast(ink, bar) >= 4.5, $"ink on {header}");
        Assert.True(OrganizationTheme.Contrast(muted, bar) >= 4.5, $"muted on {header}");
    }

    [Theory]
    [InlineData("#1565d8")]
    [InlineData("#0f6d5f")]
    [InlineData("#464c53")]
    [InlineData("#b8402e")]
    public void The_action_colour_as_text_clears_aa_on_white_and_on_its_own_soft_ground(string action)
    {
        Assert.True(OrganizationTheme.TryParse(action, out OrganizationTheme.Rgb act));
        OrganizationTheme.Rgb soft = OrganizationTheme.Mix(act, new OrganizationTheme.Rgb(255, 255, 255), 0.09);
        OrganizationTheme.Rgb text = OrganizationTheme.AccentInk(act, soft);

        Assert.True(OrganizationTheme.Contrast(text, soft) >= 4.5);
        Assert.True(OrganizationTheme.Contrast(text, new OrganizationTheme.Rgb(255, 255, 255)) >= 4.5);

        // The band's resting tabs: white at 82 per cent on it.
        OrganizationTheme.Rgb band = OrganizationTheme.Band(act);
        Assert.True(OrganizationTheme.Contrast(OrganizationTheme.Mix(new OrganizationTheme.Rgb(255, 255, 255), band, 0.82), band) >= 4.5);
    }

    [Fact]
    public void A_theme_draws_its_bar_and_accent_for_studio_only_and_the_logo_section_only_with_a_logo()
    {
        OrganizationTheme.Check("forest", null, null, out OrganizationTheme.Stored? forest);
        string css = OrganizationTheme.Css(forest, null, Rules);

        Assert.Contains("--org-bar: #172924", css, StringComparison.Ordinal);
        Assert.Contains("--accent: #0f6d5f", css, StringComparison.Ordinal);
        Assert.Contains(":not([data-surface=\"server\"]):not([data-surface=\"system\"])", css, StringComparison.Ordinal);
        Assert.Contains("background: var(--org-bar)", css, StringComparison.Ordinal);
        Assert.DoesNotContain("--org-logo", css, StringComparison.Ordinal);

        string withLogo = OrganizationTheme.Css(null, ("/studio/org-logo.img?v=1", 84), Rules);
        Assert.Contains("--org-logo-w: 84px", withLogo, StringComparison.Ordinal);
        Assert.Contains("width: var(--org-logo-w)", withLogo, StringComparison.Ordinal);
        Assert.DoesNotContain("--org-bar", withLogo, StringComparison.Ordinal);
    }

    [Fact]
    public void A_light_bar_is_not_drawn_on_the_dark_theme()
    {
        OrganizationTheme.Check("custom", "#e8eef4", "#1f4e79", out OrganizationTheme.Stored? light);
        string css = OrganizationTheme.Css(light, null, Rules);
        string dark = css.Split('\n').Single(line => line.Contains("[data-theme=\"dark\"] {", StringComparison.Ordinal));

        Assert.Contains("--org-bar: var(--surface)", dark, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#0f6d5f")]
    [InlineData("#25598c")]
    [InlineData("#464c53")]
    [InlineData("#1565d8")]
    [InlineData("#000000")]
    [InlineData("#5a0000")]
    [InlineData("#757575")]
    [InlineData("#00007f")]
    public void The_dark_themes_accent_is_the_organisations_colour_and_reads_there(string action)
    {
        OrganizationTheme.Check("custom", "#172924", action, out OrganizationTheme.Stored? theme);
        string dark = OrganizationTheme.Css(theme, null, Rules).Split('\n')
            .Single(line => line.Contains("[data-theme=\"dark\"] {", StringComparison.Ordinal));

        OrganizationTheme.Rgb Of(string name)
        {
            string hex = dark[(dark.IndexOf($" {name}: ", StringComparison.Ordinal) + name.Length + 3)..][..7];
            Assert.True(OrganizationTheme.TryParse(hex, out OrganizationTheme.Rgb rgb), $"{name} is '{hex}'");
            return rgb;
        }

        OrganizationTheme.Rgb white = new(255, 255, 255);
        Assert.True(OrganizationTheme.Contrast(white, Of("--accent")) >= 4.5, "white on the button");
        Assert.True(OrganizationTheme.Contrast(Of("--accent"), OrganizationTheme.DarkSurface) >= 3, "the button on the page");
        Assert.True(OrganizationTheme.Contrast(Of("--accent-ink"), Of("--accent-soft")) >= 4.5, "text on its soft ground");
        Assert.True(OrganizationTheme.Contrast(Of("--accent-ink"), OrganizationTheme.DarkLightestGround) >= 4.5, "text on the lightest ground");
    }

    [Fact]
    public void A_logo_is_measured_from_its_own_bytes_and_drawn_at_the_bars_height()
    {
        string logo = "data:image/png;base64," + Convert.ToBase64String(Png(120, 40));
        Assert.Null(OrganizationTheme.CheckLogo(logo, out string type, out _, out int width));
        Assert.Equal("image/png", type);
        Assert.Equal(84, width);

        // A very wide word-mark is held to the most, and a tall one to the least.
        OrganizationTheme.CheckLogo("data:image/png;base64," + Convert.ToBase64String(Png(1000, 40)), out _, out _, out int wide);
        OrganizationTheme.CheckLogo("data:image/png;base64," + Convert.ToBase64String(Png(10, 100)), out _, out _, out int tall);
        Assert.Equal(OrganizationTheme.LogoMaxWidth, wide);
        Assert.Equal(OrganizationTheme.LogoHeight, tall);
    }

    [Fact]
    public void A_logo_that_is_svg_or_claims_a_type_it_is_not_is_refused_or_stored_as_what_it_is()
    {
        Assert.NotNull(OrganizationTheme.CheckLogo("data:image/svg+xml;base64," + Convert.ToBase64String("<svg/>"u8.ToArray()), out _, out _, out _));
        Assert.NotNull(OrganizationTheme.CheckLogo("https://example.com/logo.png", out _, out _, out _));

        // A PNG named JPEG by the browser is a PNG.
        Assert.Null(OrganizationTheme.CheckLogo("data:image/jpeg;base64," + Convert.ToBase64String(Png(30, 30)), out string type, out _, out _));
        Assert.Equal("image/png", type);
    }

    [Fact]
    public void A_logo_over_the_limit_is_refused()
    {
        byte[] big = Png(30, 30).Concat(new byte[OrganizationTheme.LogoLimit]).ToArray();
        Assert.Contains("KB", OrganizationTheme.CheckLogo("data:image/png;base64," + Convert.ToBase64String(big), out _, out _, out _), StringComparison.Ordinal);
    }

    private static byte[] Png(int w, int h)
    {
        static byte[] Chunk(string type, byte[] data)
        {
            byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
            byte[] length = BitConverter.GetBytes(data.Length);
            Array.Reverse(length);
            // The checksum is not read by what is tested here, so it is left at zero.
            byte[] c = new byte[4];
            return length.Concat(t).Concat(data).Concat(c).ToArray();
        }

        byte[] ihdr = new byte[13];
        ihdr[0] = (byte)(w >> 24); ihdr[1] = (byte)(w >> 16); ihdr[2] = (byte)(w >> 8); ihdr[3] = (byte)w;
        ihdr[4] = (byte)(h >> 24); ihdr[5] = (byte)(h >> 16); ihdr[6] = (byte)(h >> 8); ihdr[7] = (byte)h;
        ihdr[8] = 8; ihdr[9] = 2;

        using MemoryStream raw = new();
        for (int y = 0; y < h; y++)
        {
            raw.WriteByte(0);
            raw.Write(new byte[w * 3]);
        }

        using MemoryStream packed = new();
        using (ZLibStream z = new(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(z);
        }

        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        return signature.Concat(Chunk("IHDR", ihdr)).Concat(Chunk("IDAT", packed.ToArray())).Concat(Chunk("IEND", [])).ToArray();
    }
}
