using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis.Offline;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Npgsql;

namespace Graticula.Host;

/// <summary>The routes a replica's documents and edits are taken from, handed in by <see cref="Program"/>.</summary>
/// <param name="ServiceDocument">Answers <c>FeatureServer</c> for a service name.</param>
/// <param name="LayerDocument">Answers <c>FeatureServer/{id}</c> for a service name and a layer id.</param>
/// <param name="ApplyEdits">Answers the service's <c>applyEdits</c> for a service name.</param>
internal sealed record ReplicaFaces(
    Func<HttpContext, string, Task> ServiceDocument,
    Func<HttpContext, string, int, Task> LayerDocument,
    Func<HttpContext, string, Task> ApplyEdits);

/// <summary>
/// Offline sync on a hosted feature service — ADR-288: <c>createReplica</c>, <c>synchronizeReplica</c>,
/// <c>unRegisterReplica</c>, <c>replicas</c> and <c>replicas/{id}</c>, the jobs they answer through, and the
/// administrator's switch.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sources.</b> Esri's public REST reference — <i>Create Replica</i>, <i>Synchronize Replica</i>,
/// <i>Unregister Replica</i>, <i>Replicas</i> and <i>Replica</i> (developers.arcgis.com/rest/services-reference/enterprise/,
/// read 2026-11-10) — and what ArcGIS Server 12.1 answered on a hosted service the same evening (ADR-288 §4). The
/// mobile geodatabase itself is written behind <see cref="IMobileGeodatabaseWriter"/>, which this file calls and never
/// implements; a client's upload is read behind <see cref="IOfflineDeltaReader"/>, whose implementation here starts a
/// child process (<see cref="OfflineUploadReader"/>, ADR-288 condition 7), so no client's file is parsed in this one.
/// </para>
/// <para>
/// <b>One implementation of everything a replica carries.</b> The service and layer documents in the file are the ones
/// <c>FeatureServer</c> and <c>FeatureServer/{id}</c> answer this caller, reached on a request of their own as
/// <see cref="ServiceQuery"/> reaches the layer query; an upload is applied by the service's own <c>applyEdits</c> with
/// <c>useGlobalIds=true</c>, so every check an edit passes — sharing, ownership, the capability ceiling, domains — is the
/// edit's.
/// </para>
/// <para>
/// <b>Built on the layer's history</b> (ADR-078, ADR-288 §5.3 <c>INFERRED</c>): a registered replica's copy is the layer
/// <i>as it was</i> at its server generation, and a download is the difference between the layer at the replica's
/// generation and at the new one, read with <c>historicMoment</c> through the same feature source a query reads.
/// </para>
/// <para>
/// <b>Who.</b> Creating and synchronising is for a caller whose capabilities offer an edit — the ones the documents say
/// <c>Sync</c> to. A replica is its creator's: only they synchronise it, read it and download its files; an
/// administrator sees and unregisters every replica.
/// </para>
/// </remarks>
internal static partial class OfflineReplicaEndpoints
{
    /// <summary>How many object ids one query of a download names.</summary>
    private const int IdsPerQuery = 1000;

    /// <summary>How many changes one page of a layer's history holds while a download reads it.</summary>
    private const int HistoryPage = 5000;

    /// <summary>Maps the routes under one FeatureServer prefix.</summary>
    /// <param name="app">The application.</param>
    /// <param name="prefix"><c>/rest/services</c> or <c>/rest/services/{folder}</c>.</param>
    /// <param name="faces">The routes the documents and the edits are taken from.</param>
    public static void Map(WebApplication app, string prefix, ReplicaFaces faces)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(faces);

        string at = $"{prefix}/{{serviceName}}/FeatureServer";

