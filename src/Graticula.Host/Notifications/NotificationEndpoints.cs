using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Platform.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Notifications;

/// <summary>What is read and put away.</summary>
internal sealed record NotificationsRead(IReadOnlyList<Guid>? Ids, long? Until);

/// <summary>A member's choice as sent.</summary>
internal sealed record NotificationChoiceSent(bool? Mail, IReadOnlyList<string>? Quiet);

/// <summary>The mail setting as an administrator sends it. No password leaves the one that is kept; an empty one removes it.</summary>
internal sealed record MailSettingsSent(
    bool? Enabled, string? Host, int? Port, string? Security, string? User, string? Password, string? From, string? FromName, string? Address, bool? Reset, bool? Outside);

/// <summary>Where a test mail goes, and the setting it tries.</summary>
internal sealed record MailTestSent(string? To, MailSettingsSent? Setting);

/// <summary>A member's notifications, and the organisation's mail — ADR-400 §5.5.</summary>
internal static class NotificationEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/notifications", ListAsync);
        app.MapPost("/notifications/read", ReadAsync);
        app.MapGet("/notifications/settings", ChoiceAsync);
        app.MapPut("/notifications/settings", ChooseAsync);
        app.MapGet("/notifications/follow", FollowingAsync);
        app.MapGet("/notifications/follow/{id}", FollowsAsync);
        app.MapPut("/notifications/follow/{id}", (HttpContext context, string id, NotificationStore store, CancellationToken cancellation) =>
            FollowAsync(context, id, true, store, cancellation));
        app.MapDelete("/notifications/follow/{id}", (HttpContext context, string id, NotificationStore store, CancellationToken cancellation) =>
            FollowAsync(context, id, false, store, cancellation));
        app.MapGet("/admin/settings/mail", SettingAsync);
        app.MapPut("/admin/settings/mail", SaveAsync);
        app.MapPost("/admin/settings/mail/test", TestAsync);
        app.MapGet("/admin/settings/mail/sent", SentAsync);
    }

    internal static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    internal static async Task<T?> BodyAsync<T>(HttpContext context, CancellationToken cancellation)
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

    private static (Guid Me, IResult? Refused) Member(HttpContext context) =>
        context.Features.Get<RequestPrincipal>()!.Principal is { IsAnonymous: false } me ? (me.Id, null) : (default, Refuse(401, "Sign in to read your notifications."));

    private static async Task<IResult> ListAsync(HttpContext context, bool? unread, int? num, NotificationStore store, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        (IReadOnlyList<Notification> rows, int waiting) = await store.ListAsync(me, unread ?? false, Math.Clamp(num ?? 100, 0, NotificationStore.Most), cancellation).ConfigureAwait(false);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new
        {
            unread = waiting,
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            notifications = rows.Select(n => new
            {
                id = n.Id, kind = n.Kind, link = n.Link, count = n.Count, data = n.Data, created = n.Created.ToUnixTimeMilliseconds(),
                updated = n.Updated.ToUnixTimeMilliseconds(), read = n.Read,
            }),
        });
    }

    private static async Task<IResult> ReadAsync(HttpContext context, NotificationStore store, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        if (await BodyAsync<NotificationsRead>(context, cancellation).ConfigureAwait(false) is not { } sent
            || (sent.Ids is null) == (sent.Until is null) || sent.Ids?.Count > NotificationStore.Most || sent.Until is < 0 or > 253_402_300_799_999)
        {
            return Refuse(400, "Name the notifications that were read, or the moment until which all of them were.");
        }

        await store.ReadAsync(me, sent.Ids is null ? null : [.. sent.Ids], DateTimeOffset.FromUnixTimeMilliseconds(sent.Until ?? 0), cancellation).ConfigureAwait(false);
        return Results.Json(new { unread = (await store.ListAsync(me, true, 0, cancellation).ConfigureAwait(false)).Unread });
    }

    private static async Task<IResult> ChoiceAsync(HttpContext context, NotificationStore store, MailStore mails, MailRoom room, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        NotificationChoice choice = await store.ChoiceAsync(me, cancellation).ConfigureAwait(false);
        MailMember? member = await mails.MemberAsync(context.Features.Get<RequestPrincipal>()!.Principal.Name, cancellation).ConfigureAwait(false);
        return Results.Json(new
        {
            mail = choice.Mail,
            quiet = choice.Quiet,
            kinds = NotificationKinds.All,
            // Whether a mail would arrive, and what is missing for it.
            mailReady = (await room.SettingAsync(cancellation).ConfigureAwait(false)).Ready,
            email = member?.Email,
            verified = member?.Verified ?? false,
        });
    }

    private static async Task<IResult> ChooseAsync(
        HttpContext context, NotificationStore store, MailStore mails, MailRoom room, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        if (await BodyAsync<NotificationChoiceSent>(context, cancellation).ConfigureAwait(false) is not { } sent
            || sent.Quiet?.Except(NotificationKinds.All).Any() is true)
        {
            return Refuse(400, $"Say whether notifications are mailed, and which kinds are not wanted: {string.Join(", ", NotificationKinds.All)}.");
        }

        NotificationChoice held = await store.ChoiceAsync(me, cancellation).ConfigureAwait(false);
        await store.ChooseAsync(me, new NotificationChoice(sent.Mail ?? held.Mail, sent.Quiet is null ? held.Quiet : [.. sent.Quiet.Distinct()]), cancellation)
            .ConfigureAwait(false);
        return await ChoiceAsync(context, store, mails, room, cancellation).ConfigureAwait(false);
    }

    private static async Task<IResult> FollowsAsync(HttpContext context, string id, NotificationStore store, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        return refused ?? (Guid.TryParse(id, out Guid item) && await store.FollowsAsync(me, item, cancellation).ConfigureAwait(false) is { } follows
            ? Results.Json(new { follows })
            : Refuse(404, "There is no item here by that id that you may open."));
    }

    private static async Task<IResult> FollowAsync(HttpContext context, string id, bool follow, NotificationStore store, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        if (!Guid.TryParse(id, out Guid item) || !await store.FollowAsync(me, item, follow, cancellation).ConfigureAwait(false))
        {
            return Refuse(404, "There is no item here by that id that you may open.");
        }

        // A form's new records are its layer's. Whoever may not open that is not told of them.
        bool records = await AnswersAsync(context, item, cancellation).ConfigureAwait(false) is not { } answers
            || await store.FollowAsync(me, answers, follow, cancellation).ConfigureAwait(false);

        return Results.Json(new { follows = follow, records });
    }

    private static async Task<IResult> FollowingAsync(HttpContext context, NotificationStore store, CancellationToken cancellation)
    {
        (Guid me, IResult? refused) = Member(context);

        if (refused is not null)
        {
            return refused;
        }

        IReadOnlyList<(Guid Id, string Title, string Kind)> all = await store.FollowingAsync(me, cancellation).ConfigureAwait(false);
        HashSet<Guid> answers = [];

        // A form is one thing to its follower, and not the form and the layer of its answers.
        foreach ((Guid id, _, _) in all.Where(f => f.Kind != "service"))
        {
            if (await AnswersAsync(context, id, cancellation).ConfigureAwait(false) is { } kept)
            {
                answers.Add(kept);
            }
        }

        return Results.Json(new { following = all.Where(f => !answers.Contains(f.Id)).Select(f => new { id = f.Id.ToString("N"), title = f.Title, kind = f.Kind }) });
    }

    /// <summary>The service that a published form's answers are kept in, or null where the item is none.</summary>
    private static async Task<Guid?> AnswersAsync(HttpContext context, Guid form, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;

        return await services.GetRequiredService<IItemResourceStore>().FindAsync(form, Forms.FormEndpoints.PublicationResource, cancellation).ConfigureAwait(false) is { } found
            && JsonNode.Parse(found.Content) is JsonObject publication && (string?)publication["service"] is { Length: > 0 } name
            && await services.GetRequiredService<PostgresLayerCatalog>().FindServiceAsync(
                (string?)publication["folder"] ?? FeatureServerMetadataWriter.HostedFolder, name, cancellation).ConfigureAwait(false) is { } service ? service.Id : null;
    }

    /// <summary>A form was published for the first time: whoever follows it is told of its answers from now on.</summary>
    internal static async Task PublishedAsync(HttpContext context, Guid form, CancellationToken cancellation)
    {
        if (await AnswersAsync(context, form, cancellation).ConfigureAwait(false) is { } answers)
        {
            await context.RequestServices.GetRequiredService<NotificationStore>().CarryAsync(form, answers, cancellation).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------------------------------------------ the mail server

    private static object Shape(MailSettings s) => new
    {
        enabled = s.Enabled, host = s.Host, port = s.Port, security = s.Security, securities = MailSettings.Securities, user = s.User, hasPassword = s.SealedPassword is not null,
        from = s.From, fromName = s.FromName, address = s.Address, reset = s.Reset, outside = s.Outside, ready = s.Ready,
    };

    private static async Task<IResult?> ManagesAsync(HttpContext context) =>
        await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false) ? null : Results.Empty;

    private static async Task<IResult> SettingAsync(HttpContext context, MailRoom room, CancellationToken cancellation) =>
        await ManagesAsync(context).ConfigureAwait(false) ?? Results.Json(Shape(await room.SettingAsync(cancellation).ConfigureAwait(false)));

    /// <summary>What was sent laid over what is kept.</summary>
    private static (MailSettings? Made, string? Why) Over(MailSettings held, MailSettingsSent sent, SecretProtector protector)
    {
        static string? Text(string? value, string? kept) => value is null ? kept : string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        MailSettings made = held with
        {
            Enabled = sent.Enabled ?? held.Enabled,
            Host = Text(sent.Host, held.Host) ?? string.Empty,
            Port = sent.Port ?? held.Port,
            Security = sent.Security ?? held.Security,
            User = Text(sent.User, held.User),
            From = Text(sent.From, held.From) ?? string.Empty,
            FromName = Text(sent.FromName, held.FromName)?.ReplaceLineEndings(" "),
            Address = (Text(sent.Address, held.Address) ?? string.Empty).TrimEnd('/'),
            Reset = sent.Reset ?? held.Reset,
            Outside = sent.Outside ?? held.Outside,
        };

        if (sent.Password is not null)
        {
            made = made.WithPassword(protector, sent.Password);
        }
        else if (held.SealedPassword is not null
            && (!string.Equals(made.Host, held.Host, StringComparison.OrdinalIgnoreCase) || (held.Security != "none" && made.Security == "none")))
        {
            // A password is not carried to another server, which whoever changes the name may run.
            return (null, "Enter the password again: it is not sent to another mail server than the one it was entered for.");
        }

        return made.Enabled && made.Wrong is { } wrong ? (null, wrong) : (made, null);
    }

    private static async Task<IResult> SaveAsync(
        HttpContext context, IServerSettingStore settings, MailRoom room, SecretProtector protector, IAuditLog audit, CancellationToken cancellation)
    {
        if (await ManagesAsync(context).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await BodyAsync<MailSettingsSent>(context, cancellation).ConfigureAwait(false) is not { } sent)
        {
            return Refuse(400, "Send the mail settings as JSON.");
        }

        (MailSettings? made, string? why) = Over(await room.SettingAsync(cancellation).ConfigureAwait(false), sent, protector);

        if (made is not null)
        {
            await settings.WriteAsync(MailSettings.Name, made.ToJson(), context.Features.Get<RequestPrincipal>()!.Principal.Id, cancellation).ConfigureAwait(false);
        }

        // Everything but the password, and whether that changed.
        await AdminEndpoints.AuditAsync(context, audit, "server.settings", MailSettings.Name,
            AdminEndpoints.Detail(new { sent.Enabled, sent.Host, sent.Port, sent.Security, sent.User, sent.From, sent.Address, sent.Reset, sent.Outside, password = sent.Password is not null }),
            succeeded: made is not null, cancellation).ConfigureAwait(false);
        return made is null ? Refuse(400, why!) : Results.Json(Shape(made));
    }

    /// <summary>Sends one mail with what is on the form, and answers with what the mail server said.</summary>
    private static async Task<IResult> TestAsync(
        HttpContext context, MailRoom room, IMailSender sender, SecretProtector protector, IAuditLog audit, CancellationToken cancellation)
    {
        if (await ManagesAsync(context).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await BodyAsync<MailTestSent>(context, cancellation).ConfigureAwait(false) is not { } sent || !MailSettings.IsAddress(sent.To))
        {
            return Refuse(400, "Enter the address that the test e-mail goes to.");
        }

        (MailSettings? made, string? why) = Over(await room.SettingAsync(cancellation).ConfigureAwait(false),
            (sent.Setting ?? new MailSettingsSent(null, null, null, null, null, null, null, null, null, null, null)) with { Enabled = true }, protector);

        if (made is null)
        {
            return Refuse(400, why!);
        }

        try
        {
            string organisation = made.FromName ?? await room.OrganisationAsync(cancellation).ConfigureAwait(false);
            await sender.SendAsync(made, organisation, Guid.NewGuid(),
                MailText.Test(await room.LanguageAsync(cancellation).ConfigureAwait(false), organisation, sent.To!, made.Address), null, room.AllowPrivate, cancellation).ConfigureAwait(false);
        }
        catch (MailNotSentException failed)
        {
            why = failed.Message;
        }

        await AdminEndpoints.AuditAsync(context, audit, "server.mail.test", MailSettings.Name, AdminEndpoints.Detail(new { made.Host, made.Port }), succeeded: why is null, cancellation)
            .ConfigureAwait(false);
        return why is null ? Results.Json(new { sent = true, to = sent.To }) : Refuse(400, why);
    }

    private static async Task<IResult> SentAsync(HttpContext context, MailStore mails, CancellationToken cancellation) =>
        await ManagesAsync(context).ConfigureAwait(false) ?? Results.Json(new
        {
            mails = (await mails.RecentAsync(50, cancellation).ConfigureAwait(false)).Select(m => new
            {
                id = m.Id, purpose = m.Purpose, member = m.Member, status = m.Status, attempts = m.Attempts, error = m.Error,
                created = m.Created.ToUnixTimeMilliseconds(), finished = m.Finished?.ToUnixTimeMilliseconds(),
            }),
        });
}
