using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Graticula.Linear;

/// <summary>The names of the fields a linear referencing system's layers have — ADR-378 §5.2.</summary>
public static class LrsField
{
#pragma warning disable CS1591 // each is the name it holds
    public const string RouteId = "routeid";
    public const string RouteName = "routename";
    public const string FromDate = "fromdate";
    public const string ToDate = "todate";
    public const string LineId = "lineid";
    public const string LineName = "linename";
    public const string LineOrder = "lineorder";
    public const string CenterlineId = "centerlineid";
    public const string NetworkId = "networkid";
    public const string Measure = "measure";
    public const string EventId = "eventid";
    public const string ToRouteId = "torouteid";
    public const string ToRouteName = "toroutename";
    public const string FromMeasure = "frommeasure";
    public const string ToMeasure = "tomeasure";
    public const string LocError = "locerror";
    public const string FromReferentMethod = "fromrefmethod";
    public const string FromReferentLocation = "fromreflocation";
    public const string FromReferentOffset = "fromrefoffset";
    public const string ToReferentMethod = "torefmethod";
    public const string ToReferentLocation = "toreflocation";
    public const string ToReferentOffset = "torefoffset";
    public const string Station = "station";
    public const string BackStation = "backstation";
    public const string StationDirection = "stationdirection";
    public const string DerivedRouteId = "derivedrouteid";
    public const string DerivedRouteName = "derivedroutename";
    public const string DerivedFromMeasure = "derivedfrommeasure";
    public const string DerivedToMeasure = "derivedtomeasure";
    public const string EffectiveDate = "effectivedate";
    public const string ActivityType = "activitytype";
    public const string IntersectionId = "intersectionid";
    public const string IntersectionName = "intersectionname";
    public const string FeatureId = "featureid";
    public const string FeatureClassName = "featureclassname";
    public const string TransactionId = "transactionid";
    public const string TransactionDate = "transactiondate";
    public const string UserName = "username";
    public const string LrsId = "lrsid";
    public const string EditData = "editdata";
    public const string Processed = "processed";
    public const string ProcessedTime = "processedtime";
    public const string ProcessedUser = "processeduser";
    public const string ProcessedVersion = "processedversion";
#pragma warning restore CS1591
}

/// <summary>What a measure counts.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LrsUnit>))]
public enum LrsUnit
{
    /// <summary>Metres.</summary>
    Meters,

    /// <summary>Kilometres.</summary>
    Kilometers,

    /// <summary>International feet.</summary>
    Feet,

    /// <summary>US survey feet.</summary>
    FeetUs,

    /// <summary>Yards.</summary>
    Yards,

    /// <summary>Miles.</summary>
    Miles,

    /// <summary>US survey miles.</summary>
    MilesUs,

    /// <summary>Nautical miles.</summary>
    NauticalMiles,
}

/// <summary>What units are to each other and to ArcGIS's words.</summary>
public static class LrsUnits
{
    /// <summary>How many metres one is.</summary>
    /// <param name="unit">The unit.</param>
    /// <returns>Them.</returns>
    public static double Metres(this LrsUnit unit) => unit switch
    {
        LrsUnit.Kilometers => 1000,
        LrsUnit.Feet => 0.3048,
        LrsUnit.FeetUs => 1200.0 / 3937,
        LrsUnit.Yards => 0.9144,
        LrsUnit.Miles => 1609.344,
        LrsUnit.MilesUs => 5280 * 1200.0 / 3937,
        LrsUnit.NauticalMiles => 1852,
        _ => 1,
    };

    /// <summary>ArcGIS's word for one.</summary>
    /// <param name="unit">The unit.</param>
    /// <returns>It.</returns>
    public static string Esri(this LrsUnit unit) => unit switch
    {
        LrsUnit.FeetUs => "esriFeetUS",
        LrsUnit.MilesUs => "esriMilesUS",
        _ => "esri" + unit,
    };

