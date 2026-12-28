using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Graticula.Network.Utility;

/// <summary>A trace that cannot be run, with the sentence why.</summary>
public sealed class TraceException(string message) : Exception(message);

/// <summary>The kinds of trace.</summary>
public enum TraceType
{
    /// <summary>Everything that connects.</summary>
    Connected,

    /// <summary>What a subnetwork holds.</summary>
    Subnetwork,

    /// <summary>Where a subnetwork begins.</summary>
    SubnetworkController,

    /// <summary>What feeds a place.</summary>
    Upstream,

    /// <summary>What a place feeds.</summary>
    Downstream,

    /// <summary>Where the flow has two ways round.</summary>
    Loops,

    /// <summary>The least costly way between two places.</summary>
    ShortestPath,

    /// <summary>What has to be closed to cut a place off.</summary>
    Isolation,

    /// <summary>The ways between a start and a stop.</summary>
    Path,
}

/// <summary>Which elements something is asked of.</summary>
public enum TraceScope
{
    /// <summary>Both.</summary>
    JunctionsAndEdges,

    /// <summary>Junctions and devices.</summary>
    Junctions,

    /// <summary>Lines.</summary>
    Edges,
}

/// <summary>A comparison.</summary>
public enum TraceOperator
{
    /// <summary>The same.</summary>
    Equal,

    /// <summary>Not the same.</summary>
    NotEqual,

    /// <summary>More.</summary>
    GreaterThan,

    /// <summary>More or the same.</summary>
    GreaterThanEqual,

    /// <summary>Less.</summary>
    LessThan,

    /// <summary>Less or the same.</summary>
    LessThanEqual,

    /// <summary>Every bit of the value is there.</summary>
    IncludesTheValues,

    /// <summary>Some bit of the value is not.</summary>
    DoesNotIncludeTheValues,

    /// <summary>Some bit of the value is there.</summary>
    IncludesAny,

    /// <summary>No bit of it is.</summary>
    DoesNotIncludeAny,
}

/// <summary>What a function makes of the values.</summary>
public enum TraceFunctionType
{
    /// <summary>Their sum.</summary>
    Add,

    /// <summary>The first less the others.</summary>
    Subtract,

    /// <summary>Their mean.</summary>
    Average,

    /// <summary>How many there are.</summary>
    Count,

    /// <summary>The least.</summary>
    Min,

    /// <summary>The most.</summary>
    Max,
}

/// <summary>A condition on an attribute or a category.</summary>
/// <param name="Name">The attribute; for a category, whatever it is called.</param>
/// <param name="Category">Whether it asks about a category, which is then the value.</param>
/// <param name="Operator">The comparison.</param>
/// <param name="Value">What it is compared with: a number, a category, or another attribute's name.</param>
/// <param name="Specific">Whether the value is a value and not an attribute's name.</param>
/// <param name="OrNext">Whether it and the next one are alternatives.</param>
public sealed record TraceCondition(string Name, bool Category, TraceOperator Operator, string Value, bool Specific, bool OrNext);

/// <summary>A function over the elements, and as a barrier the point at which it stops.</summary>
/// <param name="Type">What it makes.</param>
/// <param name="Attribute">Of which attribute.</param>
public sealed record TraceFunction(TraceFunctionType Type, string Attribute)
{
    /// <summary>Which elements it takes.</summary>
    public IReadOnlyList<TraceCondition> Conditions { get; init; } = [];

    /// <summary>The field of a subnetwork's line it is written into.</summary>
    public string? Summary { get; init; }

    /// <summary>What the caller calls it.</summary>
    public string? Name { get; init; }

    /// <summary>As a barrier: the comparison.</summary>
    public TraceOperator Operator { get; init; }

    /// <summary>As a barrier: the value.</summary>
    public double Value { get; init; }

    /// <summary>As a barrier: whether each way out of a start has its own sum.</summary>
    public bool Local { get; init; }
}

/// <summary>A value that travels from the controllers outward.</summary>
/// <param name="Attribute">Of which attribute.</param>
/// <param name="Substitution">The attribute whose values change its bits, or null.</param>
/// <param name="Function"><c>bitwiseAnd</c>, <c>min</c> or <c>max</c>.</param>
/// <param name="Operator">What it has to stay.</param>
/// <param name="Value">Compared with this.</param>
/// <param name="Field">The field it is written into.</param>
public sealed record TracePropagator(string Attribute, string? Substitution, string Function, TraceOperator Operator, double Value, string? Field);

