using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Notebooks;

/// <summary>
/// Running a notebook — ADR-385 §5.5: a session of the caller's own over a notebook they may read, its cells queued and their
/// answers read; and running one whole. The notebook itself is an item, read and written by the portal's doors.
/// </summary>
internal static class NotebookEndpoints
{
    private const string Root = "/content/notebooks/{id}";
    private const int LongestCode = 1024 * 1024;

    public static void Map(WebApplication app)
    {
        app.MapGet("/content/notebooks", AboutAsync);
        app.MapGet(Root + "/session", SessionAsync);
        app.MapPost(Root + "/session", OpenAsync);
        app.MapDelete(Root + "/session", CloseAsync);
        app.MapGet(Root + "/session/cells", CellsAsync);
        app.MapPost(Root + "/session/cells", RunCellsAsync);
        app.MapPost(Root + "/session/stop", StopAsync);
        app.MapPost(Root + "/session/complete", CompleteAsync);
        app.MapGet(Root + "/runs", RunsAsync);
        app.MapPost(Root + "/runs", RunAsync);
        app.MapGet(Root + "/runs/{run:guid}", RunOfAsync);
        app.MapDelete(Root + "/runs/{run:guid}", StopRunAsync);
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    /// <summary>Whether the caller may run Python here, and if not, why.</summary>
    internal static async Task<string?> MayNotAsync(HttpContext context, CancellationToken cancellation) =>
        MayNot(context.Features.Get<RequestPrincipal>()!)
            ?? (await context.RequestServices.GetRequiredService<NotebookMachines>().SiteAsync(cancellation).ConfigureAwait(false)).Why;

    private static string? MayNot(RequestPrincipal current) =>
        current.Principal.IsAnonymous ? "Sign in to run a notebook."
            : !current.Authorization.Allows(Privilege.ContentPublishTools)
                ? "Running a notebook takes the privilege “Publish geoprocessing tools”, which lets a member run Python on this server. Ask an administrator for it."
            : null;

    private static async Task<IResult> AboutAsync(HttpContext context, INotebookStore notebooks, CancellationToken cancellation)
    {
        (NotebookOffer? offer, string? cannot) = await context.RequestServices.GetRequiredService<NotebookMachines>().SiteAsync(cancellation).ConfigureAwait(false);
        string? why = MayNot(context.Features.Get<RequestPrincipal>()!) ?? cannot;
        Principal me = context.Features.Get<RequestPrincipal>()!.Principal;
        List<object> open = [];

        if (!me.IsAnonymous)
        {
            IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();

            foreach (NotebookSession one in await notebooks.OpenAllAsync(me.Id, cancellation).ConfigureAwait(false))
            {
                // Its title only while the member may still read it: one that is no longer shared is still theirs to stop.
                (Document? item, _, _) = await NotebookAsync(context, one.Item, false, cancellation).ConfigureAwait(false);
                open.Add(new { item = one.Item, title = item?.Title, run = one.Whole ? one.Id : (Guid?)null, state = one.State });
            }
        }

        return Results.Json(new
        {
            mayRun = why is null,
            why,
            idleMinutes = offer?.IdleMinutes,
            runMinutes = offer?.RunMinutes,
            memoryMegabytes = offer?.MemoryMegabytes,
            sessions = offer?.Sessions,
            // ADR-396 §5.4: what a cell may import, to whoever may run one.
            python = why is null ? offer?.Python : null,
            packages = why is null ? offer?.Packages.Select(p => new { name = p.Name, version = p.Version }) : null,
            perMember = NotebookSettings.PerMember,
            open,
        });
    }

    /// <summary>The notebook when the caller may read it, and its content when it is asked for.</summary>
    private static async Task<(Document? Item, JsonObject? Notebook, IResult? Refused)> NotebookAsync(
        HttpContext context, string id, bool content, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();

        if (await documents.FindAsync(id, cancellation).ConfigureAwait(false) is not { } item || !Documents.IsNotebook(item.Kind)
            || !LayerAccess.Evaluate(item.Sharing, item.Owner, current.Principal, current.Authorization, item.SharedWith).IsAllowed())
        {
            return (null, null, Refuse(404, "There is no notebook here that you may open."));
        }

        if (!content)
        {
            return (item, null, null);
        }

        byte[]? bytes = await documents.ContentAsync(id, cancellation).ConfigureAwait(false);
        (JsonObject? notebook, string? why) = NotebookDocument.Read(Encoding.UTF8.GetString(bytes ?? []));
        return notebook is null ? (null, null, Refuse(409, why!)) : (item, notebook, null);
    }

    /// <summary>A session, and whether it still waits for a server to have room for it.</summary>
    private static async Task<object> SayAsync(NotebookSession session, INotebookStore notebooks, CancellationToken cancellation) =>
        Say(session, session.State == "starting" && await notebooks.WaitsAsync(session.Id, cancellation).ConfigureAwait(false));

    private static object Say(NotebookSession session, bool waits = false) => new
    {
        id = session.Id,
        state = session.State,
        waits,
        why = session.Why,
        failed = session.Failed,
        stopping = session.StopAsked,
        by = session.OwnerName,
        started = session.Created.ToUnixTimeMilliseconds(),
        ended = session.Ended?.ToUnixTimeMilliseconds(),
        task = session.Task,
        kept = session.Keep,
        parameters = session.Parameters is null ? null : JsonNode.Parse(session.Parameters),
    };

    private static object Say(NotebookCell cell) => new
    {
        sequence = cell.Sequence, cell = cell.Cell, state = cell.State, count = cell.Count, seconds = cell.Seconds, outputs = JsonNode.Parse(cell.Outputs),
    };

    private static async Task<IResult> SessionAsync(HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation)
    {
        if ((await NotebookAsync(context, id, false, cancellation).ConfigureAwait(false)).Refused is { } refused)
        {
            return refused;
        }

        Guid me = context.Features.Get<RequestPrincipal>()!.Principal.Id;
        return Results.Json(new { session = await notebooks.OpenOfAsync(id, me, cancellation).ConfigureAwait(false) is { } open
            ? await SayAsync(open, notebooks, cancellation).ConfigureAwait(false) : null });
    }

    private static async Task<IResult> OpenAsync(HttpContext context, string id, INotebookStore notebooks, JobSignal signal, CancellationToken cancellation)
    {
        if (await MayNotAsync(context, cancellation).ConfigureAwait(false) is { } not)
        {
            return Refuse(403, not);
        }

        if ((await NotebookAsync(context, id, false, cancellation).ConfigureAwait(false)).Refused is { } refused)
        {
            return refused;
        }

        Principal me = context.Features.Get<RequestPrincipal>()!.Principal;

        if (await notebooks.OpenOfAsync(id, me.Id, cancellation).ConfigureAwait(false) is { } open)
        {
            return Results.Json(new { session = await SayAsync(open, notebooks, cancellation).ConfigureAwait(false) });
        }

        if (await notebooks.OpenCountAsync(me.Id, cancellation).ConfigureAwait(false) >= NotebookSettings.PerMember)
        {
            return Refuse(409, $"You have {NotebookSettings.PerMember} notebooks running, which is as many as one member may. Stop one of them first.");
        }

        NotebookSession session = await StartAsync(context.RequestServices, id, me, TileFaces.Origin(context), whole: false, [], null, false, null, cancellation)
            .ConfigureAwait(false);
        return Results.Json(new { session = Say(session) });
    }

    /// <summary>Opens a session and wakes a server to hold it.</summary>
    internal static async Task<NotebookSession> StartAsync(
        IServiceProvider services, string item, Principal owner, string origin, bool whole, IReadOnlyList<(string Cell, string Code)> cells, string? parameters,
        bool keep, Guid? task, CancellationToken cancellation)
    {
        NotebookSession session = new(Guid.NewGuid(), item, owner.Id, owner.Name, whole, "starting", null, origin, parameters, keep, task, false, false,
            DateTimeOffset.UtcNow, null);
        await services.GetRequiredService<INotebookStore>().OpenAsync(session, cells, cancellation).ConfigureAwait(false);
        services.GetRequiredService<JobSignal>().Wake(JobKind.Notebook);
        return session;
    }

    /// <summary>The caller's open session of the notebook, or why there is none.</summary>
    private static async Task<(NotebookSession? Session, IResult? Refused)> MineAsync(
        HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation) =>
        context.Features.Get<RequestPrincipal>()!.Principal is { IsAnonymous: false } me && WebMaps.IsId(id)
            && await notebooks.OpenOfAsync(id, me.Id, cancellation).ConfigureAwait(false) is { } open
            ? (open, null)
            : (null, Refuse(409, "The notebook is not running. Start it to run its cells."));

    private static async Task<IResult> CloseAsync(HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation)
    {
        (NotebookSession? session, _) = await MineAsync(context, id, notebooks, cancellation).ConfigureAwait(false);

        if (session is not null)
        {
            await notebooks.StateAsync(session.Id, "ended", null, false, cancellation).ConfigureAwait(false);
        }

        return Results.Json(new { session = (object?)null });
    }

    /// <summary>What has changed since a version: the session and its cells. A session named that has ended is answered once more.</summary>
    private static async Task<IResult> CellsAsync(
        HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation, long after = 0, Guid? session = null)
    {
        Guid me = context.Features.Get<RequestPrincipal>()!.Principal.Id;
        NotebookSession? found = session is { } named
            ? await notebooks.FindAsync(named, cancellation).ConfigureAwait(false) is { } one && one.Owner == me && one.Item == id ? one : null
            : WebMaps.IsId(id) ? await notebooks.OpenOfAsync(id, me, cancellation).ConfigureAwait(false) : null;

        if (found is null)
        {
            return Results.Json(new { session = (object?)null, cells = Array.Empty<object>(), version = after });
        }

        IReadOnlyList<NotebookCell> cells = await notebooks.CellsAsync(found.Id, after, cancellation).ConfigureAwait(false);
        return Results.Json(new
        {
            session = await SayAsync(found, notebooks, cancellation).ConfigureAwait(false), cells = cells.Where(c => c.Cell.Length > 0).Select(Say), version = cells.Count > 0 ? cells.Max(c => c.Version) : after,
        });
    }

    private sealed record SentCell(string? Id, string? Code);

    private sealed record SentCells(SentCell[]? Cells);

    private static async Task<IResult> RunCellsAsync(HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation)
    {
        // Not whether a machine would take another notebook: this one is open, and a machine under maintenance keeps the ones it has.
        if (MayNot(context.Features.Get<RequestPrincipal>()!) is { } not)
        {
            return Refuse(403, not);
        }

        SentCells? sent = await ReadAsync<SentCells>(context, cancellation).ConfigureAwait(false);

        if (sent?.Cells is not { Length: > 0 and <= 1000 } cells || cells.Any(c => string.IsNullOrWhiteSpace(c.Id) || c.Id.Length > 128 || c.Code is null)
            || cells.Sum(c => c.Code!.Length) > LongestCode)
        {
            return Refuse(400, "Send the cells to run: {\"cells\": [{\"id\": …, \"code\": …}]}, at most 1,000 of them and 1 MB together.");
        }

        (NotebookSession? session, IResult? refused) = await MineAsync(context, id, notebooks, cancellation).ConfigureAwait(false);

        return refused
            ?? (await notebooks.QueueAsync(session!.Id, [.. cells.Select(c => (c.Id!, c.Code!))], cancellation).ConfigureAwait(false)
                ? Results.Json(new { queued = cells.Length })
                : Refuse(409, "The notebook has just stopped running. Start it again to run its cells."));
    }

    private static async Task<IResult> StopAsync(HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation)
    {
        (NotebookSession? session, IResult? refused) = await MineAsync(context, id, notebooks, cancellation).ConfigureAwait(false);

        if (session is null)
        {
            return refused!;
        }

        // Only a cell that runs is asked to stop: an asking with nothing to stop would stop the next cell.
        if ((await notebooks.CellsAsync(session.Id, 0, cancellation).ConfigureAwait(false)).Any(c => c.State is "running" or "queued"))
        {
            await notebooks.StopAsync(session.Id, true, cancellation).ConfigureAwait(false);
        }

        return Results.Json(new { stopping = true });
    }

    private sealed record SentPlace(string? Code, int At);

    /// <summary>The names that go on from a place in a cell; none when the notebook is busy or is not running.</summary>
    private static async Task<IResult> CompleteAsync(HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation)
    {
        SentPlace? sent = await ReadAsync<SentPlace>(context, cancellation).ConfigureAwait(false);

        if (sent?.Code is not { Length: <= LongestCode } code || sent.At < 0 || sent.At > code.Length)
        {
            return Refuse(400, "Send the cell and the place in it: {\"code\": …, \"at\": …}.");
        }

        object none = new { from = sent.At, names = Array.Empty<string>() };
        (NotebookSession? session, _) = await MineAsync(context, id, notebooks, cancellation).ConfigureAwait(false);

        if (session is not { State: "ready" })
        {
            return Results.Json(none);
        }

        IReadOnlyList<NotebookCell> before = await notebooks.CellsAsync(session.Id, 0, cancellation).ConfigureAwait(false);

        if (before.Any(c => c.State is "running" or "queued")
            || !await notebooks.QueueAsync(session.Id, [(string.Empty, JsonSerializer.Serialize(new { code, at = sent.At }))], cancellation).ConfigureAwait(false))
        {
            return Results.Json(none);
        }

        int last = before.Count > 0 ? before[^1].Sequence : 0;

        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100, cancellation).ConfigureAwait(false);

            if ((await notebooks.CellsAsync(session.Id, 0, cancellation).ConfigureAwait(false))
                    .FirstOrDefault(c => c.Sequence > last && c.Cell.Length == 0 && c.State == "ok") is { } answered)
            {
                return Results.Json(JsonNode.Parse(answered.Outputs)?[0]);
            }
        }

