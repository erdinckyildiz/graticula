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
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <summary>
/// <c>MapServer/exts/LRServer</c> of a hosted service that has a linear referencing system — ADR-378: what its layers are, the edits of
/// its routes and events, and the questions about them, as Esri's public REST reference describes them.
/// </summary>
internal static partial class LinearReferencingEndpoints
{
    /// <summary>The name of the extension.</summary>
    public const string Face = "LRServer";

    private const double Resolution = 0.0001;

    /// <summary>The request, its system and what every operation asks of them.</summary>
    private sealed record Call(HttpContext Context, RequestPrincipal Caller, LinearReferencing Systems, LrsInVersion Lrs, CancellationToken Cancellation)
        : ExtensionCall(Context, Caller, Lrs.Service, LinearReferencingEndpoints.Face, Cancellation)
    {
        public LrsDefinition Definition => Lrs.Definition;

        /// <summary>Who asks, as rows and locks say it.</summary>
        public string User => Caller.Principal.IsAnonymous ? "anonymous" : Caller.QualifiedName;

        /// <summary>The network of a layer that must be one.</summary>
        public LrsNetwork Network(int layerId) => Definition.NetworkOf(layerId) ?? throw new ExtensionCallException(400, Failed, NotOne(layerId, "a network layer", Definition.Networks.Select(n => n.LayerId)));

        /// <summary>The events of a layer that must have them.</summary>
        public LrsEvent Events(int layerId) => Definition.EventsOf(layerId) ?? throw new ExtensionCallException(400, Failed, NotOne(layerId, "an event layer", Definition.Events.Select(e => e.LayerId)));

        private string NotOne(int layerId, string what, IEnumerable<int> those)
        {
            string list = string.Join(", ", those.Select(id => $"{id} ({Service.LayerOrTable(id)?.DisplayName})"));
            return $"Layer {layerId} is not {what} of the linear referencing system. {(list.Length == 0 ? "It has none." : "Those are " + list + ".")}";
        }

        /// <summary>Text that says a moment: milliseconds, or a date.</summary>
        public async Task<DateTimeOffset?> MomentAsync(string name) => await AskedAsync(name).ConfigureAwait(false) is not { } said || said.Trim() is "null" ? null : MomentOf(said, name);

        /// <summary>A number, or null when it was not sent.</summary>
        public async Task<double?> NumberAsync(string name) => await AskedAsync(name).ConfigureAwait(false) is not { } said || said.Trim() is "null" ? null
            : double.TryParse(said, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n
            : throw new ExtensionCallException(400, Failed, $"'{name}' is a number.");

        /// <summary>A list of JSON objects that must be there.</summary>
        public async Task<JsonElement[]> ListAsync(string name)
        {
            JsonElement? sent = await JsonAsync(name).ConfigureAwait(false);
            return sent is { ValueKind: JsonValueKind.Array } list && list.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Object) ? [.. list.EnumerateArray()]
                : throw new ExtensionCallException(400, sent is null ? Missing : Failed, $"'{name}' is required: a list of objects.");
        }
    }

