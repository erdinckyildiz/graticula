using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network;

namespace Graticula.Host.Streams;

/// <summary>What one alert has come to for one track — ADR-381 §5.5.</summary>
internal sealed class StreamLatch
{
    /// <summary>Whether it holds and has been said, so that it is not said with every observation.</summary>
    [JsonPropertyName("on")]
    public bool On { get; set; }

    /// <summary>When it began to hold, in epoch milliseconds; for standing still, when the track came to rest.</summary>
    [JsonPropertyName("since")]
    public long? Since { get; set; }

    /// <summary>When it was last said.</summary>
    [JsonPropertyName("said")]
    public long? Said { get; set; }

    /// <summary>Where the track came to rest, longitude.</summary>
    [JsonPropertyName("x")]
    public double? Lon { get; set; }

    /// <summary>Where the track came to rest, latitude.</summary>
    [JsonPropertyName("y")]
    public double? Lat { get; set; }

    /// <summary>The areas the track was in at its last observation; null when it has had none.</summary>
    [JsonPropertyName("in")]
    public List<string>? In { get; set; }
}

/// <summary>What a stream remembers of a track — ADR-381 §5.3.</summary>
internal sealed class StreamTrack
{
    /// <summary>The time of its last observation, in epoch milliseconds.</summary>
    [JsonPropertyName("t")]
    public long? At { get; set; }

    /// <summary>Its last longitude.</summary>
    [JsonPropertyName("x")]
    public double? Lon { get; set; }

    /// <summary>Its last latitude.</summary>
    [JsonPropertyName("y")]
    public double? Lat { get; set; }

    /// <summary>What its last observation from a feed said, so that a feed read again does not send it again.</summary>
    [JsonPropertyName("h")]
    public string? Said { get; set; }

    /// <summary>Its alerts, by name.</summary>
    [JsonPropertyName("a")]
    public Dictionary<string, StreamLatch> Alerts { get; set; } = [];

    /// <summary>The track as it is kept.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, StreamRules.Options);

    /// <summary>A kept track; a new one when it cannot be read.</summary>
    public static StreamTrack Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StreamTrack>(json, StreamRules.Options) ?? new StreamTrack();
        }
        catch (JsonException)
        {
            return new StreamTrack();
        }
    }
}

/// <summary>A polygon a point is in.</summary>
/// <param name="Id">Its identity in its layer.</param>
/// <param name="Values">Its values, by the layer's field names.</param>
internal sealed record StreamPlace(string Id, IReadOnlyDictionary<string, object?> Values)
{
    /// <summary>What a field says of it, or its identity when the field says nothing.</summary>
    public string Named(string? field) =>
        field is not null && Values.TryGetValue(field, out object? value) && StreamExpression.Text(value) is { Length: > 0 } name ? name : Id;
}

/// <summary>The polygons a stream's rules look in, already read.</summary>
internal interface IStreamPlaces
{
    /// <summary>The polygons of a layer that a geometry is in; null when the layer could not be read.</summary>
    IReadOnlyList<StreamPlace>? At(StreamLatest layer, Geometry geometry);

    /// <summary>A polygon by its identity, or null.</summary>
    StreamPlace? Of(StreamLatest layer, string id);
}

/// <summary>An observation on its way through the rules.</summary>
/// <param name="Feature">The observation.</param>
/// <param name="Lon">Its longitude, for a point.</param>
/// <param name="Lat">Its latitude, for a point.</param>
internal sealed record StreamArrival(StreamFeature Feature, double? Lon, double? Lat);

/// <summary>An alert that was raised.</summary>
/// <param name="Rule">Its rule.</param>
/// <param name="Track">The track it is about.</param>
/// <param name="Area">The area's name, or null.</param>
/// <param name="At">The observation's time, or null for a silent track.</param>
/// <param name="Arrival">The observation, or null for a silent track.</param>
internal sealed record StreamRaised(StreamAlertRule Rule, string Track, string? Area, long? At, StreamArrival? Arrival);

