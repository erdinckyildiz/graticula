using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host.Field;

/// <summary>A position as the app sends it: a time in milliseconds, degrees, metres, metres a second and percent.</summary>
internal sealed record FieldFixSent(
    long At, double X, double Y, double? Accuracy = null, double? Altitude = null, double? Speed = null, double? Heading = null, double? Battery = null);

/// <summary>What the app sends about once a minute.</summary>
internal sealed record FieldFixesSent(IReadOnlyList<FieldFixSent?>? Fixes, bool? Sharing, long? Since = null);

/// <summary>A view as an administrator writes it, its members by user name.</summary>
internal sealed record FieldViewSent(string? Name, IReadOnlyList<string?>? Shown, IReadOnlyList<string?>? Viewers);

/// <summary>Where people are, for whoever a view lets see it — ADR-398 §5.</summary>
internal static class FieldEndpoints
{
    private const int MostFixes = 1000;
    private const int MostMembers = 1000;
    private const int LongestName = 100;

    /// <summary>How far ahead of this server's clock a phone's may be.</summary>
    private static readonly TimeSpan Ahead = TimeSpan.FromMinutes(5);

    /// <summary>The longest stretch a track is read for: a month with a day that has 25 hours.</summary>
    private static readonly TimeSpan LongestTrack = TimeSpan.FromDays(31.1);

