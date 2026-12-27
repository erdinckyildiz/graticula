using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Graticula.Platform.Catalog;

/// <summary>
/// How a join view's layer puts another layer's fields beside its own — ADR-368, ArcGIS's hosted join view.
/// </summary>
/// <remarks>
/// <b>Kept as it was asked for, by layer number and field name</b>, because the PostgreSQL view is remade from it when
/// the view's filter changes. The joined service is the view service's own <c>joins_service</c>, so a rename of either
/// is followed.
/// </remarks>
/// <param name="Layer">The joined layer's number in its service.</param>
/// <param name="Type"><c>left</c> keeps a feature without a match; <c>inner</c> leaves it out.</param>
/// <param name="Mode">
/// <c>first</c>, one matching row for each feature; <c>statistics</c>, one row of figures for each feature; <c>all</c>, a
/// row for each match.
/// </param>
/// <param name="On">The fields that must be equal, at least one pair.</param>
/// <param name="TargetFields">
/// The layer's own fields shown, by name even when all were asked for: a field added to the layer later is not in a view
/// until the view is made again (ADR-113 §3).
/// </param>
/// <param name="Fields">The joined layer's fields to show, and the name each has in the view.</param>
/// <param name="Order">For <c>first</c>: which match is the first.</param>
/// <param name="Statistics">For <c>statistics</c>: the number of matches, and the figures after it.</param>
public sealed record JoinDefinition(
    int Layer,
    string Type,
    string Mode,
    IReadOnlyList<JoinPair> On,
    IReadOnlyList<string> TargetFields,
    IReadOnlyList<JoinField> Fields,
    IReadOnlyList<JoinOrder> Order,
    IReadOnlyList<JoinStatistic> Statistics)
{
    /// <summary>One matching row for each feature.</summary>
    public const string First = "first";

    /// <summary>Figures of the matching rows for each feature.</summary>
    public const string Summary = "statistics";

    /// <summary>A row for each match.</summary>
    public const string All = "all";

    /// <summary>What the number of matching rows is called, in a view that summarises them.</summary>
    public const string CountField = "join_count";

    /// <summary>The figure that counts the matching rows; it has no field.</summary>
    public const string CountOfRows = "rows";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Whether a feature without a match is kept.</summary>
    [JsonIgnore]
    public bool KeepsUnmatched => Type == "left";

    /// <summary>The definition as the catalogue keeps it.</summary>
    /// <returns>JSON.</returns>
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Reads what the catalogue kept.</summary>
    /// <param name="json">The JSON, or null.</param>
    /// <returns>The definition, or null for none.</returns>
    public static JoinDefinition? Read(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<JoinDefinition>(json, Options);
}

/// <summary>Two fields a join holds equal.</summary>
/// <param name="Target">The layer's own field.</param>
/// <param name="Join">The joined layer's field.</param>
public sealed record JoinPair(string Target, string Join);

/// <summary>A joined field, and what it is called in the view.</summary>
/// <param name="Name">Its name in the joined layer.</param>
/// <param name="As">Its name in the view.</param>
public sealed record JoinField(string Name, string As);

/// <summary>What decides which match is the first.</summary>
/// <param name="Field">A field of the joined layer.</param>
/// <param name="Descending">Largest or latest first.</param>
public sealed record JoinOrder(string Field, bool Descending);

/// <summary>One figure of the matching rows.</summary>
/// <param name="Type"><c>rows</c>, <c>sum</c>, <c>avg</c>, <c>min</c>, <c>max</c>, <c>stddev</c> or <c>count</c>.</param>
/// <param name="Field">A field of the joined layer; empty for <c>rows</c>.</param>
/// <param name="As">Its name in the view.</param>
public sealed record JoinStatistic(string Type, string Field, string As);
