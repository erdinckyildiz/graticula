using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Network.Utility;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <summary>
/// <c>UtilityNetworkServer</c> and <c>TraceNetworkServer</c> on a hosted service that has a network — ADR-370: traces, the
/// network's topology, its subnetworks, its associations and its named trace configurations, as Esri's public REST reference
/// describes them.
/// </summary>
internal static partial class UtilityNetworkEndpoints
{
    /// <summary>The extension's name where a service has a utility network.</summary>
    public const string Utility = "UtilityNetworkServer";

    /// <summary>The extension's name where it has a trace network.</summary>
    public const string Trace = "TraceNetworkServer";

    // The codes ArcGIS answers these with; what it has no code of its own for is E_FAIL, as there.
    private const int NoStart = -2147208614;
    private const int Missing = -2147208597;
    private const int Failed = -2147467259;

    private const int MostJobs = 50;
    private const int MostEdits = 2_000;

    private static readonly string[] GetOrPost = ["GET", "POST"];
    private static readonly string[] OnlyPost = ["POST"];

    private static readonly string[] Moments =
    [
        "initialEnableTopology", "fullValidateTopology", "partialValidateTopology", "enableTopology", "disableTopology",
        "definitionModification", "updateIsConnected", "indexUpdate",
    ];

    /// <summary>What an asynchronous operation answered, and the files of exports: this process's, for an hour.</summary>
    private static readonly ConcurrentDictionary<Guid, (Guid Service, DateTimeOffset At, JsonObject Status)> Jobs = new();

    /// <summary>The request, its network and what every operation asks of them.</summary>
    private sealed record Call(HttpContext Context, RequestPrincipal Caller, UtilityNetworks Networks, NetworkInVersion Network, CancellationToken Cancellation)
    {
        public PublishedService Service => Network.Service;

        public UtilityDefinition Definition => Network.Definition;

        public string Face => Definition.Trace ? Trace : Utility;

        public DateTimeOffset Now { get; } = Context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

        /// <summary>What the layers' shapes are kept in, one for all of them.</summary>
        public int Srid => Service.LayersAndTables.First(l => !l.IsTable).Definition.Srid;

        public Task<string?> AskedAsync(string name) => BranchVersioning.AskedAsync(Context, name, Cancellation);

        public async Task<string> NeededAsync(string name) => await AskedAsync(name).ConfigureAwait(false)
            ?? throw new NetworkCallException(400, Missing, $"'{name}' is required.");

        public async Task<bool> YesAsync(string name, bool otherwise = false) =>
            await AskedAsync(name).ConfigureAwait(false) is { } said ? said.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) : otherwise;

        public async Task<int?> WholeAsync(string name) => await AskedAsync(name).ConfigureAwait(false) is not { } said ? null
            : int.TryParse(said, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n
            : throw new NetworkCallException(400, Failed, $"'{name}' is a whole number.");

        public async Task<JsonElement?> JsonAsync(string name)
        {
            if (await AskedAsync(name).ConfigureAwait(false) is not { } said || said.Trim() is "null" or "{}" or "[]")
            {
                return null;
            }

            try
            {
                using JsonDocument read = JsonDocument.Parse(said);
                return read.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new NetworkCallException(400, Failed, $"'{name}' is not JSON.");
            }
        }
    }

    /// <summary>An operation that is not carried out: its sentence, and the code ArcGIS answers it with.</summary>
    private sealed class NetworkCallException(int status, int code, string message) : Exception(message)
    {
        public int Status { get; } = status;

        public int Code { get; } = code;
    }

