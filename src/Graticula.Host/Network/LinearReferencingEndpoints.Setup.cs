using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Linear;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Graticula.Host.Network.ServiceParts;

namespace Graticula.Host.Network;

/// <summary>A network a set-up asks for.</summary>
/// <param name="Id">Its number, when it is there already.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Unit">What its measures count.</param>
/// <param name="Precision">How many decimals of a measure are shown.</param>
/// <param name="Gap">What a gap adds to the measures.</param>
/// <param name="GapOffset">How much, for the two rules that add a number.</param>
/// <param name="SupportsLines">Whether its routes lie one after another on lines.</param>
/// <param name="DerivedFrom">The name of the line network whose lines its routes are.</param>
/// <param name="RouteIdFields">The fields a route id is put together from.</param>
/// <param name="RouteIdSeparator">What stands between them.</param>
/// <param name="MakesRouteIds">Whether the server makes the ids.</param>
/// <param name="RemeasuresOnCartoRealign">Whether a line drawn better changes the measures.</param>
/// <param name="Dominance">Which of several routes in one place is the first; an event layer of a rule is named.</param>
internal sealed record LrsNetworkRequest(
    int? Id, string? Name, string? Unit, int? Precision, GapRule? Gap, double? GapOffset, bool SupportsLines, string? DerivedFrom, IReadOnlyList<RouteIdField>? RouteIdFields,
    string? RouteIdSeparator, bool? MakesRouteIds, bool RemeasuresOnCartoRealign, IReadOnlyList<LrsDominanceRequest>? Dominance);

/// <summary>A dominance rule a set-up asks for.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Fields">The fields compared.</param>
/// <param name="Event">The event layer they are read from, by its name; null for the route's own.</param>
/// <param name="Greater">Whether the greater value wins.</param>
/// <param name="Numeric">Whether they are compared as numbers.</param>
/// <param name="Exceptions">Values that win over any other.</param>
internal sealed record LrsDominanceRequest(string? Name, IReadOnlyList<string>? Fields, string? Event, bool Greater, bool Numeric, IReadOnlyList<string>? Exceptions);

/// <summary>An event layer a set-up asks for.</summary>
/// <param name="LayerId">The layer, when it is there already.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Network">The name of its network.</param>
/// <param name="IsLine">Whether an event is a stretch.</param>
/// <param name="Spans">Whether an event may run over several routes of a line.</param>
/// <param name="StoresRouteName">Whether an event holds its route's name.</param>
/// <param name="ReferentUnit">What an offset from a referent counts; null when the events hold none.</param>
/// <param name="HasStation">Whether an event holds its station.</param>
/// <param name="HasDerived">Whether an event holds its place on the derived network.</param>
/// <param name="Rules">What becomes of an event after each activity, where that is not the usual thing.</param>
internal sealed record LrsEventRequest(
    int? LayerId, string? Name, string? Network, bool IsLine, bool Spans, bool StoresRouteName, string? ReferentUnit, bool HasStation, bool HasDerived,
    IReadOnlyDictionary<string, string>? Rules);

/// <summary>An intersection layer a set-up asks for.</summary>
/// <param name="LayerId">The layer, when it is there already.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Network">The name of its network.</param>
/// <param name="RouteField">The route field its names come from.</param>
/// <param name="HeightTolerance">How far apart in height two things may be and still meet.</param>
/// <param name="With">What the routes are crossed with.</param>
internal sealed record LrsIntersectionRequest(
    int? LayerId, string? Name, string? Network, string? RouteField, double? HeightTolerance, IReadOnlyList<LrsCrossedRequest>? With);

/// <summary>A layer the routes are crossed with.</summary>
/// <param name="LayerId">The layer; null where <paramref name="Network"/> says which.</param>
/// <param name="Network">A network of the system, by its name.</param>
/// <param name="NameField">The field its features are named by.</param>
/// <param name="Separator">What stands between the two names.</param>
internal sealed record LrsCrossedRequest(int? LayerId, string? Network, string? NameField, string? Separator);

/// <summary>What a set-up of a linear referencing system sends.</summary>
/// <param name="Name">What the system is called.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Wkid">The coordinate system, for a service that has no layer to take it from.</param>
/// <param name="HasZ">Whether new layers keep heights.</param>
/// <param name="PreventsConflicts">Whether routes must be locked before they are edited in a versioned service.</param>
/// <param name="Networks">Every network it is to have.</param>
/// <param name="Events">Every event layer.</param>
/// <param name="Intersections">Every intersection layer.</param>
internal sealed record LrsSetupRequest(
    string? Name, string? Description, int? Wkid, bool HasZ, bool PreventsConflicts, IReadOnlyList<LrsNetworkRequest>? Networks, IReadOnlyList<LrsEventRequest>? Events,
    IReadOnlyList<LrsIntersectionRequest>? Intersections);

/// <content>What the owner of a service does: setting the system up, changing it and taking it away.</content>
internal static partial class LinearReferencingEndpoints
{
    private const int MostNetworks = 20;
    private const int MostEventLayers = 200;

    private static readonly PartDomain Activities = new("LRS_ActivityType",
    [
        (1, "Create Route"), (2, "Calibrate Route"), (4, "Retire Route"), (5, "Extend Route"), (6, "Reassign Route"), (7, "Realign Route"), (9, "Realign Overlapping Route"),
        (10, "Reverse Route"), (11, "Rename Route"), (12, "Cartographic Realign Route"), (13, "Delete Route"),
    ]);

    private static readonly PartColumn RouteIdColumn = new("RouteId", "String", "Route ID", 255);
    private static readonly PartColumn RouteNameColumn = new("RouteName", "String", "Route Name", 255);
    private static readonly PartColumn NetworkIdColumn = new("NetworkId", "Integer", "Network ID");
    private static readonly PartColumn[] Times = [new("FromDate", "Date", "From Date"), new("ToDate", "Date", "To Date")];

