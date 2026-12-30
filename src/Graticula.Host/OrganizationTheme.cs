using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Graticula.Host;

/// <summary>
/// An organisation's colours and logo — ADR-350: the bar across the top of Studio's pages and the colour of its
/// actions, chosen by the organisation's administrator from a few presets or set by hand, as an ArcGIS Online
/// administrator sets the organisation's logo and colours. Nothing set is Graticula's own look, unchanged.
/// </summary>
/// <remarks>
/// <para>
/// <b>Pure: parsing, checking and the stylesheet, and no store.</b> The endpoints in <c>AdminEndpoints.Theme.cs</c>
/// read and write; everything that decides what a theme may be and what it draws is here, so a test can ask it
/// without a server.
/// </para>
/// <para>
/// <b>Two colours, and the rest derived.</b> The administrator chooses the bar and the action colour; the text on
/// the bar, its quieter text, its hover and its line, and the action colour's soft ground and its text on that ground,
/// are computed so each clears WCAG AA where it is used. A third or fourth colour chosen by hand is a third or fourth
/// place for contrast to fail.
/// </para>
/// </remarks>
internal static class OrganizationTheme
{
    /// <summary>The setting the theme is stored under (per organisation, <c>PostgresServerSettingStore.Organisational</c>).</summary>
    internal const string Setting = "theme";

    /// <summary>The setting the logo is stored under, as a data address, apart from the theme so the theme stays small.</summary>
    internal const string LogoSetting = "theme_logo";

    /// <summary>The largest logo accepted, in bytes.</summary>
    internal const int LogoLimit = 256 * 1024;

    /// <summary>The logo's height on the bar, in CSS pixels; its width follows its own proportions.</summary>
    internal const int LogoHeight = 28;

    /// <summary>The widest a logo is drawn, in CSS pixels, so a long word-mark does not push the sections off the bar.</summary>
    internal const int LogoMaxWidth = 140;

    /// <summary>Graticula's own bar and action colour: what nothing set means.</summary>
    internal static readonly (string Header, string Action) Default = ("#ffffff", "#1565d8");

    /// <summary>The presets, in the order the screen lists them; <c>graticula</c> is the default and stores nothing.</summary>
    internal static readonly IReadOnlyList<Preset> Presets =
    [
        new("graticula", "Graticula", Default.Header, Default.Action),
        new("forest", "Forest", "#172924", "#0f6d5f"),
        new("navy", "Navy", "#20344b", "#25598c"),
        new("charcoal", "Charcoal", "#2b2e31", "#464c53"),
    ];

    /// <summary>A preset: its key, its name on screen, and its two colours.</summary>
    internal sealed record Preset(string Key, string Name, string Header, string Action);

    /// <summary>A theme as stored: a preset's key or <c>custom</c>, and its two colours.</summary>
    internal sealed record Stored(
        [property: JsonPropertyName("palette")] string Palette,
        [property: JsonPropertyName("header")] string Header,
        [property: JsonPropertyName("action")] string Action);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The stored theme, or null when nothing is stored or what is stored no longer passes the checks.</summary>
    internal static Stored? Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            Stored? stored = JsonSerializer.Deserialize<Stored>(value, Json);
            return stored is not null && Check(stored.Palette, stored.Header, stored.Action, out Stored? clean) is null ? clean : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The theme as it is written to the store.</summary>
    internal static string Write(Stored theme) => JsonSerializer.Serialize(theme);

    /// <summary>
    /// Why a theme is refused, or null with <paramref name="clean"/> set — to null when it is Graticula's own, which is
    /// stored as nothing.
    /// </summary>
    internal static string? Check(string? palette, string? header, string? action, out Stored? clean)
    {
        clean = null;
        palette = (palette ?? "graticula").Trim().ToLowerInvariant();

        if (Presets.FirstOrDefault(p => p.Key == palette) is { } preset)
        {
            if (preset.Key != "graticula")
            {
                clean = new Stored(preset.Key, preset.Header, preset.Action);
            }

            return null;
        }

        if (palette != "custom")
        {
            return $"'{palette}' is not a theme. Choose one of {string.Join(", ", Presets.Select(p => p.Key))}, or custom.";
        }

        if (!TryParse(header, out Rgb bar))
        {
            return "The bar's colour is a hex colour such as #20344b.";
        }

        if (!TryParse(action, out Rgb act))
        {
            return "The buttons' colour is a hex colour such as #25598c.";
        }

        // The action colour is the primary button's ground under white text, and the colour of links on white pages:
        // both are ordinary text by WCAG's measure, so it has to clear 4.5:1 against white.
        double onWhite = Contrast(act, White);
        if (onWhite < 4.5)
        {
            return $"The buttons' colour is {onWhite.ToString("0.0", CultureInfo.InvariantCulture)}:1 against white, and "
                + "white button text and links in it need 4.5:1. Choose a darker colour.";
        }

        clean = new Stored("custom", bar.Hex, act.Hex);
        return null;
    }