        app.MapPost($"{at}/createReplica", (HttpContext context, string serviceName, CancellationToken cancellation) =>
                CreateAsync(context, serviceName, faces, cancellation))
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapPost($"{at}/synchronizeReplica", (HttpContext context, string serviceName, CancellationToken cancellation) =>
                SynchronizeAsync(context, serviceName, faces, cancellation))
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapPost($"{at}/unRegisterReplica", UnregisterAsync)
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods($"{at}/replicas", ["GET", "POST"], ListAsync)
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods($"{at}/replicas/{{replicaId}}", ["GET", "POST"], ReplicaAsync)
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods($"{at}/extractChanges", ["GET", "POST"], (HttpContext context, string serviceName, CancellationToken cancellation) =>
                ExtractChangesAsync(context, serviceName, faces, cancellation))
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods($"{at}/jobs/{{jobId:guid}}", ["GET", "POST"], JobAsync)
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapGet($"{at}/replicafiles/{{jobId:guid}}", FileAsync)
            .Governed(SharingGovernedExtensions.ByService);
    }

    /// <summary>Maps the administrator's switch: <c>POST /admin/services/{name}/sync</c>.</summary>
    /// <param name="app">The application.</param>
    public static void MapAdmin(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/admin/services/{name}/sync", SwitchRouteAsync);
    }

    // ------------------------------------------------------------------------------------------------ the switch

    /// <summary>Turns sync on or off: the body <c>{"enabled": true}</c>.</summary>
    private static async Task SwitchRouteAsync(
        HttpContext context, string name, string? folder, SyncSwitchRequest request, PostgresLayerCatalog layers,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            || !await AdminEndpoints.ManagesServiceAsync(
                context, layers, at, name, request.Enabled ? "enable sync on" : "disable sync on", cancellation).ConfigureAwait(false)
            || await layers.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        (int status, object answer) = await SwitchAsync(context, service, at, request.Enabled, cancellation).ConfigureAwait(false);
        await Results.Json(answer, statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Turns a hosted service's sync on or off — the administrator's switch and <c>updateDefinition</c>'s
    /// <c>syncEnabled</c> both. Enabling turns on each layer's history; disabling unregisters every replica
    /// (ADR-288 §11.1, <c>INFERRED</c>). The caller has already been checked to manage the service.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="folder">Its folder.</param>
    /// <param name="enabled">On or off.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The status and the answer to write.</returns>
    internal static async Task<(int Status, object Answer)> SwitchAsync(
        HttpContext context, PublishedService service, string? folder, bool enabled, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(service);

        IServiceProvider services = context.RequestServices;
        IOfflineSyncStore store = services.GetRequiredService<IOfflineSyncStore>();
        LayerConnections connections = services.GetRequiredService<LayerConnections>();
        ServiceContexts contexts = services.GetRequiredService<ServiceContexts>();
        IAuditLog audit = services.GetRequiredService<IAuditLog>();

        if (enabled && SyncFlags.Refusal(service) is { } refusal)
        {
            return (409, Error(409, refusal));
        }

        List<string> historyStarted = [];

        if (enabled)
        {
            foreach (PublishedLayer layer in service.LayersAndTables)
            {
                IFeatureHistory history = connections.HistoryFor(layer);

                try
                {
                    if (!await history.IsOnAsync(cancellation).ConfigureAwait(false))
                    {
                        await history.EnableAsync(cancellation).ConfigureAwait(false);
                        historyStarted.Add(layer.Definition.Name);
                    }
                }
                catch (Exception e) when (e is DbException or InvalidOperationException)
                {
                    return (409, Error(409,
                        $"Sync needs the history of '{layer.Definition.Name}', and it could not be turned on: {e.Message}"
                        + (historyStarted.Count > 0 ? $" History was turned on for {string.Join(", ", historyStarted)} before this." : string.Empty)
                        + " Sync is still off."));
                }

                contexts.Forget(layer);
            }
        }

        // D-407: the packages taken from the service stand for replicas this switch unregisters; their files go with them.
        IReadOnlyList<MapAreaPackage> packages = enabled
            ? []
            : await MapAreaPackaging.PackagesOfServiceAsync(services, service.Id, cancellation).ConfigureAwait(false);

        int unregistered = await store.SetEnabledAsync(service.Id, enabled, cancellation).ConfigureAwait(false);

        if (!enabled)
        {
            await MapAreaPackaging.PutAwayForSyncOffAsync(services, packages, service.Id, cancellation).ConfigureAwait(false);
        }

        foreach (PublishedLayer layer in service.LayersAndTables)
        {
            contexts.Forget(layer);
        }

        await AdminEndpoints.AuditAsync(context, audit, "service.sync", service.Name,
            AdminEndpoints.Detail(new { folder, enabled, historyStarted, unregistered }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        return (200, new
        {
            name = service.Name,
            folder,
            syncEnabled = enabled,
            historyStarted,
            unregistered,
            note = enabled
                ? "Sync is on. Every layer keeps its history, which offline copies are synchronised from (ADR-288 §5.3)."
                : $"Sync is off, and its {unregistered} registered replicas are gone; a device holding one cannot synchronise it "
                    + "again. Each layer's history is kept.",
        });
    }

    /// <summary>
    /// Whether the caller may upload offline edits to this service's <c>uploads/upload</c> without the publishing
    /// privilege an append needs: they may edit it and it is sync-enabled. Answers nothing.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="folder">The folder from the route.</param>
    /// <param name="serviceName">The service name from the route.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>True when they may.</returns>
    internal static async Task<bool> MayUploadEditsAsync(
        HttpContext context, CatalogFallback catalog, string? folder, string serviceName, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Features.Get<RequestPrincipal>() is not { Principal.IsAnonymous: false }
            || await ServiceLookup.ReadableQuietlyAsync(context, catalog, folder, serviceName, cancellation).ConfigureAwait(false)
                is not { } service
            || !SyncFlags.IsOn(service))
        {
            return false;
        }

        string capabilities = await Program.ServiceCapabilitiesAsync(
            context, service, context.RequestServices.GetRequiredService<ServiceContexts>(), cancellation).ConfigureAwait(false);

        return SyncDocument.OffersSync(capabilities);
    }

    // ------------------------------------------------------------------------------------------------ createReplica

    /// <summary>
    /// The parameters a refused <c>createReplica</c> carried, appended to its refusal — ADR-288 condition 3.
    /// </summary>
    /// <remarks>
    /// ArcGIS Field Maps shows a refusal's message verbatim in its own log and nowhere else, so this is how what a client
    /// sent is read: measured 2026-11-12, Field Maps registers a downloaded map-area package with a <c>createReplica</c>
    /// whose parameters had not been seen. Names and the first 160 characters of each value; <c>token</c> and anything
    /// that names a password or secret are left out.
    /// </remarks>
    private static string Received(HttpContext context)
    {
        IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> pairs = context.Request.Query;

        if (context.Request.HasFormContentType && context.Request.Form is { } form)
        {
            pairs = pairs.Concat(form);
        }

        string[] shown = [.. pairs
            .Where(p => !p.Key.Equals("token", StringComparison.OrdinalIgnoreCase)
                && !p.Key.Contains("password", StringComparison.OrdinalIgnoreCase)
                && !p.Key.Contains("secret", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key + "=" + (p.Value.ToString() is { Length: > 160 } v ? v[..160] + "…" : p.Value.ToString()))];

        return shown.Length == 0 ? string.Empty : " Received: " + string.Join("; ", shown) + ".";
    }

    /// <summary>
    /// <c>createReplica</c> — Esri, <i>Create Replica (Feature Service)</i>: the layers asked for, filtered by the area
    /// and each layer's clause, written as a mobile geodatabase, and registered when <c>syncModel=perLayer</c>.
    /// </summary>
    private static async Task CreateAsync(HttpContext context, string serviceName, ReplicaFaces faces, CancellationToken cancellation)
    {
        if (await AdmitAsync(context, serviceName, cancellation).ConfigureAwait(false) is not { } admitted)
        {
            return;
        }

        (PublishedService service, RequestPrincipal caller) = admitted;
        IServiceProvider services = context.RequestServices;
        Func<string, string?> field = await FieldsAsync(context, cancellation).ConfigureAwait(false);

        if (!OfflineReplicaRequests.TryReadRegisterExisting(field, out Guid? reference, out string? existingError))
        {
            await RefuseAsync(context, 400, existingError! + Received(context)).ConfigureAwait(false);
            return;
        }

        if (reference is { } referenced)
        {
            await RegisterExistingAsync(context, service, caller, field, referenced, cancellation).ConfigureAwait(false);
            return;
        }

        if (!OfflineReplicaRequests.TryReadCreate(field, service, out CreateReplicaRequest? request, out string? error))
        {
            await RefuseAsync(context, 400, error! + Received(context)).ConfigureAwait(false);
            return;
        }

        // A JSON replica is written by this server; only a mobile geodatabase needs the writer a deployment installs.
        IMobileGeodatabaseWriter? writer = null;

        if (!request!.IsJson)
        {
            if (await WriterAsync(context).ConfigureAwait(false) is not { } installed)
            {
                return;
            }

            writer = installed;
        }

        // ---- everything the file needs from the request, while the request is here ----
        (int serviceStatus, byte[] serviceBody) = await ServiceQuery.InnerRequestAsync(
            context, $"{FeatureServerPath(context)}", HttpMethods.Get, Json(), null, null, inner => faces.ServiceDocument(inner, serviceName))
            .ConfigureAwait(false);

        if (serviceStatus != StatusCodes.Status200OK)
        {
            await RefuseAsync(context, serviceStatus, "The service's own document could not be read for the replica.").ConfigureAwait(false);
            return;
        }

        string serviceDocument = Encoding.UTF8.GetString(serviceBody);

        // The planning and the writing are OfflinePackager's, which a map area's packaging calls without a request.
        (PackagePlan? plan, PackageRefusal? refusal) = await OfflinePackager.PlanAsync(
            services, service, request!, serviceDocument, async id => await LayerDocumentAsync(context, faces, serviceName, id).ConfigureAwait(false),
            cancellation).ConfigureAwait(false);

        if (refusal is not null)
        {
            await RefuseAsync(context, refusal.Status, refusal.Message).ConfigureAwait(false);
            return;
        }

        ReplicaJobs jobs = services.GetRequiredService<ReplicaJobs>();

        if (jobs.Start(caller.Principal.Id, service.Id, "esriReplicaResponseTypeData") is not { } job)
        {
            await BusyAsync(context).ConfigureAwait(false);
            return;
        }

        Guid? replicaId = request!.Registered ? Guid.NewGuid() : null;

        // ADR-290: the attachment tables record their changes from before this replica's first generation.
        if (request.Registered)
        {
            await OfflinePackager.PrepareAttachmentsAsync(services, plan!.Layers.Select(l => l.Layer), cancellation).ConfigureAwait(false);
        }

        // D-401: no later than any transaction still writing, so a late commit lands in the first sync's window.
        DateTimeOffset generation = await ClosedGenerationAsync(
            services.GetRequiredService<LayerConnections>(), plan!.Layers.Select(l => l.Layer), jobs.Now, cancellation)
            .ConfigureAwait(false);
        string serviceUrl = TileFaces.Origin(context) + FeatureServerPath(context);
        ReplicaOwner owner = new(caller.Principal.Id, caller.Principal.Name);

        job.ReplicaName = request.Name;
        job.ReplicaId = replicaId;
        job.DownloadName = request.Name + (request.IsJson ? ".json" : ".geodatabase");

        async Task WorkAsync(IServiceProvider scoped, CancellationToken stopping)
        {
            job.Status = "ExportingData";
            job.Updated = jobs.Now;

            string file = jobs.FileFor(job, request.IsJson ? ".json" : ".geodatabase");
            IReadOnlyList<ReplicaLayer> generations = request.IsJson
                ? await OfflinePackager.WriteJsonAsync(
                    scoped, plan!, replicaId, owner, serviceUrl, generation, file, stopping).ConfigureAwait(false)
                : await OfflinePackager.WriteAsync(
                    scoped, writer!, plan!, replicaId, owner, serviceUrl, generation, file, stopping).ConfigureAwait(false);
            job.File = file;

            if (replicaId is not null)
            {
                job.Generations = generations;
            }

            job.Status = "Completed";
            job.Updated = jobs.Now;
        }

        await RunAsync(context, job, request.Async, WorkAsync, cancellation, request.Embedded).ConfigureAwait(false);
    }

    /// <summary>
    /// Decides a registration of existing data: the new replica, or why not (a status and a message naming the value).
    /// </summary>
    /// <param name="reference">The replica the request names, as the store holds it, or null.</param>
    /// <param name="referenceId">The id the request named.</param>
    /// <param name="service">The service the request is on.</param>
    /// <param name="ownerId">The caller, who will own the new replica.</param>
    /// <param name="ownerName">The caller's name.</param>
    /// <param name="requestedName">The <c>replicaName</c> sent, or null.</param>
    /// <param name="now">The moment of registration.</param>
    /// <returns>The replica, or a status and message.</returns>
    internal static (ReplicaRecord? Created, int Status, string? Why) Registration(
        ReplicaRecord? reference, Guid referenceId, PublishedService service, Guid ownerId, string ownerName,
        string? requestedName, DateTimeOffset now)
    {
        string wire = OfflineReplicaRequests.Wire(referenceId);

        if (reference is null || reference.ServiceId != service.Id)
        {
            return (null, 404, $"replicaOptions.registerExistingData.refReplicaId '{wire}' is not a replica registered on this service.");
        }

        if (reference.Layers.FirstOrDefault(l => service.LayerOrTable(l.Id) is null) is { } gone)
        {
            return (null, 409, $"Layer {gone.Id} of replica {wire} is no longer in the service; its package cannot be registered.");
        }

        string name = (requestedName ?? string.Empty).Trim();

        if (name.Length == 0)
        {
            string stem = reference.Name.Length > 100 ? reference.Name[..100] : reference.Name;
            name = stem + "_" + Guid.NewGuid().ToString("N")[..8];
        }
        else if (!OfflineReplicaRequests.IsReplicaName(name))
        {
            return (null, 400, $"replicaName '{name}' is not a valid replica name: it may hold letters, digits and underscores only, as ArcGIS requires.");
        }

        long packaged = reference.Created.ToUnixTimeMilliseconds();

        return (new ReplicaRecord(
            Guid.NewGuid(), name, service.Id, ownerId, ownerName, "perLayer",
            [.. reference.Layers.Select(l => l with { ServerGeneration = Math.Min(l.ServerGeneration, packaged) })],
            reference.ReturnAttachments, reference.AttachmentsSyncDirection, reference.Geometry, reference.Wkid, now, now), 200, null);
    }

    /// <summary>
    /// <c>createReplica</c> with <c>replicaOptions.registerExistingData</c> — a device that downloaded a map area's package
    /// registers its copy: a new <c>perLayer</c> replica of the caller's, with the reference replica's layers and generations.
    /// No data is written or read; the next <c>synchronizeReplica</c> downloads what changed since those generations.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The caller need not own the reference</b> — every device registers its own copy (D-406). They must be allowed to
    /// sync the service, which <see cref="AdmitAsync"/> has checked. The reference must be a replica of this service.
    /// </para>
    /// <para>
    /// <b>Generations are the package's, not the reference's now (INFERRED).</b> A package holds the data as of the
    /// reference's creation; if its packager has synchronised since, the reference's generations are later than the file.
    /// Each layer therefore starts at the lesser of its stored generation and the reference's creation moment.
    /// </para>
    /// </remarks>
    private static async Task RegisterExistingAsync(
        HttpContext context, PublishedService service, RequestPrincipal caller, Func<string, string?> field, Guid referenceId,
        CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;
        IOfflineSyncStore store = services.GetRequiredService<IOfflineSyncStore>();
        ReplicaJobs jobs = services.GetRequiredService<ReplicaJobs>();
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(jobs.Now.ToUnixTimeMilliseconds());

        ReplicaRecord? stored = await store.FindAsync(referenceId, cancellation).ConfigureAwait(false);
        (ReplicaRecord? created, int status, string? why) = Registration(
            stored, referenceId, service, caller.Principal.Id, caller.Principal.Name, field("replicaName"), now);

        if (created is null)
        {
            await RefuseAsync(context, status, why! + (status == 404 ? Received(context) : string.Empty)).ConfigureAwait(false);
            return;
        }

        if (jobs.Start(caller.Principal.Id, service.Id, "esriReplicaResponseTypeData") is not { } job)
        {
            await BusyAsync(context).ConfigureAwait(false);
            return;
        }

        bool async = OfflineReplicaRequests.IsTrue(field("async"));
        bool embedded = !async && (field("transportType") ?? string.Empty).Trim()
            .Equals("esriTransportTypeEmbedded", StringComparison.OrdinalIgnoreCase);
        job.ReplicaName = created.Name;
        job.ReplicaId = created.Id;
        job.DownloadName = created.Name + ".json";

        async Task WorkAsync(IServiceProvider scoped, CancellationToken stopping)
        {
            job.Status = "ExportingData";
            job.Updated = jobs.Now;

            string file = jobs.FileFor(job, ".json");
            await OfflineJsonReplica.WriteRegistrationAsync(file, created, stopping).ConfigureAwait(false);
            job.File = file;

            try
            {
                await store.CreateAsync(created, stopping).ConfigureAwait(false);
            }
            catch
            {
                ReplicaJobs.TryDelete(file);
                throw;
            }

            job.Generations = created.Layers;
            job.Status = "Completed";
            job.Updated = jobs.Now;
        }

        await RunAsync(context, job, async, WorkAsync, cancellation, embedded).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ synchronizeReplica

    /// <summary>
    /// <c>synchronizeReplica</c> — Esri, <i>Synchronize Replica (Feature Service)</i>: the client's uploaded edits applied
    /// through <c>applyEdits</c>, then what changed on the server since each layer's generation, written as a delta.
    /// </summary>
    /// <remarks>
    /// <b>The upload is applied before the answer, even with <c>async=true</c></b>, because it is applied through the
    /// service's own <c>applyEdits</c> on a request of the caller's; the download is what runs behind the status URL.
    /// Bidirectional is upload, then download; the rows the upload named by GlobalID are left out of the download, so a
    /// client is not sent back the edits it has just made (its insert would come back as a second row).
    /// </remarks>
    private static async Task SynchronizeAsync(HttpContext context, string serviceName, ReplicaFaces faces, CancellationToken cancellation)
    {
        if (await AdmitAsync(context, serviceName, cancellation).ConfigureAwait(false) is not { } admitted)
        {
            return;
        }

        (PublishedService service, RequestPrincipal caller) = admitted;
        IServiceProvider services = context.RequestServices;
        Func<string, string?> field = await FieldsAsync(context, cancellation).ConfigureAwait(false);

        if (!OfflineReplicaRequests.TryReadSynchronize(field, out SynchronizeReplicaRequest? request, out string? error))
        {
            await RefuseAsync(context, 400, error!).ConfigureAwait(false);
            return;
        }

        IMobileGeodatabaseWriter? writer = null;

        if (request!.DataFormat != "json")
        {
            if (await WriterAsync(context).ConfigureAwait(false) is not { } installed)
            {
                return;
            }

            writer = installed;
        }

        IOfflineSyncStore store = services.GetRequiredService<IOfflineSyncStore>();

        if (await OwnReplicaAsync(context, store, service, caller, request.ReplicaId, cancellation).ConfigureAwait(false) is not { } replica)
        {
            return;
        }

        // The layers this sync covers, each with the generation it starts from and its direction.
        List<(ReplicaLayer Stored, long From, string Direction)> covered = [];

        foreach (ReplicaLayer stored in replica.Layers)
        {
            SyncLayerRequest? asked = request.Layers.FirstOrDefault(l => l.Id == stored.Id);

            if (request.Layers.Count > 0 && asked is null)
            {
                continue;
            }

            covered.Add((stored, asked?.ServerGeneration ?? stored.ServerGeneration, asked?.Direction ?? request.Direction));
        }

        if (request.Layers.FirstOrDefault(l => replica.Layers.All(r => r.Id != l.Id)) is { } stranger)
        {
            await RefuseAsync(context, 400, $"syncLayers names layer {stranger.Id}, which is not in replica {OfflineReplicaRequests.Wire(replica.Id)}.")
                .ConfigureAwait(false);
            return;
        }

        bool uploading = (request.UploadId is not null || request.Edits is not null)
            && covered.Any(c => c.Direction is "upload" or "bidirectional");
        bool downloading = covered.Any(c => c.Direction is "download" or "bidirectional");
        string? uploadPath = null;

        if (uploading && request.UploadId is not null)
        {
            uploadPath = ArcGisAppendEndpoints.WaitingUploadOf(request.UploadId, caller.Principal.Id.ToString());

            if (uploadPath is null)
            {
                await RefuseAsync(context, 400,
                    $"editsUploadID '{request.UploadId}': no upload of yours is waiting here. Upload the delta to this service's "
                    + "uploads/upload first; an upload is kept for an hour, on the server it was sent to.").ConfigureAwait(false);
                return;
            }
        }

        ServiceContexts contexts = services.GetRequiredService<ServiceContexts>();
        LayerConnections connections = services.GetRequiredService<LayerConnections>();
        List<Planned> planned = [];

        foreach ((ReplicaLayer stored, _, _) in covered)
        {
            if (service.LayerOrTable(stored.Id) is not { } layer)
            {
                await RefuseAsync(context, 409,
                    $"Layer {stored.Id} of replica {OfflineReplicaRequests.Wire(replica.Id)} is no longer in the service; the replica "
                    + "cannot be synchronised. Unregister it and take the area offline again.").ConfigureAwait(false);
                return;
            }

            (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            if (await LayerDocumentAsync(context, faces, serviceName, stored.Id).ConfigureAwait(false) is not { } document)
            {
                await RefuseAsync(context, 502, $"Layer {stored.Id}'s own document could not be read for the sync.").ConfigureAwait(false);
                return;
            }

            ReplicaLayerQuery query = new(stored.QueryOption, stored.Where, stored.UseGeometry);
            Geometry? area = null;
            int srid = replica.Wkid ?? layer.PublishedSrid;

            if (replica.Geometry is { } stored2
                && OfflineReplicaRequests.TryReadArea(stored2, null, replica.Wkid?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    srid, out Geometry? read, out _, out int readSrid, out _))
            {
                area = read;
                srid = readSrid;
            }

            CreateReplicaRequest scope = new(replica.Name, [stored.Id], new Dictionary<int, ReplicaLayerQuery> { [stored.Id] = query },
                area, area?.Envelope, srid, replica.Geometry, replica.ReturnAttachments, replica.AttachmentsSyncDirection, "perLayer", false);

            if (Filter.Of(query, scope, described, out string? why) is not { } filter)
            {
                await RefuseAsync(context, 409, $"Layer {stored.Id}'s stored filter no longer reads: {why}").ConfigureAwait(false);
                return;
            }

            planned.Add(new Planned(stored.Id, layer, source, described, document, filter));
        }

        if (await WktsAsync(context, planned.Select(p => p.Wkid), cancellation).ConfigureAwait(false) is not { } wkts)
        {
            return;
        }

        List<OfflineLayer> shapes = [.. planned.Select(p => OfflineReplicaShapes.Layer(
            service.Name, p.Id, p.Document, p.Wkid, wkts[p.Wkid], _ => Empty<OfflineRow>(), _ => Empty<OfflineAttachment>()))];

        ReplicaJobs jobs = services.GetRequiredService<ReplicaJobs>();
        ILogger log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Graticula.Offline.Sync");
        if (jobs.Start(caller.Principal.Id, service.Id,
                downloading ? "esriReplicaResponseTypeEdits" : "esriReplicaResponseTypeNoEdits") is not { } job)
        {
            await BusyAsync(context).ConfigureAwait(false);
            return;
        }

        job.ReplicaName = replica.Name;
        job.ReplicaId = replica.Id;
        bool jsonSync = request.DataFormat == "json";

        // D-426: a JSON download names an attachment by its address unless the client asked for the bytes inline
        // (`returnAttachmentsDataByUrl=false`, Synchronize Replica, ArcGIS REST).
        string serviceUrl = TileFaces.Origin(context) + FeatureServerPath(context);
        bool attachmentsByUrl = !string.Equals(field("returnAttachmentsDataByUrl")?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        job.DownloadName = replica.Name + (jsonSync ? "_changes.json" : "_changes.geodatabase");

        // ---- the upload, on this request ----
        HashSet<Guid> uploaded = [];

        if (uploading)
        {
            job.Status = "ImportChanges";

            HashSet<int> uploadable = [.. covered.Where(c => c.Direction is "upload" or "bidirectional").Select(c => c.Stored.Id)];
            bool takesAttachments = request.ReturnAttachments && replica.ReturnAttachments && replica.AttachmentsSyncDirection != "none";

            // D-426: ArcGIS's JSON upload (`edits`) and the geodatabase delta are two readings of one upload, applied by one path.
            string? refused = request.Edits is { } json
                ? await UploadJsonAsync(
                    context, faces, serviceName, connections, json, shapes, planned, uploadable, takesAttachments, uploaded, cancellation)
                    .ConfigureAwait(false)
                : await UploadAsync(
                    context, faces, serviceName, connections, uploadPath!, shapes, planned, uploadable, takesAttachments, uploaded, cancellation)
                    .ConfigureAwait(false);

            if (refused is not null)
            {
                job.Status = "Failed";
                job.Error = refused;
                job.Updated = jobs.Now;
                await RefuseAsync(context, 400, refused).ConfigureAwait(false);
                return;
            }

            if (request.UploadId is not null)
            {
                ArcGisAppendEndpoints.Spend(request.UploadId);
            }
        }

        // The new generation is taken after the upload, so the client's own edits are inside this download's window and
        // are left out of it by GlobalID (`uploaded`).
        DateTimeOffset afterUpload = jobs.Now;
        // D-401: and no later than any transaction still writing, whose rows then fall in the next window.
        DateTimeOffset generation = await ClosedGenerationAsync(connections, planned.Select(p => p.Layer), afterUpload, cancellation)
            .ConfigureAwait(false);

        // D-401: an upload-only sync's GlobalIDs are remembered at the first whole millisecond at or after the upload
        // ended, not at the generation. The generation is floored to a millisecond, so the upload's own writes can sit
        // later in that same millisecond; read back from the floor they looked like the server's change and were sent to
        // the device again. CI's faster runner did that (AnUploadOnlySyncIsNotEchoedTests); this machine never had.
        // Taken from the upload's end and not from the generation, which may now be earlier still (ClosedGenerationAsync).
        DateTimeOffset floored = DateTimeOffset.FromUnixTimeMilliseconds(afterUpload.ToUnixTimeMilliseconds());
        DateTimeOffset uploadedBy = afterUpload > floored ? floored.AddMilliseconds(1) : floored;

        async Task WorkAsync(IServiceProvider scoped, CancellationToken stopping)
        {
            List<ReplicaLayer> advanced = [];
            List<OfflineLayerChanges> jsonChanges = [];

            if (downloading)
            {
                job.Status = "ExportChanges";
                job.Updated = jobs.Now;
                List<OfflineLayerChanges> changes = [];

                foreach ((Planned p, OfflineLayer shape) in planned.Zip(shapes))
                {
                    (ReplicaLayer stored, long from, string direction) = covered.First(c => c.Stored.Id == p.Id);
                    SyncWindow(log, replica.Id, p.Id, from, stored.ServerGeneration, direction, request.ReturnAttachments);

                    if (direction is not ("download" or "bidirectional"))
                    {
                        continue;
                    }

                    // D-401: what earlier upload-only syncs applied is this replica's own too, while the server has not
                    // changed it since.
                    IReadOnlySet<Guid> own = stored.Own is { Count: > 0 } remembered
                        ? await StillOwnAsync(connections, p, shape, remembered, generation, uploaded, stopping).ConfigureAwait(false)
                        : uploaded;

                    ReplicaChanges found = OfflineReplicaShapes.WithoutOwn(
                        await ChangesAsync(
                            connections, p, shape, DateTimeOffset.FromUnixTimeMilliseconds(from), generation, stopping).ConfigureAwait(false),
                        OfflineReplicaShapes.IndexOf(shape, shape.GlobalIdField!),
                        own);

                    // ADR-290: the attachments the server changed, read from the attachment table's own record of changes, and
                    // only where the replica takes attachments down.
                    AttachmentDownload attached = request.ReturnAttachments && replica.ReturnAttachments
                        && replica.AttachmentsSyncDirection is "bidirectional" or "download"
                        && shape.HasAttachments && p.Layer.KeepsAttachments
                        ? await AttachmentChangesAsync(connections, p, shape, DateTimeOffset.FromUnixTimeMilliseconds(from), generation, found, own, stopping)
                            .ConfigureAwait(false)
                        : AttachmentDownload.Empty;
                    SyncAttachments(log, replica.Id, p.Id, attached.Inserts.Count, attached.Updates.Count, attached.Deletes.Count);

                    if (attached.FullResend)
                    {
                        FullResend(log, replica.Id, p.Id, attached.Updates.Count);
                    }

                    if (found.Inserts.Count + found.Updates.Count + found.Deletes.Count + attached.Count > 0 || attached.FullResend)
                    {
                        changes.Add(new OfflineLayerChanges(
                            shape, found.Inserts, found.Updates, found.Deletes, attached.Inserts, attached.Updates, attached.Deletes,
                            AdvanceAttachments: attached.FullResend));
                    }
                }

                string file = jobs.FileFor(job, jsonSync ? ".json" : ".geodatabase");

                if (!jsonSync)
                {
                    await writer!.WriteDeltaAsync(new OfflineDelta(replica.Id, generation.ToUnixTimeMilliseconds(), changes, service.Name), file, stopping)
                        .ConfigureAwait(false);
                }

                job.File = file;
                jsonChanges = changes;
            }

            foreach (ReplicaLayer stored in replica.Layers)
            {
                bool down = covered.Any(c => c.Stored.Id == stored.Id && c.Direction is "download" or "bidirectional");

                bool up = covered.Any(c => c.Stored.Id == stored.Id && c.Direction == "upload");

                // A layer only uploaded keeps its generation: advancing it would skip the server's changes it has not had.
                // What it uploaded is remembered instead, so the next download does not send it back (D-401).
                advanced.Add(
                    down ? stored with { ServerGeneration = generation.ToUnixTimeMilliseconds(), Own = null }
                    : up && uploaded.Count > 0 ? stored with { Own = Remember(stored.Own, uploaded, uploadedBy) }
                    : stored);
            }

            if (jsonSync && downloading && job.File is { } jsonFile)
            {
                // JSON edits state the generations the sync leaves the replica at, so they are written after they are known.
                await OfflineJsonReplica.WriteChangesAsync(
                    jsonFile, replica, jsonChanges, advanced, stopping, serviceUrl, attachmentsByUrl).ConfigureAwait(false);
            }

            if (request.CloseReplica)
            {
                await store.DeleteAsync(replica.Id, stopping).ConfigureAwait(false);
            }
            else
            {
                await store.AdvanceAsync(replica.Id, advanced, jobs.Now, stopping).ConfigureAwait(false);
            }

            job.Generations = advanced;
            job.Status = "Completed";
            job.Updated = jobs.Now;
        }

        await RunAsync(context, job, request.Async, WorkAsync, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads an uploaded delta and applies it: the rows through the service's <c>applyEdits</c> by GlobalID, the
    /// attachments through each layer's attachment store. Answers null when it was applied, or why not; every GlobalID
    /// the upload names is added to <paramref name="uploaded"/>.
    /// </summary>
    private static async Task<string?> UploadAsync(
        HttpContext context,
        ReplicaFaces faces,
        string serviceName,
        LayerConnections connections,
        string path,
        List<OfflineLayer> shapes,
        List<Planned> planned,
        HashSet<int> uploadable,
        bool attachments,
        HashSet<Guid> uploaded,
        CancellationToken cancellation)
    {
        OfflineDelta delta;

        // ADR-288 condition 2: what a client uploads is kept for reading when `Graticula:Offline:KeepUploadsIn` names a
        // folder. Off unless set, and meant for a measurement, not for a site — the file is the client's data.
        if (context.RequestServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?["Graticula:Offline:KeepUploadsIn"]
                is { Length: > 0 } keep)
        {
            try
            {
                Directory.CreateDirectory(keep);
                File.Copy(path, Path.Combine(keep, $"upload-{DateTime.UtcNow:yyyyMMddHHmmssfff}.geodatabase"), overwrite: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A measurement aid that fails does not fail the sync.
            }
        }

        // ADR-288 condition 7: the upload is parsed in a child process, never here. A build without a reader registered
        // refuses rather than falling back to reading in-process.
        if (context.RequestServices.GetService<IOfflineDeltaReader>() is not { } reader)
        {
            return "This server has no offline reader installed, so it cannot read an upload (ADR-288 condition 7). "
                + "Nothing was applied.";
        }

        try
        {
            delta = await reader.ReadDeltaAsync(path, shapes, cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or FormatException or NotSupportedException or InvalidOperationException)
        {
            return $"The uploaded delta could not be read: {e.Message} Nothing was applied.";
        }

        List<ReplicaLayerEdits> edits = [];

        foreach (OfflineLayerChanges changes in delta.Layers.Where(c => uploadable.Contains(c.Layer.Id)))
        {
            Planned p = planned.First(x => x.Id == changes.Layer.Id);
            OfflineLayer shape = shapes.First(s => s.Id == changes.Layer.Id);
            OfflineLayerChanges named = changes with { Layer = shape };

            if (shape.GlobalIdField is not { } globalIdField)
            {
                return $"Layer {shape.Id} has no GlobalID, so its offline edits cannot be named. Nothing was applied.";
            }

            HashSet<Guid> referenced = OfflineReplicaShapes.GlobalIdsOf(named);
            IReadOnlyDictionary<Guid, long> existing = referenced.Count == 0
                ? new Dictionary<Guid, long>()
                : await connections.ObjectIdsOfAsync(p.Layer, globalIdField, referenced, cancellation).ConfigureAwait(false);

            // <b>A row the client changed and the server had already deleted is not the client's own edit</b> — ADR-288
            // §5.5, measured 2026-11-10: its update is dropped, so the download must still send the server's delete, or
            // the phone keeps a row the server no longer has. Only what was applied is left out of the download.
            HashSet<Guid> changedOrRemoved = OfflineReplicaShapes.GlobalIdsOf(named with
            {
                Inserts = [],
                AttachmentInserts = [],
                AttachmentUpdates = [],
                AttachmentDeletes = [],
            });
            uploaded.UnionWith(referenced.Where(id => !changedOrRemoved.Contains(id) || existing.ContainsKey(id)));

            // ADR-290: the attachments the device sent are its own as well. The record of changes names them, with the
            // GlobalID the device gave, so the download leaves them out instead of sending the device its own photograph.
            uploaded.UnionWith(changes.AttachmentInserts.Concat(changes.AttachmentUpdates).Select(a => a.GlobalId));
            uploaded.UnionWith(changes.AttachmentDeletes.Select(k => k.GlobalId));

            ReplicaLayerEdits layerEdits = OfflineReplicaShapes.Edits(
                named, OfflineReplicaShapes.EditableFields(p.Document), existing.Keys.ToHashSet());
            if (layerEdits.Adds is not null || layerEdits.Updates is not null || layerEdits.Deletes is not null)
            {
                edits.Add(layerEdits);
            }
        }

        return await ApplyAsync(
            context, faces, serviceName, connections, edits, planned,
            [.. delta.Layers.Where(c => uploadable.Contains(c.Layer.Id)).Select(c => c with { Layer = shapes.First(s => s.Id == c.Layer.Id) })],
            attachments, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// The JSON upload — <c>synchronizeReplica</c>'s <c>edits</c>, D-426: read into the same edits and the same attachment
    /// changes a geodatabase delta is, and applied by <see cref="ApplyAsync"/> under the same conflict rule (ADR-288 §5.5).
    /// Answers null when it was applied, or why not; nothing is applied when any part cannot be read.
    /// </summary>
    private static async Task<string?> UploadJsonAsync(
        HttpContext context,
        ReplicaFaces faces,
        string serviceName,
        LayerConnections connections,
        string json,
        List<OfflineLayer> shapes,
        List<Planned> planned,
        HashSet<int> uploadable,
        bool attachments,
        HashSet<Guid> uploaded,
        CancellationToken cancellation)
    {
        if (!OfflineJsonEdits.TryRead(json, out List<OfflineJsonEdits.Entry> entries, out string? error))
        {
            return error + " Nothing was applied.";
        }

        List<ReplicaLayerEdits> edits = [];
        List<OfflineLayerChanges> attached = [];
        HashSet<Guid> pending = [];

        foreach (OfflineJsonEdits.Entry entry in entries)
        {
            if (planned.FirstOrDefault(x => x.Id == entry.Id) is not { } p)
            {
                return $"edits names layer {entry.Id}, which is not in this replica. Nothing was applied.";
            }

            if (!uploadable.Contains(entry.Id))
            {
                continue;
            }

            OfflineLayer shape = shapes.First(s => s.Id == entry.Id);

            if (shape.GlobalIdField is not { } globalIdField)
            {
                return $"Layer {shape.Id} has no GlobalID, so its offline edits cannot be named. Nothing was applied.";
            }

            HashSet<Guid> referenced = OfflineJsonEdits.FeatureGlobalIds(entry, globalIdField);
            IReadOnlyDictionary<Guid, long> existing = referenced.Count == 0
                ? new Dictionary<Guid, long>()
                : await connections.ObjectIdsOfAsync(p.Layer, globalIdField, referenced, cancellation).ConfigureAwait(false);

            if (OfflineJsonEdits.Edits(entry, shape, globalIdField, OfflineReplicaShapes.EditableFields(p.Document), existing.Keys.ToHashSet(), out error)
                is not { } layerEdits)
            {
                return error + " Nothing was applied.";
            }

            // The same rule as the geodatabase upload: what the client changed and the server had already deleted is not the
            // client's own edit, so the download still sends the server's delete. An add is the client's own either way.
            HashSet<Guid> changedOrRemoved = [.. referenced.Except(OfflineJsonEdits.AddedGlobalIds(entry, globalIdField))];
            pending.UnionWith(referenced.Where(id => !changedOrRemoved.Contains(id) || existing.ContainsKey(id)));

            if (OfflineJsonEdits.Attachments(entry, shape, out error) is not { } layerAttachments)
            {
                return error + " Nothing was applied.";
            }

            pending.UnionWith(layerAttachments.AttachmentInserts.Concat(layerAttachments.AttachmentUpdates).Select(a => a.GlobalId));
            pending.UnionWith(layerAttachments.AttachmentDeletes.Select(k => k.GlobalId));
            attached.Add(layerAttachments);

            if (layerEdits.Adds is not null || layerEdits.Updates is not null || layerEdits.Deletes is not null)
            {
                edits.Add(layerEdits);
            }
        }

        string? refused = await ApplyAsync(context, faces, serviceName, connections, edits, planned, attached, attachments, cancellation)
            .ConfigureAwait(false);

        if (refused is null)
        {
            uploaded.UnionWith(pending);
        }

        return refused;
    }

    /// <summary>
    /// Applies an upload, however it was read: the rows through the service's <c>applyEdits</c> by GlobalID, then the
    /// attachments through each layer's attachment store. Answers null when it was applied, or why not.
    /// </summary>
    private static async Task<string?> ApplyAsync(
        HttpContext context,
        ReplicaFaces faces,
        string serviceName,
        LayerConnections connections,
        List<ReplicaLayerEdits> edits,
        List<Planned> planned,
        List<OfflineLayerChanges> attachmentChanges,
        bool attachments,
        CancellationToken cancellation)
    {
        if (edits.Count > 0)
        {
            JsonArray entries = [];

            foreach (ReplicaLayerEdits e in edits)
            {
                JsonObject entry = new() { ["id"] = e.LayerId };

                if (e.Adds is not null) entry["adds"] = JsonNode.Parse(e.Adds);
                if (e.Updates is not null) entry["updates"] = JsonNode.Parse(e.Updates);
                if (e.Deletes is not null) entry["deletes"] = JsonNode.Parse(e.Deletes);

                entries.Add(entry);
            }

            Dictionary<string, StringValues> form = new(StringComparer.OrdinalIgnoreCase)
            {
                ["f"] = "json",
                ["edits"] = entries.ToJsonString(),
                ["useGlobalIds"] = "true",
                ["rollbackOnFailure"] = "true",
            };

            (int status, byte[] body) = await ServiceQuery.InnerRequestAsync(
                context, FeatureServerPath(context) + "/applyEdits", HttpMethods.Post, [], form, null,
                inner => faces.ApplyEdits(inner, serviceName)).ConfigureAwait(false);

            if (EditFailure(status, body) is { } failed)
            {
                return $"The uploaded edits were refused, and none was applied: {failed}";
            }
        }

        if (attachments)
        {
            foreach (OfflineLayerChanges changes in attachmentChanges)
            {
                Planned p = planned.First(x => x.Id == changes.Layer.Id);

                if (await ApplyAttachmentsAsync(connections, p, changes.Layer, changes, cancellation).ConfigureAwait(false)
                    is { } refused)
                {
                    return refused;
                }
            }
        }

        return null;
    }

    /// <summary>What went wrong in an <c>applyEdits</c> answer, or null when every edit succeeded.</summary>
    internal static string? EditFailure(int status, byte[] body)
    {
        JsonNode? answer;

        try
        {
            answer = body.Length == 0 ? null : JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return $"applyEdits answered {status} with a body that is not JSON.";
        }

        if (answer is JsonObject refusal && refusal["error"]?["message"] is JsonValue message && message.TryGetValue(out string? said))
        {
            return said;
        }

        if (status != StatusCodes.Status200OK)
        {
            return $"applyEdits answered {status}.";
        }

        if (answer is JsonArray layers)
        {
            foreach (JsonNode? layer in layers)
            {
                foreach (string kind in (string[])["addResults", "updateResults", "deleteResults"])
                {
                    if (layer?[kind] is JsonArray results
                        && results.FirstOrDefault(r => r?["success"] is JsonValue s && s.TryGetValue(out bool ok) && !ok) is { } bad)
                    {
                        string? description = bad["error"]?["description"]?.GetValue<string>();
                        return $"layer {layer["id"]}: {description ?? "an edit was refused"}";
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Applies a layer's uploaded attachment changes. Answers null, or why not.</summary>
    private static async Task<string?> ApplyAttachmentsAsync(
        LayerConnections connections, Planned p, OfflineLayer shape, OfflineLayerChanges changes, CancellationToken cancellation)
    {
        if (changes.AttachmentInserts.Count + changes.AttachmentUpdates.Count + changes.AttachmentDeletes.Count == 0)
        {
            return null;
        }

        if (!p.Layer.KeepsAttachments || shape.GlobalIdField is not { } globalIdField)
        {
            return $"Layer {p.Id} keeps no attachments, and the upload carries some. The rows were applied; the attachments were not.";
        }

        IAttachmentStore store = connections.AttachmentsFor(p.Layer);
        HashSet<Guid> parents = [.. changes.AttachmentInserts.Concat(changes.AttachmentUpdates).Select(a => a.ParentGlobalId)];
        IReadOnlyDictionary<Guid, long> owners = parents.Count == 0
            ? new Dictionary<Guid, long>()
            : await connections.ObjectIdsOfAsync(p.Layer, globalIdField, parents, cancellation).ConfigureAwait(false);

        foreach (OfflineAttachment added in changes.AttachmentInserts)
        {
            if (!owners.TryGetValue(added.ParentGlobalId, out long feature))
            {
                continue; // its feature was deleted on the server, whose delete wins (ADR-288 §5.5)
            }

            await using MemoryStream bytes = new(added.Data.ToArray(), writable: false);
            (string sniffed, Stream content) = await ContentSniffer.SniffAsync(bytes, cancellation).ConfigureAwait(false);

            // ADR-290: the GlobalID the device gave it is kept, so the device's later update or delete of it is recognised.
            if (store is IAttachmentSync keeping && added.GlobalId != Guid.Empty)
            {
                await keeping.AddAsync(feature, Path.GetFileName(added.Name), sniffed, added.ContentType, content, added.GlobalId, cancellation)
                    .ConfigureAwait(false);
            }
            else
            {
                await store.AddAsync(feature, Path.GetFileName(added.Name), sniffed, added.ContentType, content, cancellation).ConfigureAwait(false);
            }
        }

        // What an update or a delete names is found by the GlobalID the device sent (ADR-290): a kept one names the
        // attachment whatever id the device holds, a derived one only with the attachment's own id.
        IReadOnlyDictionary<Guid, int> byKept = new Dictionary<Guid, int>();
        IReadOnlyDictionary<int, Guid?> existing = new Dictionary<int, Guid?>();
        OfflineAttachment[] named = [.. changes.AttachmentUpdates];

        if (store is IAttachmentSync lookup && (named.Length > 0 || changes.AttachmentDeletes.Count > 0))
        {
            byKept = await lookup.IdsOfAsync(
                [.. named.Select(a => a.GlobalId).Concat(changes.AttachmentDeletes.Select(k => k.GlobalId)).Distinct()], cancellation)
                .ConfigureAwait(false);
            existing = await lookup.GlobalIdsAsync(
                [.. named.Select(a => a.AttachmentId).Concat(changes.AttachmentDeletes.Select(k => k.ObjectId))
                    .Where(i => i is >= 1 and <= int.MaxValue).Select(i => (int)i).Distinct()], cancellation)
                .ConfigureAwait(false);
        }
        else if (named.Length > 0 || changes.AttachmentDeletes.Count > 0)
        {
            // A store that keeps no GlobalID: every attachment is called by the one derived from its id, as it always was.
            // Whether one exists is then the store's to say when the update or delete reaches it.
            existing = named.Select(a => a.AttachmentId).Concat(changes.AttachmentDeletes.Select(k => k.ObjectId))
                .Where(i => i is >= 1 and <= int.MaxValue).Select(i => (int)i).Distinct()
                .ToDictionary(i => i, _ => (Guid?)null);
        }

        foreach (OfflineAttachment changed in changes.AttachmentUpdates)
        {
            if (!owners.TryGetValue(changed.ParentGlobalId, out long feature)
                || OfflineReplicaShapes.ResolveAttachment(p.Layer.Id, changed.AttachmentId, changed.GlobalId, byKept, existing) is not { } id)
            {
                continue;
            }

            await using MemoryStream bytes = new(changed.Data.ToArray(), writable: false);
            (string sniffed, Stream content) = await ContentSniffer.SniffAsync(bytes, cancellation).ConfigureAwait(false);
            await store.UpdateAsync(feature, id, Path.GetFileName(changed.Name), sniffed, changed.ContentType, content, cancellation)
                .ConfigureAwait(false);
        }

        int[] deletes = [.. changes.AttachmentDeletes
            .Select(k => OfflineReplicaShapes.ResolveAttachment(p.Layer.Id, k.ObjectId, k.GlobalId, byKept, existing))
            .OfType<int>()];

        if (deletes.Length > 0)
        {
            await store.DeleteAsync(deletes, cancellation).ConfigureAwait(false);
        }

        return null;
    }

    // ------------------------------------------------------------------------------------------------ the rest

    /// <summary><c>unRegisterReplica</c> — Esri, <i>Unregister Replica</i>: the registration goes; the device keeps its file.</summary>
    private static async Task UnregisterAsync(
        HttpContext context, string serviceName, CatalogFallback catalog, IOfflineSyncStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false) is not { } service
            || await SignedInAsync(context).ConfigureAwait(false) is not { } caller)
        {
            return;
        }

        Func<string, string?> field = await FieldsAsync(context, cancellation).ConfigureAwait(false);

        if (!OfflineReplicaRequests.TryReadReplicaId(field("replicaID"), out Guid id))
        {
            await RefuseAsync(context, 400, $"replicaID '{field("replicaID")}' is not a replica id.").ConfigureAwait(false);
            return;
        }

        if (await OwnReplicaAsync(context, store, service, caller, id, cancellation).ConfigureAwait(false) is not { } replica)
        {
            return;
        }

        await store.DeleteAsync(replica.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.replica.unregister", service.Name,
            AdminEndpoints.Detail(new { replica = replica.Id, name = replica.Name }), succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { success = true }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary><c>replicas</c> — Esri, <i>Replicas</i>: the caller's own, or every one to an administrator.</summary>
    private static async Task ListAsync(
        HttpContext context, string serviceName, CatalogFallback catalog, IOfflineSyncStore store, CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false) is not { } service
            || await SignedInAsync(context).ConfigureAwait(false) is not { } caller)
        {
            return;
        }

        bool all = IsAdministrator(caller);
        IReadOnlyList<ReplicaRecord> replicas = await store.ListAsync(service.Id, cancellation).ConfigureAwait(false);

        await Results.Json(replicas
                .Where(r => all || r.OwnerId == caller.Principal.Id)
                .Select(r => new { replicaName = r.Name, replicaID = OfflineReplicaRequests.Wire(r.Id) }))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary><c>replicas/{id}</c> — Esri, <i>Replica</i>: one registration, as ArcGIS describes it.</summary>
    private static async Task ReplicaAsync(
        HttpContext context, string serviceName, string replicaId, CatalogFallback catalog, IOfflineSyncStore store,
        CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false) is not { } service
            || await SignedInAsync(context).ConfigureAwait(false) is not { } caller)
        {
            return;
        }

        if (!OfflineReplicaRequests.TryReadReplicaId(replicaId, out Guid id))
        {
            await RefuseAsync(context, 400, $"'{replicaId}' is not a replica id.").ConfigureAwait(false);
            return;
        }

        if (await OwnReplicaAsync(context, store, service, caller, id, cancellation).ConfigureAwait(false) is not { } replica)
        {
            return;
        }

        await Results.Json(OfflineReplicaShapes.Replica(replica)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>A replica job's status — the <c>statusUrl</c> of an asynchronous request.</summary>
    private static async Task JobAsync(
        HttpContext context, string serviceName, Guid jobId, CatalogFallback catalog, ReplicaJobs jobs, CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false) is not { } service
            || await SignedInAsync(context).ConfigureAwait(false) is not { } caller)
        {
            return;
        }

        if (jobs.Find(jobId) is not { } job || job.ServiceId != service.Id || (job.Owner != caller.Principal.Id && !IsAdministrator(caller)))
        {
            await RefuseAsync(context, 404,
                $"There is no replica job {jobId} of yours here. A job is kept for a day, on the server that ran it, and does not "
                + "survive its restart.").ConfigureAwait(false);
            return;
        }

        // The job runs on another thread: read between the result URL and the status, it could say Completed with no
        // resultUrl, and a client polling for one would stop with nothing (seen 2026-11-22 on an extractChanges job).
        // A job's file is set before it is Completed, so asking again once it says Completed finds it.
        string? result = ResultUrl(context, job);
        System.Text.Json.Nodes.JsonObject status = OfflineReplicaShapes.Status(job, result);

        if (result is null && status["status"]?.GetValue<string>() == "Completed")
        {
            status = OfflineReplicaShapes.Status(job, ResultUrl(context, job));
        }

        await Results.Json(status).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>A replica job's file — to the caller who asked for it, and nobody else.</summary>
    private static async Task FileAsync(
        HttpContext context, string serviceName, Guid jobId, CatalogFallback catalog, ReplicaJobs jobs, CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, catalog, serviceName, cancellation).ConfigureAwait(false) is not { } service
            || await SignedInAsync(context).ConfigureAwait(false) is not { } caller)
        {
            return;
        }

        if (jobs.Find(jobId) is not { File: { } file } job || job.ServiceId != service.Id || job.Owner != caller.Principal.Id
            || !File.Exists(file))
        {
            await RefuseAsync(context, 404, $"There is no replica file {jobId} of yours here.").ConfigureAwait(false);
            return;
        }

        context.Response.Headers.CacheControl = "private, no-store";
        await Results.File(file, file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? OfflineJsonReplica.MediaType : "application/x-sqlite3",
                job.DownloadName).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ reading rows

    /// <summary>
    /// How long a transaction that has written elsewhere in a layer's database, and holds nothing of the layer, still
    /// closes the layer's generation at its start — D-498. <b>INFERRED</b> (ADR-288 §5.12): a minute is far longer than
    /// any edit of this server's reaches its next layer, and short enough that a long import into another table, or a
    /// session left idle in a transaction, widens syncs for a minute rather than for as long as it stays open.
    /// </summary>
    internal static readonly TimeSpan OtherWritersFor = TimeSpan.FromMinutes(1);

    /// <summary>A layer of a replica, with what its rows are read through.</summary>
    /// <summary>
    /// A generation no later than the start of any transaction still writing to these layers' databases — D-401.
    /// </summary>
    /// <param name="connections">Where the layers' histories are.</param>
    /// <param name="layers">The layers the generation is for.</param>
    /// <param name="now">The generation as it would otherwise be.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><paramref name="now"/>, or a millisecond before the oldest open writing transaction began, floored.</returns>
    /// <remarks>
    /// <para>
    /// <b>Why:</b> a history row is stamped with its transaction's start. A transaction that began before a generation
    /// and committed after the read was in neither window and never reached the replica. A generation taken before it
    /// began puts its rows in the next window.
    /// </para>
    /// <para>
    /// <b>What that costs, measured:</b> the next window can overlap this one, so a row already sent may be sent again —
    /// an insert of a GlobalID the client holds, or a delete of one it no longer has. Field Maps 26.2.2 takes both
    /// quietly and applies a repeated insert's values as an update (2026-11-22, on the emulator against dev; D-401). The
    /// overlap only happens while a writer was open, which is exactly when the gap it replaces would have happened.
    /// </para>
    /// <para>
    /// <b>A history that cannot say</b> (another engine, a file, a failed read) leaves <paramref name="now"/> as it was,
    /// which is the generation this server took before.
    /// </para>
    /// </remarks>
    internal static async Task<DateTimeOffset> ClosedGenerationAsync(
        LayerConnections connections, IEnumerable<PublishedLayer> layers, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // D-471: the generation is compared with history stamps the database's clock made, so it is taken from that clock —
        // the earliest of the databases' clocks where the layers are in more than one. The application's `now` is kept only
        // where no database said (an engine that does not, or one that could not be reached).
        DateTimeOffset? databases = null;
        List<DateTimeOffset> oldestWrites = [];
        HashSet<string> clocksRead = new(StringComparer.Ordinal);

        // D-498: every layer is asked, not one per database, because the writers that count are those of its own tables.
        foreach (PublishedLayer layer in layers)
        {
            DateTimeOffset? oldest;
            IFeatureHistory history;

            try
            {
                history = connections.HistoryFor(layer);
                oldest = await history.OldestOpenWriteAsync(OtherWritersFor, cancellationToken).ConfigureAwait(false);

                if (clocksRead.Add(layer.ConnectionString)
                    && await history.DatabaseNowAsync(cancellationToken).ConfigureAwait(false) is { } clock
                    && (databases is null || clock < databases))
                {
                    databases = clock;
                }
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                oldest = null;
            }

            if (oldest is { } seen)
            {
                oldestWrites.Add(seen);
            }
        }

        DateTimeOffset closed = databases ?? now;

        foreach (DateTimeOffset oldest in oldestWrites)
        {

            if (oldest <= closed)
            {
                closed = oldest.AddMilliseconds(-1);
            }
        }

        return DateTimeOffset.FromUnixTimeMilliseconds(closed.ToUnixTimeMilliseconds());
    }

    internal sealed record Planned(
        int Id, PublishedLayer Layer, IFeatureSource Source, LayerDescription Described, string Document, Filter Filter)
    {
        /// <summary>The reference its rows are read in: the one asked for, or the one its document states.</summary>
        public int Wkid => OutWkid ?? OfflineReplicaShapes.WkidOf(JsonDocument.Parse(Document).RootElement) ?? Layer.PublishedSrid;

        /// <summary>An <c>outSR</c> its rows are read in instead of its document's reference (ADR-311 §5.4), or null.</summary>
        public int? OutWkid { get; init; }
    }

    /// <summary>What a layer's rows are filtered by in a replica.</summary>
    internal sealed record Filter(string Option, string Where, bool UseGeometry, ParsedWhere? Parsed, Geometry? Area, int AreaSrid)
    {
        public static Filter? Of(ReplicaLayerQuery query, CreateReplicaRequest request, LayerDescription described, out string? why)
        {
            why = null;
            ParsedWhere? parsed = null;

            if (query.QueryOption == "useFilter" && query.Where.Length > 0)
            {
                Dictionary<string, FieldType> types = new(StringComparer.OrdinalIgnoreCase);

                foreach (FieldDescription field in described.Fields)
                {
                    types[field.Name] = field.Type;
                }

                if (!WhereClause.TryParse(query.Where, [.. described.Fields.Select(f => f.Name)], LayerDefinition.Quote,
                        out ParsedWhere where, out why, types))
                {
                    return null;
                }

                parsed = where;
            }

            Geometry? area = query.QueryOption == "useFilter" && query.UseGeometry ? request.Filter : null;
            return new Filter(query.QueryOption, query.Where, query.UseGeometry, parsed, area, request.Srid);
        }
    }

    /// <summary>
    /// A layer's rows as the port carries them, in object id order: those its filter keeps, at <paramref name="moment"/>
    /// or now, and only those of <paramref name="ids"/> when given.
    /// </summary>
    internal static async IAsyncEnumerable<OfflineRow> RowsAsync(
        Planned p, IReadOnlyList<OfflineField> fields, DateTimeOffset? moment, IReadOnlyList<long>? ids,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        if (p.Filter.Option == "none" && ids is null)
        {
            yield break;
        }

        string identity = p.Layer.Definition.IdentityColumn;
        List<string> names = [.. p.Described.Fields.Select(f => f.Name)];
        bool table = p.Layer.IsTable;
        GeometryOrdinates keep = p.Described.StoredOrdinates;

        List<IReadOnlyList<long>?> batches = [];

        if (ids is null)
        {
            batches.Add(null);
        }
        else
        {
            batches.AddRange(ids.Chunk(IdsPerQuery));
        }

        foreach (IReadOnlyList<long>? batch in batches)
        {
            for (int offset = 0; ; offset += FeatureQuery.MaximumLimit)
            {
                FeatureQuery query = new(
                    FeatureQuery.MaximumLimit,
                    fields: names,
                    offset: offset,
                    includeGeometry: !table,
                    orderBy: [new SortKey(identity, false)],
                    spatial: p.Filter.Area is null || table ? null : new SpatialFilter(p.Filter.Area),
                    identities: batch,
                    outSrid: table ? null : p.Wkid,
                    where: p.Filter.Option == "all" ? null : p.Filter.Parsed,
                    filterSrid: p.Filter.Area is null || table ? null : p.Filter.AreaSrid)
                {
                    KeepOrdinates = keep,
                    HistoricMoment = moment,
                };

                int read = 0;

                await foreach (Feature feature in p.Source.ReadAsync(query, cancellation).ConfigureAwait(false))
                {
                    read++;
                    object?[] values = new object?[fields.Count];

                    for (int i = 0; i < fields.Count; i++)
                    {
                        int at = feature.Schema.IndexOf(fields[i].Name);
                        values[i] = at < 0 ? null : OfflineReplicaShapes.Normalise(feature[at], fields[i].EsriType);
                    }

                    yield return new OfflineRow(values, feature.Geometry);
                }

                if (read < FeatureQuery.MaximumLimit)
                {
                    break;
                }
            }
        }
    }

    /// <summary>The attachments of the rows a replica holds, each read whole, as the port carries them.</summary>
    internal static async IAsyncEnumerable<OfflineAttachment> AttachmentsAsync(
        LayerConnections connections, Planned p, OfflineLayer shape, DateTimeOffset? moment,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        if (shape.GlobalIdField is not { } globalIdField)
        {
            yield break;
        }

        int objectIdAt = OfflineReplicaShapes.IndexOf(shape, shape.ObjectIdField);
        int globalAt = OfflineReplicaShapes.IndexOf(shape, globalIdField);
        IAttachmentStore store = connections.AttachmentsFor(p.Layer);
        List<(long ObjectId, Guid GlobalId)> owners = [];

        await foreach (OfflineRow row in RowsAsync(p, shape.Fields, moment, null, cancellation).ConfigureAwait(false))
        {
            if (row.Values[objectIdAt] is { } oid && row.Values[globalAt] is Guid gid)
            {
                owners.Add((Convert.ToInt64(oid, System.Globalization.CultureInfo.InvariantCulture), gid));
            }
        }

        foreach ((long objectId, Guid parent) in owners)
        {
            foreach (AttachmentInfo info in await store.ListAsync(objectId, cancellation).ConfigureAwait(false))
            {
                // ADR-290: the GlobalID it was stored with, or the one derived from its id when it was stored without.
                if (await ReadAttachmentAsync(
                        store, info.Id, parent, OfflineReplicaShapes.AttachmentGlobalId(p.Layer.Id, info.Id, info.GlobalId), cancellation)
                    .ConfigureAwait(false) is { } read)
                {
                    yield return read;
                }
            }
        }
    }

    /// <summary>The most GlobalIDs a layer remembers from upload-only syncs; past it the oldest are forgotten (D-401).</summary>
    internal const int OwnLimit = 20000;

    /// <summary>
    /// A layer's remembered uploads with this sync's added — D-401. <paramref name="uploaded"/> holds every GlobalID the
    /// request applied, across its layers; one of another layer never matches a row of this one, so it is kept rather than
    /// sorted out. Past <see cref="OwnLimit"/> the oldest are dropped, and those rows are echoed as they were before D-401.
    /// </summary>
    internal static IReadOnlyList<OwnUpload> Remember(IReadOnlyList<OwnUpload>? remembered, IReadOnlySet<Guid> uploaded, DateTimeOffset at)
    {
        long moment = at.ToUnixTimeMilliseconds();
        List<OwnUpload> kept = [.. (remembered ?? []).Where(o => !uploaded.Contains(o.GlobalId))];
        kept.AddRange(uploaded.Select(g => new OwnUpload(g, moment)));
        return kept.Count > OwnLimit ? kept.Skip(kept.Count - OwnLimit).ToList() : kept;
    }

    /// <summary>
    /// D-401: of the GlobalIDs earlier upload-only syncs applied, those the server has not changed since — read as the
    /// layer's own difference between the moment after each upload and <paramref name="to"/>, rows and attachments both —
    /// with this request's own uploads. The rest are the server's changes now, and are sent.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> StillOwnAsync(
        LayerConnections connections, Planned p, OfflineLayer shape, IReadOnlyList<OwnUpload> remembered, DateTimeOffset to,
        IReadOnlySet<Guid> uploaded, CancellationToken cancellation)
    {
        HashSet<Guid> own = [.. uploaded];
        int globalAt = OfflineReplicaShapes.IndexOf(shape, shape.GlobalIdField!);
        IAttachmentStore attachments = connections.AttachmentsFor(p.Layer);

        foreach (IGrouping<long, OwnUpload> upload in remembered.GroupBy(o => o.At))
        {
            DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(upload.Key);
            ReplicaChanges since = await ChangesAsync(connections, p, shape, at, to, cancellation).ConfigureAwait(false);
            HashSet<Guid> touched = [.. since.Inserts.Concat(since.Updates).Select(r => OfflineReplicaShapes.GlobalIdOf(r, globalAt)).OfType<Guid>()];
            touched.UnionWith(since.Deletes.Select(d => d.GlobalId));
            bool attachmentsVouched = true;

            if (shape.HasAttachments && p.Layer.KeepsAttachments && attachments is IAttachmentSync sync)
            {
                AttachmentChanges log = await sync.ChangesAsync(at, to, cancellation).ConfigureAwait(false);
                attachmentsVouched = log.Vouched;
                touched.UnionWith(log.Changes.Select(c => OfflineReplicaShapes.AttachmentGlobalId(p.Layer.Id, c.AttachmentId, c.GlobalId)));
            }

            // A record that cannot vouch for the span keeps nothing as the replica's own: sending it again is the safe side.
            own.UnionWith(upload.Select(o => o.GlobalId).Where(g => !touched.Contains(g) && attachmentsVouched));
        }

        return own;
    }

    /// <summary>
    /// What changed in a layer between two generations — ADR-288 §5.4: the features its history names since
    /// <paramref name="from"/>, read as they were then and as they are at <paramref name="to"/>, and compared.
    /// </summary>
    private static async Task<ReplicaChanges> ChangesAsync(
        LayerConnections connections, Planned p, OfflineLayer shape, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        (Dictionary<long, OfflineRow> then, Dictionary<long, OfflineRow> now) =
            await WindowAsync(connections.HistoryFor(p.Layer), p, shape, from, to, cancellation).ConfigureAwait(false);

        return OfflineReplicaShapes.Diff(then, now, OfflineReplicaShapes.IndexOf(shape, shape.GlobalIdField!));
    }

    /// <summary>
    /// The two sides of a layer's difference between two moments — ADR-288 §5.4: the features its history names since
    /// <paramref name="from"/>, read as they were then and as they are at <paramref name="to"/>, keyed by object id. Split
    /// from <see cref="ChangesAsync"/> so <c>extractChanges</c> (ADR-311) can read a deleted feature as it was and compare
    /// an update's fields and shape, from the same reads.
    /// </summary>
    internal static async Task<(Dictionary<long, OfflineRow> Then, Dictionary<long, OfflineRow> Now)> WindowAsync(
        IFeatureHistory history, Planned p, OfflineLayer shape, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        (HashSet<long> changed, bool emptied) = await ChangedSinceAsync(history, from, cancellation).ConfigureAwait(false);

        if (changed.Count == 0 && !emptied)
        {
            return ([], []);
        }

        int objectIdAt = OfflineReplicaShapes.IndexOf(shape, shape.ObjectIdField);

        // A truncate names no feature, so every feature there was then is a candidate.
        IReadOnlyList<long>? ids = emptied ? null : [.. changed.Order()];

        async Task<Dictionary<long, OfflineRow>> AtAsync(DateTimeOffset moment)
        {
            Dictionary<long, OfflineRow> rows = [];

            await foreach (OfflineRow row in RowsAsync(p, shape.Fields, moment, ids, cancellation).ConfigureAwait(false))
            {
                if (row.Values[objectIdAt] is { } oid)
                {
                    rows[Convert.ToInt64(oid, System.Globalization.CultureInfo.InvariantCulture)] = row;
                }
            }

            return rows;
        }

        Dictionary<long, OfflineRow> then = await AtAsync(from).ConfigureAwait(false);
        Dictionary<long, OfflineRow> now = await AtAsync(to).ConfigureAwait(false);

        return (then, now);
    }

    /// <summary>The attachment changes of one layer's download, as the port carries them.</summary>
    /// <param name="Inserts">Attachments added, bytes included.</param>
    /// <param name="Updates">Attachments changed, bytes included.</param>
    /// <param name="Deletes">Attachments removed, by id and GlobalID.</param>
    internal sealed record AttachmentDownload(
        IReadOnlyList<OfflineAttachment> Inserts, IReadOnlyList<OfflineAttachment> Updates, IReadOnlyList<OfflineKey> Deletes)
    {
        /// <summary>No attachment changes.</summary>
        public static AttachmentDownload Empty { get; } = new([], [], []);

        /// <summary>
        /// True when the record could not vouch for the window and every attachment of the replica's features was sent as an
        /// update instead (D-423): the layer must be named in the delta even if there were none, so the device moves on.
        /// </summary>
        public bool FullResend { get; init; }

        /// <summary>How many changes there are.</summary>
        public int Count => Inserts.Count + Updates.Count + Deletes.Count;
    }

    /// <summary>
    /// The attachments a layer's download carries — ADR-290: what its attachment table's own record of changes says
    /// happened between <paramref name="from"/> and <paramref name="to"/>, of the features the replica holds after the
    /// download, plus every attachment of a feature the download adds.
    /// </summary>
    /// <remarks>
    /// <b>Nothing is guessed.</b> A store with no record (another provider), a record that begins after the replica's
    /// generation, or one that saw the table emptied, vouches for nothing in the window and sends none of it; the features
    /// that are new to the replica still travel with the attachments they have, which needs no record.
    /// </remarks>
    internal static async Task<AttachmentDownload> AttachmentChangesAsync(
        LayerConnections connections, Planned p, OfflineLayer shape, DateTimeOffset from, DateTimeOffset to,
        ReplicaChanges rows, IReadOnlySet<Guid> own, CancellationToken cancellation)
    {
        IAttachmentStore store = connections.AttachmentsFor(p.Layer);

        if (shape.GlobalIdField is not { } globalIdField)
        {
            return AttachmentDownload.Empty;
        }

        int objectIdAt = OfflineReplicaShapes.IndexOf(shape, shape.ObjectIdField);
        int globalAt = OfflineReplicaShapes.IndexOf(shape, globalIdField);

        // The features the download adds: the device has none of their attachments, whatever the record says.
        Dictionary<long, Guid> added = [];

        foreach (OfflineRow row in rows.Inserts)
        {
            if (row.Values[objectIdAt] is { } oid && row.Values[globalAt] is Guid gid)
            {
                added[Convert.ToInt64(oid, System.Globalization.CultureInfo.InvariantCulture)] = gid;
            }
        }

        AttachmentChanges log = store is IAttachmentSync sync
            ? await sync.ChangesAsync(from, to, cancellation).ConfigureAwait(false)
            : AttachmentChanges.NotRecorded;

        Dictionary<long, Guid> parents = [];

        if (log.Vouched && log.Changes.Count > 0)
        {
            IReadOnlyList<long> ids = [.. log.Changes.Select(c => c.FeatureId).Distinct().Order()];

            await foreach (OfflineRow row in RowsAsync(p, shape.Fields, to, ids, cancellation).ConfigureAwait(false))
            {
                if (row.Values[objectIdAt] is { } oid && row.Values[globalAt] is Guid gid)
                {
                    parents[Convert.ToInt64(oid, System.Globalization.CultureInfo.InvariantCulture)] = gid;
                }
            }
        }

        OfflineReplicaShapes.AttachmentSelection selected = OfflineReplicaShapes.SelectAttachments(
            p.Layer.Id, log.Vouched ? log.Changes : [], parents.Keys.ToHashSet(), added.Keys.ToHashSet(), own);

        List<OfflineAttachment> inserts = [];
        List<OfflineAttachment> updates = [];

        foreach ((long feature, Guid parent) in added)
        {
            foreach (AttachmentInfo info in await store.ListAsync(feature, cancellation).ConfigureAwait(false))
            {
                Guid globalId = OfflineReplicaShapes.AttachmentGlobalId(p.Layer.Id, info.Id, info.GlobalId);

                if (!own.Contains(globalId)
                    && await ReadAttachmentAsync(store, info.Id, parent, globalId, cancellation, feature).ConfigureAwait(false) is { } read)
                {
                    inserts.Add(read);
                }
            }
        }

        foreach ((AttachmentChange change, Guid globalId) in selected.Inserts)
        {
            if (await ReadAttachmentAsync(store, change.AttachmentId, parents[change.FeatureId], globalId, cancellation, change.FeatureId).ConfigureAwait(false) is { } read)
            {
                inserts.Add(read);
            }
        }

        foreach ((AttachmentChange change, Guid globalId) in selected.Updates)
        {
            if (await ReadAttachmentAsync(store, change.AttachmentId, parents[change.FeatureId], globalId, cancellation, change.FeatureId).ConfigureAwait(false) is { } read)
            {
                updates.Add(read);
            }
        }

        // <b>D-423, ADR-290 §11.4 — a window the record cannot vouch for.</b> ArcGIS Runtime moves a layer's generation only
        // when a delta names the layer, so sending nothing left a device asking from the same moment for ever. The record
        // does record from now on (it was merely not there for the window's start, or the table was emptied in it), so what
        // can be said is what exists: every attachment of the replica's features, as updates (`INFERRED`: updates and not
        // inserts, because the device may hold some of them and an insert of a GlobalID it holds is the likelier refusal —
        // not measured), and the layer's dataset row so the generation advances. What was deleted before the record cannot
        // be known and is the residue. A store that keeps no record at all (`NotRecorded`) is not resent on every sync.
        if (!log.Vouched && !log.Unrecorded && store is IAttachmentSync)
        {
            HashSet<long> done = [.. added.Keys];

            await foreach (OfflineRow row in RowsAsync(p, shape.Fields, to, null, cancellation).ConfigureAwait(false))
            {
                if (row.Values[objectIdAt] is not { } oid || row.Values[globalAt] is not Guid parent)
                {
                    continue;
                }

                long feature = Convert.ToInt64(oid, System.Globalization.CultureInfo.InvariantCulture);

                if (!done.Add(feature))
                {
                    continue;
                }

                foreach (AttachmentInfo info in await store.ListAsync(feature, cancellation).ConfigureAwait(false))
                {
                    Guid globalId = OfflineReplicaShapes.AttachmentGlobalId(p.Layer.Id, info.Id, info.GlobalId);

                    if (!own.Contains(globalId)
                        && await ReadAttachmentAsync(store, info.Id, parent, globalId, cancellation, feature).ConfigureAwait(false) is { } read)
                    {
                        updates.Add(read);
                    }
                }
            }

            return new AttachmentDownload(inserts, updates, []) { FullResend = true };
        }

        return new AttachmentDownload(
            inserts, updates, [.. selected.Deletes.Select(d => new OfflineKey(d.Change.AttachmentId, d.GlobalId))]);
    }

    /// <summary>One attachment read whole, as the port carries it; null when it has gone since it was listed.</summary>
    private static async Task<OfflineAttachment?> ReadAttachmentAsync(
        IAttachmentStore store, int id, Guid parent, Guid globalId, CancellationToken cancellation, long parentObjectId = 0)
    {
        OpenAttachment? open = await store.OpenAsync(id, cancellation).ConfigureAwait(false);

        if (open is null)
        {
            return null;
        }

        await using (open.ConfigureAwait(false))
        {
            using MemoryStream copy = new();
            await open.Content.CopyToAsync(copy, cancellation).ConfigureAwait(false);
            return new OfflineAttachment(id, parent, globalId, open.Info.Name, open.Info.ContentType, copy.ToArray(), parentObjectId);
        }
    }

    /// <summary>
    /// The features a layer's history names after a moment, and whether it was emptied since — read newest first, page
    /// by page, until the history reaches the moment.
    /// </summary>
    internal static async Task<(HashSet<long> Changed, bool Emptied)> ChangedSinceAsync(
        IFeatureHistory history, DateTimeOffset since, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(history);

        HashSet<long> changed = [];
        bool emptied = false;
        DateTimeOffset? before = null;
        int limit = HistoryPage;

        while (true)
        {
            IReadOnlyList<FeatureChange> page = await history.ChangesAsync(before, limit, cancellation).ConfigureAwait(false);
            bool reached = false;

            foreach (FeatureChange change in page)
            {
                if (change.At <= since)
                {
                    reached = true;
                    break;
                }

                if (change.Kind == "emptied")
                {
                    emptied = true;
                }
                else
                {
                    changed.Add(change.ObjectId);
                }
            }

            if (reached || page.Count < limit)
            {
                return (changed, emptied);
            }

            // <b>A page that ends inside one moment is read again from just after it</b>, because one transaction's
            // changes share a moment and `before` is strict: the next page would skip the rest of them. The set makes
            // the repeat harmless; a page that is all one moment is read again, wider, from where it began.
            DateTimeOffset last = page[^1].At;

            if (page[0].At == last)
            {
                limit *= 2;
                continue;
            }

            before = last.AddTicks(1);
        }
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>
    /// Checks what both replica operations need, and answers when one is missing: the service, a signed-in caller, sync
    /// on, and an edit offered to them.
    /// </summary>
    private static async Task<(PublishedService Service, RequestPrincipal Caller)?> AdmitAsync(
        HttpContext context, string serviceName, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;

        if (await ServiceLookup.FeatureServiceAsync(context, services.GetRequiredService<CatalogFallback>(), serviceName, cancellation)
                .ConfigureAwait(false) is not { } service
            || await SignedInAsync(context).ConfigureAwait(false) is not { } caller)
        {
            return null;
        }

        if (!SyncFlags.IsOn(service))
        {
            await RefuseAsync(context, 400,
                $"Sync is not enabled on '{service.QualifiedName}'. Its owner enables it (updateDefinition syncEnabled, or "
                + "POST /admin/services/{name}/sync); only hosted feature services can have it (ADR-288 §5.8)."
                + (SyncFlags.Refusal(service) is { } why ? " " + why : string.Empty)).ConfigureAwait(false);
            return null;
        }

        string capabilities = await Program.ServiceCapabilitiesAsync(
            context, service, services.GetRequiredService<ServiceContexts>(), cancellation).ConfigureAwait(false);

        if (!SyncDocument.OffersSync(capabilities))
        {
            await RefuseAsync(context, 403,
                "Taking this service offline and synchronising it is for those who may edit it, and you may not.").ConfigureAwait(false);
            return null;
        }

        return (service, caller);
    }

    /// <summary>
    /// The mobile geodatabase writer from DI, or null after answering 501: the port's implementation lives in another
    /// project (ADR-288 §6), and a server without it says so rather than failing.
    /// </summary>
    private static async Task<IMobileGeodatabaseWriter?> WriterAsync(HttpContext context)
    {
        if (context.RequestServices.GetService<IMobileGeodatabaseWriter>() is { } writer)
        {
            return writer;
        }

        await RefuseAsync(context, 501,
            "This server has no mobile geodatabase writer installed, so it cannot write the file an offline copy is "
            + "(ADR-288 §6). Nothing was created or changed.").ConfigureAwait(false);
        return null;
    }

    /// <summary>The caller, or null after answering 401 to an anonymous one.</summary>
    private static async Task<RequestPrincipal?> SignedInAsync(HttpContext context)
    {
        if (context.Features.Get<RequestPrincipal>() is { Principal.IsAnonymous: false } caller)
        {
            return caller;
        }

        await RefuseAsync(context, 401, "Replicas belong to somebody: sign in first.").ConfigureAwait(false);
        return null;
    }

    /// <summary>A replica of this service the caller owns or administers, or null after answering.</summary>
    private static async Task<ReplicaRecord?> OwnReplicaAsync(
        HttpContext context, IOfflineSyncStore store, PublishedService service, RequestPrincipal caller, Guid id,
        CancellationToken cancellation)
    {
        ReplicaRecord? replica = await store.FindAsync(id, cancellation).ConfigureAwait(false);

        if (Gate(replica, service.Id, caller.Principal.Id, IsAdministrator(caller), id) is { } refusal)
        {
            await RefuseAsync(context, refusal.Status, refusal.Message).ConfigureAwait(false);
            return null;
        }

        return replica;
    }

    /// <summary>Why a caller may not sync a replica: it is not this service's (404) or not theirs (403); null when they may.</summary>
    internal static (int Status, string Message)? Gate(ReplicaRecord? replica, Guid serviceId, Guid callerId, bool administrator, Guid asked)
    {
        if (replica is null || replica.ServiceId != serviceId)
        {
            return (404, $"Replica {OfflineReplicaRequests.Wire(asked)} is not registered on this service.");
        }

        return replica.OwnerId != callerId && !administrator
            ? (403, $"Replica {OfflineReplicaRequests.Wire(asked)} is not yours.")
            : null;
    }

    private static bool IsAdministrator(RequestPrincipal caller) =>
        LayerAccess.MayManage(null, caller.Principal, caller.Authorization);

    /// <summary>
    /// What a download's window was: the generation the device asked from and the one this server stored, which differ
    /// when the device did not learn the last answer's generation — the record of changes vouches only from the first.
    /// </summary>
    [LoggerMessage(EventId = 2620, Level = LogLevel.Information,
        Message = "synchronizeReplica {Replica} layer {Layer}: from {From} (stored {Stored}), {Direction}, returnAttachments {Attachments}")]
    private static partial void SyncWindow(ILogger log, Guid replica, int layer, long from, long stored, string direction, bool attachments);

    /// <summary>How many attachment changes a layer's download carried (ADR-290).</summary>
    [LoggerMessage(EventId = 2621, Level = LogLevel.Information,
        Message = "synchronizeReplica {Replica} layer {Layer}: attachments +{Inserts} ~{Updates} -{Deletes}")]
    private static partial void SyncAttachments(ILogger log, Guid replica, int layer, int inserts, int updates, int deletes);

    /// <summary>
    /// A layer's download re-sent every attachment its features have, as updates, because the change record could not vouch
    /// for the window (ADR-290 §11.4, D-423). Logged on its own, and at warning level, so that the one measurement this
    /// design is waiting for — how Field Maps takes an update of a GlobalID it holds — can be found in a log.
    /// </summary>
    [LoggerMessage(EventId = 2622, Level = LogLevel.Warning,
        Message = "synchronizeReplica {Replica} layer {Layer}: FULL RESEND of attachments — the record cannot vouch for the window, so {Updates} attachments are sent as updates (deletes from before the record cannot be known)")]
    private static partial void FullResend(ILogger log, Guid replica, int layer, int updates);

    /// <summary>Runs a job: here, answering its result, or behind a status URL.</summary>
    private static async Task RunAsync(
        HttpContext context, ReplicaJob job, bool async, Func<IServiceProvider, CancellationToken, Task> work, CancellationToken cancellation,
        bool embedded = false)
    {
        ReplicaJobs jobs = context.RequestServices.GetRequiredService<ReplicaJobs>();

        async Task GuardedAsync(IServiceProvider scoped, CancellationToken stopping)
        {
            try
            {
                await work(scoped, stopping).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException || !stopping.IsCancellationRequested)
            {
                job.Status = "Failed";
                job.Error = e is OperationCanceledException ? "The job was stopped." : $"The replica could not be written: {e.Message}";
                job.Updated = jobs.Now;

                if (job.File is { } file)
                {
                    ReplicaJobs.TryDelete(file);
                    job.File = null;
                }
            }
        }

        if (!async)
        {
            await GuardedAsync(context.RequestServices, cancellation).ConfigureAwait(false);
            int status = job.Status == "Failed" ? 500 : 200;

            // esriTransportTypeEmbedded: the JSON replica itself is the answer, as ArcGIS answers it.
            if (embedded && status == 200 && job.File is { } embeddedFile && File.Exists(embeddedFile))
            {
                context.Response.Headers.CacheControl = "private, no-store";
                await Results.File(embeddedFile, OfflineJsonReplica.MediaType).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            await Results.Json(OfflineReplicaShapes.Status(job, ResultUrl(context, job)), statusCode: status)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        CancellationToken stopping = context.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
        // The request's own services are disposed the moment its answer is sent, and the job outlives it: a job that
        // resolved anything from them failed with "Cannot access a disposed object" (measured from ArcGIS Pro's Download
        // Map, 2026-11-13). The job is given a scope of its own, which lives exactly as long as it does.
        IServiceScopeFactory scopes = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        _ = Task.Run(async () =>
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            await GuardedAsync(scope.ServiceProvider, stopping).ConfigureAwait(false);
        }, CancellationToken.None);

        await Results.Json(new { statusUrl = TileFaces.Origin(context) + FeatureServerPath(context) + $"/jobs/{job.Id:D}" })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Where a finished job's file is downloaded, or null.</summary>
    private static string? ResultUrl(HttpContext context, ReplicaJob job) =>
        job.Status == "Completed" && job.File is not null
            ? TileFaces.Origin(context) + FeatureServerPath(context) + $"/replicafiles/{job.Id:D}"
            : null;

    /// <summary>The path of the FeatureServer this request is under, without the path base.</summary>
    internal static string FeatureServerPath(HttpContext context)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        int end = path.IndexOf("/FeatureServer", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? path : path[..(end + "/FeatureServer".Length)];
    }

    /// <summary>A layer's own document, as <c>FeatureServer/{id}?f=json</c> answers this caller, or null.</summary>
    private static async Task<string?> LayerDocumentAsync(HttpContext context, ReplicaFaces faces, string serviceName, int id)
    {
        (int status, byte[] body) = await ServiceQuery.InnerRequestAsync(
            context, FeatureServerPath(context) + "/" + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            HttpMethods.Get, Json(), null, new Dictionary<string, object?> { ["layerId"] = id },
            inner => faces.LayerDocument(inner, serviceName, id)).ConfigureAwait(false);

        return status == StatusCodes.Status200OK && body.Length > 0 ? Encoding.UTF8.GetString(body) : null;
    }

    /// <summary>The WKT of each reference, from the datastore's own definitions; null after answering when one is unknown.</summary>
    private static async Task<Dictionary<int, string>?> WktsAsync(HttpContext context, IEnumerable<int> wkids, CancellationToken cancellation)
    {
        (Dictionary<int, string>? wkts, PackageRefusal? refusal) =
            await OfflinePackager.WktsAsync(context.RequestServices, wkids, cancellation).ConfigureAwait(false);

        if (refusal is not null)
        {
            await RefuseAsync(context, refusal.Status, refusal.Message).ConfigureAwait(false);
            return null;
        }

        return wkts;
    }

    private static async Task<Func<string, string?>> FieldsAsync(HttpContext context, CancellationToken cancellation)
    {
        ArcGisParameters parameters = await ArcGisParameters.ReadAsync(context, cancellation).ConfigureAwait(false);
        return name => parameters[name] is { Count: > 0 } value && !string.IsNullOrWhiteSpace(value.ToString()) ? value.ToString() : null;
    }

    private static Dictionary<string, StringValues> Json() => new(StringComparer.OrdinalIgnoreCase) { ["f"] = "json" };

    internal static Envelope? Union(IEnumerable<Envelope?> boxes)
    {
        Envelope? sofar = null;

        foreach (Envelope? box in boxes)
        {
            if (box is not { IsEmpty: false } b)
            {
                continue;
            }

            sofar = sofar is { } s
                ? new Envelope(Math.Min(s.MinX, b.MinX), Math.Min(s.MinY, b.MinY), Math.Max(s.MaxX, b.MaxX), Math.Max(s.MaxY, b.MaxY))
                : b;
        }

        return sofar;
    }

#pragma warning disable CS1998 // an empty sequence awaits nothing
    internal static async IAsyncEnumerable<T> Empty<T>()
    {
        yield break;
    }
#pragma warning restore CS1998

    private static Task BusyAsync(HttpContext context) =>
        RefuseAsync(context, 503,
            $"{ReplicaJobs.MaximumJobs} replica jobs are already held here, each kept a day after it finishes. Try again later.");

    private static object Error(int code, string message) => new { error = new { code, message, details = Array.Empty<string>() } };

    private static Task RefuseAsync(HttpContext context, int code, string message) =>
        Results.Json(Error(code, message), statusCode: code).ExecuteAsync(context);
}

/// <summary>Turns a service's sync on or off.</summary>
/// <param name="Enabled">Whether it is on.</param>
internal sealed record SyncSwitchRequest(bool Enabled);
