using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Host.Mcp;
using Graticula.Host.Quality;
using Graticula.Host.Runs;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Reports;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Reports;

/// <summary>A report as it was made.</summary>
/// <param name="Document">What it says.</param>
/// <param name="Data">Whether any of its parts had something to show.</param>
internal sealed record MadeReport(ReportDocument Document, bool Data);

/// <summary>
/// Reads what a report says — ADR-404 §5.3 — through this server's own REST doors as the one it is made for: what a layer shows them there
/// is what the report shows, with the same views, filters and rows, and nothing here decides a second time who may see what.
/// </summary>
internal sealed class ReportMaker
{
    private const int MostAnswer = 32 * 1024 * 1024, MostGroups = 2000;

    private readonly HttpContext _carrier;
    private readonly RequestPrincipal _who;
    private readonly InProcessRest _door;
    private readonly string _language;
    private readonly ReportWords _words;
    private readonly CultureInfo _culture;
    private readonly DateTimeOffset _now;
    private readonly Dictionary<QualityLayer, JsonObject> _layers = [];
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;

    /// <summary>What the last map did not draw, for who may change the report.</summary>
    private string? _left;

    public ReportMaker(HttpContext carrier, RequestPrincipal who, string? language, DateTimeOffset now)
    {
        (_carrier, _who, _now) = (carrier, who, now);
        _language = ReportWords.Known(language);
        _words = ReportWords.In(_language);
        _culture = ReportWords.Culture(_language);
        _door = new InProcessRest(carrier, carrier.RequestServices.GetRequiredService<McpPipeline>().Pipeline ?? throw new InvalidOperationException("The server is starting."),
            TimeSpan.FromMinutes(2), MostAnswer, who, "Graticula-Report", synchronising: false);
    }

    /// <summary>Why a part could not be read is the report's own words; the server's are kept for its author.</summary>
    private sealed class PartException(string message, int status = 0) : Exception(message)
    {
        /// <summary>What the server answered, where it was the server that refused.</summary>
        public int Status { get; } = status;
    }

    /// <summary>Reads every part, and says of each how it went.</summary>
    /// <param name="report">The report.</param>
    /// <param name="title">What it is called.</param>
    /// <param name="organisation">Whose it is, at the foot of its pages.</param>
    /// <param name="said">What each part came to.</param>
    /// <param name="cancellation">Ends it.</param>
    public async Task<MadeReport> MakeAsync(ReportDefinition report, string title, string organisation, RunResults said, CancellationToken cancellation)
    {
        _zone = report.Zone;
        List<ReportBlock> blocks = [];
        bool any = false;
        JsonObject[] states = [.. report.Parts.Select(p => new JsonObject { ["id"] = p.Id, ["name"] = p.Title, ["kind"] = p.Kind, ["state"] = "waiting" })];
        Array.ForEach(states, said.Add);

        for (int i = 0; i < report.Parts.Count; i++)
        {
            ReportPart part = report.Parts[i];
            JsonObject state = states[i];
            string? why = null;
            _left = null;

            try
            {
                (ReportBlock block, bool data) = await PartAsync(part, cancellation).ConfigureAwait(false);
                blocks.Add(block);
                any |= data;
            }
            catch (Exception failed) when (failed is PartException or RunException)
            {
                why = failed.Message;
            }

            if (why is not null)
            {
                blocks.Add(new TextBlock(part.Title ?? Named(part), _words.Unread));
            }

            said.Set(state, s => (s["state"], s["why"]) = (why is null ? "done" : "failed", why ?? _left));
        }

        (double width, double height) = report.Paper switch { "a3" => (841.9, 1190.6), "letter" => (612d, 792d), _ => (595.3, 841.9) };
        List<string> under = report.Under is { } words ? [words] : [];
        under.Add(ReportWords.Fill(_words.Made, Moment(_now)));

        return new MadeReport(new ReportDocument(
            report.Landscape ? height : width, report.Landscape ? width : height, title, under, organisation, _language, _language == "ar",
            (page, all) => ReportWords.Fill(_words.Page, page.ToString(_culture), all.ToString(_culture)), part => part.ToString(part is > 0 and < 0.01 ? "P1" : "P0", _culture), blocks), any);
    }

