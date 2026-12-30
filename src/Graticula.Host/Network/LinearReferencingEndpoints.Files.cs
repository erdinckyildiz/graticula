using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Linear;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <content>
/// The operations ArcGIS answers with a job: loading, generating, following and handing out. They are done in the request here, and the
/// job a client then asks for is already finished — ADR-378 §5.7.
/// </content>
internal static partial class LinearReferencingEndpoints
{
    private const int MostRelocated = 25_000;

    private static (string Path, bool Writes, Func<Call, int, Task<JsonNode>> Does)[] Works =>
    [
        ("/networkLayers/{layerId:int}/appendRoutes", true, AppendRoutesAsync),
        ("/networkLayers/{layerId:int}/generateRoutes", true, GenerateRoutesAsync),
        ("/networkLayers/{layerId:int}/deriveEventMeasures", true, DeriveEventMeasuresAsync),
        ("/networkLayers/{layerId:int}/applyEventBehaviors", true, ApplyEventBehaviorsAsync),
        ("/networkLayers/{layerId:int}/updateMeasuresFromLRS", true, UpdateMeasuresAsync),
        ("/networkLayers/{layerId:int}/overlayEvents", false, OverlayEventsAsync),
        ("/networkLayers/{layerId:int}/relocateEvent", false, RelocateEventAsync),
        ("/networkLayers/{layerId:int}/exportNetwork", false, ExportNetworkAsync),
        ("/eventLayers/{layerId:int}/appendEvents", true, AppendEventsAsync),
        ("/eventLayers/{layerId:int}/generateEvents", true, GenerateEventsAsync),
        ("/calibrationPointLayers/{layerId:int}/appendCalibrationPoints", true, AppendCalibrationPointsAsync),
        ("/calibrationPointLayers/{layerId:int}/generateCalibrationPoints", true, GenerateCalibrationPointsAsync),
        ("/centerlineLayers/{layerId:int}/removeOverlappingCenterlines", true, RemoveOverlappingAsync),
        ("/intersectionLayers/{layerId:int}/generateIntersections", true, GenerateIntersectionsAsync),
    ];

    /// <summary>Whether somebody who does not publish may upload a file here: an editor of a linear referencing system loads routes and events.</summary>
    /// <param name="context">The request.</param>
    /// <param name="catalog">The services.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="serviceName">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Whether they may.</returns>
    internal static async Task<bool> MayLoadAsync(HttpContext context, CatalogFallback catalog, string? folder, string serviceName, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<RequestPrincipal>() is { Principal.IsAnonymous: false } caller
            && await ServiceLookup.ReadableQuietlyAsync(context, catalog, folder, serviceName, cancellation).ConfigureAwait(false) is { } service
            && await context.RequestServices.GetRequiredService<LinearReferencing>().FindAsync(service.Id, cancellation).ConfigureAwait(false) is { } found
            && found.Definition.Layers.Distinct().All(id => service.LayerOrTable(id) is { } layer && Authorize.EditRightOf(caller, layer) != LayerAccess.EditRight.None);
    }

