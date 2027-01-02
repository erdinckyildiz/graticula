using System;
using System.Linq;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Graticula.Platform.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host.Notifications;

/// <summary>What somebody who forgot their password typed.</summary>
internal sealed record ForgottenSent(string? Name);

/// <summary>A link's token, and with it a new password.</summary>
internal sealed record LinkSent(string? Token, string? Password);

/// <summary>What a mail's link does for an account: a new password, an invitation, a proven address — ADR-400 §5.2.</summary>
internal sealed class AccountMail(MailStore mails, MailRoom room) : IDisposable
{
    /// <summary>How long each kind of link works.</summary>
    private static TimeSpan Life(string purpose) => purpose switch
    {
        "invite" => TimeSpan.FromDays(7),
        "verify" => TimeSpan.FromDays(1),
        _ => TimeSpan.FromHours(1),
    };

    /// <summary>Requests from one address: a page that sends mail to others is not left open to be pressed all day.</summary>
    private readonly PartitionedRateLimiter<string> _asks = PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));

    /// <summary>Whether an address may ask once more.</summary>
    public bool MayAsk(string address)
    {
        using RateLimitLease lease = _asks.AttemptAcquire(address);
        return lease.IsAcquired;
    }

    /// <summary>Whether mail leaves, and whether a forgotten password may be replaced by it.</summary>
    public async Task<(bool Ready, bool Reset)> OffersAsync(CancellationToken cancellation)
    {
        MailSettings setting = await room.SettingAsync(cancellation).ConfigureAwait(false);
        return (setting.Ready, setting is { Ready: true, Reset: true });
    }

    /// <summary>Mails a member a link.</summary>
    /// <returns>Why it was not, or null.</returns>
    public async Task<string?> SendAsync(MailMember member, string purpose, CancellationToken cancellation)
    {
        MailSettings setting = await room.SettingAsync(cancellation).ConfigureAwait(false);

        if (!setting.Ready)
        {
            return "This organization sends no e-mail. Its administrator sets a mail server on Organization > Settings > General.";
        }

        if (!MailSettings.IsAddress(member.Email))
        {
            return "This member has no e-mail address that mail can be sent to.";
        }

        if (await mails.LinkAsync(member.Id, purpose, member.Email!, Life(purpose), cancellation).ConfigureAwait(false) is not { } token)
        {
            return "Five of these were sent to this member in the last hour. Try again later.";
        }

        // The token is in the fragment: a browser does not send it, so no log and no address bar of a proxy has it.
        string organisation = setting.FromName ?? await room.OrganisationAsync(cancellation).ConfigureAwait(false);
        await mails.QueueAsync(member.Id, purpose, MailText.Account(await room.LanguageAsync(cancellation).ConfigureAwait(false), purpose, organisation, member,
            $"{setting.Address}/studio/account.html#{purpose}={token}"), cancellation).ConfigureAwait(false);
        return null;
    }

    public void Dispose() => _asks.Dispose();
}

/// <summary>The endpoints of <see cref="AccountMail"/>.</summary>
internal static class AccountMailEndpoints
{
    /// <summary>The least time an answer takes, so that how long it took does not say whether an account was found.</summary>
    private static readonly TimeSpan Least = TimeSpan.FromMilliseconds(600);

    public static void Map(WebApplication app)
    {
        app.MapGet("/rest/auth/mail", OffersAsync);
        app.MapPost("/rest/auth/forgotten", ForgottenAsync);
        app.MapPost("/rest/auth/link", LookAsync);
        app.MapPost("/rest/auth/link/use", UseAsync);
        app.MapPost("/rest/auth/verify", VerifyAsync);
        app.MapPost("/admin/members/{name}/invitation", InviteAsync);
    }

    /// <summary>Whether the sign-in page offers a link by mail. Said to everybody: it is on the page.</summary>
    private static async Task<IResult> OffersAsync(AccountMail account, CancellationToken cancellation)
    {
        (bool ready, bool reset) = await account.OffersAsync(cancellation).ConfigureAwait(false);
        return Results.Json(new { mail = ready, reset });
    }

    /// <summary>Mails a link to whoever the name or address is, and answers the same whether or not it is anybody.</summary>
    private static async Task<IResult> ForgottenAsync(
        HttpContext context, AccountMail account, MailStore mails, IAuditLog audit, CancellationToken cancellation)
    {
        string typed = (await NotificationEndpoints.BodyAsync<ForgottenSent>(context, cancellation).ConfigureAwait(false))?.Name?.Trim() ?? string.Empty;

        if (typed.Length is 0 or > 254)
        {
            return NotificationEndpoints.Refuse(400, "Enter your user name or your e-mail address.");
        }

        if (!(await account.OffersAsync(cancellation).ConfigureAwait(false)).Reset)
        {
            return NotificationEndpoints.Refuse(403, "A new password is not sent by e-mail here. Ask your administrator for one.");
        }

        if (!account.MayAsk(CallerAddress.Of(context)?.ToString() ?? "?"))
        {
            return NotificationEndpoints.Refuse(429, "Too many links were asked for from your address. Try again in an hour.");
        }

        Task least = Task.Delay(Least, cancellation);

        foreach (MailMember member in await mails.ForgottenAsync(typed, TenantScope.Effective, cancellation).ConfigureAwait(false))
        {
            bool sent = await account.SendAsync(member, "reset", cancellation).ConfigureAwait(false) is null;
            await audit.RecordAsync(new AuditEvent(member.Id, member.Name, CallerAddress.Of(context)?.ToString(), "principal.password.link", member.Name,
                AdminEndpoints.Detail(new { sent }), sent), cancellation).ConfigureAwait(false);
        }

        await least.ConfigureAwait(false);
        return Results.Json(new { asked = true });
    }

