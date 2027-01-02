using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Secrets;
using Graticula.Platform.Tenancy;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Notifications;

/// <summary>What everything that writes a mail asks first: how the organisation's mail leaves, in which language, in whose name.</summary>
internal sealed class MailRoom(IServerSettingStore settings, ITenantStore tenants, HostSettings host)
{
    /// <summary>The setting of the organisation in scope.</summary>
    public async Task<MailSettings> SettingAsync(CancellationToken cancellation) =>
        MailSettings.Parse((await settings.ReadAsync(MailSettings.Name, cancellation).ConfigureAwait(false))?.Value);

    /// <summary>The organisation's language, or null for English.</summary>
    public async Task<string?> LanguageAsync(CancellationToken cancellation) =>
        OrganizationLocale.Read((await settings.ReadAsync(OrganizationLocale.Setting, cancellation).ConfigureAwait(false))?.Value)?.Language;

    /// <summary>What the organisation is called.</summary>
    public async Task<string> OrganisationAsync(CancellationToken cancellation)
    {
        Guid here = TenantScope.Effective;

        foreach (Tenant tenant in await tenants.ListAsync(cancellation).ConfigureAwait(false))
        {
            if (tenant.Id == here && !(tenant.IsDefault && tenant.Name == "Default"))
            {
                return tenant.Name;
            }
        }

        return "Graticula";
    }

    /// <summary>
    /// Whether the mail server may be on this server's own network. The one organisation of a deployment runs it; one of several is a guest,
    /// and would learn what answers in there.
    /// </summary>
    public bool AllowPrivate => !TenantScope.MultiTenant || host.MailAllowPrivate;
}

/// <summary>
/// Sends the outbox and writes the mails of what members were not told of yet — ADR-400 §5.1 and §5.4. Every node runs one; each mail and
/// each member is claimed by one at a time, and what a node that died had claimed is due again after two minutes.
/// </summary>
internal sealed partial class MailDeliverer(
    MailStore mails, NotificationStore notifications, MailRoom room, IMailSender sender, Reports.ReportStore reports, TimeProvider clock, ILogger<MailDeliverer> log) : BackgroundService
{
    /// <summary>How long after each failed attempt the next is made.</summary>
    internal static readonly TimeSpan[] Backoff =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6)];

    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PruneEvery = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset pruned = DateTimeOffset.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (clock.GetUtcNow() - pruned > PruneEvery)
                {
                    await notifications.PruneAsync(stoppingToken).ConfigureAwait(false);
                    pruned = clock.GetUtcNow();
                }

                if (await PassAsync(stoppingToken).ConfigureAwait(false) == 0)
                {
                    await Task.Delay(Idle, clock, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // one bad pass does not end the mail: the next one is tried
            catch (Exception failed)
#pragma warning restore CA1031
            {
                Log.LookFailed(log, failed.Message);
                await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>One pass: what members are due to be told is written, and what is written is sent.</summary>
    /// <returns>How many mails were written or tried.</returns>
    internal async Task<int> PassAsync(CancellationToken cancellation)
    {
        IReadOnlyList<MailDue> due = await notifications.DueAsync(20, cancellation).ConfigureAwait(false);

        foreach (MailDue member in due)
        {
            using IDisposable job = TenantScope.EnterJob(member.Tenant);
            MailSettings setting = await room.SettingAsync(cancellation).ConfigureAwait(false);

            // Where no mail leaves, what was new is not kept to be sent when mail is turned on: it is read in Studio.
            if (setting.Ready)
            {
                await mails.QueueAsync(member.Member, "notification", MailText.Digest(
                    await room.LanguageAsync(cancellation).ConfigureAwait(false), setting.FromName ?? await room.OrganisationAsync(cancellation).ConfigureAwait(false),
                    member, setting.Address), cancellation).ConfigureAwait(false);
            }
        }

        int sent = 0;

        // One at a time: a mail with a report in it may take longer than what one claims is kept for, were several claimed together.
        while (sent < 8 && await mails.ClaimAsync(1, cancellation).ConfigureAwait(false) is [ClaimedMail mail])
        {
            using IDisposable job = TenantScope.EnterJob(mail.Tenant);
            await SendAsync(mail, cancellation).ConfigureAwait(false);
            sent++;
        }

        return due.Count + sent;
    }

    private async Task SendAsync(ClaimedMail claimed, CancellationToken cancellation)
    {
        string? error = null;
        bool again = false;

        try
        {
            MailSettings setting = await room.SettingAsync(cancellation).ConfigureAwait(false);

            if (!setting.Ready)
            {
                error = "Mail was turned off before this was sent.";
            }
            else
            {
                Mail mail = mails.Open(claimed);
                byte[]? file = mail.Report is not { } run ? null : await reports.FileAsync(run, null, cancellation).ConfigureAwait(false)
                    ?? throw new MailNotSentException("The report it was to carry is no longer kept.", again: false);
                await sender.SendAsync(setting, await room.OrganisationAsync(cancellation).ConfigureAwait(false), claimed.Id, mail, file, room.AllowPrivate, cancellation)
                    .ConfigureAwait(false);
            }
        }
        catch (MailNotSentException refused)
        {
            (error, again) = (refused.Message, refused.Again);
        }
        catch (SecretProtectionException)
        {
            error = "This mail was sealed with a key this server does not hold.";
        }

        DateTimeOffset? next = error is not null && again && claimed.Attempts <= Backoff.Length ? clock.GetUtcNow() + Backoff[claimed.Attempts - 1] : null;
        await mails.DoneAsync(claimed.Id, error, next, cancellation).ConfigureAwait(false);

        if (error is not null && next is null)
        {
            Log.GivenUp(log, claimed.Id, error);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 2632, Level = LogLevel.Warning, Message = "Mail that waits could not be looked for: {Reason}")]
        public static partial void LookFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 2633, Level = LogLevel.Warning, Message = "Mail {Mail} was given up: {Reason}")]
        public static partial void GivenUp(ILogger logger, Guid mail, string reason);
    }
}
