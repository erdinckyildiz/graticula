using System;
using System.Data.Common;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host;

/// <summary>Turns a layer's history on or off.</summary>
/// <param name="Enabled">Whether the layer keeps its history.</param>
internal sealed record HistorySwitchRequest(bool Enabled);

/// <summary>How long a layer's history keeps what was replaced or deleted.</summary>
/// <param name="Days">Days, or null to keep all of it.</param>
internal sealed record HistoryKeepRequest(int? Days);

/// <summary>Which version to put a feature back as.</summary>
/// <param name="Version">The version's id, from the feature's history.</param>
internal sealed record HistoryRestoreRequest(long Version);

/// <summary>
/// A hosted layer's history — ADR-078.
/// </summary>
/// <remarks>
/// <para>
/// <b>Who may do what.</b> Switching history on or off is the layer's owner's, under
/// <c>content:publishFeatures</c>, like its symbology and its visible range: it decides what the
/// datastore keeps about the layer and what every write to it costs. Reading the history is anybody's
/// who may read the layer, because an ArcGIS client that may query the layer may ask it for any
/// <c>historicMoment</c> — a stricter rule here would be a rule the other door does not keep.
/// Restoring is an edit and asks what any edit asks (ADR-075).
/// </para>
/// </remarks>
internal static partial class AdminEndpoints
{
    /// <summary>The most changes one page of a layer's history holds.</summary>
    private const int HistoryPage = 100;

    private static void MapHistory(WebApplication app)
    {
        app.MapGet("/admin/layers/{name}/history", HistoryAsync);
        app.MapPost("/admin/layers/{name}/history", SwitchHistoryAsync);
        app.MapPut("/admin/layers/{name}/history/keep", KeepHistoryAsync);
        app.MapGet("/admin/layers/{name}/history/{objectId:long}", FeatureHistoryAsync);
        app.MapPost("/admin/layers/{name}/history/{objectId:long}/restore", RestoreFeatureAsync);
    }

