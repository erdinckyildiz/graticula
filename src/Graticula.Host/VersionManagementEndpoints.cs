using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>What turns a service's versions on or off.</summary>
/// <param name="Enabled">On or off.</param>
/// <param name="Discard">Whether turning off deletes the versions there are.</param>
internal sealed record VersioningSwitchRequest(bool Enabled, bool Discard = false);

/// <summary>
/// <c>VersionManagementServer</c> on a branch-versioned hosted service — ADR-369: versions, their sessions and locks,
/// reconcile, post, conflicts and differences, as Esri's public REST reference describes them.
/// </summary>
/// <remarks>
/// <b>A refusal is ArcGIS's here</b>: <c>{"success": false, "error": {"extendedCode", "message", "details"}}</c>, which is what
/// this service's clients read, with <c>code</c> beside it so that a client of any other face reads it too.
/// </remarks>
internal static partial class VersionManagementEndpoints
{
    private const int NotVersioned = 1056;
    private const int NoSuchVersion = 1300;
    private const int Locked = 1302;
    private const int NoLock = 1303;
    private const int NotAllowed = 1304;
    private const int BadParameter = 1305;
    private const int NotDone = 1306;

    private static readonly string[] GetOrPost = ["GET", "POST"];
    private static readonly string[] OnlyPost = ["POST"];

    private const int MostJobs = 50;

    /// <summary>What an asynchronous operation answered, by its job — this process's, for an hour.</summary>
    private static readonly ConcurrentDictionary<Guid, (Guid Service, DateTimeOffset At, JsonObject Status)> Jobs = new();

    /// <summary>The request, its service and what every operation asks of them.</summary>
    private sealed record Call(
        HttpContext Context, PublishedService Service, RequestPrincipal Caller, IBranchVersionStore Store, LayerConnections Connections,
        CancellationToken Cancellation, IReadOnlyDictionary<string, string>? Said = null)
    {
        public DateTimeOffset Now { get; } = Context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

        public PostGisBranchVersions Data => Connections.BranchesFor(Service.LayersAndTables[0]);

        public List<BranchLayer> Layers => [.. Service.LayersAndTables.Select(l => new BranchLayer(l.LayerIndex, l.Definition))];

        // Another face of the same service has its own names for the parameters, and says them here.
        public Task<string?> AskedAsync(string name) => Said is null ? BranchVersioning.AskedAsync(Context, name, Cancellation)
            : Task.FromResult(Said.GetValueOrDefault(name));

        public async Task<bool> YesAsync(string name, bool otherwise = false) =>
            await AskedAsync(name).ConfigureAwait(false) is { } said ? said.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) : otherwise;

        public Task<IReadOnlyList<BranchLock>> LocksAsync() => Store.LocksAsync(Service.Id, Cancellation);

        public bool MaySee(BranchVersion version) => BranchVersioning.MaySee(version, Service, Caller);

