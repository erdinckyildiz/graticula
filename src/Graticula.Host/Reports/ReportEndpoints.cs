using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Notifications;
using Graticula.Host.Runs;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Reports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Reports;

/// <summary>The runs of scheduled reports and what each made — ADR-404 §5.4. The report itself is an item, read and written by the portal's doors.</summary>
internal static class ReportEndpoints
{
    private const string Root = "/content/reports/{id}";

    /// <summary>The most pages a preview shows, and how large a report it is made of may be.</summary>
    private const int MostShown = 12, MostAsked = 1024 * 1024;

    /// <summary>A preview reads and draws all of a report: two at once on a server, and the next waits its turn.</summary>
    private static readonly SemaphoreSlim Trying = new(2, 2);

    public static void Map(WebApplication app)
    {
        app.MapGet(Root, AboutAsync);
        app.MapGet(Root + "/runs", RunsAsync);
        app.MapGet(Root + "/runs/{run:guid}/file", FileAsync);
        app.MapGet(Root + "/people", PeopleAsync);
        app.MapGet(Root + "/reach", ReachAsync);
        app.MapPost(Root + "/run", RunAsync);
        app.MapPost(Root + "/try", TryAsync);
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    /// <summary>A report the caller may open, and whether they may change it; or why not.</summary>
    private static async Task<(Document? Item, bool Edits, IResult? Refused)> ItemAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return (null, false, Refuse(401, "Sign in to see a scheduled report."));
        }