    /// <summary>The unit a word names.</summary>
    /// <param name="word">ArcGIS's word, or the bare name.</param>
    /// <returns>It, or null.</returns>
    public static LrsUnit? Read(string? word)
    {
        string bare = (word ?? string.Empty).Trim();
        bare = bare.StartsWith("esri", StringComparison.OrdinalIgnoreCase) ? bare[4..] : bare;
        bare = bare.Replace("_", string.Empty, StringComparison.Ordinal).Replace("SurveyFeet", "FeetUs", StringComparison.OrdinalIgnoreCase)
            .Replace("SurveyMiles", "MilesUs", StringComparison.OrdinalIgnoreCase);
        return !bare.All(char.IsLetter) || !Enum.TryParse(bare, ignoreCase: true, out LrsUnit unit) ? null : unit;
    }
}

/// <summary>What a gap between two parts of a route adds to its measures.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GapRule>))]
public enum GapRule
{
    /// <summary>The next whole multiple of the offset.</summary>
    SteppingIncrement,

    /// <summary>The offset.</summary>
    AddingIncrement,

    /// <summary>The straight distance over the gap.</summary>
    AddingEuclideanDistance,
}

/// <summary>What becomes of an event when the route under it is edited.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EventRule>))]
public enum EventRule
{
    /// <summary>It stays where it is on the ground, with a new measure.</summary>
    StayPut,

    /// <summary>It ends.</summary>
    Retire,

    /// <summary>It keeps its measure and goes where that is now.</summary>
    Move,

    /// <summary>It stays where it is, on another route that is there.</summary>
    Snap,

    /// <summary>It goes on over what was added.</summary>
    Cover,

    /// <summary>It keeps the measure of its route.</summary>
    HonorRouteMeasure,

    /// <summary>It keeps its distance from what it was measured from.</summary>
    HonorReferentLocation,
}

/// <summary>What was done to a route.</summary>
public enum RouteActivity
{
    /// <summary>It was made.</summary>
    Create = 1,

    /// <summary>Its measures changed.</summary>
    Calibrate = 2,

    /// <summary>It, or a part of it, ended.</summary>
    Retire = 4,

    /// <summary>It got longer.</summary>
    Extend = 5,

    /// <summary>A part of it went to another route.</summary>
    Reassign = 6,

    /// <summary>A part of it runs elsewhere.</summary>
    Realign = 7,

    /// <summary>A route that shares the part runs elsewhere with it.</summary>
    RealignOverlapping = 9,

    /// <summary>Its measures go the other way.</summary>
    Reverse = 10,

    /// <summary>It is called something else.</summary>
    Rename = 11,

    /// <summary>Its line was drawn better.</summary>
    CartoRealign = 12,

    /// <summary>It was taken away.</summary>
    Delete = 13,
}

/// <summary>One field a route id is put together from.</summary>
/// <param name="Name">The field.</param>
/// <param name="Length">How long it is; 0 for any length.</param>
/// <param name="Padding">What fills it up.</param>
/// <param name="Place">Where the filling goes: Left, Right, LeftAndRight, or None.</param>
/// <param name="PadsNull">Whether an empty value is filled up too.</param>
/// <param name="AllowsNull">Whether it may be empty.</param>
/// <param name="Lookup">The values it may have, with what each means; null for any.</param>
/// <param name="AnyValue">Whether a value that is not in the list is taken all the same.</param>
public sealed record RouteIdField(
    string Name, int Length = 0, string Padding = " ", string Place = "None", bool PadsNull = false, bool AllowsNull = false,
    IReadOnlyDictionary<string, string>? Lookup = null, bool AnyValue = false);

/// <summary>A rule by which one of several routes in one place is the first.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Fields">The fields compared, joined.</param>
/// <param name="EventLayerId">The event layer they are read from; null for the route's own.</param>
/// <param name="Greater">Whether the greater value wins.</param>
/// <param name="Numeric">Whether they are compared as numbers.</param>
/// <param name="Exceptions">Values that win over any other, the first most.</param>
public sealed record DominanceRule(
    string Name, IReadOnlyList<string> Fields, int? EventLayerId = null, bool Greater = false, bool Numeric = false,
    IReadOnlyList<string>? Exceptions = null);

