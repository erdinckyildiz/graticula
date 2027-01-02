using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Graticula.Host.Notifications;
using Graticula.Host.Quality;
using Graticula.Host.Runs;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Reports;

/// <summary>A number of a layer.</summary>
/// <param name="Statistic"><c>count</c>, <c>sum</c>, <c>avg</c>, <c>min</c> or <c>max</c>.</param>
/// <param name="Field">What it is of; null for a count.</param>
/// <param name="Label">What it is called, or null for the page's own words.</param>
internal sealed record ReportStatistic(string Statistic, string? Field, string? Label);

/// <summary>One part of a report — ADR-404 §5.2. Which of the settings it has is its kind's matter.</summary>
internal sealed record ReportPart
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public string? Title { get; init; }
    public string? Text { get; init; }
    public QualityLayer? Layer { get; init; }
    public string? Where { get; init; }

    /// <summary><c>day</c>, <c>week</c>, <c>month</c> or <c>year</c> before the report is made; null for all there is.</summary>
    public string? During { get; init; }
    public string? DateField { get; init; }
    public IReadOnlyList<ReportStatistic> Numbers { get; init; } = [];

    /// <summary><c>bar</c>, <c>column</c>, <c>line</c> or <c>pie</c>.</summary>
    public string Chart { get; init; } = "bar";
    public string? By { get; init; }

    /// <summary>What a date is cut into: <c>day</c>, <c>week</c>, <c>month</c> or <c>year</c>.</summary>
    public string? Period { get; init; }
    public IReadOnlyList<string> Fields { get; init; } = [];
    public string? Order { get; init; }
    public bool Descending { get; init; }
    public int Most { get; init; }

    /// <summary>The web map, or the data quality check.</summary>
    public string? Item { get; init; }

    /// <summary>How high a map is: <c>low</c>, <c>middle</c> or <c>high</c>.</summary>
    public string Height { get; init; } = "middle";

    /// <summary>Whether what the map's symbols stand for is written under it.</summary>
    public bool Legend { get; init; } = true;
}