    /// <summary>Maps the owner's set-up: <c>/admin/services/{name}/lrs</c>.</summary>
    /// <param name="app">The application.</param>
    public static void MapAdmin(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/admin/services/{name}/lrs", ReadSetupAsync);
        app.MapPost("/admin/services/{name}/lrs", SetUpAsync);
        app.MapDelete("/admin/services/{name}/lrs", TakeDownAsync);
    }

    /// <summary>Whether a service has a linear referencing system, said by the set-ups that cannot share a service with one.</summary>
    /// <param name="context">The request.</param>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Whether it has.</returns>
    internal static async Task<bool> HasAsync(HttpContext context, Guid serviceId, CancellationToken cancellation) =>
        await Service<LinearReferencing>(context).FindAsync(serviceId, cancellation).ConfigureAwait(false) is not null;

    /// <summary>A service's document that names the extension, or the document unchanged.</summary>
    /// <param name="context">The request.</param>
    /// <param name="document">The document.</param>
    /// <param name="service">The service.</param>
    /// <returns>The document to write.</returns>
    internal static async Task<object> ApplyToServiceAsync(HttpContext context, object document, PublishedService service)
    {
        if (!await HasAsync(context, service.Id, context.RequestAborted).ConfigureAwait(false) || UtilityNetworkFace.Node(context, document) is not { } written)
        {
            return document;
        }

        string there = written["supportedExtensions"]?.GetValue<string>() ?? string.Empty;
        written["supportedExtensions"] = there.Length == 0 ? Face : there + "," + Face;
        return written;
    }

    /// <summary>Why a service cannot have a system at all, or null.</summary>
    private static async Task<string?> RefusalAsync(HttpContext context, PublishedService service, CancellationToken cancellation) =>
        service.ViewOf is not null ? "A view has no linear referencing system of its own. Set it up on the service the view shows."
        : !string.Equals(service.Folder, FeatureServerMetadataWriter.HostedFolder, StringComparison.OrdinalIgnoreCase) || service.LayersAndTables.Any(l => !l.Definition.IsHosted)
            ? "A linear referencing system is kept in a hosted feature service. This one shows registered data."
        : await Service<UtilityNetworks>(context).FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null
            ? "This service has a network. A linear referencing system is set up in a service of its own."
        : await Service<ParcelFabrics>(context).FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null
            ? "This service has a parcel fabric. A linear referencing system is set up in a service of its own."
        : service.BranchVersionedAt is not null
            ? "The system's own layers are added to the service, which its versions do not allow. Turn versions off, set up the system, and turn them on again."
        : null;

    private static int? SridOf(PublishedService service, LrsDefinition? it)
    {
        if (it is not null && service.LayerOrTable(it.CenterlineLayerId) is { } lines)
        {
            return lines.Definition.Srid;
        }

        int[] all = [.. service.LayersAndTables.Where(l => !l.IsTable).Select(l => l.Definition.Srid).Distinct()];
        return all.Length == 1 ? all[0] : null;
    }