    /// <summary>Whether the layer keeps its history, and its newest changes.</summary>
    private static async Task HistoryAsync(
        HttpContext context,
        string name,
        PostgresLayerCatalog layers,
        LayerConnections connections,
        CancellationToken cancellation)
    {
        if (await ReadableLayerAsync(context, layers, name, cancellation).ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        if (HistoryRefusal(layer) is { } refusal)
        {
            await Results.Json(new { name, available = false, enabled = false, reason = refusal })
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        DateTimeOffset? before = null;

        if (context.Request.Query["before"].ToString() is { Length: > 0 } raw)
        {
            if (!DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
            {
                await Refuse(context, 400, $"'before' must be a date and time; '{raw}' is not.").ConfigureAwait(false);
                return;
            }

            before = parsed;
        }

        IFeatureHistory history = connections.HistoryFor(layer);

        try
        {
            if (!await history.IsOnAsync(cancellation).ConfigureAwait(false))
            {
                await Results.Json(new { name, available = true, enabled = false, changes = Array.Empty<object>() })
                    .ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            IReadOnlyList<FeatureChange> changes =
                await history.ChangesAsync(before, HistoryPage + 1, cancellation).ConfigureAwait(false);
            HistoryKept? kept = await history.KeptAsync(cancellation).ConfigureAwait(false);

            bool more = changes.Count > HistoryPage;
            List<FeatureChange> page = changes.Take(HistoryPage).ToList();

            await Results.Json(new
            {
                name,
                available = true,
                enabled = true,

                // ADR-078 condition 3: how much of it is kept, and so the earliest moment it answers for.
                keepDays = kept?.KeepDays,
                since = kept?.Since,
                changes = page.Select(c => new
                {
                    version = c.HistoryId,
                    objectId = c.ObjectId,
                    at = c.At,
                    kind = c.Kind,
                    editor = c.Editor,
                    direct = c.Direct,
                }),
                next = more ? page[^1].At.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : null,
            }).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (DbException e)
        {
            await Refuse(context, 502, $"The layer's history could not be read: {e.Message}").ConfigureAwait(false);
        }
    }

    /// <summary>Turns history on or off.</summary>
    private static async Task SwitchHistoryAsync(
        HttpContext context,
        string name,
        HistorySwitchRequest request,
        PostgresLayerCatalog layers,
        LayerConnections connections,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false))
        {
            return;
        }

        string what = request.Enabled ? "turn on the history of" : "turn off the history of";

        if (await ManagedLayerAsync(context, layers, name, what, cancellation).ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        if (HistoryRefusal(layer) is { } refusal)
        {
            await Refuse(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        if (!request.Enabled && layer.ServiceBranchVersioned)
        {
            await Refuse(context, 409, "The service keeps versions, which compare with this history. Turn versions off first.")
                .ConfigureAwait(false);
            return;
        }

        IFeatureHistory history = connections.HistoryFor(layer);
        long features = 0;

        try
        {
            if (request.Enabled)
            {
                features = await history.EnableAsync(cancellation).ConfigureAwait(false);
            }
            else
            {
                await history.DisableAsync(cancellation).ConfigureAwait(false);
            }
        }
        catch (InvalidOperationException e)
        {
            // ADR-207: what the administrator has to change first — the database user, the key — said as it is.
            await Refuse(context, 409, e.Message).ConfigureAwait(false);
            return;
        }
        catch (DbException e)
        {
            await AuditAsync(
                context, audit, "layer.history", name, Detail(new { enabled = request.Enabled, error = e.Message }),
                succeeded: false, cancellation).ConfigureAwait(false);

            // ADR-207: a registered database that will not let this role make the history is the administrator's to
            // grant — a 409 naming the right, not the datastore's 502.
            string? lacking = e is PostgresException failed
                ? PostGisFeatureHistory.Refusal(failed, layer.Definition)
                : SqlEngines.For(layer.ConnectionString)?.HistoryRefusal(e, layer.Definition);

            if (lacking is not null)
            {
                await Refuse(context, 409, lacking).ConfigureAwait(false);
                return;
            }

            await Refuse(context, 502, $"The database refused: {e.Message}").ConfigureAwait(false);
            return;
        }

        // ADR-288 §11.1 (INFERRED): sync is read from the history, so a sync-enabled service whose layer stops keeping it
        // stops being sync-enabled, and its replicas — which could never synchronise again — are unregistered with it.
        int unregistered = 0;
        bool syncStopped = false;

        if (!request.Enabled && layer.ServiceSyncEnabled)
        {
            IReadOnlyList<MapAreaPackage> packages = await MapAreaPackaging
                .PackagesOfServiceAsync(context.RequestServices, layer.ServiceId, cancellation).ConfigureAwait(false);
            unregistered = await context.RequestServices.GetRequiredService<IOfflineSyncStore>()
                .SetEnabledAsync(layer.ServiceId, false, cancellation).ConfigureAwait(false);
            await MapAreaPackaging.PutAwayForSyncOffAsync(context.RequestServices, packages, layer.ServiceId, cancellation)
                .ConfigureAwait(false);
            syncStopped = true;
        }

        // The layer document's isDataArchived and the query's historicMoment both read the description.
        contexts.Forget(layer);

        await AuditAsync(
            context, audit, "layer.history", name, Detail(new { enabled = request.Enabled, features }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            enabled = request.Enabled,
            features,
            note = request.Enabled
                ? $"History is on. It begins now, with the {features:N0} features the layer holds; every change from here is kept, "
                    + "including changes made directly in the database."
                : "History is off, and the history it had is gone."
                    + (syncStopped
                        ? $" Offline sync, which is read from it, is off for the service too, and its {unregistered} replicas are unregistered (ADR-288)."
                        : string.Empty),
            syncStopped,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps a layer's history for so many days, or all of it — ADR-078 condition 3, owner decision 2026-10-07.
    /// </summary>
    /// <remarks>
    /// <b>The owner's, like switching history on</b>, because it decides what the datastore keeps about the layer.
    /// Nothing is deleted by this request: the hourly <see cref="HistoryRetention"/> sweep does that, so a period
    /// set too short by mistake can be widened again before anything is gone.
    /// </remarks>
    private static async Task KeepHistoryAsync(
        HttpContext context,
        string name,
        HistoryKeepRequest request,
        PostgresLayerCatalog layers,
        LayerConnections connections,
        ServiceContexts contexts,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false))
        {
            return;
        }

        if (request.Days is { } asked and (< 1 or > PostGisFeatureHistory.LongestKeep))
        {
            await Refuse(context, 400,
                $"A history is kept for 1 to {PostGisFeatureHistory.LongestKeep:N0} days, or without a limit (null); "
                + $"{asked} is neither.").ConfigureAwait(false);
            return;
        }

        if (await ManagedLayerAsync(context, layers, name, "set how long the history of", cancellation)
                .ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        if (HistoryRefusal(layer) is { } refusal)
        {
            await Refuse(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        try
        {
            if (!await connections.HistoryFor(layer).SetKeepAsync(request.Days, cancellation).ConfigureAwait(false))
            {
                await Refuse(context, 409, $"Layer '{name}' does not keep its history; turn it on first.").ConfigureAwait(false);
                return;
            }
        }
        catch (DbException e)
        {
            await Refuse(context, 502, $"The datastore refused: {e.Message}").ConfigureAwait(false);
            return;
        }

        // archivingInfo's start moves with the period, and the query's refusal reads it from the description.
        contexts.Forget(layer);

        await AuditAsync(
            context, audit, "layer.history.keep", name, Detail(new { days = request.Days }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            keepDays = request.Days,
            note = request.Days is { } days
                ? $"Versions replaced or deleted more than {days:N0} days ago are deleted within the hour, and then every "
                    + "hour. Every feature's current version is kept, however old. ArcGIS clients can ask for a moment "
                    + $"up to {days:N0} days back."
                : "All of the history is kept.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>One feature's versions, oldest first.</summary>
    private static async Task FeatureHistoryAsync(
        HttpContext context,
        string name,
        long objectId,
        PostgresLayerCatalog layers,
        LayerConnections connections,
        CancellationToken cancellation)
    {
        if (await ReadableLayerAsync(context, layers, name, cancellation).ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        if (HistoryRefusal(layer) is { } refusal)
        {
            await Refuse(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        IFeatureHistory history = connections.HistoryFor(layer);

        if (!await history.IsOnAsync(cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 409, $"Layer '{name}' does not keep its history.").ConfigureAwait(false);
            return;
        }

        IReadOnlyList<FeatureVersion> versions = await history.VersionsAsync(objectId, cancellation).ConfigureAwait(false);

        if (versions.Count == 0)
        {
            await Refuse(context, 404, $"Feature {objectId} of '{name}' has no history.").ConfigureAwait(false);
            return;
        }

        string identity = layer.Definition.IntegerIdentityColumn ?? layer.Definition.IdentityColumn;

        await Results.Json(new
        {
            name,
            objectId,
            current = versions[^1].To is null,
            versions = versions.Select(v => new
            {
                version = v.HistoryId,
                from = v.From,
                to = v.To,
                opened = v.OpenedBy,
                closed = v.ClosedBy,
                editor = v.Editor,
                direct = v.Direct,
                endedBy = v.EndedBy,
                endedDirect = v.EndedDirect,
                restoredFrom = v.RestoredFrom,
                attributes = Without(v.Attributes, identity),
                geometry = v.GeoJson is null ? (JsonElement?)null : JsonDocument.Parse(v.GeoJson).RootElement.Clone(),
            }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Puts a feature back as one of its versions was.</summary>
    private static async Task RestoreFeatureAsync(
        HttpContext context,
        string name,
        long objectId,
        HistoryRestoreRequest request,
        PostgresLayerCatalog layers,
        LayerConnections connections,
        ServiceContexts contexts,
        ITileCache tiles,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (await ReadableLayerAsync(context, layers, name, cancellation).ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        if (HistoryRefusal(layer) is { } refusal)
        {
            await Refuse(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        // An edit, and asked as one: the owner, an administrator, or a group shared for editing (ADR-075).
        if (!await Authorize.RequireEditAsync(context, Privilege.FeaturesEdit, layer).ConfigureAwait(false))
        {
            return;
        }

        (IFeatureSource source, LayerDescription description) =
            await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        if (!description.Archived)
        {
            await Refuse(context, 409, $"Layer '{name}' does not keep its history.").ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        RestoreOutcome outcome;

        try
        {
            outcome = await connections.HistoryFor(layer)
                .RestoreAsync(objectId, request.Version, current.QualifiedName, description.Tracking, cancellation)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            string said = e is PostgresException postgres ? postgres.MessageText : e.Message;

            await AuditAsync(
                context, audit, "layer.history.restore", name,
                Detail(new { objectId, version = request.Version, error = said }),
                succeeded: false, cancellation).ConfigureAwait(false);
            await Refuse(context, 409, $"The version could not be written back: {said}").ConfigureAwait(false);
            return;
        }

        if (outcome.Result == RestoreResult.NoSuchVersion)
        {
            await Refuse(context, 404, $"Feature {objectId} of '{name}' has no version {request.Version}.").ConfigureAwait(false);
            return;
        }

        // A restore changes what the layer draws, like any edit does (ADR-069), and when its rows last changed (migration 127).
        tiles.Purge(layer.Id);

        if (connections.DataChanged is { } changed)
        {
            await changed([layer.Id, .. layer.ViewLayers], cancellation).ConfigureAwait(false);
        }

        // <b>Restored as it was, and told where today's rules disagree — ADR-078 condition 5, owner decision
        // 2026-10-07.</b> A version from before a list was narrowed comes back with its old value; the edit that
        // would have been refused is not refused here, because the history is the record, but it is not silent.
        IReadOnlyList<string> outside = [];

        await foreach (Feature restored in source.ReadAsync(
            new FeatureQuery(
                1, fields: [.. description.Fields.Select(f => f.Name)], includeGeometry: false, identities: [objectId]),
            cancellation).ConfigureAwait(false))
        {
            outside = Graticula.Catalog.DomainRules.Outside(
                description.Fields,
                description.Subtypes,
                column => restored.Schema.IndexOf(column) is var at and >= 0 ? restored[at] : null);
        }

        await AuditAsync(
            context, audit, "layer.history.restore", name,
            Detail(new { objectId, version = request.Version, result = outcome.Result.ToString() }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            objectId,
            restored = request.Version,
            result = outcome.Result == RestoreResult.Recreated ? "recreated" : "updated",

            // What today's domains would refuse in the values just written back — empty when nothing.
            outsideDomains = outside,
            note = (outcome.AttachmentsNotRestored
                ? "The feature is back under its old object id. Attachments are not kept in history, so any it had are not."
                : "The feature is back as that version was. The restore is itself a new version in the history.")
                + (outside.Count == 0
                    ? string.Empty
                    : $" {outside.Count} of its values would be refused as a new edit today, because a domain has "
                      + "changed since that version was written; they were restored as they were: "
                      + string.Join(" ", outside)),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Why a layer can have no history, or null when it can.</summary>
    /// <remarks>
    /// <b>In a database, with an integer object id</b> — ADR-078 §5.1 and, since 2026-10-20, ADR-207: a registered
    /// PostGIS layer keeps one as a hosted layer does, beside its table. The refusal says which, because "not
    /// available" with no reason is a switch that looks broken.
    /// </remarks>
    private static string? HistoryRefusal(PublishedLayer layer)
    {
        if (GeoParquetLocator.Is(layer.ConnectionString))
        {
            return "History is kept by a trigger and a table beside the layer's, and this layer is a file read in place, "
                + "which has neither (ADR-066).";
        }

        if (layer.Definition.Geodatabase is not null)
        {
            return "A history is a trigger and a table beside the layer's, and this layer's table is a geodatabase's: "
                + GeodatabaseSources.ReadOnly + ".";
        }

        if (layer.Definition.IntegerIdentityColumn is null)
        {
            return "This layer has no integer object id, so a version could not name the feature it belongs to.";
        }

        return null;
    }

    /// <summary>A version's attributes without the object id, which the response carries once.</summary>
    private static Dictionary<string, JsonElement> Without(JsonElement attributes, string identity)
    {
        Dictionary<string, JsonElement> values = new(StringComparer.Ordinal);

        if (attributes.ValueKind != JsonValueKind.Object)
        {
            return values;
        }

        foreach (JsonProperty property in attributes.EnumerateObject())
        {
            if (!string.Equals(property.Name, identity, StringComparison.Ordinal))
            {
                values[property.Name] = property.Value.Clone();
            }
        }

        return values;
    }
}
