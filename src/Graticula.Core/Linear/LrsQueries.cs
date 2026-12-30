using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>What a location on routes says: a measure, a stretch, or nothing for all of a route.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="ToRouteId">The route it ends on; null for the same.</param>
/// <param name="Measure">The one measure.</param>
/// <param name="From">Where a stretch begins.</param>
/// <param name="To">Where it ends.</param>
public sealed record RouteAsk(string? RouteId, string? ToRouteId = null, double? Measure = null, double? From = null, double? To = null);

/// <summary>A location as it was found.</summary>
/// <param name="Status">ArcGIS's word for how it went.</param>
/// <param name="Shape">The shape; null when there is none.</param>
public sealed record Located(string Status, Geometry? Shape);

/// <summary>A place on a route.</summary>
/// <param name="Route">The route's record.</param>
/// <param name="Line">Its line.</param>
/// <param name="At">The place, with its measure.</param>
/// <param name="Offset">How far what was located is from it, in the layers' units.</param>
public sealed record OnRoute(SheetRow Route, RouteLine Line, RouteVertex At, double Offset)
{
    /// <summary>The route's id.</summary>
    public string Id => Route.Text(LrsField.RouteId) ?? string.Empty;
}

/// <summary>A stretch of a route in another network.</summary>
/// <param name="Network">The network.</param>
/// <param name="RouteId">The route.</param>
/// <param name="From">Where it begins.</param>
/// <param name="To">Where it ends.</param>
public sealed record Translated(LrsNetwork Network, string RouteId, double From, double To);

/// <summary>One route of a stretch that several share.</summary>
/// <param name="Section">The stretch's number.</param>
/// <param name="Route">The route's record.</param>
/// <param name="From">The measure where the first route's stretch begins.</param>
/// <param name="To">The measure where it ends.</param>
/// <param name="Begins">When the routes begin to share it.</param>
/// <param name="Ends">When they end.</param>
/// <param name="IsDominant">Whether it is the first of them.</param>
/// <param name="Wrong">Why that could not be told.</param>
public sealed record Concurrent(
    int Section, SheetRow Route, double From, double To, DateTimeOffset? Begins, DateTimeOffset? Ends, bool IsDominant, string? Wrong);

/// <summary>A stretch over which nothing that was asked for changes.</summary>
/// <param name="Route">The route's record.</param>
/// <param name="From">Where it begins.</param>
/// <param name="To">Where it ends; the same for a place.</param>
/// <param name="Rows">What lies there, layer by layer; null where nothing does.</param>
public sealed record Segment(SheetRow Route, double From, double To, IReadOnlyList<SheetRow?> Rows);

/// <summary>Something wrong with the events of a route.</summary>
/// <param name="Type">Gap, Overlap or MeasureNotOnRoute.</param>
/// <param name="Events">The layer.</param>
/// <param name="Route">The route's record.</param>
/// <param name="EventId">The event, when it is one's.</param>
/// <param name="From">Where it begins.</param>
/// <param name="To">Where it ends.</param>
/// <param name="Shape">Where that is.</param>
public sealed record EventFault(string Type, LrsEvent Events, SheetRow Route, string? EventId, double From, double To, Geometry? Shape);

/// <summary>The questions a linear referencing system answers — ADR-378 §5.6.</summary>
/// <param name="editor">What reads and shapes the rows.</param>
public sealed class LrsQueries(LrsEditor editor)
{
    /// <summary>The word for a location that was found.</summary>
    public const string Ok = "esriLocatingOK";

    /// <summary>The word for one found on several routes.</summary>
    public const string Several = "esriLocatingMultipleLocation";

    /// <summary>The word for one that was not.</summary>
    public const string Nowhere = "esriLocatingCannotFindLocation";

    private readonly LrsSheet _sheet = editor.Sheet;

    private LrsDefinition Definition => _sheet.Definition;

    private double Tolerance => Definition.Tolerance;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- measures and places -----------------------------------------------------------------------------------------

