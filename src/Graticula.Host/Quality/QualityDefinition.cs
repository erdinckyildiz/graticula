using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Graticula.Host.Quality;

/// <summary>A layer of this server, as a rule names it.</summary>
/// <param name="Service">Its service, with the folder.</param>
/// <param name="Layer">Its index.</param>
internal sealed record QualityLayer(string Service, int Layer)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Service}/{Layer.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>One thing that has to be true of a layer — ADR-403 §5.2. Which of the settings it has is its kind's matter.</summary>
internal sealed record QualityRule
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>What to do about it, for whoever corrects the data.</summary>
    public string? Help { get; init; }
    public required QualityLayer Layer { get; init; }
    public required string Kind { get; init; }

    /// <summary>1 low, 2 medium, 3 high, 4 critical: a task's priority.</summary>
    public required int Severity { get; init; }

    /// <summary>Which features it is about, or null for all.</summary>
    public string? Where { get; init; }
    public string? Field { get; init; }
    public IReadOnlyList<string> Fields { get; init; } = [];
    public string? Min { get; init; }
    public string? Max { get; init; }
    public IReadOnlyList<string> Values { get; init; } = [];
    public string? Pattern { get; init; }

    /// <summary><c>=</c>, <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> or <c>&gt;=</c>: what <see cref="Field"/> has to be to <see cref="Other"/>.</summary>
    public string? Compare { get; init; }
    public string? Other { get; init; }

    /// <summary>The layer it is compared with.</summary>
    public QualityLayer? Against { get; init; }
    public string? AgainstField { get; init; }
    public string? AgainstWhere { get; init; }

    /// <summary>In metres; for an overlap, the square metres or metres that are let pass.</summary>
    public double Distance { get; init; }

    /// <summary>The features that are wrong, as a <c>where</c> clause.</summary>
    public string? Expression { get; init; }

    /// <summary>Whether it is about where things are.</summary>
    public bool OfShape => QualityDefinition.Kinds[Kind].Shape;
}

/// <summary>When a check is run by itself.</summary>
/// <param name="Every"><c>day</c>, <c>week</c> or <c>month</c>.</param>
/// <param name="At">The time of day.</param>
/// <param name="On">The day of the week, Monday 1, or of the month up to 28.</param>
/// <param name="Zone">The time zone it is said in.</param>
internal sealed record QualitySchedule(string Every, TimeOnly At, int On, TimeZoneInfo Zone)
{
    /// <summary>The next time after a moment.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset after)
    {
        DateOnly day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, Zone).DateTime);

        for (int i = 0; i < 70; i++, day = day.AddDays(1))
        {
            bool fits = Every switch
            {
                "week" => ((int)day.DayOfWeek + 6) % 7 + 1 == On,
                "month" => day.Day == On,
                _ => true,
            };
            DateTime local = day.ToDateTime(At);

            // The hour that a change of clocks leaves out is the next one.
            while (Zone.IsInvalidTime(local))
            {
                local = local.AddMinutes(30);
            }

            DateTimeOffset at = new(local, Zone.GetUtcOffset(local));

            if (fits && at > after)
            {
                return at.ToUniversalTime();
            }
        }

        return after.AddDays(1);
    }
}