        return !WebMaps.IsId(id) || await context.RequestServices.GetRequiredService<IDocumentStore>().FindAsync(id, cancellation).ConfigureAwait(false) is not { } item
            || !Documents.IsReport(item.Kind) || !LayerAccess.Evaluate(item.Sharing, item.Owner, current.Principal, current.Authorization, item.SharedWith).IsAllowed()
            ? (null, false, Refuse(404, "There is no scheduled report here that you may open."))
            : (item, LayerAccess.MayManage(item.Owner, current.Principal, current.Authorization)
                || LayerAccess.GroupConfersEditing(item.Sharing, current.Authorization, item.SharedWith), null);
    }

    private static object Say(ItemRun run, ReportFile? file) => new
    {
        id = run.Id,
        state = run.State,
        by = run.By,
        created = run.Created.ToUnixTimeMilliseconds(),
        started = run.Started?.ToUnixTimeMilliseconds(),
        ended = run.Ended?.ToUnixTimeMilliseconds(),
        why = run.Why,
        parts = run.Results,
        pages = file?.Pages,
        size = file?.Size,
        sent = file?.Sent is { } n and not ReportStore.HeldBack ? n : (int?)null,
        heldBack = file?.Sent == ReportStore.HeldBack,
    };

    private static async Task<IResult> AboutAsync(HttpContext context, string id, ReportStore store, MailRoom room, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        byte[] content = await context.RequestServices.GetRequiredService<IDocumentStore>().ContentAsync(id, cancellation).ConfigureAwait(false) ?? [];
        (string Name, DateTimeOffset? Next)? author = await store.AuthorAsync(id, ReportDesk.Hash(content), cancellation).ConfigureAwait(false);
        MailSettings mail = await room.SettingAsync(cancellation).ConfigureAwait(false);
        JsonNode? report = JsonNode.Parse(content.Length == 0 ? "{}" : Encoding.UTF8.GetString(content));

        if (!edits && report is JsonObject shown)
        {
            // Whom it is sent to is for who may change it: a list of addresses is not the report's to show.
            shown.Remove("to");
        }

        return Results.Json(new
        {
            id = item.Id,
            title = item.Title,
            owner = item.OwnerName,
            edits,
            me = context.Features.Get<RequestPrincipal>()!.Principal.Name,
            runsAs = author?.Name,
            next = author?.Next?.ToUnixTimeMilliseconds(),
            mail = new { ready = mail.Ready, outside = mail.Outside },
            people = edits && ReportDefinition.Read(report?.ToJsonString() ?? "{}").Report is { Members.Count: > 0 } read
                ? (await store.NamesAsync(read.Members, cancellation).ConfigureAwait(false)).Select(p => new { name = p.Login, title = p.Name }) : [],
            report,
        });
    }

    private static async Task<IResult> RunsAsync(HttpContext context, string id, ReportStore store, CancellationToken cancellation)
    {
        (Document? item, _, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        Dictionary<Guid, ReportFile> files = await store.FilesAsync(id, cancellation).ConfigureAwait(false);
        return Results.Json(new { runs = (await store.RunsAsync(id, ItemRunStore.MostRuns, cancellation).ConfigureAwait(false)).Select(r => Say(r, files.GetValueOrDefault(r.Id))) });
    }

    private static async Task<IResult> FileAsync(HttpContext context, string id, Guid run, ReportStore store, CancellationToken cancellation)
    {
        (Document? item, _, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        if (await store.FileAsync(run, id, cancellation).ConfigureAwait(false) is not { } file
            || (await store.RunsAsync(id, ItemRunStore.MostRuns, cancellation).ConfigureAwait(false)).FirstOrDefault(r => r.Id == run) is not { } made)
        {
            return Refuse(404, "This report is no longer kept. Only the last ones are.");
        }

        context.Response.Headers.CacheControl = "private, no-store";
        string name = ReportRunner.FileName(item.Title, made.Created);

        // Opened in the browser unless it is asked for as a file.
        if (context.Request.Query.ContainsKey("download"))
        {
            return Results.File(file, "application/pdf", name);
        }

        context.Response.Headers.ContentDisposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline") { FileNameStar = name }.ToString();
        return Results.Bytes(file, "application/pdf");
    }

    /// <summary>The members and the groups whose name holds what is typed: whom a report may be sent to.</summary>
    private static async Task<IResult> PeopleAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (item is null || !edits || current.Authorization.IsOutsider)
        {
            return refused ?? Refuse(403, "Only whoever may change this report may choose whom it is sent to.");
        }

        MemberPage page = await context.RequestServices.GetRequiredService<IMemberDirectory>()
            .SearchMembersAsync(new MemberQuery(context.Request.Query["q"].ToString().Trim(), Disabled: false, Count: 20), cancellation).ConfigureAwait(false);
        IReadOnlyList<GroupSummary> groups = await context.RequestServices.GetRequiredService<IGroupDirectory>()
            .ListAsync(current.Principal.Id, current.Authorization.Allows(Privilege.AdminManageAllContent), cancellation).ConfigureAwait(false);
        return Results.Json(new
        {
            members = page.Members.Select(m => new { name = m.Member.Name, title = m.Member.DisplayName }),
            groups = groups.Select(g => new { id = g.Id.ToString("N"), title = g.Title ?? g.Name }),
        });
    }

    /// <summary>Whom the report, as it is saved, would reach now, and whom it would not.</summary>
    private static async Task<IResult> ReachAsync(HttpContext context, string id, ReportStore store, MailRoom room, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null || !edits)
        {
            return refused ?? Refuse(403, "Only whoever may change this report may see whom it is sent to.");
        }

        byte[] content = await context.RequestServices.GetRequiredService<IDocumentStore>().ContentAsync(id, cancellation).ConfigureAwait(false) ?? [];
        MailSettings mail = await room.SettingAsync(cancellation).ConfigureAwait(false);
        ReportDefinition? report = ReportDefinition.Read(Encoding.UTF8.GetString(content)).Report;
        string? author = (await store.AuthorAsync(id, ReportDesk.Hash(content), cancellation).ConfigureAwait(false))?.Name;
        IReadOnlyList<ReportReader> readers = report is null || author is null
            || await context.RequestServices.GetRequiredService<IIdentityStore>().FindForLoginAsync(author, cancellation).ConfigureAwait(false) is not { } who
            ? [] : await store.ReadersAsync(id, report.Members, [.. report.Groups], who.Principal.Id, cancellation).ConfigureAwait(false);
        int outside = report?.Addresses.Count ?? 0;

        return Results.Json(new
        {
            all = readers.Count + outside,
            mailed = mail.Ready ? readers.Count(r => r.Email is not null) + (mail.Outside ? outside : 0) : 0,
            told = readers.Count(r => r.Opens),
            unreached = readers.Where(r => !r.Opens && (!mail.Ready || r.Email is null)).Select(r => r.Login).Concat(mail is { Ready: true, Outside: true } ? [] : report?.Addresses ?? []),
        });
    }

    private static async Task<IResult> RunAsync(HttpContext context, string id, ReportStore store, ReportRunner runner, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null || !edits)
        {
            return refused ?? Refuse(403, "Only whoever may change this report may make it.");
        }

        Guid? run = await store.AskAsync(id, context.Features.Get<RequestPrincipal>()!.Principal.Name, context.Request.Query["send"] == "true", cancellation).ConfigureAwait(false);

        if (run is null)
        {
            return Refuse(429, $"This report was sent {ReportStore.MostSent} times in the last day, which is the most. Make it without sending it, or send it tomorrow.");
        }

        runner.Wake();
        return Results.Json(new { run }, statusCode: 202);
    }

    /// <summary>Shows the pages of a report as it is being written, with the caller's own rights, and keeps nothing.</summary>
    private static async Task<IResult> TryAsync(HttpContext context, string id, MailRoom room, IPagedCanvasFactory canvases, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null || !edits)
        {
            return refused ?? Refuse(403, "Only whoever may change this report may look at it before it is saved.");
        }

        using System.IO.StreamReader body = new(context.Request.Body, Encoding.UTF8);
        char[] text = new char[MostAsked + 1];
        int read = await body.ReadBlockAsync(text, cancellation).ConfigureAwait(false);
        (ReportDefinition? report, string? why) = read > MostAsked ? (null, "The report is too long.") : ReportDefinition.Read(new string(text, 0, read));

        if (report is null)
        {
            return Refuse(400, why!);
        }

        await Trying.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            RunResults said = new();
            ReportMaker maker = new(context, context.Features.Get<RequestPrincipal>()!, await room.LanguageAsync(cancellation).ConfigureAwait(false), DateTimeOffset.UtcNow);
            MadeReport made = await maker.MakeAsync(report, item.Title, await room.OrganisationAsync(cancellation).ConfigureAwait(false), said, cancellation).ConfigureAwait(false);
            int pages = ReportMaker.Pages(canvases, made.Document);
            List<string> shown = [];

            for (int page = 1; page <= Math.Min(pages, MostShown); page++)
            {
                cancellation.ThrowIfCancellationRequested();
                shown.Add("data:image/png;base64," + Convert.ToBase64String(ReportMaker.Png(canvases, made.Document, page, pages)));
            }

            return Results.Json(new { pages, shown, parts = said.Json(), data = made.Data, rightToLeft = made.Document.RightToLeft });
        }
        finally
        {
            Trying.Release();
        }
    }
}