/// <summary>A network: routes with measures of one kind.</summary>
public sealed record LrsNetwork
{
    /// <summary>Its number in the system.</summary>
    public int Id { get; init; }

    /// <summary>What it is called.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The layer of its routes.</summary>
    public int LayerId { get; init; }

    /// <summary>What its measures count.</summary>
    public LrsUnit Unit { get; init; } = LrsUnit.Meters;

    /// <summary>How many decimals of a measure are shown.</summary>
    public int Precision { get; init; } = 3;

    /// <summary>The fields a route id is put together from; empty for an id that is one field.</summary>
    public IReadOnlyList<RouteIdField> RouteIdFields { get; init; } = [];

    /// <summary>What stands between them.</summary>
    public string RouteIdSeparator { get; init; } = string.Empty;

    /// <summary>Whether the server makes the ids.</summary>
    public bool MakesRouteIds { get; init; } = true;

    /// <summary>Whether its routes lie one after another on lines.</summary>
    public bool SupportsLines { get; init; }

    /// <summary>The network whose lines its routes are; null for one of its own.</summary>
    public int? DerivedFrom { get; init; }

    /// <summary>What a gap adds.</summary>
    public GapRule Gap { get; init; } = GapRule.AddingEuclideanDistance;

    /// <summary>The offset of the gap rule.</summary>
    public double GapOffset { get; init; }

    /// <summary>Whether a line drawn better changes the measures.</summary>
    public bool RemeasuresOnCartoRealign { get; init; }

    /// <summary>Which of several routes is the first, rule by rule.</summary>
    public IReadOnlyList<DominanceRule> Dominance { get; init; } = [];
}

/// <summary>A layer of events: what lies at a measure, or between two, of a network's routes.</summary>
public sealed record LrsEvent
{
    private static readonly Dictionary<RouteActivity, EventRule> Usual = new()
    {
        [RouteActivity.CartoRealign] = EventRule.HonorRouteMeasure,
    };

    /// <summary>What it is called.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The layer.</summary>
    public int LayerId { get; init; }

    /// <summary>Its network's number.</summary>
    public int NetworkId { get; init; }

    /// <summary>Whether an event is a stretch and not a place.</summary>
    public bool IsLine { get; init; }

    /// <summary>Whether an event may run over several routes of a line.</summary>
    public bool Spans { get; init; }

    /// <summary>Whether an event holds its route's name.</summary>
    public bool StoresRouteName { get; init; }

    /// <summary>What an offset from a referent counts; null when the events hold none.</summary>
    public LrsUnit? ReferentUnit { get; init; }

    /// <summary>Whether an event holds the station of its measure.</summary>
    public bool HasStation { get; init; }

    /// <summary>Whether an event holds its place on the derived network.</summary>
    public bool HasDerived { get; init; }

    /// <summary>The rules that are not the usual ones.</summary>
    public IReadOnlyDictionary<RouteActivity, EventRule> Rules { get; init; } = new Dictionary<RouteActivity, EventRule>();

    /// <summary>The field of its measure, or of the smaller one.</summary>
    [JsonIgnore]
    public string From => IsLine ? LrsField.FromMeasure : LrsField.Measure;

    /// <summary>What becomes of its events after an activity.</summary>
    /// <param name="activity">The activity.</param>
    /// <returns>The rule.</returns>
    public EventRule After(RouteActivity activity) =>
        activity == RouteActivity.RealignOverlapping ? After(RouteActivity.Realign)
        : Rules.TryGetValue(activity, out EventRule rule) ? rule
        : Usual.GetValueOrDefault(activity, EventRule.StayPut);
}

/// <summary>A layer whose features cross a network's routes.</summary>
/// <param name="LayerId">It.</param>
/// <param name="NameField">The field its features are named by.</param>
/// <param name="Separator">What stands between the two names of an intersection.</param>
public sealed record IntersectingLayer(int LayerId, string? NameField, string Separator = " & ");

/// <summary>A layer of the places where a network's routes meet other things.</summary>
public sealed record LrsIntersections
{
    /// <summary>What it is called.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The layer.</summary>
    public int LayerId { get; init; }

    /// <summary>Its network's number.</summary>
    public int NetworkId { get; init; }