/// <summary>What came of a batch.</summary>
/// <param name="Kept">The observations that go on, with what was computed.</param>
/// <param name="Raised">The alerts.</param>
/// <param name="Changed">The tracks whose state changed.</param>
/// <param name="Dropped">How many the condition left out.</param>
/// <param name="Repeated">How many a feed had already sent.</param>
internal sealed record StreamOutcome(IReadOnlyList<StreamFeature> Kept, IReadOnlyList<StreamRaised> Raised, IReadOnlySet<string> Changed, int Dropped, int Repeated);

/// <summary>
/// The rules applied to a batch, in memory and without a clock, a store or a layer of its own — ADR-381 §5.4, §5.5.
/// </summary>
/// <remarks>
/// <para>
/// <b>In this order</b>: speed and heading, places, computed fields, the condition, alerts. The condition is asked last of what is
/// computed so that it may use it; an observation it leaves out is as if it had not come, and the track is where it was.
/// </para>
/// <para>
/// <b>An observation older than its track's last one</b> goes on, because a map may want it, and changes nothing: no speed, no
/// alert. One from more than five minutes ahead of this server's clock is taken as of now, or a wrong clock in one device would
/// make every later observation of it late.
/// </para>
/// </remarks>
internal static class StreamEngine
{
    /// <summary>How far ahead of this server a device's clock is believed.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromMinutes(5);

    /// <summary>Under this many metres a track has not moved, and has no heading.</summary>
    private const double Still = 1;

    /// <summary>The track an observation is of.</summary>
    public static string TrackOf(StreamFeature feature, StreamDefinition definition) =>
        StreamExpression.Text(StreamWhere.Value(feature, definition.TrackIdField)) ?? string.Empty;

    /// <summary>Applies the rules.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="definition">The stream.</param>
    /// <param name="arrivals">What came, in order.</param>
    /// <param name="places">The polygon layers the rules look in.</param>
    /// <param name="tracks">The tracks as they were, by name; changed in place, and a new one added.</param>
    /// <param name="now">The time.</param>
    /// <param name="fed">Whether a feed sent it, which sends the same again each time it is read.</param>
    /// <returns>What came of it.</returns>
    public static StreamOutcome Run(
        StreamRules rules, StreamDefinition definition, IReadOnlyList<StreamArrival> arrivals,
        IStreamPlaces places, IDictionary<string, StreamTrack> tracks, DateTimeOffset now, bool fed)
    {
        List<string> unread = [];
        AttributePredicate? keep = StreamWhere.Parse(definition, rules.Keep, unread);
        List<(StreamField Field, ScalarExpression Expression)> calculations = [];

        foreach (StreamCalculation c in rules.Calculate ?? [])
        {
            if (definition.Field(c.Field) is { } field && StreamExpression.Read(c.Expression, definition, out ScalarExpression? read) is null)
            {
                calculations.Add((field, read!));
            }
        }

        List<(StreamAlertRule Rule, AttributePredicate? Where)> alerts =
            [.. (rules.Alerts ?? []).Where(a => a.When != "silent").Select(a => (a, StreamWhere.Parse(definition, a.Where, unread)))];

        if (unread.Count > 0)
        {
            // Checked when they were saved; a stream whose fields were changed under its rules is stopped rather than let everything by.
            throw new InvalidOperationException(unread[0]);
        }

        List<StreamFeature> kept = [];
        List<StreamRaised> raised = [];
        HashSet<string> changed = new(StringComparer.Ordinal);
        int dropped = 0, repeated = 0;
        long latest = (now + Ahead).ToUnixTimeMilliseconds();

        foreach (StreamArrival arrival in arrivals)
        {
            string name = TrackOf(arrival.Feature, definition);
            StreamTrack track = tracks.TryGetValue(name, out StreamTrack? held) ? held : new StreamTrack();
            long? said = definition.StartTimeField is { } timeField && StreamWhere.Value(arrival.Feature, timeField) is long given ? given : null;
            long at = said is { } own && own <= latest ? own : now.ToUnixTimeMilliseconds();
            string? hash = null;
            bool again = false;

            if (fed)
            {
                hash = HashOf(arrival.Feature);

                if (said is not null ? hash == track.Said || (track.At is { } seen && at <= seen) : hash == track.Said)
                {
                    repeated++;

                    if (said is not null)
                    {
                        continue;
                    }

                    // Without a time of its own the same answer is news of a kind: the track is still there. It is not sent
                    // again, and what is asked of its standing still, or of how long it has been somewhere, is.
                    again = true;
                }
            }

            bool late = track.At is { } last && at < last;
            StreamFeature feature = Computed(rules, definition, arrival, late ? null : track, at, places, calculations);

            if (keep is not null && !StreamWhere.Holds(keep, feature))
            {
                dropped += again ? 0 : 1;
                continue;
            }

            if (!again)
            {
                kept.Add(feature);
            }

            if (late || !rules.Remembers)
            {
                continue;
            }

            foreach ((StreamAlertRule rule, AttributePredicate? where) in alerts)
            {
                Judge(rule, where is null || StreamWhere.Holds(where, feature), arrival with { Feature = feature }, name, track, at, places, raised);
            }

            // A silent track that is heard again may fall silent again.
            foreach (StreamAlertRule silent in (rules.Alerts ?? []).Where(a => a.When == "silent"))
            {
                if (track.Alerts.TryGetValue(silent.Name, out StreamLatch? latch))
                {
                    latch.On = false;
                }
            }

            track.At = at;
            track.Lon = arrival.Lon ?? track.Lon;
            track.Lat = arrival.Lat ?? track.Lat;
            track.Said = hash ?? track.Said;
            tracks[name] = track;
            changed.Add(name);
        }

        return new StreamOutcome(kept, raised, changed, dropped, repeated);
    }

