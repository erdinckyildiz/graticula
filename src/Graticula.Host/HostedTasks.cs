using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Graticula.Host;

/// <summary>One parameter of a task of the server's own.</summary>
/// <param name="Name">Its documented name.</param>
/// <param name="Type">
/// What it holds: <c>features</c>, <c>featuresList</c>, <c>raster</c>, <c>rasters</c>, <c>rasterOrFeatures</c>, <c>spectra</c>
/// and <c>item</c> name something the server hands the run; <c>field</c>, <c>fields</c>, <c>number</c>, <c>integer</c>,
/// <c>boolean</c>, <c>string</c>, <c>distance</c> and <c>json</c> are values.
/// </param>
/// <param name="Required">Whether the task cannot run without it.</param>
/// <param name="Choices">The words it may be, or null.</param>
/// <param name="Default">What stands for it when it is not sent, or null.</param>
/// <param name="Label">What Studio's form calls it.</param>
/// <param name="Hint">What the form says under it, or null.</param>
/// <param name="Offers">What the form offers for it, or null: the choices, or the usual words where others are taken too.</param>
/// <param name="As">How the form asks for it where its type does not say, or null.</param>
/// <param name="Of">The layers whose fields it names, or null.</param>
/// <param name="Hidden">Whether the form leaves it to clients that send the parameter themselves.</param>
/// <param name="RequiredWhen">When a run needs it although it is optional, or null.</param>
internal sealed record HostedParameter(
    string Name, string Type, bool Required = false, IReadOnlyList<string>? Choices = null, string? Default = null, string? Label = null,
    string? Hint = null, IReadOnlyList<HostedOffer>? Offers = null, string? As = null, IReadOnlyList<string>? Of = null, bool Hidden = false,
    HostedNeed? RequiredWhen = null);

/// <summary>When an optional parameter is needed after all: while another has one of these values.</summary>
/// <param name="Parameter">The other parameter.</param>
/// <param name="Is">Its values that make this one needed.</param>
internal sealed record HostedNeed(string Parameter, IReadOnlyList<string> Is);

/// <summary>One thing a form offers for a parameter.</summary>
/// <param name="Value">What is sent.</param>
/// <param name="Label">What it is called.</param>
internal sealed record HostedOffer(string Value, string Label);

/// <summary>One result of a task of the server's own.</summary>
/// <param name="Name">Its documented name.</param>
/// <param name="Kind"><c>layer</c>, <c>table</c>, <c>raster</c>, <c>file</c>, <c>routes</c> or <c>value</c>.</param>
/// <param name="From">The parameter that names it, or null for <c>outputName</c>.</param>
/// <param name="Label">What Studio's form calls it, for a result beside the first, or null.</param>
internal sealed record HostedResult(string Name, string Kind, string? From = null, string? Label = null);

/// <summary>A task of the server's own — ADR-376.</summary>
/// <param name="Service"><c>feature</c> or <c>raster</c>: which analysis service has it.</param>
/// <param name="Name">Its documented name.</param>
/// <param name="Category">The heading Studio lists it under.</param>
/// <param name="Label">Its name as people read it.</param>
/// <param name="Description">What it does, in a sentence.</param>
/// <param name="Results">What it answers.</param>
/// <param name="Parameters">What it takes.</param>
/// <param name="Own">Whether the server does the work itself, without the Python process.</param>
/// <param name="Keywords">What else people call it, for Studio's Find a tool.</param>
internal sealed record HostedTask(
    string Service, string Name, string Category, string Label, string Description,
    IReadOnlyList<HostedResult> Results, IReadOnlyList<HostedParameter> Parameters, bool Own = false, string? Keywords = null)
{
    /// <summary>The parameter that names a result: its own, or <c>outputName</c> for the first.</summary>
    public string? NamedBy(HostedResult result) => result.From ?? (result == Results[0] ? Names.GetValueOrDefault(Name, "outputName") : null);

    // The one task whose result is named by the collection it makes.
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal) { ["CreateImageCollection"] = "imageCollection" };
}

/// <summary>
/// The catalogue of the tasks the server offers beside its SQL analyses and GenerateRaster — ADR-376 §5.2: read once from
/// <c>hosted-tasks.json</c>, by the services that describe them, the door that takes a run, and Studio's forms.
/// </summary>
internal static class HostedTasks
{
    private static readonly Lazy<IReadOnlyList<HostedTask>> Read = new(() =>
    {
        using Stream source = typeof(HostedTasks).Assembly.GetManifestResourceStream("Graticula.Host.hosted-tasks.json")
            ?? throw new InvalidOperationException("hosted-tasks.json is not in the assembly.");
        return JsonSerializer.Deserialize<HostedTask[]>(source, JsonSerializerOptions.Web)!;
    });

    /// <summary>Every task.</summary>
    public static IReadOnlyList<HostedTask> All => Read.Value;

    /// <summary>
    /// The other names a task's parameters come by. ArcGIS's REST reference and its ArcGIS API for Python spell these differently; the API
    /// writes its functions from this server's description, and one it does not find by its own name cannot be called at all.
    /// </summary>
    private static readonly Dictionary<string, (string Also, string Name)[]> Others = new(StringComparer.Ordinal)
    {
        ["FindHotSpots"] = [("dividedByField", "divideByField")],
        ["CalculateTravelCost"] = [("outputBacklinkName", "outputBlacklinkName")],
        ["ClassifyPixelsUsingDeepLearning"] = [("outputClassifiedRaster", "outputClassifedRaster")],
        ["DetermineTravelCostPathsToDestinations"] = [("inputDestinationRasterOrFeatures", "inputDestinationRasterorFeatures")],
        ["GenerateRasterCollection"] = [("outputBasename", string.Empty)],
        ["TrainClassifier"] = [("outputEcdItemName", "outputName")],
        ["TrainRandomTreesRegressionModel"] = [("outputEcdItemName", "outputName")],
        ["Watershed"] = [("inPourPointRasterOrFeatures", "inPourPointData")],
        ["AggregateMultidimensionalRaster"] = [("ignoreNodata", "ignoreNoData")],
        ["GenerateTrendRaster"] = [("ignoreNodata", "ignoreNoData")],
        ["OptimalRegionConnections"] = [("inputRegionRasterOrFeatures", "inputRegionsRasterOrFeatures")],
        ["AnalyzeChangesUsingLandTrendr"] = [("vertexCountOvershoot", "vertextCountOvershoot")],
        ["DetectChangeUsingDeepLearning"] = [("modelArguments", "arguments"), ("outputClassifiedRasterName", "outputClassifiedRaster")],
    };

    /// <summary>The other names a task's parameters come by, each with its documented one; empty for one that has no effect here.</summary>
    public static IReadOnlyList<(string Also, string Name)> OthersOf(HostedTask task) => Others.GetValueOrDefault(task.Name) ?? [];

    /// <summary>What was sent, by a parameter's documented name, whichever of its names it was sent by.</summary>
    public static Func<string, string?> ByEveryName(HostedTask task, Func<string, string?> asked) => name =>
        asked(name) is { } sent && !string.IsNullOrWhiteSpace(sent) ? sent
            : OthersOf(task).Where(o => o.Name == name).Select(o => asked(o.Also)).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o));

    /// <summary>One service's tasks.</summary>
    public static IEnumerable<HostedTask> Of(string service) => All.Where(t => t.Service == service);

    /// <summary>A task by its name, whatever its case.</summary>
    public static HostedTask? Find(string service, string name) =>
        All.FirstOrDefault(t => t.Service == service && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
}
