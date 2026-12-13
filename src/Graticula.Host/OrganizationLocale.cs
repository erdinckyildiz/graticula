using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Graticula.Host;

/// <summary>
/// An organisation's default language and number format — ADR-351. What a reader sees when they have not chosen for
/// themselves in My profile; with neither set, the browser's language and that language's way of writing numbers, as
/// before. Read by <c>i18n.js</c> from <c>org-locale.js</c>, which every page loads before it.
/// </summary>
internal static class OrganizationLocale
{
    /// <summary>The server setting the default is stored under, one per organisation.</summary>
    public const string Setting = "locale";

    /// <summary>The languages <c>i18n.js</c> has (ADR-349); a default outside them would never be used.</summary>
    public static readonly IReadOnlyList<string> Languages = ["en", "tr", "de", "es", "hi", "ar"];

    /// <summary>The number styles <c>i18n.js</c> writes: 1,234.5, 1.234,5 and 1 234,5.</summary>
    public static readonly IReadOnlyList<string> NumberStyles = ["comma", "dot", "space"];

    /// <summary>The default as stored; null in either field is the reader's browser, and both null is stored as nothing.</summary>
    public sealed record Stored(
        [property: JsonPropertyName("language")] string? Language,
        [property: JsonPropertyName("numbers")] string? Numbers);

    /// <summary>The stored default, or null for none or for a value that no longer names a language or style.</summary>
    public static Stored? Read(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            Stored? stored = JsonSerializer.Deserialize<Stored>(value);
            if (stored is null)
            {
                return null;
            }

            string? language = stored.Language is { } l && Contains(Languages, l) ? l : null;
            string? numbers = stored.Numbers is { } n && Contains(NumberStyles, n) ? n : null;
            return language is null && numbers is null ? null : new Stored(language, numbers);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Write(Stored stored) => JsonSerializer.Serialize(stored);

    /// <summary>
    /// A request's two values made clean: empty or <c>auto</c> is the reader's browser. Returns a refusal for a value
    /// that is neither, and <paramref name="clean"/> null when both are the browser's.
    /// </summary>
    public static string? Check(string? language, string? numbers, out Stored? clean)
    {
        clean = null;
        string? l = Plain(language);
        string? n = Plain(numbers);

        if (l is not null && !Contains(Languages, l))
        {
            return $"'{language}' is not a language Graticula has. It has {string.Join(", ", Languages)}.";
        }

        if (n is not null && !Contains(NumberStyles, n))
        {
            return $"'{numbers}' is not a number format. The formats are {string.Join(", ", NumberStyles)}.";
        }

        clean = l is null && n is null ? null : new Stored(l, n);
        return null;
    }

    /// <summary>
    /// The script every page loads before <c>i18n.js</c>: the default as <c>window.GraticulaOrgLocale</c>, or a
    /// comment when there is none. Values are only ever names from the two lists above, so nothing is escaped.
    /// </summary>
    public static string Script(Stored? stored) => stored is null
        ? "/* This organization leaves language and number format to each reader's browser (ADR-351). */\n"
        : "window.GraticulaOrgLocale = " + JsonSerializer.Serialize(new { language = stored.Language, numbers = stored.Numbers }) + ";\n";

    private static string? Plain(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() == "auto" ? null : value.Trim();

    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        foreach (string item in list)
        {
            if (item == value)
            {
                return true;
            }
        }

        return false;
    }
}