    private static StreamFeature Computed(
        StreamRules rules, StreamDefinition definition, StreamArrival arrival, StreamTrack? track, long at,
        IStreamPlaces places, List<(StreamField Field, ScalarExpression Expression)> calculations)
    {
        if (rules.Motion is null && rules.Tags is not { Count: > 0 } && calculations.Count == 0)
        {
            return arrival.Feature;
        }

        Dictionary<string, object?> values = new(StringComparer.Ordinal);

        foreach ((string key, object? value) in arrival.Feature.Attributes)
        {
            values[key] = value;
        }

        void Put(string field, object? value)
        {
            if (definition.Field(field) is { } target)
            {
                values[target.Name] = StreamExpression.AsField(value, target);
            }
        }

        if (rules.Motion is { } motion && arrival is { Lon: { } lon, Lat: { } lat })
        {
            double? metres = track is { Lon: { } fromLon, Lat: { } fromLat } ? RoadNetwork.Haversine(fromLon, fromLat, lon, lat) : null;
            double? seconds = track?.At is { } from ? (at - from) / 1000.0 : null;

            // What a device already sent for itself is better than the line between two positions, and stays.
            if (motion.Speed is { } speed && Missing(speed))
            {
                Put(speed, metres is { } run && seconds is > 0 ? Math.Round(run / seconds.Value * StreamRules.PerMetreSecond[motion.Unit ?? "kmh"], 2) : null);
            }

            if (motion.Heading is { } heading && Missing(heading))
            {
                Put(heading, metres is >= Still ? Math.Round(Bearing(track!.Lon!.Value, track.Lat!.Value, lon, lat), 1) : null);
            }

            if (motion.Distance is { } distance)
            {
                Put(distance, metres is { } moved ? Math.Round(moved, 1) : null);
            }
        }

        foreach (StreamTag tag in rules.Tags ?? [])
        {
            IReadOnlyList<StreamPlace> found = places.At(tag.Layer, arrival.Feature.Geometry) ?? [];
            object? one = found.Count == 1 ? found[0].Values.GetValueOrDefault(tag.From)
                : found.Count == 0 ? null : string.Join(", ", found.Select(p => StreamExpression.Text(p.Values.GetValueOrDefault(tag.From))).Where(t => t is not null).Distinct());
            Put(tag.Field, one);
        }

        StreamFeature feature = arrival.Feature with { Attributes = values };

        foreach ((StreamField field, ScalarExpression expression) in calculations)
        {
            values[field.Name] = StreamExpression.AsField(StreamExpression.Value(expression, feature), field);
        }

        return feature;

        bool Missing(string field) => definition.Field(field) is not { } target || values.GetValueOrDefault(target.Name) is null;
    }

