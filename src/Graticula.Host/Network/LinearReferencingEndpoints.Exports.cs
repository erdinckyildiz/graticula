using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Linear;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <content>What is handed out as a file: overlaid events, a network, and events of others after routes were edited.</content>
internal static partial class LinearReferencingEndpoints
{
    // ------------------------------------------------------------------------------------------------ overlaid events

    private static async Task<JsonNode> OverlayEventsAsync(Call call, int layer)
    {
        Overlay found = await OverlayAsync(call, layer).ConfigureAwait(false);
        bool drawn = await call.YesAsync("includeGeometry").ConfigureAwait(false);
        int srid = await SrOfAsync(call, "outSR").ConfigureAwait(false) ?? MapSrOf(call);
        FileColumn[] columns = [.. found.Columns.Select(c => new FileColumn(c.Name.Equals("objectid", StringComparison.OrdinalIgnoreCase) ? "source_objectid" : c.Name, c.Kept, c.Length, c.Alias))];
        FileTable table = await ShapedAsync(call, new FileTable("OverlayEvents", columns, found.Rows, drawn ? found.IsLine ? GeometryKind.MultiLineString : GeometryKind.Point : null), srid,
            GeometryOrdinates.None).ConfigureAwait(false);
        return Finished(call, "overlayEvents", new JsonObject { ["url"] = await LrsFiles.GeodatabaseAsync(call, [table]).ConfigureAwait(false) }, $"Number of rows: {found.Rows.Count}");
    }

    /// <summary>A table with its shapes in another coordinate system, or without them when it is none of shapes.</summary>
    private static async Task<FileTable> ShapedAsync(Call call, FileTable table, int srid, GeometryOrdinates keep)
    {
        if (table.Shape is null)
        {
            return table with { Rows = [.. table.Rows.Select(r => (r.Values, (Geometry?)null))] };
        }

        IReadOnlyList<Geometry> there = await ProjectAsync(call, [.. table.Rows.Select(r => r.Shape).OfType<Geometry>().Select(s => Ordinates.Keep(s, keep))], call.Srid, srid).ConfigureAwait(false);
        int next = 0;
        return table with { Srid = srid, Rows = [.. table.Rows.Select(r => (r.Values, r.Shape is null ? null : there[next++]))] };
    }

    // ------------------------------------------------------------------------------------------------ which edits

    /// <summary>The three times a system elsewhere asks with: when it last asked, and which moment of the routes it wants now and wanted then.</summary>
    private sealed record Since(DateTimeOffset? Invoked, DateTimeOffset? Moment, DateTimeOffset? LastMoment)
    {
        /// <summary>Whether an edit of the log is one it does not know yet.</summary>
        public bool Is(SheetRow row)
        {
            bool now = Moment is null || LrsSheet.Active(row, Moment);
            return Invoked is null || row.Moment(LrsField.TransactionDate) > Invoked ? now
                : Moment is not null && LastMoment is not null && now && !LrsSheet.Active(row, LastMoment);
        }
    }

    private static async Task<Since> SinceAsync(Call call) => new(await call.MomentAsync("lastInvokedTime").ConfigureAwait(false), await call.MomentAsync("lrsTime").ConfigureAwait(false),
        await call.MomentAsync("lastLrsTime").ConfigureAwait(false));

    private static async Task<SheetRow[]> EditsAsync(Call call, LrsEditor editor, LrsNetwork network, Since since) =>
        [.. (await editor.Sheet.ReadAsync(new LrsAsk(call.Definition.EditLogTableId, Network: network.Id), call.Cancellation).ConfigureAwait(false)).Where(since.Is).OrderBy(r => r.ObjectId)];

    // ------------------------------------------------------------------------------------------------ events of others

