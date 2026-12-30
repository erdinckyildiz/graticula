using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Graticula.Host;

/// <summary>
/// Files attached to features — the ArcGIS attachment surface.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the product's second surface that accepts arbitrary bytes</b>, and
/// the one ADR-013 §4d was written about. Hosted import came first and parses
/// what it is given; this one stores it and hands it back, which is a different
/// threat entirely — an uploaded SVG served same-origin as the admin API is
/// stored XSS against the GIS administrator, our most privileged user.
/// </para>
/// <para>
/// <b>Nothing here holds a whole attachment.</b> The upload is read from the
/// multipart body straight into a <c>bytea</c> parameter; the download is a
/// database stream copied to the response. ADR-013 §4a makes that a condition
/// rather than an optimisation, because A-037 measured an 80.9% GC pause on a
/// workload allocating 20 MB per request — and here the user picks the size.
/// </para>
/// </remarks>
internal static class AttachmentEndpoints
{
    /// <summary>
    /// The largest single attachment.
    /// </summary>
    /// <remarks>
    /// A cap rather than a measurement. 128 MB holds any photograph, any
    /// reasonable document and most drone imagery, and is small enough that one
    /// upload cannot consume a default layer quota. Enforced while streaming, so
    /// a lying <c>Content-Length</c> cannot get past it.
    /// </remarks>
    public const long MaximumBytes = 128L * 1024 * 1024;