    /// <summary>What a part without a title is called where it could not be made: as the list of the report's parts calls it.</summary>
    private string? Named(ReportPart part)
    {
        int kind = Array.IndexOf(["numbers", "chart", "table", "map", "quality"], part.Kind);
        string? of = part.Layer is { } layer ? _layers.GetValueOrDefault(layer)?["name"]?.ToString() ?? layer.Service.Split('/')[^1] : null;
        return kind < 0 ? null : of is null ? _words.Kinds.Split('|')[kind] : $"{_words.Kinds.Split('|')[kind]} – {of}";
    }

    private async Task<(ReportBlock Block, bool Data)> PartAsync(ReportPart part, CancellationToken cancellation) => part.Kind switch
    {
        "text" => (new TextBlock(part.Title, part.Text!), false),
        "break" => (new BreakBlock(), false),
        "numbers" => await NumbersAsync(part, cancellation).ConfigureAwait(false),
        "chart" => await ChartAsync(part, cancellation).ConfigureAwait(false),
        "table" => await TableAsync(part, cancellation).ConfigureAwait(false),
        "map" => await MapAsync(part, cancellation).ConfigureAwait(false),
        _ => await QualityAsync(part, cancellation).ConfigureAwait(false),
    };

    // ------------------------------------------------------------------------------------------------------ a layer

    private static string Url(QualityLayer layer) =>
        $"/rest/services/{string.Join('/', layer.Service.Split('/').Select(Uri.EscapeDataString))}/FeatureServer/{layer.Layer.ToString(CultureInfo.InvariantCulture)}";

    private async Task<JsonObject> SendAsync(RestRequest request, CancellationToken cancellation)
    {
        RestAnswer answer = await _door.SendAsync(request, cancellation).ConfigureAwait(false);
        JsonNode? error = answer.Json?["error"];

        return answer.Refused || error is not null || answer.Json is not JsonObject read
            ? throw new PartException((error as JsonObject)?["message"]?.ToString() ?? (error is JsonValue said ? said.ToString() : $"The server answered {answer.Status}."),
                int.TryParse((error as JsonObject)?["code"]?.ToString(), out int code) ? code : answer.Status) : read;
    }

    private async Task<JsonObject> LayerAsync(QualityLayer layer, CancellationToken cancellation)
    {
        if (!_layers.TryGetValue(layer, out JsonObject? known))
        {
            try
            {
                _layers[layer] = known = await SendAsync(new RestRequest("GET", Url(layer), Query: new Dictionary<string, string> { ["f"] = "json" }), cancellation).ConfigureAwait(false);
            }
            catch (PartException gone) when (gone.Status is 400 or 401 or 403 or 404 or 499)
            {
                throw new PartException($"The layer '{layer.Service.Split('/')[^1]}' is gone or is not shared with you.");
            }

            NameTypes(known);
        }

        return known;
    }

