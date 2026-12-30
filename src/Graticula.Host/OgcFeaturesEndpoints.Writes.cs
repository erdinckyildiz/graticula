using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.OgcFeatures;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.AspNetCore.Routing;

namespace Graticula.Host;

/// <summary>
/// Creating, replacing, updating and deleting a feature over OGC API Features.
/// </summary>
/// <remarks>
/// <para>
/// <b>[Q-44](../../docs/open-questions.md), owner decision 2026-08-25.</b> The question
/// was whether the write surface tracks OGC API Features Part 4, ships an extension of
/// our own, or both. The owner's answer was <em>"gerçekte nasıl ise öyle olmalı"</em> —
/// it should be however it really is — and how it really is has one shape: plain HTTP
/// verbs on the item addresses the read side already publishes. <c>POST</c> to the
/// collection, <c>PUT</c>, <c>PATCH</c> and <c>DELETE</c> to the item. There is no second
/// sensible mapping, which is why every implementation of Part 4 looks the same and why
/// inventing a parallel vocabulary would have been a choice to be different rather than a
/// choice to be right.
/// </para>
/// <para>
/// <b>No Part 4 conformance class is declared, and that is deliberate rather than
/// pending.</b> [CLAUDE.md](../../CLAUDE.md) §5 makes a public specification the citation
/// for anything a public specification defines, and this surface was built to the shape
/// rather than read out of the document clause by clause. A client that knows the shape
/// works today; the claim waits until somebody has checked it against the specification
/// and the CITE engine, which is [D-158](../../docs/architecture-debt.md)'s neighbourhood.
/// Advertising a class we have not verified is the over-claim
/// [Q-101](../../docs/open-questions.md) closed on.
/// </para>
/// <para>
/// <b>One writer underneath, which is the whole reason this is cheap.</b> Every edit here
/// becomes an <see cref="EditBatch"/> and goes through <see cref="IFeatureWriter"/> — the
/// same path ArcGIS <c>applyEdits</c> takes, with the same rollback rule, the same
/// per-service ceilings and the same audit record. Two protocol faces, one transaction
/// story; a second write path would be a second place for *did that actually commit* to
/// have a different answer.
/// </para>
/// <para>
/// <b>GeoJSON is longitude/latitude in WGS 84 by definition, and the layer usually is
/// not.</b> RFC 7946 fixes the coordinate reference, so a body posted into a layer stored
/// in web mercator has to be projected before it is written — the writer stamps the
/// layer's SRID onto the bytes it is given and transforms nothing. Skipping that would
/// store degrees as metres: a 200, a feature in the catalogue, and a shape in the Gulf of
/// Guinea.
/// </para>
/// </remarks>
internal static partial class OgcFeaturesEndpoints
{
    /// <summary>What Part 4 calls a partial update.</summary>
    private const string MergePatch = "application/merge-patch+json";