    private static IResult Over() => NotificationEndpoints.Refuse(404, "This link no longer works. It may be too old, already used, or replaced by a newer one.");

    private static bool Token(LinkSent? sent) => sent?.Token is { Length: 64 } token && token.All(char.IsAsciiHexDigitLower);

    /// <summary>Whose a link is, so that the page can say it before anything is typed.</summary>
    private static async Task<IResult> LookAsync(HttpContext context, MailStore mails, CancellationToken cancellation) =>
        await NotificationEndpoints.BodyAsync<LinkSent>(context, cancellation).ConfigureAwait(false) is { } sent && Token(sent)
        && await mails.HeldAsync(sent.Token!, cancellation).ConfigureAwait(false) is { } held
            ? Results.Json(new { name = held.Name, purpose = held.Purpose, email = held.Email, least = AuthEndpoints.MinimumPasswordLength })
            : Over();

    /// <summary>Does what a link is for, once.</summary>
    private static async Task<IResult> UseAsync(
        HttpContext context, MailStore mails, IIdentityStore identity, IPasswordHasher hasher, HostSettings settings, IAuditLog audit, CancellationToken cancellation)
    {
        if (await NotificationEndpoints.BodyAsync<LinkSent>(context, cancellation).ConfigureAwait(false) is not { } sent || !Token(sent)
            || await mails.HeldAsync(sent.Token!, cancellation).ConfigureAwait(false) is not { } held)
        {
            return Over();
        }

        bool chooses = held.Purpose != "verify";

        // What is wrong with the password is said before the link is used up.
        if (chooses && AuthEndpoints.Unfit(sent.Password, settings) is { } unfit)
        {
            return NotificationEndpoints.Refuse(400, unfit);
        }

        if (await mails.UseAsync(sent.Token!, cancellation).ConfigureAwait(false) is not { } used)
        {
            return Over();
        }

        int revoked = 0;

        if (chooses)
        {
            await identity.SetPasswordAsync(used.Member, hasher.Hash(sent.Password!), cancellation).ConfigureAwait(false);
            revoked = await identity.RevokeOtherSessionsAsync(used.Member, null, cancellation).ConfigureAwait(false);
        }

        await audit.RecordAsync(new AuditEvent(used.Member, used.Name, CallerAddress.Of(context)?.ToString(), chooses ? "principal.password" : "principal.email", used.Name,
            AdminEndpoints.Detail(new { link = used.Purpose, revokedSessions = revoked }), true), cancellation).ConfigureAwait(false);
        return Results.Json(new { done = used.Purpose, name = used.Name });
    }

    /// <summary>Mails the caller a link that proves their own address.</summary>
    private static async Task<IResult> VerifyAsync(HttpContext context, AccountMail account, MailStore mails, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous || await mails.MemberAsync(current.Principal.Name, cancellation).ConfigureAwait(false) is not { } me)
        {
            return NotificationEndpoints.Refuse(401, "Sign in to confirm your address.");
        }

        return me.Verified
            ? Results.Json(new { sent = false, verified = true })
            : await account.SendAsync(me, "verify", cancellation).ConfigureAwait(false) is { } why
                ? NotificationEndpoints.Refuse(400, why)
                : Results.Json(new { sent = true, verified = false, email = me.Email });
    }

    /// <summary>
    /// Mails a member an invitation to choose their password, which also replaces one they forgot. It is a password reset and is allowed to
    /// whoever may do that: an administrator's only to an administrator (ADR-035 §4g), and nobody's who signs in elsewhere (ADR-089).
    /// </summary>
    private static async Task<IResult> InviteAsync(
        HttpContext context, string name, AccountMail account, MailStore mails, IMemberDirectory directory, IIdentityProviderStore providers, IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (await mails.MemberAsync(name, cancellation).ConfigureAwait(false) is not { } member)
        {
            return NotificationEndpoints.Refuse(404, $"There is no member called '{name}'.");
        }

        if ((await providers.ExternalMembersAsync(cancellation).ConfigureAwait(false)).TryGetValue(member.Id, out ExternalMember? via))
        {
            return NotificationEndpoints.Refuse(409, $"'{name}' signs in with {via.Provider}, which keeps their password.");
        }

        if (await AdminEndpoints.HoldsAdministratorAsync(directory, name, cancellation).ConfigureAwait(false)
            && !await AdminEndpoints.AdministratorOnlyAsync(context, "Resetting an administrator's password").ConfigureAwait(false))
        {
            return Results.Empty;
        }

        string? why = await account.SendAsync(member, "invite", cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "member.invite", name, AdminEndpoints.Detail(new { sent = why is null }), succeeded: why is null, cancellation).ConfigureAwait(false);
        return why is null ? Results.Json(new { invited = true, email = member.Email }) : NotificationEndpoints.Refuse(400, why);
    }
}