/// <summary>A kind of asset, in a filter.</summary>
/// <param name="SourceId">The class.</param>
/// <param name="Group">The group.</param>
/// <param name="Type">The type.</param>
public readonly record struct AssetFilter(int SourceId, int Group, int Type);

/// <summary>What a trace does on its way, read from the document ArcGIS's clients send — ADR-370 §5.4.</summary>
public sealed record TraceConfiguration
{
    /// <summary>Whether what contains the results is in them.</summary>
    public bool IncludeContainers { get; init; }

    /// <summary>Whether what the results contain is.</summary>
    public bool IncludeContent { get; init; }

    /// <summary>Whether what carries them is.</summary>
    public bool IncludeStructures { get; init; }

    /// <summary>Whether what stopped the trace is.</summary>
    public bool IncludeBarriers { get; init; } = true;

    /// <summary>Whether a dirty feature on the way fails the trace.</summary>
    public bool ValidateConsistency { get; init; }

    /// <summary>For an isolation: whether what is cut off is in the results.</summary>
    public bool IncludeIsolated { get; init; }

    /// <summary>Whether a start that is a barrier is passed all the same.</summary>
    public bool IgnoreBarriersAtStarts { get; init; }

    /// <summary>Whether containers stop at the first one with a place on the map.</summary>
    public bool ToFirstSpatialContainer { get; init; }

    /// <summary>Whether a loop is followed upstream and downstream.</summary>
    public bool AllowIndeterminate { get; init; } = true;

    /// <summary>Whether the direction is the lines' own.</summary>
    public bool Digitized { get; init; }

    /// <summary>The domain network.</summary>
    public string? DomainNetwork { get; init; }

    /// <summary>The tier.</summary>
    public string? Tier { get; init; }

    /// <summary>The tier an upstream or downstream trace goes on to.</summary>
    public string? TargetTier { get; init; }

    /// <summary>The subnetwork.</summary>
    public string? Subnetwork { get; init; }

    /// <summary>What a way costs.</summary>
    public string? CostAttribute { get; init; }

    /// <summary>The attribute whose bits a loop or a way has to share.</summary>
    public string? BitsetAttribute { get; init; }

    /// <summary>What barriers are asked of.</summary>
    public TraceScope Scope { get; init; }

    /// <summary>What filters are asked of.</summary>
    public TraceScope FilterScope { get; init; }

    /// <summary>What stops it.</summary>
    public IReadOnlyList<TraceCondition> Barriers { get; init; } = [];

    /// <summary>What stops it by a sum.</summary>
    public IReadOnlyList<TraceFunction> FunctionBarriers { get; init; } = [];

    /// <summary>What cuts the result.</summary>
    public IReadOnlyList<TraceCondition> Filters { get; init; } = [];

    /// <summary>What cuts the result by a sum.</summary>
    public IReadOnlyList<TraceFunction> FunctionFilters { get; init; } = [];

    /// <summary>What is counted.</summary>
    public IReadOnlyList<TraceFunction> Functions { get; init; } = [];

    /// <summary>What travels.</summary>
    public IReadOnlyList<TracePropagator> Propagators { get; init; } = [];

    /// <summary>The only kinds of asset in the result.</summary>
    public IReadOnlyList<AssetFilter> OutputFilters { get; init; } = [];

    /// <summary>What a result has to be.</summary>
    public IReadOnlyList<TraceCondition> OutputConditions { get; init; } = [];

    /// <summary>How many of the nearest to find, or 0.</summary>
    public int NearestCount { get; init; }

    /// <summary>What nearness is.</summary>
    public string? NearestCost { get; init; }

    /// <summary>The nearest of these categories.</summary>
    public IReadOnlyList<string> NearestCategories { get; init; } = [];

    /// <summary>The nearest of these kinds.</summary>
    public IReadOnlyList<AssetFilter> NearestAssets { get; init; } = [];

    /// <summary>How many ways between a start and a stop.</summary>
    public int Paths { get; init; } = 1;

    /// <summary>The most hops of one.</summary>
    public int Hops { get; init; } = 100;

