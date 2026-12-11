using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Graticula.Architecture.Tests;

/// <summary>
/// Every <c>id</c> in the console's page is written once.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is a test.</b> The console is one page with every screen in it, and <c>getElementById</c>
/// returns the first element with an id, so a second screen that reuses an id reads and writes the first
/// screen's element and says nothing. It happened on 2026-12-11: the MCP catalog form's title and status
/// shared their ids with the Machines screen, and a catalog could not be created from Studio at all. The
/// design review found it by using the form; nothing in the build would have.
/// </para>
/// <para>
/// Only literal ids are read. An id built from a template hole (<c>${…}</c>) is the script's to keep
/// distinct, and comments are skipped because a commented-out block is not in the page.
/// </para>
/// </remarks>
public sealed partial class EveryConsoleIdIsUniqueTests
{
    [Fact]
    public void No_id_is_written_twice_in_the_console_page()
    {
        string page = Path.Combine(FindRepositoryRoot().FullName, "src", "Graticula.Host", "wwwroot", "index.html");
        string text = Comment().Replace(File.ReadAllText(page), "");

        string[] twice = [.. Id().Matches(text)
            .Select(m => m.Groups[1].Value)
            .Where(id => !id.Contains('$', StringComparison.Ordinal))
            .GroupBy(id => id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} ({g.Count()} times)")];

        Assert.True(
            twice.Length == 0,
            "These ids are written more than once in wwwroot/index.html: " + string.Join(", ", twice) + ". "
            + "getElementById finds only the first, so the second screen silently works on the first one's "
            + "element. Give the new one a prefix of its own, or make it a class if it is only styled.");
    }

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\sid=""([^""]+)""")]
    private static partial Regex Id();

    private static DirectoryInfo FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return directory!;
    }
}