    /// <summary>Maps the four write routes.</summary>
    /// <param name="app">The application.</param>
    private static void MapWrites(WebApplication app)
    {
        const string Root = OgcNames.Base;

        app.MapPost($"{Root}/collections/{{collectionId}}/items", CreateItemAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        app.MapPut($"{Root}/collections/{{collectionId}}/items/{{featureId}}", ReplaceItemAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        app.MapPatch($"{Root}/collections/{{collectionId}}/items/{{featureId}}", UpdateItemAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);

        app.MapDelete($"{Root}/collections/{{collectionId}}/items/{{featureId}}", DeleteItemAsync)
            .Governed(SharingGovernedExtensions.ByFiltering);
    }

    /// <summary>
    /// Everything a write needs, or the refusal that has already been written.
    /// </summary>
    /// <remarks>
    /// <b>One resolution for all four verbs.</b> They differ in what they do and agree on
    /// what they need: the layer, its shape, its writer, and the two refusals that come
    /// before any of it — a collection the caller may not see, and a layer with no
    /// addressable identity.
    /// </remarks>
    private readonly record struct WriteTarget(
        PublishedLayer Layer,
        CollectionMetadata Collection,
        LayerDescription Described,
        IFeatureWriter Writer);

    private static async Task<WriteTarget?> TargetAsync(
        HttpContext context,
        string collectionId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        LayerConnections connections,
        IProjector projector,
        bool needsIdentity,
        string capability,
        CancellationToken cancellation)
    {
        (PublishedLayer? layer, CollectionMetadata? collection, bool refused) =
            await FindAsync(context, catalog, contexts, projector, collectionId, cancellation)
                .ConfigureAwait(false);

        if (refused)
        {
            return null;
        }

        if (layer is null || collection is null)
        {
            await RefuseAsync(context, Missing(collectionId)).ConfigureAwait(false);
            return null;
        }

        // <b>The same rule ArcGIS `applyEdits` applies, for the same reason.</b> A layer
        // with no integer identity column has no way to name one of its rows, so replace,
        // update and delete have nothing to address — ADR-013 §2a. Create does not need
        // one to *work*, and is refused with the others anyway: a created feature whose
        // `Location` cannot be written is a resource the client is told exists and cannot
        // fetch.
        if (!layer.Definition.HasIntegerIdentity)
        {
            await RefuseAsync(
                context,
                OgcProblem.BadRequest(
                    $"`{collection.Id}` has no integer identity column, so its features cannot "
                    + "be addressed individually. Editing needs an addressable feature: a "
                    + "created one has to be given a URL, and a replaced or deleted one has to "
                    + "be named."))
                .ConfigureAwait(false);

            return null;
        }

        // <b>The service's capability ceiling, on this face too —
        // [D-179](../../docs/architecture-debt.md).</b> The ArcGIS write path was repaired
        // first and this one was found the same hour: four endpoints, the same setting, the
        // same service, and no check. A ceiling enforced on one face and not the other is
        // worse than one enforced on neither, because an operator who tests the face they
        // know believes it worked everywhere. This is the common gate for POST, PUT, PATCH
        // and DELETE, which is why the check is here rather than four times over.
        if (await RefusedByCeilingAsync(context, layer, capability).ConfigureAwait(false))
        {
            return null;
        }

        _ = needsIdentity;

        (_, LayerDescription described) =
            await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        return new WriteTarget(
            layer, collection, described,
            connections.WriterFor(layer, described.Fields, described.Tracking, described.Subtypes));
    }

    /// <summary>
    /// Reads the request body, bounded by what this service accepts.
    /// </summary>
    /// <remarks>
    /// <b>Bounded before it is read, which is the rule Q-113 settled for
    /// <c>applyEdits</c>.</b> Reading an unbounded body and then measuring it is an
    /// accounting exercise: the memory is already spent. `Content-Length` is advisory and
    /// a chunked request carries none, so this refuses a body that *declares* too much and
    /// Kestrel's own limit stays the backstop for one that lies.
    /// </remarks>
    private static async Task<JsonElement?> BodyAsync(
        HttpContext context, PublishedLayer layer, CancellationToken cancellation)
    {
        if (layer.Cost.MaximumRequestBytes is { } ceiling
            && context.Request.ContentLength is { } declared
            && declared > ceiling)
        {
            await RefuseAsync(
                context,
                new OgcProblem(
                    StatusCodes.Status413PayloadTooLarge,
                    "Payload too large",
                    $"This request declares {declared} bytes and this service accepts at most "
                    + $"{ceiling}."))
                .ConfigureAwait(false);

            return null;
        }

        try
        {
            using JsonDocument document = await JsonDocument
                .ParseAsync(context.Request.Body, cancellationToken: cancellation)
                .ConfigureAwait(false);

            return document.RootElement.Clone();
        }
        catch (JsonException e)
        {
            await RefuseAsync(
                context, OgcProblem.BadRequest($"The body is not JSON: {e.Message}"))
                .ConfigureAwait(false);

            return null;
        }
    }

    /// <summary>
    /// Turns a GeoJSON feature into attributes and a geometry in the layer's reference.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Coerced through <see cref="TryValue"/>, which the read side already uses.</b>
    /// A JSON number is not a column type; the field list decides what a value must
    /// become, and there is one implementation of that rule rather than a second one
    /// here that eventually disagrees about what an integer is.
    /// </para>
    /// <para>
    /// <b>The identity column is not writable through this surface.</b> A body that
    /// carries it is refused rather than ignored: silently dropping the one property that
    /// decides which row this is would let a client believe it had moved a feature's
    /// identity.
    /// </para>
    /// </remarks>
    private static async Task<(Dictionary<string, object?> Attributes, Geometry? Geometry)?>
        ReadFeatureAsync(
            HttpContext context,
            WriteTarget target,
            JsonElement feature,
            bool requireGeometry,
            IProjector projector,
            CancellationToken cancellation)
    {
        Dictionary<string, object?> attributes = new(StringComparer.Ordinal);

        if (feature.ValueKind != JsonValueKind.Object)
        {
            await RefuseAsync(
                context, OgcProblem.BadRequest("The body must be a GeoJSON Feature object."))
                .ConfigureAwait(false);

            return null;
        }

        if (feature.TryGetProperty("properties", out JsonElement properties)
            && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in properties.EnumerateObject())
            {
                if (string.Equals(
                        property.Name,
                        target.Layer.Definition.IdentityColumn,
                        StringComparison.OrdinalIgnoreCase))
                {
                    await RefuseAsync(
                        context,
                        OgcProblem.BadRequest(
                            $"`{property.Name}` is this collection's identity and is not writable. "
                            + "A feature's identity is the address it is published at; changing it "
                            + "would make the URL a client holds name a different feature."))
                        .ConfigureAwait(false);

                    return null;
                }

                if (property.Value.ValueKind is JsonValueKind.Null)
                {
                    attributes[property.Name] = null;
                    continue;
                }

                string text = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => property.Value.GetRawText(),
                };

                if (!TryValue(
                        target.Described, property.Name, text, out object? value,
                        out OgcProblem? problem))
                {
                    await RefuseAsync(context, problem!).ConfigureAwait(false);
                    return null;
                }

                attributes[property.Name] = value;
            }
        }

        Geometry? geometry = null;

        bool hasGeometry = feature.TryGetProperty("geometry", out JsonElement json)
            && json.ValueKind == JsonValueKind.Object;

        if (hasGeometry)
        {
            // ADR-077 §11: a third element is the elevation, and the writer holds it to what the row stores.
            if (!GeoJsonGeometry.TryRead(json, 0, keepZ: true, out Geometry? read, out string? why))
            {
                await RefuseAsync(context, OgcProblem.BadRequest(why!)).ConfigureAwait(false);
                return null;
            }

            geometry = read;
        }
        else if (requireGeometry)
        {
            await RefuseAsync(
                context,
                OgcProblem.BadRequest(
                    "The feature has no `geometry`. A null geometry is expressible — send "
                    + "`\"geometry\": null` — but omitting the member means *unchanged*, which "
                    + "is not a thing a create or a replace can mean."))
                .ConfigureAwait(false);

            return null;
        }

        if (geometry is not null && target.Layer.Definition.Srid != GeoJsonFeatures.GeoJsonSrid)
        {
            // <b>RFC 7946 fixes GeoJSON to WGS 84 longitude/latitude.</b> The writer stamps
            // the layer's SRID onto the bytes it is given and transforms nothing, so a body
            // written straight through would store degrees as metres — a 200, a feature in
            // the catalogue, and a shape in the Gulf of Guinea.
            try
            {
                (IReadOnlyList<Geometry> projected, _) = await projector
                    .ProjectAsync(
                        [geometry],
                        GeoJsonFeatures.GeoJsonSrid,
                        target.Layer.Definition.Srid,
                        cancellation)
                    .ConfigureAwait(false);

                geometry = projected.Count > 0 ? projected[0] : null;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await RefuseAsync(
                    context,
                    OgcProblem.BadRequest(
                        "The geometry could not be projected into this collection's storage "
                        + $"reference (EPSG:{target.Layer.Definition.Srid}): {e.Message}"))
                    .ConfigureAwait(false);

                return null;
            }
        }

        return (attributes, geometry);
    }

