using System;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Graticula.Host.Runs;

/// <summary>When an item is run by itself.</summary>
/// <param name="Every"><c>day</c>, <c>week</c> or <c>month</c>.</param>
/// <param name="At">The time of day.</param>
/// <param name="On">The day of the week, Monday 1, or of the month up to 28.</param>
/// <param name="Zone">The time zone it is said in.</param>
internal sealed record RunSchedule(string Every, TimeOnly At, int On, TimeZoneInfo Zone)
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

    /// <summary>A schedule as it is written, or why it is not one.</summary>
    public static (RunSchedule? Schedule, string? Why) Read(JsonObject when, string what)
    {
        string? Said(string name) => when[name] is JsonValue value && value.ToString().Trim() is { Length: > 0 } text ? text : null;
        string every = Said("every") ?? "day", zone = Said("zone") ?? "UTC";
        int on = int.TryParse(Said("on") ?? "1", NumberStyles.None, CultureInfo.InvariantCulture, out int day) ? day : 0;

        if (every is not ("day" or "week" or "month") || on < 1 || on > (every == "week" ? 7 : 28))
        {
            return (null, $"A {what} runs every day, on a day of the week from 1 to 7, or on a day of the month from 1 to 28.");
        }

        return !TimeOnly.TryParseExact(Said("at") ?? "02:00", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly at)
            ? (null, $"The time a {what} runs at is written as 02:00.")
            : !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out TimeZoneInfo? known)
                ? (null, $"There is no time zone '{zone}'.")
                : (new RunSchedule(every, at, on, known), null);
    }
}
