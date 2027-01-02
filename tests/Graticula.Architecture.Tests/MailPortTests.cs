using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Graticula.Architecture.Tests;

/// <summary>
/// ADR-400 §5.1: the mail library is named only in its own adapter. What composes a mail, keeps it and decides who gets it
/// speaks <c>IMailSender</c>'s types, so another way of sending one reaches one file.
/// </summary>
public sealed class MailPortTests
{
    private const string Adapter = "src/Graticula.Host/Notifications/MailSender.cs";

    private static readonly Regex NamesTheLibrary = new(@"^\s*using\s+(global::)?(MailKit|MimeKit)(\.|;)|\b(MailKit|MimeKit)\.[A-Z]", RegexOptions.CultureInvariant);

    [Fact]
    public void No_file_but_the_adapter_names_the_mail_library()
    {
        DirectoryInfo? at = new(AppContext.BaseDirectory);

        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "src")))
        {
            at = at.Parent;
        }

        Assert.True(at is not null, "Could not find the repository root from the test assembly.");
        List<string> found = [];

        foreach (string path in Directory.EnumerateFiles(Path.Combine(at!.FullName, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(at.FullName, path).Replace('\\', '/');

            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            if (Array.Exists(File.ReadAllLines(path), line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && NamesTheLibrary.IsMatch(line)))
            {
                found.Add(relative);
            }
        }

        // The adapter itself is in the list, so a moved adapter is a failure and not a pass on nothing.
        Assert.Equal([Adapter], found);
    }
}
