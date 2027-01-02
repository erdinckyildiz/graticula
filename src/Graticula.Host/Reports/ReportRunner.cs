using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Notifications;
using Graticula.Host.Runs;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Providers.PostGis;
using Graticula.Reports;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Reports;

/// <summary>What the portal's doors do with a report when it is saved — ADR-404 §5.1.</summary>
internal static class ReportDesk
{
    /// <summary>The hash a report's content is known by.</summary>
    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Why a text is not a report, or null: for one, and for every other kind.</summary>
    public static string? Refusal(DocumentKind kind, string text) => Documents.IsReport(kind) ? ReportDefinition.Read(text).Why : null;

    /// <summary>
    /// Remembers who saved a report, with whose rights it is then made, when it is made next, and the address it was saved at: a web map
    /// names its layers by it. Nobody, when a synchronisation wrote it.
    /// </summary>
    public static async Task SavedAsync(HttpContext context, Document item, byte[] content, CancellationToken cancellation)
    {
        if (Documents.IsReport(item.Kind) && !context.Items.ContainsKey(Authentication.SynchronisingKey)
            && context.Features.Get<RequestPrincipal>()?.Principal is { IsAnonymous: false } me)
        {
            ReportStore store = context.RequestServices.GetRequiredService<ReportStore>();
            DateTimeOffset? next = ReportDefinition.Read(Encoding.UTF8.GetString(content)).Report?.Schedule?.NextAfter(DateTimeOffset.UtcNow);
            await store.SavedAsync(item.Id, me.Id, Hash(content), next, cancellation).ConfigureAwait(false);
            await store.ReachedAtAsync(item.Id, TileFaces.Origin(context), cancellation).ConfigureAwait(false);
        }
    }
}

