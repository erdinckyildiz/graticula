using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Linear;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <content>Edits of routes, events, calibration points and centerlines.</content>
internal static partial class LinearReferencingEndpoints
{
    private static readonly string[] RouteRecords =
        ["createRoute", "extendRoute", "realignRoute", "reassignRoute", "retireRoute", "deleteRoutes", "reverseRoute", "renameRoute"];

    /// <summary>What an edit answers beside that it was done; the object ids of new rows are known when it is written.</summary>
    private delegate void Saying(JsonObject answer, Func<SheetRow, long> idOf);

    /// <summary>Whether the caller may write every layer of the system: an edit of a route changes lines, points, routes and events together.</summary>
    private static async Task RequireEditorAsync(Call call)
    {
        if (call.Caller.Principal.IsAnonymous)
        {
            throw new ExtensionCallException(401, Failed, "Sign in to change a linear referencing system.");
        }

        if (!MayEdit(call))
        {
            throw new ExtensionCallException(403, Failed,
                $"An edit of routes or events changes several layers of '{call.Service.QualifiedName}' together, and you may not edit all of them.");
        }

        if (await BranchVersioning.EditRefusalAsync(call.Context, call.Lrs.Layer(call.Definition.CenterlineLayerId), call.Cancellation).ConfigureAwait(false) is { } refused)
        {
            throw new ExtensionCallException(refused.Status, Failed, refused.Message);
        }
    }

    /// <summary>Does an edit, lets the derived networks follow it, looks at the locks and writes it.</summary>
    private static async Task<JsonObject> WriteAsync(Call call, string what, Func<LrsEditor, Task<Saying?>> does, bool bypasses = false)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        string option = (await call.AskedAsync("returnServiceEditsOption").ConfigureAwait(false) ?? "none").Trim('"');

        if (option is not ("none" or "originalAndCurrentFeatures"))
        {
            throw Not("'returnServiceEditsOption' is none or originalAndCurrentFeatures.");
        }

        EditNotes? notes = option == "none" ? null : Notes(call, null);
        LrsHabits habits = await call.Systems.Store.HabitsAsync(call.Service.Id, call.User, call.Cancellation).ConfigureAwait(false) ?? Usual;
        IReadOnlyList<LrsLock> used = [];
        int placed = 0;
        (Saying? say, DateTimeOffset moment, IReadOnlyDictionary<Guid, long> added) = await call.Systems.EditAsync(call.Lrs, call.User, async editor =>
        {
            editor.CalibratesSilently = habits.Calibration == "exclude";
            Saying? said = await does(editor).ConfigureAwait(false);
            await editor.DeriveAsync(null, call.Cancellation).ConfigureAwait(false);
            placed = await editor.PlaceWaitingAsync(call.Cancellation).ConfigureAwait(false);
            used = await RequireLocksAsync(call, editor, bypasses).ConfigureAwait(false);
            return said;
        }, notes, call.Cancellation).ConfigureAwait(false);

        if (used.Count > 0)
        {
            await call.Systems.Store.MarkAsync(call.Service.Id, [.. used.Select(u => u.Id)], true, call.Cancellation).ConfigureAwait(false);
        }

        JsonObject answer = [];

        if (placed > 0)
        {
            answer["placedEvents"] = placed;
        }

        if (await call.YesAsync("returnEditMoment").ConfigureAwait(false))
        {
            answer["editMoment"] = moment.ToUnixTimeMilliseconds();
        }

        if (notes is not null)
        {
            Say(answer, notes, MapSrOf(call));
        }