/// <summary>A report: its parts, its paper, when it is made, and whom it is sent to — ADR-404 §5.1.</summary>
internal sealed record ReportDefinition(
    string? Under, string Paper, bool Landscape, TimeZoneInfo Zone, IReadOnlyList<ReportPart> Parts, RunSchedule? Schedule, IReadOnlyList<string> Members, IReadOnlyList<Guid> Groups,
    IReadOnlyList<string> Addresses, string? Message, bool OnlyWithData)
{
    public const int MostParts = 40, MostMembers = 200, MostGroups = 20, MostAddresses = 50, MostFields = 15, MostRows = 500, MostBars = 60;

    /// <summary>The kinds of part, and what each needs.</summary>
    private static readonly Dictionary<string, string[]> Kinds = new(StringComparer.Ordinal)
    {
        ["text"] = ["text"], ["numbers"] = ["layer", "numbers"], ["chart"] = ["layer", "by", "numbers"], ["table"] = ["layer", "fields"], ["map"] = ["item"], ["quality"] = ["item"], ["break"] = [],
    };

    private static readonly string[] Spans = ["day", "week", "month", "year"];

    /// <summary>A report as it is written, or why it is not one.</summary>
    public static (ReportDefinition? Report, string? Why) Read(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                return (null, "A report is a JSON object.");
            }

            JsonArray parts = root["parts"] as JsonArray ?? [];

            if (parts.Count > MostParts)
            {
                return (null, $"A report has at most {MostParts} parts.");
            }

            List<ReportPart> read = [];

            foreach (JsonNode? node in parts)
            {
                (ReportPart? part, string? why) = Part(node as JsonObject);

                if (part is null)
                {
                    return (null, why);
                }

                if (read.Any(p => p.Id == part.Id))
                {
                    return (null, $"Two parts have the id '{part.Id}'.");
                }

                read.Add(part);
            }

            RunSchedule? schedule = null;

            if (root["schedule"] is JsonObject when)
            {
                (schedule, string? why) = RunSchedule.Read(when, "report");

                if (schedule is null)
                {
                    return (null, why);
                }
            }

            JsonObject paper = root["page"] as JsonObject ?? [], to = root["to"] as JsonObject ?? [];
            string size = Said(paper, "size") ?? "a4";

            if (size is not ("a4" or "a3" or "letter"))
            {
                return (null, "A page is a4, a3 or letter.");
            }

            string[] addresses = Many(to, "addresses");

            if (addresses.FirstOrDefault(a => !MailSettings.IsAddress(a)) is { } wrong)
            {
                return (null, $"'{wrong}' is not an e-mail address.");
            }

            string[] members = Many(to, "members"), groups = Many(to, "groups");

            if (members.Length > MostMembers || groups.Length > MostGroups || addresses.Length > MostAddresses)
            {
                return (null, $"A report is sent to at most {MostMembers} members, {MostGroups} groups and {MostAddresses} other addresses.");
            }

            TimeZoneInfo? zone = schedule?.Zone;

            if (Said(root, "zone") is { } named && !TimeZoneInfo.TryFindSystemTimeZoneById(named, out zone))
            {
                return (null, $"There is no time zone '{named}'.");
            }

            return (new ReportDefinition(Short(Said(root, "under"), 500), size, Said(paper, "orientation") == "landscape", zone ?? TimeZoneInfo.Utc, read, schedule, members,
                [.. groups.Select(g => Guid.TryParse(g, out Guid id) ? id : Guid.Empty).Where(g => g != Guid.Empty)], addresses, Short(Said(to, "message"), 2000), Said(root, "onlyWithData") == "true"), null);
        }
        catch (JsonException)
        {
            return (null, "A report is JSON.");
        }
        catch (InvalidOperationException)
        {
            return (null, "Something in the report is not of the kind it should be.");
        }
    }

    private static string? Said(JsonObject of, string name) => of[name] is JsonValue value && value.ToString().Trim() is { Length: > 0 } text ? text : null;

    private static string? Short(string? text, int most) => text is { } t && t.Length > most ? t[..most] : text;

    private static string[] Many(JsonObject of, string name) =>
        of[name] is JsonArray list ? [.. list.Select(v => v?.ToString().Trim() ?? string.Empty).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)] : [];

    private static int Count(JsonObject of, string name, int otherwise, int most) =>
        int.TryParse(Said(of, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, most) : otherwise;

    private static (ReportPart? Part, string? Why) Part(JsonObject? of)
    {
        if (of is null || Said(of, "id") is not { Length: <= 60 } id)
        {
            return (null, "A part has an id of at most 60 characters.");
        }

        string kind = Said(of, "kind") ?? string.Empty, name = Short(Said(of, "title"), 200) ?? id;

        if (!Kinds.TryGetValue(kind, out string[]? needs))
        {
            return (null, $"'{name}' is of a kind that is not known: '{kind}'.");
        }

        List<ReportStatistic> numbers = [];

        foreach (JsonObject number in (of["numbers"] as JsonArray ?? []).OfType<JsonObject>().Take(12))
        {
            string statistic = Said(number, "statistic") ?? "count";

            if (statistic is not ("count" or "sum" or "avg" or "min" or "max"))
            {
                return (null, $"A number of '{name}' is a count, sum, avg, min or max.");
            }

            if (statistic != "count" && Said(number, "field") is null)
            {
                return (null, $"A number of '{name}' names no field.");
            }

            numbers.Add(new ReportStatistic(statistic, statistic == "count" ? null : Said(number, "field"), Short(Said(number, "label"), 200)));
        }

        QualityLayer? layer = of["layer"] is JsonObject at && Said(at, "service") is { } service
            ? new QualityLayer(service.Trim('/'), int.TryParse(Said(at, "layer"), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : 0) : null;
        string? during = Said(of, "during"), period = Said(of, "period");
        string chart = Said(of, "chart") ?? "bar", height = Said(of, "height") ?? "middle";

        if ((during is not null && !Spans.Contains(during)) || (period is not null && !Spans.Contains(period)))
        {
            return (null, $"The time '{name}' is about is a day, week, month or year.");
        }

        if (chart is not ("bar" or "column" or "line" or "pie"))
        {
            return (null, $"The chart '{name}' is a bar, column, line or pie.");
        }

        ReportPart part = new()
        {
            Id = id,
            Kind = kind,
            Title = Short(Said(of, "title"), 200),
            Text = Short(Said(of, "text"), 20_000),
            Layer = layer,
            Where = Said(of, "where"),
            During = during,
            DateField = Said(of, "dateField"),
            Numbers = numbers,
            Chart = chart,
            By = Said(of, "by"),
            Period = period,
            Fields = [.. Many(of, "fields").Take(MostFields)],
            Order = Said(of, "order"),
            Descending = Said(of, "descending") == "true",
            Most = kind == "chart" ? Count(of, "most", 10, MostBars) : Count(of, "most", 25, MostRows),
            Item = Said(of, "item"),
            Height = height is "low" or "high" ? height : "middle",
            Legend = of["noLegend"]?.ToString() is not "true",
        };

        string? missing = needs.FirstOrDefault(need => need switch
        {
            "text" => part.Text is null,
            "layer" => part.Layer is null,
            "numbers" => part.Numbers.Count == 0,
            "by" => part.By is null,
            "fields" => part.Fields.Count == 0,
            _ => !WebMaps.IsId(part.Item ?? string.Empty),
        });

        return missing is not null ? (null, $"'{name}' needs '{missing}'.")
            : part.During is not null && part.DateField is null ? (null, $"'{name}' needs 'dateField'.")
            : (part, null);
    }
}