    /// <summary>The shape at a measure or between two.</summary>
    /// <param name="network">The network.</param>
    /// <param name="ask">Where.</param>
    /// <param name="at">When; null for now and later.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>It, and how it went.</returns>
    public async Task<Located> ToShapeAsync(LrsNetwork network, RouteAsk ask, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(ask);

        if (string.IsNullOrWhiteSpace(ask.RouteId))
        {
            return new Located("esriLocatingInvalidRouteId", null);
        }

        (double? from, double? to) = ask.Measure is { } one ? (one, null) : (ask.From, ask.To);

        if (from is null || !double.IsFinite(from.Value) || (ask.Measure is null && (to is null || !double.IsFinite(to.Value))))
        {
            return new Located("esriLocatingInvalidMeasure", null);
        }

        if (await _sheet.RouteAsync(network, ask.RouteId, at, cancellation).ConfigureAwait(false) is not { } first)
        {
            return new Located("esriLocatingCannotFindRoute", null);
        }

        RouteLine line = RouteLine.Of(first.Shape);

        if (Wrong(line) is { } wrong)
        {
            return new Located(wrong, null);
        }

        if (to is null)
        {
            return line.At(from.Value) is { } place ? new Located(Ok, Point.Create(place.X, place.Y, place.Z, place.M)) : new Located(Nowhere, null);
        }

        if (ask.ToRouteId is null || Same(ask.ToRouteId, ask.RouteId))
        {
            if (from == to)
            {
                return new Located("esriLocatingNullExtent", null);
            }

            RouteLine part = line.Between(from.Value, to.Value);
            Stretch range = line.Range!.Value;
            return part.IsEmpty ? new Located(Nowhere, null) : new Located(Whole(from.Value < range.From - 1e-6 || from.Value > range.To + 1e-6, to.Value < range.From - 1e-6 || to.Value > range.To + 1e-6), part.ToShape());
        }

        if (!network.SupportsLines)
        {
            return new Located("esriLocatingInvalidLineId", null);
        }

        if (await _sheet.RouteAsync(network, ask.ToRouteId, at, cancellation).ConfigureAwait(false) is not { } last)
        {
            return new Located("esriLocatingCannotFindRoute", null);
        }

        if (first.Text(LrsField.LineId) is not { } on || last.Text(LrsField.LineId) is not { } other)
        {
            return new Located("esriLocatingInvalidLineId", null);
        }

        if (!Same(on, other))
        {
            return new Located("esriLocatingDifferentLineIds", null);
        }

        if (first.Number(LrsField.LineOrder) is not { } start || last.Number(LrsField.LineOrder) is not { } end)
        {
            return new Located("esriLocatingInvalidLineOrder", null);
        }

        if (start > end)
        {
            (first, last, from, to, start, end) = (last, first, to, from, end, start);
        }

        RouteLine all = RouteLine.Empty;

        foreach (SheetRow row in (await _sheet.LineAsync(network, on, cancellation).ConfigureAwait(false))
                     .Where(r => LrsSheet.Active(r, at) && r.Number(LrsField.LineOrder) >= start && r.Number(LrsField.LineOrder) <= end))
        {
            RouteLine route = RouteLine.Of(row.Shape);

            if (route.Range is { } range)
            {
                all = all.With(route.Between(row == first ? from.Value : range.From, row == last ? to!.Value : range.To));
            }
        }

        return all.IsEmpty ? new Located(Nowhere, null)
            : new Located(Whole(!RouteLine.Of(first.Shape).Reaches(from.Value, from.Value), !RouteLine.Of(last.Shape).Reaches(to!.Value, to.Value)), all.ToShape());

        static string Whole(bool notFrom, bool notTo) => (notFrom, notTo) switch
        {
            (true, true) => "esriLocatingFromToPartialMatch",
            (true, false) => "esriLocatingFromPartialMatch",
            (false, true) => "esriLocatingToPartialMatch",
            _ => Ok,
        };
    }

    /// <summary>What a route lacks to be measured; null when nothing.</summary>
    /// <param name="line">The route's line.</param>
    /// <returns>ArcGIS's word.</returns>
    public static string? Wrong(RouteLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.IsEmpty ? "esriLocatingRouteShapeEmpty" : line.Range is null ? "esriLocatingRouteMeasuresNull" : null;
    }

    /// <summary>The places of routes near a point.</summary>
    /// <param name="network">The network.</param>
    /// <param name="routeId">The one route that is meant; null for every one near.</param>
    /// <param name="x">Across.</param>
    /// <param name="y">Up.</param>
    /// <param name="reach">How far a route may be; not looked at for a route that is named.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>How it went and the places, the nearest first.</returns>
    public async Task<(string Status, IReadOnlyList<OnRoute> Places)> NearAsync(
        LrsNetwork network, string? routeId, double x, double y, double reach, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);

        if (!string.IsNullOrWhiteSpace(routeId))
        {
            if (await _sheet.RouteAsync(network, routeId, at, cancellation).ConfigureAwait(false) is not { } row)
            {
                return ("esriLocatingCannotFindRoute", []);
            }

            RouteLine line = RouteLine.Of(row.Shape);

            if (Wrong(line) is { } wrong)
            {
                return (wrong, []);
            }

            RoutePlace place = line.Nearest(x, y, double.PositiveInfinity)!.Value;
            return (Ok, [new OnRoute(row, line, line.At(place), place.Offset)]);
        }

        reach = Math.Max(reach, Tolerance);
        List<OnRoute> found = [];