    private static readonly (string Name, RouteActivity Activity, EventRule[] Rules)[] Behaviors =
    [
        ("calibrateRule", RouteActivity.Calibrate, [EventRule.StayPut, EventRule.Retire, EventRule.Move]),
        ("retireRule", RouteActivity.Retire, [EventRule.StayPut, EventRule.Retire, EventRule.Move, EventRule.Snap]),
        ("reassignRule", RouteActivity.Reassign, [EventRule.StayPut, EventRule.Retire, EventRule.Move, EventRule.Snap]),
        ("extendRule", RouteActivity.Extend, [EventRule.StayPut, EventRule.Retire, EventRule.Move, EventRule.Cover]),
        ("realignRule", RouteActivity.Realign, [EventRule.StayPut, EventRule.Retire, EventRule.Move, EventRule.Snap, EventRule.Cover]),
        ("reverseRule", RouteActivity.Reverse, [EventRule.StayPut, EventRule.Retire, EventRule.Move]),
        ("cartoRealignRule", RouteActivity.CartoRealign, [EventRule.HonorRouteMeasure]),
    ];

    private const string Number = "number";

    private static async Task<JsonNode> RelocateEventAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);

        if ((await call.AskedAsync("eventName").ConfigureAwait(false))?.Trim('"', ' ') is { Length: > 0 } name)
        {
            throw Not($"No external event called '{name}' is registered with this linear referencing system. Send the events in 'eventLocations' and what becomes of them in 'eventBehaviors'.");
        }

        JsonElement[] sent = await call.ListAsync("eventLocations").ConfigureAwait(false);

        if (sent.Length > MostRelocated)
        {
            throw Not($"{sent.Length:N0} events were sent, and {MostRelocated:N0} are relocated at once.");
        }

        JsonElement behaviors = await call.JsonAsync("eventBehaviors").ConfigureAwait(false) ?? throw new ExtensionCallException(400, Missing, "'eventBehaviors' is required.");
        Dictionary<RouteActivity, EventRule> rules = [];

        foreach ((string rule, RouteActivity activity, EventRule[] allowed) in Behaviors)
        {
            if (TextOf(behaviors, rule) is { Length: > 0 } said)
            {
                rules[activity] = allowed.Where(a => ("esri" + a).Equals(said, StringComparison.OrdinalIgnoreCase)).Select(a => (EventRule?)a).FirstOrDefault()
                    ?? throw Not($"'{rule}' is {string.Join(", ", allowed.Select(a => "esri" + a))}.");
            }
        }

        string format = await WordAsync(call, "outputFormat", "FGDB", "JSON", "CSV").ConfigureAwait(false);
        bool drawn = format != "CSV" && await call.YesAsync("includeEventGeometries").ConfigureAwait(false);
        Since since = await SinceAsync(call).ConfigureAwait(false);
        LrsEditor editor = call.Systems.Open(call.Lrs);

        // Layers below nought are the operation's own: the events are followed as those of the system are, and nothing is written.
        LrsEvent points = new() { Name = "Events", LayerId = -1, NetworkId = network.Id, Rules = rules };
        LrsEvent lines = points with { LayerId = -2, IsLine = true, Spans = network.SupportsLines };
        List<(LrsEvent Of, SheetRow Row, Dictionary<string, object?> Was)> events = [];

        for (int i = 0; i < sent.Length; i++)
        {
            string route = TextOf(sent[i], "routeId") ?? throw Not($"Event {i + 1} has no 'routeId'.");
            double? measure = NumberOf(sent[i], "measure"), from = NumberOf(sent[i], "fromMeasure") ?? (NumberOf(sent[i], "toMeasure") is null ? null : measure), to = NumberOf(sent[i], "toMeasure");

            if (from is null != to is null || (from is null && measure is null))
            {
                throw Not($"Event {i + 1} needs a 'measure', or a 'fromMeasure' and a 'toMeasure'.");
            }

            LrsEvent of = to is null ? points : lines;
            Dictionary<string, object?> values = new()
            {
                [Number] = (long)i, [LrsField.EventId] = TextOf(sent[i], "eventId") ?? (i + 1).ToString(CultureInfo.InvariantCulture), [LrsField.RouteId] = route,
                [LrsField.FromDate] = DateOf(sent[i], "fromDate"), [LrsField.ToDate] = DateOf(sent[i], "toDate"), [of.From] = to is null ? measure : from,
            };

            if (to is not null)
            {
                values[LrsField.ToMeasure] = to;
                values[LrsField.ToRouteId] = network.SupportsLines ? TextOf(sent[i], "toRouteId") : null;
            }

            SheetRow row = editor.Sheet.Add(of.LayerId, null, values);
            await editor.GenerateEventsAsync(of, [row], call.Cancellation).ConfigureAwait(false);
            events.Add((of, row, new Dictionary<string, object?>(values)));
        }

        HashSet<string> named = [.. events.SelectMany(e => new[] { e.Was[LrsField.RouteId] as string, e.Was.GetValueOrDefault(LrsField.ToRouteId) as string }).OfType<string>().Select(r => r.ToUpperInvariant())];

        foreach (SheetRow row in await EditsAsync(call, editor, network, since).ConfigureAwait(false))
        {
            // An event between two routes lies on those in the middle too, so on a network of lines every edit counts.
            if (LrsEditLog.Read(call.Definition, row) is { } edit)
            {
                await editor.FollowAsync(points, edit, call.Cancellation).ConfigureAwait(false);
                await editor.FollowAsync(lines, edit, call.Cancellation).ConfigureAwait(false);
            }
        }

        FileColumn Text(string column) => new(column, FieldType.Text, 255);
        FileColumn Date(string column) => new(column, FieldType.Date);
        string[] sides = ["New", "Previous"];
        FileColumn[] columns = [Text("Event_ID"), .. sides.SelectMany(s => new[]
        {
            Text(s + "_Route_ID"), Text(s + "_To_Route_ID"), Text(s + "_Route_Name"), Text(s + "_To_Route_Name"), Date(s + "_Start_Date"), Date(s + "_End_Date"),
            Text(s + "_From_Measure"), Text(s + "_To_Measure"),
        })];
        ILookup<long, SheetRow> now = editor.Sheet.All.Where(r => r.LayerId is -1 or -2 && !r.IsGone).ToLookup(r => (long)r.Number(Number)!);
        List<(object?[], Geometry?)> rows = [];

        for (int i = 0; i < events.Count; i++)
        {
            (LrsEvent of, _, Dictionary<string, object?> was) = events[i];
            SheetRow before = new(of.LayerId, 0, Guid.Empty, null, was);
            SheetRow[] after = [.. now[i].OrderBy(r => LrsSheet.From(r) ?? DateTimeOffset.MinValue).ThenBy(r => r.Number(of.From))];

            // An event no edit moved is not handed out: the file holds what changed.
            if (after.Length == 1 && Same(after[0], before, of))
            {
                continue;
            }

            foreach (SheetRow? one in after.Length == 0 ? new SheetRow?[] { null } : after)
            {
                rows.Add(([was[LrsField.EventId], .. await SideAsync(one, of).ConfigureAwait(false), .. await SideAsync(before, of).ConfigureAwait(false)], one?.Shape));
            }
        }

        string url;

        if (drawn)
        {
            // Points and lines are two feature classes, for one holds only one kind.
            List<FileTable> tables = [];

            foreach ((string title, GeometryKind kind, bool line) in new[] { ("Point_Events", GeometryKind.Point, false), ("Line_Events", GeometryKind.MultiLineString, true) })
            {
                (object?[], Geometry?)[] some = [.. rows.Where(r => (r.Item1[^1] is not null) == line)];

                if (some.Length > 0 || (tables.Count == 0 && line))
                {
                    tables.Add(await ShapedAsync(call, new FileTable(title, columns, some, kind), MapSrOf(call), GeometryOrdinates.None).ConfigureAwait(false));
                }
            }

            url = format == "FGDB" ? await LrsFiles.GeodatabaseAsync(call, tables).ConfigureAwait(false)
                : tables.Count == 1 ? await LrsFiles.TextAsync(call, ".json", LrsFiles.FeatureSet(tables[0]).ToJsonString()).ConfigureAwait(false) : await LrsFiles.JsonAsync(call, tables).ConfigureAwait(false);
        }
        else
        {
            FileTable table = new("Relocated_Events", columns, rows);
            url = format switch
            {
                "FGDB" => await LrsFiles.GeodatabaseAsync(call, [await ShapedAsync(call, table, 0, GeometryOrdinates.None).ConfigureAwait(false)]).ConfigureAwait(false),
                "JSON" => await LrsFiles.TextAsync(call, ".json", LrsFiles.FeatureSet(table).ToJsonString()).ConfigureAwait(false),
                _ => await LrsFiles.TextAsync(call, ".csv", LrsFiles.Csv(table)).ConfigureAwait(false),
            };
        }

        return Finished(call, "relocateEvent", new JsonObject { ["url"] = url, ["invokedTime"] = call.Now.ToUnixTimeMilliseconds() }, $"Number of rows: {rows.Count}");

        static bool Same(SheetRow a, SheetRow b, LrsEvent of) => ((string[])[LrsField.RouteId, LrsField.ToRouteId]).All(f => string.Equals(a.Text(f), b.Text(f), StringComparison.OrdinalIgnoreCase))
            && ((string[])[of.From, LrsField.ToMeasure]).All(f => Math.Abs((a.Number(f) ?? 0) - (b.Number(f) ?? 0)) < 1e-6) && LrsSheet.From(a) == LrsSheet.From(b) && LrsSheet.To(a) == LrsSheet.To(b);

        async Task<object?[]> SideAsync(SheetRow? row, LrsEvent of)
        {
            if (row is null)
            {
                return new object?[8];
            }

            string? to = row.Text(LrsField.ToRouteId);
            return [row.Text(LrsField.RouteId), to, await NameAsync(row.Text(LrsField.RouteId), row).ConfigureAwait(false), await NameAsync(to, row).ConfigureAwait(false),
                LrsSheet.From(row), LrsSheet.To(row), Said(row.Number(of.From)), of.IsLine ? Said(row.Number(LrsField.ToMeasure)) : null];
        }

        string? Said(double? measure) => measure is { } m ? Rounded(m, network).ToString(CultureInfo.InvariantCulture) : null;

        async Task<string?> NameAsync(string? route, SheetRow row) => route is null ? null
            : (await editor.RecordAsync(network, route, LrsSheet.From(row), LrsSheet.To(row), call.Cancellation).ConfigureAwait(false))?.Text(LrsField.RouteName);
    }

    // ------------------------------------------------------------------------------------------------ a network

    private static async Task<JsonNode> ExportNetworkAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        Since since = await SinceAsync(call).ConfigureAwait(false);

        if ((since.Invoked, since.Moment, since.LastMoment) is not ((null, null, null) or (not null, null, null) or (not null, not null, not null)))
        {
            throw Not("Send none of the three times for the whole network, 'lastInvokedTime' alone for what was edited since, or all three.");
        }

        string format = await WordAsync(call, "outputFormat", "FGDB", "JSON").ConfigureAwait(false);
        int digits = await call.WholeAsync("precision").ConfigureAwait(false) ?? Math.Max(network.Precision, 6);

        if (digits is < 0 or > 15)
        {
            throw Not("'precision' is a number of decimal places, 0 to 15.");
        }

        int? wkid = await call.WholeAsync("outputSrWkid").ConfigureAwait(false);
        int srid = wkid is { } w ? ArcGisGeometryReaderCanonical(w) : MapSrOf(call);
        string translated = (await call.AskedAsync("lrmTranslations").ConfigureAwait(false))?.Trim('"', '[', ']', ' ') ?? string.Empty;
        LrsNetwork[] targets = [.. translated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t =>
            int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && call.Definition.Network(id) is { } there && there != network ? there
                : throw Not($"'{t}' in 'lrmTranslations' is not another network of this system."))];
        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        IReadOnlyList<SheetRow> routes;

        if (since.Invoked is null)
        {
            routes = await editor.Sheet.ReadAsync(new LrsAsk(network.LayerId), call.Cancellation).ConfigureAwait(false);
        }
        else
        {
            string[] ids = [.. (await EditsAsync(call, editor, network, since).ConfigureAwait(false)).SelectMany(e => new[] { e.Text(LrsField.RouteId), e.Text(LrsField.ToRouteId) }).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            routes = await editor.Sheet.RoutesAsync(network, ids, call.Cancellation).ConfigureAwait(false);

            if (since.Moment is { } at)
            {
                // A route that is not there at the time is handed out with its end, or nobody would learn that it ended.
                routes = [.. routes.GroupBy(r => r.Text(LrsField.RouteId), StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.FirstOrDefault(r => LrsSheet.Active(r, at)) ?? g.OrderBy(r => LrsSheet.To(r) ?? DateTimeOffset.MaxValue).Last())];
            }
        }

        routes = [.. routes.OrderBy(r => r.Text(LrsField.RouteId), StringComparer.Ordinal).ThenBy(r => LrsSheet.From(r) ?? DateTimeOffset.MinValue)];
        double Cut(double measure) => Math.Round(measure, digits);
        FileColumn Text(string name, int length = 255) => new(name, FieldType.Text, length);
        FileColumn Whole(string name) => new(name, FieldType.Integer);
        FileColumn Measure(string name) => new(name, FieldType.Double);
        FileColumn[] dates = [new("Start_Date", FieldType.Date), new("End_Date", FieldType.Date)];
        List<(object?[], Geometry?)> lines = [], gaps = [], shared = [], elsewhere = [];
        HashSet<(string, string, double, double, DateTimeOffset?)> told = [];

        foreach (SheetRow route in routes)
        {
            string id = route.Text(LrsField.RouteId) ?? string.Empty;
            RouteLine line = RouteLine.Of(route.Shape);
            (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(route), LrsSheet.To(route));
            lines.Add(([(long)network.Id, id, line.Range is { } range ? Cut(range.From) : null, line.Range is { } end ? Cut(end.To) : null, from, to], route.Shape));
            gaps.AddRange(LrsQueries.GapsOf(line).Select(g => ((object?[])[id, Cut(g.From), Cut(g.To), (long)network.Gap, from, to], (Geometry?)null)));

            foreach (LrsNetwork target in targets)
            {
                DateTimeOffset? at = from ?? to?.AddTicks(-1);
                (IReadOnlyList<Translated> there, _) = await questions.TranslateAsync(network, new RouteAsk(id), [target], at, call.Cancellation).ConfigureAwait(false);

                foreach (Translated one in there)
                {
                    RouteLine piece = RouteLine.Of((await editor.Sheet.RouteAsync(target, one.RouteId, at, call.Cancellation).ConfigureAwait(false))?.Shape).Between(one.From, one.To);
                    elsewhere.AddRange(line.Locate(piece, call.Definition.Tolerance).Where(s => s.To > s.From).Select(s =>
                        ((object?[])[id, Cut(s.From), Cut(s.To), (long)target.Id, one.RouteId, Cut(one.From), Cut(one.To), from, to], (Geometry?)null)));
                }
            }
        }

        // Routes that run together are told once for each pair, whichever of them was looked at.
        if (!network.SupportsLines)
        {
            foreach (string id in routes.Select(r => r.Text(LrsField.RouteId)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                (_, IReadOnlyList<Concurrent> together) = await questions.ConcurrentAsync(network, new RouteAsk(id), since.Moment, since.Moment, call.Cancellation).ConfigureAwait(false);

                foreach (IGrouping<int, Concurrent> section in together.GroupBy(t => t.Section))
                {
                    if (section.FirstOrDefault(s => s.IsDominant) is not { } first)
                    {
                        continue;
                    }

                    string dominant = first.Route.Text(LrsField.RouteId) ?? string.Empty;
                    shared.AddRange(section.Where(s => !ReferenceEquals(s, first) && told.Add((dominant, s.Route.Text(LrsField.RouteId) ?? string.Empty, Cut(first.From), Cut(first.To), s.Begins)))
                        .Select(s => ((object?[])[dominant, Cut(first.From), Cut(first.To), s.Route.Text(LrsField.RouteId), Cut(s.From), Cut(s.To), s.Begins, s.Ends], (Geometry?)null)));
                }
            }
        }

        FileTable[] tables =
        [
            await ShapedAsync(call, new FileTable("Route", [Whole("Network_ID"), Text("Route_ID"), Measure("Start_Measure"), Measure("End_Measure"), .. dates], lines, GeometryKind.MultiLineString),
                srid, GeometryOrdinates.M).ConfigureAwait(false),
            new("ExportDetails", [new("LRS_Time", FieldType.Date), new("Last_LRS_Time", FieldType.Date), new("Invoked_Time", FieldType.Date), new("Last_Invoked_Time", FieldType.Date),
                Whole("Out_Sr_Wkid"), Whole("Precision"), Text("Lrm_Translations", 100)],
                [([since.Moment, since.LastMoment, call.Now, since.Invoked, (long)(wkid ?? srid), (long)digits, translated.Length == 0 ? null : translated], null)]),
            new("Networks", [Whole("Network_ID"), Text("Network_Name", 100), Whole("Units_of_Measure")],
                [.. targets.Prepend(network).Select(n => ((object?[])[(long)n.Id, n.Name, (long)NumberOf(n.Unit)], (Geometry?)null))]),
            new("Gap", [Text("Route_ID"), Measure("Gap_Start_Measure"), Measure("Gap_End_Measure"), Whole("Gap_Type"), .. dates], gaps),
            new("Concurrency", [Text("Dominant_Route_ID"), Measure("Dominant_Start_Measure"), Measure("Dominant_End_Measure"), Text("Subordinate_Route_ID"),
                Measure("Subordinate_Start_Measure"), Measure("Subordinate_End_Measure"), .. dates], shared),
            new("LrmTranslation", [Text("Base_Route_ID"), Measure("Base_Start_Measure"), Measure("Base_End_Measure"), Whole("Translated_Network_ID"), Text("Translated_Route_ID"),
                Measure("Translated_Start_Measure"), Measure("Translated_End_Measure"), .. dates], elsewhere),
        ];
        string url = format == "FGDB" ? await LrsFiles.GeodatabaseAsync(call, tables).ConfigureAwait(false) : await LrsFiles.JsonAsync(call, tables).ConfigureAwait(false);
        return Finished(call, "exportNetwork", new JsonObject { ["url"] = url, ["invokedTime"] = call.Now.ToUnixTimeMilliseconds() }, $"Number of exported routes: {lines.Count}");
    }

    private static int ArcGisGeometryReaderCanonical(int wkid) => Graticula.Api.ArcGis.ArcGisGeometryReader.Canonical(wkid);

    /// <summary>The number Esri's units have in its <c>esriUnits</c> and <c>esriSRUnit</c> lists.</summary>
    private static int NumberOf(LrsUnit unit) => unit switch
    {
        LrsUnit.Meters => 9,
        LrsUnit.Kilometers => 10,
        LrsUnit.Feet => 3,
        LrsUnit.FeetUs => 9003,
        LrsUnit.Yards => 4,
        LrsUnit.Miles => 5,
        LrsUnit.MilesUs => 9035,
        _ => 6,
    };
}