    /// <summary>Maps the routes under one prefix.</summary>
    /// <param name="app">The application.</param>
    /// <param name="prefix"><c>/rest/services</c>, with or without a folder.</param>
    public static void Map(IEndpointRouteBuilder app, string prefix)
    {
        ArgumentNullException.ThrowIfNull(app);

        foreach (string face in (string[])[Utility, Trace])
        {
            string root = $"{prefix}/{{serviceName}}/{face}";

            void Route(string path, string[] methods, Func<Call, Task<JsonNode>> does) =>
                app.MapMethods(root + path, methods, (HttpContext context, string serviceName, CancellationToken cancellation) =>
                        AnswerAsync(context, serviceName, face, does, cancellation))
                    .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();

            Route(string.Empty, GetOrPost, RootAsync);
            Route("/trace", GetOrPost, call => LaterAsync(call, TraceAsync));
            Route("/validateNetworkTopology", OnlyPost, call => LaterAsync(call, ValidateAsync));
            Route("/enableTopology", OnlyPost, call => LaterAsync(call, EnableAsync));
            Route("/disableTopology", OnlyPost, call => LaterAsync(call, DisableAsync));
            Route("/queryNetworkMoments", GetOrPost, MomentsAsync);
            Route("/traceConfigurations", GetOrPost, ConfigurationsAsync);
            Route("/traceConfigurations/query", GetOrPost, QueryConfigurationsAsync);
            Route("/traceConfigurations/create", OnlyPost, CreateConfigurationAsync);
            Route("/traceConfigurations/alter", OnlyPost, AlterConfigurationAsync);
            Route("/traceConfigurations/delete", OnlyPost, DeleteConfigurationsAsync);

            if (face == Utility)
            {
                Route("/associations", GetOrPost, _ => Task.FromResult<JsonNode>(Done()));
                Route("/associations/query", GetOrPost, AssociationsAsync);
                Route("/associations/traverse", GetOrPost, TraverseAsync);
                Route("/locations", GetOrPost, _ => Task.FromResult<JsonNode>(Done()));
                Route("/locations/query", GetOrPost, call => LaterAsync(call, LocationsAsync));
                Route("/synthesizeAssociationGeometries", GetOrPost, SynthesizeAsync);
                Route("/updateSubnetwork", OnlyPost, call => LaterAsync(call, UpdateSubnetworkAsync));
                Route("/updateIsConnected", OnlyPost, call => LaterAsync(call, UpdateIsConnectedAsync));
                Route("/enableSubnetworkController", OnlyPost, EnableControllerAsync);
                Route("/disableSubnetworkController", OnlyPost, DisableControllerAsync);
                Route("/exportSubnetwork", OnlyPost, call => LaterAsync(call, ExportAsync));
            }

            app.MapMethods($"{root}/jobs/{{jobId:guid}}", GetOrPost,
                    (HttpContext context, string serviceName, Guid jobId, CancellationToken cancellation) =>
                        AnswerAsync(context, serviceName, face, call => Task.FromResult(
                            Jobs.TryGetValue(jobId, out (Guid Service, DateTimeOffset At, JsonObject Status) job) && job.Service == call.Service.Id
                                ? job.Status.DeepClone()
                                : throw new NetworkCallException(404, Failed, "There is no such job or file. Both are kept for an hour.")),
                            cancellation))
                .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        }
    }

    // ------------------------------------------------------------------------------------------------ every request

    private static async Task AnswerAsync(
        HttpContext context, string serviceName, string face, Func<Call, Task<JsonNode>> does, CancellationToken cancellation)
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
            UtilityNetworks networks = services.GetRequiredService<UtilityNetworks>();

            if (await networks.OfAsync(service, cancellation).ConfigureAwait(false) is not { } network || (network.Definition.Trace ? Trace : Utility) != face)
            {
                throw new NetworkCallException(404, Failed,
                    $"'{service.QualifiedName}' has no {(face == Trace ? "trace" : "utility")} network. Its owner sets one up in Studio.");
            }

