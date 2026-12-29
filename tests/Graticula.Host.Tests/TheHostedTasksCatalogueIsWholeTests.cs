using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-376 §5.2: one catalogue describes the analysis tasks to the services, to the door that takes a run and to Studio's
/// forms, and the work is done in Python. What the three read of it has to agree, and nothing else would say when it does not.
/// </summary>
public sealed class TheHostedTasksCatalogueIsWholeTests
{
    private static readonly string[] Kinds = ["layer", "table", "raster", "file", "routes", "value"];

    private static readonly string[] Types =
        ["features", "featuresList", "raster", "rasters", "rasterOrFeatures", "spectra", "item", "field", "fields", "number", "integer",
            "boolean", "string", "distance", "json"];

    private static string Source(params string[] path)
    {
        DirectoryInfo? at = new(AppContext.BaseDirectory);

        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "src", "Graticula.Host")))
        {
            at = at.Parent;
        }

        Assert.NotNull(at);
        return Path.Combine([at.FullName, "src", .. path]);
    }

    [Fact]
    public void A_task_is_named_once_and_says_what_it_is()
    {
        Assert.NotEmpty(HostedTasks.All);
        Assert.Empty(HostedTasks.All.GroupBy(t => (t.Service, t.Name.ToUpperInvariant())).Where(g => g.Count() > 1).Select(g => g.Key.ToString()));
        Assert.All(HostedTasks.All, t =>
        {
            Assert.Contains(t.Service, (string[])["feature", "raster"]);
            Assert.False(string.IsNullOrWhiteSpace(t.Label) || string.IsNullOrWhiteSpace(t.Description) || string.IsNullOrWhiteSpace(t.Keywords), t.Name);
            Assert.All(t.Results, r => Assert.Contains(r.Kind, Kinds));
            Assert.Equal(t.Parameters.Count, t.Parameters.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        });
    }

    [Fact]
    public void A_parameter_a_form_shows_can_be_asked_for()
    {
        List<string> wrong = [];

        foreach (HostedTask task in HostedTasks.All)
        {
            foreach (HostedParameter p in task.Parameters)
            {
                string at = $"{task.Name}.{p.Name}";

                if (!Types.Contains(p.Type)) { wrong.Add($"{at}: type {p.Type}"); }
                if (!p.Hidden && string.IsNullOrWhiteSpace(p.Label)) { wrong.Add($"{at}: no label"); }
                if (p.Hidden && p.Required) { wrong.Add($"{at}: required and not shown"); }
                if (p.Choices is { } choices && p.Default is { } usual && !choices.Contains(usual)) { wrong.Add($"{at}: default {usual}"); }
                if (p.Choices is { } words && p.Offers?.Any(o => !words.Contains(o.Value)) == true) { wrong.Add($"{at}: offers what it refuses"); }
                if (p.RequiredWhen is { } need)
                {
                    HostedParameter? other = task.Parameters.FirstOrDefault(q => q.Name == need.Parameter);

                    if (p.Required || p.Hidden || other is null || other.Hidden) { wrong.Add($"{at}: needed when {need.Parameter}"); }
                    else if (need.Is.Any(v => other.Type == "boolean" ? v is not ("true" or "false") : other.Offers?.Any(o => o.Value == v) != true))
                    {
                        wrong.Add($"{at}: needed when {need.Parameter} is what it cannot be");
                    }
                }

                if (p.Of?.Any(o => task.Parameters.All(q => q.Name != o)) == true) { wrong.Add($"{at}: of {string.Join(", ", p.Of)}"); }
            }

            foreach (HostedResult r in task.Results.Skip(1).Where(r => r.From is not null))
            {
                // The first is named by the run; each other is offered under Also make, by its label.
                if (string.IsNullOrWhiteSpace(r.Label)) { wrong.Add($"{task.Name}.{r.Name}: no label"); }
            }
        }

        Assert.Empty(wrong);
    }

    /// <summary>Studio's form has a control beside its plain box for every way the catalogue asks, and a heading for every category.</summary>
    [Fact]
    public void Studios_forms_know_every_way_a_parameter_is_asked()
    {
        string forms = File.ReadAllText(Source("Graticula.Host", "wwwroot", "analysis-forms.js"));
        Assert.All(HostedTasks.All.SelectMany(t => t.Parameters).Select(p => p.As).OfType<string>().Distinct().Where(way => way != "text"),
            way => Assert.Matches($"case \"{way}\":|=== \"{way}\"", forms));
        Assert.All(HostedTasks.All.Select(t => t.Category).Distinct(), category => Assert.Matches($"\\b{category}\\b", forms));
    }

    /// <summary>Another name of a parameter is of one the task has, or of one that names its result.</summary>
    [Fact]
    public void Every_other_name_is_a_name_of_something() =>
        Assert.Empty(HostedTasks.All.SelectMany(t => HostedTasks.OthersOf(t).Where(o => o.Name.Length > 0 && t.Parameters.All(p => p.Name != o.Name)
            && t.Results.All(r => t.NamedBy(r) != o.Name)).Select(o => $"{t.Name}.{o.Also}")));

    /// <summary>A default is a value of its parameter's type, not a text of it: a client writes functions from it.</summary>
    [Fact]
    public void Every_default_is_of_its_parameters_type() =>
        Assert.All(HostedTasks.All.SelectMany(t => t.Parameters).Where(p => p.Default is not null), p => Assert.True(
            (p.Type, HostedTaskEndpoints.DefaultOf(p)) is ("boolean", bool) or ("integer", long) or ("number" or "double", double)
                || (p.Type is not ("boolean" or "integer" or "number" or "double") && HostedTaskEndpoints.DefaultOf(p) is string), $"{p.Name}: {p.Type} {p.Default}"));

    /// <summary>Every task the server does not do itself is one grapy has under the same name and service.</summary>
    [Fact]
    public void Every_task_is_written()
    {
        HashSet<string> written = [.. Directory.EnumerateFiles(Source("grapy", "grapy"), "_hosted*.py")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "@task\\(\"(\\w+)\", \"(\\w+)\"").Select(m => $"{m.Groups[2].Value}.{m.Groups[1].Value}"))];
        Assert.Empty(HostedTasks.All.Where(t => !t.Own && !written.Contains($"{t.Service}.{t.Name}")).Select(t => $"{t.Service}.{t.Name}"));
    }
}