    private static async Task FileAsync(HttpContext context, string serviceName, Guid fileId, CancellationToken cancellation)
    {
        try
        {
            if (await OpenAsync(context, serviceName, cancellation).ConfigureAwait(false) is not { } call)
            {
                return;
            }

            string path = LrsFiles.Find(call.Service.Id, fileId) ?? throw new ExtensionCallException(404, Failed, "There is no such file. Files are kept for an hour.");
            string extension = System.IO.Path.GetExtension(path);
            await Results.File(path, extension switch
            {
                ".zip" => "application/zip",
                ".csv" => "text/csv; charset=utf-8",
                ".json" => "application/json; charset=utf-8",
                _ => "text/plain; charset=utf-8",
            }, System.IO.Path.GetFileName(path)).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (ExtensionCallException refused)
        {
            await Results.Json(Failure(refused.Status, refused.Code, refused.Message), statusCode: refused.Status).ExecuteAsync(context).ConfigureAwait(false);
        }
    }

    /// <summary>What was done, as a finished job.</summary>
    private static JsonObject Finished(Call call, string operation, JsonObject result, params string[] messages) => new()
    {
        ["statusURL"] = Keep(call, new JsonObject
        {
            ["status"] = "esriJobSucceeded", ["percentComplete"] = 100,
            ["messages"] = new JsonArray([.. messages.Select(m => (JsonNode)new JsonObject { ["type"] = "esriJobMessageTypeInformative", ["description"] = m })]),
            [operation + "JobResult"] = result,
        }),
    };

    /// <summary>An edit that takes long: written, and answered as a finished job, with what there is to say in a file.</summary>
    private static async Task<JsonNode> WorkAsync(Call call, string operation, Func<LrsEditor, List<string>, Task<string>> does, bool bypasses = false, Func<JsonObject, Task>? more = null, Func<IReadOnlyList<string>>? brief = null)
    {
        List<string> said = [];
        string summary = string.Empty;
        JsonObject result = await WriteAsync(call, operation, async editor =>
        {
            summary = await does(editor, said).ConfigureAwait(false);
            return null;
        }, bypasses).ConfigureAwait(false);

        // What is said in the job is short: rows with the same trouble are one line of it, and the file has each.
        IReadOnlyList<string> told = brief?.Invoke() ?? said;

        if (said.Count > 0)
        {
            result["issueCount"] = told.Count;
            result["issues"] = await LrsFiles.TextAsync(call, ".txt", string.Join("\r\n", said) + "\r\n").ConfigureAwait(false);
        }

        if (more is not null)
        {
            await more(result).ConfigureAwait(false);
        }

        // An edit that lacks a lock is refused as a whole, so what was written had them all.
        result["encounteredUnavailableLocks"] = false;
        return Finished(call, operation, result, [summary, .. told.Take(20)]);
    }

    // ------------------------------------------------------------------------------------------------ which rows

    /// <summary>The rows a layer definition means: object ids, a condition, and a moment or a time.</summary>
    private static async Task<IReadOnlyList<SheetRow>> RowsOfAsync(Call call, LrsEditor editor, int layer, JsonElement? definition)
    {
        if (definition is { ValueKind: not JsonValueKind.Object })
        {
            throw Not("A layer definition is an object: {\"objectIds\": [1, 2], \"where\": \"…\", \"time\": [from, to]}.");
        }

        long[] ids = definition is { } d ? Ids(d, "objectIds") : [];
        string? where = definition is { } w ? Whole(TextOf(w, "where")) : null;
        IReadOnlyList<SheetRow> rows = await editor.Sheet.ReadAsync(new LrsAsk(layer, ObjectIds: ids.Length == 0 ? null : ids, Where: where), call.Cancellation).ConfigureAwait(false);

        if (definition is { } t && Member(t, "time") is { } time)
        {
            string[] said = time.ValueKind == JsonValueKind.Array ? [.. time.EnumerateArray().Select(e => e.ToString())] : [time.ToString()];

            if (said.Length is not (1 or 2))
            {
                throw Not("'time' is a moment, or where a time begins and ends.");
            }

            DateTimeOffset from = MomentOf(said[0], "time");
            rows = [.. rows.Where(r => said.Length == 1 ? LrsSheet.Active(r, from) : LrsSheet.Overlaps(r, from, MomentOf(said[1], "time")))];
        }

        return rows;
    }

    // ------------------------------------------------------------------------------------------------ loading

    private sealed record Mapping(IReadOnlyList<(string Source, FieldDescription Target)> Fields)
    {
        public Dictionary<string, object?> Of(ImportedFeature row)
        {
            Dictionary<string, object?> all = new(StringComparer.OrdinalIgnoreCase);

            foreach ((string source, FieldDescription target) in Fields)
            {
                all[target.Name] = row.Values.TryGetValue(source, out JsonElement said) ? LrsFiles.ValueOf(target, said) : null;
            }

            return all;
        }
    }

    /// <summary>Which field of the file goes into which of the layer.</summary>
    private static async Task<Mapping> MappingAsync(Call call, int layerId, ImportedDataset data, params (string Parameter, string Target)[] own)
    {
        PublishedLayer layer = call.Lrs.Layer(layerId);
        LayerDescription described = await FieldThereAsync(call, layerId).ConfigureAwait(false);
        Dictionary<string, (string Source, FieldDescription Target)> all = new(StringComparer.OrdinalIgnoreCase);

        if (await call.JsonAsync("fieldMap").ConfigureAwait(false) is { } map)
        {
            foreach (JsonElement one in map.ValueKind == JsonValueKind.Array ? [.. map.EnumerateArray()] : Array.Empty<JsonElement>())
            {
                Put(TextOf(one, "sourceField"), TextOf(one, "targetField"));
            }
        }

        foreach ((string parameter, string target) in own)
        {
            if ((await call.AskedAsync(parameter).ConfigureAwait(false))?.Trim('"', ' ') is { Length: > 0 } source)
            {
                Put(source, target);
            }
        }

        return new Mapping([.. all.Values]);

        void Put(string? source, string? target)
        {
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            {
                throw Not("Each entry of 'fieldMap' needs a 'sourceField' and a 'targetField'.");
            }

            string there = data.Columns.FirstOrDefault(c => c.Name.Equals(source, StringComparison.OrdinalIgnoreCase))?.Name
                ?? throw Not($"The table has no field '{source}'. It has {string.Join(", ", data.Columns.Select(c => c.Name))}.");
            FieldDescription field = Named(described, target) ?? throw Not($"'{layer.DisplayName}' has no field called '{target}'.");

            if (field.Name.Equals(layer.Definition.IntegerIdentityColumn, StringComparison.OrdinalIgnoreCase) || field.Name.Equals(GlobalIds.Column, StringComparison.OrdinalIgnoreCase)
                || field.Maintained)
            {
                throw Not($"'{field.Name}' of '{layer.DisplayName}' is given by the server and cannot be loaded.");
            }

            all[field.Name] = (there, field);
        }
    }

    private static async Task<string> WordAsync(Call call, string name, params string[] words)
    {
        string said = (await call.AskedAsync(name).ConfigureAwait(false))?.Trim('"', ' ') is { Length: > 0 } given ? given : words[0];
        return words.FirstOrDefault(w => w.Equals(said, StringComparison.OrdinalIgnoreCase)) ?? throw Not($"'{name}' is {string.Join(", ", words[..^1])} or {words[^1]}.");
    }

    private static string? Texted(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static async Task<JsonNode> AppendRoutesAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        await RequireEditorAsync(call).ConfigureAwait(false);
        string how = await WordAsync(call, "loadType", "add", "retireByRouteId", "replaceByRouteId").ConfigureAwait(false);
        bool byName = await WordAsync(call, "loadField", "routeId", "routeName").ConfigureAwait(false) == "routeName" && how == "add";
        bool existing = await call.YesAsync("considerExistingCenterlines").ConfigureAwait(false), partly = await call.YesAsync("allowPartialLoading").ConfigureAwait(false);
        (ImportedDataset data, Action spend) = await LrsFiles.RowsAsync(call, call.Srid, table: false).ConfigureAwait(false);
        Mapping fields = await MappingAsync(call, layer, data, ("routeIdFieldName", LrsField.RouteId), ("routeNameFieldName", LrsField.RouteName),
            ("fromDateFieldName", LrsField.FromDate), ("toDateFieldName", LrsField.ToDate), ("lineIdFieldName", LrsField.LineId), ("lineNameFieldName", LrsField.LineName),
            ("lineOrderFieldName", LrsField.LineOrder)).ConfigureAwait(false);
        // Our own: the routes get their measures in the same edit, where ArcGIS's clients send the points that hold them afterwards.
        CalibrationSource? measured = await WordAsync(call, "measures", "none", "geometryLength", "mOnRoute", "attributeFields").ConfigureAwait(false) switch
        {
            "geometryLength" => CalibrationSource.Length,
            "mOnRoute" => CalibrationSource.Measures,
            "attributeFields" => CalibrationSource.Range,
            _ => null,
        };
        (string? first, string? last) = measured != CalibrationSource.Range ? (null, null)
            : (await ColumnAsync(call, data, "fromMeasureFieldName").ConfigureAwait(false), await ColumnAsync(call, data, "toMeasureFieldName").ConfigureAwait(false));
        List<LoadedRoute> routes = [];

        foreach (ImportedFeature row in data.Features)
        {
            Dictionary<string, object?> values = fields.Of(row);
            routes.Add(new LoadedRoute(Texted(values.GetValueOrDefault(LrsField.RouteId)), values.GetValueOrDefault(LrsField.FromDate) as DateTimeOffset?,
                values.GetValueOrDefault(LrsField.ToDate) as DateTimeOffset?, row.Geometry,
                values.Where(v => v.Key is not (LrsField.RouteId or LrsField.FromDate or LrsField.ToDate)).ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase)));
        }

        IReadOnlyList<string?> loaded = [];
        JsonNode answer = await WorkAsync(call, "appendRoutes", async (editor, said) =>
        {
            (loaded, IReadOnlyList<string> what) = await editor.AppendRoutesAsync(network, routes,
                how switch { "add" => RouteLoading.Add, "retireByRouteId" => RouteLoading.RetireSameId, _ => RouteLoading.ReplaceSameId }, byName, existing, partly, call.Cancellation)
                .ConfigureAwait(false);
            said.AddRange(what);

            if (measured is { } source)
            {
                List<LoadedPoint> points = [];

                for (int i = 0; i < routes.Count; i++)
                {
                    if (loaded[i] is not { } id)
                    {
                        continue;
                    }

                    try
                    {
                        points.AddRange(editor.PointsFor(network, routes[i].Shape, source == CalibrationSource.Measures, source, NumberIn(data.Features[i], first), NumberIn(data.Features[i], last))
                            .Select(v => new LoadedPoint(id, v, routes[i].From, routes[i].To)));
                    }
                    catch (LrsException wrong)
                    {
                        said.Add($"Row {i + 1}, route {id}: {wrong.Message}");
                    }
                }

                said.AddRange(await editor.AppendPointsAsync(network, points, replaces: true, call.Cancellation).ConfigureAwait(false));
            }

            return $"Number of inserted features: {loaded.Count(l => l is not null)}";
        }, more: async result =>
        {
            ImportedFeature[] skipped = [.. data.Features.Where((_, i) => loaded[i] is null)];

            if (skipped.Length > 0)
            {
                result["skippedRoutes"] = await LrsFiles.GeodatabaseAsync(call, [Again("Skipped_Routes", data, skipped, call.Srid)]).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        spend();
        return answer;
    }

    /// <summary>Rows of an uploaded table, as a table to hand back.</summary>
    private static FileTable Again(string name, ImportedDataset data, IReadOnlyList<ImportedFeature> rows, int srid)
    {
        FileColumn[] columns = [.. data.Columns.Select(c => new FileColumn(c.Name, rows.Select(r => r.Values.TryGetValue(c.Name, out JsonElement v) ? v.ValueKind : JsonValueKind.Null)
            .Where(k => k is not (JsonValueKind.Null or JsonValueKind.Undefined)).DefaultIfEmpty(JsonValueKind.String).All(k => k == JsonValueKind.Number) ? FieldType.Double : FieldType.Text))];
        return new FileTable(name, columns, [.. rows.Select(r => (columns.Select(c => !r.Values.TryGetValue(c.Name, out JsonElement v) || v.ValueKind == JsonValueKind.Null ? null
            : c.Type == FieldType.Double ? (object?)v.GetDouble() : v.ToString()).ToArray(), r.Geometry))], GeometryKind.MultiLineString, srid);
    }

    private static async Task<JsonNode> AppendEventsAsync(Call call, int layer)
    {
        LrsEvent events = call.Events(layer);
        await RequireEditorAsync(call).ConfigureAwait(false);
        string how = await WordAsync(call, "loadType", "add", "retireOverlaps", "retireByEventId", "replaceByEventId").ConfigureAwait(false);

        if (how == "retireOverlaps" && !events.IsLine)
        {
            throw Not($"{events.Name} holds points, which do not overlap. 'retireOverlaps' is for line events.");
        }

        bool makes = await call.YesAsync("generateEventIdGuid").ConfigureAwait(false);
        (ImportedDataset data, Action spend) = await LrsFiles.RowsAsync(call, call.Srid, table: true).ConfigureAwait(false);
        Mapping fields = await MappingAsync(call, layer, data).ConfigureAwait(false);
        string[] needed = [.. (events.IsLine ? new[] { LrsField.RouteId, LrsField.FromMeasure, LrsField.ToMeasure } : [LrsField.RouteId, LrsField.Measure])
            .Where(n => !fields.Fields.Any(f => f.Target.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))];

        if (needed.Length > 0 && events.ReferentUnit is null)
        {
            throw Not($"'fieldMap' gives nothing for {string.Join(" and ", needed)}, and an event needs it.");
        }

        IReadOnlyDictionary<string, object?>[] rows = [.. data.Features.Select(fields.Of)];
        int[] nameless = makes ? [] : [.. rows.Select((r, i) => (Id: Texted(r.GetValueOrDefault(LrsField.EventId)), i)).Where(r => r.Id is null).Select(r => r.i + 1)];

        if (nameless.Length > 0)
        {
            throw Not($"{nameless.Length} rows have no event id: {string.Join(", ", nameless.Take(10))}. Fill it in, or send 'generateEventIdGuid' as true.");
        }

        List<(int Row, string Route, string Outcome)> off = [];
        EventAdding adding = new(RetiresOverlaps: how == "retireOverlaps", RetiresSameId: how == "retireByEventId", ReplacesSameId: how == "replaceByEventId");
        JsonNode answer = await WorkAsync(call, "appendEvents", async (editor, said) =>
        {
            for (int i = 0; i < rows.Length; i++)
            {
                try
                {
                    SheetRow made = await editor.AddEventAsync(events, rows[i], adding, call.Cancellation, mustLie: false).ConfigureAwait(false);

                    if (made.Text(LrsField.LocError) is { } outcome && outcome != LrsEditor.Found)
                    {
                        off.Add((i + 1, made.Text(LrsField.RouteId) ?? string.Empty, outcome));
                        said.Add(Misplaced([i + 1], off[^1].Route, outcome));
                    }
                }
                catch (LrsException wrong)
                {
                    throw Not($"Nothing was loaded. Row {i + 1}: {wrong.Message}");
                }
            }

            return $"Number of inserted features: {rows.Length}";
        }, await call.YesAsync("bypassConflictPrevention").ConfigureAwait(false), more: result =>
        {
            // Our own: how many of them are on the map only in part, or not at all, and why.
            result["loaded"] = rows.Length;
            result["noRoute"] = off.Count(o => o.Outcome == LrsEditor.NoRoute);
            result["noMatch"] = off.Count(o => o.Outcome == LrsEditor.NoMatch);
            result["partialMatch"] = off.Count(o => o.Outcome == LrsEditor.PartialMatch);
            return Task.CompletedTask;
        }, brief: () => [.. off.GroupBy(o => (o.Route, o.Outcome)).Select(g => Misplaced([.. g.Select(o => o.Row)], g.Key.Route, g.Key.Outcome))]).ConfigureAwait(false);
        spend();
        return answer;
    }

    /// <summary>What became of rows that do not lie where they say, for whoever loaded them.</summary>
    private static string Misplaced(int[] rows, string route, string outcome)
    {
        bool one = rows.Length == 1;
        string which = one ? $"Row {rows[0]}" : $"Rows {string.Join(", ", rows.Take(5))}{(rows.Length > 5 ? "…" : string.Empty)}";
        return outcome switch
        {
            LrsEditor.NoRoute when route.Length == 0 => $"{which}: no route ID.",
            LrsEditor.NoRoute => $"{which}: there is no route {route}.",
            LrsEditor.NoMatch => $"{which}: not within the measures of route {route}.",
            LrsEditor.PartialMatch => $"{which}: only partly on route {route}.",
            _ => $"{which}: {outcome}.",
        };
    }

    private static async Task<LrsNetwork> NetworkAskedAsync(Call call, int layer)
    {
        if (layer != call.Definition.CalibrationLayerId)
        {
            throw Not($"Layer {layer} is not the calibration point layer. That is {call.Definition.CalibrationLayerId}.");
        }

        string said = (await call.NeededAsync("lrsNetworkId").ConfigureAwait(false)).Trim('"', ' ');
        return int.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && call.Definition.Network(id) is { } network ? network
            : throw Not($"There is no network {said}. There are {string.Join(", ", call.Definition.Networks.Select(n => $"{n.Id} ({n.Name})"))}.");
    }

    private static async Task<JsonNode> AppendCalibrationPointsAsync(Call call, int layer)
    {
        LrsNetwork network = await NetworkAskedAsync(call, layer).ConfigureAwait(false);
        await RequireEditorAsync(call).ConfigureAwait(false);
        (ImportedDataset data, Action spend) = await LrsFiles.RowsAsync(call, call.Srid, table: false).ConfigureAwait(false);
        Mapping fields = await MappingAsync(call, layer, data).ConfigureAwait(false);
        List<LoadedPoint> points = [];

        for (int i = 0; i < data.Features.Count; i++)
        {
            Dictionary<string, object?> values = fields.Of(data.Features[i]);

            if (data.Features[i].Geometry is not Point { IsEmpty: false } at)
            {
                throw Not($"Row {i + 1} is no point.");
            }

            points.Add(new LoadedPoint(
                Texted(values.GetValueOrDefault(LrsField.RouteId)) ?? throw Not($"Row {i + 1} has no route id. 'fieldMap' says which field holds it."),
                new RouteVertex(at.X, at.Y, at.Z ?? double.NaN, values.GetValueOrDefault(LrsField.Measure) is { } m ? Convert.ToDouble(m, CultureInfo.InvariantCulture)
                    : at.M ?? throw Not($"Row {i + 1} has no measure. 'fieldMap' says which field holds it.")),
                values.GetValueOrDefault(LrsField.FromDate) as DateTimeOffset?, values.GetValueOrDefault(LrsField.ToDate) as DateTimeOffset?,
                values.Where(v => v.Key is not (LrsField.RouteId or LrsField.Measure or LrsField.FromDate or LrsField.ToDate or LrsField.NetworkId))
                    .ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase)));
        }

        JsonNode answer = await WorkAsync(call, "appendCalibrationPoints", async (editor, said) =>
        {
            said.AddRange(await editor.AppendPointsAsync(network, points, replaces: false, call.Cancellation).ConfigureAwait(false));
            return $"Number of inserted features: {points.Count}";
        }).ConfigureAwait(false);
        spend();
        return answer;
    }

    private static async Task<JsonNode> GenerateCalibrationPointsAsync(Call call, int layer)
    {
        LrsNetwork network = await NetworkAskedAsync(call, layer).ConfigureAwait(false);
        await RequireEditorAsync(call).ConfigureAwait(false);
        bool byMeasure = await WordAsync(call, "calibrationDirection", "digitizedDirection", "measureDirection").ConfigureAwait(false) == "measureDirection";
        CalibrationSource source = await WordAsync(call, "calibrationMethod", "geometryLength", "mOnRoute", "attributeFields").ConfigureAwait(false) switch
        {
            "geometryLength" => CalibrationSource.Length,
            "mOnRoute" => CalibrationSource.Measures,
            _ => CalibrationSource.Range,
        };
        (ImportedDataset data, Action spend) = await LrsFiles.RowsAsync(call, call.Srid, table: false).ConfigureAwait(false);
        Mapping fields = await MappingAsync(call, layer, data, ("routeIdFieldName", LrsField.RouteId), ("fromDateFieldName", LrsField.FromDate),
            ("toDateFieldName", LrsField.ToDate)).ConfigureAwait(false);

        if (!fields.Fields.Any(f => f.Target.Name == LrsField.RouteId))
        {
            throw new ExtensionCallException(400, Missing, "'routeIdFieldName' is required.");
        }

        (string? from, string? to) = source != CalibrationSource.Range ? (null, null)
            : (await ColumnAsync(call, data, "fromMeasureFieldName").ConfigureAwait(false), await ColumnAsync(call, data, "toMeasureFieldName").ConfigureAwait(false));
        int count = 0;
        JsonNode answer = await WorkAsync(call, "generateCalibrationPoints", async (editor, said) =>
        {
            List<LoadedPoint> points = [];

            for (int i = 0; i < data.Features.Count; i++)
            {
                ImportedFeature row = data.Features[i];
                Dictionary<string, object?> values = fields.Of(row);
                string id = Texted(values.GetValueOrDefault(LrsField.RouteId)) ?? throw Not($"Row {i + 1} has no route id.");

                try
                {
                    points.AddRange(editor.PointsFor(network, row.Geometry, byMeasure, source, NumberIn(row, from), NumberIn(row, to)).Select(v => new LoadedPoint(
                        id, v, values.GetValueOrDefault(LrsField.FromDate) as DateTimeOffset?, values.GetValueOrDefault(LrsField.ToDate) as DateTimeOffset?)));
                }
                catch (LrsException wrong)
                {
                    said.Add($"Row {i + 1}, route {id}: {wrong.Message}");
                }
            }

            count = points.Count;
            said.AddRange(await editor.AppendPointsAsync(network, points, replaces: true, call.Cancellation).ConfigureAwait(false));
            return $"Number of inserted features: {count}";
        }).ConfigureAwait(false);
        spend();
        return answer;
    }

    private static double? NumberIn(ImportedFeature row, string? column) => column is not null && row.Values.TryGetValue(column, out JsonElement v)
        && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : null;

    /// <summary>A field of the rows that a parameter has to name.</summary>
    private static async Task<string> ColumnAsync(Call call, ImportedDataset data, string parameter)
    {
        string name = (await call.NeededAsync(parameter).ConfigureAwait(false)).Trim('"', ' ');
        return data.Columns.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name ?? throw Not($"The table has no field '{name}'.");
    }

    // ------------------------------------------------------------------------------------------------ making again

    private static async Task<JsonNode> GenerateRoutesAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        bool records = await call.YesAsync("recordCalibrationChanges").ConfigureAwait(false);
        JsonElement? definition = await call.JsonAsync("layerDefinition").ConfigureAwait(false);
        return await WorkAsync(call, "generateRoutes", async (editor, said) =>
        {
            if (network.DerivedFrom is not null)
            {
                return $"Number of updated features: {await editor.DeriveAsync(network, call.Cancellation).ConfigureAwait(false)}";
            }

            (IReadOnlyList<string> what, int changed) = await editor.GenerateAsync(
                network, await RowsOfAsync(call, editor, layer, definition).ConfigureAwait(false), records, call.Cancellation).ConfigureAwait(false);
            said.AddRange(what);
            return $"Number of updated features: {changed}";
        }).ConfigureAwait(false);
    }

    private static async Task<JsonNode> GenerateEventsAsync(Call call, int layer)
    {
        LrsEvent events = call.Events(layer);
        bool skips = await call.YesAsync("bypassEventsWithNullLrsFields").ConfigureAwait(false);
        JsonElement? definition = await call.JsonAsync("layerDefinition").ConfigureAwait(false);
        return await WorkAsync(call, "generateEvents", async (editor, said) =>
        {
            SheetRow[] rows = [.. (await RowsOfAsync(call, editor, layer, definition).ConfigureAwait(false)).Where(r => !skips || LrsEditor.SpanOf(events, r) is not null)];
            await editor.GenerateEventsAsync(events, rows, call.Cancellation).ConfigureAwait(false);
            said.AddRange(rows.Where(r => r.Text(LrsField.LocError) is { } off && off != LrsEditor.Found).Select(r => $"Event {r.Text(LrsField.EventId)}: {r.Text(LrsField.LocError)}."));
            return $"Number of events that were drawn again: {rows.Length}";
        }, bypasses: true).ConfigureAwait(false);
    }

    private static async Task<JsonNode> DeriveEventMeasuresAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        bool all = await call.YesAsync("updateAllEvents").ConfigureAwait(false);
        LrsEvent[] with = [.. call.Definition.Events.Where(e => e.NetworkId == network.Id && e.HasDerived)];
        int[] ids = all ? [.. with.Select(e => e.LayerId)] : await LayerListAsync(call, "eventLayerIds").ConfigureAwait(false);

        if (!all && ids.Length == 0)
        {
            throw new ExtensionCallException(400, Missing, "'eventLayerIds' is required when 'updateAllEvents' is false.");
        }

        if (ids.FirstOrDefault(i => with.All(e => e.LayerId != i), -1) is var wrong and >= 0)
        {
            throw Not($"Layer {wrong} holds no measures of a network derived from {network.Name}. "
                + (with.Length == 0 ? "None of its event layers does." : $"Those that do are {string.Join(", ", with.Select(e => e.LayerId))}."));
        }

        Dictionary<int, JsonElement> definitions = [];

        if (await call.JsonAsync("layerDefinitions").ConfigureAwait(false) is { } sent)
        {
            foreach (JsonElement one in sent.ValueKind == JsonValueKind.Array ? [.. sent.EnumerateArray()] : new[] { sent })
            {
                definitions[WholeOf(one, "id") ?? throw Not("Each entry of 'layerDefinitions' needs an 'id'.")] =
                    Member(one, "layerDefinition") ?? throw Not("Each entry of 'layerDefinitions' needs a 'layerDefinition'.");
            }
        }

        return await WorkAsync(call, "deriveEventMeasures", async (editor, said) =>
        {
            int count = 0;

            foreach (LrsEvent events in with.Where(e => ids.Contains(e.LayerId)))
            {
                foreach (SheetRow row in await RowsOfAsync(call, editor, events.LayerId, definitions.TryGetValue(events.LayerId, out JsonElement d) ? d : null).ConfigureAwait(false))
                {
                    if (await editor.DeriveMeasuresAsync(events, row, call.Cancellation).ConfigureAwait(false))
                    {
                        count++;
                    }
                    else
                    {
                        said.Add($"{events.Name}, event {row.Text(LrsField.EventId)}: it does not lie on the derived network.");
                    }
                }
            }

            return $"Number of events with derived measures: {count}";
        }, bypasses: true).ConfigureAwait(false);
    }

