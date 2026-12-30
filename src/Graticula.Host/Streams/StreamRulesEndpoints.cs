using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Streams;

/// <summary>
/// What a stream does with what it receives, as its owner sets it — ADR-381 §5.1.
/// </summary>
/// <remarks>
/// <b>Its owner's and an administrator's, and nobody else's</b>: the rules name addresses and layers a reader of the stream need
/// not know. A secret is taken and never given back; the answer says only that there is one.
/// </remarks>
internal static class StreamRulesEndpoints
{
    /// <summary>The most entries of an answer shown while a feed is set up.</summary>
    private const int Shown = 5;

    /// <summary>Tries at once on a node: each may take thirty seconds of a connection.</summary>
    private static readonly SemaphoreSlim Trying = new(8, 8);

    /// <summary>Maps the doors.</summary>
    /// <param name="app">The routes.</param>
    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/content/streams/{id}/rules", ReadAsync);
        app.MapPut("/content/streams/{id}/rules", SaveAsync);
        app.MapDelete("/content/streams/{id}/rules", DeleteAsync);
        app.MapGet("/content/streams/{id}/alerts", AlertsAsync);
        app.MapPost("/content/streams/try-feed", TryAsync);
    }

    /// <summary>What saving sends.</summary>
    /// <param name="Rules">The rules.</param>
    /// <param name="FeedSecret">The feed's secret; null to keep the one there is, empty for none.</param>
    /// <param name="WebhookSecret">What deliveries are signed with; null to keep, empty for none.</param>
    /// <param name="Version">The version these were made from; null to save whatever was saved since.</param>
    /// <param name="Check">Only say whether they could be saved, and what fields the stream would have.</param>
    internal sealed record SaveRequest(StreamRules? Rules, string? FeedSecret, string? WebhookSecret, long? Version, bool Check = false);

    /// <summary>What trying a feed sends.</summary>
    /// <param name="Feed">The feed.</param>
    /// <param name="FeedSecret">Its secret; null for the stream's own.</param>
    /// <param name="Stream">The stream it is for, or null when there is none yet.</param>
    internal sealed record TryRequest(StreamFeed? Feed, string? FeedSecret, string? Stream);

    private static IResult Error(int code, string message) =>
        Results.Json(new { error = new { code, message, details = Array.Empty<string>() } }, statusCode: code);

    private static IResult Error(StreamFault fault) =>
        Results.Json(new { error = new { code = 400, message = fault.Message, details = Array.Empty<string>(), part = fault.Part, row = fault.Row, field = fault.Field } }, statusCode: 400);

    /// <summary>The stream when this caller may manage it, or the answer that they may not.</summary>
    private static async Task<(Document? Stream, StreamDefinition? Definition, IResult? Refused)> ManagedAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return (null, null, Error(401, "Sign in to see what a stream does with what it receives."));
        }

        string lower = (id ?? string.Empty).ToLowerInvariant();
        Document? stream = WebMaps.IsId(lower) ? await documents.FindAsync(lower, cancellation).ConfigureAwait(false) : null;

        if (stream is null || !Documents.IsStreamService(stream.Kind)
            || !LayerAccess.Evaluate(stream.Sharing, stream.Owner, current.Principal, current.Authorization, stream.SharedWith).IsAllowed())
        {
            return (null, null, Error(404, "There is no such stream."));
        }

        if (!LayerAccess.MayManage(stream.Owner, current.Principal, current.Authorization))
        {
            return (null, null, Error(403, $"What '{stream.Title}' does with what it receives is its owner's to see and change."));
        }

        byte[]? content = await documents.ContentAsync(stream.Id, cancellation).ConfigureAwait(false);
        return content is not null && StreamDefinition.FromUtf8(content) is { } definition ? (stream, definition, null)
            : (null, null, Error(404, "There is no such stream."));
    }

    private static JsonObject Answer(StreamRulesRow? row, StreamDefinition definition, SecretProtector protector)
    {
        StreamSecrets secrets = StreamSecrets.Of(row, protector);
        JsonObject answer = new()
        {
            ["rules"] = JsonNode.Parse((row?.Rules ?? new StreamRules()).ToJson()),
            ["version"] = row?.Version ?? 0,
            ["feedSecretSet"] = secrets.Feed is not null,
            ["webhookSecretSet"] = secrets.Webhook is not null,
            ["status"] = row?.Feed.DeepClone() ?? new JsonObject(),
            ["definition"] = JsonNode.Parse(definition.ToUtf8()),
        };

        if (row is { Next: { } next, Rules.Feed: not null })
        {
            answer["nextRead"] = next.ToUnixTimeMilliseconds();
        }

        return answer;
    }

    private static async Task<IResult> ReadAsync(
        HttpContext context, string id, StreamRulesStore store, SecretProtector protector, CancellationToken cancellation)
    {
        (Document? stream, StreamDefinition? definition, IResult? refused) = await ManagedAsync(context, id, cancellation).ConfigureAwait(false);
        return refused ?? Results.Json(Answer(await store.FindAsync(Guid.Parse(stream!.Id), cancellation).ConfigureAwait(false), definition!, protector));
    }

    private static async Task<IResult> SaveAsync(
        HttpContext context, string id, SaveRequest request, StreamRulesStore store, IDocumentStore documents, IProjector projector, SecretProtector protector,
        HostSettings settings, IAuditLog audit, CancellationToken cancellation)
    {
        (Document? stream, StreamDefinition? definition, IResult? refused) = await ManagedAsync(context, id, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            return refused;
        }

        if (request?.Rules is null)
        {
            return Error(400, "Send the rules as 'rules'.");
        }

        Guid key = Guid.Parse(stream!.Id);
        StreamRulesRow? before = await store.FindAsync(key, cancellation).ConfigureAwait(false);

        if (request.Version is { } from && from != (before?.Version ?? 0))
        {
            return Error(409, "Somebody saved this stream's rules since you opened them.");
        }

        if (StreamRules.Tidy(request.Rules, definition!, out StreamRules rules, out StreamDefinition with) is { } wrong)
        {
            return Error(wrong);
        }

        StreamSecrets held = StreamSecrets.Of(before, protector);

        if (rules.Feed is { } feed)
        {
            if (KeptElsewhere(request.FeedSecret, before?.Rules.Feed, feed, held.Feed) is { } elsewhere)
            {
                return Error(new StreamFault(elsewhere, "feed", null, "secret"));
            }

            if (StreamFeedReader.Check(feed, Kept(request.FeedSecret, held.Feed), settings.FeedsAllowPrivate, out _) is { } unread)
            {
                return Error(new StreamFault("The feed: " + unread, "feed", null, Asks(feed, Kept(request.FeedSecret, held.Feed))));
            }

            if (feed.Wkid is { } wkid && !await projector.KnowsAsync(wkid, cancellation).ConfigureAwait(false))
            {
                return Error(new StreamFault($"The feed: {wkid} is not a spatial reference this server knows.", "feed", null, "wkid"));
            }
        }

        if (await LayersAsync(context.RequestServices, stream, with, rules, settings, cancellation).ConfigureAwait(false) is { } unusable)
        {
            return Error(unusable);
        }

        if (request.Check)
        {
            return Results.Json(new JsonObject { ["definition"] = JsonNode.Parse(with.ToUtf8()) });
        }

        StreamSecrets secrets = new(
            rules.Feed is null ? null : Kept(request.FeedSecret, held.Feed),
            rules.Alerts!.Any(a => a.Webhook is not null) ? Kept(request.WebhookSecret, held.Webhook) : null);

        if (rules.Empty)
        {
            await store.DeleteAsync(key, cancellation).ConfigureAwait(false);
        }
        else
        {
            // The fields first: rules whose fields the stream has not got yet would stop it, and fields no rule fills stop nothing.
            if (with.Fields.Count != definition!.Fields.Count)
            {
                await documents.ReplaceAsync(stream.Id, stream.FileName ?? "stream.json", Documents.StreamServiceKind, with.ToUtf8(), cancellation).ConfigureAwait(false);
            }

            byte[]? sealedSecrets = secrets.Seal(protector);
            await store.SaveAsync(key, rules, TileFaces.Origin(context), sealedSecrets, sealedSecrets is null ? null : protector.KeyVersion, cancellation).ConfigureAwait(false);
        }

        await AdminEndpoints.AuditAsync(context, audit, "stream.rules", stream.Id, AdminEndpoints.Detail(new
        {
            feed = rules.Feed is { } f ? new Uri(f.Url.Replace(StreamFeed.SecretMark, "secret", StringComparison.Ordinal)).Host : null,
            condition = rules.Keep is not null,
            places = rules.Tags!.Count,
            computed = rules.Calculate!.Count,
            alerts = rules.Alerts!.Count,
            history = rules.History?.Layer.Service,
        }), succeeded: true, cancellation).ConfigureAwait(false);

        return Results.Json(Answer(await store.FindAsync(key, cancellation).ConfigureAwait(false), with, protector));
    }

    /// <summary>What a feed that cannot be read lacks: its secret where it sends one and has none, else its address.</summary>
    private static string Asks(StreamFeed feed, string? secret) =>
        secret is null && (feed.HeaderName is not null || feed.Url.Contains(StreamFeed.SecretMark, StringComparison.Ordinal)
            || feed.Message?.Contains(StreamFeed.SecretMark, StringComparison.Ordinal) == true) ? "secret" : "url";

    private static string? Kept(string? sent, string? held) => sent is null ? held : sent.Length == 0 ? null : sent;

    /// <summary>
    /// Why a kept secret may not go to the address now named, or null when it may: an administrator who may change the address
    /// would otherwise read, at an address of their own, a secret nobody showed them.
    /// </summary>
    private static string? KeptElsewhere(string? sent, StreamFeed? before, StreamFeed now, string? held) =>
        sent is null && held is not null && (before is null || !string.Equals(Place(before), Place(now), StringComparison.OrdinalIgnoreCase))
            ? "The feed's address is on another server now, and its secret is not sent there unless you enter it again." : null;

    private static string? Place(StreamFeed feed) =>
        Uri.TryCreate(feed.Url.Replace(StreamFeed.SecretMark, "secret", StringComparison.Ordinal), UriKind.Absolute, out Uri? url) ? url.Scheme + "://" + url.Authority : feed.Url;

    /// <summary>Whether the stream's owner may use the layers the rules name, and the addresses alerts go to may be posted to.</summary>
    private static async Task<StreamFault?> LayersAsync(
        IServiceProvider services, Document stream, StreamDefinition definition, StreamRules rules, HostSettings settings, CancellationToken cancellation)
    {
        foreach ((int row, StreamAlertRule alert) in rules.Alerts!.Index())
        {
            if (alert.Webhook is not null && !WebhookTargets.TryCheck(alert.Webhook, settings.WebhooksAllowPrivate, out _, out string? refused))
            {
                return new StreamFault($"The alert '{alert.Name}': {refused}", "alerts", row, "webhook");
            }
        }

        List<(StreamLatest Layer, bool Edit, string? Field, string About, string Part, int? Row, string Input)> named =
        [
            .. rules.Tags!.Select((t, i) => (t.Layer, false, (string?)t.From, $"The place written to '{t.Field}'", "tags", (int?)i, "service")),
            .. rules.Alerts!.Index().Where(a => a.Item.Areal).Select(a => (a.Item.Area!, false, a.Item.AreaName, $"The alert '{a.Item.Name}'", "alerts", (int?)a.Index, "service")),
            .. rules.Alerts!.Index().Where(a => a.Item.Layer is not null).Select(a => (a.Item.Layer!, true, (string?)null, $"The alert '{a.Item.Name}'", "alerts", (int?)a.Index, "to")),
        ];

        if (rules.History is { } history)
        {
            named.Add((history.Layer, true, history.Days is null ? null : definition.StartTimeField, "The history", "history", null, "to"));
        }

        if (named.Count == 0)
        {
            return null;
        }

        if (await StreamLayers.OwnerAsync(services, stream, cancellation).ConfigureAwait(false) is not { } owner)
        {
            return new StreamFault("The stream's owner is disabled, and its rules use layers as its owner does.");
        }

        foreach ((StreamLatest named_, bool edit, string? field, string about, string part, int? row, string input) in named)
        {
            StreamFault At(string why, string? where = null) => new($"{about}: {why}", part, row, where ?? input);
            (PublishedLayer? layer, string? refused) = await StreamLayers.FindAsync(services, owner, named_, edit, cancellation).ConfigureAwait(false);

            if (layer is null)
            {
                return At(refused!);
            }

            if (!edit && StreamLayers.NotPolygons(layer, named_) is { } not)
            {
                return At(not);
            }

            if (edit && layer.GeometryType is { } kind && !Fits(definition, kind))
            {
                return At($"'{named_.Service}' layer {named_.Layer} does not hold the stream's kind of shape.");
            }

            (_, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);

            if (field is not null && !described.Fields.Any(f => string.Equals(f.Name, field, StringComparison.OrdinalIgnoreCase)))
            {
                return At($"'{named_.Service}' layer {named_.Layer} has no field '{field}'.", edit ? null : "from");
            }

            if (edit && !described.Fields.Any(f => definition.Field(f.Name) is not null || StreamAlerts.Columns.Contains(f.Name, StringComparer.OrdinalIgnoreCase)))
            {
                return At($"'{named_.Service}' layer {named_.Layer} has none of the stream's fields, so its rows would be empty.");
            }
        }

        return null;
    }

    private static bool Fits(StreamDefinition definition, GeometryKind kind) => definition.Accepts(kind);

    private static async Task<IResult> DeleteAsync(HttpContext context, string id, StreamRulesStore store, IAuditLog audit, CancellationToken cancellation)
    {
        (Document? stream, _, IResult? refused) = await ManagedAsync(context, id, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            return refused;
        }

        if (await store.DeleteAsync(Guid.Parse(stream!.Id), cancellation).ConfigureAwait(false))
        {
            await AdminEndpoints.AuditAsync(context, audit, "stream.rules", stream.Id, AdminEndpoints.Detail(new { removed = true }), succeeded: true, cancellation).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> AlertsAsync(
        HttpContext context, string id, long? before, int? num, StreamRulesStore store, CancellationToken cancellation)
    {
        (Document? stream, _, IResult? refused) = await ManagedAsync(context, id, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            return refused;
        }

        int most = Math.Clamp(num ?? 50, 1, 500);
        List<StreamAlertRow> rows = await store.AlertsAsync(Guid.Parse(stream!.Id), before, most + 1, cancellation).ConfigureAwait(false);
        return Results.Json(new JsonObject
        {
            ["more"] = rows.Count > most,
            ["alerts"] = new JsonArray([.. rows.Take(most).Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a.Id,
                ["name"] = a.Name,
                ["when"] = a.Kind,
                ["track"] = a.Track,
                ["area"] = a.Area,
                ["raisedAt"] = a.Raised.ToUnixTimeMilliseconds(),
                ["observedAt"] = a.Observed?.ToUnixTimeMilliseconds(),
                ["x"] = a.Detail["x"]?.DeepClone(),
                ["y"] = a.Detail["y"]?.DeepClone(),
                ["attributes"] = a.Detail["attributes"]?.DeepClone(),
                ["delivery"] = a.Delivery,
                ["attempts"] = a.Attempts,
                ["error"] = a.Error,
            })]),
        });
    }

    /// <summary>Reads an address once and says what a stream of it would be, or what this stream would make of it.</summary>
    private static async Task<IResult> TryAsync(
        HttpContext context, TryRequest request, StreamRulesStore store, StreamFeedReader reader, SecretProtector protector, HostSettings settings, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentCreate).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (request?.Feed is not { Url.Length: > 0 } sent)
        {
            return Error(400, "Enter the address to read.");
        }

        StreamDefinition? definition = null;
        StreamRulesRow? row = null;

        if (request.Stream is { Length: > 0 } id)
        {
            (Document? stream, definition, IResult? refused) = await ManagedAsync(context, id, cancellation).ConfigureAwait(false);

            if (refused is not null)
            {
                return refused;
            }

            row = await store.FindAsync(Guid.Parse(stream!.Id), cancellation).ConfigureAwait(false);
        }

        // Asked as saving would ask, with a stream of any fields standing in where there is none yet.
        StreamDefinition any = definition ?? new StreamDefinition([new StreamField("track", "esriFieldTypeString", "track", false)], "esriGeometryPoint", 4326, "track");

        if (StreamRules.Tidy(new StreamRules(Feed: definition is null ? sent with { Map = null } : sent), any, out StreamRules rules, out _) is { } wrong)
        {
            return Error(wrong);
        }

        StreamFeed feed = rules.Feed!;
        string? held = StreamSecrets.Of(row, protector).Feed;

        if (KeptElsewhere(request.FeedSecret, row?.Rules.Feed, feed, held) is { } elsewhere)
        {
            return Error(new StreamFault(elsewhere, "feed", null, "secret"));
        }

        string? secret = Kept(request.FeedSecret, held);

        if (StreamFeedReader.Check(feed, secret, settings.FeedsAllowPrivate, out Uri? url) is { } unread)
        {
            return Error(new StreamFault(unread, "feed", null, Asks(feed, secret)));
        }

        if (!await Trying.WaitAsync(TimeSpan.FromSeconds(10), cancellation).ConfigureAwait(false))
        {
            return Error(503, "This server is trying as many feeds as it does at once. Try again in a moment.");
        }

        List<StreamFeedRow> rows;

        try
        {
            rows = await reader.OnceAsync(url!, feed, secret, any.Wkid, cancellation).ConfigureAwait(false);
        }
        catch (StreamFeedException failed)
        {
            return Error(new StreamFault(failed.Message, "feed", null, failed.Field));
        }
        finally
        {
            Trying.Release();
        }

        StreamFeedFormat.Guess guess = StreamFeedFormat.Schema(rows);
        JsonObject answer = new()
        {
            ["count"] = rows.Count,
            ["fields"] = new JsonArray([.. guess.Fields.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["type"] = f.Type, ["from"] = f.From, ["sample"] = f.Sample })]),
            ["geometryType"] = guess.GeometryType,
            ["wkid"] = guess.Wkid,
            ["trackIdField"] = guess.TrackIdField,
            ["startTimeField"] = guess.StartTimeField,
            ["xField"] = guess.XField,
            ["yField"] = guess.YField,
        };

        if (definition is not null)
        {
            StreamFeedRead read = StreamFeedFormat.Observations(rows, feed, definition);
            answer["accepted"] = read.Observations.Count;
            answer["skipped"] = read.Skipped;
            answer["reason"] = read.Reason;
            answer["sample"] = new JsonArray([.. read.Observations.Take(Shown).Select(o =>
                JsonNode.Parse(StreamObservations.ToEsriJson(new StreamFeature(0, o.Geometry, o.Attributes), o.Srid)))]);
        }

        return Results.Json(answer);
    }
}
