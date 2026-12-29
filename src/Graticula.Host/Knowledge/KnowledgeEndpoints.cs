using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Catalog.Knowledge;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Knowledge;

/// <summary>
/// The entities and relationships of knowledge graphs — ADR-388 §5.5: asked about, listed, followed and changed. What types there
/// are is the item's own content, read and written by the portal's doors.
/// </summary>
/// <remarks>
/// <b>Whoever may open the item reads all of it</b>, signed out too where it is shared with everyone, and whoever may edit the item
/// changes it. There is no finer right inside a graph.
/// </remarks>
internal static class KnowledgeEndpoints
{
    private const string Root = "/content/knowledge/{id}";
    private const int MostRows = 10000;
    private const int MostEdits = 10000;
    private const int MostIds = 2000;

    public static void Map(WebApplication app)
    {
        app.MapGet(Root, AboutAsync);
        app.MapPost(Root + "/query", AskAsync);
        app.MapGet(Root + "/entities", ListAsync);
        app.MapGet(Root + "/entities.csv", SheetAsync);
        app.MapPost(Root + "/find", FindAsync);
        app.MapPost(Root + "/neighbours", AroundAsync);
        app.MapPost(Root + "/path", WayAsync);
        app.MapPost(Root + "/edits", EditAsync);
        app.MapDelete(Root + "/types/{type}", ClearAsync);
    }

    /// <summary>Why a graph's text says no types, or null: for one that does, and for every other kind of item.</summary>
    public static string? Refusal(DocumentKind kind, string text) => Documents.IsKnowledge(kind) ? KnowledgeModel.Read(text).Why : null;

    /// <summary>
    /// Makes what is in a graph fit the types it is about to have, before they are saved: values of a property that is gone go, and
    /// a type that still has entities stays. Why it cannot, or null.
    /// </summary>
    public static async Task<string?> FitAsync(IServiceProvider services, Document item, string text, CancellationToken cancellation)
    {
        if (!Documents.IsKnowledge(item.Kind))
        {
            return null;
        }

        byte[] was = await services.GetRequiredService<IDocumentStore>().ContentAsync(item.Id, cancellation).ConfigureAwait(false) ?? [];

        try
        {
            await services.GetRequiredService<IKnowledgeStore>().FitAsync(
                item.Id, KnowledgeModel.Read(Encoding.UTF8.GetString(was)).Model ?? new KnowledgeModel([], []), KnowledgeModel.Read(text).Model!, cancellation).ConfigureAwait(false);
            return null;
        }
        catch (CypherException why)
        {
            return why.Message;
        }
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    private sealed record Caller(Document Item, KnowledgeModel Model, byte[] Content, bool Edits, string Me);

    /// <summary>Does something with a graph the caller may open; what is wrong with what they asked is said to them.</summary>
    private static async Task<IResult> WithAsync(HttpContext context, string id, bool edits, Func<Caller, IKnowledgeStore, JsonObject, Task<IResult>> act, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();

        if (!WebMaps.IsId(id) || await documents.FindAsync(id, cancellation).ConfigureAwait(false) is not { } item || !Documents.IsKnowledge(item.Kind)
            || !LayerAccess.Evaluate(item.Sharing, item.Owner, current.Principal, current.Authorization, item.SharedWith).IsAllowed())
        {
            return Refuse(404, "There is no knowledge graph here that you may open.");
        }

        bool may = !current.Principal.IsAnonymous
            && (LayerAccess.MayManage(item.Owner, current.Principal, current.Authorization) || LayerAccess.GroupConfersEditing(item.Sharing, current.Authorization, item.SharedWith));

        if (edits && !may)
        {
            return Refuse(current.Principal.IsAnonymous ? 401 : 403, "You may read this graph and not change it.");
        }

        byte[] content = await documents.ContentAsync(id, cancellation).ConfigureAwait(false) ?? [];
        (KnowledgeModel? model, string? why) = KnowledgeModel.Read(Encoding.UTF8.GetString(content));

        if (model is null)
        {
            return Refuse(409, $"The graph's types cannot be read: {why}");
        }

        JsonObject sent = [];

        if (HttpMethods.IsPost(context.Request.Method))
        {
            try
            {
                sent = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellation).ConfigureAwait(false) as JsonObject ?? throw new JsonException();
            }
            catch (JsonException)
            {
                return Refuse(400, "What was sent is not a JSON object.");
            }
        }

        try
        {
            return await act(new Caller(item, model, content, may, current.Principal.Name), context.RequestServices.GetRequiredService<IKnowledgeStore>(), sent).ConfigureAwait(false);
        }
        catch (KnowledgeConflictException changed)
        {
            return Refuse(409, changed.Message);
        }
        catch (CypherException wrong)
        {
            return Refuse(400, wrong.Message);
        }
    }

