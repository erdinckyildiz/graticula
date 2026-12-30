using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Graticula.Features;

namespace Graticula.Host.Streams;

/// <summary>An address a stream reads its observations from — ADR-381 §5.2.</summary>
/// <param name="Url">An <c>http(s)://</c> address read every so often, or a <c>ws(s)://</c> one listened to.</param>
/// <param name="EverySeconds">How often an address is read; 10 seconds to a day.</param>
/// <param name="Format"><c>auto</c>, <c>json</c>, <c>geojson</c>, <c>features</c> (Esri JSON), <c>csv</c> or <c>rss</c>.</param>
/// <param name="Path">Where the list is in a JSON answer, as names with dots; empty for the first list found.</param>
/// <param name="XField">The value that holds the longitude or x, where the answer has no geometry.</param>
/// <param name="YField">The value that holds the latitude or y.</param>
/// <param name="Wkid">The reference of x and y; WGS 84 when not given.</param>
/// <param name="Map">For a stream field, the name its value has in the answer; a field left out is looked for by its own name.</param>
/// <param name="HeaderName">A header sent with each request, whose value is a secret.</param>
/// <param name="Message">What is sent to a socket once it is open, as some want before they send anything.</param>
/// <remarks><c>{secret}</c> in the address or the message is replaced with the feed's secret when it is sent, and is what is shown.</remarks>
internal sealed record StreamFeed(
    string Url, int EverySeconds = 60, string? Format = null, string? Path = null, string? XField = null, string? YField = null, int? Wkid = null,
    IReadOnlyDictionary<string, string>? Map = null, string? HeaderName = null, string? Message = null)
{
    /// <summary>Whether the address is a socket to listen to and not a page to read.</summary>
    [JsonIgnore]
    public bool IsSocket => Url.StartsWith("ws", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the secret goes in the address or the message.</summary>
    public const string SecretMark = "{secret}";
}

/// <summary>The fields an observation's speed, heading and distance since its track's last one are written to — ADR-381 §5.4.</summary>
/// <param name="Speed">The field for the speed, or null.</param>
/// <param name="Unit"><c>kmh</c>, <c>mph</c>, <c>ms</c> or <c>knots</c>.</param>
/// <param name="Heading">The field for the heading, degrees clockwise from north, or null.</param>
/// <param name="Distance">The field for the distance in metres, or null.</param>
internal sealed record StreamMotion(string? Speed = null, string? Unit = null, string? Heading = null, string? Distance = null);

/// <summary>A polygon layer whose value is written to the observations inside it — ADR-381 §5.4.</summary>
/// <param name="Layer">The layer.</param>
/// <param name="From">The layer's field to take.</param>
/// <param name="Field">The stream's field to write it to.</param>
internal sealed record StreamTag(StreamLatest Layer, string From, string Field);

/// <summary>A field computed from the others — ADR-381 §5.4.</summary>
/// <param name="Field">The field.</param>
/// <param name="Expression">The expression.</param>
internal sealed record StreamCalculation(string Field, string Expression);

/// <summary>Something to be told of — ADR-381 §5.5.</summary>
/// <param name="Name">What the alert is called; one stream has one of each name.</param>
/// <param name="When"><c>match</c>, <c>enter</c>, <c>leave</c>, <c>inside</c>, <c>outside</c>, <c>idle</c> or <c>silent</c>.</param>
/// <param name="Where">A condition the observation must meet too; for <c>match</c>, the condition.</param>
/// <param name="Area">The polygon layer, for the four that are about one.</param>
/// <param name="AreaName">The polygon's field that names it in the alert.</param>
/// <param name="Minutes">How long it must have been so.</param>
/// <param name="Metres">For <c>idle</c>, how far a track may move and still count as standing.</param>
/// <param name="QuietMinutes">How long after one alert of a track the same is not said of it again.</param>
/// <param name="Webhook">An address the alert is POSTed to, or null.</param>
/// <param name="Layer">A hosted layer the alert is written to as a row, or null.</param>
internal sealed record StreamAlertRule(
    string Name, string When, string? Where = null, StreamLatest? Area = null, string? AreaName = null, double Minutes = 0, double Metres = 0,
    double QuietMinutes = 0, string? Webhook = null, StreamLatest? Layer = null)
{
    /// <summary>The kinds, in the order Studio offers them.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["match", "enter", "leave", "inside", "outside", "idle", "silent"];

    /// <summary>Whether the kind is about an area.</summary>
    [JsonIgnore]
    public bool Areal => When is "enter" or "leave" or "inside" or "outside";
}

/// <summary>A hosted layer every observation is written to as a row of its own — ADR-381 §5.6.</summary>
/// <param name="Layer">The layer.</param>
/// <param name="Days">How long a row is kept, by the stream's time field; null for as long as the layer is.</param>
internal sealed record StreamHistory(StreamLatest Layer, int? Days = null);

/// <summary>Why rules cannot be saved, and where in them — ADR-381 §5.1: the form marks the place and goes to it.</summary>
/// <param name="Message">Why.</param>
/// <param name="Part">Which of the rules: <c>feed</c>, <c>motion</c>, <c>tags</c>, <c>calculate</c>, <c>keep</c>, <c>alerts</c> or <c>history</c>.</param>
/// <param name="Row">Which of several, from 0.</param>
/// <param name="Field">The field of the form, or null for the part as a whole.</param>
internal sealed record StreamFault(string Message, string? Part = null, int? Row = null, string? Field = null);

/// <summary>What a stream does with what it receives — ADR-381 §5.1. Its owner's, and never in the stream's document.</summary>
/// <param name="Feed">Where observations are read from, or null.</param>
/// <param name="Keep">The condition an observation must meet to go on, or null.</param>
/// <param name="Motion">Speed, heading and distance, or null.</param>
/// <param name="Tags">Values taken from polygons.</param>
/// <param name="Calculate">Computed fields, in order.</param>
/// <param name="Alerts">The alerts.</param>
/// <param name="History">Where every observation is kept, or null.</param>
internal sealed record StreamRules(
    StreamFeed? Feed = null, string? Keep = null, StreamMotion? Motion = null, IReadOnlyList<StreamTag>? Tags = null,
    IReadOnlyList<StreamCalculation>? Calculate = null, IReadOnlyList<StreamAlertRule>? Alerts = null, StreamHistory? History = null)
{
    /// <summary>The most alerts, tags or computed fields a stream may have, each.</summary>
    public const int MaximumEach = 20;

    /// <summary>A day, the longest an address may go unread.</summary>
    public const int LongestSeconds = 86_400;

    /// <summary>The shortest time between two reads of an address.</summary>
    public const int ShortestSeconds = 10;

    /// <summary>A year in minutes, the longest an alert waits.</summary>
    private const double LongestMinutes = 525_600;

    private static readonly string[] Formats = ["auto", "json", "geojson", "features", "csv", "rss"];

    /// <summary>The metres in a second each unit is.</summary>
    public static readonly IReadOnlyDictionary<string, double> PerMetreSecond =
        new Dictionary<string, double>(StringComparer.Ordinal) { ["kmh"] = 3.6, ["mph"] = 2.2369362920544, ["ms"] = 1, ["knots"] = 1.9438444924406 };

    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Whether there is nothing in them.</summary>
    [JsonIgnore]
    public bool Empty => Feed is null && Keep is null && Motion is null && Tags is not { Count: > 0 } && Calculate is not { Count: > 0 }
        && Alerts is not { Count: > 0 } && History is null;

    /// <summary>Whether an observation is compared with its track's earlier ones, for which the tracks are kept.</summary>
    [JsonIgnore]
    public bool Remembers => Feed is not null || Motion is not null || Alerts is { Count: > 0 };

    /// <summary>The rules as they are kept.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Reads kept rules; null when they are not.</summary>
    public static StreamRules? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StreamRules>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The rules tidied and the stream with the fields they write to, or why they cannot be. What an address or a layer has to say
    /// to them is asked afterwards (<see cref="StreamRulesEndpoints"/>).
    /// </summary>
    /// <param name="sent">The rules as sent.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="rules">The rules, tidied.</param>
    /// <param name="with">The stream, with each field a rule writes to and it did not have.</param>
    /// <returns>The refusal, or null.</returns>
    public static StreamFault? Tidy(StreamRules sent, StreamDefinition stream, out StreamRules rules, out StreamDefinition with)
    {
        rules = sent with
        {
            Keep = Blank(sent.Keep),
            Motion = sent.Motion is { } m && (Blank(m.Speed) ?? Blank(m.Heading) ?? Blank(m.Distance)) is not null
                ? new StreamMotion(Blank(m.Speed), Blank(m.Unit) ?? "kmh", Blank(m.Heading), Blank(m.Distance)) : null,
            Tags = [.. (sent.Tags ?? []).Where(t => t is not null).Select(t => t with { From = t.From?.Trim() ?? "", Field = t.Field?.Trim() ?? "" })],
            Calculate = [.. (sent.Calculate ?? []).Where(c => c is not null).Select(c => new StreamCalculation(c.Field?.Trim() ?? "", c.Expression?.Trim() ?? ""))],
            Alerts = [.. (sent.Alerts ?? []).Where(a => a is not null).Select(a => a with
            {
                Name = a.Name?.Trim() ?? "", When = a.When?.Trim() ?? "", Where = Blank(a.Where), AreaName = Blank(a.AreaName), Webhook = Blank(a.Webhook),
                Area = a.Area?.Service is { Length: > 0 } ? a.Area : null, Layer = a.Layer?.Service is { Length: > 0 } ? a.Layer : null,
            })],
            History = sent.History?.Layer?.Service is { Length: > 0 } ? sent.History : null,
            Feed = string.IsNullOrWhiteSpace(sent.Feed?.Url) ? null : sent.Feed with
            {
                Url = sent.Feed.Url.Trim(), Format = Blank(sent.Feed.Format) ?? "auto", Path = Blank(sent.Feed.Path), XField = Blank(sent.Feed.XField), YField = Blank(sent.Feed.YField),
                HeaderName = Blank(sent.Feed.HeaderName), Message = Blank(sent.Feed.Message),
                Map = (sent.Feed.Map ?? new Dictionary<string, string>()).Where(p => !string.IsNullOrWhiteSpace(p.Value)).ToDictionary(p => p.Key, p => p.Value.Trim(), StringComparer.OrdinalIgnoreCase),
            },
        };
        with = stream;
        List<StreamField> fields = [.. stream.Fields];

        // A field a rule writes to is made when the stream has not got it.
        string? Writes(string name, string type, bool number)
        {
            StreamField? held = fields.Find(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

            if (held is null)
            {
                fields.Add(new StreamField(name, type, name, Nullable: true));
                return null;
            }

            return string.Equals(held.Name, stream.TrackIdField, StringComparison.OrdinalIgnoreCase)
                ? $"'{held.Name}' names the track, so no rule writes to it."
                : string.Equals(held.Name, stream.StartTimeField, StringComparison.OrdinalIgnoreCase)
                    ? $"'{held.Name}' holds the observation's time, so no rule writes to it."
                    : number && held.Type is not ("esriFieldTypeDouble" or "esriFieldTypeSingle" or "esriFieldTypeInteger")
                        ? $"'{held.Name}' does not hold numbers." : null;
        }

        if (rules.Feed is { } feed && Refused(feed, stream) is { } feedRefused)
        {
            return feedRefused;
        }

        StreamFault At(string message, string part, int? row = null, string? field = null) => new(message, part, row, field);

        bool points = stream.GeometryType == "esriGeometryPoint";

        if (rules.Motion is { } motion)
        {
            if (!points)
            {
                return At("Speed, heading and distance are computed for a stream of points.", "motion");
            }

            if (!PerMetreSecond.ContainsKey(motion.Unit!))
            {
                return At($"'{motion.Unit}' is not a unit of speed; use kmh, mph, ms or knots.", "motion", null, "unit");
            }

            (string Name, string Input)[] used = [.. new[] { (motion.Speed, "speed"), (motion.Heading, "heading"), (motion.Distance, "distance") }.Where(u => u.Item1 is not null).Select(u => (u.Item1!, u.Item2))];

            if (used.Select(u => u.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != used.Length)
            {
                return At("Speed, heading and distance need a field each.", "motion", null, used[^1].Input);
            }

            foreach ((string name, string input) in used)
            {
                if (Writes(name, "esriFieldTypeDouble", number: true) is { } no)
                {
                    return At(no, "motion", null, input);
                }
            }
        }

        if (rules.Tags!.Count > MaximumEach || rules.Calculate!.Count > MaximumEach || rules.Alerts!.Count > MaximumEach)
        {
            return At($"A stream may have at most {MaximumEach} places, {MaximumEach} computed fields and {MaximumEach} alerts.",
                rules.Tags.Count > MaximumEach ? "tags" : rules.Calculate!.Count > MaximumEach ? "calculate" : "alerts");
        }

        foreach ((int row, StreamTag tag) in rules.Tags.Index())
        {
            if (!points)
            {
                return At("Places are looked up for a stream of points.", "tags", row);
            }

            if (tag.Layer?.Service is not { Length: > 0 } || tag.From.Length == 0 || tag.Field.Length == 0)
            {
                return At("A place needs a polygon layer, the field to take from it and the field to write to.", "tags", row,
                    tag.Layer?.Service is not { Length: > 0 } ? "service" : tag.From.Length == 0 ? "from" : "field");
            }

            if (Writes(tag.Field, "esriFieldTypeString", number: false) is { } no)
            {
                return At(no, "tags", row, "field");
            }
        }

        with = stream with { Fields = [.. fields] };

        foreach ((int row, StreamCalculation calculation) in rules.Calculate.Index())
        {
            if (calculation.Field.Length == 0)
            {
                return At("A computed field needs a name.", "calculate", row, "field");
            }

            if (StreamExpression.Read(calculation.Expression, with, out ScalarExpression? expression) is { } unread)
            {
                return At($"The expression for '{calculation.Field}': {unread}", "calculate", row, "expression");
            }

            if (Writes(calculation.Field, StreamExpression.FieldTypeOf(expression!), number: false) is { } no)
            {
                return At(no, "calculate", row, "field");
            }

            with = stream with { Fields = [.. fields] };
        }

        if (StreamDefinition.Validate(with) is { } invalid)
        {
            return At(invalid, "calculate");
        }

        List<string> errors = [];
        _ = StreamWhere.Parse(with, rules.Keep, errors);

        if (errors.Count > 0)
        {
            return At("Which observations to keep: " + StreamExpression.OfStream(errors[0], with), "keep", null, "keep");
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

        foreach ((int row, StreamAlertRule alert) in rules.Alerts.Index())
        {
            if (Refused(alert, with, points, names, out string field) is { } no)
            {
                return At(no, "alerts", row, field);
            }
        }

        return rules.History switch
        {
            { Days: < 1 or > 36_500 } => At("History is kept for 1 to 36,500 days.", "history", null, "days"),
            { Days: not null } when stream.StartTimeField is null => At("The stream has no time field, so its history has no age to be deleted by. Leave the days empty.", "history", null, "days"),
            _ => null,
        };
    }

    private static StreamFault? Refused(StreamFeed feed, StreamDefinition stream)
    {
        if (!feed.IsSocket && feed.EverySeconds is < ShortestSeconds or > LongestSeconds)
        {
            return new StreamFault($"An address is read every {ShortestSeconds} seconds to every 24 hours.", "feed", null, "every");
        }

        if (!Formats.Contains(feed.Format))
        {
            return new StreamFault($"'{feed.Format}' is not a format a feed is read in; use {string.Join(", ", Formats)}.", "feed", null, "format");
        }

        if (feed.XField is null != feed.YField is null)
        {
            return new StreamFault("Name both the x and the y value, or neither.", "feed", null, feed.XField is null ? "xField" : "yField");
        }

        if (feed.HeaderName is { } header && (header.Length > 100 || header.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            || header.ToUpperInvariant() is "HOST" or "CONTENT-LENGTH" or "TRANSFER-ENCODING" or "CONNECTION" or "UPGRADE" or "COOKIE"))
        {
            return new StreamFault($"'{header}' is not a header a feed may send.", "feed", null, "header");
        }

        if (feed.Message is { Length: > 4000 })
        {
            return new StreamFault("The message sent to a socket is at most 4,000 characters.", "feed", null, "message");
        }

        if (feed is { Message: not null, IsSocket: false })
        {
            return new StreamFault("Only a ws:// or wss:// address is sent a message.", "feed", null, "url");
        }

        return feed.Map!.Keys.FirstOrDefault(k => stream.Field(k) is null) is { } unknown
            ? new StreamFault($"The stream has no field '{unknown}'.", "feed") : null;
    }

    private static string? Refused(StreamAlertRule alert, StreamDefinition stream, bool points, HashSet<string> names, out string field)
    {
        field = "name";

        if (alert.Name.Length is 0 or > 100)
        {
            return "An alert needs a name of at most 100 characters.";
        }

        if (!names.Add(alert.Name))
        {
            return $"Two alerts are called '{alert.Name}'.";
        }

        string about = $"The alert '{alert.Name}'";

        field = "when";

        if (!StreamAlertRule.Kinds.Contains(alert.When))
        {
            return $"{about}: '{alert.When}' is not something an alert is raised for; use {string.Join(", ", StreamAlertRule.Kinds)}.";
        }

        field = "where";

        if (alert.When == "match" && alert.Where is null)
        {
            return $"{about} needs a condition.";
        }

        if (alert.When == "silent" && alert.Where is not null)
        {
            return $"{about} is raised when nothing is heard, so there is no observation for a condition.";
        }

        field = alert.Areal ? "service" : "when";

        if (alert.Areal && alert.Area is null)
        {
            return $"{about} needs a polygon layer.";
        }

        if ((alert.Areal || alert.When == "idle") && !points)
        {
            return $"{about} is about where a track is, which is known for a stream of points.";
        }

        field = !double.IsFinite(alert.QuietMinutes) || alert.QuietMinutes is < 0 or > LongestMinutes ? "quiet" : "minutes";

        if (!double.IsFinite(alert.Minutes) || alert.Minutes is < 0 or > LongestMinutes || !double.IsFinite(alert.QuietMinutes) || alert.QuietMinutes is < 0 or > LongestMinutes)
        {
            return $"{about}: minutes are from 0 to {LongestMinutes.ToString("N0", CultureInfo.InvariantCulture)}.";
        }

        if (alert.When is "silent" or "idle" && alert.Minutes <= 0)
        {
            field = "minutes";
            return $"{about} needs how many minutes.";
        }

        field = "metres";

        if (alert.When == "idle" && (!double.IsFinite(alert.Metres) || alert.Metres is <= 0 or > 1_000_000))
        {
            return $"{about} needs how many metres count as standing still.";
        }

        field = "where";
        List<string> errors = [];
        _ = StreamWhere.Parse(stream, alert.Where, errors);
        return errors.Count > 0 ? $"{about}: {StreamExpression.OfStream(errors[0], stream)}" : null;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
