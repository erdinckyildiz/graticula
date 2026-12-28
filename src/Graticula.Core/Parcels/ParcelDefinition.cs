using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Graticula.Parcels;

/// <summary>One kind of parcel: the layer of its polygons and the layer of its lines.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="PolygonLayerId">The layer of its polygons, by which clients name the type.</param>
/// <param name="LineLayerId">The layer of its lines.</param>
/// <param name="Administrative">Whether it covers other parcels, as a district does.</param>
/// <param name="Strata">Whether its parcels lie over each other, as the floors of a building do.</param>
public sealed record ParcelType(string Name, int PolygonLayerId, int LineLayerId, bool Administrative = false, bool Strata = false);

/// <summary>What a service's parcel fabric is made of — ADR-371 §5.2.</summary>
public sealed record ParcelDefinition
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Its name.</summary>
    public string Name { get; init; } = "Parcel Fabric";

    /// <summary>How near two places are one, in the layers' units.</summary>
    public double Tolerance { get; init; } = 0.001;

    /// <summary>How many metres one unit of the layers is.</summary>
    public double MetresPerUnit { get; init; } = 1;

    /// <summary>The layer of the documents that make and retire parcels.</summary>
    public int RecordsLayerId { get; init; }

    /// <summary>The layer of the corners.</summary>
    public int PointsLayerId { get; init; }

    /// <summary>The layer of the lines measured between corners that bound no parcel.</summary>
    public int ConnectionsLayerId { get; init; }

    /// <summary>Where an adjustment writes its points.</summary>
    public int AdjustmentPointsLayerId { get; init; }

    /// <summary>Where an adjustment writes its measurements.</summary>
    public int AdjustmentLinesLayerId { get; init; }

    /// <summary>Where an adjustment writes how far the points would move.</summary>
    public int AdjustmentVectorsLayerId { get; init; }

    /// <summary>Where what was edited and not validated is shown.</summary>
    public int DirtyAreasLayerId { get; init; }

    /// <summary>Where points that break a rule are shown.</summary>
    public int PointErrorsLayerId { get; init; }

    /// <summary>Where lines that break a rule are shown.</summary>
    public int LineErrorsLayerId { get; init; }

    /// <summary>Where parcels that break a rule are shown.</summary>
    public int PolygonErrorsLayerId { get; init; }

    /// <summary>The kinds of parcel.</summary>
    public IReadOnlyList<ParcelType> Types { get; init; } = [];

    /// <summary>The kind whose polygons are in a layer.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>It, or null.</returns>
    public ParcelType? OfPolygons(int layerId) => Types.FirstOrDefault(t => t.PolygonLayerId == layerId);

    /// <summary>The kind whose lines are in a layer.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>It, or null.</returns>
    public ParcelType? OfLines(int layerId) => Types.FirstOrDefault(t => t.LineLayerId == layerId);

    /// <summary>The layers whose features the fabric is: what is loaded, checked and tracked.</summary>
    [JsonIgnore]
    public IEnumerable<int> FeatureLayers => Types.SelectMany(t => (int[])[t.PolygonLayerId, t.LineLayerId]).Append(ConnectionsLayerId).Append(PointsLayerId);

    /// <summary>The layers the server alone writes.</summary>
    [JsonIgnore]
    public IEnumerable<int> WrittenByServer => [DirtyAreasLayerId, PointErrorsLayerId, LineErrorsLayerId, PolygonErrorsLayerId];

    /// <summary>Reads what was kept.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>It.</returns>
    public static ParcelDefinition Read(string json) =>
        JsonSerializer.Deserialize<ParcelDefinition>(json, Json) ?? throw new JsonException("The parcel fabric's description is empty.");

    /// <summary>It as the store keeps it.</summary>
    /// <returns>The JSON.</returns>
    public string Write() => JsonSerializer.Serialize(this, Json);
}