    /// <summary>Maps the surface, under both service folders.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Root and any folder. `{folder}` is a parameter and a literal segment wins in
        // routing, so the hosted-prefixed registrations elsewhere still take precedence —
        // and a registered service in a named folder now has a route at all (2026-08-17).
        foreach (string prefix in (string[])["/rest/services", "/rest/services/{folder}"])
        {
            string layer = $"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}";

            // <b>GET or POST, 2026-10-16.</b> ArcGIS Pro's Export Features asks for every feature's
            // attachment list by POST, one request per feature, and a 405 here meant an export that
            // carried no attachments and said nothing. Esri's own server answers both verbs on the list
            // and on the file (measured against sampleserver6 the same day).
            app.MapMethods($"{layer}/{{objectId:long}}/attachments", ["GET", "POST"], ListAsync)
                .Governed(SharingGovernedExtensions.ByService);
            app.MapMethods($"{layer}/{{objectId:long}}/attachments/{{attachmentId:int}}", ["GET", "POST"], DownloadAsync)
                .Governed(SharingGovernedExtensions.ByService);
            app.MapPost($"{layer}/{{objectId:long}}/addAttachment", AddAsync).DisableAntiforgery()
                .Governed(SharingGovernedExtensions.ByService);
            app.MapPost($"{layer}/{{objectId:long}}/deleteAttachments", DeleteAsync)
                .Governed(SharingGovernedExtensions.ByService);

            // <b>2026-09-15, both found by a review from an ArcGIS user's side.</b> Dashboards,
            // Experience Builder and the Maps SDK read a layer's attachments in one request with
            // queryAttachments, and Survey123 replaces a photograph with updateAttachment; both
            // were 404, so a gallery was empty and a replaced photograph was a failed edit.
            app.MapMethods($"{layer}/queryAttachments", ["GET", "POST"], QueryAsync)
                .Governed(SharingGovernedExtensions.ByService);
            app.MapPost($"{layer}/{{objectId:long}}/updateAttachment", UpdateAsync).DisableAntiforgery()
                .Governed(SharingGovernedExtensions.ByService);
        }
    }

    // ---------- listing ----------

    private static async Task ListAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        long objectId,
        CatalogFallback catalog,
        LayerConnections connections,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, serviceName, layerId, catalog, connections, write: false, cancellation)
                .ConfigureAwait(false) is not { } store)
        {
            return;
        }

        if (await HiddenByViewAsync(context, objectId, cancellation).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<AttachmentInfo> attachments =
            await store.ListAsync(objectId, cancellation).ConfigureAwait(false);

        // ADR-290, D-422: the GlobalIDs a replica names them by, where this layer's attachments keep them.
        PublishedLayer? resolved = context.Items[ResolvedLayer] as PublishedLayer;
        bool names = KeepsGlobalIds(resolved, store);
        Guid? parent = names && attachments.Count > 0
            ? (await ParentGlobalIdsAsync(context, resolved!, [objectId], cancellation).ConfigureAwait(false)).GetValueOrDefault(objectId)
            : null;
        parent = parent == Guid.Empty ? null : parent;

        await Results.Json(new
        {
            attachmentInfos = attachments.Select(a => new
            {
                id = a.Id,
                globalId = names ? GlobalIds.Braced(OfflineReplicaShapes.AttachmentGlobalId(resolved!.Id, a.Id, a.GlobalId)) : null,
                parentGlobalId = parent is { } p ? GlobalIds.Braced(p) : null,

                // <b>Our determination, not theirs.</b> A client that renders by
                // content type must be told what the bytes are rather than what
                // the uploader wanted them treated as.
                contentType = a.ContentType,
                size = a.Size,
                name = a.Name,
                keywords = a.Keywords,
                exifInfo = (object?)null,

                // Not part of the ArcGIS shape, and included because the gap
                // between the two is the interesting part of an incident.
                declaredContentType = a.DeclaredContentType,
                uploaded = a.UploadedAt,
            }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ---------- query ----------

    /// <summary>The most features one <c>queryAttachments</c> reads the attachments of.</summary>
    private const int MostQueriedFeatures = 1_000;

    /// <summary>
    /// The attachments of several features in one answer, grouped by feature.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By <c>objectIds</c>, which is what a client that already drew the features has, and by
    /// <c>definitionExpression</c> since 2026-09-23</b> — V-78, the fourth ArcGIS review: the Maps SDK sends an
    /// <c>AttachmentQuery.where</c> as that parameter, and it was refused. It is read by the query face's own
    /// parser, so it accepts and refuses exactly what <c>where</c> does, and it is combined with
    /// <c>objectIds</c> when both are sent. <c>globalIds</c> — the features' GlobalIDs, turned into object ids through
    /// the layer's own GlobalID column, and added to <c>objectIds</c> (<c>INFERRED</c>: the public reference does not say how
    /// the two combine) — is accepted since 2026-11-15 (D-422). <c>returnCountOnly</c>, <c>attachmentsDefinitionExpression</c>
    /// (the reference's name for the attachments filter), <c>size</c> as <c>min,max</c>, <c>resultOffset</c> and
    /// <c>resultRecordCount</c> are read since 2026-11-21 (ADR-309 §1), and the last two page over attachments, or over features
    /// when only counts are asked. <c>returnCountOnly</c> was ignored before that and the answer was a list, which is the
    /// silent degradation ADR-008 §2 forbids. <c>attachmentsWhere</c> (not a REST name) is refused rather than ignored.
    /// <c>orderByFields</c> and <c>returnMetadata</c> (EXIF, as <c>exifInfo</c>) are read since 2026-12-10 (D-462).
    /// </para>
    /// <para>
    /// <b>The same reads the per-feature listing makes</b>, one per feature, so the two cannot
    /// disagree about what is attached; a thousand features is the ceiling, which is what a client
    /// asks for a page at a time.
    /// </para>
    /// </remarks>
    private static async Task QueryAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        LayerConnections connections,
        ServiceContexts contexts,
        HostSettings settings,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, serviceName, layerId, catalog, connections, write: false, cancellation)
                .ConfigureAwait(false) is not { } store)
        {
            return;
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        string Value(string key) =>
            form.TryGetValue(key, out Microsoft.Extensions.Primitives.StringValues posted) && posted.Count > 0
                ? posted.ToString()
                : context.Request.Query[key].ToString();

        // ADR-309 §1. `attachmentsWhere` is not the REST name (the reference's is `attachmentsDefinitionExpression`), and it
        // stays refused, with the right name in the message, rather than becoming a second spelling nobody documented.
        if (Value("attachmentsWhere").Trim().Length > 0)
        {
            await Refuse(context, 400,
                "'attachmentsWhere' is not a queryAttachments parameter. The attachments filter is "
                + "'attachmentsDefinitionExpression'.").ConfigureAwait(false);
            return;
        }

        // D-462: `orderByFields` (12.0), "one or more field names found in the attachmentInfos object", each followed by
        // ASC or DESC, ASC when unsaid (the queryAttachments reference). A field it does not name is refused by name.
        if (!TryOrder(Value("orderByFields"), out List<(string Property, bool Descending)> order, out string? orderError))
        {
            await Refuse(context, 400, orderError!).ConfigureAwait(false);
            return;
        }

        // D-462: `returnMetadata=true` answers each JPEG attachment's EXIF in `exifInfo`; otherwise it is null, as the
        // reference says.
        bool metadata = string.Equals(Value("returnMetadata").Trim(), "true", StringComparison.OrdinalIgnoreCase);

        AttachmentFilter? attachmentFilter = null;

        if (Value("attachmentsDefinitionExpression").Trim() is { Length: > 0 } attachmentsExpression
            && !AttachmentFilter.TryParse(attachmentsExpression, out attachmentFilter, out string? filterError))
        {
            await Refuse(context, 400, filterError!).ConfigureAwait(false);
            return;
        }

        // `size=min,max`, in bytes; both ends inclusive (INFERRED: the reference gives the range and not its ends).
        long? sizeLow = null;
        long? sizeHigh = null;

        if (Value("size").Trim() is { Length: > 0 } sizeText)
        {
            string[] ends = sizeText.Split(',', StringSplitOptions.TrimEntries);

            if (ends.Length != 2
                || !long.TryParse(ends[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long low)
                || !long.TryParse(ends[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long high)
                || low < 0 || high < low)
            {
                await Refuse(context, 400, "'size' is a range of bytes written 'min,max', such as 1000,15000.").ConfigureAwait(false);
                return;
            }

            sizeLow = low;
            sizeHigh = high;
        }

        if (!TryPage(Value("resultOffset"), "resultOffset", 0, out int offset, out string? pageError)
            || !TryPage(Value("resultRecordCount"), "resultRecordCount", settings.MaximumRecordCount, out int pageSize, out pageError))
        {
            await Refuse(context, 400, pageError!).ConfigureAwait(false);
            return;
        }

        if (pageSize > settings.MaximumRecordCount || pageSize < 1)
        {
            await Refuse(context, 400,
                $"'resultRecordCount' must be between 1 and the layer's maxRecordCount, {settings.MaximumRecordCount}.").ConfigureAwait(false);
            return;
        }

        bool countOnly = string.Equals(Value("returnCountOnly").Trim(), "true", StringComparison.OrdinalIgnoreCase);

        List<long> ids = [];

        foreach (string part in Value("objectIds").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
            {
                await Refuse(context, 400, $"'{part}' in 'objectIds' is not an object id.").ConfigureAwait(false);
                return;
            }

            ids.Add(id);
        }

        if (Value("globalIds").Trim().Length > 0)
        {
            List<Guid> wanted = [];

            foreach (string part in Value("globalIds").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Guid.TryParse(part, out Guid parsed))
                {
                    await Refuse(context, 400, $"'{part}' in 'globalIds' is not a GlobalID.").ConfigureAwait(false);
                    return;
                }

                wanted.Add(parsed);
            }

            PublishedLayer? asked = context.Items[ResolvedLayer] as PublishedLayer;

            if (asked is null
                || await contexts.GetAsync(asked, cancellation).ConfigureAwait(false) is not (_, { } askedDescription)
                || GlobalIds.FieldOf(askedDescription.Fields) is not { } globalColumn)
            {
                await Refuse(context, 400, "'globalIds' names features by GlobalID, and this layer has no GlobalID field.").ConfigureAwait(false);
                return;
            }

            IReadOnlyDictionary<Guid, long> owners =
                await connections.ObjectIdsOfAsync(asked, globalColumn, wanted, cancellation).ConfigureAwait(false);
            ids.AddRange(owners.Values);

            // A GlobalID that names no feature adds none; with nothing else asked, the answer is empty.
            if (ids.Count == 0 && Value("definitionExpression").Trim().Length == 0)
            {
                await Results.Json(new { attachmentGroups = Array.Empty<object>() }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        string definition = Value("definitionExpression").Trim();

        if (definition.Length > 0)
        {
            if (await IdsMatchingAsync(context, serviceName, layerId, catalog, contexts, settings, definition, cancellation)
                    .ConfigureAwait(false) is not { } matched)
            {
                return;
            }

            bool named = Value("objectIds").Trim().Length > 0 || Value("globalIds").Trim().Length > 0;
            ids = !named ? [.. matched] : [.. ids.Intersect(matched)];

            if (ids.Count == 0)
            {
                await Results.Json(new { attachmentGroups = Array.Empty<object>() }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        if (ids.Count == 0)
        {
            await Refuse(context, 400, "'objectIds' or 'definitionExpression' is required.").ConfigureAwait(false);
            return;
        }

        // A view answers only for the features it shows (ADR-113); asked about one it does not, it says nothing.
        if (await SeenThroughViewAsync(context, ids, cancellation).ConfigureAwait(false) is { } shown)
        {
            ids = [.. ids.Where(shown.ContainsKey)];

            if (ids.Count == 0)
            {
                await Results.Json(new { attachmentGroups = Array.Empty<object>() }).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        if (ids.Count > MostQueriedFeatures)
        {
            await Refuse(context, 400,
                $"'objectIds' names {ids.Count} features and one request reads the attachments of at most "
                + $"{MostQueriedFeatures}. Ask in pages.").ConfigureAwait(false);
            return;
        }

        string[] types = Value("attachmentTypes")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // ADR-287 §5.2: an attachment's keywords say which question it answers, and a form's Inbox asks by them.
        string[] keywordsAsked = Value("keywords")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        bool urls = string.Equals(Value("returnUrl"), "true", StringComparison.OrdinalIgnoreCase);
        string layerUrl = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}"
            + context.Request.Path.Value![..context.Request.Path.Value!.LastIndexOf('/')];

        List<object> groups = [];

        // ADR-290, D-422: the GlobalIDs a replica names them by, where this layer's attachments keep them.
        PublishedLayer? resolved = context.Items[ResolvedLayer] as PublishedLayer;
        bool names = KeepsGlobalIds(resolved, store);
        IReadOnlyDictionary<long, Guid> parents = names
            ? await ParentGlobalIdsAsync(context, resolved!, [.. ids.Distinct()], cancellation).ConfigureAwait(false)
            : new Dictionary<long, Guid>();

        // Every attachment that passes the filters, in feature order and then attachment id, which is the order a
        // page is cut from: a page that moved between requests would repeat and drop attachments.
        List<(long Parent, AttachmentInfo Attachment)> kept = [];

        // D-462: the two GlobalIDs an attachments expression and an order may name, where the layer keeps them.
        Guid? GlobalIdOf(AttachmentInfo a) =>
            names ? OfflineReplicaShapes.AttachmentGlobalId(resolved!.Id, a.Id, a.GlobalId) : null;
        Guid? ParentOf(long parent) => parents.TryGetValue(parent, out Guid g) ? g : null;

        foreach (long id in ids.Distinct().Order())
        {
            IReadOnlyList<AttachmentInfo> attachments =
                await store.ListAsync(id, cancellation).ConfigureAwait(false);

            foreach (AttachmentInfo a in attachments.OrderBy(x => x.Id))
            {
                if ((types.Length == 0 || types.Any(t => Matches(a.ContentType, t)))
                    && (keywordsAsked.Length == 0 || keywordsAsked.Contains(a.Keywords, StringComparer.OrdinalIgnoreCase))
                    && (sizeLow is null || (a.Size >= sizeLow && a.Size <= sizeHigh))
                    && (attachmentFilter is null || attachmentFilter.Matches(a, GlobalIdOf(a), ParentOf(id))))
                {
                    kept.Add((id, a));
                }
            }
        }

        // D-462: ordered by the fields asked, then as before — by feature and attachment id — so a page is cut from one
        // order every time. The groups follow the order of their first attachment in it (INFERRED: the reference orders
        // attachments and says nothing of the groups they are answered in).
        if (order.Count > 0)
        {
            IOrderedEnumerable<(long Parent, AttachmentInfo Attachment)> sorted = kept.OrderBy(_ => 0);
            foreach ((string property, bool descending) in order)
            {
                sorted = descending
                    ? sorted.ThenByDescending(k => AttachmentFilter.ValueOf(new AttachmentFilter.Row(k.Attachment, GlobalIdOf(k.Attachment), ParentOf(k.Parent)), property), AttachmentValues.Instance)
                    : sorted.ThenBy(k => AttachmentFilter.ValueOf(new AttachmentFilter.Row(k.Attachment, GlobalIdOf(k.Attachment), ParentOf(k.Parent)), property), AttachmentValues.Instance);
            }

            kept = [.. sorted.ThenBy(k => k.Parent).ThenBy(k => k.Attachment.Id)];
        }

        if (countOnly)
        {
            // Only a feature with an attachment is listed, as the reference says; a page counts features, because
            // the answer has one entry per feature (INFERRED: the reference does not say what a page of counts is).
            foreach (IGrouping<long, (long Parent, AttachmentInfo Attachment)> parent in kept.GroupBy(k => k.Parent).Skip(offset).Take(pageSize))
            {
                groups.Add(new
                {
                    parentObjectId = parent.Key,
                    parentGlobalId = parents.TryGetValue(parent.Key, out Guid countedParent) ? GlobalIds.Braced(countedParent) : null,
                    count = parent.Count(),
                });
            }
        }
        else
        {
            List<(long Parent, AttachmentInfo Attachment)> page = [.. kept.Skip(offset).Take(pageSize)];
            Dictionary<int, IReadOnlyList<Graticula.Features.ExifGroup>?> exif = metadata
                ? await ExifOfAsync(context, store, page, cancellation).ConfigureAwait(false)
                : [];

            foreach (IGrouping<long, (long Parent, AttachmentInfo Attachment)> parent in page.GroupBy(k => k.Parent))
            {
                long id = parent.Key;

                groups.Add(new
                {
                    parentObjectId = id,
                    parentGlobalId = parents.TryGetValue(id, out Guid parentId) ? GlobalIds.Braced(parentId) : null,
                    attachmentInfos = parent.Select(k => k.Attachment).Select(a => (object)new
                    {
                        id = a.Id,
                        globalId = names ? GlobalIds.Braced(OfflineReplicaShapes.AttachmentGlobalId(resolved!.Id, a.Id, a.GlobalId)) : null,
                        name = a.Name,
                        contentType = a.ContentType,
                        size = a.Size,
                        keywords = a.Keywords,
                        exifInfo = exif.TryGetValue(a.Id, out IReadOnlyList<Graticula.Features.ExifGroup>? groupsOfTags) && groupsOfTags is not null
                            ? groupsOfTags.Select(g => new { name = g.Name, tags = g.Tags.Select(t => new { name = t.Name, description = t.Description, value = t.Value }) })
                            : null,
                        url = urls ? $"{layerUrl}/{id}/attachments/{a.Id}" : null,
                    }).ToArray(),
                });
            }
        }

        await Results.Json(new { attachmentGroups = groups }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads <c>orderByFields</c> — <c>field [ASC|DESC], …</c> over the attachment properties (D-462) — or explains why not.
    /// </summary>
    internal static bool TryOrder(string text, out List<(string Property, bool Descending)> order, out string? error)
    {
        order = [];
        error = null;

        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool descending = words.Length == 2 && string.Equals(words[1], "DESC", StringComparison.OrdinalIgnoreCase);

            if (words.Length > 2
                || (words.Length == 2 && !descending && !string.Equals(words[1], "ASC", StringComparison.OrdinalIgnoreCase))
                || AttachmentFilter.PropertyOf(words[0]) is not { } property)
            {
                error = $"'{part}' in 'orderByFields' is not a field of an attachment followed by ASC or DESC. The fields are "
                    + "id, name, contentType, size, keywords and globalId (or ATTACHMENTID, ATT_NAME, CONTENT_TYPE, DATA_SIZE, KEYWORDS and GLOBALID).";
                return false;
            }

            order.Add((property, descending));
        }

        return true;
    }

    /// <summary>Orders attachment values: numbers as numbers, text ordinally ignoring case, a missing value first.</summary>
    private sealed class AttachmentValues : IComparer<object?>
    {
        public static readonly AttachmentValues Instance = new();

        public int Compare(object? x, object? y) => (x, y) switch
        {
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            (double a, double b) => a.CompareTo(b),
            _ => StringComparer.OrdinalIgnoreCase.Compare(Convert.ToString(x, CultureInfo.InvariantCulture), Convert.ToString(y, CultureInfo.InvariantCulture)),
        };
    }

    /// <summary>
    /// The EXIF of a page's JPEG attachments, by attachment id (D-462): each opened, its first bytes read — at most the
    /// reader's <see cref="Graticula.Features.IExifReader.HeadBytes"/> — and closed. Only the page's, so a request opens at
    /// most a page of attachments; a picture that is not a JPEG, or one with no EXIF, answers null.
    /// </summary>
    private static async Task<Dictionary<int, IReadOnlyList<Graticula.Features.ExifGroup>?>> ExifOfAsync(
        HttpContext context, IAttachmentStore store, List<(long Parent, AttachmentInfo Attachment)> page, CancellationToken cancellation)
    {
        Graticula.Features.IExifReader reader = context.RequestServices.GetService(typeof(Graticula.Features.IExifReader)) as Graticula.Features.IExifReader
            ?? JpegExifReader.Instance;
        Dictionary<int, IReadOnlyList<Graticula.Features.ExifGroup>?> found = [];

        foreach ((_, AttachmentInfo a) in page)
        {
            if (!a.ContentType.StartsWith("image/jpeg", StringComparison.OrdinalIgnoreCase) || found.ContainsKey(a.Id))
            {
                continue;
            }

            await using OpenAttachment? open = await store.OpenAsync(a.Id, cancellation).ConfigureAwait(false);
            if (open is null)
            {
                continue;
            }

            byte[] head = new byte[(int)Math.Min(reader.HeadBytes, Math.Max(0, a.Size))];
            int read = await open.Content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
            found[a.Id] = reader.Read(head.AsSpan(0, read));
        }

        return found;
    }

    /// <summary>Reads a non-negative integer paging parameter, empty meaning its default.</summary>
    private static bool TryPage(string text, string name, int fallback, out int value, out string? error)
    {
        error = null;
        value = fallback;

        if (text.Trim().Length == 0) { return true; }

        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0) { return true; }

        error = $"'{name}' must be a non-negative whole number.";
        return false;
    }

    /// <summary>
    /// Whether this layer's attachments are named by GlobalID in a REST answer as a replica names them (ADR-290, D-422): a
    /// hosted PostGIS layer, whose store keeps the GlobalID a device gave an attachment and can derive the rest.
    /// </summary>
    /// <remarks>
    /// <b>Anywhere else the answer stays <c>null</c></b>: a registered layer's attachments (ADR-207, ADR-208) are kept by
    /// stores that keep no GlobalID, and sync is hosted-PostGIS only (ADR-288 §5.8), so no replica names them and there is
    /// nothing for REST to agree with.
    /// </remarks>
    private static bool KeepsGlobalIds(PublishedLayer? layer, IAttachmentStore store) =>
        layer is not null && layer.Definition.IsHosted && (store is IAttachmentSync || layer.VersionId is not null);

    /// <summary>A feature as a view shows it: who created it and its GlobalID, where the layer records them.</summary>
    private sealed record SeenFeature(string? Creator, Guid? GlobalId);

    /// <summary>
    /// The features among these that the resolved layer itself shows, or null when the layer is not a view and shows every
    /// feature its attachments belong to.
    /// </summary>
    /// <remarks>
    /// <b>A view's attachments are its source's (ADR-113, 2026-11-09), so the view's filter has to be asked here</b> —
    /// 2026-11-16. The store is the source's, and it answers for any feature of the source; read through the view's own
    /// relation, as every other face reads it, a feature outside the view's filter is simply not there.
    /// </remarks>
    private static async Task<IReadOnlyDictionary<long, SeenFeature>?> SeenThroughViewAsync(
        HttpContext context, IReadOnlyCollection<long> objectIds, CancellationToken cancellation)
    {
        if (context.Items[ResolvedLayer] is not PublishedLayer { ViewOf: not null } layer)
        {
            return null;
        }

        Dictionary<long, SeenFeature> seen = [];
        ServiceContexts contexts = context.RequestServices.GetRequiredService<ServiceContexts>();
        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        string identity = layer.Definition.IdentityColumn;
        string? globalColumn = GlobalIds.FieldOf(described.Fields);
        string? creatorColumn = described.Tracking.Creator;
        string[] fields = [identity, .. new[] { globalColumn, creatorColumn }.OfType<string>().Distinct(StringComparer.Ordinal)];

        foreach (long[] batch in objectIds.Distinct().Chunk(500))
        {
            FeatureQuery query = new(batch.Length, fields: fields, includeGeometry: false, identities: batch);

            await foreach (Feature feature in source.ReadAsync(query, cancellation).ConfigureAwait(false))
            {
                if (feature[feature.Schema.IndexOf(identity)] is not { } id)
                {
                    continue;
                }

                Guid? global = globalColumn is not null && feature[feature.Schema.IndexOf(globalColumn)] is { } g
                    && (g is Guid guid || Guid.TryParse(g.ToString(), out guid))
                    ? guid
                    : null;
                string? creator = creatorColumn is not null ? feature[feature.Schema.IndexOf(creatorColumn)]?.ToString() : null;
                seen[Convert.ToInt64(id, CultureInfo.InvariantCulture)] = new SeenFeature(creator, global);
            }
        }

        return seen;
    }

    /// <summary>Refuses, as a feature that is not there, one the resolved view does not show; true when it refused.</summary>
    private static async Task<bool> HiddenByViewAsync(HttpContext context, long objectId, CancellationToken cancellation)
    {
        if (await SeenThroughViewAsync(context, [objectId], cancellation).ConfigureAwait(false) is { } seen
            && !seen.ContainsKey(objectId))
        {
            await Refuse(context, 404, $"No feature {objectId} in this layer.").ConfigureAwait(false);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Refuses an attachment added through a view to a feature the view does not show, or — through a view that offers
    /// neither Query nor Update — to a feature the caller cannot show is theirs. True when it refused.
    /// </summary>
    /// <remarks>
    /// <b>Adding through a view that shows nothing — 2026-11-16.</b> A form's answers view takes an attachment for the
    /// feature its client has just sent (ADR-287 §5.2), and it offers Create alone, so its caller can read no feature and
    /// the view's filter, which shows every row, protects none: anybody could attach a file to any submission by counting
    /// object ids. The add is kept to a feature the caller provably sent: a signed-in member who is its recorded creator,
    /// or a caller who names the feature's GlobalID in <c>parentGlobalId</c>, which only the client that made the feature
    /// knows, since the view shows no GlobalID to anyone. Graticula's form client sends it; an ArcGIS client adding
    /// through such a view anonymously is refused with this reason.
    /// </remarks>
    private static async Task<bool> AddRefusedThroughViewAsync(HttpContext context, long objectId, CancellationToken cancellation)
    {
        if (await SeenThroughViewAsync(context, [objectId], cancellation).ConfigureAwait(false) is not { } seen)
        {
            return false;
        }

        if (!seen.TryGetValue(objectId, out SeenFeature? feature))
        {
            await Refuse(context, 404, $"No feature {objectId} in this layer.").ConfigureAwait(false);
            return true;
        }

        PublishedLayer layer = (PublishedLayer)context.Items[ResolvedLayer]!;

        if (!CapabilityCeilings.Refuses(layer, "Query") || !CapabilityCeilings.Refuses(layer, "Update"))
        {
            return false;
        }

        RequestPrincipal? caller = context.Features.Get<RequestPrincipal>();
        bool created = caller is not null && !caller.Principal.IsAnonymous
            && feature.Creator is { } creator && string.Equals(creator, caller.QualifiedName, StringComparison.Ordinal);
        bool named = Guid.TryParse(context.Request.Query["parentGlobalId"].ToString(), out Guid parent)
            && feature.GlobalId == parent;

        if (created || named)
        {
            return false;
        }

        await Refuse(context, 403,
            $"'{layer.ServiceName}' takes new features and shows none, so an attachment is added here only to a feature "
            + "its caller sent: name the feature's GlobalID in 'parentGlobalId', or sign in as the member who created it.")
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>The GlobalIDs of these features, read from the layer; features without one are absent.</summary>
    private static async Task<IReadOnlyDictionary<long, Guid>> ParentGlobalIdsAsync(
        HttpContext context, PublishedLayer layer, IReadOnlyCollection<long> objectIds, CancellationToken cancellation)
    {
        Dictionary<long, Guid> found = [];
        ServiceContexts contexts = context.RequestServices.GetRequiredService<ServiceContexts>();
        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        if (GlobalIds.FieldOf(described.Fields) is not { } globalColumn || objectIds.Count == 0)
        {
            return found;
        }

        string identity = layer.Definition.IdentityColumn;

        foreach (long[] batch in objectIds.Chunk(500))
        {
            FeatureQuery query = new(
                batch.Length,
                fields: [identity, globalColumn],
                includeGeometry: false,
                identities: batch);

            await foreach (Feature feature in source.ReadAsync(query, cancellation).ConfigureAwait(false))
            {
                int idAt = feature.Schema.IndexOf(identity);
                int globalAt = feature.Schema.IndexOf(globalColumn);

                if (idAt >= 0 && globalAt >= 0 && feature[idAt] is { } id
                    && (feature[globalAt] is Guid guid || Guid.TryParse(feature[globalAt]?.ToString(), out guid)))
                {
                    found[Convert.ToInt64(id, CultureInfo.InvariantCulture)] = guid;
                }
            }
        }

        return found;
    }

    /// <summary>The object ids a <c>definitionExpression</c> matches, or null with the refusal written.</summary>
    private static async Task<IReadOnlyList<long>?> IdsMatchingAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        ServiceContexts contexts,
        HostSettings settings,
        string definition,
        CancellationToken cancellation)
    {
        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        if (layer is null)
        {
            return null;
        }

        (IFeatureSource source, LayerDescription described) =
            await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        QueryCollection asked = new(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["where"] = definition,
            ["returnIdsOnly"] = "true",
        });

        if (!FeatureServerQueryParameters.TryParse(
                asked,
                layer.Definition.IntegerIdentityColumn!,
                layer.Definition.Srid,
                described.Fields,
                out FeatureQuery? query,
                out _,
                out string? error,
                serverDefaultRecordCount: await ServerPageSize.OfAsync(context, cancellation).ConfigureAwait(false),
                serverMaximumRecordCount: settings.MaximumRecordCount))
        {
            await Refuse(context, 400, $"'definitionExpression': {error}").ConfigureAwait(false);
            return null;
        }

        // The same lease the query face takes before a count or an id list, inside the same bound.
        BudgetedFeatureSource? budgeted = source as BudgetedFeatureSource;

        using ConnectionBudget.Lease lease = budgeted is not null
            ? await budgeted.LeaseAsync(cancellation).ConfigureAwait(false)
            : default;

        if ((budgeted?.Inner ?? source) is not IFeatureSummaries summaries)
        {
            await Refuse(context, 400, "'definitionExpression' cannot be answered on this layer; pass 'objectIds'.")
                .ConfigureAwait(false);
            return null;
        }

        IReadOnlyList<long> matched = await summaries.ObjectIdsAsync(query, cancellation).ConfigureAwait(false);

        if (matched.Count > MostQueriedFeatures)
        {
            await Refuse(context, 400,
                $"'definitionExpression' matches {matched.Count} features and one request reads the attachments of "
                + $"at most {MostQueriedFeatures}. Narrow it, or ask in pages by 'objectIds'.").ConfigureAwait(false);
            return null;
        }

        return matched;
    }

    /// <summary>
    /// Whether a stored type is one a caller named — a full type, or a family such as <c>image/*</c>
    /// or ArcGIS's bare <c>image</c>.
    /// </summary>
    private static bool Matches(string stored, string asked)
    {
        string family = asked.EndsWith("/*", StringComparison.Ordinal) ? asked[..^2] : asked;

        return string.Equals(stored, asked, StringComparison.OrdinalIgnoreCase)
            || (!family.Contains('/', StringComparison.Ordinal)
                && stored.StartsWith(family + "/", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- replace ----------

    /// <summary>
    /// Replaces an attachment's bytes, keeping its id — <c>updateAttachment</c>.
    /// </summary>
    /// <remarks>
    /// <b>The id comes before the file, and is required to.</b> The body is read as it arrives, as
    /// <see cref="AddAsync"/> reads it, so the attachment the bytes are for has to be known by the
    /// time they start; the Maps SDK and Survey123 send <c>attachmentId</c> first.
    /// </remarks>
    private static async Task UpdateAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        long objectId,
        CatalogFallback catalog,
        LayerConnections connections,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, serviceName, layerId, catalog, connections, write: true, cancellation)
                .ConfigureAwait(false) is not { } store)
        {
            return;
        }

        if (await HiddenByViewAsync(context, objectId, cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()
            is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaximumBytes;
        }

        string? boundary = Boundary(context.Request.ContentType);

        if (boundary is null)
        {
            await Refuse(context, 400,
                "Post the file as multipart/form-data with 'attachmentId' and a part named "
                + "'attachment', which is what ArcGIS clients send.").ConfigureAwait(false);
            return;
        }

        int? attachmentId = null;
        string? replacedKeywords = Keywords(context.Request.Query["keywords"].ToString());
        MultipartReader reader = new(boundary, context.Request.Body, bufferSize: 1024 * 1024);
        MultipartSection? section;

        while ((section = await reader.ReadNextSectionAsync(cancellation).ConfigureAwait(false)) is not null)
        {
            if (!ContentDispositionHeaderValue.TryParse(
                    section.ContentDisposition, out ContentDispositionHeaderValue? disposition))
            {
                continue;
            }

            if (!disposition.IsFileDisposition())
            {
                if (string.Equals(disposition.Name.Value, "attachmentId", StringComparison.OrdinalIgnoreCase))
                {
                    using StreamReader text = new(section.Body);
                    string raw = (await text.ReadToEndAsync(cancellation).ConfigureAwait(false)).Trim();

                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    {
                        await Refuse(context, 400, $"'{raw}' is not an attachment id.").ConfigureAwait(false);
                        return;
                    }

                    attachmentId = parsed;
                }
                else if (string.Equals(disposition.Name.Value, "keywords", StringComparison.OrdinalIgnoreCase))
                {
                    using StreamReader text = new(section.Body);
                    replacedKeywords = Keywords(await text.ReadToEndAsync(cancellation).ConfigureAwait(false));
                }

                continue;
            }

            if (attachmentId is not { } id)
            {
                await Refuse(context, 400,
                    "'attachmentId' must be sent before the file, so the bytes can be written as they "
                    + "arrive. Nothing was replaced.").ConfigureAwait(false);
                return;
            }

            string name = SafeName(disposition.FileName.Value ?? disposition.Name.Value);

            (string sniffed, Stream content) = await ContentSniffer
                .SniffAsync(section.Body, cancellation).ConfigureAwait(false);

            await using LimitedStream limited = new(content, MaximumBytes);

            try
            {
                if (!await store.UpdateAsync(objectId, id, name, sniffed, section.ContentType, limited, cancellation, replacedKeywords)
                        .ConfigureAwait(false))
                {
                    await Refuse(context, 404, $"No attachment {id} on feature {objectId}. Nothing was replaced.")
                        .ConfigureAwait(false);
                    return;
                }

                // D-589: a 'keywords' part after the file, as for addAttachment. The bytes are already replaced, so a
                // store with nowhere to keep keywords says so and says that.
                if (await LateKeywordsAsync(reader, cancellation).ConfigureAwait(false) is { } late
                    && !string.Equals(late, replacedKeywords, StringComparison.Ordinal))
                {
                    try
                    {
                        await store.SetKeywordsAsync(objectId, id, late, cancellation).ConfigureAwait(false);
                    }
                    catch (AttachmentKeywordsNotKeptException unkept)
                    {
                        await Refuse(context, 400, unkept.Message + " The file was replaced; its keywords were not.")
                            .ConfigureAwait(false);
                        return;
                    }
                }

                await AuditAsync(
                    context, audit, $"{serviceName}/{layerId}", objectId, name, sniffed, cancellation)
                    .ConfigureAwait(false);
                await RaiseAsync(context, "AttachmentsUpdated", objectId, [id], cancellation).ConfigureAwait(false);

                await Results.Json(new
                {
                    updateAttachmentResult = new { objectId = id, globalId = (string?)null, success = true },
                }).ExecuteAsync(context).ConfigureAwait(false);
            }
            catch (AttachmentTooLargeException)
            {
                await Refuse(context, 413,
                    $"An attachment may be at most {MaximumBytes / 1048576} MB. Nothing was replaced.")
                    .ConfigureAwait(false);
            }
            catch (AttachmentQuotaExceededException e)
            {
                await Refuse(context, 507, e.Message).ConfigureAwait(false);
            }
            catch (AttachmentKeywordsNotKeptException unkept)
            {
                await Refuse(context, 400, unkept.Message).ConfigureAwait(false);
            }

            return;
        }

        await Refuse(context, 400, "No file part was found in the request.").ConfigureAwait(false);
    }

    /// <summary>
    /// The <c>keywords</c> part sent after the file, read from the sections that remain — D-589: ArcGIS does not depend on
    /// part order. The last non-empty one wins, as a form field sent twice does; null when there is none.
    /// </summary>
    private static async Task<string?> LateKeywordsAsync(MultipartReader reader, CancellationToken cancellation)
    {
        string? late = null;
        MultipartSection? section;

        while ((section = await reader.ReadNextSectionAsync(cancellation).ConfigureAwait(false)) is not null)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out ContentDispositionHeaderValue? disposition)
                && !disposition.IsFileDisposition()
                && string.Equals(disposition.Name.Value, "keywords", StringComparison.OrdinalIgnoreCase))
            {
                using StreamReader text = new(section.Body);
                late = Keywords(await text.ReadToEndAsync(cancellation).ConfigureAwait(false)) ?? late;
            }

            // Anything else — a second file, f=json — is read past and not kept, as it was before.
        }

        return late;
    }

    /// <summary>Keywords as stored: trimmed, at most 255 characters, null when none were sent.</summary>
    private static string? Keywords(string? sent)
    {
        string trimmed = (sent ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed.Length > 255 ? trimmed[..255] : trimmed;
    }

    // ---------- download ----------

    /// <summary>
    /// Streams an attachment back.
    /// </summary>
    /// <remarks>
    /// <b>Three headers do the security here, and none of them is optional.</b>
    /// <c>Content-Disposition: attachment</c> so nothing renders inline;
    /// <c>X-Content-Type-Options: nosniff</c> so a browser does not overrule the
    /// type with its own guess; and a <c>Content-Security-Policy</c> that
    /// forbids execution, for the case where a browser reaches the bytes anyway.
    /// ADR-013 §4d requires the first two and a separate origin or a CSP for the
    /// third — and a separate origin is a deployment this product does not have.
    /// </remarks>
    private static async Task DownloadAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        long objectId,
        int attachmentId,
        CatalogFallback catalog,
        LayerConnections connections,
        AttachmentBuffer buffer,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, serviceName, layerId, catalog, connections, write: false, cancellation)
                .ConfigureAwait(false) is not { } store)
        {
            return;
        }

        if (await HiddenByViewAsync(context, objectId, cancellation).ConfigureAwait(false))
        {
            return;
        }

        OpenAttachment? open = await store.OpenAsync(attachmentId, cancellation).ConfigureAwait(false);

        try
        {
            await WriteAsync(context, open, objectId, attachmentId, buffer, cancellation).ConfigureAwait(false);
        }
        finally
        {
            if (open is not null)
            {
                await open.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Writes an opened attachment, buffered when it is small enough and there is room.</summary>
    /// <remarks>
    /// <b>Buffered: read whole, the connection given back, then written — owner decision 2026-10-13, ADR-013
    /// condition 2.</b> Streamed, a slow client holds one of the attachment pool's eight connections for as long
    /// as it reads; a one-megabyte photo held one for six seconds over a slow phone (benchmarks/attachment-pool).
    /// <see cref="AttachmentBuffer"/> decides, by size and by what is already held; when it says no, this streams
    /// exactly as before. Disposing <paramref name="open"/> early is safe: the caller's dispose of an already
    /// disposed attachment does nothing.
    /// </remarks>
    private static async Task WriteAsync(
        HttpContext context,
        OpenAttachment? open,
        long objectId,
        int attachmentId,
        AttachmentBuffer buffer,
        CancellationToken cancellation)
    {
        if (open is null || open.Info.FeatureId != objectId)
        {
            // The feature check matters: without it an attachment id is a
            // guessable integer that reaches any attachment in the layer,
            // including one on a feature the caller could not otherwise reach
            // once row filtering exists.
            await Refuse(context, 404, $"No attachment {attachmentId} on feature {objectId}.")
                .ConfigureAwait(false);
            return;
        }

        HttpResponse response = context.Response;

        response.ContentType = open.Info.ContentType;
        response.ContentLength = open.Info.Size;
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";

        // The filename is data. ContentDispositionHeaderValue quotes and encodes
        // it, so a name containing a quote, a semicolon or a newline cannot
        // break out of the header — which is how a filename becomes a second
        // header nobody sent.
        ContentDispositionHeaderValue disposition = new("attachment");
        disposition.SetHttpFileName(open.Info.Name);
        response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();

        using IDisposable? room = buffer.TryReserve(open.Info.Size);

        if (room is null)
        {
            await open.Content.CopyToAsync(response.Body, cancellation).ConfigureAwait(false);
            return;
        }

        int size = (int)open.Info.Size;
        byte[] bytes = ArrayPool<byte>.Shared.Rent(size);

        try
        {
            int read = 0;

            while (read < size)
            {
                int n = await open.Content.ReadAsync(bytes.AsMemory(read, size - read), cancellation)
                    .ConfigureAwait(false);

                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            // The connection goes back here, before the first byte reaches the client.
            await open.DisposeAsync().ConfigureAwait(false);

            await response.Body.WriteAsync(bytes.AsMemory(0, read), cancellation).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    // ---------- upload ----------

    /// <summary>
    /// Stores an attachment, reading it from the request as it arrives.
    /// </summary>
    /// <remarks>
    /// <b><see cref="MultipartReader"/> rather than <c>IFormFile</c>.</b> The
    /// form binder buffers anything past a threshold to a temporary file, which
    /// is still buffering the whole payload at a layer — the thing ADR-013 §4a
    /// says not to do. Reading the section directly means the bytes go from the
    /// socket to PostgreSQL without stopping.
    /// </remarks>
    private static async Task AddAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        long objectId,
        CatalogFallback catalog,
        LayerConnections connections,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, serviceName, layerId, catalog, connections, write: true, cancellation, adding: true)
                .ConfigureAwait(false) is not { } store)
        {
            return;
        }

        if (await AddRefusedThroughViewAsync(context, objectId, cancellation).ConfigureAwait(false))
        {
            return;
        }

        // <b>Kestrel's own limit is raised here, beside the cap it has to
        // clear.</b> The default is 30 MB, which is well under the 128 MB this
        // endpoint documents — so an upload inside the stated limit was refused
        // by the framework, as a 500 telling the caller the server had failed.
        //
        // That is the third time this exact shape has appeared: an undocumented
        // framework limit firing ahead of a designed one and blaming the wrong
        // party. The pattern is now named in security.md rather than fixed a
        // fourth time by surprise.
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()
            is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaximumBytes;
        }

        string? boundary = Boundary(context.Request.ContentType);

        if (boundary is null)
        {
            await Refuse(context, 400,
                "Post the file as multipart/form-data with a part named 'attachment', which is "
                + "what ArcGIS clients send.").ConfigureAwait(false);
            return;
        }

        // <b>The buffer size is not a default worth keeping.</b> MultipartReader
        // reads through a 4 KB buffer and scans every byte for the boundary, and
        // measured on a 40 MB upload that was 8.2 seconds — about 5 MB/s — while
        // PostgreSQL wrote the same 640 chunks in 191 ms. The database was never
        // the bottleneck; the framing was.
        string? keywords = Keywords(context.Request.Query["keywords"].ToString());
        MultipartReader reader = new(boundary, context.Request.Body, bufferSize: 1024 * 1024);
        MultipartSection? section;

        while ((section = await reader.ReadNextSectionAsync(cancellation).ConfigureAwait(false))
               is not null)
        {
            if (!ContentDispositionHeaderValue.TryParse(
                    section.ContentDisposition, out ContentDispositionHeaderValue? disposition))
            {
                continue;
            }

            if (!disposition.IsFileDisposition())
            {
                // ADR-287 §5.2: the question an attachment answers. A part before the file is stored with it; one
                // after it is read once the bytes are written, and set on the stored attachment (LateKeywordsAsync).
                if (string.Equals(disposition.Name.Value, "keywords", StringComparison.OrdinalIgnoreCase))
                {
                    using StreamReader text = new(section.Body);
                    keywords = Keywords(await text.ReadToEndAsync(cancellation).ConfigureAwait(false));
                }

                continue;
            }

            // The filename is data, never a path (security.md). Only the last
            // segment survives, and anything that could traverse is stripped —
            // it is a label shown to a person, and it never reaches a filesystem
            // call or a URL path.
            string name = SafeName(disposition.FileName.Value ?? disposition.Name.Value);

            (string sniffed, Stream content) = await ContentSniffer
                .SniffAsync(section.Body, cancellation).ConfigureAwait(false);

            await using LimitedStream limited = new(content, MaximumBytes);

            try
            {
                int id = await store.AddAsync(
                    objectId, name, sniffed, section.ContentType, limited, cancellation, keywords)
                    .ConfigureAwait(false);

                // <b>A part after the file still counts</b> (D-589, 2026-12-10): ArcGIS does not depend on the order
                // of a form's parts, and a client that sent 'keywords' last lost them here without a word. A store
                // with nowhere to keep them refuses, and the attachment just written goes, so "nothing was stored"
                // stays true whichever order the parts came in.
                if (await LateKeywordsAsync(reader, cancellation).ConfigureAwait(false) is { } late
                    && !string.Equals(late, keywords, StringComparison.Ordinal))
                {
                    try
                    {
                        await store.SetKeywordsAsync(objectId, id, late, cancellation).ConfigureAwait(false);
                    }
                    catch (AttachmentKeywordsNotKeptException)
                    {
                        await store.DeleteAsync([id], CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }
                }

                await AuditAsync(
                    context, audit, $"{serviceName}/{layerId}", objectId, name, sniffed,
                    cancellation)
                    .ConfigureAwait(false);
                await RaiseAsync(context, "AttachmentsCreated", objectId, [id], cancellation).ConfigureAwait(false);

                await Results.Json(new
                {
                    addAttachmentResult = new { objectId = id, globalId = (string?)null, success = true },
                }).ExecuteAsync(context).ConfigureAwait(false);
            }
            catch (AttachmentTooLargeException)
            {
                await Refuse(context, 413,
                    $"An attachment may be at most {MaximumBytes / 1048576} MB. Nothing was stored.")
                    .ConfigureAwait(false);
            }
            catch (AttachmentQuotaExceededException e)
            {
                await Refuse(context, 507, e.Message).ConfigureAwait(false);
            }
            catch (AttachmentKeywordsNotKeptException unkept)
            {
                await Refuse(context, 400, unkept.Message).ConfigureAwait(false);
            }
            catch (Exception missing)
                when (missing is AttachmentFeatureMissingException
                    || (missing is Npgsql.PostgresException foreign
                        && foreign.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation))
            {
                // <b>The feature is not there, and saying so is the whole answer.</b> The companion
                // table references the layer, so the insert is refused by the database; until
                // 2026-09-15 that reached the exception handler as *a database this server depends
                // on is unreachable*, and the access log recorded it as 200.
                await Refuse(context, 404,
                    $"There is no feature {objectId} in this layer, so nothing was attached.")
                    .ConfigureAwait(false);
            }

            return;
        }

        await Refuse(context, 400, "No file part was found in the request.").ConfigureAwait(false);
    }

    // ---------- deletion ----------

    private static async Task DeleteAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        long objectId,
        CatalogFallback catalog,
        LayerConnections connections,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, serviceName, layerId, catalog, connections, write: true, cancellation)
                .ConfigureAwait(false) is not { } store)
        {
            return;
        }

        if (await HiddenByViewAsync(context, objectId, cancellation).ConfigureAwait(false))
        {
            return;
        }

        string raw = context.Request.HasFormContentType
            ? context.Request.Form["attachmentIds"].ToString()
            : context.Request.Query["attachmentIds"].ToString();

        List<int> ids = [];

        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries
                                               | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, CultureInfo.InvariantCulture, out int id))
            {
                await Refuse(context, 400, $"'{part}' is not an attachment id.").ConfigureAwait(false);
                return;
            }

            ids.Add(id);
        }

        if (ids.Count == 0)
        {
            await Refuse(context, 400, "'attachmentIds' is required, comma separated.")
                .ConfigureAwait(false);
            return;
        }

        // Only this feature's. An attachment id is a guessable integer and a
        // delete that ignored the feature would let one caller remove another
        // feature's photographs by counting.
        HashSet<int> mine =
        [
            .. (await store.ListAsync(objectId, cancellation).ConfigureAwait(false)).Select(a => a.Id),
        ];

        IReadOnlyList<int> removed = await store
            .DeleteAsync([.. ids.Where(mine.Contains)], cancellation)
            .ConfigureAwait(false);

        await AuditAsync(
            context, audit, $"{serviceName}/{layerId}", objectId,
            string.Join(",", removed), "delete", cancellation).ConfigureAwait(false);

        if (removed.Count > 0)
        {
            await RaiseAsync(context, "AttachmentsDeleted", objectId, removed, cancellation).ConfigureAwait(false);
        }

        await Results.Json(new
        {
            // <b>A failure says why — 2026-09-15.</b> It said `success: false` and nothing else, so a
            // client that shows the reason had none to show.
            deleteAttachmentResults = ids.Select(id => removed.Contains(id)
                ? (object)new { objectId = id, globalId = (string?)null, success = true }
                : new
                {
                    objectId = id,
                    globalId = (string?)null,
                    success = false,
                    error = new { code = 404, description = $"No attachment {id} on feature {objectId}." },
                }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ---------- shared ----------

    /// <summary>
    /// Resolves the layer, checks the caller may do this, and returns its store.
    /// </summary>
    /// <remarks>
    /// <b>Reading an attachment is governed by the layer's sharing, and writing
    /// one by the edit privilege.</b> An attachment is part of a feature, so
    /// anybody who may read the feature may read what is attached to it — and
    /// adding one is an edit, because it changes what the layer holds.
    /// </remarks>
    /// <summary>Where <see cref="ResolveAsync"/> leaves the layer it resolved, for <see cref="RaiseAsync"/>.</summary>
    private static readonly object ResolvedLayer = new();

    /// <summary>
    /// Raises the attachment event a write was (ADR-266 condition 1): <c>AttachmentsCreated</c>, <c>AttachmentsUpdated</c>
    /// or <c>AttachmentsDeleted</c>, with the feature and the attachments it touched.
    /// </summary>
    private static Task RaiseAsync(HttpContext context, string changeType, long objectId, IEnumerable<int> attachmentIds, CancellationToken cancellation)
    {
        // ADR-369: nobody else sees a named version's change until it is posted, and the post raises its own event.
        if (context.Items[ResolvedLayer] is not PublishedLayer { VersionId: null } layer || context.RequestServices.GetService<WebhookRaiser>() is not { } raiser)
        {
            return Task.CompletedTask;
        }

        System.Text.Json.Nodes.JsonObject detail = new()
        {
            ["attachments"] = new System.Text.Json.Nodes.JsonObject
            {
                ["parentObjectId"] = objectId,
                ["attachmentIds"] = new System.Text.Json.Nodes.JsonArray([.. attachmentIds.Select(id => (System.Text.Json.Nodes.JsonNode?)id)]),
            },
        };

        // ADR-311 §5.11: the window for its changesUrl, from when this request found the layer to now. The attachment
        // record stamps a change at its commit, which is inside it.
        if (WebhookRaiser.TracksChanges(layer) && context.Items[ResolvedAt] is DateTimeOffset began)
        {
            detail[WebhookEvents.ServerGensKey] = WebhookEvents.Gens(WebhookEvents.Window(began, DateTimeOffset.UtcNow));
        }

        return raiser.RaiseChangeAsync(layer.ServiceId, layer.ServiceName, layer.Folder, layer.LayerIndex, changeType, detail, cancellation);
    }

    /// <summary>Where <see cref="ResolveAsync"/> leaves the moment it resolved the layer, for <see cref="RaiseAsync"/>.</summary>
    private static readonly object ResolvedAt = new();

    private static async Task<IAttachmentStore?> ResolveAsync(
        HttpContext context,
        string serviceName,
        int layerId,
        CatalogFallback catalog,
        LayerConnections connections,
        bool write,
        CancellationToken cancellation,
        bool adding = false)
    {
        // Folder, then sharing, then status — through the one resolver, so this
        // surface cannot drift from the query endpoint's answers.
        PublishedLayer? layer = await ServiceLookup
            .LayerAsync(context, catalog, serviceName, layerId, cancellation)
            .ConfigureAwait(false);

        if (layer is null)
        {
            return null;
        }

        // <b>Whose layer it is — ADR-075.</b> This asked for the privilege alone, so an attachment
        // could be added to any layer the caller could read; it asks what every other write asks.
        // ADR-300 §5.8: a picture is added to a record of the Inbox by whoever the Inbox shows it to; existing ones are not
        // changed there, so only an add rides on the view's Update.
        if (write && !await Authorize.RequireEditAsync(context, Privilege.FeaturesEdit, layer, addsOnly: adding, updatesThroughView: adding)
                .ConfigureAwait(false))
        {
            return null;
        }

        // <b>A read of an attachment is a read of its feature, and asks what a query asks — 2026-11-16.</b> The query,
        // renderer, tile and document faces each refuse a service whose owner turned Query off; this one did not, and a
        // form's public Create-only answers view handed every submission's photographs to anybody counting object ids.
        if (!write && CapabilityCeilings.Refuses(layer, "Query"))
        {
            await Refuse(context, 403, CapabilityCeilings.Explain(layer, "Query")).ConfigureAwait(false);
            return null;
        }

        // ADR-369: the version it names is the caller's to edit, and nobody else has it open.
        if (write && layer.ServiceBranchVersioned
            && await BranchVersioning.EditRefusalAsync(context, layer, cancellation).ConfigureAwait(false) is { } held)
        {
            await Refuse(context, held.Status, held.Message).ConfigureAwait(false);
            return null;
        }

        // Kept for the write's webhook event (ADR-266 condition 1), which needs the layer's service and index.
        context.Items[ResolvedLayer] = layer;
        context.Items[ResolvedAt] = DateTimeOffset.UtcNow;

        (IAttachmentStore? store, int status, string? refusal) = await StoreOfAsync(context, layer, connections, cancellation).ConfigureAwait(false);

        if (store is null)
        {
            await Refuse(context, status, refusal!).ConfigureAwait(false);
            return null;
        }

        return store;
    }

    /// <summary>
    /// The store that holds a layer's attachments — the layer's own, or a view's source layer's — or the status and reason
    /// none is: the checks every attachment door makes after the layer is resolved, here once so a report reading a form's
    /// photographs (ADR-301 §5.5) reads them by the same rules.
    /// </summary>
    internal static async Task<(IAttachmentStore? Store, int Status, string? Refusal)> StoreOfAsync(
        HttpContext context, PublishedLayer layer, LayerConnections connections, CancellationToken cancellation)
    {
        // <b>Both halves of the question, because this endpoint runs DDL.</b>
        // `PostGisAttachmentStore.EnsureTableAsync` issues `create table if not
        // exists` in the *layer's own* schema, so the guard has to be the same one
        // the field endpoints use rather than the weaker half of it.
        //
        // <b>`IsHosted` alone was the guard until 2026-09-09, and it is not enough
        // — ADR-058 §5h, arriving here second.</b> `IsHosted` says the layer's
        // *source* is the datastore and says nothing about the schema: a datastore
        // source can serve any schema of that database, and the conformance fixture
        // publishes one that does. §5h found exactly this in the field endpoints,
        // fixed it there, wrote the paragraph — *hosted is not the same as we made
        // this table* — and the correction did not carry to this file. That is
        // CLAUDE.md §2's *what else carries this?* missing an instance, and the
        // answer to *what else* was one grep for `AlterableSchema` away.
        //
        // <b>One condition, two sentences</b>, because the two states need
        // different words: a registered layer is somebody else's database, and a
        // datastore layer in a schema we did not create is our database and still
        // not our table.
        // <b>A hosted layer in a schema this server did not create keeps none</b>: its companion table would be created in
        // somebody else's schema of our own database, which nothing asked for (ADR-058 §5h).
        if (layer.Definition.IsHosted
            && !HostedDataEndpoints.AlterableSchema(layer.Definition.IsHosted, layer.Definition.SchemaName))
        {
            return (null, 501,
                $"Attachments are not available on '{layer.Definition.Name}' because it is served from the "
                + $"'{layer.Definition.SchemaName}' schema, which this server did not create. Attachments need a companion "
                + "table beside the layer's own, and this server creates tables only in the schema it made.");
        }

        // <b>ADR-207: a registered layer keeps them where an administrator switched them on</b> — beside its table in
        // its own database, or in the datastore — and none until then.
        if (!layer.Definition.IsHosted && !layer.KeepsAttachments)
        {
            return (null, 501,
                $"'{layer.Definition.Name}' keeps no attachments. An administrator switches them on with "
                + $"POST /admin/layers/{layer.Definition.Name}/attachments, choosing beside its table or in the datastore "
                + "(ADR-207).");
        }

        // <b>A view's attachments are its source layer's — ADR-113, measured 2026-11-09.</b> A view is a PostgreSQL view,
        // and the companion table cannot hold a foreign key to one: the first photograph added through a survey view
        // answered 500, "referenced relation … is not a table". The source's table holds the rows, so it holds their
        // attachments, and its foreign key still refuses one for a feature that is not there.
        // ViewOf names the source service; a view's layers keep their source's indexes (ADR-113).
        if (layer.ViewOf is { } source
            && (await context.RequestServices.GetRequiredService<PostgresLayerCatalog>().ListAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(l => l.ServiceId == source && l.LayerIndex == layer.LayerIndex) is { } underlying)
        {
            return (connections.AttachmentsFor(underlying), 200, null);
        }

        return (connections.AttachmentsFor(layer), 200, null);
    }

    /// <summary>Only the last path segment, and nothing that could traverse.</summary>
    private static string SafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "attachment";
        }

        string last = name.Replace('\\', '/').Split('/')[^1];
        Span<char> cleaned = stackalloc char[Math.Min(last.Length, 200)];
        int written = 0;

        foreach (char c in last)
        {
            if (written == cleaned.Length)
            {
                break;
            }

            // Control characters out: they are what turns a filename into an
            // extra header line. Everything printable stays, because the name is
            // the uploader's and mangling it loses information for no gain once
            // the header encodes it properly.
            cleaned[written++] = char.IsControl(c) ? '_' : c;
        }

        string safe = new string(cleaned[..written]).Trim().TrimStart('.');
        return safe.Length == 0 ? "attachment" : safe;
    }

    private static string? Boundary(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? media)
        && media.Boundary.HasValue
            ? HeaderUtilities.RemoveQuotes(media.Boundary).Value
            : null;

    private static Task AuditAsync(
        HttpContext context,
        IAuditLog audit,
        string layerName,
        long objectId,
        string name,
        string what,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return audit.RecordAsync(
            new AuditEvent(
                current.Principal.Id,
                current.Principal.Name,
                CallerAddress.Of(context)?.ToString(),
                "layer.attachment",
                $"{layerName}/{objectId}",
                System.Text.Json.JsonSerializer.Serialize(new { name, what }),
                true),
            cancellation);
    }

    private static Task Refuse(HttpContext context, int code, string message) =>
        Results.Json(new { error = new { code, message, details = Array.Empty<string>() } }, statusCode: code)
            .ExecuteAsync(context);
}

/// <summary>A stream that refuses to yield more than a fixed number of bytes.</summary>
/// <remarks>
/// <b>The cap has to be enforced while reading, not before.</b> A
/// <c>Content-Length</c> is whatever the client wrote in it, and a chunked
/// upload does not carry one at all — so the only honest place to stop is at the
/// byte that crosses the line.
/// </remarks>
internal sealed class LimitedStream(Stream inner, long limit) : Stream
{
    private long _read;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

    public override Task<int> ReadAsync(
        byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Count(int got)
    {
        _read += got;

        if (_read > limit)
        {
            throw new AttachmentTooLargeException(
                $"The upload passed {limit:N0} bytes and was stopped.");
        }

        return got;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}

/// <summary>An upload exceeded the per-attachment cap.</summary>
internal sealed class AttachmentTooLargeException(string message) : Exception(message);
