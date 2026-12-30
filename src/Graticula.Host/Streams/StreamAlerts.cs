using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Graticula.Geometries;

namespace Graticula.Host.Streams;

/// <summary>An alert as it is listed, sent to an address and written to a layer — ADR-381 §5.5.</summary>
internal static class StreamAlerts
{
    /// <summary>The observation an alert was raised for: its values and where it was.</summary>
    public static JsonObject Detail(StreamRaised raised)
    {
        JsonObject detail = [];

        if (raised.Arrival is not { } arrival)
        {
            return detail;
        }

        JsonObject values = [];

        foreach ((string name, object? value) in arrival.Feature.Attributes)
        {
            values[name] = value switch
            {
                null => null,
                long whole => whole,
                double number => number,
                _ => Convert.ToString(value, CultureInfo.InvariantCulture),
            };
        }

        detail["attributes"] = values;

        if (arrival is { Lon: { } lon, Lat: { } lat })
        {
            detail["x"] = lon;
            detail["y"] = lat;
        }

        return detail;
    }

    /// <summary>The body POSTed to a webhook: the stream, the alert and the observation, whose point is in WGS 84.</summary>
    public static byte[] Body(StreamAlertRow alert, string title, string origin) => Encoding.UTF8.GetBytes(new JsonObject
    {
        ["id"] = alert.Id.ToString(CultureInfo.InvariantCulture),
        ["stream"] = new JsonObject { ["id"] = alert.Stream.ToString("N"), ["title"] = title, ["url"] = origin.Length > 0 ? $"{origin}/studio/stream.html?id={alert.Stream:N}" : null },
        ["alert"] = alert.Name,
        ["when"] = alert.Kind,
        ["track"] = alert.Track,
        ["area"] = alert.Area,
        ["raisedAt"] = alert.Raised.ToUnixTimeMilliseconds(),
        ["observedAt"] = alert.Observed?.ToUnixTimeMilliseconds(),
        ["attributes"] = alert.Detail["attributes"]?.DeepClone(),
        ["geometry"] = alert.Detail["x"] is null ? null : new JsonObject
        {
            ["x"] = alert.Detail["x"]!.DeepClone(), ["y"] = alert.Detail["y"]!.DeepClone(), ["spatialReference"] = new JsonObject { ["wkid"] = 4326 },
        },
    }.ToJsonString());

    /// <summary>The names an alert's own values have where it is written to a layer, beside the observation's.</summary>
    public static readonly IReadOnlyList<string> Columns = ["alert", "alert_kind", "track", "area", "raised_at"];

    /// <summary>An alert as a layer's row: the layer keeps the values it has a column for.</summary>
    /// <param name="raised">The alert.</param>
    /// <param name="now">The time.</param>
    /// <returns>The row.</returns>
    public static StreamFeature Row(StreamRaised raised, DateTimeOffset now)
    {
        Dictionary<string, object?> values = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string name, object? value) in raised.Arrival?.Feature.Attributes ?? new Dictionary<string, object?>())
        {
            values[name] = value;
        }

        values["alert"] = raised.Rule.Name;
        values["alert_kind"] = raised.Rule.When;
        values["track"] = raised.Track;
        values["area"] = raised.Area;
        values["raised_at"] = now.ToUnixTimeMilliseconds();
        return new StreamFeature(0, raised.Arrival!.Feature.Geometry, values);
    }
}