    private static async Task CreateItemAsync(
        HttpContext context,
        string collectionId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        LayerConnections connections,
        IProjector projector,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await TargetAsync(
                context, collectionId, catalog, contexts, connections, projector,
                needsIdentity: false, capability: "Create", cancellation).ConfigureAwait(false)
            is not { } target)
        {
            return;
        }

        /*
          <b>After the target, not before it, and that is a change of order.</b> Shared update
          — [ADR-036](../../docs/adr/ADR-036-groups.md) §4a as amended 2026-08-25 — makes the
          answer depend on which groups *this collection* is shared with, so the privilege
          cannot be decided before the collection is resolved.

          <b>It leaks nothing, because resolving comes with its own refusal.</b> `TargetAsync`
          answers 404 for a collection this caller cannot read, exactly as the read path does,
          so a caller who could not previously discover a collection still cannot. What
          changed is only which of two identical-looking refusals arrives first.
        */
        if (!await Authorize
                .RequireEditAsync(context, Privilege.FeaturesEdit, target.Layer)
                .ConfigureAwait(false))
        {
            return;
        }

        if (await BodyAsync(context, target.Layer, cancellation).ConfigureAwait(false)
            is not { } body)
        {
            return;
        }

        if (await ReadFeatureAsync(
                context, target, body, requireGeometry: true, projector, cancellation)
                .ConfigureAwait(false)
            is not { } read)
        {
            return;
        }