    /// <summary>
    /// The stylesheet a theme draws: custom properties, then the sections of <c>org-theme-rules.css</c> that read them
    /// (<c>@bar</c> when a theme is set, <c>@logo</c> when there is a logo). Empty for Graticula's own theme with no
    /// logo, so the default pages are exactly what they were.
    /// </summary>
    /// <param name="theme">The stored theme, or null for Graticula's own colours.</param>
    /// <param name="logo">The logo's address and its width on the bar, or null.</param>
    /// <param name="rules">The rules file, with its <c>/* @bar */</c> and <c>/* @logo */</c> sections.</param>
    internal static string Css(Stored? theme, (string Url, int Width)? logo, string rules)
    {
        if (theme is null && logo is null)
        {
            return "/* Graticula's own theme: nothing to change. */\n";
        }

        StringBuilder css = new();
        css.Append("/* The organization's theme (ADR-350), from Organization > Settings > Theme. */\n");

        // The scope: Studio's pages. Server and System are the deployment's and keep the product's look (ADR-350 §3).
        const string Studio = ":root:not([data-surface=\"server\"]):not([data-surface=\"system\"])";

        if (theme is not null)
        {
            Rgb bar = Parse(theme.Header);
            Rgb act = Parse(theme.Action);
            Rgb ink = BestInk(bar);
            Rgb muted = Toward(ink, bar, 4.5, from: 0.55);
            Rgb soft = Mix(act, White, 0.09);

            // The underline under the current section and the mark's strokes: the action colour where it shows against
            // the bar (3:1, a graphic), the bar's own text colour where it does not.
            string on = Contrast(act, bar) >= 3 ? act.Hex : ink.Hex;
            string bars = Vars(
                ("--org-bar", bar.Hex),
                ("--org-bar-ink", ink.Hex),
                ("--org-bar-muted", muted.Hex),
                ("--org-bar-hover", Mix(ink, bar, 0.12).Hex),
                ("--org-bar-line", Mix(ink, bar, 0.16).Hex),
                ("--org-bar-on", on),
                ("--org-bar-current", Contrast(AccentInk(act), bar) >= 4.5 ? AccentInk(act).Hex : ink.Hex),
                ("--org-mark-a", on),
                ("--org-mark-b", muted.Hex));

            // The action colour is the accent on the light theme; the dark theme's accent is derived from it (DarkAccent).
            css.Append(Studio).Append(":not([data-theme=\"dark\"]) {").Append(bars).Append(Vars(
                ("--accent", act.Hex),
                ("--accent-hot", Mix(White, act, 0.12).Hex),
                ("--accent-soft", soft.Hex),
                ("--accent-ink", AccentInk(act, soft).Hex),
                ("--accent-line", Mix(act, White, 0.28).Hex),
                ("--band", Band(act).Hex))).Append("}\n");

            // On the dark theme the organisation's bar is drawn only when it is itself dark: a light bar over a dark page
            // is the glare the dark theme is for. Otherwise the bar's properties are the dark theme's own.
            css.Append(Studio).Append("[data-theme=\"dark\"] {").Append(Luminance(bar) < 0.18
                ? bars
                : Vars(
                    ("--org-bar", "var(--surface)"),
                    ("--org-bar-ink", "var(--ink)"),
                    ("--org-bar-muted", "var(--muted)"),
                    ("--org-bar-hover", "var(--surface-2)"),
                    ("--org-bar-line", "var(--rule)"),
                    ("--org-bar-on", "var(--accent)"),
                    ("--org-bar-current", "var(--accent-ink)"),
                    ("--org-mark-a", "#dbe8ff"),
                    ("--org-mark-b", "#7ea6e6"))).Append(DarkAccent(act)).Append("}\n");
            css.Append(Section(rules, "bar"));
        }

        if (logo is { } shown)
        {
            css.Append(Studio).Append(" {").Append(Vars(
                ("--org-logo", $"url(\"{shown.Url}\")"),
                ("--org-logo-w", $"{shown.Width}px"))).Append("}\n");
            css.Append(Section(rules, "logo"));
        }

        return css.ToString();
    }

