using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Graticula.Api.ArcGis;

namespace Graticula.Host.Network;

/// <summary>
/// The travel modes a route service offers, as <c>supportedTravelModes</c> and <c>retrieveTravelModes</c> list them —
/// <see href="https://developers.arcgis.com/rest/services-reference/enterprise/retrieve-travel-modes/"/>, ADR-376 §5.13.
/// </summary>
/// <remarks>
/// <b>Only what is solved here.</b> A mode is one means of travel and one cost, so a service has one by time, when its
/// network knows time, and one by distance. The name decides the id, so a client that keeps an id finds it again.
/// </remarks>
internal static class TravelModes
{
    /// <summary>The modes of a service that travels one way.</summary>
    /// <param name="costing">Valhalla's costing model, or null for a network of the organisation's own.</param>
    /// <param name="timed">Whether travel times are known.</param>
    public static JsonArray Of(string? costing, bool timed)
    {
        (string word, string type, string way) = costing switch
        {
            "auto" => ("Driving", "AUTOMOBILE", "a car"),
            "truck" => ("Trucking", "TRUCK", "a truck"),
            "pedestrian" => ("Walking", "WALK", "a person on foot"),
            "bicycle" => ("Cycling", "OTHER", "a bicycle"),
            _ => ("Travel", "OTHER", "anything the network carries"),
        };

        JsonArray modes = [];

        if (timed)
        {
            modes.Add(Mode($"{word} Time", type, "TravelTime", $"The quickest way for {way}."));
        }

        modes.Add(Mode($"{word} Distance", type, "Kilometers", $"The shortest way for {way}."));
        return modes;
    }

    /// <summary>What <c>retrieveTravelModes</c> answers.</summary>
    /// <param name="modes">The modes; the first is the default.</param>
    public static JsonObject Answer(JsonArray modes) => new()
    {
        ["currentVersion"] = FeatureServerMetadataWriter.CurrentVersion,
        ["defaultTravelMode"] = modes[0]!["id"]!.GetValue<string>(),
        ["supportedTravelModes"] = modes,
    };

    private static JsonObject Mode(string name, string type, string impedance, string description) => new()
    {
        ["id"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16],
        ["name"] = name,
        ["type"] = type,
        ["description"] = description,
        ["impedanceAttributeName"] = impedance,
        ["timeAttributeName"] = "TravelTime",
        ["distanceAttributeName"] = "Kilometers",
        ["restrictionAttributeNames"] = new JsonArray(),
        ["attributeParameterValues"] = new JsonArray(),
        ["useHierarchy"] = false,
        ["uturnAtJunctions"] = "esriNFSBAllowBacktrack",
        ["simplificationTolerance"] = null,
        ["simplificationToleranceUnits"] = "esriUnknownUnits",
    };
}
