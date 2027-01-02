using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Host.Runs;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Quality;

/// <summary>What the portal's doors do with a data quality check when it is saved — ADR-403 §5.1.</summary>
internal static class QualityDesk
{
    /// <summary>The hash a check's content is known by.</summary>
    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Why a text is not a check, or null: for one, and for every other kind.</summary>
    public static string? Refusal(DocumentKind kind, string text) => Documents.IsQuality(kind) ? QualityDefinition.Read(text).Why : null;

    /// <summary>Remembers who saved a check, with whose rights it is then run, and when it is run next. Nobody, when a synchronisation wrote it.</summary>
    public static async Task SavedAsync(HttpContext context, Document item, byte[] content, CancellationToken cancellation)
    {
        if (Documents.IsQuality(item.Kind) && !context.Items.ContainsKey(Authentication.SynchronisingKey)
            && context.Features.Get<RequestPrincipal>()?.Principal is { IsAnonymous: false } me)
        {
            DateTimeOffset? next = QualityDefinition.Read(Encoding.UTF8.GetString(content)).Check?.Schedule?.NextAfter(DateTimeOffset.UtcNow);
            await context.RequestServices.GetRequiredService<QualityStore>().SavedAsync(item.Id, me.Id, Hash(content), next, cancellation).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The runs of data quality checks — ADR-403 §5.5. The check itself is an item, read and written by the portal's doors, and its findings
/// are read and changed through the layer they are in.
/// </summary>
internal static class QualityEndpoints
{
    private const string Root = "/content/quality/{id}";

    /// <summary>The most faults a rule that is tried out shows.</summary>
    private const int MostTried = 100;

    public static void Map(WebApplication app)
    {
        app.MapGet(Root, AboutAsync);
        app.MapGet(Root + "/runs", RunsAsync);
        app.MapGet(Root + "/people", PeopleAsync);
        app.MapPost(Root + "/run", RunAsync);
        app.MapPost(Root + "/try", TryAsync);
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    /// <summary>A check the caller may open, and whether they may change it; or why not.</summary>
    private static async Task<(Document? Item, bool Edits, IResult? Refused)> ItemAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return (null, false, Refuse(401, "Sign in to see what a data quality check found."));
        }

        return !WebMaps.IsId(id) || await context.RequestServices.GetRequiredService<IDocumentStore>().FindAsync(id, cancellation).ConfigureAwait(false) is not { } item
            || !Documents.IsQuality(item.Kind) || !LayerAccess.Evaluate(item.Sharing, item.Owner, current.Principal, current.Authorization, item.SharedWith).IsAllowed()
            ? (null, false, Refuse(404, "There is no data quality check here that you may open."))
            : (item, LayerAccess.MayManage(item.Owner, current.Principal, current.Authorization)
                || LayerAccess.GroupConfersEditing(item.Sharing, current.Authorization, item.SharedWith), null);
    }

    private static object Say(ItemRun run) => new
    {
        id = run.Id,
        state = run.State,
        by = run.By,
        created = run.Created.ToUnixTimeMilliseconds(),
        started = run.Started?.ToUnixTimeMilliseconds(),
        ended = run.Ended?.ToUnixTimeMilliseconds(),
        why = run.Why,
        rules = run.Results,
    };

    private static async Task<IResult> AboutAsync(HttpContext context, string id, QualityStore store, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        byte[] content = await context.RequestServices.GetRequiredService<IDocumentStore>().ContentAsync(id, cancellation).ConfigureAwait(false) ?? [];
        (string Name, DateTimeOffset? Next)? author = await store.AuthorAsync(id, QualityDesk.Hash(content), cancellation).ConfigureAwait(false);
        IReadOnlyList<ItemRun> last = await store.RunsAsync(id, 1, cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            id = item.Id,
            title = item.Title,
            owner = item.OwnerName,
            edits,
            me = context.Features.Get<RequestPrincipal>()!.Principal.Name,
            runsAs = author?.Name,
            next = author?.Next?.ToUnixTimeMilliseconds(),
            check = JsonNode.Parse(content.Length == 0 ? "{}" : Encoding.UTF8.GetString(content)),
            last = last.Count == 0 ? null : Say(last[0]),
        });
    }

    private static async Task<IResult> RunsAsync(HttpContext context, string id, QualityStore store, CancellationToken cancellation)
    {
        (Document? item, _, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);
        return item is null ? refused! : Results.Json(new { runs = (await store.RunsAsync(id, QualityStore.MostRuns, cancellation).ConfigureAwait(false)).Select(Say) });
    }

    /// <summary>The members of the organisation whose name holds what is typed: whom findings may be given to.</summary>
    private static async Task<IResult> PeopleAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null || !edits || context.Features.Get<RequestPrincipal>()!.Authorization.IsOutsider)
        {
            return refused ?? Refuse(403, "Only whoever may change this check may choose whom its findings are given to.");
        }

        MemberPage page = await context.RequestServices.GetRequiredService<IMemberDirectory>()
            .SearchMembersAsync(new MemberQuery(context.Request.Query["q"].ToString().Trim(), Disabled: false, Count: 20), cancellation).ConfigureAwait(false);
        return Results.Json(new { members = page.Members.Select(m => new { name = m.Member.Name, title = m.Member.DisplayName }) });
    }

    private static async Task<IResult> RunAsync(HttpContext context, string id, QualityStore store, QualityRunner runner, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            return refused!;
        }

        if (!edits)
        {
            return Refuse(403, "Only whoever may change this check may run it.");
        }

        Guid run = await store.AskAsync(id, context.Features.Get<RequestPrincipal>()!.Principal.Name, cancellation).ConfigureAwait(false);
        runner.Wake();
        return Results.Json(new { run }, statusCode: 202);
    }

    /// <summary>Tries one rule out as it is being written, with the caller's own rights, and keeps nothing.</summary>
    private static async Task<IResult> TryAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (Document? item, bool edits, IResult? refused) = await ItemAsync(context, id, cancellation).ConfigureAwait(false);

        if (item is null || !edits)
        {
            return refused ?? Refuse(403, "Only whoever may change this check may try its rules.");
        }

        JsonNode? rule;

        try
        {
            rule = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellation).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Refuse(400, "A rule is JSON.");
        }

        (QualityDefinition? check, string? why) = QualityDefinition.Read(new JsonObject { ["rules"] = new JsonArray(rule?.DeepClone()) }.ToJsonString());

        if (check is null)
        {
            return Refuse(400, why!);
        }

        try
        {
            QualityLook look = new(context.RequestServices, context.Features.Get<RequestPrincipal>()!);

            if (context.Request.Query["only"] == "conditions")
            {
                await look.ConditionsAsync(check.Rules[0], cancellation).ConfigureAwait(false);
                return Results.Json(new { @checked = 0L, more = false, faults = Array.Empty<object>() });
            }

            QualityLooked looked = await look.LookAsync(check.Rules[0], MostTried, cancellation).ConfigureAwait(false);
            return Results.Json(new
            {
                @checked = looked.Checked,
                more = looked.More,
                wkid = looked.Srid,
                faults = looked.Faults.Select(f => new { feature = f.Feature, other = f.Other, value = f.Value, x = f.Place?.X, y = f.Place?.Y }),
            });
        }
        catch (QualityException wrong)
        {
            return Results.Json(new { error = new { code = 400, message = wrong.Message, at = wrong.At, details = Array.Empty<string>() } }, statusCode: 400);
        }
    }
}
