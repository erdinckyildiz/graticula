using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Graticula.Host;

/// <summary>
/// What an organisation tells whoever opens its pages — ADR-382: a banner across the top, and a notice to accept before
/// going on, one for people who are not signed in and one for members. The three objects are the portal's own
/// (<c>informationalBanner</c>, <c>anonymousAccessNotice</c>, <c>authenticatedAccessNotice</c>), so an ArcGIS client reads
/// and writes them as it does a portal's.
/// </summary>
internal static partial class OrganizationNotices
{
    /// <summary>The setting they are stored under, one per organisation.</summary>
    public const string Setting = "notices";

    /// <summary>The longest banner: it is one or two lines, and a phone shows about forty characters in one.</summary>
    public const int MaximumBanner = 300;

    /// <summary>The longest title of a notice.</summary>
    public const int MaximumTitle = 100;

    /// <summary>The longest text of a notice.</summary>
    public const int MaximumText = 10_000;

    /// <summary>The two ways a notice is answered.</summary>
    public static readonly IReadOnlyList<string> Buttons = ["acceptAndDecline", "okOnly"];

    /// <summary>The banner.</summary>
    public sealed record Banner(
        [property: JsonPropertyName("text")] string? Text, [property: JsonPropertyName("bgColor")] string? BgColor,
        [property: JsonPropertyName("fontColor")] string? FontColor, [property: JsonPropertyName("enabled")] bool Enabled);

    /// <summary>A notice.</summary>
    public sealed record Notice(
        [property: JsonPropertyName("title")] string? Title, [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("buttons")] string? Buttons, [property: JsonPropertyName("enabled")] bool Enabled);

    /// <summary>All three; one that was never set is null.</summary>
    public sealed record Stored(
        [property: JsonPropertyName("informationalBanner")] Banner? Banner,
        [property: JsonPropertyName("anonymousAccessNotice")] Notice? Anonymous,
        [property: JsonPropertyName("authenticatedAccessNotice")] Notice? Authenticated);

    /// <summary>What an organisation that set nothing has: all three off, in the shape a portal answers.</summary>
    public static readonly Stored None = new(
        new Banner(string.Empty, "#ffffff", "#000000", false), new Notice(string.Empty, string.Empty, "acceptAndDecline", false),
        new Notice(string.Empty, string.Empty, "okOnly", false));

    private static readonly JsonSerializerOptions Lenient = new() { PropertyNameCaseInsensitive = true };

    // In a script file and not in a page, so nothing in it is markup; U+2028 and U+2029 are escaped by the default encoder.
    private static readonly JsonSerializerOptions Scripted = new() { Encoder = JavaScriptEncoder.Default };

    /// <summary>The stored notices with what was never set filled in; <see cref="None"/> for none.</summary>
    public static Stored Read(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return None;
        }

        try
        {
            Stored? stored = JsonSerializer.Deserialize<Stored>(value);
            return stored is null ? None : new Stored(stored.Banner ?? None.Banner, stored.Anonymous ?? None.Anonymous, stored.Authenticated ?? None.Authenticated);
        }
        catch (JsonException)
        {
            return None;
        }
    }

    /// <summary>The notices as they are kept.</summary>
    public static string Write(Stored stored) => JsonSerializer.Serialize(stored);

    /// <summary>One of a request's objects as text, or why it is not one.</summary>
    public static string? Parse<T>(string text, string name, out T? parsed) where T : class
    {
        parsed = null;

        try
        {
            parsed = JsonSerializer.Deserialize<T>(text, Lenient);
        }
        catch (JsonException)
        {
            // Said below.
        }

        return parsed is null ? $"'{name}' is not a JSON object with the properties it needs." : null;
    }

    /// <summary>A banner made clean, or why it cannot be shown.</summary>
    public static string? Check(Banner asked, out Banner? clean)
    {
        clean = null;
        string text = (asked.Text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        string background = Color(asked.BgColor) ?? "#ffffff", font = Color(asked.FontColor) ?? "#000000";

        if (text.Length > MaximumBanner)
        {
            return $"A banner's text is at most {MaximumBanner} characters.";
        }

        if (asked.Enabled && text.Length == 0)
        {
            return "Write the banner's text, or turn the banner off.";
        }

        if (!Colors().IsMatch(background) || !Colors().IsMatch(font))
        {
            return "A banner's colors are written as #rrggbb, or as a CSS color's name.";
        }

        clean = new Banner(text, background, font, asked.Enabled);
        return null;
    }

    /// <summary>A notice made clean, or why it cannot be shown.</summary>
    public static string? Check(Notice asked, out Notice? clean)
    {
        clean = null;
        string title = (asked.Title ?? string.Empty).ReplaceLineEndings(" ").Trim(), text = (asked.Text ?? string.Empty).ReplaceLineEndings("\n").Trim();

        // ArcGIS's own page spells the value two ways ("acceptAndDecilne" in its table), so both are read.
        string buttons = string.IsNullOrWhiteSpace(asked.Buttons) || asked.Buttons == "acceptAndDecilne" ? "acceptAndDecline" : asked.Buttons;

        if (title.Length > MaximumTitle)
        {
            return $"A notice's title is at most {MaximumTitle} characters.";
        }

        if (text.Length > MaximumText)
        {
            return $"A notice's text is at most {MaximumText:N0} characters.";
        }

        if (buttons != "acceptAndDecline" && buttons != "okOnly")
        {
            return "A notice's buttons are acceptAndDecline or okOnly.";
        }

        if (asked.Enabled && (title.Length == 0 || text.Length == 0))
        {
            return "Write the notice's title and text, or turn the notice off.";
        }

        clean = new Notice(title, text, buttons, asked.Enabled);
        return null;
    }

    /// <summary>
    /// The script every page loads: what is on, and the code that draws it; a comment when nothing is, so an organisation
    /// without notices pays one small request answered 304.
    /// </summary>
    public static string Script(Stored stored, string draw)
    {
        Banner? banner = stored.Banner is { Enabled: true } ? stored.Banner : null;
        Notice? anonymous = stored.Anonymous is { Enabled: true } ? stored.Anonymous : null, members = stored.Authenticated is { Enabled: true } ? stored.Authenticated : null;

        return banner is null && anonymous is null && members is null
            ? "/* This organization shows no banner and no access notice (ADR-382). */\n"
            : $"{draw}\nGraticulaNotices.show({JsonSerializer.Serialize(new { banner, anonymous, members }, Scripted)});\n";
    }

    private static string? Color(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    [GeneratedRegex("^(#[0-9a-f]{3}|#[0-9a-f]{6}|[a-z]{3,30})$", RegexOptions.CultureInvariant)]
    private static partial Regex Colors();
}