/// <summary>Makes reports, those asked for and those whose time has come, and sends them — ADR-404 §5.4 and §5.5.</summary>
internal sealed partial class ReportRunner(
    ReportStore store, IServiceProvider services, IPagedCanvasFactory canvases, MailRoom room, MailStore mails, NotificationStore notices, ILogger<ReportRunner> log, SiteSingletons? site = null)
    : ItemRunner(store, services, SiteSingletons.Reports, site)
{
    /// <summary>The largest report that is kept, and the largest that goes along with a mail: mail servers refuse more.</summary>
    private const int MostKept = 20 * 1024 * 1024, MostMailed = 10 * 1024 * 1024;

    [LoggerMessage(EventId = 2636, Level = LogLevel.Warning, Message = "Scheduled reports could not be looked for: {Reason}")]
    protected override partial void LookFailed(string reason);

    [LoggerMessage(EventId = 2637, Level = LogLevel.Warning, Message = "The scheduled report {Item} failed unexpectedly.")]
    protected override partial void RunFailed(string item, Exception failure);

    /// <inheritdoc/>
    protected override string Unexpected => "The server failed at this report. Its log says more.";

    /// <inheritdoc/>
    protected override RunSchedule? ScheduleOf(string content) => ReportDefinition.Read(content).Report?.Schedule;

    /// <inheritdoc/>
    protected override async Task WorkAsync(IServiceProvider scope, ItemRun run, RunResults results, CancellationToken cancellation)
    {
        byte[] content = await ContentAsync(run.Item, cancellation).ConfigureAwait(false) ?? throw new RunException("The report has no content.");
        (ReportDefinition? report, string? unread) = ReportDefinition.Read(Encoding.UTF8.GetString(content));

        if (report is null)
        {
            throw new RunException(unread!);
        }

        if (report.Parts.Count == 0)
        {
            throw new RunException("The report has no parts yet.");
        }

        string author = (await store.AuthorAsync(run.Item, ReportDesk.Hash(content), cancellation).ConfigureAwait(false))?.Name
            ?? throw new RunException("It is not known with whose rights to make this report. Open it and save it.");
        RequestPrincipal who = await ActorAsync(scope, author, "'{0}' saved this report and may no longer sign in. Somebody else has to save it.", cancellation).ConfigureAwait(false);
        Document item = await scope.GetRequiredService<IDocumentStore>().FindAsync(run.Item, cancellation).ConfigureAwait(false) ?? throw new RunException("The report is no longer there.");

        using IDisposable reader = ReaderSession.Enter(who.QualifiedName);
        string? language = await room.LanguageAsync(cancellation).ConfigureAwait(false);
        string organisation = await room.OrganisationAsync(cancellation).ConfigureAwait(false);
        MailSettings mail = await room.SettingAsync(cancellation).ConfigureAwait(false);
        string origin = await store.ReachedAtAsync(run.Item, cancellation).ConfigureAwait(false) ?? (mail.Ready ? mail.Address : "https://localhost");
        ReportMaker maker = new(PackagingCaller.Background(scope, who, origin).Carrier, who, language, run.Created);
        MadeReport made = await maker.MakeAsync(report, item.Title, organisation, results, cancellation).ConfigureAwait(false);
        int unreadable = results.Json().OfType<JsonObject>().Count(p => p["state"]?.ToString() == "failed");

        if (unreadable > 0 && unreadable == report.Parts.Count(p => p.Kind is not ("text" or "break")))
        {
            throw new RunException("None of what the report shows could be read.");
        }

        (byte[] pdf, int pages) = ReportMaker.Pdf(canvases, made.Document);

        if (pdf.Length > MostKept)
        {
            throw new RunException($"The report is {Size(pdf.Length)} MB, and at most {Size(MostKept)} MB is kept. Show fewer rows or fewer maps.");
        }

        await store.KeepAsync(run.Id, run.Item, pdf, pages, cancellation).ConfigureAwait(false);
        string subject = $"report:{item.Id}";
        await notices.OverAsync(NotificationKinds.Report, [$"{subject}:failed"], cancellation).ConfigureAwait(false);

        if (unreadable > 0 && run.By is null)
        {
            await TellAuthorAsync(run, author, "partly", cancellation).ConfigureAwait(false);
        }

        if (!await store.SendsAsync(run.Id, cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (report.OnlyWithData && !made.Data)
        {
            await store.SentAsync(run.Id, ReportStore.HeldBack, cancellation).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<ReportReader> readers = await store.ReadersAsync(run.Item, report.Members, [.. report.Groups], who.Principal.Id, cancellation).ConfigureAwait(false);
        string[] outside = mail is { Ready: true, Outside: true } ? [.. report.Addresses] : [];
        await store.SentAsync(run.Id, readers.Count(r => r.Opens || (mail.Ready && r.Email is not null)) + outside.Length, cancellation).ConfigureAwait(false);

        string link = Link(run.Item, run.Id);

        if (readers.Any(r => r.Opens))
        {
            await notices.TellNamedAsync(Guid.Parse(run.Item), [.. readers.Where(r => r.Opens).Select(r => r.Login)], [], NotificationKinds.Report, subject, [], link, null, cancellation).ConfigureAwait(false);
        }

        if (!mail.Ready)
        {
            return;
        }

        (string from, string? answers) = await store.SenderAsync(who.Principal.Id, cancellation).ConfigureAwait(false);
        string day = TimeZoneInfo.ConvertTime(run.Created, report.Zone).ToString("d", ReportWords.Culture(ReportWords.Known(language)));
        string title = $"{item.Title} – {day}", file = FileName(item.Title, TimeZoneInfo.ConvertTime(run.Created, report.Zone));
        string? tooLarge = pdf.Length > MostMailed ? Size(pdf.Length) : null;

        Mail Written(string to, string? name, bool opens) => MailText.Report(
            language, to, name, title, report.Message, from, pages, tooLarge, opens ? mail.Address.TrimEnd('/') + link : null, answers is not null) with
        {
            Report = tooLarge is null ? run.Id : null, FileName = file, ReplyTo = answers,
        };

        foreach (ReportReader to in readers.Where(r => r.Email is not null))
        {
            await mails.QueueAsync(to.Id, "report", Written(to.Email!, to.Name, to.Opens), cancellation).ConfigureAwait(false);
        }

        foreach (string to in outside.Except(readers.Select(r => r.Email).OfType<string>(), StringComparer.OrdinalIgnoreCase))
        {
            await mails.QueueOutsideAsync("report", Written(to, null, opens: false), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>A report nobody asked for by hand that could not be made is told to whoever saved it; nobody else looks.</summary>
    protected override async Task FailedAsync(ItemRun run, string why, CancellationToken cancellation)
    {
        if (run.By is null && await ContentAsync(run.Item, cancellation).ConfigureAwait(false) is { } content
            && await store.AuthorAsync(run.Item, ReportDesk.Hash(content), cancellation).ConfigureAwait(false) is { } author)
        {
            await TellAuthorAsync(run, author.Name, "whole", cancellation).ConfigureAwait(false);
        }
    }

    private Task<int> TellAuthorAsync(ItemRun run, string author, string failed, CancellationToken cancellation) =>
        notices.TellNamedAsync(Guid.Parse(run.Item), [author.ToLowerInvariant()], [], NotificationKinds.Report, $"report:{run.Item}:failed", new JsonObject { ["failed"] = failed }, Link(run.Item, run.Id), null, cancellation);

    private static string Link(string item, Guid run) => $"/studio/scheduled-report.html?id={item}#run={run:N}";

    private static string Size(int bytes) => (bytes / 1048576d).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>What a report's file is called: its name and its day, without what a file's name may not hold.</summary>
    public static string FileName(string title, DateTimeOffset made)
    {
        string name = string.Concat(title.Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c, StringComparison.Ordinal) ? ' ' : c)).Trim(' ', '.');
        return $"{(name.Length == 0 ? "report" : name.Length > 100 ? name[..100].Trim() : name)} {made.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.pdf";
    }
}