    /// <summary>The route field its names come from.</summary>
    public string RouteField { get; init; } = LrsField.RouteName;

    /// <summary>What the routes are crossed with.</summary>
    public IReadOnlyList<IntersectingLayer> With { get; init; } = [];

    /// <summary>How far apart in height two things may be and still meet; null when height is not looked at.</summary>
    public double? HeightTolerance { get; init; }
}

/// <summary>What a service's linear referencing system is made of — ADR-378 §5.2.</summary>
public sealed record LrsDefinition
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Its id.</summary>
    public Guid Id { get; init; }

    /// <summary>What it is called.</summary>
    public string Name { get; init; } = "LRS";

    /// <summary>What it is for.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>How near two places are one, in the layers' units.</summary>
    public double Tolerance { get; init; } = 0.001;

    /// <summary>How many metres one unit of the layers is.</summary>
    public double MetresPerUnit { get; init; } = 1;

    /// <summary>Whether a line or route must be locked before it is edited.</summary>
    public bool PreventsConflicts { get; init; }

    /// <summary>The layer of the lines the routes are made of.</summary>
    public int CenterlineLayerId { get; init; }

    /// <summary>The table of which line belongs to which route, and when.</summary>
    public int SequenceTableId { get; init; }

    /// <summary>The layer of the points that say what a route measures.</summary>
    public int CalibrationLayerId { get; init; }

    /// <summary>The layer of what was done to the routes.</summary>
    public int RedlineLayerId { get; init; }

    /// <summary>The table of the edits the events have not followed yet.</summary>
    public int EditLogTableId { get; init; }

    /// <summary>Its networks.</summary>
    public IReadOnlyList<LrsNetwork> Networks { get; init; } = [];

    /// <summary>Its event layers.</summary>
    public IReadOnlyList<LrsEvent> Events { get; init; } = [];

    /// <summary>Its intersection layers.</summary>
    public IReadOnlyList<LrsIntersections> Intersections { get; init; } = [];

    /// <summary>The network of a layer.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>It, or null.</returns>
    public LrsNetwork? NetworkOf(int layerId) => Networks.FirstOrDefault(n => n.LayerId == layerId);

    /// <summary>A network by its number.</summary>
    /// <param name="id">The number.</param>
    /// <returns>It, or null.</returns>
    public LrsNetwork? Network(int id) => Networks.FirstOrDefault(n => n.Id == id);

    /// <summary>The events of a layer.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>Them, or null.</returns>
    public LrsEvent? EventsOf(int layerId) => Events.FirstOrDefault(e => e.LayerId == layerId);

    /// <summary>The layers the system is made of.</summary>
    [JsonIgnore]
    public IEnumerable<int> Layers => Networks.Select(n => n.LayerId).Concat(Events.Select(e => e.LayerId)).Concat(Intersections.Select(i => i.LayerId))
        .Concat([CenterlineLayerId, SequenceTableId, CalibrationLayerId, RedlineLayerId, EditLogTableId]);

    /// <summary>The layers only the service's own operations write.</summary>
    [JsonIgnore]
    public IEnumerable<int> WrittenByServer => Networks.Select(n => n.LayerId).Concat([SequenceTableId, RedlineLayerId, EditLogTableId]);

    /// <summary>How long a distance on the map is as a measure of a network.</summary>
    /// <param name="network">The network.</param>
    /// <returns>Measure for one unit of the layers.</returns>
    public double Scale(LrsNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        return MetresPerUnit / network.Unit.Metres();
    }

    /// <summary>Reads what was kept.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>It.</returns>
    public static LrsDefinition Read(string json) =>
        JsonSerializer.Deserialize<LrsDefinition>(json, Json) ?? throw new JsonException("The linear referencing system's description is empty.");

    /// <summary>It as the store keeps it.</summary>
    /// <returns>The JSON.</returns>
    public string Write() => JsonSerializer.Serialize(this, Json);
}

/// <summary>An operation that cannot be done, in words for the one who asked.</summary>
/// <param name="message">Why.</param>
public sealed class LrsException(string message) : Exception(message);