    // ------------------------------------------------------------------ what is said and what is read

    private static object Say(KnowledgeEntity e) => new
    {
        id = e.Id, type = e.Type, properties = e.Properties, version = e.Version,
        createdBy = e.CreatedBy, created = e.Created.ToUnixTimeMilliseconds(), changedBy = e.ChangedBy, changed = e.Changed.ToUnixTimeMilliseconds(),
    };

    private static object Say(KnowledgeRelation r) => new
    {
        id = r.Id, type = r.Type, from = r.From, to = r.To, properties = r.Properties, version = r.Version,
        createdBy = r.CreatedBy, created = r.Created.ToUnixTimeMilliseconds(), changedBy = r.ChangedBy, changed = r.Changed.ToUnixTimeMilliseconds(),
    };

    private static IResult Say(KnowledgePart part) => Results.Json(new { entities = part.Entities.Select(Say), relationships = part.Relations.Select(Say), more = part.More });

    private static string? Text(JsonObject of, string name) => of[name] is null ? null
        : of[name] is JsonValue v && v.TryGetValue(out string? s) ? (s.Length == 0 ? null : s) : throw new CypherException($"“{name}” is a text.");

    private static int Count(JsonObject of, string name, int otherwise, int most) => of[name] is null ? otherwise
        : of[name] is JsonValue v && v.TryGetValue(out int n) && n >= 0 ? Math.Min(n, most) : throw new CypherException($"“{name}” is a whole number.");

    private static Guid Id(JsonNode? of, string name) =>
        of is JsonValue v && v.TryGetValue(out string? s) && Guid.TryParse(s, out Guid id) ? id : throw new CypherException($"“{name}” is the id of an entity or a relationship.");

    private static JsonArray All(JsonObject of, string name) => of[name] switch
    {
        null => [],
        JsonArray list => list,
        _ => throw new CypherException($"“{name}” is a list."),
    };

    private static IReadOnlyList<Guid> Ids(JsonObject of, string name, int most = MostIds) =>
        All(of, name) is { } list && list.Count <= most ? [.. list.Select(x => Id(x, name)).Distinct()] : throw new CypherException($"“{name}” has at most {most.ToString("N0", CultureInfo.InvariantCulture)}.");

    private static List<JsonObject> Objects(JsonObject of, string name) => [.. All(of, name).Select(x => x as JsonObject ?? throw new CypherException($"“{name}” is a list of objects."))];

    private static JsonObject Values(JsonObject of) => of["properties"] switch
    {
        null => [],
        JsonObject values => values,
        _ => throw new CypherException("“properties” is an object."),
    };

    private static KnowledgeEnd End(JsonObject of, string name) => of[name] switch
    {
        JsonValue v when v.TryGetValue(out string? id) => new KnowledgeEnd(id),
        JsonObject by => new KnowledgeEnd(null, Text(by, "type") ?? throw new CypherException($"“{name}” needs a type."), by["key"] switch
        {
            JsonValue key => key.TryGetValue(out string? s) ? s : key.ToJsonString(),
            _ => throw new CypherException($"“{name}” needs a key."),
        }),
        _ => throw new CypherException($"“{name}” is an entity: its id, what it is called beside it, or its type and key."),
    };

    // ------------------------------------------------------------------ reading