    /// <summary>Reads a kind of trace.</summary>
    /// <param name="said">What the client says.</param>
    /// <returns>It.</returns>
    public static TraceType TypeOf(string? said) => Enum.TryParse(said?.Trim().Replace(" ", string.Empty, StringComparison.Ordinal), true, out TraceType type)
        && !int.TryParse(said, out _)
            ? type
            : string.Equals(said?.Trim(), "subnetwork controllers", StringComparison.OrdinalIgnoreCase) ? TraceType.SubnetworkController
            : throw new TraceException(string.Equals(said?.Trim(), "circuit", StringComparison.OrdinalIgnoreCase)
                ? "A circuit trace is a telecom domain network's, which this server's networks do not have."
                : $"'traceType' is connected, subnetwork, subnetworkController, upstream, downstream, loops, shortestPath, path or isolation, not '{said}'.");

    /// <summary>Reads a configuration.</summary>
    /// <param name="sent">What the client sent; null or no object for the ordinary one.</param>
    /// <returns>It.</returns>
    public static TraceConfiguration Read(JsonElement? sent)
    {
        if (sent is not { ValueKind: JsonValueKind.Object } o)
        {
            return new TraceConfiguration();
        }

        JsonElement? near = Get(o, "nearestNeighbor") is { ValueKind: JsonValueKind.Object } n ? n : null;

        if (Text(o, "arcadeExpressionBarrier") is { Length: > 0 })
        {
            throw new TraceException("'arcadeExpressionBarrier' is not offered. Say it as conditionBarriers on network attributes.");
        }

        return new TraceConfiguration
        {
            IncludeContainers = Flag(o, "includeContainers"),
            IncludeContent = Flag(o, "includeContent"),
            IncludeStructures = Flag(o, "includeStructures"),
            IncludeBarriers = Flag(o, "includeBarriers", true),
            ValidateConsistency = Flag(o, "validateConsistency"),
            IncludeIsolated = Flag(o, "includeIsolated"),
            IgnoreBarriersAtStarts = Flag(o, "ignoreBarriersAtStartingPoints"),
            ToFirstSpatialContainer = Flag(o, "includeUpToFirstSpatialContainer"),
            AllowIndeterminate = Flag(o, "allowIndeterminateFlow", true),
            Digitized = Flag(o, "useDigitizedDirection"),
            DomainNetwork = Text(o, "domainNetworkName"),
            Tier = Text(o, "tierName"),
            TargetTier = Text(o, "targetTierName"),
            Subnetwork = Text(o, "subnetworkName"),
            CostAttribute = Text(o, "shortestPathNetworkAttributeName"),
            BitsetAttribute = Text(o, "filterBitsetNetworkAttributeName"),
            Scope = ScopeOf(Text(o, "traversabilityScope")),
            FilterScope = ScopeOf(Text(o, "filterScope")),
            Barriers = Conditions(o, "conditionBarriers"),
            FunctionBarriers = Sums(o, "functionBarriers", barrier: true),
            Filters = Conditions(o, "filterBarriers"),
            FunctionFilters = Sums(o, "filterFunctionBarriers", barrier: true),
            Functions = Sums(o, "functions", barrier: false),
            Propagators = [.. Each(o, "propagators").Select(p => new TracePropagator(
                Text(p, "networkAttributeName") ?? throw new TraceException("Each of 'propagators' names a networkAttributeName."),
                Text(p, "substitutionAttributeName"), Text(p, "propagatorFunctionType") ?? "bitwiseAnd", OperatorOf(Text(p, "operator") ?? "includesAny"),
                Number(p, "value"), Text(p, "propagatedAttributeName")))],
            OutputFilters = Assets(o, "outputFilters"),
            OutputConditions = Conditions(o, "outputConditions"),
            NearestCount = near is { } k && Get(k, "count") is { } c && c.TryGetDouble(out double count) && count > 0 ? (int)Math.Min(count, int.MaxValue) : 0,
            NearestCost = near is { } cost ? Text(cost, "costNetworkAttributeName") : null,
            NearestCategories = near is { } cat ? [.. Each(cat, "nearestCategories").Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)] : [],
            NearestAssets = near is { } assets ? Assets(assets, "nearestAssets") : [],
            Paths = Get(o, "numPaths") is { ValueKind: JsonValueKind.Number } ways && ways.TryGetInt32(out int w) && w > 0 ? Math.Min(w, 100) : 1,
            Hops = Get(o, "maxHops") is { ValueKind: JsonValueKind.Number } hops && hops.TryGetInt32(out int h) && h > 0 ? h : 100,
        };
    }

    /// <summary>This with a tier's own barriers and counts where it has none, as a subnetwork is traced.</summary>
    /// <param name="tier">The tier's.</param>
    /// <returns>Both.</returns>
    public TraceConfiguration Over(TraceConfiguration tier)
    {
        ArgumentNullException.ThrowIfNull(tier);
        return tier with { DomainNetwork = DomainNetwork, Tier = Tier, Subnetwork = Subnetwork };
    }

    private static TraceScope ScopeOf(string? said) => string.IsNullOrEmpty(said) ? TraceScope.JunctionsAndEdges
        : Enum.TryParse(said, true, out TraceScope scope) ? scope
        : throw new TraceException($"A scope is junctions, edges or junctionsAndEdges, not '{said}'.");

    private static TraceOperator OperatorOf(string? said) => Enum.TryParse(said, true, out TraceOperator op) && !int.TryParse(said, out _) ? op
        : throw new TraceException($"'{said}' is not an operator of a trace.");

    private static IReadOnlyList<TraceCondition> Conditions(JsonElement o, string name) =>
    [
        .. Each(o, name).Select(c =>
        {
            bool category = string.Equals(Text(c, "type"), "category", StringComparison.OrdinalIgnoreCase);
            return new TraceCondition(
                Text(c, "name") ?? (category ? "Category" : throw new TraceException($"Each of '{name}' names a network attribute.")), category,
                OperatorOf(Text(c, "operator") ?? "equal"), Text(c, "value") ?? string.Empty,
                Flag(c, "isSpecificValue", Flag(c, "isTypeSpecificValue", true)), Flag(c, "combineUsingOr"));
        }),
    ];

    private static IReadOnlyList<TraceFunction> Sums(JsonElement o, string name, bool barrier) =>
    [
        .. Each(o, name).Select(f => new TraceFunction(
            Enum.TryParse(Text(f, "functionType"), true, out TraceFunctionType type) ? type
                : throw new TraceException($"'{Text(f, "functionType")}' is not a function: add, subtract, average, count, min or max."),
            Text(f, "networkAttributeName") ?? throw new TraceException($"Each of '{name}' names a networkAttributeName."))
        {
            Conditions = Conditions(f, "conditions"),
            Summary = Text(f, "summaryAttributeName"),
            Name = Text(f, "functionName"),
            Operator = barrier ? OperatorOf(Text(f, "operator")) : default,
            Value = barrier ? Number(f, "value") : 0,
            Local = Flag(f, "useLocalValues"),
        }),
    ];

    private static IReadOnlyList<AssetFilter> Assets(JsonElement o, string name) =>
        [.. Each(o, name).Select(a => new AssetFilter((int)Number(a, "networkSourceId"), (int)Number(a, "assetGroupCode"), (int)Number(a, "assetTypeCode")))];

    private static JsonElement? Get(JsonElement o, string name)
    {
        foreach (JsonProperty p in o.EnumerateObject())
        {
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return p.Value;
            }
        }

        return null;
    }

    private static JsonElement[] Each(JsonElement o, string name) =>
        Get(o, name) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];

    private static string? Text(JsonElement o, string name) => Get(o, name) switch
    {
        { ValueKind: JsonValueKind.String } s => string.IsNullOrWhiteSpace(s.GetString()) ? null : s.GetString(),
        { ValueKind: JsonValueKind.Number } n => n.GetRawText(),
        { ValueKind: JsonValueKind.True } => "1",
        { ValueKind: JsonValueKind.False } => "0",
        _ => null,
    };

    private static bool Flag(JsonElement o, string name, bool otherwise = false) => Get(o, name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.String } s when bool.TryParse(s.GetString(), out bool b) => b,
        { ValueKind: JsonValueKind.Number } n => n.TryGetDouble(out double d) && d != 0,
        _ => otherwise,
    };

    private static double Number(JsonElement o, string name) =>
        double.TryParse(Text(o, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d
            : throw new TraceException($"'{name}' is a number.");
}