            network = network with { VersionModified = BranchVersioning.Bound(context)?.Modified };
            answer = await does(new Call(context, context.Features.Get<RequestPrincipal>()!, networks, network, cancellation)).ConfigureAwait(false);
        }
        catch (NetworkCallException refused)
        {
            status = refused.Status;
            answer = Failure(refused.Status, refused.Code, refused.Message);
        }
        catch (UtilityRefusedException refused)
        {
            status = refused.Status;
            answer = Failure(refused.Status, Failed, refused.Message);
        }
        catch (TraceException refused)
        {
            status = 400;
            answer = Failure(400, refused.Message.Contains("no starting point", StringComparison.Ordinal) ? NoStart : Failed, refused.Message);
        }

        if (status == 200 && context.Request.Method == HttpMethods.Get
            && RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            string at = context.Request.Path.Value!.TrimEnd('/');
            bool root = at.EndsWith("/" + face, StringComparison.OrdinalIgnoreCase);
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path, $"{service.QualifiedName} ({face})", answer,
                    root ? [("Trace configurations", $"{at}/traceConfigurations"), ("Network moments", $"{at}/queryNetworkMoments")] : null, "Resources"),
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

    private static JsonObject Done(DateTimeOffset? moment = null)
    {
        JsonObject done = [];

        if (moment is { } at)
        {
            done["moment"] = at.ToUnixTimeMilliseconds();
        }

        done["success"] = true;
        return done;
    }

    /// <summary>Whether the caller may write in the version: the ground validating and subnetworks stand on.</summary>
    private static async Task RequireEditorAsync(Call call)
    {
        if (call.Caller.Principal.IsAnonymous)
        {
            throw new NetworkCallException(401, Failed, "Sign in to change a network.");
        }

        if (!call.Service.LayersAndTables.Any(l => Authorize.EditRightOf(call.Caller, l) != LayerAccess.EditRight.None))
        {
            throw new NetworkCallException(403, Failed,
                $"You may read '{call.Service.QualifiedName}' but not edit it, so you may trace its network and not change it.");
        }

        if (await BranchVersioning.EditRefusalAsync(call.Context, call.Service.LayersAndTables[0], call.Cancellation).ConfigureAwait(false) is { } refused)
        {
            throw new NetworkCallException(refused.Status, Failed, refused.Message);
        }
    }

    private static bool Owns(Call call) => !call.Caller.Principal.IsAnonymous
        && (call.Service.LayersAndTables[0].Owner == call.Caller.Principal.Id || call.Caller.Authorization.Allows(Privilege.AdminManageAllContent));

    /// <summary>The network's owner, in the default version: who enables a topology and disables it.</summary>
    private static async Task RequireOwnerAsync(Call call, string what)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);

        if (!Owns(call))
        {
            throw new NetworkCallException(403, Failed, $"Only the service's owner or an administrator {what}.");
        }

        if (!call.Network.IsDefault)
        {
            throw new NetworkCallException(400, Failed, $"The network of a version is changed in the default version: send no gdbVersion.");
        }
    }

    /// <summary>
    /// Refuses a <c>moment</c> from before the network was last validated: the graph of then is not kept. ArcGIS's own example
    /// of the parameter is in seconds, and its clients send milliseconds; both are read.
    /// </summary>
    private static async Task RequireNowAsync(Call call, ValidatedNetwork validated)
    {
        if (await call.AskedAsync("moment").ConfigureAwait(false) is not { } said || said.Trim() is "null" or "0" or "-1")
        {
            return;
        }

        if (!long.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out long moment))
        {
            throw new NetworkCallException(400, Failed, "'moment' is milliseconds since 1970-01-01 UTC.");
        }

        long built = validated.BuiltAt.ToUnixTimeMilliseconds();

        if (moment < 100_000_000_000 ? moment < built / 1000 : moment < built)
        {
            throw new NetworkCallException(400, Failed,
                $"The network was validated at {built}, and what it was before is not kept. Send no 'moment', or one from then on.");
        }
    }

    /// <summary>An answer now, or the address where it is, as the request asks.</summary>
    private static async Task<JsonNode> LaterAsync(Call call, Func<Call, Task<JsonObject>> does)
    {
        JsonObject answer = await does(call).ConfigureAwait(false);

        if (!await call.YesAsync("async").ConfigureAwait(false))
        {
            return answer;
        }

        JsonObject status = new()
        {
            ["status"] = "Completed", ["submissionTime"] = call.Now.ToUnixTimeMilliseconds(),
            ["lastUpdatedTime"] = call.Context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeMilliseconds(),
        };

        foreach ((string name, JsonNode? value) in answer)
        {
            status[name] = value?.DeepClone();
        }

        return new JsonObject { ["statusUrl"] = Keep(call, status) };
    }

    private static string Keep(Call call, JsonObject what)
    {
        foreach ((Guid old, _) in Jobs.Where(j => call.Now - j.Value.At > TimeSpan.FromHours(1))
            .Concat(Jobs.OrderByDescending(j => j.Value.At).Skip(MostJobs - 1)).ToArray())
        {
            Jobs.TryRemove(old, out _);
        }

        Guid job = Guid.NewGuid();
        Jobs[job] = (call.Service.Id, call.Now, what);
        string path = ArcGisAddresses.Asked(call.Context), face = "/" + call.Face;
        return $"{TileFaces.Origin(call.Context)}{path[..(path.IndexOf(face, StringComparison.OrdinalIgnoreCase) + face.Length)]}/jobs/{job:D}";
    }

    /// <summary>What the operation writes, answered beside it.</summary>
    private static EditNotes Notes(Call call, int? outSr) => new(async (layer, ids) =>
    {
        (IFeatureSource source, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>()
            .GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        FeatureServerQueryWriter writer = new(layer.Definition, 0, described.Fields);
        Dictionary<long, JsonNode> found = [];

        foreach (long[] some in ids.Chunk(1000))
        {
            using MemoryStream buffer = new();

            await using (Utf8JsonWriter json = new(buffer))
            {
                await writer.WriteAsync(json, source, new FeatureQuery(
                    some.Length, fields: [.. described.Fields.Select(f => f.Name)], includeGeometry: !layer.IsTable, identities: some,
                    outSrid: layer.IsTable ? null : outSr ?? layer.PublishedSrid)
                {
                    KeepOrdinates = described.StoredOrdinates,
                }, layer.GeometryType, call.Cancellation).ConfigureAwait(false);
            }

            foreach (JsonNode? feature in JsonNode.Parse(buffer.ToArray())!["features"]!.AsArray())
            {
                found[feature!["attributes"]![layer.Definition.IntegerIdentityColumn!]!.GetValue<long>()] = feature.DeepClone();
            }
        }

        return found;
    }, MostEdits);

    private static void Say(JsonObject answer, EditNotes notes, int srid)
    {
        answer["exceededTransferLimit"] = notes.Exceeded;
        answer["serviceEdits"] = notes.Answer();
        answer["spatialReference"] = Reference(srid);
    }

    private static JsonObject Reference(int srid) => new() { ["wkid"] = srid == 3857 ? 102100 : srid, ["latestWkid"] = srid };

    private static async Task<int?> OutSrAsync(Call call)
    {
        if (await call.AskedAsync("outSR").ConfigureAwait(false) is not { } sent)
        {
            return null;
        }

        try
        {
            if (!int.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out int wkid))
            {
                using JsonDocument read = JsonDocument.Parse(sent);
                wkid = WkidOf(read.RootElement) ?? throw new JsonException();
            }

            return ArcGisGeometryReader.Canonical(wkid);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            throw new NetworkCallException(400, Failed, "'outSR' must be a well-known id, or {\"wkid\": id}.");
        }
    }

    private static int? WkidOf(JsonElement reference) => reference.ValueKind != JsonValueKind.Object ? null
        : reference.TryGetProperty("latestWkid", out JsonElement latest) && latest.ValueKind == JsonValueKind.Number ? latest.GetInt32()
        : reference.TryGetProperty("wkid", out JsonElement wkid) && wkid.ValueKind == JsonValueKind.Number ? wkid.GetInt32() : null;

    // ------------------------------------------------------------------------------------------------ what there is

    private static Task<JsonNode> RootAsync(Call call)
    {
        JsonObject can = [];

        foreach (string one in call.Definition.Trace
            ? (string[])
            [
                "supportsAggregatedGeometryAsTraceResult", "supportsTraceAllowIndeterminateFlow", "supportsTraceConfigurations",
                "supportsTraceConnectivityResults", "supportsFlowDirections", "supportsTraceSystemNetworkAttributes", "supportsFailureNetworkFeatureResults",
                "supportsFlowDirectionResults", "supportsTraceFeatureElementResults", "supportsOutSR", "supportsPathTrace",
            ]
            :
            [
                "supportsAggregatedGeometryAsTraceResult", "supportsExportSubnetworkAssociations", "supportsFilterBarriers",
                "supportsIncludeUpToFirstSpatialContainer", "supportsQueryAssociations", "supportsJunctionEdgeAssociations", "supportsMidspanAssociations",
                "supportsTraverseAssociations", "supportsTraceAllowIndeterminateFlow", "supportsTraceConfigurations", "supportsTraceValidateLocatability",
                "supportsValidationTypes", "supportsValidationSets", "supportsValidationTypeRebuild", "supportsValidationTypeForceRebuild", "supportsLocations",
                "supportsAssociations", "supportsTraceConnectivityResults", "supportsAsyncExportSubnetwork", "supportsAsyncUpdateIsConnected",
                "supportsAsyncTrace", "supportsAsyncEnableTopology", "supportsAsyncDisableTopology", "supportsAsyncLocationsQuery",
                "supportsExportSubnetworkIncludeDomainDescriptions", "supportsTraceSystemNetworkAttributes", "supportsValidationDiscoveredSubnetworks",
                "supportsTraceFeatureElementResults", "supportsTraceAssociationResults", "supportsOutSR", "supportsFlowDirections",
                "supportsTraceSynthesizeGeometries", "supportsPathTrace", "supportsFlowDirectionResults", "supportsPropagatedValueResults",
                "supportsFunctionName", "supportsForceUpdate", "supportsFailureNetworkFeatureResults", "supportsExportSubnetworkExportInfo",
            ])
        {
            can[one] = true;
        }

        foreach (string one in (string[])["supportsPBFResponse", "supportsDiagnostics", "supportsCircuits", "supportsUnitIdentifiers",
            "supportsRelatedRecordResults", "supportsPropagatorResetters", "supportsConnectivityInference"])
        {
            can[one] = false;
        }

        return Task.FromResult<JsonNode>(new JsonObject
        {
            ["name"] = call.Definition.Trace ? "Trace Network Server" : "Utility Network Server", ["type"] = "Map Server Extension", ["capabilities"] = can,

            // Ours: what this caller may do, so that Studio offers only what would be done.
            ["userMayEdit"] = call.Service.LayersAndTables.Any(l => Authorize.EditRightOf(call.Caller, l) != LayerAccess.EditRight.None),
            ["userMayManage"] = Owns(call),
        });
    }

    private static async Task<JsonNode> MomentsAsync(Call call)
    {
        HashSet<string> wanted = new(Words(await call.AskedAsync("momentsToReturn").ConfigureAwait(false)), StringComparer.OrdinalIgnoreCase);

        if (wanted.FirstOrDefault(w => !w.Equals("all", StringComparison.OrdinalIgnoreCase) && !Moments.Contains(w, StringComparer.OrdinalIgnoreCase)) is { } odd)
        {
            throw new NetworkCallException(400, Failed, $"'{odd}' is not a moment. They are {string.Join(", ", Moments)} and all.");
        }

        IReadOnlyList<UtilityMoment> moments = await call.Networks.Store.MomentsAsync(call.Service.Id, call.Network.VersionId, call.Cancellation).ConfigureAwait(false);
        JsonArray said = [];

        foreach (string name in Moments.Where(m => wanted.Count == 0 || wanted.Contains("all") || wanted.Contains(m)))
        {
            UtilityMoment? at = name == "definitionModification" ? new UtilityMoment(name, call.Network.ChangedAt, 0) : moments.FirstOrDefault(m => m.Moment == name);
            said.Add((JsonNode)new JsonObject { ["moment"] = name, ["time"] = at?.At.ToUnixTimeSeconds() ?? 0, ["duration"] = at?.Milliseconds ?? 0 });
        }

        bool enabled = await call.Networks.ValidatedAsync(call.Network, call.Cancellation).ConfigureAwait(false) is not null;
        return new JsonObject { ["networkMoments"] = said, ["validNetworkTopology"] = enabled, ["success"] = true };
    }

    private static string[] Words(string? said) => (said ?? string.Empty).Trim().Trim('[', ']')
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(w => w.Trim('"', '\'', ' ')).Where(w => w.Length > 0).ToArray();

    // ------------------------------------------------------------------------------------------------ the topology

    private static async Task<JsonObject> EnableAsync(Call call)
    {
        await RequireOwnerAsync(call, "enables a network topology").ConfigureAwait(false);
        int most = await call.WholeAsync("maxErrorCount").ConfigureAwait(false) ?? 10_000;
        (DateTimeOffset moment, int errors) = await call.Networks.EnableAsync(call.Network, most < 0 ? null : most, call.Cancellation).ConfigureAwait(false);
        await AuditAsync(call, "enableTopology", new { errors }).ConfigureAwait(false);
        return Done(moment);
    }

    private static async Task<JsonObject> DisableAsync(Call call)
    {
        await RequireOwnerAsync(call, "disables a network topology").ConfigureAwait(false);
        DateTimeOffset moment = await call.Networks.DisableAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        await AuditAsync(call, "disableTopology", null).ConfigureAwait(false);
        return Done(moment);
    }

    private static async Task<JsonObject> ValidateAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        string type = await call.AskedAsync("validationType").ConfigureAwait(false) ?? "normal";

        if (type is not ("normal" or "rebuild" or "forceRebuild"))
        {
            throw new NetworkCallException(400, Failed, $"'validationType' is normal, rebuild or forceRebuild, not '{type}'.");
        }

        (double XMin, double YMin, double XMax, double YMax)? area = await call.JsonAsync("validateArea").ConfigureAwait(false) is { } box
            ? await ExtentAsync(call, box, "validateArea").ConfigureAwait(false) : null;
        HashSet<Guid>? set = await call.JsonAsync("validationSet").ConfigureAwait(false) is { ValueKind: JsonValueKind.Array } sets
            ? [.. sets.EnumerateArray().SelectMany(s => s.TryGetProperty("globalIds", out JsonElement ids) && ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray() : default)
                .Select(id => Guid.TryParse(id.ToString(), out Guid one) ? one : throw new NetworkCallException(400, Failed, $"'{id}' in 'validationSet' is not a GUID."))] : null;

        bool Chosen(DirtyElement d) => (set?.Contains(d.GlobalId) ?? false)
            || (area is { } a && (Touches(d.Before) || Touches(d.After) || (d.Before?.Box() is null && d.After?.Box() is null)));

        bool Touches(UtilityElement? e) => e?.Box() is { } b && area is { } a && b.XMin <= a.XMax && b.XMax >= a.XMin && b.YMin <= a.YMax && b.YMax >= a.YMin;

        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        bool returns = await call.YesAsync("returnEdits").ConfigureAwait(false) && !await call.YesAsync("async").ConfigureAwait(false);
        EditNotes? notes = returns ? Notes(call, outSr) : null;

        // An edit made a moment ago is among the dirty ones: the layers are read again, not remembered.
        call.Networks.Reread(call.Network);
        ValidationOutcome found = await call.Networks.NotingAsync(notes, () =>
            call.Networks.ValidateAsync(call.Network, set is null && area is null ? null : Chosen, call.Cancellation)).ConfigureAwait(false);
        IReadOnlyList<SubnetworkRow> rows = found.Subnetworks.Count == 0 ? [] : await call.Networks.SubnetworksAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        JsonObject answer = Done(found.Moment);
        answer["fullUpdate"] = found.Full;
        answer["validateErrorsCreated"] = found.Errors;
        answer["dirtyAreaCount"] = found.DirtyLeft;
        answer["discoveredSubnetworks"] = new JsonArray([.. found.Subnetworks.Select(n => rows.FirstOrDefault(r => r.Subnetwork == n)).OfType<SubnetworkRow>()
            .Select(r => (JsonNode)new JsonObject { ["domain"] = r.DomainNetwork, ["tier"] = r.Tier, ["subnetwork"] = r.Subnetwork })]);

        if (notes is not null)
        {
            Say(answer, notes, outSr ?? call.Srid);
        }

        return answer;
    }

    private static Task AuditAsync(Call call, string what, object? detail) => AdminEndpoints.AuditAsync(
        call.Context, call.Context.RequestServices.GetRequiredService<IAuditLog>(), $"network.{what}", call.Service.Name,
        AdminEndpoints.Detail(new { folder = call.Service.Folder, version = BranchVersioning.Bound(call.Context)?.QualifiedName, detail }), succeeded: true, call.Cancellation);

    // ------------------------------------------------------------------------------------------------ named traces

    private static async Task<JsonNode> ConfigurationsAsync(Call call) => new JsonObject
    {
        ["traceConfigurations"] = new JsonArray([.. (await call.Networks.Store.ConfigurationsAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false))
            .Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["globalId"] = GlobalIds.Braced(c.Id), ["creator"] = c.Creator })]),
        ["success"] = true,
    };

    private static async Task<JsonNode> QueryConfigurationsAsync(Call call)
    {
        Guid[] ids = [.. Words(await call.AskedAsync("globalIds").ConfigureAwait(false)).Select(IdOf)];
        string[] creators = Words(await call.AskedAsync("creators").ConfigureAwait(false));
        string[] tags = Words(await call.AskedAsync("tags").ConfigureAwait(false));
        string[] names = Words(await call.AskedAsync("names").ConfigureAwait(false));
        IEnumerable<TraceConfigurationRecord> found = await call.Networks.Store.ConfigurationsAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false);

        return new JsonObject
        {
            ["traceConfigurations"] = new JsonArray([.. found
                .Where(c => (ids.Length == 0 || ids.Contains(c.Id)) && (creators.Length == 0 || creators.Contains(c.Creator, StringComparer.OrdinalIgnoreCase))
                    && (tags.Length == 0 || tags.Any(t => c.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)))
                    && (names.Length == 0 || names.Contains(c.Name, StringComparer.OrdinalIgnoreCase)))
                .Select(c => (JsonNode)new JsonObject
                {
                    ["name"] = c.Name, ["description"] = c.Description, ["traceType"] = c.TraceType, ["traceConfiguration"] = JsonNode.Parse(c.Configuration),
                    ["resultTypes"] = c.ResultTypes is null ? new JsonArray() : JsonNode.Parse(c.ResultTypes), ["minNumStartingPoints"] = c.StartingPoints,
                    ["tags"] = new JsonArray([.. c.Tags.Select(t => (JsonNode)t)]), ["creator"] = c.Creator, ["creationDate"] = c.Created.ToUnixTimeMilliseconds(),
                    ["globalId"] = GlobalIds.Braced(c.Id),
                })]),
            ["success"] = true,
        };
    }

    private static Guid IdOf(string said) => Guid.TryParse(said, out Guid id) ? id : throw new NetworkCallException(400, Failed, $"'{said}' is not a GUID.");

    private static async Task<JsonNode> CreateConfigurationAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        await SaveConfigurationAsync(call, new TraceConfigurationRecord(
            Guid.NewGuid(), string.Empty, string.Empty, string.Empty, "{}", null, "one", [], call.Caller.Principal.Name, call.Now), first: true).ConfigureAwait(false);
        return Done();
    }

    private static async Task<JsonNode> AlterConfigurationAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        Guid id = IdOf(await call.NeededAsync("globalId").ConfigureAwait(false));
        TraceConfigurationRecord there = (await call.Networks.Store.ConfigurationsAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).FirstOrDefault(c => c.Id == id)
            ?? throw new NetworkCallException(404, Failed, $"There is no trace configuration {GlobalIds.Braced(id)}.");
        RequireTheirs(call, there);
        await SaveConfigurationAsync(call, there, first: false).ConfigureAwait(false);
        return Done();
    }

    private static void RequireTheirs(Call call, TraceConfigurationRecord one)
    {
        if (!Owns(call) && one.Creator != call.Caller.Principal.Name)
        {
            throw new NetworkCallException(403, Failed, $"Only {one.Creator}, the service's owner or an administrator changes '{one.Name}'.");
        }
    }

    private static async Task SaveConfigurationAsync(Call call, TraceConfigurationRecord record, bool first)
    {
        string? name = first ? await call.NeededAsync("name").ConfigureAwait(false) : await call.AskedAsync("name").ConfigureAwait(false);
        string? type = first ? await call.NeededAsync("traceType").ConfigureAwait(false) : await call.AskedAsync("traceType").ConfigureAwait(false);
        string? configuration = await call.AskedAsync("traceConfiguration").ConfigureAwait(false);

        if (first && configuration is null)
        {
            throw new NetworkCallException(400, Missing, "A required parameter is missing: 'traceConfiguration'.");
        }

        if (name is not null)
        {
            record = record with
            {
                Name = name.Trim() is { Length: > 0 and <= 128 } said ? said : throw new NetworkCallException(400, Failed, "'name' has 1 to 128 characters."),
            };
        }

        if (await call.AskedAsync("description").ConfigureAwait(false) is { } description)
        {
            record = record with { Description = description.Length <= 2000 ? description : throw new NetworkCallException(400, Failed, "'description' has at most 2,000 characters.") };
        }

        if (type is not null || configuration is not null)
        {
            type ??= record.TraceType;
            JsonElement? sent = configuration is null ? null : await call.JsonAsync("traceConfiguration").ConfigureAwait(false);
            string kept = configuration is null ? record.Configuration : sent?.GetRawText() ?? "{}";
            using JsonDocument read = JsonDocument.Parse(kept);
            TraceConfiguration how = TraceConfiguration.Read(read.RootElement);
            TraceType kind = TraceConfiguration.TypeOf(type);
            record = record with
            {
                TraceType = Said(kind), Configuration = kept,

                // How many starting points a map asks its reader for: none where the subnetwork is named, two ends for a path.
                StartingPoints = kind is TraceType.Subnetwork or TraceType.SubnetworkController && how.Subnetwork is not null ? "none"
                    : kind is TraceType.ShortestPath or TraceType.Path or TraceType.Loops ? "many" : "one",
            };
        }

        if (await call.JsonAsync("resultTypes").ConfigureAwait(false) is { } results)
        {
            _ = ResultsOf(results);
            record = record with { ResultTypes = results.GetRawText() };
        }

        if (await call.AskedAsync("tags").ConfigureAwait(false) is { } tags)
        {
            record = record with { Tags = Words(tags) };
        }

        if (!await call.Networks.Store.SaveConfigurationAsync(call.Service.Id, record, call.Cancellation).ConfigureAwait(false))
        {
            throw new NetworkCallException(409, Failed, $"Another trace configuration is called '{record.Name}'.");
        }

        await AuditAsync(call, first ? "traceConfiguration.create" : "traceConfiguration.alter", new { record.Name }).ConfigureAwait(false);
    }

    private static string Said(TraceType kind) => char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..];

    private static async Task<JsonNode> DeleteConfigurationsAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        Guid[] ids = [.. Words(await call.NeededAsync("globalIds").ConfigureAwait(false)).Select(IdOf)];
        TraceConfigurationRecord[] there = [.. (await call.Networks.Store.ConfigurationsAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).Where(c => ids.Contains(c.Id))];

        if (there.Length < ids.Distinct().Count())
        {
            throw new NetworkCallException(404, Failed, $"There is no trace configuration {GlobalIds.Braced(ids.First(i => there.All(t => t.Id != i)))}. Nothing was deleted.");
        }

        foreach (TraceConfigurationRecord one in there)
        {
            RequireTheirs(call, one);
        }

        await call.Networks.Store.DeleteConfigurationsAsync(call.Service.Id, ids, call.Cancellation).ConfigureAwait(false);
        await AuditAsync(call, "traceConfiguration.delete", new { names = there.Select(t => t.Name) }).ConfigureAwait(false);
        return Done();
    }
}