        return Results.Json(none);
    }

    // ------------------------------------------------------------------ run whole

    private static async Task<IResult> RunsAsync(HttpContext context, string id, INotebookStore notebooks, CancellationToken cancellation)
    {
        (Document? item, _, IResult? refused) = await NotebookAsync(context, id, false, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        // A run shows what its member could read, so it is theirs, the notebook's owner's and an administrator's.
        IReadOnlyList<NotebookSession> runs = await notebooks.RunsAsync(id, null, 200, cancellation).ConfigureAwait(false);
        return Results.Json(new { runs = runs.Where(r => Sees(current, r)).Take(50).Select(r => Say(r)) });
    }

    private static bool Sees(RequestPrincipal current, NotebookSession run) =>
        !current.Principal.IsAnonymous && (run.Owner == current.Principal.Id || current.Authorization.IsAdministrator);

    private sealed record SentRun(JsonObject? Parameters, bool Keep);

    private static async Task<IResult> RunAsync(HttpContext context, string id, INotebookStore notebooks, IAuditLog audit, CancellationToken cancellation)
    {
        if (await MayNotAsync(context, cancellation).ConfigureAwait(false) is { } not)
        {
            return Refuse(403, not);
        }

        SentRun? sent = await ReadAsync<SentRun>(context, cancellation).ConfigureAwait(false);
        Principal me = context.Features.Get<RequestPrincipal>()!.Principal;

        if (await notebooks.OpenCountAsync(me.Id, cancellation).ConfigureAwait(false) >= NotebookSettings.PerMember)
        {
            return Refuse(409, $"You have {NotebookSettings.PerMember} notebooks running, which is as many as one member may. Stop one of them first.");
        }

        (Document? item, JsonObject? notebook, IResult? refused) = await NotebookAsync(context, id, true, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        if ((sent?.Parameters is { } given ? NotebookDocument.ParametersRefusal(given) : null) is { } bad)
        {
            return Refuse(400, bad);
        }

        List<(string, string)> cells = NotebookDocument.Cells(notebook!, sent?.Parameters);

        if (cells.Count == 0)
        {
            return Refuse(409, "The notebook has no code to run.");
        }

        NotebookSession run = await StartAsync(context.RequestServices, id, me, TileFaces.Origin(context), whole: true, cells,
            sent?.Parameters?.ToJsonString(), sent?.Keep == true, null, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "notebook.run", id, AdminEndpoints.Detail(new { run = run.Id, title = item.Title }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        return Results.Json(new { run = Say(run) });
    }

    private static async Task<(NotebookSession? Run, IResult? Refused)> RunFoundAsync(
        HttpContext context, string id, Guid run, INotebookStore notebooks, CancellationToken cancellation) =>
        await notebooks.FindAsync(run, cancellation).ConfigureAwait(false) is { Whole: true } found && found.Item == id
            && Sees(context.Features.Get<RequestPrincipal>()!, found)
            ? (found, null)
            : (null, Refuse(404, "There is no such run of this notebook that you may see."));

    /// <summary>A run: how it went, and the notebook as it left it.</summary>
    private static async Task<IResult> RunOfAsync(HttpContext context, string id, Guid run, INotebookStore notebooks, CancellationToken cancellation)
    {
        (NotebookSession? found, IResult? refused) = await RunFoundAsync(context, id, run, notebooks, cancellation).ConfigureAwait(false);

        if (found is null)
        {
            return refused!;
        }

        // The cells as they were run, not as the notebook has them now.
        IReadOnlyList<NotebookCell> cells = await notebooks.CellsAsync(run, 0, cancellation).ConfigureAwait(false);
        return Results.Json(new
        {
            run = Say(found),
            cells = cells.Select(c => new
            {
                sequence = c.Sequence, cell = c.Cell, code = c.Code, state = c.State, count = c.Count, seconds = c.Seconds,
                outputs = NotebookDocument.Joined(JsonNode.Parse(c.Outputs) as JsonArray ?? []),
            }),
        });
    }

    private static async Task<IResult> StopRunAsync(HttpContext context, string id, Guid run, INotebookStore notebooks, CancellationToken cancellation)
    {
        (NotebookSession? found, IResult? refused) = await RunFoundAsync(context, id, run, notebooks, cancellation).ConfigureAwait(false);

        if (found is null)
        {
            return refused!;
        }

        if (found.State == "starting")
        {
            await notebooks.SkipAsync(run, cancellation).ConfigureAwait(false);
            await notebooks.StateAsync(run, "ended", "It was stopped before it began.", true, cancellation).ConfigureAwait(false);
        }
        else if (found.State == "ready")
        {
            await notebooks.StopAsync(run, true, cancellation).ConfigureAwait(false);
        }

        return Results.Json(new { stopping = true });
    }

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
}