    private static async Task<JsonNode> ApplyEventBehaviorsAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        int events = 0;
        return await WorkAsync(call, "applyEventBehaviors", async (editor, said) =>
        {
            int edits = 0;

            foreach (SheetRow row in (await PendingAsync(call, editor).ConfigureAwait(false)).Where(r => r.Number(LrsField.NetworkId) == network.Id))
            {
                if (LrsEditLog.Read(call.Definition, row) is { } edit)
                {
                    foreach (LrsEvent one in call.Definition.Events.Where(e => e.NetworkId == network.Id))
                    {
                        events += await editor.FollowAsync(one, edit, call.Cancellation).ConfigureAwait(false);
                    }
                }
                else
                {
                    said.Add($"Edit {row.ObjectId} of route {row.Text(LrsField.RouteId)}: the edit log does not say how the route lay, so its events were left as they are.");
                }

                (row[LrsField.Processed], row[LrsField.ProcessedTime], row[LrsField.ProcessedUser], row[LrsField.ProcessedVersion]) = (1L, call.Now, call.User, VersionName(call));
                edits++;
            }

            foreach (LrsEvent one in call.Definition.Events.Where(e => e.NetworkId == network.Id && e.HasDerived))
            {
                foreach (SheetRow row in editor.Sheet.Changed.Where(r => r.LayerId == one.LayerId && !r.IsGone).ToArray())
                {
                    await editor.DeriveMeasuresAsync(one, row, call.Cancellation).ConfigureAwait(false);
                }
            }

            said.AddRange(editor.Sheet.Changed.Where(r => !r.IsGone && call.Definition.EventsOf(r.LayerId) is not null && r.Text(LrsField.LocError) is { } off && off != LrsEditor.Found)
                .Select(r => $"{call.Definition.EventsOf(r.LayerId)!.Name}, event {r.Text(LrsField.EventId)}: {r.Text(LrsField.LocError)}."));
            return $"{edits} edits of routes were followed, and {events} events changed.";

            // The events follow edits that were made under the locks they needed.
        }, bypasses: true, more: result =>
        {
            result["changedEvents"] = events;
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    private static async Task<JsonNode> UpdateMeasuresAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        int input = await call.WholeAsync("inputLayerId").ConfigureAwait(false) ?? throw new ExtensionCallException(400, Missing, "'inputLayerId' is required.");
        PublishedLayer target = call.Service.LayerOrTable(input) ?? throw Not($"The service has no layer {input}.");

        if (call.Definition.WrittenByServer.Append(call.Definition.CalibrationLayerId).Append(call.Definition.CenterlineLayerId).Contains(input))
        {
            throw Not($"'{target.DisplayName}' is a part of the linear referencing system, whose measures are its own.");
        }

        if (Authorize.EditRightOf(call.Caller, target) == LayerAccess.EditRight.None)
        {
            throw new ExtensionCallException(call.Caller.Principal.IsAnonymous ? 401 : 403, Failed, $"You may not edit '{target.DisplayName}'.");
        }

        Dictionary<string, string?> fields = [];

        foreach (string parameter in (string[])["routeIdFieldName", "toRouteIdFieldName", "fromMeasureFieldName", "toMeasureFieldName", "routeNameFieldName", "toRouteNameFieldName"])
        {
            fields[parameter] = (await call.AskedAsync(parameter).ConfigureAwait(false))?.Trim('"', ' ') is { Length: > 0 } name ? name : null;
        }

        LayerDescription described = await FieldThereAsync(call, input, [.. fields.Values]).ConfigureAwait(false);

        if (GlobalIds.FieldOf(described.Fields) is null)
        {
            throw Not($"'{target.DisplayName}' has no Global IDs, which an edit of it here needs.");
        }

        if (fields["routeIdFieldName"] is null || fields["fromMeasureFieldName"] is null)
        {
            throw new ExtensionCallException(400, Missing, "'routeIdFieldName' and 'fromMeasureFieldName' are required.");
        }

        bool line = target.GeometryType is GeometryKind.LineString or GeometryKind.MultiLineString;

        if (!line && target.GeometryType is not (GeometryKind.Point or GeometryKind.MultiPoint) || line && fields["toMeasureFieldName"] is null)
        {
            throw Not(line ? "'toMeasureFieldName' is required for a layer of lines." : $"'{target.DisplayName}' has neither points nor lines.");
        }

        DateTimeOffset at = await call.MomentAsync("lrsDate").ConfigureAwait(false) ?? call.Now;
        double reach = await call.NumberAsync("searchTolerance").ConfigureAwait(false) ?? call.Definition.Tolerance;
        JsonElement? definition = await call.JsonAsync("inputLayerDefinition").ConfigureAwait(false);
        return await WorkAsync(call, "updateMeasuresFromLRS", async (editor, said) =>
        {
            int count = 0;

            foreach (SheetRow row in await RowsOfAsync(call, editor, input, definition).ConfigureAwait(false))
            {
                OnNetwork? on = await editor.OnNetworkAsync(network, row.Shape, at, reach, line && fields["toRouteIdFieldName"] is not null && network.SupportsLines, call.Cancellation)
                    .ConfigureAwait(false);

                if (on is null)
                {
                    said.Add($"Feature {row.ObjectId} is not within {reach.ToString("0.######", CultureInfo.InvariantCulture)} of a route.");
                    continue;
                }

                Put("routeIdFieldName", on.Route.Text(LrsField.RouteId));
                Put("routeNameFieldName", on.Route.Text(LrsField.RouteName));
                Put("fromMeasureFieldName", Rounded(on.From, network));

                if (line)
                {
                    Put("toRouteIdFieldName", (on.ToRoute ?? on.Route).Text(LrsField.RouteId));
                    Put("toRouteNameFieldName", (on.ToRoute ?? on.Route).Text(LrsField.RouteName));
                    Put("toMeasureFieldName", on.To is { } end ? Rounded(end, network) : null);
                }

                count++;

                void Put(string parameter, object? value)
                {
                    if (fields[parameter] is { } name && !Equals(row[name], value))
                    {
                        row[name] = value;
                    }
                }
            }

            return $"Number of features with a route: {count}";
        }, bypasses: true).ConfigureAwait(false);
    }

    private static async Task<JsonNode> RemoveOverlappingAsync(Call call, int layer)
    {
        if (layer != call.Definition.CenterlineLayerId)
        {
            throw Not($"Layer {layer} is not the centerline layer. That is {call.Definition.CenterlineLayerId}.");
        }

        JsonElement? definition = await call.JsonAsync("layerDefinition").ConfigureAwait(false);
        return await WorkAsync(call, "removeOverlappingCenterlines", async (editor, _) =>
        {
            IReadOnlyList<SheetRow> shared = await editor.SeparateCenterlinesAsync(await RowsOfAsync(call, editor, layer, definition).ConfigureAwait(false), call.Cancellation).ConfigureAwait(false);
            return $"Number of centerlines that several routes share now: {shared.Count}";
        }).ConfigureAwait(false);
    }

    private static async Task<JsonNode> GenerateIntersectionsAsync(Call call, int layer)
    {
        LrsIntersections meeting = call.Definition.Intersections.FirstOrDefault(i => i.LayerId == layer) ?? throw Not($"Layer {layer} is not an intersection layer of the linear referencing system.");
        LrsNetwork network = call.Definition.Network(meeting.NetworkId)!;
        JsonElement? definition = await call.JsonAsync("parentNetworkLayerDefinition").ConfigureAwait(false);
        DateTimeOffset? since = await call.MomentAsync("startDate").ConfigureAwait(false);
        bool mine = await call.YesAsync("onlyGenerateForRoutesEditedByCurrentUser", otherwise: true).ConfigureAwait(false);
        LayerDescription described = await FieldThereAsync(call, network.LayerId).ConfigureAwait(false);
        List<string> conditions = [];
        List<string> notes = [];

        if (mine)
        {
            if (described.Tracking.Editor is { } editorField)
            {
                conditions.Add($"{editorField} = '{call.User.Replace("'", "''", StringComparison.Ordinal)}'");
            }
            else
            {
                notes.Add($"{network.Name} does not record who edited its routes, so all of them were looked at.");
            }
        }

        if (since is { } from && from > DateTimeOffset.UnixEpoch)
        {
            if (described.Tracking.Edited is { } edited)
            {
                conditions.Add($"{edited} >= TIMESTAMP '{from.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}'");
            }
            else
            {
                notes.Add($"{network.Name} does not record when its routes were edited, so all of them were looked at.");
            }
        }

        return await WorkAsync(call, "generateIntersections", async (editor, said) =>
        {
            said.AddRange(notes);
            IEnumerable<SheetRow> routes = await RowsOfAsync(call, editor, network.LayerId, definition).ConfigureAwait(false);

            if (conditions.Count > 0)
            {
                HashSet<Guid> edited = [.. (await editor.Sheet.ReadAsync(new LrsAsk(network.LayerId, Where: string.Join(" AND ", conditions)), call.Cancellation).ConfigureAwait(false)).Select(r => r.Id)];
                routes = routes.Where(r => edited.Contains(r.Id));
            }

            string[] ids = [.. routes.Select(r => r.Text(LrsField.RouteId)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
            int count = ids.Length == 0 ? 0
                : await editor.IntersectAsync(meeting, await editor.Sheet.RoutesAsync(network, ids, call.Cancellation).ConfigureAwait(false), call.Cancellation).ConfigureAwait(false);
            return $"{count} intersections of {ids.Length} routes.";
        }, await call.YesAsync("bypassConflictPrevention").ConfigureAwait(false)).ConfigureAwait(false);
    }
}