    private static Task<IResult> AboutAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, async (caller, store, _) =>
    {
        (IReadOnlyDictionary<string, long> entities, IReadOnlyDictionary<string, long> relations) = await store.CountsAsync(id, cancellation).ConfigureAwait(false);
        return Results.Json(new
        {
            item = new { id = caller.Item.Id, title = caller.Item.Title, owner = caller.Item.OwnerName },
            edits = caller.Edits,
            graph = caller.Content.Length == 0 ? new JsonObject() : JsonNode.Parse(caller.Content),
            entities,
            relationships = relations,
        });
    }, cancellation);

    /// <summary>
    /// Half of the turns there are for questions. Whoever has not signed in takes one of these first, so that a public graph's
    /// visitors never have all of the turns the members wait for.
    /// </summary>
    private static readonly SemaphoreSlim Visitors = new(2);

    private static async Task<T> InTurnAsync<T>(HttpContext context, Func<Task<T>> ask, CancellationToken cancellation)
    {
        if (!context.Features.Get<RequestPrincipal>()!.Principal.IsAnonymous)
        {
            return await ask().ConfigureAwait(false);
        }

        if (!await Visitors.WaitAsync(TimeSpan.FromSeconds(10), cancellation).ConfigureAwait(false))
        {
            throw new CypherException("Too many questions are being answered at this moment. Ask again shortly.");
        }

        try
        {
            return await ask().ConfigureAwait(false);
        }
        finally
        {
            Visitors.Release();
        }
    }

    private static Task<IResult> AskAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, async (caller, store, sent) =>
    {
        Stopwatch since = Stopwatch.StartNew();
        CypherQuery query = CypherQuery.Parse(Text(sent, "query") ?? throw new CypherException("Write a question in “query”."));
        Dictionary<string, JsonNode?> given = sent["parameters"] switch
        {
            null => [],
            JsonObject values => values.ToDictionary(p => p.Key, p => p.Value),
            _ => throw new CypherException("“parameters” is an object."),
        };
        KnowledgeAnswer answer = await InTurnAsync(context, () => store.AskAsync(id, query, given, Math.Max(1, Count(sent, "limit", 1000, MostRows)), cancellation), cancellation).ConfigureAwait(false);
        return Results.Json(new { columns = answer.Names, rows = answer.Rows, more = answer.More, notes = caller.Model.Unknown(query), milliseconds = since.ElapsedMilliseconds });
    }, cancellation);

    private static Task<IResult> ListAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, async (caller, store, _) =>
    {
        string? Said(string name) => context.Request.Query[name].ToString() is { Length: > 0 } value ? value : null;
        return Say(await store.ListAsync(
            id, Said("type"), Said("text"), Said("order"), Said("down") == "true", int.TryParse(Said("skip"), out int skip) ? Math.Clamp(skip, 0, 10_000_000) : 0,
            int.TryParse(Said("take"), out int take) ? Math.Clamp(take, 1, 1000) : 100,
            caller.Model.Entities.Where(t => (t.Title ?? t.Key) is not null).ToDictionary(t => t.Name, t => (t.Title ?? t.Key)!), cancellation).ConfigureAwait(false));
    }, cancellation);

    private static Task<IResult> FindAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, async (_, store, sent) =>
        Say(await store.FindAsync(id, Ids(sent, "ids"), cancellation).ConfigureAwait(false)), cancellation);

    /// <summary>
    /// Every entity of a type as a table, written as it is read, so that there is no number it stops at. Its columns are the names
    /// the properties have in questions.
    /// </summary>
    private static Task<IResult> SheetAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, (caller, store, _) =>
    {
        string? Said(string name) => context.Request.Query[name].ToString() is { Length: > 0 } value ? value : null;
        KnowledgeEntityType type = caller.Model.Entities.FirstOrDefault(t => t.Name == Said("type")) ?? throw new CypherException("Say in “type” which entities.");
        Dictionary<string, string> titles = (type.Title ?? type.Key) is { } called ? new() { [type.Name] = called } : [];

        return Task.FromResult(Results.Stream(
            body => InTurnAsync(context, async () =>
            {
                await using StreamWriter to = new(body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 1 << 16, leaveOpen: true);
                await to.WriteAsync(string.Join(',', type.Properties.Select(p => Cell(p.Name))) + "\r\n").ConfigureAwait(false);

                await foreach (KnowledgeEntity e in store.AllAsync(id, type.Name, Said("text"), Said("order"), Said("down") == "true", titles, cancellation).ConfigureAwait(false))
                {
                    await to.WriteAsync(string.Join(',', type.Properties.Select(p => Cell(e.Properties[p.Name]))) + "\r\n").ConfigureAwait(false);
                }

                return true;
            }, cancellation),
            "text/csv; charset=utf-8", $"{type.Name}.csv"));
    }, cancellation);

    /// <summary>A value in a table. What a spreadsheet would read as a formula is kept a text, and a place goes without its box.</summary>
    private static string Cell(JsonNode? value)
    {
        string text;

        if (value is JsonValue v && v.TryGetValue(out string? s))
        {
            text = s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + s : s;
        }
        else if (value is JsonObject place)
        {
            JsonObject shape = place.DeepClone().AsObject();
            shape.Remove("bbox");
            text = shape.ToJsonString();
        }
        else
        {
            text = value?.ToJsonString() ?? string.Empty;
        }

        return text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static Task<IResult> AroundAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, async (_, store, sent) =>
    {
        IReadOnlyList<Guid> ids = Ids(sent, "ids");
        KnowledgePart part = await store.AroundAsync(
            id, ids, Text(sent, "type"), Math.Max(1, Count(sent, "take", 200, MostRows)), cancellation, sent["without"] is null ? null : Ids(sent, "without")).ConfigureAwait(false);
        return Results.Json(new
        {
            entities = part.Entities.Select(Say),
            relationships = part.Relations.Select(Say),
            more = part.More,
            // How many there are of each type and way, of one entity: a list that stops short still says of how many it is part.
            ties = ids.Count == 1 ? (await store.TiesAsync(id, ids[0], cancellation).ConfigureAwait(false)).Select(t => new { type = t.Type, @out = t.Out, count = t.Count }) : null,
        });
    }, cancellation);

    private static Task<IResult> WayAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, false, async (_, store, sent) =>
        await InTurnAsync(context, () => store.WayAsync(id, Id(sent["from"], "from"), Id(sent["to"], "to"), Math.Max(1, Count(sent, "most", 6, 20)), cancellation), cancellation).ConfigureAwait(false) is { } way
            ? Say(way) : Results.Json(new { entities = Array.Empty<object>(), relationships = Array.Empty<object>(), more = false }), cancellation);

    // ------------------------------------------------------------------ changing

    private static Task<IResult> EditAsync(HttpContext context, string id, CancellationToken cancellation) => WithAsync(context, id, true, async (caller, store, sent) =>
    {
        KnowledgeChange Change(JsonObject of) => new(Id(of["id"], "id"), Values(of), of["version"] switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out long version) => version,
            _ => throw new CypherException("“version” is a whole number."),
        });

        string Type(JsonObject of) => Text(of, "type") ?? throw new CypherException("Each needs a type.");

        JsonObject Part(string name) => sent[name] switch
        {
            null => [],
            JsonObject part => part,
            _ => throw new CypherException($"“{name}” is an object with entities and relationships."),
        };

        (JsonObject adds, JsonObject updates, JsonObject deletes) = (Part("adds"), Part("updates"), Part("deletes"));
        KnowledgeEdits edits = new(
            [.. Objects(adds, "entities").Select(e => new KnowledgeNewEntity(Text(e, "ref"), Type(e), Values(e)))],
            [.. Objects(adds, "relationships").Select(r => new KnowledgeNewRelation(Type(r), End(r, "from"), End(r, "to"), Values(r)))],
            [.. Objects(updates, "entities").Select(Change)],
            [.. Objects(updates, "relationships").Select(Change)],
            Ids(deletes, "entities", MostEdits), Ids(deletes, "relationships", MostEdits),
            sent["match"] is JsonValue m && m.TryGetValue(out bool match) && match);
        int count = edits.AddEntities.Count + edits.AddRelations.Count + edits.ChangeEntities.Count + edits.ChangeRelations.Count + edits.RemoveEntities.Count + edits.RemoveRelations.Count;

        if (count > MostEdits)
        {
            return Refuse(413, $"At most {MostEdits.ToString("N0", CultureInfo.InvariantCulture)} things are changed at once.");
        }

        KnowledgeEdited done = count == 0 ? new KnowledgeEdited([], [], 0, 0, 0) : await store.EditAsync(id, caller.Model, edits, caller.Me, cancellation).ConfigureAwait(false);
        return Results.Json(new { entities = done.Entities, relationships = done.Relations, added = done.Added, changed = done.Changed, removed = done.Removed });
    }, cancellation);

    private static Task<IResult> ClearAsync(HttpContext context, string id, string type, CancellationToken cancellation) => WithAsync(context, id, true, async (_, store, _) =>
        Results.Json(new { removed = await store.ClearAsync(id, type, context.Request.Query["of"] == "relationships", cancellation).ConfigureAwait(false) }), cancellation);
}