        (string? kept, EditBatch batch) = await Network.KeptLayers.ComingAsync(
            context, target.Layer,
            new EditBatch(
                [new FeatureAdd(read.Attributes, read.Geometry)], [], [],
                Editor: Editor(context),
                OwnOnly: Program.OwnOnlyFor(context, target.Layer, target.Described)),
            cancellation).ConfigureAwait(false);

        if (kept is not null)
        {
            await RefuseAsync(context, OgcProblem.BadRequest(kept)).ConfigureAwait(false);
            return;
        }

        EditOutcome outcome = await target.Writer.ApplyAsync(batch, cancellation).ConfigureAwait(false);

        await AuditWriteAsync(context, audit, target, "create", outcome, cancellation)
            .ConfigureAwait(false);

        if (outcome.Adds.Count == 0 || !outcome.Adds[0].Succeeded)
        {
            await RefuseAsync(
                context,
                OgcProblem.BadRequest(
                    outcome.Adds.Count > 0 && outcome.Adds[0].Error is { Length: > 0 } why
                        ? why
                        : "The feature was not created."))
                .ConfigureAwait(false);

            return;
        }

        string id = outcome.Adds[0].Identity.ToString(CultureInfo.InvariantCulture);

        // <b>201 with a Location, which is the whole contract of a create.</b> A client
        // that posts a feature and is told 200 with no address has to guess where its
        // feature went, and guessing means listing the collection and hoping.
        context.Response.StatusCode = StatusCodes.Status201Created;
        context.Response.Headers.Location =
            $"{Origin(context)}{OgcNames.Base}/collections/{Uri.EscapeDataString(collectionId)}"
            + $"/items/{Uri.EscapeDataString(id)}";
    }

    private static async Task ReplaceItemAsync(
        HttpContext context,
        string collectionId,
        string featureId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        LayerConnections connections,
        IProjector projector,
        IAuditLog audit,
        CancellationToken cancellation) =>
        await ChangeAsync(
            context, collectionId, featureId, catalog, contexts, connections, projector, audit,
            replace: true, cancellation).ConfigureAwait(false);

    private static async Task UpdateItemAsync(
        HttpContext context,
        string collectionId,
        string featureId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        LayerConnections connections,
        IProjector projector,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        // <b>Part 4 gives PATCH a media type of its own</b>, and a body sent as plain
        // GeoJSON means something different from a merge patch — the first replaces what
        // it names and leaves the rest, the second can *remove* a property by naming it
        // null. This server implements the merge semantics, so it refuses the other type
        // rather than treating them as interchangeable.
        string? type = context.Request.ContentType;

        if (type is { Length: > 0 }
            && !type.StartsWith(MergePatch, StringComparison.OrdinalIgnoreCase)
            && !type.StartsWith(OgcNames.GeoJson, StringComparison.OrdinalIgnoreCase)
            && !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(
                context,
                new OgcProblem(
                    StatusCodes.Status415UnsupportedMediaType,
                    "Unsupported media type",
                    $"A partial update is `{MergePatch}`; this request declared `{type}`."))
                .ConfigureAwait(false);

            return;
        }

        await ChangeAsync(
            context, collectionId, featureId, catalog, contexts, connections, projector, audit,
            replace: false, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads <c>If-Match</c> into the precondition an <see cref="EditBatch"/> carries.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The conditional half of <see href="../../docs/architecture-debt.md">D-186</see>.</b>
    /// <see href="../../docs/adr/ADR-005-api-architecture.md">ADR-005</see> §3.8 asks for a
    /// version a client can read and send back; this is where the sending back is understood.
    /// Without it every <c>PUT</c>, <c>PATCH</c> and <c>DELETE</c> is last-write-wins and the
    /// client that loses is told it succeeded.
    /// </para>
    /// <para>
    /// <b><c>*</c> asks for nothing extra here, deliberately.</b> It means *the feature must
    /// exist*, and these three verbs already refuse a feature that does not with 404. Turning
    /// it into a version comparison would refuse a request the specification says must
    /// succeed.
    /// </para>
    /// <para>
    /// <b>An unusable header is refused rather than ignored.</b> A client that sent
    /// <c>If-Match</c> believes its edit is protected. Dropping a header we cannot read would
    /// apply the edit unconditionally and report success — the exact silent overwrite this
    /// whole path exists to prevent.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="objectId">The feature being written.</param>
    /// <param name="expects">The versions to compare against, or null for none.</param>
    /// <param name="conditional">
    /// Whether the client sent <c>If-Match</c> at all — separate from
    /// <paramref name="expects"/>, because <c>*</c> is a precondition that names no version.
    /// </param>
    /// <returns><see langword="true"/> when the header could be read.</returns>
    private static bool TryPrecondition(
        HttpContext context,
        long objectId,
        out IReadOnlyDictionary<long, IReadOnlyList<string>>? expects,
        out bool conditional)
    {
        expects = null;

        StringValues header = context.Request.Headers.IfMatch;

        EntityTags.Precondition asked =
            EntityTags.Read(header.Count > 0 ? header.ToString() : null);

        conditional = asked.Present;

        if (asked.Unusable)
        {
            return false;
        }

        if (asked.Versions.Count > 0)
        {
            expects = new Dictionary<long, IReadOnlyList<string>> { [objectId] = asked.Versions };
        }

        return true;
    }

    private static async Task ChangeAsync(
        HttpContext context,
        string collectionId,
        string featureId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        LayerConnections connections,
        IProjector projector,
        IAuditLog audit,
        bool replace,
        CancellationToken cancellation)
    {
        if (await TargetAsync(
                context, collectionId, catalog, contexts, connections, projector,
                needsIdentity: true, capability: "Update", cancellation).ConfigureAwait(false)
            is not { } target)
        {
            return;
        }

        /*
          <b>After the target, not before it, and that is a change of order.</b> Shared update
          — [ADR-036](../../docs/adr/ADR-036-groups.md) §4a as amended 2026-08-25 — makes the
          answer depend on which groups *this collection* is shared with, so the privilege
          cannot be decided before the collection is resolved.

          <b>It leaks nothing, because resolving comes with its own refusal.</b> `TargetAsync`
          answers 404 for a collection this caller cannot read, exactly as the read path does,
          so a caller who could not previously discover a collection still cannot. What
          changed is only which of two identical-looking refusals arrives first.
        */
        // <b>Whose layer it is — ADR-075, as on the ArcGIS face.</b> Owner, administrator or a
        // shared-update group; this asked for `features:fullEdit`, and then for the caller's own
        // features on a tracked layer (ADR-064), and neither asked whose layer it was.
        if (!await Authorize
                .RequireEditAsync(context, Privilege.FeaturesEdit, target.Layer)
                .ConfigureAwait(false))
        {
            return;
        }

        if (!TryFeatureNumber(target, featureId, out long objectId))
        {
            await RefuseAsync(
                context,
                OgcProblem.NotFound($"`{featureId}` is not a feature of `{target.Collection.Id}`."))
                .ConfigureAwait(false);

            return;
        }

        if (!TryPrecondition(
                context,
                objectId,
                out IReadOnlyDictionary<long, IReadOnlyList<string>>? expects,
                out bool conditional))
        {
            await RefuseAsync(
                context,
                OgcProblem.BadRequest(
                    "`If-Match` must be `*` or one or more strong entity tags, each in quotes. "
                    + "Send back the `ETag` this server returned when you read the feature."))
                .ConfigureAwait(false);

            return;
        }

        if (await BodyAsync(context, target.Layer, cancellation).ConfigureAwait(false)
            is not { } body)
        {
            return;
        }

        if (await ReadFeatureAsync(
                context, target, body, requireGeometry: replace, projector, cancellation)
                .ConfigureAwait(false)
            is not { } read)
        {
            return;
        }

        (string? kept, EditBatch batch) = await Network.KeptLayers.ComingAsync(
            context, target.Layer,
            new EditBatch(
                [],
                [new FeatureUpdate(objectId, read.Attributes, read.Geometry)],
                [],
                Expects: expects,
                Editor: Editor(context),
                OwnOnly: Program.OwnOnlyFor(context, target.Layer, target.Described)),
            cancellation).ConfigureAwait(false);

        if (kept is not null)
        {
            await RefuseAsync(context, OgcProblem.BadRequest(kept)).ConfigureAwait(false);
            return;
        }

        EditOutcome outcome = await target.Writer.ApplyAsync(batch, cancellation).ConfigureAwait(false);

        await AuditWriteAsync(
            context, audit, target, replace ? "replace" : "update", outcome, cancellation)
            .ConfigureAwait(false);

        await AnswerChangeAsync(context, target, featureId, outcome.Updates, conditional)
            .ConfigureAwait(false);
    }

    private static async Task DeleteItemAsync(
        HttpContext context,
        string collectionId,
        string featureId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        LayerConnections connections,
        IProjector projector,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await TargetAsync(
                context, collectionId, catalog, contexts, connections, projector,
                needsIdentity: true, capability: "Delete", cancellation).ConfigureAwait(false)
            is not { } target)
        {
            return;
        }

        /*
          <b>After the target, not before it, and that is a change of order.</b> Shared update
          — [ADR-036](../../docs/adr/ADR-036-groups.md) §4a as amended 2026-08-25 — makes the
          answer depend on which groups *this collection* is shared with, so the privilege
          cannot be decided before the collection is resolved.

          <b>It leaks nothing, because resolving comes with its own refusal.</b> `TargetAsync`
          answers 404 for a collection this caller cannot read, exactly as the read path does,
          so a caller who could not previously discover a collection still cannot. What
          changed is only which of two identical-looking refusals arrives first.
        */
        // ADR-064: every feature, or only the caller's own — as for an update.
        if (!await Authorize
                .RequireEditAsync(context, Privilege.FeaturesEdit, target.Layer)
                .ConfigureAwait(false))
        {
            return;
        }

        if (!TryFeatureNumber(target, featureId, out long objectId))
        {
            await RefuseAsync(
                context,
                OgcProblem.NotFound($"`{featureId}` is not a feature of `{target.Collection.Id}`."))
                .ConfigureAwait(false);

            return;
        }

        if (!TryPrecondition(
                context,
                objectId,
                out IReadOnlyDictionary<long, IReadOnlyList<string>>? expects,
                out bool conditional))
        {
            await RefuseAsync(
                context,
                OgcProblem.BadRequest(
                    "`If-Match` must be `*` or one or more strong entity tags, each in quotes. "
                    + "Send back the `ETag` this server returned when you read the feature."))
                .ConfigureAwait(false);

            return;
        }

        (string? kept, EditBatch batch) = await Network.KeptLayers.ComingAsync(
            context, target.Layer,
            new EditBatch(
                [], [], [objectId],
                Expects: expects,
                Editor: Editor(context),
                OwnOnly: Program.OwnOnlyFor(context, target.Layer, target.Described)),
            cancellation).ConfigureAwait(false);

        if (kept is not null)
        {
            await RefuseAsync(context, OgcProblem.BadRequest(kept)).ConfigureAwait(false);
            return;
        }

        EditOutcome outcome = await target.Writer.ApplyAsync(batch, cancellation).ConfigureAwait(false);

        await AuditWriteAsync(context, audit, target, "delete", outcome, cancellation)
            .ConfigureAwait(false);

        await AnswerChangeAsync(context, target, featureId, outcome.Deletes, conditional)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The account making an edit, which a tracked layer's rows are signed with — ADR-064.
    /// </summary>
    private static string Editor(HttpContext context) =>
        context.Features.Get<RequestPrincipal>()!.QualifiedName;

    /// <summary>
    /// 204 when the one edit worked, 404 when the row was not there, 412 when a stated
    /// precondition did not hold, 403 when the row is not the caller's to change, 400 otherwise.
    /// </summary>
    /// <remarks>
    /// <b>A missing row is 404 and not a failed edit.</b> The writer reports *no such
    /// feature* the same way it reports a constraint violation — as a result with an
    /// error — and answering 400 for the first would tell a client its request was
    /// malformed when the feature simply is not there.
    /// </remarks>
    private static async Task AnswerChangeAsync(
        HttpContext context,
        WriteTarget target,
        string featureId,
        IReadOnlyList<EditResult> results,
        bool conditional)
    {
        if (results.Count > 0 && results[0].Succeeded)
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        // <b>412 before 404, because a row that moved is a row that is there — D-186.</b>
        // The writer sets one flag or the other and never both, so the order is a reading
        // aid rather than a rule; putting the narrower case first keeps it that way if the
        // writer ever learns to set both.
        if (results.Count > 0 && results[0].VersionMoved)
        {
            await RefuseAsync(
                context,
                OgcProblem.PreconditionFailed(
                    results[0].Error
                    ?? $"`{featureId}` has changed since the version you asked to edit."))
                .ConfigureAwait(false);

            return;
        }

        // <b>403, because the request was well formed and the feature is there</b> — ADR-064. It
        // is somebody else's, or nobody's, and `features:fullEdit` is what reaches it; 400 would
        // send the client looking for a mistake in its body.
        if (results.Count > 0 && results[0].NotYours)
        {
            await RefuseAsync(
                context,
                OgcProblem.Forbidden(results[0].Error ?? $"`{featureId}` is not yours to change."))
                .ConfigureAwait(false);

            return;
        }

        // <b>Asked of the result rather than read out of its message.</b> The first
        // version matched the writer's text for *no such* or *not found*; the writer says
        // "No feature with object id 5 exists", so a missing row answered 400 — and the
        // defect would have come back the day somebody reworded the sentence. The
        // producer of the fact says what it is: `EditResult.Missing`.
        if (results.Count == 0 || results[0].NoSuchFeature)
        {
            /*
              <b>412 rather than 404 when the client stated a precondition — RFC 9110
              §13.2.2, and it is deliberate rather than incidental.</b> A precondition on a
              feature that is not there cannot hold: no entity tag matches nothing, and `*`
              says *this must exist*. The specification evaluates `If-Match` first and
              answers 412, and a client that sent one is asking to be told its assumption
              broke rather than to be told where the feature went.

              <b>The client that sent no `If-Match` still gets 404</b>, which is the answer
              this surface has always given and the one the write suite asserts.
            */
            await RefuseAsync(
                context,
                conditional
                    ? OgcProblem.PreconditionFailed(
                        $"`{featureId}` is not a feature of `{target.Collection.Id}`, so the "
                        + "`If-Match` you sent cannot hold.")
                    : OgcProblem.NotFound(
                        $"`{featureId}` is not a feature of `{target.Collection.Id}`."))
                .ConfigureAwait(false);

            return;
        }

        await RefuseAsync(
            context,
            OgcProblem.BadRequest(results[0].Error ?? "The edit did not apply."))
            .ConfigureAwait(false);
    }

    /// <summary>The feature id as the identity column's number.</summary>
    /// <remarks>
    /// <b>The identity is an integer on every layer this surface will write to</b>, because
    /// <see cref="TargetAsync"/> has already refused a layer without one. What this
    /// converts is the *path segment*, which is a string and is whatever the client typed.
    /// </remarks>
    private static bool TryFeatureNumber(WriteTarget target, string featureId, out long objectId) =>
        long.TryParse(featureId, NumberStyles.Integer, CultureInfo.InvariantCulture, out objectId)
        && target.Described.Find(target.Layer.Definition.IdentityColumn) is not null;

    /// <summary>
    /// Records the write, with the same shape the ArcGIS face records.
    /// </summary>
    /// <remarks>
    /// <b>Counts and an outcome, not the feature.</b> An audit row carrying the coordinates
    /// would answer *what were the values* — the question an audit answers here is who
    /// changed this collection and whether it worked.
    /// </remarks>
    private static Task AuditWriteAsync(
        HttpContext context,
        IAuditLog audit,
        WriteTarget target,
        string what,
        EditOutcome outcome,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return audit.RecordAsync(
            new AuditEvent(
                current.Principal.Id,
                current.QualifiedName,
                CallerAddress.Of(context)?.ToString(),
                $"ogc.{what}",
                target.Collection.Id,
                JsonSerializer.Serialize(new
                {
                    adds = outcome.Adds.Count,
                    updates = outcome.Updates.Count,
                    deletes = outcome.Deletes.Count,
                    outcome.RolledBack,
                }),
                outcome.AllSucceeded && !outcome.RolledBack),
            cancellation);
    }
}