    private static async Task ReadSetupAsync(
        HttpContext context, string name, string? folder, PostgresLayerCatalog layers, LinearReferencing systems, ServiceContexts contexts, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "see the linear referencing system of", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        (LrsDefinition Definition, DateTimeOffset ChangedAt)? found = await systems.FindAsync(service.Id, cancellation).ConfigureAwait(false);
        LrsDefinition? it = found?.Definition;
        int? srid = SridOf(service, it);
        JsonArray crossed = [];

        foreach (PublishedLayer layer in service.LayersAndTables.Where(l => !l.IsTable && it?.Layers.Contains(l.LayerIndex) != true))
        {
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            crossed.Add((JsonNode)new JsonObject
            {
                ["id"] = layer.LayerIndex, ["name"] = layer.DisplayName, ["hasGlobalIds"] = GlobalIds.FieldOf(described.Fields) is not null,
                ["fields"] = new JsonArray([.. described.Fields.Where(f => f.Type == FieldType.Text).Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["alias"] = f.Label })]),
            });
        }

        // One that was taken down is offered as it was, less what its service no longer has: the layers are found again by their names.
        LrsDefinition? earlier = it is null && await systems.Store.RemovedAsync(service.Id, cancellation).ConfigureAwait(false) is { } removed
            ? StillThere(service, LrsDefinition.Read(removed.Definition)) : null;
        JsonObject answer = new()
        {
            ["earlier"] = earlier is null ? null : JsonNode.Parse(earlier.Write()),
            ["name"] = service.Name, ["folder"] = service.Folder, ["refusal"] = await RefusalAsync(context, service, cancellation).ConfigureAwait(false),
            ["definition"] = it is null ? null : JsonNode.Parse(it.Write()), ["changedAt"] = found?.ChangedAt.ToUnixTimeMilliseconds(), ["srid"] = srid,
            ["otherLayers"] = crossed, ["versioned"] = service.BranchVersionedAt is not null,
        };

        if (srid is { } known)
        {
            SpatialUnit unit = await UnitOfAsync(context, known, cancellation).ConfigureAwait(false);
            answer["unit"] = new JsonObject { ["name"] = unit.Name, ["metres"] = unit.Metres, ["tolerance"] = unit.Millimetre };
        }

        if ((it ?? earlier) is { } counted)
        {
            JsonObject counts = [];

            foreach (int layer in counted.Layers.Distinct().Where(l => service.LayerOrTable(l) is not null))
            {
                counts[layer.ToString(CultureInfo.InvariantCulture)] = await CountAsync(contexts, service, layer, null, cancellation).ConfigureAwait(false);
            }

            answer["counts"] = counts;
        }

        if (it is not null)
        {
            answer["unprocessedEdits"] = service.LayerOrTable(it.EditLogTableId) is null ? 0
                : await CountAsync(contexts, service, it.EditLogTableId, Behind, cancellation).ConfigureAwait(false);
        }

        await Results.Json(answer).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>What is left of an earlier system: the networks, events and intersections whose layers are still there under their names.</summary>
    private static LrsDefinition? StillThere(PublishedService service, LrsDefinition was)
    {
        bool There(int layer, string name) => LayerNamed(service, PlainName(name)) is { IsTable: false } found && found.LayerIndex == layer;
        LrsNetwork[] networks = [.. was.Networks.Where(n => There(n.LayerId, n.Name))];
        networks = [.. networks.Where(n => n.DerivedFrom is null || networks.Any(b => b.Id == n.DerivedFrom))];
        bool Of(int network) => networks.Any(n => n.Id == network);
        LrsEvent[] events = [.. was.Events.Where(e => Of(e.NetworkId) && There(e.LayerId, e.Name))];
        return networks.Length == 0 ? null : was with
        {
            Networks = [.. networks.Select(n => n with { Dominance = [.. n.Dominance.Where(d => d.EventLayerId is null || events.Any(e => e.LayerId == d.EventLayerId))] })],
            Events = events,
            Intersections = [.. was.Intersections.Where(i => Of(i.NetworkId) && There(i.LayerId, i.Name))],
        };
    }

    private static async Task<long> CountAsync(ServiceContexts contexts, PublishedService service, int layer, string? where, CancellationToken cancellation)
    {
        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(service.LayerOrTable(layer)!, cancellation).ConfigureAwait(false);
        return await source.CountAsync(where is null ? new FeatureQuery(1) : new FeatureQuery(1, where: UtilityNetworks.Where(described, where)), cancellation).ConfigureAwait(false);
    }

    private static async Task TakeDownAsync(
        HttpContext context, string name, string? folder, PostgresLayerCatalog layers, LinearReferencing systems, IAuditLog audit, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "remove the linear referencing system of", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        bool there = await systems.FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null;
        await systems.DeleteAsync(service.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.lrs.delete", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, there }), succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new { name = service.Name, removed = there }).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ making one

    private static async Task SetUpAsync(
        HttpContext context, string name, string? folder, LrsSetupRequest request, PostgresLayerCatalog layers, LinearReferencing systems, ServiceContexts contexts,
        IAuditLog audit, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "set up a linear referencing system in", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        LrsDefinition? before = (await systems.FindAsync(service.Id, cancellation).ConfigureAwait(false))?.Definition;
        int? srid = SridOf(service, before) ?? (request.Wkid is { } asked ? ArcGisGeometryReader.Canonical(asked) : null);
        LrsDefinition wanted;

        try
        {
            wanted = await NumberedAsync(context, service, before, Wanted(service, before, request), cancellation).ConfigureAwait(false);
            await StillUsedAsync(service, before, wanted, contexts, cancellation).ConfigureAwait(false);

            if (srid is null)
            {
                throw new LrsException("Say which coordinate system the routes are in: 'wkid', a projected one.");
            }
        }
        catch (LrsException wrong)
        {
            await RefuseAsync(context, 400, wrong.Message).ConfigureAwait(false);
            return;
        }

        if (await SpatialUnits.DefinitionOfAsync(context.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(Program.DatastorePool), srid.Value, cancellation).ConfigureAwait(false) is null)
        {
            await RefuseAsync(context, 400, $"The server does not know the coordinate system {srid}. Check the number.").ConfigureAwait(false);
            return;
        }

        SpatialUnit unit = await UnitOfAsync(context, srid.Value, cancellation).ConfigureAwait(false);

        if (unit.Name == "degrees")
        {
            await RefuseAsync(context, 400,
                $"Routes are measured along lines in a plane, and {srid} is in degrees. Use a projected coordinate system for the area, such as a national grid, a state plane or a UTM zone.")
                .ConfigureAwait(false);
            return;
        }

        GeometryOrdinates height = before is null ? request.HasZ ? GeometryOrdinates.Z : GeometryOrdinates.None
            : (await contexts.GetAsync(service.LayerOrTable(before.CenterlineLayerId) ?? service.LayersAndTables[0], cancellation).ConfigureAwait(false)).Item2.StoredOrdinates & GeometryOrdinates.Z;
        ServicePart[] parts = [.. PartsOf(service, before, wanted, height)];
        bool makes = parts.Any(p => p.LayerId is null);

        if ((before is null || makes ? await RefusalAsync(context, service, cancellation).ConfigureAwait(false) : null) is { } refusal)
        {
            await RefuseAsync(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        if (await UnlikeAsync(service, parts, contexts, cancellation).ConfigureAwait(false) is { } unlike)
        {
            await RefuseAsync(context, 409, unlike).ConfigureAwait(false);
            return;
        }

        (PublishedService now, int[] ids, (int Status, string Message)? stopped) = await MakeAsync(context, service, parts, srid.Value, Drawn, "The system's layers were not made", layers, contexts, cancellation)
            .ConfigureAwait(false);

        if (stopped is { } why)
        {
            await RefuseAsync(context, why.Status, why.Message).ConfigureAwait(false);
            return;
        }

        int Of(string key) => ids[Array.FindIndex(parts, p => p.Key == key)];
        Dictionary<int, int> made = [];

        for (int i = 0; i < wanted.Networks.Count; i++)
        {
            made[wanted.Networks[i].LayerId] = Of($"network{i}");
        }

        for (int i = 0; i < wanted.Events.Count; i++)
        {
            made[wanted.Events[i].LayerId] = Of($"event{i}");
        }

        for (int i = 0; i < wanted.Intersections.Count; i++)
        {
            made[wanted.Intersections[i].LayerId] = Of($"intersection{i}");
        }

        LrsDefinition done = wanted with
        {
            Tolerance = unit.Millimetre, MetresPerUnit = unit.Metres, CenterlineLayerId = Of("centerlines"), SequenceTableId = Of("sequence"), CalibrationLayerId = Of("calibration"),
            RedlineLayerId = Of("redline"), EditLogTableId = Of("log"),
            Networks = [.. wanted.Networks.Select(n => n with { LayerId = made[n.LayerId], Dominance = [.. n.Dominance.Select(d => d with { EventLayerId = d.EventLayerId is { } e ? made[e] : null })] })],
            Events = [.. wanted.Events.Select(e => e with { LayerId = made[e.LayerId] })],
            Intersections = [.. wanted.Intersections.Select(i => i with { LayerId = made[i.LayerId], With = [.. i.With.Select(w => w with { LayerId = made.GetValueOrDefault(w.LayerId, w.LayerId) })] })],
        };

        if (await FinishAsync(context, now, before, done, contexts, cancellation).ConfigureAwait(false) is { } unfinished)
        {
            await RefuseAsync(context, unfinished.Status, unfinished.Message).ConfigureAwait(false);
            return;
        }

        await systems.SaveAsync(service.Id, done, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.lrs", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, networks = done.Networks.Select(n => n.Name), events = done.Events.Select(e => e.Name), changed = before is not null }),
            succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new JsonObject { ["name"] = now.Name, ["folder"] = now.Folder, ["definition"] = JsonNode.Parse(done.Write()) }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The names people see where they changed, and who edited a route when, which intersections are made again by.</summary>
    private static async Task<(int Status, string Message)?> FinishAsync(
        HttpContext context, PublishedService now, LrsDefinition? before, LrsDefinition done, ServiceContexts contexts, CancellationToken cancellation)
    {
        IAdminCatalog catalog = Service<IAdminCatalog>(context);

        foreach ((int layer, string name) in done.Networks.Select(n => (n.LayerId, n.Name)).Concat(done.Events.Select(e => (e.LayerId, e.Name)))
            .Concat(done.Intersections.Select(i => (i.LayerId, i.Name))))
        {
            string? was = before?.NetworkOf(layer)?.Name ?? before?.EventsOf(layer)?.Name ?? before?.Intersections.FirstOrDefault(i => i.LayerId == layer)?.Name;

            if (was is not null && was != name)
            {
                await catalog.SetLayerTitleAsync(now.LayerOrTable(layer)!.Id, name, cancellation).ConfigureAwait(false);
            }
        }

        foreach (LrsNetwork network in done.Networks)
        {
            PublishedLayer layer = now.LayerOrTable(network.LayerId)!;

            if ((await contexts.GetAsync(layer, cancellation).ConfigureAwait(false)).Item2.Tracking.Any)
            {
                continue;
            }

            HostedDataEndpoints.TrackingOutcome tracked = await HostedDataEndpoints.TrackEditsOfAsync(
                layer, Service<PostGisImporter>(context), contexts, Service<ITileCache>(context), catalog, Service<LayerConnections>(context), cancellation).ConfigureAwait(false);

            if (tracked.Code != 0)
            {
                return (tracked.Code, tracked.Message ?? $"'{layer.DisplayName}' does not record who edits it.");
            }
        }

        return null;
    }

    /// <summary>What a request asks for, with what is not made yet under numbers below nought.</summary>
    private static LrsDefinition Wanted(PublishedService service, LrsDefinition? before, LrsSetupRequest request)
    {
        string Named(string? name, string what)
        {
            string said = name?.Trim() ?? string.Empty;
            return said.Length is 0 or > 60 ? throw new LrsException($"Every {what} has a name of 1 to 60 characters.")
                : PlainName(said).Length == 0 ? throw new LrsException($"'{said}' has no letter or digit that a table's name can have. Put one in it.") : said;
        }

        LrsNetworkRequest[] networks = [.. request.Networks ?? []];
        LrsEventRequest[] events = [.. request.Events ?? []];
        LrsIntersectionRequest[] meetings = [.. request.Intersections ?? []];

        if (request.Name is { Length: > 64 } || request.Description is { Length: > 2000 })
        {
            throw new LrsException("The name of the system has up to 64 characters, and its description up to 2,000.");
        }

        if (networks.Length is 0 or > MostNetworks || events.Length > MostEventLayers || meetings.Length > MostEventLayers)
        {
            throw new LrsException($"A linear referencing system has 1 to {MostNetworks} networks, and up to {MostEventLayers} event layers and as many of intersections.");
        }

        string[] all = [.. networks.Select(n => Named(n.Name, "network")), .. events.Select(e => Named(e.Name, "event layer")), .. meetings.Select(m => Named(m.Name, "intersection layer"))];

        // The tables are named after them, so two names that differ in an accent only are one there.
        if (all.GroupBy(PlainName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new LrsException($"Two layers are called '{twice.First()}'{(twice.First() == twice.Last() ? string.Empty : $" and '{twice.Last()}', which is one name in the database")}. Give each a name of its own.");
        }

        if (all.FirstOrDefault(n => OwnNames.Contains(PlainName(n), StringComparer.OrdinalIgnoreCase)) is { } taken)
        {
            throw new LrsException($"'{taken}' is what the system calls a layer of its own. Choose another name.");
        }

        int next = -1;
        int fresh = Math.Max(before?.Networks.Select(n => n.Id).DefaultIfEmpty(0).Max() ?? 0, 0);
        List<LrsNetwork> made = [];

        foreach (LrsNetworkRequest n in networks)
        {
            LrsNetwork? was = n.Id is { } id ? before?.Network(id) ?? throw new LrsException($"There is no network {id}. Leave 'id' out for a new one.") : null;
            LrsUnit unit = string.IsNullOrWhiteSpace(n.Unit) ? was?.Unit ?? LrsUnit.Meters
                : LrsUnits.Read(n.Unit) ?? throw new LrsException($"'{n.Unit}' is not a unit. Units are {string.Join(", ", Enum.GetNames<LrsUnit>())}.");
            RouteIdField[] fields = [.. (n.RouteIdFields ?? []).Select(f => f with { Name = f.Name.Trim().ToLowerInvariant() })];
            made.Add(new LrsNetwork
            {
                Id = was?.Id ?? ++fresh, LayerId = was?.LayerId ?? next--, Name = n.Name!.Trim(), Unit = unit, Precision = n.Precision ?? 3, Gap = n.Gap ?? GapRule.AddingEuclideanDistance,
                GapOffset = n.GapOffset ?? 0, SupportsLines = n.SupportsLines, RouteIdFields = fields, RouteIdSeparator = n.RouteIdSeparator ?? string.Empty,
                MakesRouteIds = fields.Length == 0 && (n.MakesRouteIds ?? true), RemeasuresOnCartoRealign = n.RemeasuresOnCartoRealign,
            });

            if (n.Precision is < 0 or > 10 || n.GapOffset is { } offset && (offset < 0 || !double.IsFinite(offset)))
            {
                throw new LrsException($"{n.Name}: 'precision' is 0 to 10 decimals, and 'gapOffset' is 0 or more.");
            }

            if (n.Gap is GapRule.SteppingIncrement && n.GapOffset is not > 0)
            {
                throw new LrsException($"{n.Name}: a gap that steps to the next multiple needs a 'gapOffset' above 0.");
            }

            if (fields.FirstOrDefault(f => f.Name.Length is 0 or > 31 || !f.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || !char.IsAsciiLetter(f.Name[0]) || RouteFields.Contains(f.Name)
                    || f.Length is < 0 or > 255 || f.Padding.Length != 1 || f.Place is not ("None" or "Left" or "Right" or "LeftAndRight")) is { } odd)
            {
                throw new LrsException($"{n.Name}: the route id field '{odd.Name}' is not one that can be made. Its name has up to 31 letters, digits and _, its length is 0 to 255, "
                    + "its padding is one character, and its place is None, Left, Right or LeftAndRight.");
            }

            if (fields.GroupBy(f => f.Name).Any(g => g.Count() > 1) || fields.Length > 10 || (n.RouteIdSeparator?.Length ?? 0) > 5)
            {
                throw new LrsException($"{n.Name}: a route id is put together from up to 10 different fields, with up to 5 characters between them.");
            }

        }

        LrsNetwork Network(string? called, string who) => made.FirstOrDefault(n => n.Name.Equals(called?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new LrsException($"{who} names the network '{called}', and there is none of that name in the request.");

        for (int i = 0; i < networks.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(networks[i].DerivedFrom))
            {
                continue;
            }

            LrsNetwork source = Network(networks[i].DerivedFrom, made[i].Name);

            if (!source.SupportsLines || made[i].SupportsLines || source.Id == made[i].Id)
            {
                throw new LrsException($"{made[i].Name} is derived from {source.Name}, so {source.Name} is a network with lines and {made[i].Name} is one without.");
            }

            made[i] = made[i] with { DerivedFrom = source.Id, MakesRouteIds = false, RouteIdFields = [] };
        }

        List<LrsEvent> placed = [];

        foreach (LrsEventRequest e in events)
        {
            LrsNetwork network = Network(e.Network, e.Name!.Trim());
            LrsEvent? was = e.LayerId is { } id ? before?.EventsOf(id) ?? throw new LrsException($"Layer {id} is not an event layer. Leave 'layerId' out for a new one.") : null;

            if (was is not null && (was.IsLine != e.IsLine || was.NetworkId != network.Id))
            {
                throw new LrsException($"{e.Name} keeps its network and stays a layer of {(was.IsLine ? "lines" : "points")}. Make another event layer instead.");
            }

            if (network.DerivedFrom is not null)
            {
                throw new LrsException($"{e.Name}: events lie on {made.First(n => n.Id == network.DerivedFrom).Name}, which {network.Name} is derived from, and can hold their place on {network.Name} too.");
            }

            if (e.Spans && (!e.IsLine || !network.SupportsLines))
            {
                throw new LrsException($"{e.Name}: only a line event of a network with lines runs over several routes.");
            }

            if (e.HasDerived && !made.Any(n => n.DerivedFrom == network.Id))
            {
                throw new LrsException($"{e.Name}: no network is derived from {network.Name}, so there is no place on one to hold.");
            }

            LrsUnit? unit = string.IsNullOrWhiteSpace(e.ReferentUnit) ? null : LrsUnits.Read(e.ReferentUnit)
                ?? throw new LrsException($"'{e.ReferentUnit}' is not a unit. Units are {string.Join(", ", Enum.GetNames<LrsUnit>())}.");
            Dictionary<RouteActivity, EventRule> rules = [];

            foreach ((string activity, string rule) in e.Rules ?? new Dictionary<string, string>())
            {
                if (!Enum.TryParse(activity, ignoreCase: true, out RouteActivity after) || !Enum.TryParse(rule, ignoreCase: true, out EventRule does) || !Allowed(after).Contains(does)
                    || (does == EventRule.HonorReferentLocation && unit is null))
                {
                    throw new LrsException($"{e.Name}: '{rule}' after '{activity}' is not a rule. {string.Join(" ", Behaviors.Select(b => $"{b.Activity}: {string.Join(", ", b.Rules)}."))} "
                        + "HonorReferentLocation is for events that hold a referent.");
                }

                rules[after] = does;
            }

            placed.Add(new LrsEvent
            {
                LayerId = was?.LayerId ?? next--, Name = e.Name.Trim(), NetworkId = network.Id, IsLine = e.IsLine, Spans = e.Spans, StoresRouteName = e.StoresRouteName, ReferentUnit = unit,
                HasStation = e.HasStation, HasDerived = e.HasDerived, Rules = rules,
            });
        }

        for (int i = 0; i < networks.Length; i++)
        {
            made[i] = made[i] with
            {
                Dominance = [.. (networks[i].Dominance ?? []).Select(d =>
                {
                    int? from = string.IsNullOrWhiteSpace(d.Event) ? null : placed.FirstOrDefault(e => e.Name.Equals(d.Event.Trim(), StringComparison.OrdinalIgnoreCase))?.LayerId
                        ?? throw new LrsException($"{made[i].Name}: a dominance rule reads '{d.Event}', and there is no event layer of that name in the request.");
                    return string.IsNullOrWhiteSpace(d.Name) || d.Fields is not { Count: > 0 } ? throw new LrsException($"{made[i].Name}: a dominance rule has a name and at least one field.")
                        : new DominanceRule(d.Name.Trim(), [.. d.Fields.Select(f => f.Trim().ToLowerInvariant())], from, d.Greater, d.Numeric, d.Exceptions);
                })],
            };
        }

        List<LrsIntersections> met = [];

        foreach (LrsIntersectionRequest m in meetings)
        {
            LrsNetwork network = Network(m.Network, m.Name!.Trim());
            LrsIntersections? was = m.LayerId is { } id
                ? before?.Intersections.FirstOrDefault(i => i.LayerId == id) ?? throw new LrsException($"Layer {id} is not an intersection layer. Leave 'layerId' out for a new one.") : null;
            string field = string.IsNullOrWhiteSpace(m.RouteField) ? LrsField.RouteName : m.RouteField.Trim().ToLowerInvariant();

            if (field is not (LrsField.RouteName or LrsField.RouteId or LrsField.LineName) || (field == LrsField.LineName && !network.SupportsLines))
            {
                throw new LrsException($"{m.Name}: intersections are named by {LrsField.RouteName}, {LrsField.RouteId} or, on a network with lines, {LrsField.LineName}.");
            }

            if (m.With is not { Count: > 0 } with)
            {
                throw new LrsException($"{m.Name}: say which layers the routes are crossed with.");
            }

            met.Add(new LrsIntersections
            {
                LayerId = was?.LayerId ?? next--, Name = m.Name.Trim(), NetworkId = network.Id, RouteField = field, HeightTolerance = m.HeightTolerance,
                With = [.. with.Select(w =>
                {
                    int layer = w.Network is { } called && !string.IsNullOrWhiteSpace(called) ? Network(called, m.Name).LayerId : w.LayerId ?? -1;
                    return layer >= 0 && (service.LayerOrTable(layer) is not { IsTable: false } || layer == was?.LayerId)
                        ? throw new LrsException($"{m.Name}: the service has no layer {layer} to cross the routes with.")
                        : layer < 0 && !made.Any(n => n.LayerId == layer) ? throw new LrsException($"{m.Name}: each entry of 'with' names a layer or a network.")
                        : new IntersectingLayer(layer, string.IsNullOrWhiteSpace(w.NameField) ? null : w.NameField.Trim(), w.Separator ?? " & ");
                })],
            });
        }

        return new LrsDefinition
        {
            Id = before?.Id ?? Guid.NewGuid(), Name = string.IsNullOrWhiteSpace(request.Name) ? before?.Name ?? "LRS" : request.Name.Trim(), Description = request.Description?.Trim() ?? string.Empty,
            PreventsConflicts = request.PreventsConflicts, Networks = made, Events = placed, Intersections = met,
        };
    }

    // ------------------------------------------------------------------------------------------------ what it is made of

    private const string Centerlines = "Centerlines", Sequence = "Centerline_Sequence", Calibration = "Calibration_Points", Redlines = "Redlines", EditLog = "LRS_Edit_Log";

    private static readonly string[] OwnNames = [Centerlines, Sequence, Calibration, Redlines, EditLog];

    // What an event may do after an edit of its route, as ArcGIS allows it; the ones that hold a referent may keep to that always.
    private static readonly EventRule[] ByReferent = [EventRule.HonorReferentLocation];

    private static IEnumerable<EventRule> Allowed(RouteActivity activity) => Array.Find(Behaviors, b => b.Activity == activity).Rules is { } rules ? rules.Concat(ByReferent) : [];

    /// <summary>Whether a layer is one that a system keeps for its own work: told by its name, so that it holds after the system was removed.</summary>
    /// <param name="name">The layer's own name.</param>
    /// <param name="beside">Whether its service has a layer of a name.</param>
    /// <returns>Whether it is.</returns>
    internal static bool KeptForWork(string name, Func<string, bool> beside) =>
        Array.Exists([Sequence, Calibration, Redlines, EditLog], end => name.EndsWith("_" + end, StringComparison.OrdinalIgnoreCase) && beside(name[..^end.Length] + Sequence));

    /// <summary>
    /// Gives a network whose layer is there from an earlier set-up the number its routes were kept under: the table of lines and the
    /// calibration points name it.
    /// </summary>
    private static async Task<LrsDefinition> NumberedAsync(HttpContext context, PublishedService service, LrsDefinition? before, LrsDefinition wanted, CancellationToken cancellation)
    {
        if (before is not null || LayerNamed(service, Sequence) is not { } sequence)
        {
            return wanted;
        }

        UtilityNetworks rows = Service<UtilityNetworks>(context);
        Dictionary<int, int> numbers = [];

        foreach (LrsNetwork network in wanted.Networks)
        {
            if (LayerNamed(service, PlainName(network.Name)) is not { IsTable: false } layer)
            {
                continue;
            }

            List<string> routes = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(layer, [LrsField.RouteId], cancellation, shapes: false).ConfigureAwait(false))
            {
                if (row[LrsField.RouteId] is string id)
                {
                    routes.Add(id.Replace("'", "''", StringComparison.Ordinal));
                }

                if (routes.Count == 50)
                {
                    break;
                }
            }

            if (routes.Count == 0)
            {
                continue;
            }

            Dictionary<int, HashSet<string>> found = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(sequence, [LrsField.RouteId, LrsField.NetworkId], cancellation, shapes: false,
                where: $"{LrsField.RouteId} IN ('{string.Join("', '", routes)}')").ConfigureAwait(false))
            {
                if (row[LrsField.NetworkId] is { } number && row[LrsField.RouteId] is string id)
                {
                    int it = Convert.ToInt32(number, CultureInfo.InvariantCulture);
                    (found.TryGetValue(it, out HashSet<string>? of) ? of : found[it] = []).Add(id);
                }
            }

            // Two networks may use the same ids; the number that has most of this one's routes is its own.
            if (found.Where(f => !numbers.ContainsValue(f.Key)).OrderByDescending(f => f.Value.Count).Select(f => (int?)f.Key).FirstOrDefault() is { } known)
            {
                numbers[network.Id] = known;
            }
        }

        int next = Math.Max(wanted.Networks.Max(n => n.Id), numbers.Values.DefaultIfEmpty(0).Max());

        foreach (LrsNetwork network in wanted.Networks.Where(n => !numbers.ContainsKey(n.Id)))
        {
            numbers[network.Id] = numbers.ContainsValue(network.Id) ? ++next : network.Id;
        }

        return wanted with
        {
            Networks = [.. wanted.Networks.Select(n => n with { Id = numbers[n.Id], DerivedFrom = n.DerivedFrom is { } from ? numbers[from] : null })],
            Events = [.. wanted.Events.Select(e => e with { NetworkId = numbers[e.NetworkId] })],
            Intersections = [.. wanted.Intersections.Select(i => i with { NetworkId = numbers[i.NetworkId] })],
        };
    }

    private static PublishedLayer? LayerNamed(PublishedService service, string plain) =>
        service.LayersAndTables.FirstOrDefault(l => l.Definition.Name.Equals($"{service.Name}_{plain}", StringComparison.OrdinalIgnoreCase));

    /// <summary>Refuses a change that would leave routes that are there without what they are.</summary>
    private static async Task StillUsedAsync(PublishedService service, LrsDefinition? before, LrsDefinition wanted, ServiceContexts contexts, CancellationToken cancellation)
    {
        foreach (LrsNetwork was in before?.Networks ?? [])
        {
            LrsNetwork? now = wanted.Network(was.Id);

            if (now is not null && was.SupportsLines == now.SupportsLines && was.Unit == now.Unit && was.DerivedFrom == now.DerivedFrom
                && was.RouteIdSeparator == now.RouteIdSeparator && was.RouteIdFields.Select(f => f.Name).SequenceEqual(now.RouteIdFields.Select(f => f.Name)))
            {
                continue;
            }

            if (service.LayerOrTable(was.LayerId) is not null && await CountAsync(contexts, service, was.LayerId, null, cancellation).ConfigureAwait(false) is > 0 and var routes)
            {
                throw new LrsException(now is null ? $"{was.Name} has {routes:N0} routes. Delete them before the network is taken out of the system."
                    : $"{was.Name} has {routes:N0} routes. What they measure in, whether they lie on lines and how their ids are made is set while there are none.");
            }
        }

        foreach (int crossed in wanted.Intersections.SelectMany(i => i.With).Select(w => w.LayerId).Where(l => l >= 0 && !wanted.Layers.Contains(l)).Distinct())
        {
            PublishedLayer layer = service.LayerOrTable(crossed)!;
            LayerDescription described = (await contexts.GetAsync(layer, cancellation).ConfigureAwait(false)).Item2;

            if (GlobalIds.FieldOf(described.Fields) is null)
            {
                throw new LrsException($"'{layer.DisplayName}' has no GlobalIDs, by which an intersection knows what it is with. Add them on the layer's page first.");
            }

            if (wanted.Intersections.SelectMany(i => i.With).FirstOrDefault(w => w.LayerId == crossed && w.NameField is not null && Named(described, w.NameField) is null) is { } nameless)
            {
                throw new LrsException($"'{layer.DisplayName}' has no field called '{nameless.NameField}'.");
            }
        }
    }

    /// <summary>Why a layer that is there under the name of one the system needs cannot be it, or null.</summary>
    private static async Task<string?> UnlikeAsync(PublishedService service, ServicePart[] parts, ServiceContexts contexts, CancellationToken cancellation)
    {
        foreach (ServicePart part in parts.Where(p => p.LayerId is not null))
        {
            PublishedLayer layer = service.LayerOrTable(part.LayerId!.Value)!;
            LayerDescription described = (await contexts.GetAsync(layer, cancellation).ConfigureAwait(false)).Item2;
            bool line = layer.GeometryType is GeometryKind.LineString or GeometryKind.MultiLineString, point = layer.GeometryType is GeometryKind.Point;

            if (layer.IsTable != part.Geometry is null || (part.Geometry == Polylines && !line) || (part.Geometry == Points && !point)
                || (part.Ordinates.HasFlag(GeometryOrdinates.M) && !described.StoredOrdinates.HasFlag(GeometryOrdinates.M)))
            {
                return $"The service has a layer '{layer.Definition.Name}' that is not {(part.Geometry is null ? "a table" : part.Geometry == Polylines ? "a layer of lines" : "a layer of points")}"
                    + $"{(part.Ordinates.HasFlag(GeometryOrdinates.M) ? " with measures" : string.Empty)}, and the system needs that name for {part.Title}. Choose another name, or delete the layer.";
            }

            if (part.Fields.FirstOrDefault(f => described.Find(f.Stored) is { } there && ServiceParts.KindOf(there.Type) != ServiceParts.KindOf(f.Type)) is { } other)
            {
                return $"'{layer.DisplayName}' has a field called '{other.Stored}' of another type than the system needs.";
            }
        }

        return null;
    }

    private const string Points = "esriGeometryPoint", Polylines = "esriGeometryPolyline";

    /// <summary>The layers a system has, the ones that draw on top first.</summary>
    private static IEnumerable<ServicePart> PartsOf(PublishedService service, LrsDefinition? before, LrsDefinition wanted, GeometryOrdinates height)
    {
        ServicePart One(string key, int? kept, string plain, string title, string? geometry, IEnumerable<PartColumn> fields, bool measured = false) => new(
            key, kept is { } k and >= 0 && service.LayerOrTable(k) is not null ? k : LayerNamed(service, plain)?.LayerIndex, $"{service.Name}_{plain}", title, geometry, [.. fields],
            geometry is null ? GeometryOrdinates.None : height | (measured ? GeometryOrdinates.M : GeometryOrdinates.None));

        for (int i = 0; i < wanted.Intersections.Count; i++)
        {
            LrsIntersections it = wanted.Intersections[i];
            yield return One($"intersection{i}", it.LayerId, PlainName(it.Name), it.Name, Points,
            [
                new("IntersectionId", "String", "Intersection ID", 255), new("IntersectionName", "String", "Intersection Name", 512), RouteIdColumn,
                new("FeatureId", "String", "Feature ID", 255), new("FeatureClassName", "String", "Feature Class Name", 255), .. Times, new("Measure", "Double", "Measure"),
            ], measured: true);
        }

        foreach (bool line in (bool[])[false, true])
        {
            for (int i = 0; i < wanted.Events.Count; i++)
            {
                if (wanted.Events[i] is var it && it.IsLine == line)
                {
                    yield return One($"event{i}", it.LayerId, PlainName(it.Name), it.Name, line ? Polylines : Points, EventFields(it), measured: true);
                }
            }
        }

        yield return One("calibration", before?.CalibrationLayerId, Calibration, "Calibration Points", Points, [RouteIdColumn, NetworkIdColumn, new("Measure", "Double", "Measure"), .. Times]);
        yield return One("redline", before?.RedlineLayerId, Redlines, "Redlines", Polylines,
        [
            RouteIdColumn, RouteNameColumn, new("FromMeasure", "Double", "From Measure"), new("ToMeasure", "Double", "To Measure"), new("EffectiveDate", "Date", "Effective Date"),
            new("ActivityType", "Integer", "Activity Type", Domain: Activities), NetworkIdColumn,
        ], measured: true);

        for (int i = 0; i < wanted.Networks.Count; i++)
        {
            LrsNetwork it = wanted.Networks[i];
            yield return One($"network{i}", it.LayerId, PlainName(it.Name), it.Name, Polylines,
            [
                RouteIdColumn, RouteNameColumn, .. Times,
                .. it.SupportsLines ? (PartColumn[])[new("LineId", "String", "Line ID", 255), new("LineName", "String", "Line Name", 255), new("LineOrder", "Integer", "Line Order")] : [],
                .. it.RouteIdFields.Select(f => new PartColumn(f.Name, "String", f.Name, f.Length > 0 ? f.Length : 255)),
            ], measured: true);
        }

        yield return One("centerlines", before?.CenterlineLayerId, Centerlines, "Centerlines", Polylines, [new("CenterlineId", "GUID", "Centerline ID")]);
        yield return One("sequence", before?.SequenceTableId, Sequence, "Centerline Sequence", null, [NetworkIdColumn, new("CenterlineId", "GUID", "Centerline ID"), RouteIdColumn, .. Times]);
        yield return One("log", before?.EditLogTableId, EditLog, "LRS Edit Log", null,
        [
            new("TransactionId", "String", "Transaction ID", 38), new("TransactionDate", "Date", "Transaction Date"), new("UserName", "String", "User Name", 255),
            new("ActivityType", "Integer", "Activity Type", Domain: Activities), new("LrsId", "String", "LRS ID", 38), NetworkIdColumn, RouteIdColumn,
            new("ToRouteId", "String", "To Route ID", 255), .. Times, new("EditData", "String", "Edit Data", 10_000_000), new("Processed", "Integer", "Processed"),
            new("ProcessedTime", "Date", "Processed Time"), new("ProcessedUser", "String", "Processed User", 255), new("ProcessedVersion", "String", "Processed Version", 255),
        ]);
    }

    private static IEnumerable<PartColumn> EventFields(LrsEvent it)
    {
        yield return new("EventId", "String", "Event ID", 255);
        yield return RouteIdColumn;

        if (it.StoresRouteName)
        {
            yield return RouteNameColumn;
        }

        if (it.Spans)
        {
            yield return new("ToRouteId", "String", "To Route ID", 255);

            if (it.StoresRouteName)
            {
                yield return new("ToRouteName", "String", "To Route Name", 255);
            }
        }

        yield return it.IsLine ? new("FromMeasure", "Double", "From Measure") : new("Measure", "Double", "Measure");

        if (it.IsLine)
        {
            yield return new("ToMeasure", "Double", "To Measure");
        }

        foreach (PartColumn time in Times)
        {
            yield return time;
        }

        yield return new("LocError", "String", "Location Error", 100);

        foreach (bool to in it.ReferentUnit is null ? [] : it.IsLine ? (bool[])[false, true] : [false])
        {
            string side = to ? "To" : "From";
            yield return new($"{side}RefMethod", "String", $"{side} Referent Method", 255);
            yield return new($"{side}RefLocation", "String", $"{side} Referent Location", 255);
            yield return new($"{side}RefOffset", "Double", $"{side} Referent Offset");
        }

        if (it.HasStation)
        {
            yield return new("Station", "String", "Station", 50);
            yield return new("BackStation", "String", "Back Station", 50);
            yield return new("StationDirection", "Integer", "Station Direction");
        }

        if (it.HasDerived)
        {
            yield return new("DerivedRouteId", "String", "Derived Route ID", 255);
            yield return new("DerivedRouteName", "String", "Derived Route Name", 255);
            yield return new("DerivedFromMeasure", "Double", "Derived From Measure");

            if (it.IsLine)
            {
                yield return new("DerivedToMeasure", "Double", "Derived To Measure");
            }
        }
    }

    /// <summary>How a layer the server makes is drawn: routes as solid lines, what they are made of and measured by thinner beside them, events over them.</summary>
    private static object? Drawn(ServicePart part)
    {
        static object Line(int r, int g, int b, double width, string style = "esriSLSSolid") => new { type = "esriSLS", style, color = (int[])[r, g, b, 255], width };
        static object Dot(int r, int g, int b, double size, string style = "esriSMSCircle") =>
            new { type = "esriSMS", style, color = (int[])[r, g, b, 255], size, outline = new { color = (int[])[255, 255, 255, 255], width = 0.75 } };
        static object One(object symbol) => new { type = "simple", symbol };

        return part.Key switch
        {
            "centerlines" => One(Line(150, 150, 150, 1)),
            "calibration" => One(Dot(122, 62, 157, 6, "esriSMSSquare")),
            "redline" => One(Line(179, 38, 30, 2.5, "esriSLSDash")),
            _ when part.Key.StartsWith("network", StringComparison.Ordinal) => One(Line(0, 77, 168, 2)),
            _ when part.Key.StartsWith("intersection", StringComparison.Ordinal) => One(Dot(62, 62, 62, 7, "esriSMSDiamond")),
            _ => null,
        };
    }
}