    public static void Map(WebApplication app)
    {
        app.MapGet("/field/me", MeAsync);
        app.MapPost("/field/fixes", FixesAsync);
        app.MapGet("/field/people", PeopleAsync);
        app.MapGet("/field/people/{id:guid}/track", TrackAsync);
        app.MapGet("/admin/field", AdminAsync);
        app.MapGet("/admin/field/members", MembersAsync);
        app.MapPut("/admin/field/settings", SettingsAsync);
        app.MapPost("/admin/field/views", (HttpContext context, FieldStore store, IAuditLog audit, CancellationToken cancellation) =>
            SaveViewAsync(context, null, store, audit, cancellation));
        app.MapPut("/admin/field/views/{id:guid}", (HttpContext context, Guid id, FieldStore store, IAuditLog audit, CancellationToken cancellation) =>
            SaveViewAsync(context, id, store, audit, cancellation));
        app.MapDelete("/admin/field/views/{id:guid}", DeleteViewAsync);
        app.MapDelete("/admin/field/positions", ForgetAsync);
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    private static async Task<T?> ReadAsync<T>(HttpContext context, CancellationToken cancellation)
        where T : class
    {
        try
        {
            return context.Request.ContentLength is 0 ? null : await context.Request.ReadFromJsonAsync<T>(cancellation).ConfigureAwait(false);
        }
        catch (Exception unread) when (unread is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<FieldSettings> SettingAsync(IServerSettingStore settings, CancellationToken cancellation) =>
        FieldSettings.Parse((await settings.ReadAsync(FieldSettings.Name, cancellation).ConfigureAwait(false))?.Value);

    /// <summary>The member asking, or why they are not answered.</summary>
    private static (Guid Me, IResult? Refused) Member(HttpContext context)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return current switch
        {
            { Principal.IsAnonymous: true } => (default, Refuse(401, "Sign in to see where people are.")),
            { Authorization.IsOutsider: true } => (default, Refuse(403, "Locations are shared inside one organization only, and you are a member of another.")),
            _ => (current.Principal.Id, null),
        };
    }

    private static IResult Off() => Refuse(403, "Location sharing is turned off in this organization.");

    private static object Named(FieldMember m) => new { id = m.Id, name = m.Name, fullName = m.FullName };

    private static object? Shape(FieldFix? f) => f is null ? null : new
    {
        at = f.At.ToUnixTimeMilliseconds(), x = f.X, y = f.Y, accuracy = f.Accuracy, altitude = f.Altitude, speed = f.Speed, heading = f.Heading, battery = f.Battery,
    };

    /// <summary>What the app needs to know before it asks a phone for a position.</summary>
    private static async Task<IResult> MeAsync(HttpContext context, FieldStore store, IServerSettingStore settings, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        FieldSettings setting = await SettingAsync(settings, cancellation).ConfigureAwait(false);
        (bool shown, IReadOnlyList<FieldMember> viewers) = await store.SeenByAsync(me, cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            enabled = setting.Enabled,
            mayShare = setting.Enabled && shown,
            seenBy = viewers.Select(Named),
            days = setting.Days,
            seconds = setting.Seconds,
            views = (await store.ViewsOfAsync(me, cancellation).ConfigureAwait(false)).Select(v => new { id = v.Id, name = v.Name }),
            administers = context.Features.Get<RequestPrincipal>()!.Authorization.Allows(Privilege.AdminManageServer),
        });
    }

    private static async Task<IResult> FixesAsync(HttpContext context, FieldStore store, IServerSettingStore settings, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        if (await ReadAsync<FieldFixesSent>(context, cancellation).ConfigureAwait(false) is not { Sharing: { } sharing } sent)
        {
            return Refuse(400, "Send the positions as JSON, with whether you are sharing.");
        }

        if (sent.Fixes?.Count > MostFixes)
        {
            return Refuse(400, "Send at most 1,000 positions at once.");
        }

        FieldSettings setting = await SettingAsync(settings, cancellation).ConfigureAwait(false);

        if (!setting.Enabled)
        {
            return Off();
        }

        if (!(await store.SeenByAsync(me, cancellation).ConfigureAwait(false)).Shown)
        {
            return Refuse(403, "No view shows your location, so it is not collected.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        (List<FieldFix> kept, int old, int ahead, int wrong) = Sorted(sent.Fixes ?? [], now, setting.Days);
        DateTimeOffset since = sent.Since is { } from && from > now.AddDays(-setting.Days).ToUnixTimeMilliseconds() && from <= now.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(from)
            : now;
        int added = await store.KeepAsync(me, kept, sharing, since, cancellation).ConfigureAwait(false);

        // What the app goes on with: the setting may have changed since it asked.
        return Results.Json(new { kept = added, old, ahead, wrong, seconds = setting.Seconds, now = now.ToUnixTimeMilliseconds() });
    }

    /// <summary>The positions that can be kept, each time once, and how many cannot and why.</summary>
    internal static (List<FieldFix> Kept, int Old, int Ahead, int Wrong) Sorted(IReadOnlyList<FieldFixSent?> sent, DateTimeOffset now, int days)
    {
        long oldest = now.AddDays(-days).ToUnixTimeMilliseconds(), newest = (now + Ahead).ToUnixTimeMilliseconds();
        Dictionary<long, FieldFix> kept = [];
        int old = 0, ahead = 0, wrong = 0;

        foreach (FieldFixSent? f in sent)
        {
            if (f is null || !(Math.Abs(f.X) <= 180) || !(Math.Abs(f.Y) <= 90))
            {
                wrong++;
            }
            else if (f.At < oldest)
            {
                old++;
            }
            else if (f.At > newest)
            {
                ahead++;
            }
            else
            {
                kept[f.At] = new FieldFix(
                    DateTimeOffset.FromUnixTimeMilliseconds(f.At), f.X, f.Y, Within(f.Accuracy, 0, 1e6), Within(f.Altitude, -1e4, 1e5), Within(f.Speed, 0, 1e4),
                    Within(f.Heading, 0, 360), (short?)Within(f.Battery, 0, 100));
            }
        }

        return ([.. kept.Values], old, ahead, wrong);
    }

    /// <summary>A reading a phone may give, or none: one that makes no sense does not cost the position it came with.</summary>
    private static float? Within(double? value, double least, double most) => value is { } v && v >= least && v <= most ? (float)v : null;

    private static async Task<IResult> PeopleAsync(HttpContext context, FieldStore store, IServerSettingStore settings, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        FieldSettings setting = await SettingAsync(settings, cancellation).ConfigureAwait(false);

        if (!setting.Enabled)
        {
            return Off();
        }

        return Results.Json(new
        {
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            people = (await store.PeopleAsync(me, cancellation).ConfigureAwait(false)).Select(p => new
            {
                id = p.Id,
                name = p.Name,
                fullName = p.FullName,
                me = p.Id == me,
                sharing = p.Sharing,
                since = p.Since?.ToUnixTimeMilliseconds(),
                heard = p.Heard?.ToUnixTimeMilliseconds(),
                last = Shape(p.Last),
                views = p.Views,
            }),
        });
    }

    private static async Task<IResult> TrackAsync(
        HttpContext context, Guid id, long? from, long? to, FieldStore store, IServerSettingStore settings, IAuditLog audit, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        if (!(await SettingAsync(settings, cancellation).ConfigureAwait(false)).Enabled)
        {
            return Off();
        }

        // A time no calendar has is refused here, and not by the conversion.
        if (from is not { } first || to is not { } last || first < 0 || last <= first || last > 253_402_300_799_999 || last - first > LongestTrack.TotalMilliseconds)
        {
            return Refuse(400, "Say from when until when, in milliseconds since 1970, and at most 31 days.");
        }

        if (await store.SeenAsync(me, id, cancellation).ConfigureAwait(false) is not { } person)
        {
            return Refuse(404, "There is nobody here by that id whose location you may see.");
        }

        (DateTimeOffset start, DateTimeOffset end) = (DateTimeOffset.FromUnixTimeMilliseconds(first), DateTimeOffset.FromUnixTimeMilliseconds(last));

        if (person.Id != me)
        {
            await AdminEndpoints.AuditAsync(
                context, audit, "field.track.read", person.Name, AdminEndpoints.Detail(new { from = start, to = end }), succeeded: true, cancellation).ConfigureAwait(false);
        }

        List<FieldFix> track = await store.TrackAsync(me, id, start, end, cancellation).ConfigureAwait(false);

        return Results.Json(new { person = Named(person), truncated = track.Count > FieldStore.MostTrack, fixes = track.Take(FieldStore.MostTrack).Select(Shape) });
    }

    private static object Shape(FieldSettings s, DateTimeOffset? changed) =>
        new { enabled = s.Enabled, days = s.Days, seconds = s.Seconds, changedAt = changed?.ToUnixTimeMilliseconds() };

    private static object Shape(FieldView v) => new { id = v.Id, name = v.Name, shown = v.Shown.Select(Named), viewers = v.Viewers.Select(Named) };

    private static async Task<IResult> AdminAsync(HttpContext context, FieldStore store, IServerSettingStore settings, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        StoredSetting? stored = await settings.ReadAsync(FieldSettings.Name, cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            settings = Shape(FieldSettings.Parse(stored?.Value), stored?.ChangedAt),
            views = (await store.ViewsAsync(null, cancellation).ConfigureAwait(false)).Select(Shape),
        });
    }

    private static async Task<IResult> MembersAsync(HttpContext context, string? q, IMemberDirectory members, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        MemberPage page = await members.SearchMembersAsync(new MemberQuery((q ?? string.Empty).Trim(), Disabled: false, Count: 20), cancellation).ConfigureAwait(false);

        return Results.Json(new { members = page.Members.Select(m => new { name = m.Member.Name, fullName = m.Member.DisplayName }) });
    }

    private static async Task<IResult> SettingsAsync(HttpContext context, IServerSettingStore settings, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (await ReadAsync<FieldSettings>(context, cancellation).ConfigureAwait(false) is not { } asked)
        {
            return Refuse(400, "Send the setting as JSON: enabled, days and seconds.");
        }

        if (asked.Wrong is { } wrong)
        {
            return Refuse(400, wrong);
        }

        StoredSetting? before = await settings.WriteAsync(
            FieldSettings.Name, asked.ToJson(), context.Features.Get<RequestPrincipal>()!.Principal.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(
            context, audit, "field.settings", null, AdminEndpoints.Detail(new { before = FieldSettings.Parse(before?.Value), after = asked }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        return Results.Json(Shape(asked, DateTimeOffset.UtcNow));
    }

    private static async Task<IResult> SaveViewAsync(HttpContext context, Guid? id, FieldStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (await ReadAsync<FieldViewSent>(context, cancellation).ConfigureAwait(false) is not { } sent)
        {
            return Refuse(400, "Send the view as JSON: its name, who is shown and who sees them.");
        }

        string name = sent.Name?.Trim() ?? string.Empty;

        if (name.Length is 0 or > LongestName)
        {
            return Refuse(400, "Give the view a name of at most 100 characters.");
        }

        static string[] Names(IReadOnlyList<string?>? sent) =>
            [.. (sent ?? []).Select(n => n?.Trim() ?? string.Empty).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

        (string[] shown, string[] viewers) = (Names(sent.Shown), Names(sent.Viewers));

        if (shown.Length > MostMembers || viewers.Length > MostMembers)
        {
            return Refuse(400, "A view shows at most 1,000 people, to at most 1,000.");
        }

        Dictionary<string, FieldMember> known = (await store.MembersAsync([.. shown, .. viewers], cancellation).ConfigureAwait(false))
            .ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);

        if (shown.Concat(viewers).FirstOrDefault(n => !known.ContainsKey(n)) is { } stranger)
        {
            return Refuse(400, $"'{stranger}' is not a member of this organization.");
        }

        if (id is { } existing && (await store.ViewsAsync(existing, cancellation).ConfigureAwait(false)).Count == 0)
        {
            return Refuse(404, "There is no such view.");
        }

        Guid key = id ?? Guid.NewGuid();

        if (!await store.SaveViewAsync(key, id is null, name, [.. shown.Select(n => known[n].Id)], [.. viewers.Select(n => known[n].Id)], cancellation).ConfigureAwait(false))
        {
            return Refuse(409, $"There is already a view named '{name}'.");
        }

        await AdminEndpoints.AuditAsync(
            context, audit, id is null ? "field.view.create" : "field.view.change", name, AdminEndpoints.Detail(new { id = key, shown, viewers }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        return Results.Json(Shape((await store.ViewsAsync(key, cancellation).ConfigureAwait(false))[0]), statusCode: id is null ? 201 : 200);
    }

    private static async Task<IResult> DeleteViewAsync(HttpContext context, Guid id, FieldStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if ((await store.ViewsAsync(id, cancellation).ConfigureAwait(false)).FirstOrDefault() is not { } view
            || !await store.DeleteViewAsync(id, cancellation).ConfigureAwait(false))
        {
            return Refuse(404, "There is no such view.");
        }

        await AdminEndpoints.AuditAsync(context, audit, "field.view.delete", view.Name, AdminEndpoints.Detail(new { id }), succeeded: true, cancellation).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> ForgetAsync(HttpContext context, string? member, bool? all, FieldStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        // Everybody's is asked for by that word: a name that was left out by mistake deletes nothing.
        if (string.IsNullOrWhiteSpace(member) == (all is not true))
        {
            return Refuse(400, "Say whose positions are deleted: member=<user name>, or all=true.");
        }

        FieldMember? person = null;

        if (all is not true && (person = (await store.MembersAsync([member!.Trim()], cancellation).ConfigureAwait(false)).FirstOrDefault()) is null)
        {
            return Refuse(404, $"'{member!.Trim()}' is not a member of this organization.");
        }

        long gone = await store.ForgetAsync(person?.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(
            context, audit, "field.positions.delete", person?.Name, AdminEndpoints.Detail(new { all = person is null, positions = gone }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        return Results.Json(new { deleted = gone });
    }
}