        say?.Invoke(answer, row => row.IsNew ? added.GetValueOrDefault(row.Id) : row.ObjectId);
        await AdminEndpoints.AuditAsync(call.Context, call.Context.RequestServices.GetRequiredService<IAuditLog>(), $"lrs.{what}", call.Service.Name,
            AdminEndpoints.Detail(new { folder = call.Service.Folder, version = BranchVersioning.Bound(call.Context)?.QualifiedName }), succeeded: true, call.Cancellation)
            .ConfigureAwait(false);
        return answer;
    }

    /// <summary>The first moment of today: what an edit holds from when the request does not say.</summary>
    private static DateTimeOffset Today(Call call) => new(call.Now.UtcDateTime.Date, TimeSpan.Zero);

    private static DateTimeOffset Effective(Call call, JsonElement record, string name = "effectiveDate") => DateOf(record, name) ?? Today(call);

    /// <summary>The attributes of a record, as the fields of the layer hold them.</summary>
    private static async Task<Dictionary<string, object?>> ValuesAsync(Call call, int layerId, JsonElement? sent)
    {
        Dictionary<string, object?> all = new(StringComparer.OrdinalIgnoreCase);

        if (sent is not { } attributes)
        {
            return all;
        }

        if (attributes.ValueKind != JsonValueKind.Object)
        {
            throw Not("Attributes are an object of fields and values.");
        }

        PublishedLayer layer = call.Lrs.Layer(layerId);
        LayerDescription described = await FieldThereAsync(call, layerId).ConfigureAwait(false);

        foreach (JsonProperty one in attributes.EnumerateObject())
        {
            FieldDescription field = Named(described, one.Name) ?? throw Not($"'{layer.DisplayName}' has no field called '{one.Name}'.");

            // A client sends a record back as it read it, with the ids in it.
            if (!field.Name.Equals(layer.Definition.IntegerIdentityColumn, StringComparison.OrdinalIgnoreCase) && !field.Name.Equals(GlobalIds.Column, StringComparison.OrdinalIgnoreCase)
                && !field.Maintained)
            {
                all[field.Name] = ValueOf(field, one.Value);
            }
        }

        return all;
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>?> SeveralAsync(Call call, int layerId, JsonElement? sent)
    {
        if (sent is not { } list)
        {
            return null;
        }

        List<IReadOnlyDictionary<string, object?>> all = [];

        foreach (JsonElement one in list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : new[] { list })
        {
            all.Add(await ValuesAsync(call, layerId, one).ConfigureAwait(false));
        }

        return all.Count == 0 ? null : all;
    }

    private static JsonElement[] Records(JsonElement of, string name) => Member(of, name) switch
    {
        null => [],
        { ValueKind: JsonValueKind.Array } list when list.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Object) => [.. list.EnumerateArray()],
        { ValueKind: JsonValueKind.Object } one => [one],
        _ => throw Not($"'{name}' is a list of records."),
    };

    private static long[] Ids(JsonElement of, string name, bool needed = false)
    {
        long[] ids = Member(of, name) switch
        {
            null => [],
            { ValueKind: JsonValueKind.Array } list => [.. list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long n) ? n
                : e.ValueKind == JsonValueKind.String && long.TryParse(e.GetString(), out long m) ? m : throw Not($"'{name}' is a list of object ids."))],
            _ => throw Not($"'{name}' is a list of object ids."),
        };
        return ids.Length > 0 || !needed ? ids : throw new ExtensionCallException(400, Missing, $"'{name}' is required: a list of object ids.");
    }

    private static double Must(JsonElement of, string name) => NumberOf(of, name) ?? throw new ExtensionCallException(400, Missing, $"'{name}' is required.");

    // ------------------------------------------------------------------------------------------------ applyEdits

    private static async Task<JsonNode> ApplyEditsAsync(Call call)
    {
        LrsDefinition it = call.Definition;
        (int Layer, JsonElement Edit)[] edits = [.. (await call.ListAsync("edits").ConfigureAwait(false))
            .Select(e => (WholeOf(e, "id") ?? throw Not("Each entry of 'edits' needs the 'id' of its layer."), e))];
        bool points = edits.Any(e => e.Layer == it.CalibrationLayerId), lines = edits.Any(e => e.Layer == it.CenterlineLayerId);

        if (edits.FirstOrDefault(e => e.Layer != it.CalibrationLayerId && e.Layer != it.CenterlineLayerId && it.NetworkOf(e.Layer) is null && it.EventsOf(e.Layer) is null)
            is { Edit.ValueKind: not JsonValueKind.Undefined } strange)
        {
            throw Not($"Layer {strange.Layer} is not edited here. Routes, events, calibration points and centerlines are.");
        }

        if ((points && edits.Any(e => e.Layer != it.CalibrationLayerId)) || (lines && edits.Any(e => e.Layer != it.CenterlineLayerId)))
        {
            throw Not("Calibration points and centerlines are edited in requests of their own, apart from routes and events.");
        }

        JsonObject answer = await WriteAsync(call, "applyEdits", async editor =>
        {
            List<Saying> all = [];

            foreach ((int layer, JsonElement edit) in edits)
            {
                Saying? said = points ? await PointEditsAsync(call, editor, edit).ConfigureAwait(false)
                    : lines ? await LineEditsAsync(call, editor, edit).ConfigureAwait(false)
                    : it.NetworkOf(layer) is { } network ? await RouteEditAsync(call, editor, network, edit).ConfigureAwait(false)
                    : await EventEditsAsync(call, editor, it.EventsOf(layer)!, edit).ConfigureAwait(false);

                if (said is not null)
                {
                    all.Add(said);
                }
            }

            return (done, idOf) => all.ForEach(s => s(done, idOf));
        }).ConfigureAwait(false);
        answer["success"] = true;
        return answer;
    }

    private static async Task<Saying?> EventEditsAsync(Call call, LrsEditor editor, LrsEvent events, JsonElement edit)
    {
        EventAdding how = new(YesOf(edit, "allowMerge") ?? false, YesOf(edit, "retireMeasureOverlap") ?? false, YesOf(edit, "retireByEventId") ?? false);

        if (!events.IsLine && (how.Merges || how.RetiresOverlaps))
        {
            throw Not($"{events.Name} holds points, which neither overlap nor go on from each other. 'allowMerge' and 'retireMeasureOverlap' are for line events.");
        }

        static EventPick Pick(JsonElement record)
        {
            string? id = TextOf(record, "eventId"), where = TextOf(record, "where");
            return string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(where) ? throw Not("An update or a delete needs an 'eventId' or a 'where'.")
                : new EventPick(string.IsNullOrWhiteSpace(id) ? null : id, DateOf(record, "fromDate"), Whole(where));
        }

        foreach (JsonElement record in Records(edit, "deletes"))
        {
            await editor.DeleteEventsAsync(events, Pick(record), call.Cancellation).ConfigureAwait(false);
        }

        foreach (JsonElement record in Records(edit, "updates"))
        {
            await editor.UpdateEventsAsync(events, Pick(record),
                await ValuesAsync(call, events.LayerId, Member(record, "attributes")).ConfigureAwait(false), call.Cancellation).ConfigureAwait(false);
        }

        foreach (JsonElement record in Records(edit, "adds"))
        {
            await editor.AddEventAsync(events, await ValuesAsync(call, events.LayerId, Member(record, "attributes")).ConfigureAwait(false), how, call.Cancellation).ConfigureAwait(false);
        }

        List<SheetRow> made = [];

        foreach (JsonElement record in Records(edit, "splitEvent"))
        {
            made.AddRange(await editor.SplitEventAsync(events, (long)Must(record, "objectId"), TextOf(record, "routeId"), Must(record, "measure"), DateOf(record, "fromDate"),
                DateOf(record, "toDate"), await ValuesAsync(call, events.LayerId, Member(record, "attributes")).ConfigureAwait(false),
                await ValuesAsync(call, events.LayerId, Member(record, "attributes2")).ConfigureAwait(false), call.Cancellation).ConfigureAwait(false));
        }

        foreach (JsonElement record in Records(edit, "mergeEvents"))
        {
            made.Add(await editor.MergeEventsAsync(events, Ids(record, "objectIds", needed: true), (long)Must(record, "objectIdToPreserve"), DateOf(record, "fromDate"),
                DateOf(record, "toDate"), await ValuesAsync(call, events.LayerId, Member(record, "attributes")).ConfigureAwait(false), call.Cancellation).ConfigureAwait(false));
        }

        return made.Count == 0 ? null : (answer, idOf) => answer["objectIds"] = new JsonArray([.. made.Where(m => !m.IsGone).Select(m => (JsonNode)idOf(m))]);
    }

    private static async Task<Saying?> RouteEditAsync(Call call, LrsEditor editor, LrsNetwork network, JsonElement edit)
    {
        string[] named = [.. RouteRecords.Where(r => Member(edit, r) is not null)];

        if (named.Length != 1)
        {
            throw Not($"An edit of routes has exactly one of {string.Join(", ", RouteRecords)}; this one has {(named.Length == 0 ? "none" : string.Join(" and ", named))}.");
        }

        JsonElement r = Member(edit, named[0])!.Value;

        if (r.ValueKind != JsonValueKind.Object)
        {
            throw Not($"'{named[0]}' is one record.");
        }

        int layer = network.LayerId;
        Task<Dictionary<string, object?>> Attributes(string name) => ValuesAsync(call, layer, Member(r, name));
        async Task<Dictionary<string, object?>?> Maybe(string name) => Member(r, name) is null ? null : await Attributes(name).ConfigureAwait(false);

        switch (named[0])
        {
            case "createRoute":
                await editor.CreateAsync(network, new CreateRoute(Ids(r, "centerlineObjectIds", needed: true), Ids(r, "flippedCenterlineObjectIds"), NumberOf(r, "fromMeasure"),
                    NumberOf(r, "toMeasure"), await Attributes("attributes").ConfigureAwait(false)), call.Cancellation).ConfigureAwait(false);
                break;
            case "extendRoute":
                await editor.ExtendAsync(network, new ExtendRoute(TextOf(r, "routeId"), Effective(call, r), Ids(r, "centerlineObjectIds", needed: true),
                    Ids(r, "flippedCenterlineObjectIds"), NumberOf(r, "fromMeasure"), NumberOf(r, "toMeasure"), YesOf(r, "extendAtEnd") ?? true,
                    YesOf(r, "recalibrateRouteDownstream") ?? true, await Maybe("newRouteAttributes").ConfigureAwait(false)), call.Cancellation).ConfigureAwait(false);
                break;
            case "realignRoute":
                await editor.RealignAsync(network, new RealignRoute(TextOf(r, "routeId"), TextOf(r, "toRouteId"), Effective(call, r), Ids(r, "centerlineObjectIds", needed: true),
                    Ids(r, "flippedCenterlineObjectIds"), Must(r, "sourceFromMeasure"), Must(r, "sourceToMeasure"), NumberOf(r, "realignFromMeasure"), NumberOf(r, "realignToMeasure"),
                    YesOf(r, "recalibrateRouteDownstream") ?? true, await Maybe("newRealignRouteAttributes").ConfigureAwait(false),
                    await Maybe("newDownstreamRouteAttributes").ConfigureAwait(false), TextOf(r, "abandonedLineName"),
                    await SeveralAsync(call, layer, Member(r, "abandonedRoutesAttributes")).ConfigureAwait(false)), call.Cancellation).ConfigureAwait(false);
                break;
            case "reassignRoute":
                await editor.ReassignAsync(network, new ReassignRoute(TextOf(r, "sourceRouteId"), TextOf(r, "sourceToRouteId"), Effective(call, r), NumberOf(r, "sourceFromMeasure"),
                    NumberOf(r, "sourceToMeasure"), YesOf(r, "recalibrateSourceRouteDownstream") ?? true, NumberOf(r, "reassignFromMeasure"), NumberOf(r, "reassignToMeasure"),
                    YesOf(r, "transferCalibrationPoints") ?? false, TextOf(r, "reassignRouteId"), YesOf(r, "recalibrateReassignRouteDownstream") ?? true, TextOf(r, "newReassignLineName"),
                    await SeveralAsync(call, layer, Member(r, "newRouteAttributes")).ConfigureAwait(false)), call.Cancellation).ConfigureAwait(false);
                break;
            case "retireRoute":
                await editor.RetireAsync(network, new RetireRoute(TextOf(r, "routeId"), TextOf(r, "toRouteId"), Effective(call, r, "retireDate"), NumberOf(r, "fromMeasure"),
                    NumberOf(r, "toMeasure"), YesOf(r, "recalibrateRouteDownstream") ?? true), call.Cancellation).ConfigureAwait(false);
                break;
            case "deleteRoutes":
                string[] ids = Member(r, "routeIds") is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray().Select(e => e.ToString())] : [];

                // Without ids it is the records that have none, which a broken load leaves behind.
                IReadOnlyList<SheetRow> nameless = ids.Length > 0 ? []
                    : await editor.Sheet.ReadAsync(new LrsAsk(layer, Where: $"{LrsField.RouteId} IS NULL"), call.Cancellation).ConfigureAwait(false);
                await editor.DeleteAsync(network, ids, nameless, YesOf(r, "deleteCenterlines") ?? false, YesOf(r, "deleteEvents") ?? false,
                    YesOf(r, "deleteCalibrationPoints") ?? false, call.Cancellation).ConfigureAwait(false);
                break;
            case "reverseRoute":
                await editor.ReverseAsync(network, TextOf(r, "routeId"), Effective(call, r), call.Cancellation).ConfigureAwait(false);
                break;
            default:
                await editor.RenameAsync(network, TextOf(r, "existingRouteOrLineName"), TextOf(r, "newRouteOrLineName"), YesOf(r, "isLineName") ?? false, call.Cancellation).ConfigureAwait(false);
                break;
        }

        return null;
    }

    private static async Task<Point> PlaceAsync(Call call, JsonElement record) =>
        (await PointsAsync(call, [Member(record, "geometry")]).ConfigureAwait(false))[0] ?? throw new ExtensionCallException(400, Missing, "'geometry' is required: a point.");

    private static async Task<Saying?> PointEditsAsync(Call call, LrsEditor editor, JsonElement edit)
    {
        foreach (JsonElement record in Records(edit, "deleteCalibrationPoints"))
        {
            await editor.RecalibrateAsync((long)Must(record, "objectId"), null, null, default, false, gone: true, call.Cancellation).ConfigureAwait(false);
        }

        foreach (JsonElement record in Records(edit, "updateCalibrationPoints"))
        {
            // A date that is there and null says that the point does not end.
            bool dated = record.EnumerateObject().Any(p => p.Name.Equals("toDate", StringComparison.OrdinalIgnoreCase));
            await editor.RecalibrateAsync((long)Must(record, "objectId"), NumberOf(record, "measure"), DateOf(record, "fromDate"), new Given<DateTimeOffset?>(DateOf(record, "toDate"), dated),
                YesOf(record, "recalibrateRouteDownstream") ?? false, gone: false, call.Cancellation).ConfigureAwait(false);
        }

        foreach (JsonElement record in Records(edit, "addCalibrationPoints"))
        {
            LrsNetwork network = call.Network(WholeOf(record, "networkLayerId") ?? throw new ExtensionCallException(400, Missing, "'networkLayerId' is required."));
            Point at = await PlaceAsync(call, record).ConfigureAwait(false);
            await editor.CalibrateAsync(network, TextOf(record, "routeId"), new RouteVertex(at.X, at.Y, 0, Must(record, "measure")), DateOf(record, "fromDate"), DateOf(record, "toDate"),
                YesOf(record, "recalibrateRouteDownstream") ?? false, YesOf(record, "retire") ?? false, call.Cancellation).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<Saying?> LineEditsAsync(Call call, LrsEditor editor, JsonElement edit)
    {
        List<SheetRow> made = [];

        foreach (JsonElement record in Records(edit, "splitCenterline"))
        {
            Point at = await PlaceAsync(call, record).ConfigureAwait(false);
            made.Add(await editor.SplitCenterlineAsync((long)Must(record, "objectId"), at.X, at.Y, call.Cancellation).ConfigureAwait(false));
        }

        foreach (JsonElement record in Records(edit, "splitCenterlinesIntoSingleparts"))
        {
            made.AddRange(await editor.SinglePartsAsync(Ids(record, "objectIds", needed: true), call.Cancellation).ConfigureAwait(false));
        }

        SheetRow? merged = null;

        foreach (JsonElement record in Records(edit, "mergeCenterlines"))
        {
            merged = await editor.MergeCenterlinesAsync(Ids(record, "objectIds", needed: true), call.Cancellation).ConfigureAwait(false);
        }

        return (answer, idOf) =>
        {
            if (merged is not null)
            {
                answer["objectId"] = idOf(merged);
            }

            if (made.Count > 0)
            {
                answer["objectIds"] = new JsonArray([.. made.Select(m => (JsonNode)idOf(m))]);
            }
        };
    }
}