        foreach (SheetRow row in (await _sheet.ReadAsync(new LrsAsk(network.LayerId, Box: new Envelope(x, y, x, y).Expand(reach)), cancellation).ConfigureAwait(false))
                     .Where(r => LrsSheet.Active(r, at)))
        {
            RouteLine line = RouteLine.Of(row.Shape);

            if (line.Range is not null && line.Nearest(x, y, reach) is { } place && !double.IsNaN(line.At(place).M))
            {
                found.Add(new OnRoute(row, line, line.At(place), place.Offset));
            }
        }

        return (found.Count switch { 0 => Nowhere, 1 => Ok, _ => Several }, [.. found.OrderBy(f => f.Offset).ThenBy(f => f.Id, StringComparer.Ordinal)]);
    }

    // ---- stations ----------------------------------------------------------------------------------------------------

    /// <summary>Reads a station such as 7+05.12: what is before the sign counts hundreds, or thousands when three digits follow it.</summary>
    /// <param name="text">The words.</param>
    /// <returns>The value and how many digits follow the sign, or null.</returns>
    public static (double Value, int Digits, int Decimals)? ReadStation(string? text)
    {
        string s = (text ?? string.Empty).Trim();
        bool minus = s.StartsWith('-');
        s = minus ? s[1..] : s;
        string[] parts = s.Split('+');

        if (parts.Length > 2 || !double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double rest))
        {
            return null;
        }

        int dot = parts[^1].IndexOf('.', StringComparison.Ordinal);
        int digits = parts.Length == 2 ? dot < 0 ? parts[1].Length : dot : 0;
        int decimals = dot < 0 ? 0 : parts[^1].Length - dot - 1;

        if (parts.Length == 2)
        {
            if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long hundreds))
            {
                return null;
            }

            rest += hundreds * Math.Pow(10, digits);
        }

        return (minus ? -rest : rest, digits, decimals);
    }

    /// <summary>Writes a station.</summary>
    /// <param name="value">Its value.</param>
    /// <param name="digits">How many digits follow the sign; 0 for no sign.</param>
    /// <param name="decimals">How many decimals.</param>
    /// <returns>It.</returns>
    public static string SayStation(double value, int digits, int decimals)
    {
        value = Math.Round(value, decimals);
        string decimalsOf = "F" + decimals.ToString(CultureInfo.InvariantCulture);

        if (digits <= 0)
        {
            return value.ToString(decimalsOf, CultureInfo.InvariantCulture);
        }

        double size = Math.Pow(10, digits);
        double whole = Math.Floor(Math.Abs(value) / size);
        return (value < 0 ? "-" : string.Empty) + whole.ToString("F0", CultureInfo.InvariantCulture) + "+"
            + (Math.Abs(value) - (whole * size)).ToString(decimalsOf, CultureInfo.InvariantCulture).PadLeft(digits + (decimals > 0 ? decimals + 1 : 0), '0');
    }

    /// <summary>A station that is marked on a route.</summary>
    private sealed record Marked(string EventId, double Measure, double Station, bool Down, int Digits, int Decimals);

    private async Task<IReadOnlyList<Marked>> StationsAsync(LrsEvent events, string routeId, DateTimeOffset? at, CancellationToken cancellation) =>
        [.. (await _sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.RouteId, [routeId]), cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Active(r, at) && r.Number(LrsField.Measure) is not null && ReadStation(r.Text(LrsField.Station)) is not null)
            .Select(r =>
            {
                (double value, int digits, int decimals) = ReadStation(r.Text(LrsField.Station))!.Value;
                return new Marked(r.Text(LrsField.EventId) ?? string.Empty, r.Number(LrsField.Measure)!.Value, value, r.Number(LrsField.StationDirection) < 0, digits, decimals);
            }).OrderBy(m => m.Measure)];

    /// <summary>The station of a measure: counted from the last one marked before it, or back from the first.</summary>
    /// <param name="events">The layer of the marked stations.</param>
    /// <param name="routeId">The route.</param>
    /// <param name="measure">The measure.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>It, and the event it is counted from; null when the route has none.</returns>
    public async Task<(string Station, string EventId)?> StationAsync(
        LrsEvent events, string routeId, double measure, DateTimeOffset? at, CancellationToken cancellation)
    {
        IReadOnlyList<Marked> marked = await StationsAsync(events, routeId, at, cancellation).ConfigureAwait(false);

        if (marked.Count == 0)
        {
            return null;
        }

        Marked from = marked.LastOrDefault(m => m.Measure <= measure + 1e-9) ?? marked[0];
        return (SayStation(from.Station + ((from.Down ? -1 : 1) * (measure - from.Measure)), from.Digits, Math.Max(from.Decimals, 2)), from.EventId);
    }

    /// <summary>The measures a station has: one from each mark it can be counted from before the next.</summary>
    /// <param name="events">The layer of the marked stations.</param>
    /// <param name="routeId">The route.</param>
    /// <param name="station">The station.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them, each with the event it is counted from.</returns>
    public async Task<IReadOnlyList<(double Measure, string EventId)>> MeasuresAsync(
        LrsEvent events, string routeId, string station, DateTimeOffset? at, CancellationToken cancellation)
    {
        if (ReadStation(station) is not { } read)
        {
            return [];
        }

        IReadOnlyList<Marked> marked = await StationsAsync(events, routeId, at, cancellation).ConfigureAwait(false);
        List<(double, string)> found = [];

        for (int i = 0; i < marked.Count; i++)
        {
            double measure = marked[i].Measure + ((marked[i].Down ? -1 : 1) * (read.Value - marked[i].Station));
            double from = i == 0 ? double.NegativeInfinity : marked[i].Measure;
            double to = i + 1 < marked.Count ? marked[i + 1].Measure : double.PositiveInfinity;

            if (measure >= from - 1e-9 && (measure < to - 1e-9 || double.IsInfinity(to)))
            {
                found.Add((measure, marked[i].EventId));
            }
        }

        return found;
    }

    // ---- referents ---------------------------------------------------------------------------------------------------

    /// <summary>The nearest feature of a layer along a route.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="on">The place on the route.</param>
    /// <param name="before">Whether only what comes before it is looked at.</param>
    /// <param name="reach">How far a feature may be from the route.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>It, its place on the route, and whether a gap is between; null when there is none.</returns>
    public async Task<(SheetRow Row, RouteVertex At, bool OverGap)?> ReferentAsync(
        int layerId, OnRoute on, bool before, double reach, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(on);
        bool dated = Definition.Layers.Contains(layerId);
        (SheetRow, RouteVertex, bool)? best = null;
        double nearest = double.PositiveInfinity;

        foreach (SheetRow row in (await _sheet.ReadAsync(new LrsAsk(layerId, Box: on.Line.ToShape()!.Envelope.Expand(Math.Max(reach, Tolerance))), cancellation).ConfigureAwait(false))
                     .Where(r => !dated || LrsSheet.Active(r, at)))
        {
            // An event is a referent of its own route; a feature of any other layer, of the one it lies on.
            if (row.Shape is not Point { IsEmpty: false } p || (dated && row.Text(LrsField.RouteId) is { } own && !Same(own, on.Id) && Definition.EventsOf(layerId) is not null)
                || on.Line.Nearest(p.X, p.Y, Math.Max(reach, Tolerance)) is not { } place)
            {
                continue;
            }

            RouteVertex there = on.Line.At(place);
            double away = on.At.M - there.M;

            if (double.IsNaN(away) || (before && away < -1e-9) || Math.Abs(away) >= nearest)
            {
                continue;
            }

            nearest = Math.Abs(away);
            best = (row, there, GapsOf(on.Line).Any(g => Math.Min(g.From, g.To) >= Math.Min(there.M, on.At.M) - 1e-9 && Math.Max(g.From, g.To) <= Math.Max(there.M, on.At.M) + 1e-9));
        }

        return best;
    }

    /// <summary>The gaps of a route: the measures on both sides of each.</summary>
    /// <param name="line">The route's line.</param>
    /// <returns>Them.</returns>
    public static IEnumerable<Stretch> GapsOf(RouteLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Parts.Zip(line.Parts.Skip(1)).Where(p => p.First[^1].Flat(p.Second[0]) > 0).Select(p => new Stretch(p.First[^1].M, p.Second[0].M));
    }

    // ---- other networks ----------------------------------------------------------------------------------------------

    /// <summary>Where a stretch of routes lies in other networks.</summary>
    /// <param name="network">The routes' network.</param>
    /// <param name="ask">The stretch; no measure for all of a route.</param>
    /// <param name="targets">The other networks.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The stretches there, and the networks that do not cover it all.</returns>
    public async Task<(IReadOnlyList<Translated> There, IReadOnlyList<LrsNetwork> Partly)> TranslateAsync(
        LrsNetwork network, RouteAsk ask, IReadOnlyList<LrsNetwork> targets, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(targets);
        List<Translated> there = [];
        List<LrsNetwork> partly = [];

        if (ask.Measure is null && ask.From is null && ask.To is null && ask.RouteId is { } all
            && await _sheet.RouteAsync(network, all, at, cancellation).ConfigureAwait(false) is { } whole && RouteLine.Of(whole.Shape).Range is { } range)
        {
            Stretch last = ask.ToRouteId is { } end && await _sheet.RouteAsync(network, end, at, cancellation).ConfigureAwait(false) is { } other
                ? RouteLine.Of(other.Shape).Range ?? range : range;
            ask = ask with { From = range.From, To = last.To };
        }

        Geometry? shape = (await ToShapeAsync(network, ask, at, cancellation).ConfigureAwait(false)).Shape;

        if (shape is null)
        {
            return ([], targets);
        }

        foreach (LrsNetwork target in targets)
        {
            RouteLine line = RouteLine.Of(shape);
            List<Stretch> covered = [];
            int before = there.Count;

            foreach (SheetRow row in (await _sheet.ReadAsync(new LrsAsk(target.LayerId, Box: shape.Envelope.Expand(Tolerance)), cancellation).ConfigureAwait(false))
                         .Where(r => LrsSheet.Active(r, at)).OrderBy(r => r.Text(LrsField.LineId), StringComparer.Ordinal).ThenBy(r => r.Number(LrsField.LineOrder))
                         .ThenBy(r => r.Text(LrsField.RouteId), StringComparer.Ordinal))
            {
                RouteLine route = RouteLine.Of(row.Shape);
                string id = row.Text(LrsField.RouteId) ?? string.Empty;

                if (shape is Point p)
                {
                    there.AddRange(route.Near(p.X, p.Y, Tolerance).Select(n => route.At(n).M).Where(m => !double.IsNaN(m)).Distinct().Select(m => new Translated(target, id, m, m)));
                }
                else
                {
                    there.AddRange(route.Locate(line, Tolerance).Select(s => new Translated(target, id, s.From, s.To)));
                    covered.AddRange(line.Shared(route, Tolerance));
                }
            }

            if (shape is Point ? there.Count == before : line.Length - RouteLine.Merged(covered, Tolerance).Sum(s => s.Length) > Tolerance * (covered.Count + 2))
            {
                partly.Add(target);
            }
        }

        return (there, partly);
    }

    // ---- routes in one place -----------------------------------------------------------------------------------------

    /// <summary>The stretches a route shares with others of its network, and which of them is the first there.</summary>
    /// <param name="network">The network.</param>
    /// <param name="ask">The route, and a stretch of it.</param>
    /// <param name="from">When the time looked at begins.</param>
    /// <param name="to">When it ends; the same as when it begins for one moment.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The stretch looked at, and the routes of each that is shared.</returns>
    public async Task<(Stretch Range, IReadOnlyList<Concurrent> Shared)> ConcurrentAsync(
        LrsNetwork network, RouteAsk ask, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(ask);
        bool moment = from is not null && from == to;
        List<Concurrent> found = [];
        Stretch looked = new(ask.From ?? double.NaN, ask.To ?? double.NaN);
        int section = 0;

        foreach (SheetRow route in (await _sheet.RoutesAsync(network, [ask.RouteId ?? string.Empty], cancellation).ConfigureAwait(false)).Where(There))
        {
            RouteLine line = RouteLine.Of(route.Shape);

            if (line.Range is not { } range)
            {
                continue;
            }

            (double a, double b) = (Math.Max(range.From, Math.Min(ask.From ?? range.From, ask.To ?? range.To)), Math.Min(range.To, Math.Max(ask.From ?? range.From, ask.To ?? range.To)));
            looked = new Stretch(double.IsNaN(looked.From) ? a : Math.Min(looked.From, a), double.IsNaN(looked.To) ? b : Math.Max(looked.To, b));
            RouteLine part = line.Between(a, b);

            if (part.IsEmpty)
            {
                continue;
            }

            (SheetRow Row, RouteLine Line, IReadOnlyList<Stretch> On)[] others = [.. (await _sheet.ReadAsync(
                    new LrsAsk(network.LayerId, Box: part.ToShape()!.Envelope.Expand(Tolerance)), cancellation).ConfigureAwait(false))
                .Where(r => There(r) && !Same(r.Text(LrsField.RouteId), route.Text(LrsField.RouteId)) && LrsSheet.Overlaps(r, LrsSheet.From(route), LrsSheet.To(route)))
                .Select(r => (r, RouteLine.Of(r.Shape))).Select(r => (r.r, r.Item2, part.Shared(r.Item2, Tolerance))).Where(r => r.Item3.Count > 0)];
            double[] cuts = [.. others.SelectMany(o => o.On).SelectMany(s => new[] { s.From, s.To }).Order()];

            for (int i = 0; i + 1 < cuts.Length; i++)
            {
                (double start, double end) = (cuts[i], cuts[i + 1]);

                if (end - start <= Tolerance * 2)
                {
                    continue;
                }

                RouteLine ground = part.Along(start, end);
                List<(SheetRow Row, double From, double To)> members = [(route, ground.Start.M, ground.End.M)];

                foreach ((SheetRow row, RouteLine theirs, IReadOnlyList<Stretch> on) in others.Where(o => o.On.Any(s => s.From <= start + Tolerance && s.To >= end - Tolerance)))
                {
                    double begins = theirs.Nearest(ground.Start.X, ground.Start.Y, Tolerance * 4) is { } p ? theirs.At(p).M : double.NaN;
                    double ends = theirs.Nearest(ground.End.X, ground.End.Y, Tolerance * 4) is { } q ? theirs.At(q).M : double.NaN;
                    members.Add((row, begins, ends));
                }

                if (members.Count < 2)
                {
                    continue;
                }

                section++;
                DateTimeOffset? since = members.Select(m => LrsSheet.From(m.Row)).Aggregate(LrsSheet.Later);
                DateTimeOffset? until = members.Select(m => LrsSheet.To(m.Row)).Aggregate(LrsSheet.Earlier);
                IReadOnlyList<(bool First, string? Wrong)> first = await DominantAsync(network, members, since, cancellation).ConfigureAwait(false);
                found.AddRange(members.Select((m, k) => new Concurrent(section, m.Row, m.From, m.To, since, until, first[k].First, first[k].Wrong)));
            }
        }

        return (looked, found);

        bool There(SheetRow row) => moment ? LrsSheet.Active(row, from) : from is null && to is null ? LrsSheet.Active(row, null) : LrsSheet.Overlaps(row, from, to);
    }

    /// <summary>Which of the routes in one place is the first, by the network's rules one after another.</summary>
    private async Task<IReadOnlyList<(bool First, string? Wrong)>> DominantAsync(
        LrsNetwork network, List<(SheetRow Row, double From, double To)> members, DateTimeOffset? at, CancellationToken cancellation)
    {
        string?[] wrong = [.. members.Select(m => double.IsNaN(m.From) || double.IsNaN(m.To) ? "NotCalibrated" : null)];
        List<int> left = [.. Enumerable.Range(0, members.Count).Where(i => wrong[i] is null)];

        foreach (DominanceRule rule in network.Dominance)
        {
            Dictionary<int, string> values = [];

            foreach (int i in left)
            {
                List<string> own = [];

                foreach (SheetRow row in rule.EventLayerId is { } layer ? await UnderAsync(layer, members[i]).ConfigureAwait(false) : [members[i].Row])
                {
                    if (rule.Fields.Select(f => row.Text(f)).ToArray() is { } held && held.All(v => v is not null))
                    {
                        own.Add(string.Concat(held));
                    }
                }

                string[] different = [.. own.Distinct()];
                wrong[i] = different.Length switch { 0 => "NoAttributes", 1 => null, _ => "TooManyAttributes" };

                if (different.Length == 1)
                {
                    values[i] = different[0];
                }
            }

            if (values.Count == 0)
            {
                continue;
            }

            (int Exception, double Number, string Text)[] ranks = [.. left.Where(values.ContainsKey).Select(i => Rank(rule, values[i]))];
            (int, double, string) best = ranks.Order(Comparer<(int Exception, double Number, string Text)>.Create((a, b) => Order(rule, a, b))).First();
            left = [.. left.Where(i => values.TryGetValue(i, out string? v) && Order(rule, Rank(rule, v), best) == 0)];

            if (left.Count == 1)
            {
                break;
            }
        }

        if (left.Count > 1)
        {
            left.ForEach(i => wrong[i] = network.Dominance.Count == 0 ? "NoAttributes" : wrong[i] ?? "Tie");
        }

        return [.. members.Select((_, i) => (left.Count == 1 && left[0] == i, left.Count == 1 && left[0] == i ? null : wrong[i]))];

        async Task<IReadOnlyList<SheetRow>> UnderAsync(int layer, (SheetRow Row, double From, double To) member)
        {
            if (Definition.EventsOf(layer) is not { } events)
            {
                return [];
            }

            (double a, double b) = (Math.Min(member.From, member.To), Math.Max(member.From, member.To));
            return [.. (await _sheet.ReadAsync(new LrsAsk(layer, LrsField.RouteId, [member.Row.Text(LrsField.RouteId)!]), cancellation).ConfigureAwait(false))
                .Where(r => (at is null || LrsSheet.Active(r, at)) && LrsEditor.SpanOf(events, r) is { } s
                    && Math.Min(b, Math.Max(s.From, s.To)) - Math.Max(a, Math.Min(s.From, s.To)) > (events.IsLine ? 1e-6 : -1e-6))];
        }

        static (int, double, string) Rank(DominanceRule rule, string value)
        {
            int exception = rule.Exceptions?.ToList().FindIndex(e => Same(e, value)) ?? -1;
            return (exception < 0 ? int.MaxValue : exception, rule.Numeric && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : 0,
                rule.Numeric ? string.Empty : value);
        }

        static int Order(DominanceRule rule, (int Exception, double Number, string Text) a, (int Exception, double Number, string Text) b)
        {
            if (a.Exception != b.Exception)
            {
                return a.Exception.CompareTo(b.Exception);
            }

            int by = a.Number != b.Number ? a.Number.CompareTo(b.Number) : string.CompareOrdinal(a.Text, b.Text);
            return a.Exception != int.MaxValue ? 0 : rule.Greater ? -by : by;
        }
    }

    // ---- what lies along a route -------------------------------------------------------------------------------------

    /// <summary>Cuts a route where anything of some layers begins or ends, and says what lies on each stretch.</summary>
    /// <param name="network">The route's network.</param>
    /// <param name="ask">The route, and a stretch or a place of it.</param>
    /// <param name="layers">The layers.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The stretches in order; a point event is one that ends where it begins.</returns>
    public async Task<IReadOnlyList<Segment>> SegmentsAsync(
        LrsNetwork network, RouteAsk ask, IReadOnlyList<int> layers, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(layers);

        if (await _sheet.RouteAsync(network, ask.RouteId ?? string.Empty, at, cancellation).ConfigureAwait(false) is not { } route
            || RouteLine.Of(route.Shape) is not { Range: { } range } line)
        {
            return [];
        }

        List<IReadOnlyList<(SheetRow Row, Stretch On)>> lying = [];

        foreach (int layer in layers)
        {
            lying.Add(await AlongAsync(network, route, line, layer, at, cancellation).ConfigureAwait(false));
        }

        if (ask.Measure is { } measure)
        {
            return line.At(measure) is null ? [] : Rows(measure, measure);
        }

        (double from, double to) = (Math.Max(range.From, Math.Min(ask.From ?? range.From, ask.To ?? range.To)), Math.Min(range.To, Math.Max(ask.From ?? range.From, ask.To ?? range.To)));
        double[] cuts = [.. lying.SelectMany(l => l).SelectMany(e => new[] { e.On.From, e.On.To }).Append(from).Append(to).Where(m => m >= from && m <= to).Order()];
        double[] places = [.. lying.SelectMany(l => l).Where(e => e.On.Length < 1e-9 && e.On.From >= from && e.On.From <= to).Select(e => e.On.From).Distinct()];
        List<Segment> segments = [.. places.SelectMany(p => Rows(p, p))];

        for (int i = 0; i + 1 < cuts.Length; i++)
        {
            if (cuts[i + 1] - cuts[i] > 1e-9)
            {
                segments.AddRange(Rows(cuts[i], cuts[i + 1]));
            }
        }

        return [.. segments.OrderBy(s => s.From).ThenBy(s => s.To)];

        // Where a layer has several there, each is said.
        IReadOnlyList<Segment> Rows(double a, double b)
        {
            List<SheetRow?[]> rows = [[]];

            foreach (IReadOnlyList<(SheetRow Row, Stretch On)> layer in lying)
            {
                SheetRow?[] here = [.. layer.Where(e => e.On.From <= a + 1e-9 && e.On.To >= b - 1e-9).Select(e => e.Row).DistinctBy(r => r.Id).OrderBy(r => r.ObjectId)];
                rows = [.. rows.SelectMany(r => (here.Length == 0 ? [null] : here).Select(h => (SheetRow?[])[.. r, h]))];
            }

            return [.. rows.Select(r => new Segment(route, a, b, r))];
        }
    }

    /// <summary>What of a layer lies on a route, and where.</summary>
    private async Task<IReadOnlyList<(SheetRow Row, Stretch On)>> AlongAsync(
        LrsNetwork network, SheetRow route, RouteLine line, int layer, DateTimeOffset? at, CancellationToken cancellation)
    {
        LrsEvent? events = Definition.EventsOf(layer);
        string id = route.Text(LrsField.RouteId) ?? string.Empty;
        List<(SheetRow, Stretch)> found = [];

        if (events is { Spans: false } && events.NetworkId == network.Id)
        {
            foreach (SheetRow row in (await _sheet.ReadAsync(new LrsAsk(layer, LrsField.RouteId, [id]), cancellation).ConfigureAwait(false)).Where(r => LrsSheet.Active(r, at)))
            {
                if (LrsEditor.SpanOf(events, row) is { } span)
                {
                    found.Add((row, new Stretch(Math.Min(span.From, span.To), Math.Max(span.From, span.To))));
                }
            }

            return found;
        }

        bool dated = events is not null || Definition.NetworkOf(layer) is not null;

        foreach (SheetRow row in (await _sheet.ReadAsync(new LrsAsk(layer, Box: line.ToShape()!.Envelope.Expand(Tolerance)), cancellation).ConfigureAwait(false))
                     .Where(r => !dated || LrsSheet.Active(r, at)))
        {
            if (row.Shape is Point p)
            {
                found.AddRange(line.Near(p.X, p.Y, Tolerance).Select(n => line.At(n).M).Where(m => !double.IsNaN(m)).Take(1).Select(m => (row, new Stretch(m, m))));
            }
            else
            {
                found.AddRange(line.Locate(RouteLine.Of(row.Shape), Tolerance).Select(s => (row, s)));
            }
        }

        return found;
    }

    /// <summary>What is wrong with the events along a route: where there is none, where there are two, and where one is off the route.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="ask">The route, and a stretch of it.</param>
    /// <param name="gaps">Whether gaps are looked for.</param>
    /// <param name="overlaps">Whether overlaps are.</param>
    /// <param name="measures">Whether measures off the route are.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>Them.</returns>
    public async Task<IReadOnlyList<EventFault>> FaultsAsync(
        LrsEvent events, RouteAsk ask, bool gaps, bool overlaps, bool measures, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(ask);
        LrsNetwork network = Definition.Network(events.NetworkId) ?? throw new LrsException($"{events.Name} belongs to a network that is not there.");

        if (await _sheet.RouteAsync(network, ask.RouteId ?? string.Empty, at, cancellation).ConfigureAwait(false) is not { } route
            || RouteLine.Of(route.Shape) is not { Range: { } range } line)
        {
            return [];
        }

        List<EventFault> found = [];

        if (measures)
        {
            // An event says where it lies, on the route it begins on and on the one it ends on.
            foreach (string field in events.Spans ? [LrsField.RouteId, LrsField.ToRouteId] : new[] { LrsField.RouteId })
            {
                foreach (SheetRow row in (await _sheet.ReadAsync(new LrsAsk(events.LayerId, field, [route.Text(LrsField.RouteId)!]), cancellation).ConfigureAwait(false))
                             .Where(r => LrsSheet.Active(r, at)))
                {
                    if (LrsEditor.SpanOf(events, row) is not { } span)
                    {
                        continue;
                    }

                    double[] own = [.. new[] { (span.RouteId, span.From), (span.ToRouteId, span.To) }.Where(e => Same(e.Item1, route.Text(LrsField.RouteId))).Select(e => e.Item2).Distinct()];

                    if (own.Any(m => m < range.From - 1e-6 || m > range.To + 1e-6) && !found.Any(f => f.EventId == row.Text(LrsField.EventId)))
                    {
                        found.Add(new EventFault(
                            "MeasureNotOnRoute", events, route, row.Text(LrsField.EventId), span.From, span.To,
                            new MultiPoint([.. own.Select(m => line.At(Math.Clamp(m, range.From, range.To))).OfType<RouteVertex>().Select(v => Point.Create(v.X, v.Y, null, null))])));
                    }
                }
            }
        }

        if (!events.IsLine || (!gaps && !overlaps))
        {
            return found;
        }

        Stretch looked = new(Math.Max(range.From, ask.From ?? range.From), Math.Min(range.To, ask.To ?? range.To));
        Stretch[] lying = [.. (await AlongAsync(network, route, line, events.LayerId, at, cancellation).ConfigureAwait(false))
            .Select(e => new Stretch(Math.Max(e.On.From, looked.From), Math.Min(e.On.To, looked.To))).Where(s => s.Length > 1e-6)];

        if (gaps)
        {
            found.AddRange(RouteLine.Without(looked, lying).Where(s => s.Length > 1e-6).Select(s => Fault("Gap", s)));
        }

        if (overlaps)
        {
            List<Stretch> twice = [];

            for (int i = 0; i < lying.Length; i++)
            {
                for (int j = i + 1; j < lying.Length; j++)
                {
                    Stretch both = new(Math.Max(lying[i].From, lying[j].From), Math.Min(lying[i].To, lying[j].To));

                    if (both.Length > 1e-6)
                    {
                        twice.Add(both);
                    }
                }
            }

            found.AddRange(RouteLine.Merged(twice, 0).Select(s => Fault("Overlap", s)));
        }

        return found;

        EventFault Fault(string type, Stretch s) => new(type, events, route, null, s.From, s.To, line.Between(s.From, s.To).ToShape());
    }

    // ---- what a line belongs to --------------------------------------------------------------------------------------

    /// <summary>The route records a line belongs to, in every network.</summary>
    /// <param name="centerline">The line.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>Them, with the time both say.</returns>
    public async Task<IReadOnlyList<(LrsNetwork Network, SheetRow Route, DateTimeOffset? From, DateTimeOffset? To)>> RoutesOfAsync(
        SheetRow centerline, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(centerline);
        List<(LrsNetwork, SheetRow, DateTimeOffset?, DateTimeOffset?)> found = [];

        if (centerline.Text(LrsField.CenterlineId) is not { } id)
        {
            return found;
        }

        foreach (SheetRow use in await _sheet.UsesAsync([id], cancellation).ConfigureAwait(false))
        {
            if (Definition.Network((int)(use.Number(LrsField.NetworkId) ?? -1)) is not { } network || use.Text(LrsField.RouteId) is not { } route)
            {
                continue;
            }

            found.AddRange((await _sheet.RoutesAsync(network, [route], cancellation).ConfigureAwait(false))
                .Where(r => LrsSheet.Overlaps(r, LrsSheet.From(use), LrsSheet.To(use)))
                .Select(r => (network, r, LrsSheet.Later(LrsSheet.From(r), LrsSheet.From(use)), LrsSheet.Earlier(LrsSheet.To(r), LrsSheet.To(use)))));
        }

        return found;
    }
}