/// <summary>A check: its rules, the layer its findings are kept in, when it runs, and whom new findings are given to — ADR-403 §5.1.</summary>
internal sealed record QualityDefinition(
    IReadOnlyList<QualityRule> Rules, QualityLayer? Findings, string? Map, QualitySchedule? Schedule, string? Assign, int? DueDays)
{
    public const int MostRules = 200;

    /// <summary>What a kind of rule needs, and whether it is about shapes.</summary>
    internal sealed record Kindly(bool Shape, params string[] Needs);

    /// <summary>The kinds of rule.</summary>
    public static readonly IReadOnlyDictionary<string, Kindly> Kinds = new Dictionary<string, Kindly>(StringComparer.Ordinal)
    {
        ["required"] = new(false, "field"),
        ["range"] = new(false, "field"),
        ["list"] = new(false, "field"),
        ["pattern"] = new(false, "field", "pattern"),
        ["length"] = new(false, "field"),
        ["unique"] = new(false, "fields"),
        ["compare"] = new(false, "field", "compare", "other"),
        ["related"] = new(false, "field", "against", "againstField"),
        ["expression"] = new(false, "expression"),
        ["empty"] = new(true),
        ["valid"] = new(true),
        ["size"] = new(true),
        ["duplicate"] = new(true),
        ["overlap"] = new(true),
        ["loose"] = new(true),
        ["within"] = new(true, "against"),
        ["near"] = new(true, "against"),
        ["apart"] = new(true, "against"),
    };

    /// <summary>The patterns that have a name.</summary>
    public static readonly IReadOnlyDictionary<string, string> Patterns = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["email"] = @"[^@\s]+@[^@\s]+\.[^@\s]{2,}",
        ["phone"] = @"\+?[\d\s().\-/]{6,20}",
        ["url"] = @"https?://\S+",
        ["digits"] = @"\d+",
    };

    /// <summary>How long one value may be looked at with a pattern somebody wrote.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);

    /// <summary>A pattern as an expression that a whole value has to match.</summary>
    public static Regex Expression(string pattern) =>
        new($"^(?:{Patterns.GetValueOrDefault(pattern, pattern)})$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Patience);

    /// <summary>A check as it is written, or why it is not one.</summary>
    public static (QualityDefinition? Check, string? Why) Read(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                return (null, "A data quality check is a JSON object.");
            }

            JsonArray rules = root["rules"] as JsonArray ?? [];

            if (rules.Count > MostRules)
            {
                return (null, $"A check has at most {MostRules} rules.");
            }

            List<QualityRule> read = [];

            foreach (JsonNode? node in rules)
            {
                (QualityRule? rule, string? why) = Rule(node as JsonObject);

                if (rule is null)
                {
                    return (null, why);
                }

                if (read.Any(r => r.Id == rule.Id))
                {
                    return (null, $"Two rules have the id '{rule.Id}'.");
                }

                read.Add(rule);
            }

            QualitySchedule? schedule = null;

            if (root["schedule"] is JsonObject when)
            {
                (schedule, string? why) = When(when);

                if (schedule is null)
                {
                    return (null, why);
                }
            }

            return (new QualityDefinition(read, Layer(root["findings"]), Said(root, "map"), schedule, Said(root, "assign"),
                Number(root, "dueDays") is { } days ? (int)Math.Clamp(days, 0, 3650) : null), null);
        }
        catch (JsonException)
        {
            return (null, "A data quality check is JSON.");
        }
        catch (InvalidOperationException)
        {
            return (null, "Something in the check is not of the kind it should be.");
        }
    }

    private static string? Said(JsonObject of, string name) =>
        of[name] is JsonValue value && value.ToString().Trim() is { Length: > 0 } text ? text : null;

    private static double? Number(JsonObject of, string name) =>
        Said(of, name) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : null;

    private static QualityLayer? Layer(JsonNode? node) =>
        node is JsonObject layer && Said(layer, "service") is { } service
            ? new QualityLayer(service.Trim('/'), (int)Math.Clamp(Number(layer, "layer") ?? 0, 0, 1_000_000)) : null;

    private static (QualitySchedule? Schedule, string? Why) When(JsonObject when)
    {
        string every = Said(when, "every") ?? "day", zone = Said(when, "zone") ?? "UTC";
        int on = (int)(Number(when, "on") ?? 1);

        if (every is not ("day" or "week" or "month") || on < 1 || on > (every == "week" ? 7 : 28))
        {
            return (null, "A check runs every day, on a day of the week from 1 to 7, or on a day of the month from 1 to 28.");
        }

        return !TimeOnly.TryParseExact(Said(when, "at") ?? "02:00", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly at)
            ? (null, "The time a check runs at is written as 02:00.")
            : !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out TimeZoneInfo? known)
                ? (null, $"There is no time zone '{zone}'.")
                : (new QualitySchedule(every, at, on, known), null);
    }

    private static (QualityRule? Rule, string? Why) Rule(JsonObject? of)
    {
        if (of is null || Said(of, "id") is not { Length: <= 60 } id)
        {
            return (null, "A rule has an id of at most 60 characters.");
        }

        string name = Said(of, "name") is { } given ? given.Length > 200 ? given[..200] : given : id;
        string kind = Said(of, "kind") ?? string.Empty;

        if (!Kinds.TryGetValue(kind, out Kindly? known))
        {
            return (null, $"'{name}' is of a kind that is not known: '{kind}'.");
        }

        if (Layer(of["layer"]) is not { } layer)
        {
            return (null, $"'{name}' names no layer.");
        }

        string[] Many(string key) => of[key] is JsonArray list ? [.. list.Select(v => v?.ToString().Trim() ?? string.Empty).Where(v => v.Length > 0).Distinct()] : [];

        QualityRule rule = new()
        {
            Id = id,
            Name = name,
            Help = Said(of, "help") is { } help ? help.Length > 1000 ? help[..1000] : help : null,
            Layer = layer,
            Kind = kind,
            Severity = (int)Math.Clamp(Number(of, "severity") ?? 2, 1, 4),
            Where = Said(of, "where"),
            Field = Said(of, "field"),
            Fields = Many("fields"),
            Min = Said(of, "min"),
            Max = Said(of, "max"),
            Values = Many("values"),
            Pattern = Said(of, "pattern"),
            Compare = Said(of, "compare"),
            Other = Said(of, "other"),
            Against = Layer(of["against"]),
            AgainstField = Said(of, "againstField"),
            AgainstWhere = Said(of, "againstWhere"),
            Distance = Math.Clamp(Number(of, "distance") ?? 0, 0, 1_000_000),
            Expression = Said(of, "expression"),
        };

        string? missing = known.Needs.FirstOrDefault(need => need switch
        {
            "field" => rule.Field is null,
            "fields" => rule.Fields.Count == 0,
            "pattern" => rule.Pattern is null,
            "compare" => rule.Compare is null,
            "other" => rule.Other is null,
            "against" => rule.Against is null,
            "againstField" => rule.AgainstField is null,
            _ => rule.Expression is null,
        });

        if (missing is not null)
        {
            return (null, $"'{name}' needs '{missing}'.");
        }

        if (kind is "range" or "size" or "length" && rule.Min is null && rule.Max is null)
        {
            return (null, $"'{name}' needs a smallest or a largest value.");
        }

        if (kind is "size" or "length" && new[] { rule.Min, rule.Max }.OfType<string>().Any(v => !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
        {
            return (null, $"The smallest and the largest value of '{name}' are numbers.");
        }

        if (kind == "compare" && rule.Compare is not ("=" or "!=" or "<" or "<=" or ">" or ">="))
        {
            return (null, $"'{name}' compares with =, !=, <, <=, > or >=.");
        }

        if (kind == "pattern")
        {
            try
            {
                _ = Expression(rule.Pattern!);
            }
            catch (Exception wrong) when (wrong is ArgumentException or NotSupportedException)
            {
                return (null, $"The pattern of '{name}' cannot be read: {wrong.Message}");
            }
        }

        return (rule, null);
    }
}