    /// <summary>
    /// Gives a layer's fields the names its subtypes give their codes, as a domain of the field's own would: the code of a subtype, and a code
    /// that only the subtypes' domains name, where they all name it alike.
    /// </summary>
    internal static void NameTypes(JsonObject layer)
    {
        List<JsonObject> types = [.. (layer["types"] as JsonArray ?? []).OfType<JsonObject>()];

        void Give(string field, IEnumerable<(string? Code, string? Name)> names)
        {
            if (FieldOf(layer, field) is { } of && of["domain"] is not JsonObject)
            {
                JsonArray coded = [.. names.Where(n => n is { Code.Length: > 0, Name.Length: > 0 }).GroupBy(n => n.Code).Where(g => g.Select(n => n.Name).Distinct().Count() == 1)
                    .Select(g => (JsonNode)new JsonObject { ["code"] = g.Key, ["name"] = g.First().Name })];

                if (coded.Count > 0)
                {
                    of["domain"] = new JsonObject { ["type"] = "codedValue", ["codedValues"] = coded };
                }
            }
        }

        if (layer["typeIdField"]?.ToString() is { Length: > 0 } type)
        {
            Give(type, types.Select(t => (t["id"]?.ToString(), t["name"]?.ToString())));
        }

        foreach (IGrouping<string, KeyValuePair<string, JsonNode?>> field in types.SelectMany(t => t["domains"] as JsonObject ?? []).GroupBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
        {
            Give(field.Key, field.SelectMany(d => d.Value?["codedValues"] as JsonArray ?? []).Select(c => (c?["code"]?.ToString(), c?["name"]?.ToString())));
        }
    }

    private Task<JsonObject> QueryAsync(ReportPart part, Dictionary<string, string> form, CancellationToken cancellation, string door = "query")
    {
        form["f"] = "json";
        form["where"] = Where(part);
        return SendAsync(new RestRequest("POST", $"{Url(part.Layer!)}/{door}", Form: form), cancellation);
    }

    private DateTimeOffset? From(ReportPart part) => part.During switch { "day" => _now.AddDays(-1), "week" => _now.AddDays(-7), "month" => _now.AddDays(-30), "year" => _now.AddYears(-1), _ => null };

    private string Where(ReportPart part)
    {
        string where = part.Where is { } own ? $"({own})" : "1=1";
        return From(part) is { } from ? $"{where} AND {Field(part.DateField!)} >= TIMESTAMP '{from.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}'" : where;
    }

    /// <summary>A field's name as a clause may hold it. It is one of the layer's or the query refuses it; this keeps it one word.</summary>
    private static string Field(string name) =>
        name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.') ? name : throw new PartException($"'{name}' is not the name of a field.");

    private string? Span(ReportPart part) => part.During switch { "day" => _words.Day, "week" => _words.Week, "month" => _words.Month, "year" => _words.Year, _ => null };

    private static string? Notes(params string?[] notes) => string.Join(' ', notes.OfType<string>()) is { Length: > 0 } all ? all : null;

    private static JsonObject? FieldOf(JsonObject layer, string name) =>
        (layer["fields"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(f => string.Equals(f["name"]?.ToString(), name, StringComparison.OrdinalIgnoreCase));

    private static string Called(JsonObject layer, string name) => FieldOf(layer, name)?["alias"]?.ToString() is { Length: > 0 } alias ? alias : name;

    private static bool IsDate(JsonObject? field) => field?["type"]?.ToString() is "esriFieldTypeDate" or "esriFieldTypeTimestampOffset";

    private static bool IsNumber(JsonObject? field) =>
        field?["type"]?.ToString() is "esriFieldTypeSmallInteger" or "esriFieldTypeInteger" or "esriFieldTypeBigInteger" or "esriFieldTypeSingle" or "esriFieldTypeDouble" or "esriFieldTypeOID"
            && field["domain"]?["codedValues"] is null;

    private string Number(double value) => value.ToString(value == Math.Floor(value) ? "#,##0" : Math.Abs(value) < 1 ? "0.####" : "#,##0.##", _culture);

    private string Moment(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _zone).ToString("g", _culture);

    private string Day(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _zone).ToString("d", _culture);

    private static double? Double(JsonNode? value) =>
        value is JsonValue v && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : null;

    /// <summary>A value as its field shows it.</summary>
    private string Shown(JsonObject? field, JsonNode? value)
    {
        if (value is null || value.ToString() is not { Length: > 0 } text)
        {
            return string.Empty;
        }

        if ((field?["domain"]?["codedValues"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => c["code"]?.ToString() == text)?["name"]?.ToString() is { } name)
        {
            return name;
        }

        if (IsDate(field) && Double(value) is { } ms)
        {
            DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
            // A day is kept as its midnight; the hours of one are nobody's answer.
            return at.TimeOfDay == TimeSpan.Zero ? at.ToString("d", _culture) : Moment(at);
        }

        // A whole number may be a code, a year or an address, which are not written with separators.
        return field?["type"]?.ToString() is "esriFieldTypeSingle" or "esriFieldTypeDouble" && Double(value) is { } number ? Number(number) : text;
    }

    private static JsonObject Statistic(ReportStatistic of, string identity, string name) =>
        new() { ["statisticType"] = of.Statistic, ["onStatisticField"] = of.Field is null ? identity : Field(of.Field), ["outStatisticFieldName"] = name };

    private static string Identity(JsonObject layer) => layer["objectIdField"]?.ToString() is { Length: > 0 } id ? id : "objectid";

    private string Said(JsonObject layer, ReportStatistic of) => of.Label ?? (of.Field is null ? _words.Count
        : ReportWords.Fill(of.Statistic switch { "sum" => _words.Sum, "avg" => _words.Average, "min" => _words.Least, _ => _words.Most }, Called(layer, of.Field)));

    private string Result(JsonObject layer, ReportStatistic of, JsonNode? value) =>
        value is null ? "—" : of.Statistic is "min" or "max" && IsDate(FieldOf(layer, of.Field!)) ? Shown(FieldOf(layer, of.Field!), value) : Double(value) is { } n ? Number(n) : value.ToString();

    private static IEnumerable<JsonObject> Rows(JsonObject answer) =>
        (answer["features"] as JsonArray ?? []).Select(f => f?["attributes"] as JsonObject).OfType<JsonObject>();

    private static JsonNode? At(JsonObject row, string name) => row.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private async Task<(ReportBlock, bool)> NumbersAsync(ReportPart part, CancellationToken cancellation)
    {
        JsonObject layer = await LayerAsync(part.Layer!, cancellation).ConfigureAwait(false);
        string identity = Identity(layer);
        JsonArray asked = [.. part.Numbers.Select((n, i) => (JsonNode)Statistic(n, identity, $"n{i}")), Statistic(new ReportStatistic("count", null, null), identity, "all_")];
        JsonObject? row = Rows(await QueryAsync(part, new() { ["outStatistics"] = asked.ToJsonString() }, cancellation).ConfigureAwait(false)).FirstOrDefault();

        return (new NumbersBlock(part.Title, Span(part), [.. part.Numbers.Select((n, i) => new ReportNumber(Said(layer, n), Result(layer, n, row is null ? null : At(row, $"n{i}"))))]),
            row is not null && Double(At(row, "all_")) > 0);
    }

    private async Task<(ReportBlock, bool)> ChartAsync(ReportPart part, CancellationToken cancellation)
    {
        JsonObject layer = await LayerAsync(part.Layer!, cancellation).ConfigureAwait(false);
        ReportStatistic of = part.Numbers[0];
        JsonObject? by = FieldOf(layer, part.By!);
        JsonArray asked = [Statistic(of, Identity(layer), "n0")];
        ReportChart kind = part.Chart switch { "pie" => ReportChart.Pie, "line" => ReportChart.Line, "column" => ReportChart.Column, _ => ReportChart.Bar };
        // A title of somebody's own does not say what is counted or added up; the line under it does.
        string says = ReportWords.Fill(_words.By, Said(layer, of), Called(layer, part.By!)), title = part.Title ?? says;
        string? measure = part.Title is null ? null : says;

        if (part.Period is { } period && IsDate(by))
        {
            JsonObject bin = new()
            {
                ["type"] = "dateBin", ["onField"] = Field(part.By!), ["firstDayOfWeek"] = 1, ["parameters"] = new JsonObject { ["unit"] = period, ["number"] = 1, ["returnFullIntervalBin"] = true },
            };
            JsonObject answer = await QueryAsync(part, new() { ["bin"] = bin.ToJsonString(), ["outStatistics"] = asked.ToJsonString() }, cancellation, "queryBins").ConfigureAwait(false);
            List<JsonObject> bins = [.. Rows(answer).Where(r => At(r, "lowerBoundary") is not null)];
            bool any = bins.Count > 0;

            // The newest, where there are more than a chart holds.
            ChartValue[] times = [.. bins.TakeLast(ReportDefinition.MostBars).Select(r => Value(Period(period, At(r, "lowerBoundary")), At(r, "n0"), of.Statistic is "count" or "sum") with { Open = !Over(period, At(r, "lowerBoundary")) })];
            string? open = times.Length > 0 && times[^1].Open ? ReportWords.Fill(_words.NotOver, times[^1].Label) : null;
            string? cut = bins.Count > times.Length ? ReportWords.Fill(_words.Since, times[0].Label) : null;
            return (new ChartBlock(title, any ? Notes(Span(part), cut, open) : Notes(_words.Nothing, Span(part)), kind == ReportChart.Pie ? ReportChart.Column : kind, times, Number, measure), any);
        }

        JsonObject groups = await QueryAsync(part, new()
        {
            ["outStatistics"] = asked.ToJsonString(), ["groupByFieldsForStatistics"] = Field(part.By!), ["orderByFields"] = "n0 DESC", ["resultRecordCount"] = MostGroups.ToString(CultureInfo.InvariantCulture),
        }, cancellation).ConfigureAwait(false);
        // Nothing and an empty text are the same to a reader.
        List<(string Label, double? Value)> all = [.. Rows(groups).Select(r => (Label: Shown(by, At(r, part.By!)) is { Length: > 0 } said ? said : _words.NoValue, Value: Double(At(r, "n0"))))
            .GroupBy(r => r.Label).Select(g => (g.Key, g.Count() == 1 || of.Statistic is not ("count" or "sum") ? g.First().Value : g.Sum(r => r.Value)))];
        int most = kind == ReportChart.Pie ? Math.Min(part.Most, ReportComposer.MostSlices) : part.Most;
        bool sums = of.Statistic is "count" or "sum" && !groups.ContainsKey("exceededTransferLimit");

        if (kind == ReportChart.Pie)
        {
            all = [.. all.Where(v => v.Value > 0)];
        }

        List<(string Label, double? Value)> shown = all.Count <= most ? all : sums ? [.. all.Take(most - 1)] : [.. all.Take(most)];
        string? left = all.Count > most && !sums ? ReportWords.Fill(_words.Groups, most.ToString(_culture)) : null;

        if (part.Order == "name")
        {
            shown = [.. shown.OrderBy(v => Regex.Replace(v.Label, "[0-9]+", n => n.Value.PadLeft(12, '0')), StringComparer.Create(_culture, ignoreCase: true))];
        }

        if (all.Count > most && sums)
        {
            shown.Add((_words.Others, all.Skip(most - 1).Sum(v => v.Value)));
        }

        return (new ChartBlock(title, shown.Count == 0 ? Notes(_words.Nothing, Span(part)) : Notes(Span(part), left), kind,
            [.. shown.Select(v => new ChartValue(v.Label, v.Value, v.Value is { } n ? Number(n) : "—"))], Number, measure), shown.Count > 0);
    }

    private ChartValue Value(string label, JsonNode? value, bool zero) =>
        Double(value) is { } n ? new ChartValue(label, n, Number(n)) : zero ? new ChartValue(label, 0, Number(0)) : new ChartValue(label, null, string.Empty);

    /// <summary>Whether a period that began then is over.</summary>
    private bool Over(string period, JsonNode? from)
    {
        if (Double(from) is not { } ms)
        {
            return true;
        }

        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
        return period switch { "year" => at.AddYears(1), "month" => at.AddMonths(1), "week" => at.AddDays(7), _ => at.AddDays(1) } <= _now;
    }

    /// <summary>A period by its first day. Bins are cut in UTC, and named so.</summary>
    private string Period(string period, JsonNode? from)
    {
        if (Double(from) is not { } ms)
        {
            return from?.ToString() ?? string.Empty;
        }

        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
        return period switch { "year" => at.ToString("yyyy", _culture), "month" => at.ToString("MMM yyyy", _culture), _ => at.ToString("d", _culture) };
    }

    private async Task<(ReportBlock, bool)> TableAsync(ReportPart part, CancellationToken cancellation)
    {
        JsonObject layer = await LayerAsync(part.Layer!, cancellation).ConfigureAwait(false);
        string[] fields = [.. part.Fields.Select(Field)];
        string order = Field(part.Order ?? Identity(layer)) + (part.Descending ? " DESC" : string.Empty);
        JsonObject answer = await QueryAsync(part, new()
        {
            ["outFields"] = string.Join(',', fields), ["orderByFields"] = order, ["returnGeometry"] = "false", ["resultRecordCount"] = part.Most.ToString(CultureInfo.InvariantCulture),
        }, cancellation).ConfigureAwait(false);
        JsonObject?[] shapes = [.. fields.Select(f => FieldOf(layer, f))];
        IReadOnlyList<string>[] rows = [.. Rows(answer).Take(part.Most).Select(r => (IReadOnlyList<string>)[.. fields.Select((f, i) => Shown(shapes[i], At(r, f)))])];
        double all = rows.Length < part.Most ? rows.Length
            : Double((await QueryAsync(part, new() { ["returnCountOnly"] = "true" }, cancellation).ConfigureAwait(false))["count"]) ?? rows.Length;

        return (new TableBlock(part.Title ?? layer["name"]?.ToString(), Notes(rows.Length == 0 ? _words.Nothing : all > rows.Length ? ReportWords.Fill(_words.First, Number(rows.Length), Number(all)) : null, Span(part)),
            [.. fields.Select((f, i) => new TableColumn(Called(layer, f), IsNumber(shapes[i])))], rows), rows.Length > 0);
    }

    // ------------------------------------------------------------------------------------------------------ a map and a check

    private async Task<(ReportBlock, bool)> MapAsync(ReportPart part, CancellationToken cancellation)
    {
        if (await _carrier.RequestServices.GetRequiredService<IWebMapStore>().FindAsync(part.Item!, cancellation).ConfigureAwait(false) is not { Document: { Length: > 0 } content } map
            || !LayerAccess.Evaluate(map.Sharing, map.Owner, _who.Principal, _who.Authorization, map.SharedWith).IsAllowed() || JsonNode.Parse(content) is not JsonObject webMap)
        {
            throw new PartException("There is no web map here that the report may open.");
        }

        int width = 1100, height = part.Height switch { "low" => 480, "high" => 1100, _ => 740 };
        int srid = int.TryParse((webMap["spatialReference"]?["latestWkid"] ?? webMap["spatialReference"]?["wkid"])?.ToString(), out int wkid) ? wkid : 3857;
        JsonObject extent = webMap["initialState"]?["viewpoint"]?["targetGeometry"] is JsonObject at && at["xmin"] is not null ? (JsonObject)at.DeepClone()
            : new JsonObject { ["xmin"] = -180, ["ymin"] = -75, ["xmax"] = 180, ["ymax"] = 80, ["spatialReference"] = new JsonObject { ["wkid"] = 4326 } };
        extent["spatialReference"] ??= new JsonObject { ["wkid"] = srid };
        JsonArray ground = webMap["baseMap"]?["baseMapLayers"] as JsonArray ?? [];
        JsonObject print = new()
        {
            ["mapOptions"] = new JsonObject { ["extent"] = extent, ["spatialReference"] = new JsonObject { ["wkid"] = srid } },
            ["operationalLayers"] = webMap["operationalLayers"]?.DeepClone() ?? new JsonArray(),
            ["baseMap"] = new JsonObject { ["baseMapLayers"] = ground.DeepClone() },
            ["exportOptions"] = new JsonObject { ["outputSize"] = new JsonArray(width, height), ["dpi"] = 96 },
        };

        if (!WebMapPrintRequest.TryParse(print.ToJsonString(), out WebMapPrintRequest? request, out string? unreadable))
        {
            throw new PartException(unreadable ?? "The map could not be read.");
        }

        PrintEndpoints.MapKey key = new();
        (byte[]? png, string? refused, List<string> left) = await PrintEndpoints.DrawMapImageAsync(_carrier, request!, null, cancellation, key).ConfigureAwait(false);

        if (png is null)
        {
            throw new PartException(refused ?? "The map could not be drawn.");
        }

        // Whose ground it is stands below it, where the ground was drawn. OpenStreetMap's is written on the picture.
        string[] credits = [.. ground.OfType<JsonObject>().Where(l => !left.Exists(n => l["title"]?.ToString() is { Length: > 0 } t && n.StartsWith($"'{t}'", StringComparison.Ordinal)))
            .Select(l => l["copyright"]?.ToString() ?? string.Empty).Where(c => c.Length > 0).Distinct()];
        _left = left.Count == 0 ? null : string.Join(" ", left);
        // A layer of one symbol is named beside it; one of several is named above them.
        LegendLine[] legend = !part.Legend ? [] : [.. key.Legend.SelectMany(g => g.Rows is [{ Label.Length: 0 } one] ? [new LegendLine(g.Title, one.Symbol, Whole: true)]
            : g.Rows.Select(r => new LegendLine(r.Label, r.Symbol)).Prepend(new LegendLine(g.Title, null)))];
        return (new PictureBlock(part.Title ?? map.Title, credits.Length == 0 ? null : string.Join(", ", credits), png, width, height, legend, key.Metres, Length), false);
    }

    private string Length(double metres) => metres >= 1000 ? $"{Number(metres / 1000)} km" : $"{Number(metres)} m";

    private async Task<(ReportBlock, bool)> QualityAsync(ReportPart part, CancellationToken cancellation)
    {
        IServiceProvider services = _carrier.RequestServices;

        if (await services.GetRequiredService<IDocumentStore>().FindAsync(part.Item!, cancellation).ConfigureAwait(false) is not { } check || !Documents.IsQuality(check.Kind)
            || !LayerAccess.Evaluate(check.Sharing, check.Owner, _who.Principal, _who.Authorization, check.SharedWith).IsAllowed())
        {
            throw new PartException("There is no data quality check here that the report may open.");
        }

        string title = part.Title ?? check.Title;

        if ((await services.GetRequiredService<QualityStore>().RunsAsync(check.Id, 10, cancellation).ConfigureAwait(false)).FirstOrDefault(r => r.State == "done") is not { Ended: { } ended } last)
        {
            return (new TextBlock(title, _words.NeverRun), false);
        }

        double found = 0;
        List<IReadOnlyList<string>> rows = [];

        foreach (JsonObject rule in last.Results.OfType<JsonObject>())
        {
            double Of(string name) => Double(rule[name]) ?? 0;
            double open = Of("found") - Of("accepted");
            found += open;
            rows.Add([rule["name"]?.ToString() ?? string.Empty, rule["state"]?.ToString() == "done" ? Number(open) + (rule["more"] is null ? string.Empty : "+") : _words.NotChecked, Number(Of("new") + Of("back")), Number(Of("gone"))]);
        }

        return (new TableBlock(title, Notes(rows.Count == 0 ? _words.Nothing : null, ReportWords.Fill(_words.LastRun, Moment(ended))),
            [new(_words.Rule, false), new(_words.Found, true), new(_words.New, true), new(_words.Corrected, true)], rows), found > 0);
    }

    /// <summary>A report as a PDF, and how many pages it has.</summary>
    public static (byte[] Pdf, int Pages) Pdf(IPagedCanvasFactory canvases, ReportDocument report)
    {
        int pages = Pages(canvases, report);
        using IPagedCanvas pdf = canvases.Pdf(report.Width, report.Height, report.Title, report.Language);
        ReportComposer.Draw(report, pdf, pages);
        return (pdf.Finish(), pages);
    }

    /// <summary>How many pages a report has: its foot says so on the first.</summary>
    public static int Pages(IPagedCanvasFactory canvases, ReportDocument report)
    {
        using IPagedCanvas nothing = canvases.Png(report.Width, report.Height, 0, 1);
        return ReportComposer.Draw(report, nothing, 0);
    }

    /// <summary>One page as a picture.</summary>
    public static byte[] Png(IPagedCanvasFactory canvases, ReportDocument report, int page, int pages)
    {
        using IPagedCanvas canvas = canvases.Png(report.Width, report.Height, page, Math.Min(2.4, 1700 / report.Width));
        ReportComposer.Draw(report, canvas, pages);
        return canvas.Finish();
    }
}
