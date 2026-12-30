using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Providers.PostGis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Graticula.Host;

/// <summary>
/// Branch versioning on a hosted feature service — ADR-369: which services can have it, the owner's switch, what a request
/// that names a version reads and writes, and what the documents say.
/// </summary>
/// <remarks>
/// <b>A version is bound where the service is looked up.</b> <see cref="ServiceLookup"/> is the one door every face takes, so
/// a <c>gdbVersion</c> on a query, a related-records query, an export or an edit reaches the version's rows without any of
/// them knowing there are versions; and a request that names one on a service without them is answered as it always was.
/// </remarks>
internal static class BranchVersioning
{
    /// <summary>What ArcGIS calls the default version of a branch-versioned service.</summary>
    public const string DefaultName = "sde.DEFAULT";

    /// <summary>How long an unused lock stands (INFERRED, ADR-369 §5.9 c). Every use of its session renews it.</summary>
    public const int LockSeconds = 3600;

    private const string BoundKey = "gis-branch-version";
    private const string SavedKey = "gis-branch-version-saved";

    /// <summary>What reads or writes the default version's tables themselves, and so cannot be asked of another version.</summary>
    private static readonly HashSet<string> DefaultOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "createReplica", "synchronizeReplica", "unRegisterReplica", "extractChanges", "append",
    };

    /// <summary>The faces whose requests may name a version.</summary>
    private static readonly HashSet<string> Faces = new(StringComparer.OrdinalIgnoreCase)
    {
        "FeatureServer", "MapServer", "UtilityNetworkServer", "TraceNetworkServer", "ParcelFabricServer", "ValidationServer",
    };

    /// <summary>Whether a version's name is the default version's: none, <c>sde.DEFAULT</c> or <c>DEFAULT</c>, in any case.</summary>
    /// <param name="name">What was sent.</param>
    /// <returns>True when it is.</returns>
    public static bool IsDefault(string? name) => string.IsNullOrWhiteSpace(name)
        || name.Trim().Equals(DefaultName, StringComparison.OrdinalIgnoreCase)
        || name.Trim().Equals("DEFAULT", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why a service cannot be branch versioned, or null when it can.</summary>
    /// <param name="service">The service.</param>
    /// <returns>The reason, or null.</returns>
    public static string? Refusal(PublishedService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (service.LayersAndTables.Count == 0)
        {
            return "The service has no layers to keep versions of.";
        }

        if (service.ViewOf is not null)
        {
            return "A view shows its source's rows. Turn on versioning for the source service.";
        }

        if (service.LayersAndTables.FirstOrDefault(l => !l.Definition.IsHosted) is { } registered)
        {
            return $"Layer '{registered.Definition.Name}' is not hosted. Versions are kept for hosted layers only.";
        }

        if (service.LayersAndTables.FirstOrDefault(l => l.Definition.IntegerIdentityColumn is null) is { } unnamed)
        {
            return $"Layer '{unnamed.Definition.Name}' has no integer object id, so its changes cannot be named.";
        }

        return null;
    }

    /// <summary>Whether this caller manages every version of a service: its owner, or an administrator of all content.</summary>
    /// <param name="service">The service.</param>
    /// <param name="current">The caller.</param>
    /// <returns>True when they do.</returns>
    public static bool Administers(PublishedService service, RequestPrincipal current) =>
        !current.Principal.IsAnonymous
        && (current.Authorization.Allows(Privilege.AdminManageAllContent) || service.Owner == current.Principal.Id);

    /// <summary>Whether this caller may see a version.</summary>
    /// <param name="version">It.</param>
    /// <param name="service">Its service.</param>
    /// <param name="current">The caller.</param>
    /// <returns>True when they may.</returns>
    public static bool MaySee(BranchVersion version, PublishedService service, RequestPrincipal current) =>
        version.Access is BranchAccess.Public or BranchAccess.Protected || MayManage(version, service, current);

    /// <summary>Whether this caller may change a version itself: its owner, the service's, or an administrator.</summary>
    /// <param name="version">It.</param>
    /// <param name="service">Its service.</param>
    /// <param name="current">The caller.</param>
    /// <returns>True when they may.</returns>
    public static bool MayManage(BranchVersion version, PublishedService service, RequestPrincipal current) =>
        !current.Principal.IsAnonymous && (version.Owner == current.Principal.Id || Administers(service, current));

    /// <summary>Whether this caller may edit in a version, where they may edit the service at all.</summary>
    /// <param name="version">It.</param>
    /// <param name="service">Its service.</param>
    /// <param name="current">The caller.</param>
    /// <returns>True when they may.</returns>
    public static bool MayEdit(BranchVersion version, PublishedService service, RequestPrincipal current) =>
        version.Access == BranchAccess.Public || MayManage(version, service, current);

    /// <summary>One of several versions by the name or id a client sends: <c>owner.name</c>, or its GUID.</summary>
    /// <param name="versions">The versions the caller may see.</param>
    /// <param name="asked">What was sent.</param>
    /// <returns>It, or null.</returns>
    public static BranchVersion? Named(IEnumerable<BranchVersion> versions, string asked)
    {
        string name = asked.Trim();
        return versions.FirstOrDefault(v => v.QualifiedName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? (Guid.TryParse(name, out Guid id) ? versions.FirstOrDefault(v => v.Id == id) : null);
    }

    /// <summary>A parameter from the query, or from a form.</summary>
    /// <param name="context">The request.</param>
    /// <param name="name">Its name.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, or null when it was not sent.</returns>
    public static async Task<string?> AskedAsync(HttpContext context, string name, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Request.Query.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues sent) && !string.IsNullOrWhiteSpace(sent))
        {
            return sent.ToString();
        }

        // <b>An upload is read twice here</b>: by this, for the version it names wherever in the form it stands, and by the
        // attachment endpoint, which reads it as it arrives. So it is kept (on disk past 30 KB) and read again from the start.
        if (context.Request.HasFormContentType && !context.Request.Body.CanSeek
            && context.Request.ContentType!.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
        {
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit
                && Face(context) is { Length: > 0 } face && face[^1].EndsWith("Attachment", StringComparison.OrdinalIgnoreCase))
            {
                limit.MaxRequestBodySize = AttachmentEndpoints.MaximumBytes;
            }

            context.Request.EnableBuffering();
        }

        return context.Request.HasFormContentType
            && (await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)).TryGetValue(name, out sent)
            && !string.IsNullOrWhiteSpace(sent)
                ? sent.ToString()
                : null;
    }

    /// <summary>The version this request reads and writes, when it names one.</summary>
    /// <param name="context">The request.</param>
    /// <returns>It, or null for the default version.</returns>
    public static BranchVersion? Bound(HttpContext context) =>
        context.Items.TryGetValue(BoundKey, out object? bound) ? bound as BranchVersion : null;

    /// <summary>The service as the request's version has it, or null with the refusal written.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service, which the caller may read.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public static async Task<PublishedService?> BindAsync(HttpContext context, PublishedService service, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(service);

        if (service.BranchVersionedAt is null || Face(context) is not { } within)
        {
            return service;
        }

        string? asked = await AskedAsync(context, "gdbVersion", cancellation).ConfigureAwait(false);

        // <b>ArcGIS Pro sends both on every read</b>: the version, and the moment its document gave as last changed. At or
        // after that moment the version is what it is now, so the moment is taken out and the tables themselves answer.
        DateTimeOffset? moment = asked is not null && long.TryParse(
            await AskedAsync(context, "historicMoment", cancellation).ConfigureAwait(false), NumberStyles.None, CultureInfo.InvariantCulture, out long ms)
            && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

        if (IsDefault(asked))
        {
            if (moment is { } then && then.ToUnixTimeMilliseconds() >= DefaultModified(service).ToUnixTimeMilliseconds())
            {
                WithoutMoment(context);
            }

            return service;
        }

        async Task<PublishedService?> RefuseAsync(int status, string message)
        {
            await Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status)
                .ExecuteAsync(context).ConfigureAwait(false);
            return null;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IReadOnlyList<BranchVersion> versions = await context.RequestServices.GetRequiredService<IBranchVersionStore>()
            .ListAsync(service.Id, cancellation).ConfigureAwait(false);

        // One sentence for a version that is not there and one the caller may not see, so the second is not learnt by asking.
        if (Named(versions.Where(v => MaySee(v, service, current)), asked!) is not { } version)
        {
            return await RefuseAsync(400, $"The version '{asked!.Trim()}' does not exist, or you may not see it.").ConfigureAwait(false);
        }

        if (within.FirstOrDefault(DefaultOnly.Contains) is { } operation)
        {
            return await RefuseAsync(400,
                $"{operation} works on the default version only. Post '{version.QualifiedName}' first, or send no gdbVersion.")
                .ConfigureAwait(false);
        }

        LayerConnections connections = context.RequestServices.GetRequiredService<LayerConnections>();
        bool saved = false;

        if (await AskedAsync(context, "historicMoment", cancellation).ConfigureAwait(false) is not null)
        {
            if (moment is { } then && then.ToUnixTimeMilliseconds() < version.Modified.ToUnixTimeMilliseconds()
                && await SessionBeganAsync(context, connections, service, version, cancellation).ConfigureAwait(false) is { } began)
            {
                // Somebody else has it open for editing: a reader from before keeps the version as it was saved.
                saved = then < began;
            }
            else if (moment is null || moment.Value.ToUnixTimeMilliseconds() < version.Common.ToUnixTimeMilliseconds())
            {
                return await RefuseAsync(400,
                    $"'historicMoment' must be milliseconds since 1970-01-01 UTC, and not before {version.Common.ToUnixTimeMilliseconds()}, when "
                    + $"'{version.QualifiedName}' last took the default version's changes. Read its document again, or send no historicMoment.").ConfigureAwait(false);
            }

            WithoutMoment(context);
        }

        int? only = within.Length > 0 && int.TryParse(within[0], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;

        foreach (PublishedLayer layer in service.LayersAndTables.Where(l => only is null || l.LayerIndex == only))
        {
            await connections.BranchesFor(layer).EnsureAsync(layer.Definition, version.Id, version.Common, cancellation, saved).ConfigureAwait(false);
        }

        context.Items[BoundKey] = version;
        context.Items[SavedKey] = saved;
        return service.InVersion(l => In(l, version.Id, saved));
    }

    /// <summary>
    /// The whole service in the version a request reads, for a request that named one of its layers; null when it is read as it
    /// was saved, or at a moment.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service, as the catalogue has it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public static async Task<PublishedService?> WholeAsync(HttpContext context, PublishedService service, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(service);

        if (Bound(context) is not { } version)
        {
            return await AskedAsync(context, "historicMoment", cancellation).ConfigureAwait(false) is null ? service : null;
        }

        if (context.Items.TryGetValue(SavedKey, out object? as_) && as_ is true)
        {
            return null;
        }

        LayerConnections connections = context.RequestServices.GetRequiredService<LayerConnections>();

        foreach (PublishedLayer layer in service.LayersAndTables)
        {
            await connections.BranchesFor(layer).EnsureAsync(layer.Definition, version.Id, version.Common, cancellation).ConfigureAwait(false);
        }

        return service.InVersion(l => In(l, version.Id));
    }

    /// <summary>When the session that is editing a version began, or null when nobody is.</summary>
    private static async Task<DateTimeOffset?> SessionBeganAsync(
        HttpContext context, LayerConnections connections, PublishedService service, BranchVersion version, CancellationToken cancellation)
    {
        DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

        if (!(await context.RequestServices.GetRequiredService<IBranchVersionStore>().LocksAsync(service.Id, cancellation).ConfigureAwait(false))
                .Any(l => l.VersionId == version.Id && l.Writes && l.Stands(now)))
        {
            return null;
        }

        PublishedLayer first = service.LayersAndTables[0];
        await connections.BranchesFor(first).EnsureAsync(first.Definition, version.Id, version.Common, cancellation).ConfigureAwait(false);
        return await connections.BranchesFor(first).SessionBeganAsync(first.Definition, version.Id, cancellation).ConfigureAwait(false);
    }

    /// <summary>When the default version last changed: its layers' data, or the day versions were turned on.</summary>
    /// <param name="service">The service, which keeps versions.</param>
    /// <returns>The moment, rounded up to the millisecond that a client can send back.</returns>
    public static DateTimeOffset DefaultModified(PublishedService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        DateTimeOffset began = service.BranchVersionedAt ?? DateTimeOffset.UnixEpoch;
        DateTimeOffset latest = service.LayersAndTables.Max(l => l.DataChangedAt) is { } changed && changed > began ? changed : began;

        // An edit is stamped inside the millisecond that rounding down would name, and would be missing at that moment.
        return DateTimeOffset.FromUnixTimeMilliseconds(latest.AddTicks(TimeSpan.TicksPerMillisecond - 1).ToUnixTimeMilliseconds());
    }

    /// <summary>Takes <c>historicMoment</c> out of a request, so every reader of its parameters sees none.</summary>
    private static void WithoutMoment(HttpContext context)
    {
        context.Request.Query = new QueryCollection(context.Request.Query
            .Where(p => !p.Key.Equals("historicMoment", StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase));

        if (context.Request.HasFormContentType)
        {
            context.Request.Form = new FormCollection(context.Request.Form
                .Where(p => !p.Key.Equals("historicMoment", StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
                context.Request.Form.Files);
        }
    }

    /// <summary>A layer as a version has it.</summary>
    /// <param name="layer">The default version's.</param>
    /// <param name="version">The version.</param>
    /// <param name="saved">Whether as it was when the edit session that is open in it began.</param>
    /// <returns>The version's.</returns>
    public static PublishedLayer In(PublishedLayer layer, Guid version, bool saved = false) =>
        layer.InVersion(version, PostGisBranchVersions.In(layer.Definition, version, saved));

    /// <summary>Another layer of the same service in the version the request reads, for a relationship's other side.</summary>
    /// <param name="context">The request.</param>
    /// <param name="from">The layer the request named.</param>
    /// <param name="other">The other layer, as the catalogue has it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, in the version when they are of one service.</returns>
    public static async Task<PublishedLayer> BesideAsync(
        HttpContext context, PublishedLayer from, PublishedLayer other, CancellationToken cancellation)
    {
        if (from.ServiceId != other.ServiceId || Bound(context) is not { } version)
        {
            return other;
        }

        bool saved = context.Items.TryGetValue(SavedKey, out object? as_) && as_ is true;
        await context.RequestServices.GetRequiredService<LayerConnections>().BranchesFor(other)
            .EnsureAsync(other.Definition, version.Id, version.Common, cancellation, saved).ConfigureAwait(false);
        return In(other, version.Id, saved);
    }

    /// <summary>What follows FeatureServer, MapServer or a network's face in the path, or null when it is neither's.</summary>
    private static string[]? Face(HttpContext context)
    {
        string[] parts = (context.Request.Path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.FindIndex(parts, Faces.Contains);
        return at < 0 ? null : parts[(at + 1)..];
    }

    /// <summary>
    /// Why an edit may not be made in the version it names, or null when it may: the version is not there, is not the
    /// caller's to edit, or is open for editing in another session.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer, in its version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The status and the reason, or null.</returns>
    public static async Task<(int Status, string Message)?> EditRefusalAsync(
        HttpContext context, PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);

        if (!layer.ServiceBranchVersioned)
        {
            return FeatureServerQueryParameters.GdbVersionRefusal(
                    await AskedAsync(context, "gdbVersion", cancellation).ConfigureAwait(false)) is { } refused
                ? (400, refused + " Nothing was applied.")
                : null;
        }

        IBranchVersionStore store = context.RequestServices.GetRequiredService<IBranchVersionStore>();
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        BranchVersion? version = Bound(context);

        if (version is not null && version.Access != BranchAccess.Public && version.Owner != current.Principal.Id
            && layer.Owner != current.Principal.Id && !current.Authorization.Allows(Privilege.AdminManageAllContent))
        {
            return (403, $"The version '{version.QualifiedName}' is {version.Access}. Only its owner edits it. Nothing was applied.");
        }

        Guid versionId = version?.Id ?? layer.ServiceId;
        Guid? session = Guid.TryParse(await AskedAsync(context, "sessionID", cancellation).ConfigureAwait(false), out Guid sent) ? sent : null;
        DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

        // A session that has reconciled and not posted keeps others out, and not the person it is: ArcGIS Pro's own edits
        // name no session, and a post looks for itself at what the default version changed since.
        BranchLock? writer = (await store.LocksAsync(layer.ServiceId, cancellation).ConfigureAwait(false))
            .FirstOrDefault(l => l.VersionId == versionId && l.Stands(now)
                && (l.Writes || (l.CanPost && (l.Principal != current.Principal.Id || l.Session == session))));

        if (writer is not null && writer.Session != session)
        {
            return (409, $"The version is being edited by '{writer.PrincipalName}' in another session. Nothing was applied.");
        }

        if (writer is not null)
        {
            await store.TouchAsync(versionId, writer.Session, writer.Writes, null, cancellation).ConfigureAwait(false);
        }

        if (version is not null)
        {
            // The datastore's clock, as the moments a client gets back from its edits and sessions are.
            await store.ModifiedAsync(version.Id,
                await context.RequestServices.GetRequiredService<LayerConnections>().DatabaseNowAsync(layer, cancellation).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Turns a service's branch versioning on or off. The caller has been checked to manage the service.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="enabled">On or off.</param>
    /// <param name="discard">Whether to delete the versions there are; without it they refuse turning off.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Null when done, or the status and why not.</returns>
    public static async Task<(int Status, string Message)?> SwitchAsync(
        HttpContext context, PublishedService service, bool enabled, bool discard, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(service);
        IServiceProvider services = context.RequestServices;
        IBranchVersionStore store = services.GetRequiredService<IBranchVersionStore>();
        LayerConnections connections = services.GetRequiredService<LayerConnections>();

        if (enabled == service.BranchVersionedAt is not null)
        {
            return null;
        }

        int versions = 0;

        if (enabled)
        {
            if (Refusal(service) is { } refusal)
            {
                return (409, refusal);
            }

            if (await ChangeTrackingFlags.StartHistoryAsync(services, service, [], cancellation).ConfigureAwait(false) is { } failed)
            {
                return (409, failed);
            }

            await store.SetVersionedAsync(
                service.Id, await connections.DatabaseNowAsync(service.LayersAndTables[0], cancellation).ConfigureAwait(false), cancellation)
                .ConfigureAwait(false);
        }
        else
        {
            versions = (await store.ListAsync(service.Id, cancellation).ConfigureAwait(false)).Count;

            if (versions > 0 && !discard)
            {
                return (409, $"The service has {versions} versions, and what they changed and did not post would be lost. "
                    + "Post or delete them first.");
            }

            await store.SetVersionedAsync(service.Id, null, cancellation).ConfigureAwait(false);

            foreach (PublishedLayer layer in service.LayersAndTables)
            {
                await connections.BranchesFor(layer).RemoveAsync(layer.Definition, cancellation).ConfigureAwait(false);
            }
        }

        ServiceContexts contexts = services.GetRequiredService<ServiceContexts>();

        foreach (PublishedLayer layer in service.LayersAndTables)
        {
            contexts.Forget(layer);
        }

        await AdminEndpoints.AuditAsync(context, services.GetRequiredService<IAuditLog>(), "service.versioning", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, enabled, discarded = versions }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        return null;
    }

    /// <summary>A service document that says it keeps versions, or the document unchanged.</summary>
    /// <param name="context">The request.</param>
    /// <param name="document">The document.</param>
    /// <param name="service">The service.</param>
    /// <returns>The document to write.</returns>
    public static object ApplyToService(HttpContext context, object document, PublishedService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (service.BranchVersionedAt is null || Node(context, document) is not { } written)
        {
            return document;
        }

        // ArcGIS names the extension on the map service and the fact on the feature service; both are said where asked.
        written["hasVersionedData"] = true;
        written["hasBranchVersionedData"] = true;

        if (written.ContainsKey("supportedExtensions"))
        {
            string there = written["supportedExtensions"]?.GetValue<string>() ?? string.Empty;
            written["supportedExtensions"] = there.Length == 0 ? "VersionManagementServer" : there + ",VersionManagementServer";
        }

        return written;
    }

    /// <summary>A layer document that says it is versioned, or the document unchanged.</summary>
    /// <param name="context">The request.</param>
    /// <param name="document">The document.</param>
    /// <param name="layer">The layer.</param>
    /// <returns>The document to write.</returns>
    public static object ApplyToLayer(HttpContext context, object document, PublishedLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);

        if (!layer.ServiceBranchVersioned || Node(context, document) is not { } written)
        {
            return document;
        }

        written["isDataVersioned"] = true;
        written["isDataBranchVersioned"] = true;
        return written;
    }

    private static JsonObject? Node(HttpContext context, object document) => document as JsonObject
        ?? JsonSerializer.SerializeToNode(
            document, document.GetType(),
            context.RequestServices?.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions
                ?? JsonSerializerOptions.Web) as JsonObject;
}
