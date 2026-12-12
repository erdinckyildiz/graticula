using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Graticula.Architecture.Tests;

/// <summary>
/// ADR-346 §5.2: a provider's SDK is named only in its own adapter. The assistant's loop, its endpoints and every other
/// file of the server speak <c>IAssistantModel</c>'s types, so a third provider is an adapter, and a provider's SDK
/// changing its shapes reaches one file.
/// </summary>
/// <remarks>
/// The check is by namespace: a file that names <c>Anthropic.</c> or <c>OpenAI.</c> in a <c>using</c> or a qualified
/// type is the SDK's. It reads every project under <c>src</c>, because the reference is Graticula.Host's and nothing
/// stops a second project from adding one.
/// </remarks>
public sealed class AssistantPortTests
{
    private static readonly Regex NamesAnSdk = new(
        @"^\s*using\s+(global::)?(Anthropic|OpenAI)(\.|;)|\b(Anthropic|OpenAI)\.(Models|Chat|Exceptions|Core|Helpers)\b",
        RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> Adapters = new(StringComparer.Ordinal)
    {
        ["src/Graticula.Host/Assistant/AnthropicAssistantModel.cs"] = "Anthropic",
        ["src/Graticula.Host/Assistant/OpenAiAssistantModel.cs"] = "OpenAI",
    };

    private static string Root
    {
        get
        {
            DirectoryInfo? at = new(AppContext.BaseDirectory);

            while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "src")))
            {
                at = at.Parent;
            }

            Assert.True(at is not null, "Could not find the repository root from the test assembly.");

            return at!.FullName;
        }
    }

    [Fact]
    public void The_two_adapters_exist_and_each_names_its_own_sdk()
    {
        // A vacuous pass is the failure this guards: if an adapter moved, the next test would pass on nothing.
        foreach ((string relative, string sdk) in Adapters)
        {
            string path = Path.Combine(Root, relative);
            Assert.True(File.Exists(path), $"{relative} is the {sdk} adapter ADR-346 §5.2 names; it has moved or gone.");
            Assert.Contains(File.ReadAllLines(path), line => line.TrimStart().StartsWith($"using {sdk}", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void No_file_but_an_adapter_names_a_provider_sdk()
    {
        List<string> found = [];

        foreach (string path in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Root, path).Replace('\\', '/');

            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)
                || Adapters.ContainsKey(relative))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(path);

            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && NamesAnSdk.IsMatch(lines[i]))
                {
                    found.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(found.Count == 0,
            "A provider SDK is named outside its adapter (ADR-346 §5.2). Put what it needs behind IAssistantModel:\n"
            + string.Join("\n", found));
    }
}