    private static DateTimeOffset MomentOf(string said, string name)
    {
        if (long.TryParse(said, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ms))
        {
            // The last moment ArcGIS can say is the year 9999; anything outside it is not a date.
            return ms >= -62_135_596_800_000 && ms <= 253_402_300_799_999 ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                : throw new ExtensionCallException(400, Failed, $"'{name}' is no date.");
        }

        return DateTimeOffset.TryParse(said.Trim('"'), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
            ? at : throw new ExtensionCallException(400, Failed, $"'{name}' is a date, in milliseconds since 1970-01-01 UTC.");
    }

    /// <summary>Maps the routes under one prefix.</summary>
    /// <param name="app">The application.</param>
    /// <param name="prefix"><c>/rest/services</c>, with or without a folder.</param>
    public static void Map(IEndpointRouteBuilder app, string prefix)
    {
        ArgumentNullException.ThrowIfNull(app);

        void Route(string path, string[] methods, Func<Call, Task<JsonNode>> does) =>
            app.MapMethods($"{prefix}/{{serviceName}}/MapServer/exts/{Face}{path}", methods, (HttpContext context, string serviceName, CancellationToken cancellation) =>
                    AnswerAsync(context, serviceName, does, cancellation))
                .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();

        int IdOf(Call call) => int.Parse((string)call.Context.Request.RouteValues["layerId"]!, CultureInfo.InvariantCulture);

        Route(string.Empty, GetOrPost, RootAsync);
        Route("/layers", GetOrPost, LayersAsync);

        foreach ((string group, Func<LrsDefinition, IEnumerable<int>> which) in Groups)
        {
            Route($"/{group}/{{layerId:int}}", GetOrPost, call => which(call.Definition).Concat(group == NonLrs ? Others(call) : []).Contains(IdOf(call))
                ? DocumentAsync(call, group, IdOf(call)) : throw new ExtensionCallException(404, Failed, $"There is no layer {IdOf(call)} in {group}."));
        }

        Route("/applyEdits", OnlyPost, ApplyEditsAsync);
        Route("/queryEditLog", GetOrPost, QueryEditLogAsync);
        Route("/locks", GetOrPost, LocksAsync);
        Route("/locks/query", GetOrPost, QueryLocksAsync);
        Route("/locks/acquire", OnlyPost, AcquireLocksAsync);
        Route("/locks/release", OnlyPost, ReleaseLocksAsync);
        Route("/getCalibrationConfiguration", GetOrPost, call => HabitAsync(call, calibration: true));
        Route("/setCalibrationConfiguration", OnlyPost, call => SetHabitAsync(call, "calibrationConfiguration"));
        Route("/getCartoRealignConfiguration", GetOrPost, call => HabitAsync(call, calibration: false));
        Route("/setCartoRealignConfiguration", OnlyPost, call => SetHabitAsync(call, "cartoRealignConfiguration"));
        Route("/createVersion", OnlyPost, call => ThroughVersionsAsync(call, "create"));
        Route("/deleteVersion", OnlyPost, call => ThroughVersionsAsync(call, "delete"));
        Route("/reconcileVersion", OnlyPost, call => ThroughVersionsAsync(call, "reconcile"));

        foreach ((string path, bool writes, Func<Call, int, Task<JsonNode>> does) in Operations)
        {
            Route(path, writes ? OnlyPost : GetOrPost, call => does(call, call.Context.Request.RouteValues.ContainsKey("layerId") ? IdOf(call) : -1));
        }

        app.MapMethods($"{prefix}/{{serviceName}}/MapServer/exts/{Face}/jobs/{{jobId:guid}}", GetOrPost,
                (HttpContext context, string serviceName, Guid jobId, CancellationToken cancellation) =>
                    AnswerAsync(context, serviceName, call => Task.FromResult(
                        Jobs.TryGetValue(jobId, out (Guid Service, DateTimeOffset At, JsonObject Status) job) && job.Service == call.Service.Id
                            ? job.Status.DeepClone() : throw new ExtensionCallException(404, Failed, "There is no such job. Jobs are kept for an hour.")), cancellation))
            .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapGet($"{prefix}/{{serviceName}}/MapServer/exts/{Face}/files/{{fileId:guid}}/{{name}}",
                (HttpContext context, string serviceName, Guid fileId, CancellationToken cancellation) => FileAsync(context, serviceName, fileId, cancellation))
            .Governed(SharingGovernedExtensions.ByService);
    }

    private const string NonLrs = "nonLRSLayers";

    private static readonly (string Group, Func<LrsDefinition, IEnumerable<int>> Which)[] Groups =
    [
        ("networkLayers", d => d.Networks.Select(n => n.LayerId)),
        ("calibrationPointLayers", d => [d.CalibrationLayerId]),
        ("eventLayers", d => d.Events.Select(e => e.LayerId)),
        ("centerlineLayers", d => [d.CenterlineLayerId]),
        ("intersectionLayers", d => d.Intersections.Select(i => i.LayerId)),
        (NonLrs, _ => []),
        ("redlineLayers", d => [d.RedlineLayerId]),
        ("CenterlineSequenceTables", d => [d.SequenceTableId]),
    ];

    private static IEnumerable<int> Others(Call call) =>
        call.Service.LayersAndTables.Where(l => !l.IsTable && !call.Definition.Layers.Contains(l.LayerIndex)).Select(l => l.LayerIndex);

    // ------------------------------------------------------------------------------------------------ every request

    private static async Task<Call?> OpenAsync(HttpContext context, string serviceName, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;

        if (await ServiceLookup.FeatureServiceAsync(context, services.GetRequiredService<CatalogFallback>(), serviceName, cancellation).ConfigureAwait(false) is not { } service)
        {
            return null;
        }

        context.Response.Headers.CacheControl = "no-store";
        LinearReferencing systems = services.GetRequiredService<LinearReferencing>();
        LrsInVersion lrs = await systems.OfAsync(service, cancellation).ConfigureAwait(false)
            ?? throw new ExtensionCallException(404, Failed, $"'{service.QualifiedName}' has no linear referencing system. Its owner sets one up in Studio.");
        return new Call(context, context.Features.Get<RequestPrincipal>()!, systems, lrs, cancellation);
    }

    private static async Task AnswerAsync(HttpContext context, string serviceName, Func<Call, Task<JsonNode>> does, CancellationToken cancellation)
    {
        JsonNode answer;
        int status = 200;
        string name = serviceName;

        try
        {
            if (await OpenAsync(context, serviceName, cancellation).ConfigureAwait(false) is not { } call)
            {
                return;
            }

            name = call.Service.QualifiedName;
            answer = await does(call).ConfigureAwait(false);
        }
        catch (MissingLocksException refused)
        {
            status = 409;
            answer = Failure(409, Failed, refused.Message);
            answer["missingLocks"] = refused.Locks;
        }
        catch (Exception refused) when (Refusal(refused) is { } why)
        {
            status = why.Status;
            answer = Failure(why.Status, why.Code, refused.Message);
        }

        if (status == 200 && context.Request.Method == HttpMethods.Get && RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            await Results.Content(RestDirectory.Document(context.Request.Path, $"{name} ({Face})", answer), "text/html; charset=utf-8").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await Results.Json(answer, statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static (int Status, int Code)? Refusal(Exception e) => e switch
    {
        ExtensionCallException refused => (refused.Status, refused.Code),
        UtilityRefusedException refused => (refused.Status, Failed),
        LrsException => (400, Failed),
        _ => null,
    };

    // ------------------------------------------------------------------------------------------------ what there is

    private static string TypeOf(LrsDefinition it, int layer) =>
        it.NetworkOf(layer) is not null ? "esriLRSNetworkLayer"
        : it.EventsOf(layer) is { } events ? events.IsLine ? "esriLRSLinearEventLayer" : "esriLRSPointEventLayer"
        : it.Intersections.Any(i => i.LayerId == layer) ? "esriLRSIntersectionLayer"
        : layer == it.CenterlineLayerId ? "esriLRSCenterlineLayer"
        : layer == it.CalibrationLayerId ? "esriLRSCalibrationPointLayer"
        : layer == it.RedlineLayerId ? "esriLRSRedlineLayer"
        : layer == it.SequenceTableId ? "esriLRSCenterlineSequenceTable" : "esriNonLRSLayer";

    private static JsonObject Brief(Call call, int layer) => new()
    {
        ["id"] = layer, ["name"] = call.Service.LayerOrTable(layer)?.DisplayName, ["type"] = TypeOf(call.Definition, layer),
    };

    private static JsonArray Briefs(Call call, IEnumerable<int> layers) => new([.. layers.Select(id => (JsonNode)Brief(call, id))]);

    private static JsonObject Names(LrsDefinition it) => new() { ["id"] = it.Id.ToString("D").ToUpperInvariant(), ["name"] = it.Name };

    private static bool MayEdit(Call call) => !call.Caller.Principal.IsAnonymous
        && call.Definition.Layers.Distinct().All(id => Authorize.EditRightOf(call.Caller, call.Lrs.Layer(id)) != LayerAccess.EditRight.None);

    /// <summary>The edits that events do not follow yet. A route that was made moves no event, so it is none of them.</summary>
    private const string Behind = $"{LrsField.Processed} = 0 AND {LrsField.ActivityType} <> 1";

    private static async Task<JsonNode> RootAsync(Call call)
    {
        LrsDefinition it = call.Definition;
        JsonObject lrs = Names(it);
        lrs["description"] = it.Description;

        if (call.Service.BranchVersionedAt is not null)
        {
            JsonArray versions = [Version(BranchVersioning.DefaultName, "The default version", "esriVersionAccessPublic", null)];

            foreach (BranchVersion one in (await call.Context.RequestServices.GetRequiredService<IBranchVersionStore>().ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false))
                .Where(v => BranchVersioning.MaySee(v, call.Service, call.Caller)))
            {
                versions.Add((JsonNode)Version(one.QualifiedName, one.Description, one.Access, BranchVersioning.DefaultName));
            }

            lrs["versions"] = versions;
        }

        static JsonObject Version(string name, string description, string access, string? parent) => new()
        {
            ["name"] = name, ["description"] = description, ["access"] = access, ["parentVersion"] = parent,
        };

        bool edits = MayEdit(call);
        JsonObject root = new()
        {
            ["currentVersion"] = FeatureServerMetadataWriter.CurrentVersion, ["capabilities"] = "EventEditing,RouteEditing",
            ["networkLayers"] = Briefs(call, it.Networks.Select(n => n.LayerId)), ["eventLayers"] = Briefs(call, it.Events.Select(e => e.LayerId)),
            ["centerlineLayers"] = Briefs(call, [it.CenterlineLayerId]), ["calibrationPointLayers"] = Briefs(call, [it.CalibrationLayerId]),
            ["intersectionLayers"] = Briefs(call, it.Intersections.Select(i => i.LayerId)), ["redlineLayers"] = Briefs(call, [it.RedlineLayerId]),
            ["CenterlineSequenceTables"] = Briefs(call, [it.SequenceTableId]), [NonLrs] = Briefs(call, Others(call)), ["utilityNetworkLayers"] = new JsonArray(),
            ["editLogTableFields"] = new JsonObject
            {
                ["objectIdFieldName"] = call.Lrs.Layer(it.EditLogTableId).Definition.IntegerIdentityColumn, ["transactionIdFieldName"] = LrsField.TransactionId,
                ["transactionDateFieldName"] = LrsField.TransactionDate, ["userNameFieldName"] = LrsField.UserName, ["activityTypeFieldName"] = LrsField.ActivityType,
                ["lrsIdFieldName"] = LrsField.LrsId, ["networkIdFieldName"] = LrsField.NetworkId, ["routeIdFieldName"] = LrsField.RouteId,
                ["toRouteIdFieldName"] = LrsField.ToRouteId, ["fromDateFieldName"] = LrsField.FromDate, ["toDateFieldName"] = LrsField.ToDate,
                ["editDataFieldName"] = LrsField.EditData, ["processedFieldName"] = LrsField.Processed, ["processedTimeFieldName"] = LrsField.ProcessedTime,
                ["processedUserFieldName"] = LrsField.ProcessedUser, ["processedVersionFieldName"] = LrsField.ProcessedVersion,
            },
            ["lrs"] = new JsonArray((JsonNode)lrs),

            // Ours: what this caller may do, so that Studio offers only what would be done.
            ["userMayEdit"] = edits, ["userMayManage"] = Owns(call),
        };

        if (edits)
        {
            root["unprocessedEdits"] = await CountAsync(call.Context.RequestServices.GetRequiredService<ServiceContexts>(), call.Service, it.EditLogTableId, Behind, call.Cancellation)
                .ConfigureAwait(false);
        }

        return root;
    }

    private static async Task<JsonNode> LayersAsync(Call call)
    {
        JsonObject all = [];

        foreach ((string group, Func<LrsDefinition, IEnumerable<int>> which) in Groups)
        {
            JsonArray documents = [];

            foreach (int layer in which(call.Definition).Concat(group == NonLrs ? Others(call) : []))
            {
                documents.Add(await DocumentAsync(call, group, layer).ConfigureAwait(false));
            }

            all[group] = documents;
        }

        all["utilityNetworkLayers"] = new JsonArray();
        return all;
    }

    private static string VersionName(Call call) => BranchVersioning.Bound(call.Context)?.QualifiedName ?? BranchVersioning.DefaultName;

    private static async Task<JsonNode> DocumentAsync(Call call, string group, int id)
    {
        LrsDefinition it = call.Definition;
        PublishedLayer layer = call.Lrs.Layer(id);
        (_, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        bool versioned = call.Service.BranchVersionedAt is not null;
        JsonObject said = Brief(call, id);
        said["description"] = string.Empty;
        said["featureClassName"] = layer.Definition.Name;
        said["isDataVersioned"] = versioned;
        said["isBranchVersioned"] = versioned;
        said["versionName"] = versioned ? VersionName(call) : string.Empty;
        said["dateFormat"] = "esriLRSDateFormatStandard";

        void Put(params (string Name, JsonNode? Value)[] values)
        {
            foreach ((string name, JsonNode? value) in values)
            {
                said[name] = value;
            }
        }

        JsonObject Measured() => new()
        {
            ["wkid"] = layer.PublishedSrid, ["xyResolution"] = Resolution, ["xyTolerance"] = it.Tolerance, ["mResolution"] = Resolution, ["mTolerance"] = 0.001,
        };

        if (it.NetworkOf(id) is { } network)
        {
            bool composed = network.RouteIdFields.Count > 0;
            Put(("lrsNetworkId", network.Id), ("datasetName", network.Name), ("unitsOfMeasure", network.Unit.Esri()), ("measurePrecision", network.Precision),
                ("spatialReferenceInfo", Measured()),
                ("routeIdFields", new JsonArray([.. (composed ? network.RouteIdFields.Select(f => f.Name) : [LrsField.RouteId]).Select(f => (JsonNode)f)])),
                ("routeIdFieldsInfo", new JsonArray([.. (composed ? network.RouteIdFields : [new RouteIdField(LrsField.RouteId, 255)]).Select(f => (JsonNode)new JsonObject
                {
                    ["name"] = f.Name, ["fixedLength"] = f.Length, ["isFixedLength"] = composed && f.Length > 0, ["paddingCharacter"] = f.Padding,
                    ["paddingPlace"] = "esriLRSFieldPadding" + f.Place, ["isPaddingEnabled"] = f.Place != "None", ["isPadNullValues"] = f.PadsNull,
                    ["isNullAllowed"] = f.AllowsNull, ["allowAnyLookupValue"] = f.AnyValue, ["hasLookupTable"] = f.Lookup is not null,
                })])),
                ("routeIdSeparator", network.RouteIdSeparator), ("routeIdFieldName", LrsField.RouteId), ("compositeRouteIdFieldName", LrsField.RouteId),
                ("fromDateFieldName", LrsField.FromDate), ("toDateFieldName", LrsField.ToDate), ("routeNameFieldName", LrsField.RouteName),
                ("hasDominanceRules", network.Dominance.Count > 0), ("autoGenerateRouteId", network.MakesRouteIds && !composed), ("autoGenerateRouteName", false),
                ("supportsLines", network.SupportsLines), ("lineIdFieldName", network.SupportsLines ? LrsField.LineId : null),
                ("lineNameFieldName", network.SupportsLines ? LrsField.LineName : null), ("lineOrderFieldName", network.SupportsLines ? LrsField.LineOrder : null),
                ("isDerived", network.DerivedFrom is not null), ("gapCalibrationType", "esriGapCalibrationType" + network.Gap), ("gapCalibrationOffset", network.GapOffset),
                ("updateRouteMeasuresInCartoRealign", network.RemeasuresOnCartoRealign), ("lrs", Names(it)),
                ("eventLayers", Briefs(call, it.Events.Where(e => e.NetworkId == network.Id).Select(e => e.LayerId))),
                ("intersectionLayers", Briefs(call, it.Intersections.Where(i => i.NetworkId == network.Id).Select(i => i.LayerId))));

            if (network.DerivedFrom is { } source)
            {
                said["derivedFromNetworkId"] = source;
            }
        }
        else if (it.EventsOf(id) is { } events)
        {
            LrsNetwork parent = it.Network(events.NetworkId)!;
            bool line = events.IsLine, referent = events.ReferentUnit is not null;
            Put(("lrsNetworkId", events.NetworkId), ("datasetName", events.Name), ("unitsOfMeasure", parent.Unit.Esri()), ("measurePrecision", parent.Precision),
                ("spatialReferenceInfo", Measured()), ("eventIdFieldName", LrsField.EventId), ("routeIdFieldName", LrsField.RouteId),
                ("routeNameFieldName", events.StoresRouteName ? LrsField.RouteName : null), ("fromMeasureFieldName", events.From),
                ("toMeasureFieldName", line ? LrsField.ToMeasure : null), ("fromDateFieldName", LrsField.FromDate), ("toDateFieldName", LrsField.ToDate),
                ("locErrorFieldName", LrsField.LocError), ("canSpanRoutes", events.Spans));

            if (line)
            {
                Put(("toRouteIdFieldName", events.Spans ? LrsField.ToRouteId : null),
                    ("toRouteNameFieldName", events is { Spans: true, StoresRouteName: true } ? LrsField.ToRouteName : null));
            }

            said["hasReferentLocation"] = referent;

            if (referent)
            {
                Put(("referentOffsetUnits", events.ReferentUnit!.Value.Esri()), ("fromReferentMethodFieldName", LrsField.FromReferentMethod),
                    ("fromReferentLocationFieldName", LrsField.FromReferentLocation), ("fromReferentOffsetFieldName", LrsField.FromReferentOffset));

                if (line)
                {
                    Put(("toReferentMethodFieldName", LrsField.ToReferentMethod), ("toReferentLocationFieldName", LrsField.ToReferentLocation),
                        ("toReferentOffsetFieldName", LrsField.ToReferentOffset));
                }
            }

            if (events.HasDerived)
            {
                Put(("derivedRouteIdFieldName", LrsField.DerivedRouteId), ("derivedRouteNameFieldName", LrsField.DerivedRouteName),
                    ("derivedFromMeasureFieldName", LrsField.DerivedFromMeasure), ("derivedToMeasureFieldName", line ? LrsField.DerivedToMeasure : null));
            }

            if (events.HasStation)
            {
                Put(("stationFieldName", LrsField.Station), ("backStationFieldName", LrsField.BackStation), ("stationMeasureDecreaseFieldName", LrsField.StationDirection));
            }

            Put(("lrs", Names(it)), ("parentNetwork", Brief(call, parent.LayerId)));
        }
        else if (it.Intersections.FirstOrDefault(i => i.LayerId == id) is { } meeting)
        {
            Put(("datasetName", meeting.Name), ("routeIdFieldName", LrsField.RouteId), ("intersectionIdFieldName", LrsField.IntersectionId),
                ("intersectionNameFieldName", LrsField.IntersectionName), ("parentNetworkDescriptionFieldName", meeting.RouteField),
                ("fromDateFieldName", LrsField.FromDate), ("toDateFieldName", LrsField.ToDate), ("measureFieldName", LrsField.Measure), ("lrs", Names(it)),
                ("parentNetwork", Brief(call, it.Network(meeting.NetworkId)!.LayerId)),
                ("intersectingLayers", new JsonArray([.. meeting.With.Select(w => (JsonNode)new JsonObject
                {
                    ["featureClassName"] = call.Service.LayerOrTable(w.LayerId)?.Definition.Name, ["nameSeparator"] = w.Separator,
                })])));
        }
        else if (group == "centerlineLayers")
        {
            Put(("centerlineIdFieldName", LrsField.CenterlineId), ("lrs", Names(it)));
        }
        else if (group == "CenterlineSequenceTables")
        {
            Put(("centerlineIdFieldName", LrsField.CenterlineId), ("routeIdFieldName", LrsField.RouteId), ("fromDateFieldName", LrsField.FromDate),
                ("toDateFieldName", LrsField.ToDate), ("networkFieldName", LrsField.NetworkId), ("lrs", Names(it)));
        }
        else if (group == "calibrationPointLayers")
        {
            Put(("routeIdFieldName", LrsField.RouteId), ("networkFieldName", LrsField.NetworkId), ("fromDateFieldName", LrsField.FromDate),
                ("toDateFieldName", LrsField.ToDate), ("measureFieldName", LrsField.Measure), ("lrs", Names(it)));
        }
        else if (group == "redlineLayers")
        {
            Put(("routeIdFieldName", LrsField.RouteId), ("routeNameFieldName", LrsField.RouteName), ("fromMeasureFieldName", LrsField.FromMeasure),
                ("toMeasureFieldName", LrsField.ToMeasure), ("effectiveDateFieldName", LrsField.EffectiveDate), ("activityTypeFieldName", LrsField.ActivityType),
                ("networkFieldName", LrsField.NetworkId), ("lrs", Names(it)));
        }

        said["fields"] = new JsonArray([.. described.Fields.Select(f => (JsonNode)FieldOf(layer, described, f))]);
        return said;
    }

    /// <summary>A field by its name; ArcGIS's clients write names in capitals and small letters.</summary>
    private static FieldDescription? Named(LayerDescription described, string name) =>
        described.Fields.Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(f => (FieldDescription?)f).FirstOrDefault();

    /// <summary>A field as these documents and answers say it.</summary>
    private static JsonObject FieldOf(PublishedLayer layer, LayerDescription described, FieldDescription field)
    {
        string type = FeatureServerMetadataWriter.FieldTypeOf(layer.Definition, described, field);
        bool own = type is "esriFieldTypeOID" or "esriFieldTypeGlobalID";
        JsonObject said = new() { ["name"] = field.Name, ["type"] = type, ["alias"] = field.Label };

        if (FeatureServerMetadataWriter.LengthOf(field) is { } length)
        {
            said["length"] = length;
        }

        said["editable"] = !own && !field.Maintained;
        said["nullable"] = !own && field.Nullable;
        said["defaultValue"] = null;
        said["domain"] = field.Domain is { } domain ? JsonSerializer.SerializeToNode(FeatureServerMetadataWriter.Domain(domain)) : null;
        return said;
    }

    /// <summary>A value as ArcGIS's JSON has it.</summary>
    private static JsonNode? Said(object? value) => value switch
    {
        null => null,
        double number => double.IsFinite(number) ? number : null,
        Guid id => GlobalIds.Braced(id),
        DateTimeOffset or DateTime or DateOnly => UtilityNetworks.At(value)?.ToUnixTimeMilliseconds(),
        _ => JsonSerializer.SerializeToNode(value, value.GetType()),
    };

    private static JsonNode? Said(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------------------------------------ the log

    private static async Task<JsonNode> QueryEditLogAsync(Call call)
    {
        string? where = await call.AskedAsync("where").ConfigureAwait(false);
        int? count = await call.WholeAsync("count").ConfigureAwait(false);
        int table = call.Definition.EditLogTableId;
        IReadOnlyList<SheetRow> rows = await call.Systems.Open(call.Lrs).Sheet.ReadAsync(new LrsAsk(table, Where: Whole(where)), call.Cancellation).ConfigureAwait(false);
        return new JsonObject
        {
            ["editLogRecords"] = new JsonArray([.. rows.OrderByDescending(r => r.Moment(LrsField.TransactionDate)).ThenByDescending(r => r.ObjectId).Take(count ?? int.MaxValue)
                .Select(r => (JsonNode)new JsonObject
                {
                    ["objectId"] = r.ObjectId,
                    ["activityType"] = r.Number(LrsField.ActivityType) is { } activity ? LrsEditLog.Word((RouteActivity)(int)activity) : null,
                    ["lrsNetworkName"] = r.Number(LrsField.NetworkId) is { } network ? call.Definition.Network((int)network)?.Name : null,
                    ["routeId"] = r.Text(LrsField.RouteId), ["toRouteId"] = r.Text(LrsField.ToRouteId), ["fromDate"] = Said(LrsSheet.From(r)), ["toDate"] = Said(LrsSheet.To(r)),
                    ["editData"] = r.Text(LrsField.EditData),
                })]),
        };
    }

    /// <summary>A condition, or null for one that lets everything through.</summary>
    private static string? Whole(string? where) => string.IsNullOrWhiteSpace(where) || where.Replace(" ", string.Empty, StringComparison.Ordinal) == "1=1" ? null : where;
}
