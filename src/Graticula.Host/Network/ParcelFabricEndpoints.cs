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
using Graticula.Parcels;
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
/// <c>ParcelFabricServer</c> and <c>ValidationServer</c> on a hosted service that has a parcel fabric — ADR-371: the operations
/// on parcels, and the validation of their topology, as Esri's public REST reference describes them.
/// </summary>
internal static partial class ParcelFabricEndpoints
{
    /// <summary>The name of the extension that works on parcels.</summary>
    public const string Parcels = "ParcelFabricServer";

    /// <summary>The name of the extension that validates them.</summary>
    public const string Validation = "ValidationServer";

    private const int SquareMetres = 109404;

    /// <summary>The request, its fabric and what every operation asks of them.</summary>
    private sealed record Call(HttpContext Context, RequestPrincipal Caller, ParcelFabrics Fabrics, FabricInVersion Fabric, string Face, CancellationToken Cancellation)
        : ExtensionCall(Context, Caller, Fabric.Service, Face, Cancellation)
    {
        public ParcelDefinition Definition => Fabric.Definition;

        /// <summary>A global id that must be there.</summary>
        public async Task<Guid> GuidAsync(string name) => IdOf(await NeededAsync(name).ConfigureAwait(false), name);

        /// <summary>A number, or null when it was not sent.</summary>
        public async Task<double?> NumberAsync(string name) => await AskedAsync(name).ConfigureAwait(false) is not { } said ? null
            : double.TryParse(said, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n
            : throw new ExtensionCallException(400, Failed, $"'{name}' is a number.");

        /// <summary>A layer number that must be there.</summary>
        public async Task<int> LayerAsync(string name) => await WholeAsync(name).ConfigureAwait(false) ?? throw new ExtensionCallException(400, Missing, $"'{name}' is required.");

        /// <summary>An envelope in the layers' coordinates, or null.</summary>
        public async Task<(double XMin, double YMin, double XMax, double YMax)?> BoxAsync(string name) =>
            await JsonAsync(name).ConfigureAwait(false) is { } sent ? await ExtentAsync(this, sent, name).ConfigureAwait(false) : null;

        /// <summary>Features named by layer and global id: the first of the parameters that was sent.</summary>
        public async Task<ParcelRef[]> FeaturesAsync(params string[] names)
        {
            foreach (string name in names)
            {
                if (await JsonAsync(name).ConfigureAwait(false) is { } sent)
                {
                    JsonElement[] all = sent.ValueKind == JsonValueKind.Array ? [.. sent.EnumerateArray()] : [sent];
                    return [.. all.Select(one =>
                        one.ValueKind == JsonValueKind.Object && one.TryGetProperty("id", out JsonElement id) && one.TryGetProperty("layerId", out JsonElement layer)
                            && int.TryParse(layer.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int at)
                                ? new ParcelRef(at, IdOf(id.ToString(), name))
                                : throw new ExtensionCallException(400, Failed, $"'{name}' is a list of features, each {{\"id\": \"{{global id}}\", \"layerId\": number}}."))];
                }
            }

            return [];
        }

        /// <summary>The features of a parameter that must be there.</summary>
        public async Task<ParcelRef[]> NeededFeaturesAsync(params string[] names) =>
            await FeaturesAsync(names).ConfigureAwait(false) is { Length: > 0 } sent ? sent : throw new ExtensionCallException(400, Missing, $"'{names[0]}' is required.");
    }

    private static Guid IdOf(string said, string name) => Guid.TryParse(said.Trim().Trim('"'), out Guid id) ? id
        : throw new ExtensionCallException(400, Failed, $"'{said}' in '{name}' is not a GUID.");

    /// <summary>Maps the routes under one prefix.</summary>
    /// <param name="app">The application.</param>
    /// <param name="prefix"><c>/rest/services</c>, with or without a folder.</param>
    public static void Map(IEndpointRouteBuilder app, string prefix)
    {
        ArgumentNullException.ThrowIfNull(app);

        void Route(string face, string path, string[] methods, Func<Call, Task<JsonNode>> does) =>
            app.MapMethods($"{prefix}/{{serviceName}}/{face}{path}", methods, (HttpContext context, string serviceName, CancellationToken cancellation) =>
                    AnswerAsync(context, serviceName, face, does, cancellation))
                .Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();

        Route(Parcels, string.Empty, GetOrPost, RootAsync);
        Route(Validation, string.Empty, GetOrPost, RootAsync);
        Route(Validation, "/evaluate", OnlyPost, call => LaterAsync(call, EvaluateAsync));

        foreach ((string path, Func<Call, Task<JsonObject>> does) in ((string, Func<Call, Task<JsonObject>>)[])
        [
            ("build", BuildAsync), ("createSeeds", CreateSeedsAsync), ("reconstructFromSeeds", ReconstructAsync), ("shrinkToSeed", ShrinkAsync),
            ("merge", MergeAsync), ("clip", ClipAsync), ("divide", DivideAsync), ("duplicateParcels", DuplicateAsync), ("changeParcelType", ChangeTypeAsync),
            ("deleteParcels", DeleteAsync), ("copyLinesToParcelType", CopyLinesAsync), ("transferParcel", TransferAsync),
            ("assignFeaturesToRecord", AssignAsync), ("reassignFeaturesToRecord", ReassignAsync), ("updateParcelHistory", HistoryAsync),
            ("mergeParcelPoints", MergePointsAsync), ("setParcelLineLabelPosition", LabelsAsync),
            ("analyzeByLeastSquaresAdjustment", AnalyzeAsync), ("applyLeastSquaresAdjustment", ApplyAsync),
        ])
        {
            Route(Parcels, "/" + path, OnlyPost, call => LaterAsync(call, does));
        }

        foreach (string face in (string[])[Parcels, Validation])
        {
            app.MapMethods($"{prefix}/{{serviceName}}/{face}/jobs/{{jobId:guid}}", GetOrPost,
                    (HttpContext context, string serviceName, Guid jobId, CancellationToken cancellation) =>
                        AnswerAsync(context, serviceName, face, call => Task.FromResult(
                            Jobs.TryGetValue(jobId, out (Guid Service, DateTimeOffset At, JsonObject Status) job) && job.Service == call.Service.Id
                                ? job.Status.DeepClone() : throw new ExtensionCallException(404, Failed, "There is no such job. Jobs are kept for an hour.")),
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
            ParcelFabrics fabrics = services.GetRequiredService<ParcelFabrics>();
            FabricInVersion fabric = await fabrics.OfAsync(service, cancellation).ConfigureAwait(false)
                ?? throw new ExtensionCallException(404, Failed, $"'{service.QualifiedName}' has no parcel fabric. Its owner sets one up in Studio.");
            fabric = fabric with { VersionModified = BranchVersioning.Bound(context)?.Modified };
            answer = await does(new Call(context, context.Features.Get<RequestPrincipal>()!, fabrics, fabric, face, cancellation)).ConfigureAwait(false);
        }
        catch (ExtensionCallException refused)
        {
            status = refused.Status;
            answer = Failure(refused.Status, refused.Code, refused.Message);
        }
        catch (UtilityRefusedException refused)
        {
            status = refused.Status;
            answer = Failure(refused.Status, Failed, refused.Message);
        }
        catch (ParcelException refused)
        {
            status = 400;
            answer = Failure(400, Failed, refused.Message);
        }

        if (status == 200 && context.Request.Method == HttpMethods.Get
            && RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            await Results.Content(
                RestDirectory.Document(context.Request.Path, $"{service.QualifiedName} ({face})", answer), "text/html; charset=utf-8")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await Results.Json(answer, statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static bool MayEdit(Call call) => !call.Caller.Principal.IsAnonymous
        && call.Definition.FeatureLayers.Append(call.Definition.RecordsLayerId).Distinct().All(id => Authorize.EditRightOf(call.Caller, call.Fabric.Layer(id)) != LayerAccess.EditRight.None);

    /// <summary>Whether the caller may write every layer of the fabric: an operation changes parcels, lines, points and records together.</summary>
    private static async Task RequireEditorAsync(Call call)
    {
        if (call.Caller.Principal.IsAnonymous)
        {
            throw new ExtensionCallException(401, Failed, "Sign in to change a parcel fabric.");
        }

        if (!MayEdit(call))
        {
            throw new ExtensionCallException(403, Failed,
                $"An operation on parcels changes the parcels, lines, points and records of '{call.Service.QualifiedName}' together, and you may not edit all of them.");
        }

        if (await BranchVersioning.EditRefusalAsync(call.Context, call.Fabric.Layer(call.Definition.PointsLayerId), call.Cancellation).ConfigureAwait(false) is { } refused)
        {
            throw new ExtensionCallException(refused.Status, Failed, refused.Message);
        }
    }

    private static Task<JsonNode> RootAsync(Call call)
    {
        bool parcels = call.Face == Parcels;
        JsonObject root = new() { ["name"] = parcels ? "Parcel Fabric Server" : "Validation Server", ["type"] = "Map Server Extension" };

        if (parcels)
        {
            root["ParcelFabricLayers"] = 1;
        }

        // Ours: what this caller may do, so that Studio offers only what would be done.
        root["userMayEdit"] = MayEdit(call);
        root["userMayManage"] = Owns(call);
        return Task.FromResult<JsonNode>(root);
    }

    /// <summary>Does an operation and answers what it wrote.</summary>
    private static async Task<JsonObject> DoAsync<T>(
        Call call, string what, ParcelReach reach, Func<ParcelEditor, Task<T>> does, Action<JsonObject, T>? say = null, bool writes = true)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        EditNotes notes = Notes(call, outSr);
        (T done, DateTimeOffset moment) = await call.Fabrics.EditAsync(call.Fabric, reach, does, notes, call.Cancellation, writes).ConfigureAwait(false);
        JsonObject answer = Done(moment);
        Say(answer, notes, outSr ?? call.Fabric.Layer(call.Definition.PointsLayerId).PublishedSrid);
        say?.Invoke(answer, done);

        if (writes)
        {
            await AdminEndpoints.AuditAsync(call.Context, call.Context.RequestServices.GetRequiredService<IAuditLog>(), $"parcels.{what}", call.Service.Name,
                AdminEndpoints.Detail(new { folder = call.Service.Folder, version = BranchVersioning.Bound(call.Context)?.QualifiedName, features = reach.Features.Count, records = reach.Records }),
                succeeded: true, call.Cancellation).ConfigureAwait(false);
        }

        return answer;
    }

    private static Task<JsonObject> DoAsync(Call call, string what, ParcelReach reach, Action<ParcelEditor> does) =>
        DoAsync(call, what, reach, editor =>
        {
            does(editor);
            return Task.FromResult(true);
        });

    // ------------------------------------------------------------------------------------------------ parameters

    /// <summary>The unit of area by the code ArcGIS gives it; square metres where it was not sent.</summary>
    private static async Task<int> UnitAsync(Call call)
    {
        // One of ArcGIS's own examples spells it so.
        int unit = await call.WholeAsync("defaultAreaUnit").ConfigureAwait(false) ?? await call.WholeAsync("desfaultAreaUnit").ConfigureAwait(false) ?? SquareMetres;
        return ParcelMeasures.AreaUnits.ContainsKey(unit) ? unit
            : throw new ExtensionCallException(400, Failed, $"{unit} is not a unit of area. The codes are those of ArcGIS's PF_AreaUnits domain, such as 109404 for square metres and 109405 for square feet.");
    }

    /// <summary>The values of <c>attributeOverrides</c>, as the fields of the layer they are for hold them.</summary>
    private static async Task<Dictionary<string, object?>> OverridesAsync(Call call, int layerId)
    {
        Dictionary<string, object?> all = new(StringComparer.OrdinalIgnoreCase);

        if (await call.JsonAsync("attributeOverrides").ConfigureAwait(false) is not { } sent)
        {
            return all;
        }

        if (sent.ValueKind != JsonValueKind.Object || !sent.TryGetProperty("propertySetItems", out JsonElement items) || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() % 2 != 0)
        {
            throw new ExtensionCallException(400, Failed, "'attributeOverrides' is {\"type\": \"PropertySet\", \"propertySetItems\": [field, value, field, value, …]}.");
        }

        PublishedLayer layer = call.Fabric.Layer(layerId);
        (_, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        JsonElement[] pairs = [.. items.EnumerateArray()];

        for (int i = 0; i < pairs.Length; i += 2)
        {
            string name = pairs[i].ToString();
            FieldDescription field = described.Fields.Select(f => (FieldDescription?)f).FirstOrDefault(f => f!.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ExtensionCallException(400, Failed, $"'{layer.DisplayName}' has no field called '{name}'.");

            if (field.Name.Equals(layer.Definition.IdentityColumn, StringComparison.OrdinalIgnoreCase) || field.Name.Equals(GlobalIds.FieldOf(described.Fields), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            all[field.Name] = Value(field, pairs[i + 1]);
        }

        return all;
    }

    private static object? Value(FieldDescription field, JsonElement said)
    {
        try
        {
            return said.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : field.Type switch
            {
                FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger => long.Parse(said.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture),
                FieldType.Single or FieldType.Double => double.Parse(said.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture),
                FieldType.Date => DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(said.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture)),
                FieldType.Guid => Guid.Parse(said.ToString()),
                FieldType.Boolean => said.ToString() is "1" or "True" or "true",
                _ => said.ToString(),
            };
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            throw new ExtensionCallException(400, Failed, $"'{said}' is not a value of the field '{field.Name}'.");
        }
    }

    /// <summary>The subtype a request asks for the parcels it makes, as a value of the field that holds it; nothing for 0, which is no subtype.</summary>
    private static async Task SubtypeAsync(Call call, int layerId, Dictionary<string, object?> values)
    {
        if (await call.WholeAsync("targetParcelSubtype").ConfigureAwait(false) is not { } code || code == 0)
        {
            return;
        }

        PublishedLayer layer = call.Fabric.Layer(layerId);
        (_, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        string field = described.Subtypes?.Field ?? throw new ExtensionCallException(400, Failed, $"'{layer.DisplayName}' has no subtypes. Send targetParcelSubtype 0.");
        values.TryAdd(field, code);
    }

    /// <summary>A type of parcel that must be one, before anything is asked of its layer.</summary>
    private static async Task<int> TypeAsync(Call call, string name = "targetParcelType")
    {
        int id = await call.LayerAsync(name).ConfigureAwait(false);
        return call.Definition.OfPolygons(id) is not null ? id
            : throw new ExtensionCallException(400, Failed,
                $"Layer {id} is not a parcel type. The types are {string.Join(", ", call.Definition.Types.Select(t => $"{t.PolygonLayerId} ({t.Name})"))}.");
    }

    // ------------------------------------------------------------------------------------------------ building

    private static async Task<JsonObject> BuildAsync(Call call)
    {
        (double, double, double, double)? extent = await call.BoxAsync("buildExtent").ConfigureAwait(false);
        Guid? record = await call.AskedAsync("record").ConfigureAwait(false) is { } said ? IdOf(said, "record") : null;
        return await DoAsync(call, "build",
            new ParcelReach { Extent = extent, Whose = record is { } one ? [one] : [], All = extent is null && record is null },
            editor => Task.FromResult(editor.Build(record, extent)), (answer, built) => answer["builtParcelCount"] = built).ConfigureAwait(false);
    }

    private static async Task<JsonObject> CreateSeedsAsync(Call call)
    {
        (double, double, double, double)? extent = await call.BoxAsync("extent").ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        return await DoAsync(call, "createSeeds", new ParcelReach { Whose = [record] },
            editor => Task.FromResult(editor.CreateSeeds(record, extent).Count), (answer, made) => answer["seedCount"] = made).ConfigureAwait(false);
    }

    private static async Task<JsonObject> ReconstructAsync(Call call)
    {
        (double, double, double, double) extent = await call.BoxAsync("extent").ConfigureAwait(false) ?? throw new ExtensionCallException(400, Missing, "'extent' is required.");
        return await DoAsync(call, "reconstructFromSeeds", new ParcelReach { Extent = extent },
            editor => Task.FromResult(editor.Reconstruct(extent)), (answer, made) => answer["reconstructedParcelCount"] = made).ConfigureAwait(false);
    }

    private static async Task<JsonObject> ShrinkAsync(Call call)
    {
        // The reference names the parameter 'parcelFeatures', and its example sends 'parcels'.
        ParcelRef[] parcels = await call.NeededFeaturesAsync("parcelFeatures", "parcels").ConfigureAwait(false);
        return await DoAsync(call, "shrinkToSeed", new ParcelReach { Features = parcels }, editor => editor.ShrinkToSeed(parcels)).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ parcels of parcels

    private static async Task<JsonObject> MergeAsync(Call call)
    {
        ParcelRef[] parents = await call.NeededFeaturesAsync("parentParcels").ConfigureAwait(false);
        ParcelRef[] into = await call.FeaturesAsync("mergeInto").ConfigureAwait(false);
        int type = await TypeAsync(call).ConfigureAwait(false), unit = await UnitAsync(call).ConfigureAwait(false);
        Guid record = into.Length > 0 && await call.AskedAsync("record").ConfigureAwait(false) is null ? Guid.Empty : await call.GuidAsync("record").ConfigureAwait(false);
        Dictionary<string, object?> values = await OverridesAsync(call, type).ConfigureAwait(false);

        if (into.Length > 1)
        {
            throw new ExtensionCallException(400, Failed, "'mergeInto' is one parcel.");
        }

        return await DoAsync(call, "merge", new ParcelReach { Features = [.. parents, .. into], Records = [record] },
            editor => editor.Merge(parents, record, type, into.Length > 0 ? into[0] : null, unit, values)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> ClipAsync(Call call)
    {
        ParcelRef[] parents = await call.NeededFeaturesAsync("parentParcels").ConfigureAwait(false);
        ParcelRef[] clipping = await call.FeaturesAsync("clippingParcels").ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        string said = await call.NeededAsync("clipOption").ConfigureAwait(false);
        int unit = await UnitAsync(call).ConfigureAwait(false);

        if (!Enum.TryParse(said, ignoreCase: true, out ParcelClip how) || !Enum.IsDefined(how) || int.TryParse(said, out _))
        {
            throw new ExtensionCallException(400, Failed, $"'clipOption' is {string.Join(", ", Enum.GetNames<ParcelClip>())}, not '{said}'.");
        }

        Geometry? area = clipping.Length > 0 ? null : await AreaAsync(call, "clippingGeometry").ConfigureAwait(false);

        if (clipping.Length == 0 && area is null)
        {
            throw new ExtensionCallException(400, Missing, "Send 'clippingParcels', or a 'clippingGeometry'.");
        }

        return await DoAsync(call, "clip", new ParcelReach { Features = [.. parents, .. clipping], Records = [record] },
            editor => editor.Clip(parents, record, clipping, area, how, unit)).ConfigureAwait(false);
    }

    /// <summary>A polygon, or a list of them, in the layers' coordinates.</summary>
    private static async Task<Geometry?> AreaAsync(Call call, string name)
    {
        if (await call.JsonAsync(name).ConfigureAwait(false) is not { } sent)
        {
            return null;
        }

        List<Polygon> parts = [];

        foreach (JsonElement one in sent.ValueKind == JsonValueKind.Array ? [.. sent.EnumerateArray()] : (JsonElement[])[sent])
        {
            if (!ArcGisGeometryReader.TryReadForEdit(one, call.Fabric.Srid, out Geometry? shape, out int? from, out string? error))
            {
                throw new ExtensionCallException(400, Failed, $"'{name}' could not be read: {error}");
            }

            if (from is { } other && shape is not null)
            {
                shape = (await call.Context.RequestServices.GetRequiredService<IProjector>().ProjectAsync([shape], other, call.Fabric.Srid, call.Cancellation).ConfigureAwait(false)).Projected[0];
            }

            parts.AddRange(shape switch
            {
                Polygon p => [p],
                MultiPolygon m => m.Parts,
                _ => throw new ExtensionCallException(400, Failed, $"'{name}' is a polygon."),
            });
        }

        return new MultiPolygon([.. parts]);
    }

    private static async Task<JsonObject> DivideAsync(Call call)
    {
        Guid id = await call.GuidAsync("divideParcelGuid").ConfigureAwait(false), record = await call.GuidAsync("record").ConfigureAwait(false);
        int type = await TypeAsync(call, "divideParcelType").ConfigureAwait(false), unit = await UnitAsync(call).ConfigureAwait(false);
        string said = await call.NeededAsync("divideOption").ConfigureAwait(false);

        if (!Enum.TryParse(said, ignoreCase: true, out ParcelDivision how) || !Enum.IsDefined(how) || int.TryParse(said, out _))
        {
            throw new ExtensionCallException(400, Failed, $"'divideOption' is {string.Join(", ", Enum.GetNames<ParcelDivision>())}, not '{said}'.");
        }

        // The reference writes dividePartAreaOrWidth in its table and dividePartArea in an example.
        ParcelDivide asked = new(how, await call.WholeAsync("divideNumberOfParts").ConfigureAwait(false) ?? 0,
            await call.NumberAsync("dividePartAreaOrWidth").ConfigureAwait(false) ?? await call.NumberAsync("dividePartArea").ConfigureAwait(false) ?? 0,
            await call.NumberAsync("divideLineBearing").ConfigureAwait(false) ?? throw new ExtensionCallException(400, Missing, "'divideLineBearing' is required."),
            await call.YesAsync("divideLeftSide", otherwise: true).ConfigureAwait(false), await call.YesAsync("divideDistributeRemainder").ConfigureAwait(false),
            await call.NumberAsync("divideCogoLineBearing").ConfigureAwait(false), await call.YesAsync("divideAssociatedLines", otherwise: true).ConfigureAwait(false));
        return await DoAsync(call, "divide", new ParcelReach { Features = [new ParcelRef(type, id)], Records = [record] },
            editor => editor.Divide(id, type, record, asked, unit)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> DuplicateAsync(Call call)
    {
        ParcelRef[] parcels = await call.NeededFeaturesAsync("parcels").ConfigureAwait(false);
        int type = await TypeAsync(call).ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        int times = await call.WholeAsync("repeatCount").ConfigureAwait(false) ?? 1;
        string? field = await call.AskedAsync("updateField").ConfigureAwait(false);
        double start = await call.NumberAsync("startValue").ConfigureAwait(false) ?? 1, step = await call.NumberAsync("incrementValue").ConfigureAwait(false) ?? 1;
        Dictionary<string, object?> values = await OverridesAsync(call, type).ConfigureAwait(false);
        await SubtypeAsync(call, type, values).ConfigureAwait(false);

        if (field is not null)
        {
            (_, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(call.Fabric.Layer(type), call.Cancellation).ConfigureAwait(false);

            if (described.Fields.FirstOrDefault(f => f.Name.Equals(field, StringComparison.OrdinalIgnoreCase)) is not
                { Type: FieldType.Integer or FieldType.SmallInteger or FieldType.BigInteger or FieldType.Double or FieldType.Single })
            {
                throw new ExtensionCallException(400, Failed, $"'{call.Fabric.Layer(type).DisplayName}' has no field of numbers called '{field}'.");
            }
        }

        return await DoAsync(call, "duplicateParcels", new ParcelReach { Features = parcels, Records = [record] },
            editor => editor.Duplicate(parcels, type, record, times, field, start, step, values)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> ChangeTypeAsync(Call call)
    {
        ParcelRef[] parcels = await call.NeededFeaturesAsync("parcels", "parcelFeatures").ConfigureAwait(false);
        int type = await TypeAsync(call).ConfigureAwait(false);
        Dictionary<string, object?> values = [];
        await SubtypeAsync(call, type, values).ConfigureAwait(false);
        return await DoAsync(call, "changeParcelType", new ParcelReach { Features = parcels }, editor => editor.ChangeType(parcels, type, values)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> DeleteAsync(Call call)
    {
        ParcelRef[] parcels = await call.NeededFeaturesAsync("parcels", "parcelFeatures").ConfigureAwait(false);
        return await DoAsync(call, "deleteParcels", new ParcelReach { Features = parcels }, editor => editor.Delete(parcels)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> CopyLinesAsync(Call call)
    {
        ParcelRef[] parents = await call.NeededFeaturesAsync("parentParcels").ConfigureAwait(false);
        int type = await TypeAsync(call).ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        bool retire = await call.YesAsync("markParentAsHistoric").ConfigureAwait(false), lines = await call.YesAsync("useSourceLineAttributes").ConfigureAwait(false),
            polygons = await call.YesAsync("useSourcePolygonAttributes").ConfigureAwait(false);
        Dictionary<string, object?> values = await OverridesAsync(call, call.Definition.OfPolygons(type)!.LineLayerId).ConfigureAwait(false), seeds = [];
        await SubtypeAsync(call, type, seeds).ConfigureAwait(false);
        return await DoAsync(call, "copyLinesToParcelType", new ParcelReach { Features = parents, Records = [record] },
            editor => editor.CopyLines(parents, record, type, retire, lines, polygons, values, seeds)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> TransferAsync(Call call)
    {
        ParcelRef[] land = await call.NeededFeaturesAsync("transferParcelFeature").ConfigureAwait(false);
        ParcelRef[] from = await call.FeaturesAsync("sourceParcelFeatures").ConfigureAwait(false), to = await call.NeededFeaturesAsync("targetParcelFeatures").ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        int unit = await UnitAsync(call).ConfigureAwait(false);

        if (land.Length > 1)
        {
            throw new ExtensionCallException(400, Failed, "'transferParcelFeature' is one parcel.");
        }

        return await DoAsync(call, "transferParcel", new ParcelReach { Features = [.. land, .. from, .. to], Records = [record] },
            editor => editor.Transfer(land[0], from, to, record, unit)).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ records, history, labels, points

    private static async Task<JsonObject> AssignAsync(Call call)
    {
        ParcelRef[] features = await call.NeededFeaturesAsync("parcelFeatures").ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        string field = await call.NeededAsync("writeAttribute").ConfigureAwait(false);
        bool retires = field.Equals(ParcelField.RetiredByRecord, StringComparison.OrdinalIgnoreCase);

        if (!retires && !field.Equals(ParcelField.CreatedByRecord, StringComparison.OrdinalIgnoreCase))
        {
            throw new ExtensionCallException(400, Failed, $"'writeAttribute' is CreatedByRecord or RetiredByRecord, not '{field}'.");
        }

        return await DoAsync(call, "assignFeaturesToRecord", new ParcelReach { Features = features, Records = [record] },
            editor => editor.Assign(features, record, retires)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> ReassignAsync(Call call)
    {
        Guid from = await call.GuidAsync("sourceRecord").ConfigureAwait(false), to = await call.GuidAsync("targetRecord").ConfigureAwait(false);
        bool delete = await call.YesAsync("deleteSourceRecord").ConfigureAwait(false);
        return await DoAsync(call, "reassignFeaturesToRecord", new ParcelReach { Whose = [from], Records = [to] }, editor => editor.Reassign(from, to, delete)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> HistoryAsync(Call call)
    {
        ParcelRef[] features = await call.NeededFeaturesAsync("parcelFeatures").ConfigureAwait(false);
        Guid record = await call.GuidAsync("record").ConfigureAwait(false);
        _ = await call.NeededAsync("setAsHistoric").ConfigureAwait(false);
        bool historic = await call.YesAsync("setAsHistoric").ConfigureAwait(false);
        return await DoAsync(call, "updateParcelHistory", new ParcelReach { Features = features, Records = [record] },
            editor => editor.SetHistory(features, historic, record)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> LabelsAsync(Call call)
    {
        ParcelRef[] features = await call.NeededFeaturesAsync("parcelFeatures").ConfigureAwait(false);
        return await DoAsync(call, "setParcelLineLabelPosition", new ParcelReach { Features = features }, editor => editor.PlaceLabels(features)).ConfigureAwait(false);
    }

    private static async Task<JsonObject> MergePointsAsync(Call call)
    {
        int layer = call.Definition.PointsLayerId;

        if (await call.JsonAsync("points").ConfigureAwait(false) is not { ValueKind: JsonValueKind.Array } sent)
        {
            throw new ExtensionCallException(400, Missing, "'points' is required: a list of global ids.");
        }

        Guid[] points = [.. sent.EnumerateArray().Select(p => IdOf(p.ToString(), "points"))];
        Guid keep = await call.GuidAsync("preservePointGuid").ConfigureAwait(false), at = await call.GuidAsync("locationPointGuid").ConfigureAwait(false);
        bool writes = await call.YesAsync("updateFeatures", otherwise: true).ConfigureAwait(false), collapse = await call.YesAsync("removeLines").ConfigureAwait(false);
        Dictionary<string, object?> values = await OverridesAsync(call, layer).ConfigureAwait(false);
        return await DoAsync(call, "mergeParcelPoints", new ParcelReach { Features = [.. points.Append(keep).Append(at).Distinct().Select(p => new ParcelRef(layer, p))] },
            editor => Task.FromResult(editor.MergePoints(points, keep, at, collapse, values)),
            (answer, point) =>
            {
                if (!writes)
                {
                    // Nothing is written, so what is answered is the point as it would be.
                    answer["mergedPoint"] = new JsonObject
                    {
                        ["geometry"] = new JsonObject { ["x"] = ((Point)point.Shape!).X, ["y"] = ((Point)point.Shape!).Y, ["spatialReference"] = Reference(call.Fabric.Srid) },
                        ["attributes"] = new JsonObject([.. point.Values.Select(v => KeyValuePair.Create(v.Key, Said(v.Value))), KeyValuePair.Create(GlobalIds.Column, (JsonNode?)GlobalIds.Braced(point.Id))]),
                    };
                }
            }, writes).ConfigureAwait(false);
    }

    private static JsonNode? Said(object? value) => value switch
    {
        null => null,
        Guid id => GlobalIds.Braced(id),
        DateTimeOffset or DateTime => UtilityNetworks.At(value)!.Value.ToUnixTimeMilliseconds(),
        _ => JsonSerializer.SerializeToNode(value, value.GetType()),
    };

    // ------------------------------------------------------------------------------------------------ least squares

    private static async Task<JsonObject> AnalyzeAsync(Call call)
    {
        string type = await call.NeededAsync("analysisType").ConfigureAwait(false);
        bool free = type.Equals("CONSISTENCY_CHECK", StringComparison.OrdinalIgnoreCase);

        if (!free && !type.Equals("WEIGHTED_LEAST_SQUARES", StringComparison.OrdinalIgnoreCase))
        {
            throw new ExtensionCallException(400, Failed, $"'analysisType' is CONSISTENCY_CHECK or WEIGHTED_LEAST_SQUARES, not '{type}'.");
        }

        double metres = call.Definition.MetresPerUnit;
        double tolerance = await call.NumberAsync("convergenceTolerance").ConfigureAwait(false) ?? ParcelEditor.Movement / metres;

        if (tolerance <= 0)
        {
            throw new ExtensionCallException(400, Failed, "'convergenceTolerance' is more than zero, in the unit of the layers.");
        }

        ParcelRef[] features = await call.FeaturesAsync("parcelFeatures", "parcels").ConfigureAwait(false);
        return await DoAsync(call, "analyzeByLeastSquaresAdjustment", new ParcelReach { Features = features, All = features.Length == 0, Adjusts = true },
            async editor =>
            {
                ParcelSurvey survey = editor.Survey(features, free);
                return editor.Analyze(survey, await call.Fabrics.GroundAsync(call.Fabric, survey.Places, call.Cancellation).ConfigureAwait(false), tolerance * metres);
            },
            (answer, network) => answer["adjustment"] = new JsonObject
            {
                // Ours: ArcGIS writes these to a report of its own.
                ["points"] = network.Stations.Count, ["measurements"] = network.Measurements, ["unknowns"] = network.Unknowns, ["degreesOfFreedom"] = network.Freedom,
                ["sigmaZero"] = network.Sigma, ["iterations"] = network.Rounds, ["largestLastShift"] = network.Last / metres, ["outliers"] = network.Observations.Count(o => o.IsOutlier),
            }).ConfigureAwait(false);
    }

    private static async Task<JsonObject> ApplyAsync(Call call)
    {
        double tolerance = await call.NumberAsync("movementTolerance").ConfigureAwait(false) ?? ParcelEditor.Movement / call.Definition.MetresPerUnit;
        bool attributes = await call.YesAsync("updateAttributes").ConfigureAwait(false);

        if (tolerance < 0)
        {
            throw new ExtensionCallException(400, Failed, "'movementTolerance' is not less than zero.");
        }

        return await DoAsync(call, "applyLeastSquaresAdjustment", new ParcelReach { Applies = true }, editor => Task.FromResult(editor.Apply(tolerance, attributes)),
            (answer, applied) =>
            {
                answer["movedPointCount"] = applied.Moved;
                answer["unmovedPointCount"] = applied.Stayed;
                answer["fixedPointCount"] = applied.Held;
            }).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ validating

    private static async Task<JsonObject> EvaluateAsync(Call call)
    {
        string[] types = [.. (await call.NeededAsync("evaluationType").ConfigureAwait(false)).Trim().Trim('[', ']')
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.Trim('"', '\'', ' '))];

        if (types.FirstOrDefault(t => t is not ("validationRules" or "calculationRules" or "topologyRules")) is { } odd)
        {
            throw new ExtensionCallException(400, Failed, $"'{odd}' is not a type of evaluation. They are validationRules, calculationRules and topologyRules.");
        }

        if (!types.Contains("topologyRules"))
        {
            throw new ExtensionCallException(400, Failed, "The layers have no attribute rules to evaluate. Send evaluationType [\"topologyRules\"] to validate the parcel fabric.");
        }

        await RequireEditorAsync(call).ConfigureAwait(false);
        Envelope? area = await call.BoxAsync("evaluationArea").ConfigureAwait(false) is { } box ? new Envelope(box.XMin, box.YMin, box.XMax, box.YMax) : null;
        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        EditNotes notes = Notes(call, outSr);
        ParcelValidation done = await call.Fabrics.ValidateAsync(call.Fabric, area, notes, call.Cancellation).ConfigureAwait(false);
        JsonObject answer = Done(done.Moment);
        Say(answer, notes, outSr ?? call.Fabric.Layer(call.Definition.PointsLayerId).PublishedSrid);
        answer["evaluationStatistics"] = new JsonObject
        {
            ["rowsEvaluated"] = done.Rows, ["elapsedTimeInSec"] = Math.Round(done.Seconds, 3), ["errorsIdentified"] = done.Errors, ["errorsCleaned"] = done.Cleaned,
        };
        answer["errorsIdentified"] = done.Errors;
        answer["dirtyAreaCount"] = done.Left;

        if (done.Area is { } validated)
        {
            answer["validatedArea"] = new JsonObject
            {
                ["xmin"] = validated.MinX, ["ymin"] = validated.MinY, ["xmax"] = validated.MaxX, ["ymax"] = validated.MaxY, ["spatialReference"] = Reference(call.Fabric.Srid),
            };
        }

        await AdminEndpoints.AuditAsync(call.Context, call.Context.RequestServices.GetRequiredService<IAuditLog>(), "parcels.evaluate", call.Service.Name,
            AdminEndpoints.Detail(new { folder = call.Service.Folder, version = BranchVersioning.Bound(call.Context)?.QualifiedName, rows = done.Rows, errors = done.Errors }),
            succeeded: true, call.Cancellation).ConfigureAwait(false);
        return answer;
    }
}