    private static void Judge(
        StreamAlertRule rule, bool holds, StreamArrival arrival, string name, StreamTrack track, long at,
        IStreamPlaces places, List<StreamRaised> raised)
    {
        StreamLatch latch = track.Alerts.TryGetValue(rule.Name, out StreamLatch? held) ? held : new StreamLatch();
        track.Alerts[rule.Name] = latch;
        IReadOnlyList<StreamPlace>? within = null;

        if (rule.Areal && (within = places.At(rule.Area!, arrival.Feature.Geometry)) is null)
        {
            // The layer cannot be read: nothing is known, so nothing is said and nothing forgotten.
            return;
        }

        bool Quiet() => rule.QuietMinutes > 0 && latch.Said is { } last && at - last < rule.QuietMinutes * 60_000;

        void Raise(string? area)
        {
            raised.Add(new StreamRaised(rule, name, area, at, arrival));
            latch.Said = at;
        }

        if (rule.When is "enter" or "leave")
        {
            List<string> now = [.. within!.Select(p => p.Id)];

            // The first observation of a track is where it is, not somewhere it went.
            if (latch.In is { } before && holds && !Quiet())
            {
                if (rule.When == "enter")
                {
                    foreach (StreamPlace place in within!.Where(p => !before.Contains(p.Id)))
                    {
                        Raise(place.Named(rule.AreaName));
                    }
                }
                else
                {
                    foreach (string left in before.Except(now))
                    {
                        Raise(places.Of(rule.Area!, left)?.Named(rule.AreaName) ?? left);
                    }
                }
            }

            latch.In = now;
            return;
        }

        string? where = null;

        switch (rule.When)
        {
            case "inside":
                holds &= within!.Count > 0;
                where = holds ? string.Join(", ", within!.Select(p => p.Named(rule.AreaName))) : null;
                break;
            case "outside":
                holds &= within!.Count == 0;
                break;
            case "idle":
                if (arrival is not { Lon: { } lon, Lat: { } lat })
                {
                    return;
                }

                if (latch is not { Lon: { } restLon, Lat: { } restLat } || RoadNetwork.Haversine(restLon, restLat, lon, lat) > rule.Metres)
                {
                    (latch.Lon, latch.Lat, latch.Since, latch.On) = (lon, lat, at, false);
                }

                break;
        }

        if (!holds)
        {
            latch.On = false;
            latch.Since = rule.When == "idle" ? latch.Since : null;
            return;
        }

        latch.Since ??= at;

        if (!latch.On && at - latch.Since >= rule.Minutes * 60_000 && !Quiet())
        {
            latch.On = true;
            Raise(where);
        }
    }

    private static double Bearing(double fromLon, double fromLat, double toLon, double toLat)
    {
        double a = fromLat * Math.PI / 180, b = toLat * Math.PI / 180, turn = (toLon - fromLon) * Math.PI / 180;
        double degrees = Math.Atan2(Math.Sin(turn) * Math.Cos(b), (Math.Cos(a) * Math.Sin(b)) - (Math.Sin(a) * Math.Cos(b) * Math.Cos(turn))) * 180 / Math.PI;
        return (degrees + 360) % 360;
    }

    private static string HashOf(StreamFeature feature)
    {
        StringBuilder said = new();
        Envelope box = feature.Geometry.Envelope;
        said.Append(CultureInfo.InvariantCulture, $"{box.MinX:R},{box.MinY:R},{box.MaxX:R},{box.MaxY:R}");

        foreach ((string key, object? value) in feature.Attributes)
        {
            said.Append('\u001f').Append(key).Append('=').Append(StreamExpression.Text(value));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(said.ToString())).AsSpan(0, 12));
    }
}