    /// <summary>The part of the rules file after <c>/* @name */</c> and before the next such marker.</summary>
    internal static string Section(string rules, string name)
    {
        string marker = $"/* @{name} */";
        int at = rules.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return string.Empty;
        }

        at += marker.Length;
        int next = rules.IndexOf("/* @", at, StringComparison.Ordinal);
        return rules[at..(next < 0 ? rules.Length : next)].Trim() + "\n";
    }

    /// <summary>
    /// The dark theme's accent, from the organisation's action colour — ADR-350 condition 3. A colour chosen for white
    /// text on a light page is often too dark to see on a dark one, so it is lightened until it stands 3:1 off the
    /// dark theme's raised surface, while white on it keeps 4.5:1; as text it is lightened until it reads 4.5:1 on the
    /// lightest ground the dark theme writes on and on its own soft ground.
    /// </summary>
    internal static string DarkAccent(Rgb action)
    {
        Rgb fill = action;
        for (double share = 0.02; share <= 0.6 && Contrast(fill, DarkSurface) < 3; share += 0.02)
        {
            Rgb tried = Mix(White, action, share);
            if (Contrast(White, tried) < 4.5)
            {
                break;
            }

            fill = tried;
        }

        Rgb soft = Mix(fill, DarkPaper, 0.26);
        Rgb text = fill;
        for (double share = 0.02; share <= 1 && (Contrast(text, soft) < 4.5 || Contrast(text, DarkLightestGround) < 4.5); share += 0.02)
        {
            text = Mix(White, fill, share);
        }

        return Vars(
            ("--accent", fill.Hex),
            ("--accent-hot", Mix(White, fill, 0.12).Hex),
            ("--accent-soft", soft.Hex),
            ("--accent-ink", text.Hex),
            ("--accent-line", Mix(fill, DarkPaper, 0.5).Hex),
            ("--band", Mix(fill, DarkPaper, 0.42).Hex));
    }

    private static string Vars(params (string Name, string Value)[] vars) =>
        string.Concat(vars.Select(v => $" {v.Name}: {v.Value};")) + " ";

    // ---------------------------------------------------------------------------------------------------------- logo

    /// <summary>
    /// Why a logo is refused, or null with its type, bytes and width on the bar. PNG, JPEG or WebP, by its own first
    /// bytes rather than by what the browser called it; no SVG, which is a document that can carry script.
    /// </summary>
    internal static string? CheckLogo(string? dataAddress, out string type, out byte[] bytes, out int width)
    {
        type = string.Empty;
        bytes = [];
        width = 0;

        const string Marker = ";base64,";
        int at = dataAddress?.IndexOf(Marker, StringComparison.Ordinal) ?? -1;

        if (dataAddress is null || !dataAddress.StartsWith("data:image/", StringComparison.Ordinal) || at < 0)
        {
            return "The logo is a PNG, JPEG or WebP image.";
        }

        try
        {
            bytes = Convert.FromBase64String(dataAddress[(at + Marker.Length)..]);
        }
        catch (FormatException)
        {
            return "The logo could not be read.";
        }

        if (bytes.Length > LogoLimit)
        {
            return $"The logo is {bytes.Length / 1024} KB, and the most is {LogoLimit / 1024} KB.";
        }

        if (Dimensions(bytes, out type) is not { } size || size.Width <= 0 || size.Height <= 0)
        {
            return "The logo is a PNG, JPEG or WebP image, and this one could not be read as any of them.";
        }

        width = (int)Math.Clamp(Math.Round(LogoHeight * (double)size.Width / size.Height), LogoHeight, LogoMaxWidth);
        return null;
    }

    /// <summary>An image's type and size from its own header, or null when it is none of the three.</summary>
    internal static (int Width, int Height)? Dimensions(byte[] b, out string type)
    {
        type = string.Empty;

        // PNG: the signature, then IHDR's width and height, big-endian.
        if (b.Length >= 24 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
        {
            type = "image/png";
            return (BigEndian(b, 16), BigEndian(b, 20));
        }

        // JPEG: walk the segments to the first start-of-frame.
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF)
                {
                    return null;
                }

                byte marker = b[i + 1];
                int length = (b[i + 2] << 8) | b[i + 3];

                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                {
                    type = "image/jpeg";
                    return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                }

                i += 2 + length;
            }

            return null;
        }

        // WebP: RIFF....WEBP, then one of three chunks.
        if (b.Length >= 30 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
            && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
        {
            type = "image/webp";
            string chunk = Encoding.ASCII.GetString(b, 12, 4);
            return chunk switch
            {
                "VP8 " => (((b[27] << 8) | b[26]) & 0x3FFF, ((b[29] << 8) | b[28]) & 0x3FFF),
                "VP8L" => (1 + (((b[22] & 0x3F) << 8) | b[21]), 1 + (((b[24] & 0x0F) << 10) | (b[23] << 2) | ((b[22] & 0xC0) >> 6))),
                "VP8X" => (1 + (b[24] | (b[25] << 8) | (b[26] << 16)), 1 + (b[27] | (b[28] << 8) | (b[29] << 16))),
                _ => null,
            };
        }

        return null;
    }

    private static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

    // -------------------------------------------------------------------------------------------------------- colour

    /// <summary>A colour as three channels, 0 to 255.</summary>
    internal readonly record struct Rgb(int R, int G, int B)
    {
        /// <summary>The colour as #rrggbb, lower case.</summary>
        public string Hex => $"#{R:x2}{G:x2}{B:x2}";
    }

    private static readonly Rgb White = new(255, 255, 255);

    /// <summary>The dark ink the light theme writes in (<c>--ink</c>).</summary>
    private static readonly Rgb Ink = new(0x10, 0x18, 0x26);

    /// <summary>The dark theme's grounds (<c>--paper</c>, <c>--surface-2</c> and <c>--surface-3</c> in console.css).</summary>
    internal static readonly Rgb DarkPaper = new(0x0a, 0x11, 0x20), DarkSurface = new(0x14, 0x20, 0x34), DarkLightestGround = new(0x1b, 0x28, 0x40);

    internal static bool TryParse(string? hex, out Rgb rgb)
    {
        rgb = default;
        hex = hex?.Trim();

        if (hex is not { Length: 7 } || hex[0] != '#'
            || !int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value))
        {
            return false;
        }

        rgb = new Rgb((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF);
        return true;
    }

    private static Rgb Parse(string hex) => TryParse(hex, out Rgb rgb) ? rgb : throw new FormatException(hex);

    internal static double Luminance(Rgb c)
    {
        static double Lin(int v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Lin(c.R)) + (0.7152 * Lin(c.G)) + (0.0722 * Lin(c.B));
    }

    internal static double Contrast(Rgb a, Rgb b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary><paramref name="a"/> mixed into <paramref name="b"/>: 0 is <paramref name="b"/>, 1 is <paramref name="a"/>.</summary>
    internal static Rgb Mix(Rgb a, Rgb b, double share) => new(
        (int)Math.Round((a.R * share) + (b.R * (1 - share))),
        (int)Math.Round((a.G * share) + (b.G * (1 - share))),
        (int)Math.Round((a.B * share) + (b.B * (1 - share))));

    /// <summary>White or the light theme's ink on a ground, whichever reads better.</summary>
    internal static Rgb BestInk(Rgb ground) => Contrast(White, ground) >= Contrast(Ink, ground) ? White : Ink;

    /// <summary>
    /// The least of <paramref name="ink"/> mixed into <paramref name="ground"/>, starting at <paramref name="from"/>, that
    /// clears <paramref name="ratio"/> against the ground: a quieter text that is still text.
    /// </summary>
    internal static Rgb Toward(Rgb ink, Rgb ground, double ratio, double from)
    {
        for (double share = from; share < 1; share += 0.01)
        {
            Rgb tried = Mix(ink, ground, share);
            if (Contrast(tried, ground) >= ratio)
            {
                return tried;
            }
        }

        return ink;
    }

    /// <summary>
    /// The page band's ground (Content, Groups, Organization, a form's): the action colour, darkened until white is 7.5:1 on
    /// it, because the band's resting tabs are white at 82 per cent and have to stay text.
    /// </summary>
    internal static Rgb Band(Rgb action)
    {
        Rgb band = action;
        for (double share = 0.02; share < 1 && Contrast(White, band) < 7.5; share += 0.02)
        {
            band = Mix(new Rgb(0, 0, 0), action, share);
        }

        return band;
    }

    /// <summary>The action colour as text: itself where it clears 4.5:1 on its own soft ground, darkened until it does.</summary>
    internal static Rgb AccentInk(Rgb action, Rgb? soft = null)
    {
        Rgb ground = soft ?? Mix(action, White, 0.09);
        for (double share = 0; share <= 0.6; share += 0.02)
        {
            Rgb tried = Mix(new Rgb(0, 0, 0), action, share);
            if (Contrast(tried, ground) >= 4.5 && Contrast(tried, White) >= 4.5)
            {
                return tried;
            }
        }

        return Ink;
    }
}