        public bool MayManage(BranchVersion version) => BranchVersioning.MayManage(version, Service, Caller);
    }

    /// <summary>One version a request names: a named one, or the default.</summary>
    private sealed record Target(BranchVersion? Version, Guid Id, string Name)
    {
        public bool IsDefault => Version is null;
    }

    /// <summary>Maps the routes under one prefix.</summary>
    /// <param name="app">The application.</param>
    /// <param name="prefix"><c>/rest/services</c>, with or without a folder.</param>
    public static void Map(IEndpointRouteBuilder app, string prefix)
    {
        ArgumentNullException.ThrowIfNull(app);
        string root = $"{prefix}/{{serviceName}}/VersionManagementServer";

        void Route(string path, string[] methods, Func<Call, Task<JsonNode>> does) =>
            app.MapMethods(root + path, methods, (HttpContext context, string serviceName, CancellationToken cancellation) =>
                    AnswerAsync(context, serviceName, does, cancellation))
                .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();

        void Of(string operation, string[] methods, Func<Call, Target, Task<JsonNode>> does) =>
            app.MapMethods($"{root}/versions/{{versionGuid}}{operation}", methods,
                    (HttpContext context, string serviceName, string versionGuid, CancellationToken cancellation) =>
                        AnswerAsync(context, serviceName, async call => await does(
                            call, await TargetAsync(call, versionGuid).ConfigureAwait(false)).ConfigureAwait(false), cancellation))
                .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();

        Route(string.Empty, GetOrPost, RootAsync);
        Route("/versions", GetOrPost, BriefAsync);
        Route("/versionInfos", GetOrPost, InfosAsync);
        Route("/lockInfos", GetOrPost, call => LocksAsync(call, brief: false));
        Route("/locks", GetOrPost, call => LocksAsync(call, brief: true));
        Route("/create", OnlyPost, CreateAsync);
        Route("/delete", OnlyPost, DeleteAsync);
        Route("/purgeLock", OnlyPost, PurgeAsync);

        app.MapMethods($"{root}/jobs/{{jobId:guid}}", GetOrPost,
                (HttpContext context, string serviceName, Guid jobId, CancellationToken cancellation) =>
                    AnswerAsync(context, serviceName, call => Task.FromResult(
                        Jobs.TryGetValue(jobId, out (Guid Service, DateTimeOffset At, JsonObject Status) job) && job.Service == call.Service.Id
                            ? job.Status.DeepClone()
                            : throw new VersionRefusedException(404, BadParameter, "There is no such job. A finished job is kept for an hour.")),
                        cancellation))
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();

        Of(string.Empty, GetOrPost, VersionAsync);
        Of("/alter", OnlyPost, AlterAsync);
        Of("/startReading", OnlyPost, (call, target) => StartAsync(call, target, writes: false));
        Of("/startEditing", OnlyPost, (call, target) => StartAsync(call, target, writes: true));
        Of("/stopReading", OnlyPost, StopReadingAsync);
        Of("/stopEditing", OnlyPost, StopEditingAsync);
        Of("/reconcile", OnlyPost, async (call, target) =>
        {
            RequireNamed(target, "reconcile");
            return await MergingAsync(call, target, () => ReconcileAsync(call, target)).ConfigureAwait(false);
        });
        Of("/post", OnlyPost, PostAsync);
        Of("/partialPost", OnlyPost, async (call, target) =>
        {
            RequireNamed(target, "partialPost");
            return await MergingAsync(call, target, () => PartialPostAsync(call, target)).ConfigureAwait(false);
        });
        Of("/conflicts", OnlyPost, ConflictsAsync);
        Of("/inspectConflicts", OnlyPost, InspectAsync);
        Of("/differences", OnlyPost, DifferencesAsync);
        Of("/restoreRows", OnlyPost, RestoreAsync);
        Of("/deleteForwardEdits", OnlyPost, UndoAsync);
    }

    /// <summary>Maps the owner's switch: <c>POST /admin/services/{name}/versioning</c>.</summary>
    /// <param name="app">The application.</param>
    public static void MapAdmin(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapPost("/admin/services/{name}/versioning", SwitchAsync);
    }

    private static async Task SwitchAsync(
        HttpContext context, string name, string? folder, VersioningSwitchRequest request, PostgresLayerCatalog layers,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            || !await AdminEndpoints.ManagesServiceAsync(
                context, layers, at, name, request.Enabled ? "turn on versions for" : "turn off versions for", cancellation).ConfigureAwait(false)
            || await layers.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        (int Status, string Message)? failed = await BranchVersioning
            .SwitchAsync(context, service, request.Enabled, request.Discard, cancellation).ConfigureAwait(false);
        await (failed is { } why
                ? Results.Json(new { error = new { code = why.Status, message = why.Message, details = Array.Empty<string>() } }, statusCode: why.Status)
                : Results.Json(new { name, folder = at, enabled = request.Enabled }))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ every request

    private static async Task AnswerAsync(
        HttpContext context, string serviceName, Func<Call, Task<JsonNode>> does, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;

        if (await ServiceLookup.FeatureServiceAsync(context, services.GetRequiredService<CatalogFallback>(), serviceName, cancellation)
                .ConfigureAwait(false) is not { } service)
        {
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        JsonNode answer;
        int status = 200;

        try
        {
            if (service.BranchVersionedAt is null || service.LayersAndTables.Count == 0)
            {
                throw new VersionRefusedException(400, NotVersioned,
                    $"'{service.QualifiedName}' does not keep versions. Its owner turns them on in Studio.");
            }

            answer = await does(new Call(
                context, service, context.Features.Get<RequestPrincipal>()!, services.GetRequiredService<IBranchVersionStore>(),
                services.GetRequiredService<LayerConnections>(), cancellation)).ConfigureAwait(false);
        }
        catch (VersionRefusedException refused)
        {
            status = refused.Status;
            answer = Failure(refused.Status, refused.Code, refused.Message);
        }
        catch (BranchVersionException failed)
        {
            status = 409;
            answer = Failure(409, NotDone, failed.Message);
        }

        if (status == 200 && context.Request.Method == HttpMethods.Get
            && RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            string at = context.Request.Path.Value!.TrimEnd('/');
            bool root = at.EndsWith("/VersionManagementServer", StringComparison.OrdinalIgnoreCase);
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path, $"{service.QualifiedName} (VersionManagementServer)", answer,
                    root ? [("Versions", $"{at}/versions"), ("Version infos", $"{at}/versionInfos"), ("Lock infos", $"{at}/lockInfos")] : null,
                    "Resources"),
                "text/html; charset=utf-8").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await Results.Json(answer, statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static JsonObject Failure(int status, int extended, string message) => new()
    {
        ["success"] = false,
        ["error"] = new JsonObject
        {
            ["code"] = status, ["extendedCode"] = extended, ["message"] = message, ["details"] = new JsonArray(),
        },
    };

    private static string Braced(Guid id) => "{" + id.ToString("D").ToUpperInvariant() + "}";

    private static JsonValue? Ms(DateTimeOffset? at) => at is { } moment ? JsonValue.Create(moment.ToUnixTimeMilliseconds()) : null;

    private static JsonObject Done(DateTimeOffset? moment = null)
    {
        JsonObject done = new() { ["success"] = true };

        if (moment is { } at)
        {
            done["moment"] = at.ToUnixTimeMilliseconds();
        }

        return done;
    }

    private static async Task<Target> TargetAsync(Call call, string guid)
    {
        if (Guid.TryParse(guid, out Guid id))
        {
            if (id == call.Service.Id)
            {
                return new Target(null, id, BranchVersioning.DefaultName);
            }

            if ((await call.Store.ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).FirstOrDefault(v => v.Id == id) is { } version
                && call.MaySee(version))
            {
                return new Target(version, id, version.QualifiedName);
            }
        }

        throw new VersionRefusedException(404, NoSuchVersion, $"The version '{guid}' does not exist, or you may not see it.");
    }

    private static void RequireSignedIn(Call call)
    {
        if (call.Caller.Principal.IsAnonymous)
        {
            throw new VersionRefusedException(401, NotAllowed, "Sign in to work with versions.");
        }
    }

    private static bool MayEditService(Call call) => !call.Caller.Principal.IsAnonymous
        && call.Service.LayersAndTables.Any(l => Authorize.EditRightOf(call.Caller, l) != LayerAccess.EditRight.None);

    /// <summary>Whoever may edit the service: the ground a version of it is made and edited on.</summary>
    private static void RequireEditor(Call call, Target? target)
    {
        RequireSignedIn(call);

        if (!MayEditService(call))
        {
            throw new VersionRefusedException(403, NotAllowed,
                $"You may read '{call.Service.QualifiedName}' but not edit it, so you cannot make or edit a version of it.");
        }

        if (target?.Version is { } version && !BranchVersioning.MayEdit(version, call.Service, call.Caller))
        {
            throw new VersionRefusedException(403, NotAllowed, $"The version '{version.QualifiedName}' is {version.Access}. Only its owner edits it.");
        }
    }

    private static void RequireNamed(Target target, string operation)
    {
        if (target.IsDefault)
        {
            throw new VersionRefusedException(400, BadParameter, $"{operation} works on a named version, not on the default version.");
        }
    }

    private static async Task<Guid> SessionAsync(Call call) =>
        Guid.TryParse(
            await call.AskedAsync("sessionId").ConfigureAwait(false) ?? await call.AskedAsync("sessionID").ConfigureAwait(false), out Guid session)
            ? session
            : throw new VersionRefusedException(400, BadParameter, "'sessionId' must be a GUID that this client chose for its session.");

    /// <summary>The session's own lock, and that it writes when it must.</summary>
    private static async Task<BranchLock> HeldAsync(Call call, Target target, bool writes)
    {
        RequireSignedIn(call);
        Guid session = await SessionAsync(call).ConfigureAwait(false);
        BranchLock? held = (await call.LocksAsync().ConfigureAwait(false))
            .FirstOrDefault(l => l.VersionId == target.Id && l.Session == session && l.Principal == call.Caller.Principal.Id && l.Stands(call.Now));

        return held is not null && (held.Writes || !writes)
            ? held
            : throw new VersionRefusedException(409, NoLock, writes
                ? $"This session is not editing '{target.Name}'. Call startEditing first."
                : $"This session is not reading '{target.Name}'. Call startReading first.");
    }

    /// <summary>
    /// Runs a merge for a session that did not call startEditing, as ArcGIS Pro's Reconcile Versions tool does not: the
    /// version is taken for writing if nobody else has it open, and given back after. A reconcile leaves the session the
    /// right to post, and with it the version closed to others.
    /// </summary>
    private static async Task<JsonNode> MergingAsync(Call call, Target target, Func<Task<JsonNode>> does)
    {
        RequireEditor(call, target);
        Guid session = await SessionAsync(call).ConfigureAwait(false);
        BranchLock? had = (await call.LocksAsync().ConfigureAwait(false))
            .FirstOrDefault(l => l.VersionId == target.Id && l.Session == session && l.Principal == call.Caller.Principal.Id && l.Stands(call.Now));

        if (had is { Writes: true })
        {
            return await does().ConfigureAwait(false);
        }

        await StartAsync(call, target, writes: true).ConfigureAwait(false);

        try
        {
            return await does().ConfigureAwait(false);
        }
        finally
        {
            await call.Data.CloseSessionAsync(call.Layers, target.Id, save: true, CancellationToken.None).ConfigureAwait(false);
            await call.Store.TouchAsync(target.Id, session, writes: false, null, CancellationToken.None).ConfigureAwait(false);

            if (had is null && !(await call.Store.LocksAsync(call.Service.Id, CancellationToken.None).ConfigureAwait(false))
                    .Any(l => l.VersionId == target.Id && l.Session == session && l.CanPost))
            {
                await call.Store.ReleaseAsync(target.Id, session, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Has every table of the service know the version, which a layer added since it was made does not.</summary>
    private static async Task PrepareAsync(Call call, Target target)
    {
        foreach (PublishedLayer layer in call.Service.LayersAndTables)
        {
            await call.Connections.BranchesFor(layer)
                .EnsureAsync(layer.Definition, target.Id, target.Version!.Common, call.Cancellation).ConfigureAwait(false);
        }
    }

    private static Task AuditAsync(Call call, string what, Target target, object? detail = null) => AdminEndpoints.AuditAsync(
        call.Context, call.Context.RequestServices.GetRequiredService<IAuditLog>(), "version." + what, call.Service.Name,
        AdminEndpoints.Detail(new { folder = call.Service.Folder, version = target.Name, detail }), succeeded: true, call.Cancellation);

    /// <summary>The answer itself, or where to ask for it when the caller sent <c>async=true</c>.</summary>
    /// <remarks>
    /// <b>The work is done before this is answered</b> (INFERRED, ADR-369 §5.9 f): a version's changes are in one database
    /// beside what they change, so there is no queue to wait in. A client that asked to poll finds the job completed.
    /// </remarks>
    private static async Task<JsonNode> MaybeLaterAsync(Call call, JsonObject answer)
    {
        if (!await call.YesAsync("async").ConfigureAwait(false))
        {
            return answer;
        }

        foreach ((Guid old, _) in Jobs.Where(j => call.Now - j.Value.At > TimeSpan.FromHours(1)))
        {
            Jobs.TryRemove(old, out _);
        }

        // An answer can hold ten thousand features, so few are kept: past that the oldest goes, asked for or not.
        foreach ((Guid old, _) in Jobs.OrderByDescending(j => j.Value.At).Skip(MostJobs - 1))
        {
            Jobs.TryRemove(old, out _);
        }

        long now = call.Now.ToUnixTimeMilliseconds();
        JsonObject status = new() { ["status"] = "Completed", ["submissionTime"] = now, ["lastUpdatedTime"] = now };

        foreach ((string name, JsonNode? value) in answer)
        {
            status[name] = value?.DeepClone();
        }

        Guid job = Guid.NewGuid();
        Jobs[job] = (call.Service.Id, call.Now, status);
        string path = ArcGisAddresses.Asked(call.Context);
        const string Face = "/VersionManagementServer";
        string root = path[..(path.IndexOf(Face, StringComparison.OrdinalIgnoreCase) + Face.Length)];
        return new JsonObject { ["statusUrl"] = $"{TileFaces.Origin(call.Context)}{root}/jobs/{job:D}" };
    }

    // ------------------------------------------------------------------------------------------------ what there is

    private static Task<JsonNode> RootAsync(Call call) => Task.FromResult<JsonNode>(new JsonObject
    {
        ["currentVersion"] = FeatureServerMetadataWriter.CurrentVersion,
        ["name"] = call.Service.QualifiedName,
        ["type"] = "Map Server Extension",
        ["defaultVersionName"] = BranchVersioning.DefaultName,
        ["defaultVersionGuid"] = Braced(call.Service.Id),

        // Ours: whether this caller may make versions and edit in them, so Studio offers only what would be done.
        ["userMayEdit"] = MayEditService(call),
        ["capabilities"] = new JsonObject
        {
            ["supportsConflictDetectionByAttribute"] = true,
            ["supportsPartialPost"] = true,
            ["supportsPartialPostOperation"] = true,
            ["supportsDifferencesFromMoment"] = true,
            ["supportsDifferencesWithLayers"] = true,
            ["supportsAsyncReconcile"] = true,
            ["supportsAsyncPost"] = true,
            ["supportsAsyncDifferences"] = true,
            ["supportsOutSR"] = true,
            ["supportsVersionInfosNameFilter"] = true,
            ["supportsMultipleReadersSingleWriterLocking"] = true,
            ["supportsLockInfos"] = true,
            ["supportsCreateWithMoment"] = true,
        },
    });

    private static JsonObject Info(BranchVersion v) => new()
    {
        ["versionName"] = v.QualifiedName,
        ["versionGuid"] = Braced(v.Id),
        ["versionId"] = v.Number,
        ["description"] = v.Description,
        ["creationDate"] = Ms(v.Created),
        ["modifiedDate"] = Ms(v.Modified),
        ["reconcileDate"] = Ms(v.Reconciled),
        ["evaluationDate"] = Ms(v.Evaluated),
        ["previousAncestorDate"] = Ms(v.Previous),
        ["commonAncestorDate"] = Ms(v.Common),
        ["access"] = v.Access,
    };

    private static JsonObject DefaultInfo(PublishedService service) => new()
    {
        ["versionName"] = BranchVersioning.DefaultName,
        ["versionGuid"] = Braced(service.Id),
        ["versionId"] = 0,
        ["description"] = string.Empty,
        ["creationDate"] = Ms(service.BranchVersionedAt),
        ["modifiedDate"] = Ms(BranchVersioning.DefaultModified(service)),
        ["reconcileDate"] = null,
        ["evaluationDate"] = null,
        ["previousAncestorDate"] = null,
        ["commonAncestorDate"] = null,
        ["access"] = BranchAccess.Public,
    };

    private static async Task<List<BranchVersion>> SeenAsync(Call call, bool hidden) =>
        [.. (await call.Store.ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false))
            .Where(v => call.MaySee(v) && (hidden || v.Access != BranchAccess.Hidden))];

    private static async Task<JsonNode> BriefAsync(Call call)
    {
        JsonArray all = [new JsonObject { ["versionName"] = BranchVersioning.DefaultName, ["versionGuid"] = Braced(call.Service.Id) }];

        foreach (BranchVersion version in await SeenAsync(call, hidden: false).ConfigureAwait(false))
        {
            all.Add((JsonNode)new JsonObject { ["versionName"] = version.QualifiedName, ["versionGuid"] = Braced(version.Id) });
        }

        return new JsonObject { ["versions"] = all, ["success"] = true };
    }

    /// <summary>Whether a name passes a filter: a part of it, or a pattern with <c>%</c> or <c>*</c> for anything.</summary>
    /// <param name="name">The name.</param>
    /// <param name="filter">The filter, or nothing for every name.</param>
    /// <returns>True when it does.</returns>
    internal static bool Matches(string name, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        string[] parts = filter.Trim().Split('%', '*');

        if (parts.Length == 1)
        {
            return name.Contains(parts[0], StringComparison.OrdinalIgnoreCase);
        }

        // By hand rather than as a regular expression, which a caller could make expensive.
        if (!name.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int at = parts[0].Length;

        foreach (string part in parts[1..^1])
        {
            int found = name.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);

            if (found < 0)
            {
                return false;
            }

            at = found + part.Length;
        }

        return name.Length - at >= parts[^1].Length && name.EndsWith(parts[^1], StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<JsonNode> InfosAsync(Call call)
    {
        string? owner = await call.AskedAsync("ownerFilter").ConfigureAwait(false);
        string? name = await call.AskedAsync("nameFilter").ConfigureAwait(false);
        JsonArray all = [];

        if (Matches("sde", owner) && Matches(BranchVersioning.DefaultName, name))
        {
            all.Add((JsonNode)DefaultInfo(call.Service));
        }

        foreach (BranchVersion version in await SeenAsync(call, await call.YesAsync("includeHidden").ConfigureAwait(false)).ConfigureAwait(false))
        {
            if (Matches(version.OwnerName, owner) && Matches(version.QualifiedName, name))
            {
                all.Add((JsonNode)Info(version));
            }
        }

        return new JsonObject { ["versions"] = all, ["success"] = true };
    }

    private static async Task<JsonNode> LocksAsync(Call call, bool brief)
    {
        string? ofVersion = await call.AskedAsync("versionNameFilter").ConfigureAwait(false);
        string? ofOwner = await call.AskedAsync("versionOwnerFilter").ConfigureAwait(false);
        string? by = await call.AskedAsync("lockOwnerFilter").ConfigureAwait(false);
        string? kind = await call.AskedAsync("lockTypeFilter").ConfigureAwait(false);
        bool expired = await call.YesAsync("includeExpiredLocks").ConfigureAwait(false);
        Dictionary<Guid, (string Name, string Owner)> seen =
            (await SeenAsync(call, await call.YesAsync("includeHiddenVersions").ConfigureAwait(false)).ConfigureAwait(false))
            .ToDictionary(v => v.Id, v => (v.QualifiedName, v.OwnerName));
        seen[call.Service.Id] = (BranchVersioning.DefaultName, "sde");
        JsonArray all = [];

        foreach (BranchLock held in await call.LocksAsync().ConfigureAwait(false))
        {
            if (!seen.TryGetValue(held.VersionId, out (string Name, string Owner) version) || (!expired && !held.Stands(call.Now))
                || !Matches(version.Name, ofVersion) || !Matches(version.Owner, ofOwner) || !Matches(held.PrincipalName, by)
                || (kind is not null && !kind.Trim().Equals(held.Writes ? "write" : "read", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            JsonObject one = new() { ["versionName"] = version.Name, ["versionGuid"] = Braced(held.VersionId), ["lockOwner"] = held.PrincipalName };

            if (!brief)
            {
                // A session is the key to its lock: whoever holds the lock sees it, and whoever may end it.
                one["sessionId"] = held.Principal == call.Caller.Principal.Id || BranchVersioning.Administers(call.Service, call.Caller)
                    ? Braced(held.Session) : null;
                one["lockDate"] = Ms(held.At);
                one["lockDuration"] = held.Seconds;
                one["canPost"] = held.CanPost;
            }

            one["lockType"] = held.Writes ? "write" : "read";
            all.Add((JsonNode)one);
        }

        return new JsonObject { ["locks"] = all, ["success"] = true };
    }

    private static async Task<JsonNode> VersionAsync(Call call, Target target)
    {
        JsonObject info = target.Version is { } version ? Info(version) : DefaultInfo(call.Service);
        List<BranchLock> held = [.. (await call.LocksAsync().ConfigureAwait(false)).Where(l => l.VersionId == target.Id && l.Stands(call.Now))];
        BranchLock? shown = held.FirstOrDefault(l => l.Writes) ?? held.FirstOrDefault();
        IReadOnlyList<BranchReconciled> conflicts = [];

        if (!target.IsDefault)
        {
            await PrepareAsync(call, target).ConfigureAwait(false);
            conflicts = await call.Data.ConflictsAsync(call.Layers, target.Id, call.Cancellation).ConfigureAwait(false);
        }

        info["isBeingEdited"] = held.Any(l => l.Writes);
        info["isBeingRead"] = held.Any(l => !l.Writes);
        info["hasConflicts"] = conflicts.Any(c => c.Conflicts.Count > 0);
        info["hasUninspectedConflicts"] = conflicts.Any(c => c.Conflicts.Any(one => !one.Inspected));
        info["isLocked"] = shown is not null;
        info["lockOwner"] = shown?.PrincipalName;
        info["lockDate"] = Ms(shown?.At);
        return info;
    }

    // ------------------------------------------------------------------------------------------------ versions

    private static string NameOf(string? sent, string owner)
    {
        string name = (sent ?? string.Empty).Trim();

        // A client may send the name as it is shown, with its own account's in front.
        if (name.StartsWith(owner + ".", StringComparison.OrdinalIgnoreCase))
        {
            name = name[(owner.Length + 1)..];
        }

        return name.Length is < 1 or > 62 || name.IndexOfAny(['.', ';', '\'', '"']) >= 0
            ? throw new VersionRefusedException(400, BadParameter, "A version's name has 1 to 62 characters, without a full stop, a semicolon or a quote.")
            : name;
    }

    private static string DescriptionOf(string? sent) => (sent ?? string.Empty).Trim() is { Length: <= 64 } description
        ? description
        : throw new VersionRefusedException(400, BadParameter, "A version's description has at most 64 characters.");

    private static string AccessOf(string sent)
    {
        const string Older = "esriversionaccess";
        string access = sent.Trim().ToLowerInvariant();

        // The names ArcGIS's older clients send.
        access = access.StartsWith(Older, StringComparison.Ordinal) ? access[Older.Length..] : access;
        return BranchAccess.Known(access)
            ? access
            : throw new VersionRefusedException(400, BadParameter, "'accessPermission' is private, public, protected or hidden.");
    }

    private static async Task<DateTimeOffset?> MomentAsync(Call call, string name)
    {
        string? sent = await call.AskedAsync(name).ConfigureAwait(false);
        return sent is null ? null
            : long.TryParse(sent, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ms) && ms is > 0 and < 253_402_300_800_000
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                : throw new VersionRefusedException(400, BadParameter, $"'{name}' must be milliseconds since 1970-01-01 UTC.");
    }

    /// <summary>The earliest moment every layer answers for: when versions began, or later where an older history was pruned.</summary>
    private static async Task<DateTimeOffset> EarliestAsync(Call call)
    {
        DateTimeOffset began = call.Service.BranchVersionedAt!.Value;
        ServiceContexts contexts = call.Context.RequestServices.GetRequiredService<ServiceContexts>();

        return (await ChangeTrackingFlags.DescribeAsync(call.Service, contexts, call.Cancellation).ConfigureAwait(false))
            .Select(d => d.Described.ArchivedSince ?? began).Append(began).Max();
    }

    private static async Task<JsonNode> CreateAsync(Call call)
    {
        RequireEditor(call, null);
        string owner = call.Caller.Principal.Name;
        string name = NameOf(await call.AskedAsync("versionName").ConfigureAwait(false), owner);
        string description = DescriptionOf(await call.AskedAsync("description").ConfigureAwait(false));
        string access = AccessOf(await call.AskedAsync("accessPermission").ConfigureAwait(false) ?? BranchAccess.Private);
        DateTimeOffset? from = await MomentAsync(call, "moment").ConfigureAwait(false);

        if (from is { } at && await EarliestAsync(call).ConfigureAwait(false) is { } earliest && (at < earliest || at >= call.Now))
        {
            throw new VersionRefusedException(400, BadParameter,
                $"'moment' must be between {earliest.ToUnixTimeMilliseconds()}, the earliest this service can answer for, and now.");
        }

        if ((await call.Store.ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).Any(v =>
                v.Owner == call.Caller.Principal.Id && v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new VersionRefusedException(409, BadParameter, $"You already have a version called '{name}'.");
        }

        Guid id = Guid.NewGuid();
        List<BranchLayer> layers = call.Layers;
        DateTimeOffset common = await call.Data.CreateAsync(layers, id, from, call.Cancellation).ConfigureAwait(false);
        BranchVersion version = new(
            id, 0, call.Service.Id, call.Caller.Principal.Id, owner, name, description, access, call.Now, common > call.Now ? common : call.Now, common, null, null, null);

        if (!await call.Store.AddAsync(version, call.Cancellation).ConfigureAwait(false))
        {
            await call.Data.DeleteAsync(layers, id, CancellationToken.None).ConfigureAwait(false);
            throw new VersionRefusedException(409, BadParameter, $"You already have a version called '{name}'.");
        }

        version = (await call.Store.ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).First(v => v.Id == id);

        // ADR-370 §5.3: a network is validated in each version, and the new one begins with what the default's was.
        await Networks(call).BeginAsync(call.Service.Id, id, call.Cancellation).ConfigureAwait(false);
        await Fabrics(call).BeginAsync(call.Service.Id, id, call.Cancellation).ConfigureAwait(false);
        await AuditAsync(call, "create", new Target(version, id, version.QualifiedName), new { access }).ConfigureAwait(false);
        return new JsonObject { ["versionInfo"] = Info(version), ["success"] = true };
    }

    private static Graticula.Host.Network.UtilityNetworks Networks(Call call) =>
        call.Context.RequestServices.GetRequiredService<Graticula.Host.Network.UtilityNetworks>();

    private static Graticula.Host.Network.ParcelFabrics Fabrics(Call call) =>
        call.Context.RequestServices.GetRequiredService<Graticula.Host.Network.ParcelFabrics>();

    private static Graticula.Host.Network.LinearReferencing Routes(Call call) =>
        call.Context.RequestServices.GetRequiredService<Graticula.Host.Network.LinearReferencing>();

    /// <summary>Tells a network or a parcel fabric that a version took rows of another, which were validated where they came from (ADR-370 §5.3).</summary>
    private static async Task AdoptAsync(Call call, Guid into, Guid from)
    {
        Graticula.Host.Network.UtilityNetworks networks = Networks(call);
        PublishedService service = into == call.Service.Id ? call.Service : call.Service.InVersion(l => BranchVersioning.In(l, into));

        if (await Fabrics(call).OfAsync(service, call.Cancellation).ConfigureAwait(false) is { } fabric)
        {
            await Fabrics(call).AdoptAsync(fabric, from, call.Cancellation).ConfigureAwait(false);
            return;
        }

        if (await networks.OfAsync(service, call.Cancellation).ConfigureAwait(false) is { } network)
        {
            networks.Reread(network);
            await networks.AdoptAsync(network, from, call.Cancellation).ConfigureAwait(false);
        }
    }

    private static async Task<Target> ByNameAsync(Call call)
    {
        string asked = await call.AskedAsync("versionName").ConfigureAwait(false)
            ?? throw new VersionRefusedException(400, BadParameter, "'versionName' is required.");

        if (BranchVersioning.IsDefault(asked))
        {
            return new Target(null, call.Service.Id, BranchVersioning.DefaultName);
        }

        return BranchVersioning.Named(await SeenAsync(call, hidden: true).ConfigureAwait(false), asked) is { } version
            ? new Target(version, version.Id, version.QualifiedName)
            : throw new VersionRefusedException(404, NoSuchVersion, $"The version '{asked}' does not exist, or you may not see it.");
    }

    /// <summary>The operations LRServer had for versions before this service was, as they are asked for there — ADR-378 §5.9.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="operation">create, delete or reconcile.</param>
    /// <param name="said">The parameters, by this service's names.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>This service's answer, or a refusal in LRServer's shape.</returns>
    internal static async Task<JsonNode> ForRoutesAsync(
        HttpContext context, PublishedService service, string operation, Dictionary<string, string> said, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;
        Guid session = Guid.NewGuid();
        said["sessionId"] = session.ToString("D");
        Call call = new(context, service, context.Features.Get<RequestPrincipal>()!, services.GetRequiredService<IBranchVersionStore>(),
            services.GetRequiredService<LayerConnections>(), cancellation, said);

        try
        {
            if (service.BranchVersionedAt is null)
            {
                throw new VersionRefusedException(400, NotVersioned, $"'{service.QualifiedName}' does not keep versions. Its owner turns them on in Studio.");
            }

            if (operation == "create")
            {
                return await CreateAsync(call).ConfigureAwait(false);
            }

            if (operation == "delete")
            {
                return await DeleteAsync(call).ConfigureAwait(false);
            }

            Target target = await ByNameAsync(call).ConfigureAwait(false);
            RequireNamed(target, "reconcileVersion");

            if (await call.YesAsync("checkOnly").ConfigureAwait(false))
            {
                return new JsonObject { ["needsReconcile"] = BranchVersioning.DefaultModified(service) > target.Version!.Common };
            }

            try
            {
                return await MergingAsync(call, target, () => ReconcileAsync(call, target)).ConfigureAwait(false);
            }
            finally
            {
                // There is no session to go on with: whoever reconciles so posts in the same request, or reconciles again.
                await call.Store.ReleaseAsync(target.Id, session, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (VersionRefusedException refused)
        {
            throw new Graticula.Host.Network.ExtensionCallException(refused.Status, refused.Code, refused.Message);
        }
        catch (BranchVersionException failed)
        {
            throw new Graticula.Host.Network.ExtensionCallException(409, NotDone, failed.Message);
        }
    }

    private static async Task<JsonNode> DeleteAsync(Call call)
    {
        RequireSignedIn(call);
        Target target = await ByNameAsync(call).ConfigureAwait(false);
        RequireNamed(target, "delete");

        if (!call.MayManage(target.Version!))
        {
            throw new VersionRefusedException(403, NotAllowed, $"Only its owner or an administrator deletes '{target.Name}'.");
        }

        Guid? own = Guid.TryParse(await call.AskedAsync("sessionId").ConfigureAwait(false), out Guid session) ? session : null;

        if ((await call.LocksAsync().ConfigureAwait(false))
            .FirstOrDefault(l => l.VersionId == target.Id && l.Session != own && l.Stands(call.Now)) is { } held)
        {
            throw new VersionRefusedException(409, Locked, $"'{target.Name}' is in use by '{held.PrincipalName}', so it was not deleted.");
        }

        // The row first: with it gone nobody can open the version, and what is left beside the tables is only space.
        await call.Store.DeleteAsync(target.Id, call.Cancellation).ConfigureAwait(false);
        await call.Data.DeleteAsync(call.Layers, target.Id, CancellationToken.None).ConfigureAwait(false);
        await Networks(call).Store.DeleteTopologyAsync(call.Service.Id, target.Id, CancellationToken.None).ConfigureAwait(false);
        await Fabrics(call).EndAsync(call.Service.Id, target.Id).ConfigureAwait(false);
        await Routes(call).Store.ReleaseVersionAsync(call.Service.Id, target.Id, CancellationToken.None).ConfigureAwait(false);
        await AuditAsync(call, "delete", target).ConfigureAwait(false);
        return Done();
    }

    private static async Task<JsonNode> AlterAsync(Call call, Target target)
    {
        RequireSignedIn(call);
        RequireNamed(target, "alter");
        BranchVersion version = target.Version!;

        if (!call.MayManage(version))
        {
            throw new VersionRefusedException(403, NotAllowed, $"Only its owner or an administrator changes '{target.Name}'.");
        }

        if (await call.AskedAsync("versionName").ConfigureAwait(false) is { } name)
        {
            version = version with { Name = NameOf(name, version.OwnerName) };
        }

        // Sent and empty takes the description out, so it is read whether or not anything is in it.
        if (await call.AskedAsync("description").ConfigureAwait(false) is { } description)
        {
            version = version with { Description = DescriptionOf(description) };
        }
        else if (call.Context.Request.HasFormContentType && call.Context.Request.Form.ContainsKey("description"))
        {
            version = version with { Description = string.Empty };
        }

        if (await call.AskedAsync("accessPermission").ConfigureAwait(false) is { } access)
        {
            version = version with { Access = AccessOf(access) };
        }

        if (await call.AskedAsync("ownerName").ConfigureAwait(false) is { } owner
            && !owner.Trim().Equals(version.OwnerName, StringComparison.OrdinalIgnoreCase))
        {
            version = await call.Context.RequestServices.GetRequiredService<IIdentityStore>()
                .FindForLoginAsync(owner.Trim(), call.Cancellation).ConfigureAwait(false) is { Principal: { IsAnonymous: false } account }
                    ? version with { Owner = account.Id, OwnerName = account.Name }
                    : throw new VersionRefusedException(400, BadParameter, $"There is no member '{owner.Trim()}'.");
        }

        // Its name is not its content: a program that is reading it keeps the moment it reads at.
        if (!await call.Store.SaveAsync(version, call.Cancellation).ConfigureAwait(false))
        {
            throw new VersionRefusedException(409, BadParameter, $"'{version.OwnerName}' already has a version called '{version.Name}'.");
        }

        await AuditAsync(call, "alter", target, new { name = version.QualifiedName, access = version.Access }).ConfigureAwait(false);
        return Done();
    }

    // ------------------------------------------------------------------------------------------------ sessions

    private static async Task<JsonNode> StartAsync(Call call, Target target, bool writes)
    {
        if (writes)
        {
            RequireEditor(call, target);
        }
        else
        {
            RequireSignedIn(call);
        }

        Guid session = await SessionAsync(call).ConfigureAwait(false);
        BranchLock? own = (await call.LocksAsync().ConfigureAwait(false))
            .FirstOrDefault(l => l.VersionId == target.Id && l.Session == session && l.Principal == call.Caller.Principal.Id && l.Stands(call.Now));

        // Asked for again by the session that has it: its unsaved edits stay as they are.
        if (own is not null && own.Writes == writes)
        {
            await call.Store.TouchAsync(target.Id, session, writes, null, call.Cancellation).ConfigureAwait(false);
            return writes ? Done(await NowAsync(call).ConfigureAwait(false)) : Done();
        }

        BranchLockAnswer answer = await call.Store.TakeAsync(call.Service.Id, new BranchLock(
            target.Id, session, call.Caller.Principal.Id, call.Caller.Principal.Name, writes, call.Now, BranchVersioning.LockSeconds, false),
            call.Cancellation).ConfigureAwait(false);

        if (answer.Held is { } held)
        {
            throw new VersionRefusedException(409, Locked, held.CanPost
                ? $"'{target.Name}' was reconciled by '{held.PrincipalName}' and is waiting to be posted."
                : $"'{target.Name}' is being edited by '{held.PrincipalName}'.");
        }

        if (target.IsDefault)
        {
            return writes ? Done(await NowAsync(call).ConfigureAwait(false)) : Done();
        }

        await PrepareAsync(call, target).ConfigureAwait(false);

        // The caller's own earlier session gives way, and what it had not saved goes with it.
        if (answer.Replaced is { Writes: true })
        {
            await call.Data.CloseSessionAsync(call.Layers, target.Id, save: false, call.Cancellation).ConfigureAwait(false);
        }

        return writes ? Done(await call.Data.OpenSessionAsync(call.Layers, target.Id, call.Cancellation).ConfigureAwait(false)) : Done();
    }

    private static Task<DateTimeOffset> NowAsync(Call call) =>
        call.Connections.DatabaseNowAsync(call.Service.LayersAndTables[0], call.Cancellation);

    private static async Task<JsonNode> StopReadingAsync(Call call, Target target)
    {
        BranchLock held = await HeldAsync(call, target, writes: false).ConfigureAwait(false);

        if (held.Writes)
        {
            throw new VersionRefusedException(409, Locked, $"This session is editing '{target.Name}'. Call stopEditing first.");
        }

        await call.Store.ReleaseAsync(target.Id, held.Session, call.Cancellation).ConfigureAwait(false);
        return Done();
    }

    private static async Task<JsonNode> StopEditingAsync(Call call, Target target)
    {
        BranchLock held = await HeldAsync(call, target, writes: true).ConfigureAwait(false);
        bool save = await call.YesAsync("saveEdits").ConfigureAwait(false);

        // Edits of the default version are kept as they are made, as ArcGIS keeps them; there is nothing to save or undo.
        DateTimeOffset moment = target.IsDefault
            ? await NowAsync(call).ConfigureAwait(false)
            : await call.Data.CloseSessionAsync(call.Layers, target.Id, save, call.Cancellation).ConfigureAwait(false);

        if (target.Version is { } version && save)
        {
            await call.Store.SaveAsync(version with { Modified = moment }, call.Cancellation).ConfigureAwait(false);
        }

        await call.Store.TouchAsync(target.Id, held.Session, writes: false, canPost: false, call.Cancellation).ConfigureAwait(false);
        return Done(moment);
    }

    private static async Task<JsonNode> PurgeAsync(Call call)
    {
        RequireSignedIn(call);
        Target target = await ByNameAsync(call).ConfigureAwait(false);

        if (target.Version is { } version ? !call.MayManage(version) : !BranchVersioning.Administers(call.Service, call.Caller))
        {
            throw new VersionRefusedException(403, NotAllowed,
                $"Only the owner of '{target.Name}', the service's owner or an administrator ends its sessions.");
        }

        bool writing = (await call.LocksAsync().ConfigureAwait(false)).Any(l => l.VersionId == target.Id && l.Writes);
        int ended = await call.Store.ReleaseAsync(target.Id, null, call.Cancellation).ConfigureAwait(false);

        if (writing && !target.IsDefault)
        {
            await PrepareAsync(call, target).ConfigureAwait(false);
            await call.Data.CloseSessionAsync(call.Layers, target.Id, save: false, call.Cancellation).ConfigureAwait(false);
        }

        await AuditAsync(call, "purgeLock", target, new { ended }).ConfigureAwait(false);
        return Done();
    }

    private static async Task<JsonNode> UndoAsync(Call call, Target target)
    {
        RequireNamed(target, "deleteForwardEdits");
        BranchLock held = await HeldAsync(call, target, writes: true).ConfigureAwait(false);
        DateTimeOffset after = await MomentAsync(call, "moment").ConfigureAwait(false)
            ?? throw new VersionRefusedException(400, BadParameter, "'moment' is required: the moment to go back to.");
        DateTimeOffset done = await call.Data.UndoAfterAsync(call.Layers, target.Id, after, call.Cancellation).ConfigureAwait(false);
        await call.Store.TouchAsync(target.Id, held.Session, writes: true, null, call.Cancellation).ConfigureAwait(false);
        return Done(done);
    }
}

/// <summary>A version operation refused: its status, ArcGIS's extended code, and the words.</summary>
internal sealed class VersionRefusedException : Exception
{
    /// <summary>Creates one.</summary>
    public VersionRefusedException()
        : this(400, 0, "The operation was refused.")
    {
    }

    /// <summary>Creates one with its words.</summary>
    /// <param name="message">The words.</param>
    public VersionRefusedException(string message)
        : this(400, 0, message)
    {
    }

    /// <summary>Creates one with its words and cause.</summary>
    /// <param name="message">The words.</param>
    /// <param name="innerException">The cause.</param>
    public VersionRefusedException(string message, Exception innerException)
        : base(message, innerException) => Status = 400;

    /// <summary>Creates one with its status and code.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="code">The extended code.</param>
    /// <param name="message">The words.</param>
    public VersionRefusedException(int status, int code, string message)
        : base(message)
    {
        Status = status;
        Code = code;
    }

    /// <summary>The HTTP status.</summary>
    public int Status { get; }

    /// <summary>The extended code.</summary>
    public int Code { get; }
}
