using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>What becomes of the routes that are there when others are loaded under their ids.</summary>
public enum RouteLoading
{
    /// <summary>They stay; one at the same time is refused.</summary>
    Add,

    /// <summary>They end when the loaded one begins.</summary>
    RetireSameId,

    /// <summary>They go.</summary>
    ReplaceSameId,
}

/// <summary>A route read from a file.</summary>
/// <param name="Id">Its id; null to have one made or put together.</param>
/// <param name="From">When it begins.</param>
/// <param name="To">When it ends.</param>
/// <param name="Shape">Its line.</param>
/// <param name="Attributes">Its values by the network's fields.</param>
public sealed record LoadedRoute(string? Id, DateTimeOffset? From, DateTimeOffset? To, Geometry? Shape, IReadOnlyDictionary<string, object?> Attributes);

/// <summary>A measure of a route at a place, read from a file.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="At">Where, with the measure.</param>
/// <param name="From">When it begins.</param>
/// <param name="To">When it ends.</param>
/// <param name="Attributes">Its other values.</param>
public sealed record LoadedPoint(string RouteId, RouteVertex At, DateTimeOffset? From, DateTimeOffset? To, IReadOnlyDictionary<string, object?>? Attributes = null);

/// <summary>What measures the calibration points made for a line are given.</summary>
public enum CalibrationSource
{
    /// <summary>The length of the line.</summary>
    Length,

    /// <summary>The measures the line has.</summary>
    Measures,

    /// <summary>A range given beside it.</summary>
    Range,
}

/// <summary>Where a feature lies on a network.</summary>
/// <param name="Route">The route it starts on.</param>
/// <param name="From">Where.</param>
/// <param name="ToRoute">The route it ends on; null for a point.</param>
/// <param name="To">Where.</param>
public sealed record OnNetwork(SheetRow Route, double From, SheetRow? ToRoute, double? To);

public sealed partial class LrsEditor
{
    // ---- making routes again -----------------------------------------------------------------------------------------

    /// <summary>Makes the lines of route records again out of what they are made of.</summary>
    /// <param name="network">Their network.</param>
    /// <param name="rows">Them.</param>
    /// <param name="records">Whether the events are to follow what changed.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>What to say about routes that are not whole, and how many changed.</returns>
    public async Task<(IReadOnlyList<string> Said, int Changed)> GenerateAsync(
        LrsNetwork network, IEnumerable<SheetRow> rows, bool records, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Editable(network);
        List<string> said = [];
        int changed = 0;

        foreach (SheetRow row in rows.ToArray())
        {
            string id = row.Text(LrsField.RouteId) ?? string.Empty;
            (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(row), LrsSheet.To(row));
            (RouteLine after, IReadOnlyList<Calibration> off, int lines) =
                await BuildAsync(network, id, from ?? to?.AddTicks(-1), cancellation).ConfigureAwait(false);

            if (row.Text(LrsField.LineId) is { } line)
            {
                _lines.Add((network.Id, line));
            }

            if (lines == 0)
            {
                said.Add($"Route {id}: no centerline belongs to it; left as it was.");
                continue;
            }

            said.AddRange(off.Select(p => $"Route {id}: the calibration point {LrsSheet.Say(p.At.M)} is not on it."));

            if (after.Range is null)
            {
                said.Add($"Route {id}: it has no calibration points, so it has no measures.");
            }

            RouteLine before = RouteLine.Of(row.Shape);

            if (!Differs(before, after))
            {
                continue;
            }

            row.Shape = after.ToShape();
            changed++;

            if (records && before.Range is not null && after.Range is not null)
            {
                Log(network, Changed(before, after), id, id, from, to, before, after, row);
            }
        }

        return (said, changed);
    }

    /// <summary>What must have been done to a route that was one line and is another.</summary>
    /// <param name="before">What it was.</param>
    /// <param name="after">What it is.</param>
    /// <returns>It.</returns>
    public RouteActivity Changed(RouteLine before, RouteLine after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        double kept = before.Shared(after, Tolerance).Sum(s => s.Length);
        double held = after.Shared(before, Tolerance).Sum(s => s.Length);
        bool same = before.Length - kept <= Tolerance;
        bool none = after.Length - held <= Tolerance;
        bool ends = before.Start.Flat(after.Start) <= Tolerance && before.End.Flat(after.End) <= Tolerance;
        return (same, none) switch
        {
            (true, true) => before.Start.Flat(after.End) <= Tolerance && before.End.Flat(after.Start) <= Tolerance && !ends
                ? RouteActivity.Reverse : RouteActivity.Calibrate,
            (true, false) => RouteActivity.Extend,
            (false, true) => RouteActivity.Retire,
            _ => ends && before.Range is { } a && after.Range is { } b && Math.Abs(a.From - b.From) < 1e-6 && Math.Abs(a.To - b.To) < 1e-6
                ? RouteActivity.CartoRealign : RouteActivity.Realign,
        };
    }

    // ---- networks made from the lines of others ----------------------------------------------------------------------

    /// <summary>Makes the routes of derived networks again for the lines that were edited, or for every line of one.</summary>
    /// <param name="all">A network whose every line is meant; null for the lines edited here.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many records changed.</returns>
    public async Task<int> DeriveAsync(LrsNetwork? all, CancellationToken cancellation)
    {
        int changed = 0;

        foreach (LrsNetwork derived in Definition.Networks.Where(n => n.DerivedFrom is not null))
        {
            LrsNetwork? source = Definition.Network(derived.DerivedFrom!.Value);

            if (source is null || (all is not null && all.Id != source.Id))
            {
                continue;
            }

            string[] lines = all is null ? [.. _lines.Where(l => l.Network == source.Id).Select(l => l.Line)]
                : [.. (await sheet.ReadAsync(new LrsAsk(source.LayerId), cancellation).ConfigureAwait(false))
                    .Concat(await sheet.ReadAsync(new LrsAsk(derived.LayerId), cancellation).ConfigureAwait(false))
                    .Select(r => r.Text(LrsField.LineId) ?? r.Text(LrsField.RouteId)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

            foreach (string line in lines)
            {
                changed += await DeriveLineAsync(source, derived, line, cancellation).ConfigureAwait(false);
            }
        }

        _lines.Clear();
        return changed;
    }

    /// <summary>One line's derived route: its routes one after another, measured from nought, a record for each time it was another.</summary>
    private async Task<int> DeriveLineAsync(LrsNetwork source, LrsNetwork derived, string line, CancellationToken cancellation)
    {
        SheetRow[] routes = [.. (await sheet.LineAsync(source, line, cancellation).ConfigureAwait(false)).Where(r => r.Shape is not null)];
        List<(DateTimeOffset? From, DateTimeOffset? To, RouteLine Line, string? Name)> wanted = [];
        DateTimeOffset?[] times = [null, .. routes.SelectMany(r => new[] { LrsSheet.From(r), LrsSheet.To(r) }).Where(t => t is not null).Distinct().Order()];

        for (int i = 0; i < times.Length; i++)
        {
            (DateTimeOffset? from, DateTimeOffset? to) = (times[i], i + 1 < times.Length ? times[i + 1] : null);
            SheetRow[] there = [.. routes.Where(r => LrsSheet.Overlaps(r, from, to))];

            if (there.Length == 0)
            {
                continue;
            }

            RouteLine whole = OneAfterAnother(derived, there.Select(r => RouteLine.Of(r.Shape))).Aggregate(RouteLine.Empty, (a, b) => a.With(b));

            if (wanted.Count > 0 && wanted[^1].To == from && from is not null && !Differs(wanted[^1].Line, whole))
            {
                wanted[^1] = wanted[^1] with { To = to };
            }
            else
            {
                wanted.Add((from, to, whole, there[0].Text(LrsField.LineName)));
            }
        }

        List<SheetRow> old = [.. await sheet.RoutesAsync(derived, [line], cancellation).ConfigureAwait(false)];
        int changed = 0;

        foreach ((DateTimeOffset? from, DateTimeOffset? to, RouteLine shape, string? name) in wanted)
        {
            SheetRow? row = old.FirstOrDefault(r => LrsSheet.From(r) == from) ?? old.FirstOrDefault(r => LrsSheet.To(r) == to);

            if (row is null)
            {
                sheet.Add(derived.LayerId, shape.ToShape(), new Dictionary<string, object?>
                {
                    [LrsField.RouteId] = line,
                    [LrsField.RouteName] = name,
                    [LrsField.FromDate] = from,
                    [LrsField.ToDate] = to,
                });
                changed++;
                continue;
            }

            old.Remove(row);
            RouteLine before = RouteLine.Of(row.Shape);

            if (Differs(before, shape))
            {
                row.Shape = shape.ToShape();
                changed++;
            }

            (row[LrsField.RouteName], row[LrsField.FromDate], row[LrsField.ToDate]) = (name, from, to);
        }

        old.ForEach(LrsSheet.Remove);
        return changed + old.Count;
    }

    /// <summary>Lines measured one after another from nought, each by its length, a gap by the network's rule.</summary>
    /// <param name="network">The network.</param>
    /// <param name="lines">Them, in order.</param>
    /// <returns>Them with their measures.</returns>
    public IReadOnlyList<RouteLine> OneAfterAnother(LrsNetwork network, IEnumerable<RouteLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        double scale = Definition.Scale(network);
        double measure = 0;
        RouteVertex? last = null;
        List<RouteLine> measured = [];

        foreach (RouteLine line in lines)
        {
            List<IReadOnlyList<RouteVertex>> parts = [];

            foreach (IReadOnlyList<RouteVertex> part in line.Parts)
            {
                if (last is { } end && end.Flat(part[0]) is double gap && gap > Tolerance)
                {
                    measure = OverGap(network, measure, gap);
                }

                List<RouteVertex> places = [part[0] with { M = measure }];

                for (int i = 1; i < part.Count; i++)
                {
                    measure += part[i - 1].Far(part[i]) * scale;
                    places.Add(part[i] with { M = measure });
                }

                parts.Add(places);
                last = part[^1];
            }

            measured.Add(new RouteLine(parts));
        }

        return measured;
    }

    /// <summary>Writes where an event lies on the derived network.</summary>
    /// <param name="events">Its layer.</param>
    /// <param name="row">The event.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>Whether it lies there.</returns>
    public async Task<bool> DeriveMeasuresAsync(LrsEvent events, SheetRow row, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(row);
        LrsNetwork network = Of(events);
        (string Id, string? Name, double From, double To)? found = null;

        if (events.HasDerived && Definition.Networks.FirstOrDefault(n => n.DerivedFrom == network.Id) is { } derived && SpanOf(events, row) is { } span
            && await LineOfAsync(network, span.RouteId, cancellation).ConfigureAwait(false) is { } line)
        {
            (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(row), LrsSheet.To(row));
            IReadOnlyList<(string Id, RouteLine Line)> routes = await LineRoutesAsync(network, line, from, to, null, [span.RouteId, span.ToRouteId], cancellation).ConfigureAwait(false);
            IReadOnlyList<RouteLine> measured = OneAfterAnother(derived, routes.Select(r => r.Line));

            if (Measure(span.RouteId, span.From) is { } start && Measure(span.ToRouteId, span.To) is { } end)
            {
                string? name = (await sheet.LineAsync(network, line, cancellation).ConfigureAwait(false)).Select(r => r.Text(LrsField.LineName)).FirstOrDefault();
                found = (line, name, Math.Min(start, end), Math.Max(start, end));
            }

            double? Measure(string id, double at)
            {
                for (int i = 0; i < routes.Count; i++)
                {
                    if (Same(routes[i].Id, id) && routes[i].Line.AlongAt(at) is { } along)
                    {
                        return along <= 0 ? measured[i].Start.M : measured[i].Along(0, along).End.M;
                    }
                }

                return null;
            }
        }

        row[LrsField.DerivedRouteId] = found?.Id;
        row[LrsField.DerivedRouteName] = found?.Name;
        row[LrsField.DerivedFromMeasure] = found?.From;

        if (events.IsLine)
        {
            row[LrsField.DerivedToMeasure] = found?.To;
        }

        return found is not null;
    }

    // ---- loading -----------------------------------------------------------------------------------------------------

    /// <summary>Loads routes: a line, the row that says it is the route's, and the route's record, without measures.</summary>
    /// <param name="network">Their network.</param>
    /// <param name="routes">Them.</param>
    /// <param name="how">What becomes of those that have their ids.</param>
    /// <param name="byName">Whether a route without an id has that of the route with its name.</param>
    /// <param name="existing">Whether they are put on the lines that are there.</param>
    /// <param name="partly">Whether those that can be loaded are when others cannot.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The id each was loaded with, null for one that was not, and what to say.</returns>
    public async Task<(IReadOnlyList<string?> Loaded, IReadOnlyList<string> Said)> AppendRoutesAsync(
        LrsNetwork network, IReadOnlyList<LoadedRoute> routes, RouteLoading how, bool byName, bool existing, bool partly, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(routes);
        Editable(network);
        List<string?> loaded = [];
        List<string> said = [];
        List<string> refused = [];

        for (int i = 0; i < routes.Count; i++)
        {
            try
            {
                loaded.Add(await OneAsync(routes[i]).ConfigureAwait(false));
            }
            catch (LrsException wrong)
            {
                loaded.Add(null);
                refused.Add($"Route {routes[i].Id ?? $"number {i + 1}"} was left out: {wrong.Message}");
            }
        }

        if (refused.Count > 0 && !partly)
        {
            throw new LrsException("Nothing was loaded. " + string.Join(" ", refused.Take(20).Select(r => r.Replace(" was left out: ", ": ", StringComparison.Ordinal))));
        }

        said.AddRange(refused);
        return (loaded, said);

        async Task<string> OneAsync(LoadedRoute route)
        {
            RouteLine line = RouteLine.Of(route.Shape);

            if (line.Length <= Tolerance)
            {
                throw new LrsException("it has no length.");
            }

            if (route.From is not null && route.To is not null && route.To <= route.From)
            {
                throw new LrsException("it ends before it begins.");
            }

            Dictionary<string, object?> values = new(route.Attributes, StringComparer.OrdinalIgnoreCase);
            string? name = Convert.ToString(values.GetValueOrDefault(LrsField.RouteName), CultureInfo.InvariantCulture);
            string? id = route.Id;

            if (id is null && byName && !string.IsNullOrWhiteSpace(name))
            {
                id = (await sheet.ReadAsync(new LrsAsk(network.LayerId, LrsField.RouteName, [name]), cancellation).ConfigureAwait(false))
                    .Select(r => r.Text(LrsField.RouteId)).FirstOrDefault();
            }

            id ??= RouteIdOf(network, values);
            IReadOnlyList<string> lines = existing ? await OnLinesAsync(line, cancellation).ConfigureAwait(false) : [];
            IReadOnlyList<SheetRow> same = await sheet.RoutesAsync(network, [id], cancellation).ConfigureAwait(false);

            if (how == RouteLoading.Add && same.Any(r => LrsSheet.Overlaps(r, route.From, route.To)))
            {
                throw new LrsException("another route has this ID for the same dates.");
            }

            // Everything that may refuse it comes before the first thing that is changed for it.
            if (network.SupportsLines)
            {
                await OnLineAsync(network, values, cancellation).ConfigureAwait(false);
            }

            if (how != RouteLoading.Add && same.Count > 0)
            {
                IEnumerable<SheetRow> parts = (await sheet.SequenceAsync(network, [id], cancellation).ConfigureAwait(false))
                    .Concat(await sheet.CalibrationsAsync(network, [id], cancellation).ConfigureAwait(false));

                foreach (SheetRow row in same.Concat(parts).ToArray())
                {
                    if (how == RouteLoading.ReplaceSameId)
                    {
                        LrsSheet.Remove(row);
                    }
                    else
                    {
                        sheet.Cut(row, route.From, route.To);
                    }
                }

                said.Add($"Route {id}: the one that was there {(how == RouteLoading.ReplaceSameId ? "was replaced" : "ended")}.");
            }

            if (!existing)
            {
                string made = LrsSheet.NewId();
                sheet.Add(Definition.CenterlineLayerId, line.Measured(_ => double.NaN).ToShape(), new Dictionary<string, object?> { [LrsField.CenterlineId] = Guid.Parse(made) });
                lines = [made];
            }

            Use(network, id, lines, route.From, route.To);
            (values[LrsField.RouteId], values[LrsField.FromDate], values[LrsField.ToDate]) = (id, route.From, route.To);
            (RouteLine shape, _, _) = await BuildAsync(network, id, route.From ?? route.To?.AddTicks(-1), cancellation).ConfigureAwait(false);
            SheetRow added = sheet.Add(network.LayerId, shape.ToShape(), values);
            Log(network, RouteActivity.Create, id, id, route.From, route.To, RouteLine.Empty, shape, added);
            return id;
        }
    }

    /// <summary>Settles which line a loaded route is on, and where.</summary>
    private async Task OnLineAsync(LrsNetwork network, Dictionary<string, object?> values, CancellationToken cancellation)
    {
        string? id = Convert.ToString(values.GetValueOrDefault(LrsField.LineId), CultureInfo.InvariantCulture);
        string? name = Convert.ToString(values.GetValueOrDefault(LrsField.LineName), CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(id))
        {
            id = Guid.TryParse(id, out Guid guid) ? LrsSheet.Written(guid) : id;
            IReadOnlyList<SheetRow> there = await sheet.LineAsync(network, id, cancellation).ConfigureAwait(false);
            values[LrsField.LineId] = id;
            values[LrsField.LineName] = string.IsNullOrWhiteSpace(name) ? there.Select(r => r.Text(LrsField.LineName)).FirstOrDefault() : name;
            Order((long)((there.Max(r => r.Number(LrsField.LineOrder)) ?? 0) + 100));
        }
        else
        {
            (string line, string called, double order) = await LineNamedAsync(network, name, cancellation).ConfigureAwait(false);
            (values[LrsField.LineId], values[LrsField.LineName]) = (line, called);
            Order((long)order);
        }

        double placed = Convert.ToDouble(values[LrsField.LineOrder], CultureInfo.InvariantCulture);

        if (placed <= 0 || placed != Math.Floor(placed))
        {
            throw new LrsException($"its place on the line is {LrsSheet.Say(placed)}, and a place is a whole number above nought.");
        }

        values[LrsField.LineOrder] = (long)placed;

        void Order(long next)
        {
            if (values.GetValueOrDefault(LrsField.LineOrder) is null)
            {
                values[LrsField.LineOrder] = next;
            }
        }
    }

    /// <summary>The lines that are there and that a route runs over, whole.</summary>
    private async Task<IReadOnlyList<string>> OnLinesAsync(RouteLine line, CancellationToken cancellation)
    {
        List<string> on = [];
        List<Stretch> covered = [];

        foreach (SheetRow row in await sheet.ReadAsync(
                     new LrsAsk(Definition.CenterlineLayerId, Box: line.ToShape()!.Envelope.Expand(Tolerance)), cancellation).ConfigureAwait(false))
        {
            RouteLine centerline = RouteLine.Of(row.Shape);

            if (!centerline.IsEmpty && centerline.Length - centerline.Shared(line, Tolerance).Sum(s => s.Length) <= Tolerance * 2)
            {
                on.Add(IdOf(row));
                covered.AddRange(line.Shared(centerline, Tolerance));
            }
        }

        return line.Length - RouteLine.Merged(covered, Tolerance).Sum(s => s.Length) <= Tolerance * (on.Count + 2) ? on
            : throw new LrsException(on.Count == 0 ? "no centerline lies on it." : "a part of it has no centerline.");
    }

    /// <summary>Adds calibration points and measures their routes again.</summary>
    /// <param name="network">The routes' network.</param>
    /// <param name="points">Them.</param>
    /// <param name="replaces">Whether those a route has at the time end.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>What to say.</returns>
    public async Task<IReadOnlyList<string>> AppendPointsAsync(
        LrsNetwork network, IReadOnlyList<LoadedPoint> points, bool replaces, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(points);
        Editable(network);
        string[] routes = [.. points.Select(p => p.RouteId).Distinct(StringComparer.OrdinalIgnoreCase)];
        List<string> said = [];

        if (replaces)
        {
            foreach ((string route, DateTimeOffset? from, DateTimeOffset? to) in points.Select(p => (p.RouteId, p.From, p.To)).Distinct().ToArray())
            {
                foreach (SheetRow old in await sheet.CalibrationsAsync(network, [route], cancellation).ConfigureAwait(false))
                {
                    if (!old.IsNew)
                    {
                        sheet.Cut(old, from, to);
                    }
                }
            }
        }

        foreach (LoadedPoint point in points)
        {
            if (await MarkAsync(network, point.RouteId, point.At, point.From, point.To, cancellation).ConfigureAwait(false) is { } row)
            {
                foreach ((string field, object? value) in point.Attributes ?? new Dictionary<string, object?>())
                {
                    row[field] = value;
                }
            }
        }

        IReadOnlyList<SheetRow> records = await sheet.RoutesAsync(network, routes, cancellation).ConfigureAwait(false);
        said.AddRange(routes.Where(r => !records.Any(x => Same(x.Text(LrsField.RouteId), r)))
            .Select(r => $"Route {r}: it is not there, so its points measure nothing yet."));
        said.AddRange((await GenerateAsync(network, records, true, cancellation).ConfigureAwait(false)).Said);
        return said;
    }

    /// <summary>The calibration points a line needs.</summary>
    /// <param name="network">The network the line is a route of.</param>
    /// <param name="shape">The line.</param>
    /// <param name="byMeasure">Whether it goes the way its measures grow, and not the way it was drawn.</param>
    /// <param name="source">Where its measures come from.</param>
    /// <param name="from">The measure of its start.</param>
    /// <param name="to">The measure of its end.</param>
    /// <returns>Them.</returns>
    public IReadOnlyList<RouteVertex> PointsFor(LrsNetwork network, Geometry? shape, bool byMeasure, CalibrationSource source, double? from, double? to)
    {
        RouteLine line = RouteLine.Of(shape);

        if (line.IsEmpty)
        {
            throw new LrsException("it has no line.");
        }

        if (byMeasure && line.End.M < line.Start.M)
        {
            line = line.Turned();
        }

        switch (source)
        {
            case CalibrationSource.Measures:
                RouteVertex[] ends = [.. line.Parts.SelectMany(p => p[0].Flat(p[^1]) <= Tolerance && p.Count > 3
                    ? new[] { p[0], p[p.Count / 3], p[2 * p.Count / 3], p[^1] } : [p[0], p[^1]]).Where(v => !double.IsNaN(v.M))];
                return ends.Length > 0 ? ends : throw new LrsException("it has no measures.");

            case CalibrationSource.Range:
                return from is { } a && to is { } b
                    ? b < a ? Marks(network, line.Turned(), b, a) : Marks(network, line, a, b)
                    : throw new LrsException("a measure of its start or its end is missing.");

            default:
                return Marks(network, line, 0, null);
        }
    }

    // ---- lines that lie on each other --------------------------------------------------------------------------------

    /// <summary>Makes one line of what several share, and leaves each what is its own.</summary>
    /// <param name="rows">The lines looked at.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The shared lines.</returns>
    public async Task<IReadOnlyList<SheetRow>> SeparateCenterlinesAsync(IReadOnlyList<SheetRow> rows, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<(RouteLine Line, Envelope Box, SortedSet<int> Of)> pieces = [];

        for (int i = 0; i < rows.Count; i++)
        {
            RouteLine rest = RouteLine.Of(rows[i].Shape);

            foreach ((RouteLine line, Envelope box, SortedSet<int> of) in pieces.ToArray())
            {
                if (rest.IsEmpty || !box.Intersects(rest.ToShape()!.Envelope.Expand(Tolerance)) || line.Shared(rest, Tolerance) is not { Count: > 0 } shared)
                {
                    continue;
                }

                Stretch[] on = [.. shared.Select(s => new Stretch(s.From <= Tolerance * 2 ? 0 : s.From, s.To >= line.Length - (Tolerance * 2) ? line.Length : s.To))];
                pieces.RemoveAll(p => ReferenceEquals(p.Line, line));

                foreach (Stretch s in on)
                {
                    Put(line.Along(s.From, s.To), [.. of, i]);
                }

                foreach (Stretch s in RouteLine.Without(new Stretch(0, line.Length), on).Where(s => s.Length > Tolerance))
                {
                    Put(line.Along(s.From, s.To), of);
                }

                rest = RouteLine.Without(new Stretch(0, rest.Length), rest.Shared(line, Tolerance)).Where(s => s.Length > Tolerance * 2)
                    .Aggregate(RouteLine.Empty, (l, s) => l.With(rest.Along(s.From, s.To)));
            }

            if (!rest.IsEmpty)
            {
                Put(rest, [i]);
            }
        }

        SortedSet<int> touched = [.. pieces.Where(p => p.Of.Count > 1).SelectMany(p => p.Of)];
        Dictionary<string, List<string>> becomes = new(StringComparer.OrdinalIgnoreCase);
        List<SheetRow> made = [];

        foreach ((RouteLine line, _, SortedSet<int> of) in pieces.Where(p => p.Of.Count > 1))
        {
            string id = LrsSheet.NewId();
            made.Add(sheet.Add(Definition.CenterlineLayerId, line.ToShape(), new Dictionary<string, object?> { [LrsField.CenterlineId] = Guid.Parse(id) }));

            foreach (int i in of)
            {
                Becomes(IdOf(rows[i])).Add(id);
            }
        }

        foreach (int i in touched)
        {
            RouteLine own = pieces.Where(p => p.Of.Count == 1 && p.Of.Contains(i)).Aggregate(RouteLine.Empty, (l, p) => l.With(p.Line));

            if (own.IsEmpty)
            {
                Becomes(IdOf(rows[i]));
                LrsSheet.Remove(rows[i]);
            }
            else
            {
                Becomes(IdOf(rows[i])).Add(IdOf(rows[i]));
                rows[i].Shape = RouteLine.Joined([own], Tolerance).ToShape();
            }
        }

        HashSet<(string, string?, double?, DateTimeOffset?, DateTimeOffset?)> seen = [];

        foreach (SheetRow use in (await sheet.UsesAsync([.. becomes.Keys], cancellation).ConfigureAwait(false)).ToArray())
        {
            LrsSheet.Remove(use);

            foreach (string id in becomes[use.Text(LrsField.CenterlineId)!])
            {
                if (seen.Add((id, use.Text(LrsField.RouteId), use.Number(LrsField.NetworkId), LrsSheet.From(use), LrsSheet.To(use))))
                {
                    sheet.Add(use.LayerId, null, new Dictionary<string, object?>(use.Values, StringComparer.OrdinalIgnoreCase) { [LrsField.CenterlineId] = Guid.Parse(id) });
                }
            }
        }

        return made;

        void Put(RouteLine line, SortedSet<int> of)
        {
            if (!line.IsEmpty)
            {
                pieces.Add((line, line.ToShape()!.Envelope, of));
            }
        }

        List<string> Becomes(string id) => becomes.TryGetValue(id, out List<string>? list) ? list : becomes[id] = [];
    }

    // ---- where routes meet other things ------------------------------------------------------------------------------

    /// <summary>Makes the places where routes meet other things again.</summary>
    /// <param name="layer">The intersection layer.</param>
    /// <param name="routes">The routes' records, every one of a route together.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many places there are.</returns>
    public async Task<int> IntersectAsync(LrsIntersections layer, IReadOnlyList<SheetRow> routes, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(routes);
        LrsNetwork network = Definition.Network(layer.NetworkId) ?? throw new LrsException($"{layer.Name} belongs to a network that is not there.");
        string[] ids = [.. routes.Select(r => r.Text(LrsField.RouteId)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        List<SheetRow> old = [.. await sheet.ReadAsync(new LrsAsk(layer.LayerId, LrsField.RouteId, ids), cancellation).ConfigureAwait(false)];
        int count = 0;

        foreach (SheetRow route in routes.Where(r => r.Shape is not null))
        {
            RouteLine line = RouteLine.Of(route.Shape);
            Envelope box = route.Shape!.Envelope.Expand(Tolerance);
            string id = route.Text(LrsField.RouteId) ?? string.Empty;

            foreach (IntersectingLayer with in layer.With)
            {
                LrsNetwork? other = Definition.NetworkOf(with.LayerId);

                foreach (SheetRow feature in (await sheet.ReadAsync(new LrsAsk(with.LayerId, Box: box), cancellation).ConfigureAwait(false)).ToArray())
                {
                    (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(route), LrsSheet.To(route));
                    bool dated = other is not null || Definition.EventsOf(with.LayerId) is not null;

                    if ((other?.Id == network.Id && Same(feature.Text(LrsField.RouteId), id)) || (dated && !LrsSheet.Overlaps(feature, from, to)))
                    {
                        continue;
                    }

                    if (dated)
                    {
                        (from, to) = (LrsSheet.Later(from, LrsSheet.From(feature)), LrsSheet.Earlier(to, LrsSheet.To(feature)));
                    }

                    string featureId = feature.Text(other is null ? "globalid" : LrsField.RouteId) ?? LrsSheet.Written(feature.Id);

                    foreach ((RouteVertex at, double height) in Meet(line, feature.Shape))
                    {
                        if (layer.HeightTolerance is { } most && !double.IsNaN(height) && Math.Abs(at.Z - height) > most)
                        {
                            continue;
                        }

                        count++;
                        string name = $"{route.Text(layer.RouteField)}{with.Separator}{(with.NameField is null ? null : feature.Text(with.NameField))}";
                        SheetRow? same = old.FirstOrDefault(r => Same(r.Text(LrsField.RouteId), id) && Same(r.Text(LrsField.FeatureId), featureId)
                            && r.Shape is Point p && Math.Abs(p.X - at.X) <= Tolerance && Math.Abs(p.Y - at.Y) <= Tolerance && LrsSheet.From(r) == from);

                        // A place that is there keeps its id: events are measured from it.
                        if (same is null)
                        {
                            sheet.Add(layer.LayerId, Point.Create(at.X, at.Y, at.Z, at.M), new Dictionary<string, object?>
                            {
                                [LrsField.IntersectionId] = LrsSheet.NewId(),
                                [LrsField.IntersectionName] = name,
                                [LrsField.RouteId] = id,
                                [LrsField.FeatureId] = featureId,
                                [LrsField.FeatureClassName] = other?.Name ?? with.LayerId.ToString(CultureInfo.InvariantCulture),
                                [LrsField.FromDate] = from,
                                [LrsField.ToDate] = to,
                                [LrsField.Measure] = double.IsNaN(at.M) ? null : at.M,
                            });
                            continue;
                        }

                        old.Remove(same);
                        (same[LrsField.IntersectionName], same[LrsField.ToDate], same[LrsField.Measure]) = (name, to, double.IsNaN(at.M) ? null : at.M);
                    }
                }
            }
        }

        old.ForEach(LrsSheet.Remove);
        return count;
    }

    /// <summary>The places where a route meets a shape, each once, with the height of the other there.</summary>
    /// <param name="line">The route.</param>
    /// <param name="shape">The shape.</param>
    /// <returns>Them.</returns>
    public IReadOnlyList<(RouteVertex At, double Height)> Meet(RouteLine line, Geometry? shape)
    {
        ArgumentNullException.ThrowIfNull(line);
        List<(RouteVertex At, double Height)> found = [];

        switch (shape)
        {
            case Point { IsEmpty: false } p:
                Add(p.X, p.Y, p.Z ?? double.NaN);
                break;

            case MultiPoint many:
                foreach (Point p in many.Parts)
                {
                    Add(p.X, p.Y, p.Z ?? double.NaN);
                }

                break;

            case LineString or MultiLineString:
                Cross(RouteLine.Of(shape));
                break;

            case Polygon one:
                Cross(Edge([one]));
                break;

            case MultiPolygon many:
                Cross(Edge(many.Parts));
                break;
        }

        return found;

        static RouteLine Edge(IEnumerable<Polygon> polygons) =>
            RouteLine.Of(new MultiLineString([.. polygons.SelectMany(p => p.Holes.Prepend(p.Shell)).Where(r => !r.IsEmpty).Select(r => new LineString(r.Coordinates))]));

        void Add(double x, double y, double height)
        {
            if (line.Nearest(x, y, Tolerance) is { } place && !found.Any(f => f.At.Flat(line.At(place)) <= Tolerance * 2))
            {
                found.Add((line.At(place), height));
            }
        }

        void Cross(RouteLine other)
        {
            // Where they run together, they meet where that begins and ends.
            foreach (Stretch s in other.Shared(line, Tolerance))
            {
                RouteLine together = other.Along(s.From, s.To);
                Add(together.Start.X, together.Start.Y, together.Start.Z);
                Add(together.End.X, together.End.Y, together.End.Z);
            }

            foreach (IReadOnlyList<RouteVertex> part in line.Parts)
            {
                for (int i = 0; i + 1 < part.Count; i++)
                {
                    (RouteVertex a, RouteVertex b) = (part[i], part[i + 1]);

                    foreach (IReadOnlyList<RouteVertex> theirs in other.Parts)
                    {
                        for (int j = 0; j + 1 < theirs.Count; j++)
                        {
                            (RouteVertex c, RouteVertex d) = (theirs[j], theirs[j + 1]);
                            double cross = ((b.X - a.X) * (d.Y - c.Y)) - ((b.Y - a.Y) * (d.X - c.X));

                            if (cross == 0)
                            {
                                continue;
                            }

                            double t = (((c.X - a.X) * (d.Y - c.Y)) - ((c.Y - a.Y) * (d.X - c.X))) / cross;
                            double u = (((c.X - a.X) * (b.Y - a.Y)) - ((c.Y - a.Y) * (b.X - a.X))) / cross;
                            double one = Tolerance / Math.Max(a.Flat(b), Tolerance);
                            double two = Tolerance / Math.Max(c.Flat(d), Tolerance);

                            if (t < -one || t > 1 + one || u < -two || u > 1 + two)
                            {
                                continue;
                            }

                            RouteVertex at = c.Towards(d, Math.Clamp(u, 0, 1));
                            Add(at.X, at.Y, at.Z);
                        }
                    }
                }
            }
        }
    }

    // ---- where features lie ------------------------------------------------------------------------------------------

    /// <summary>Where a feature lies on a network: on one route when one has it whole, else from one route to another on its line.</summary>
    /// <param name="network">The network.</param>
    /// <param name="shape">The feature's shape.</param>
    /// <param name="at">When; null for now and later.</param>
    /// <param name="reach">How far a route may be.</param>
    /// <param name="spans">Whether it may lie on several routes of a line.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>It, or null when no route is near enough.</returns>
    public async Task<OnNetwork?> OnNetworkAsync(
        LrsNetwork network, Geometry? shape, DateTimeOffset? at, double reach, bool spans, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);

        if (shape is null || shape.IsEmpty)
        {
            return null;
        }

        (SheetRow Row, RouteLine Line)[] routes = [.. (await sheet.ReadAsync(new LrsAsk(network.LayerId, Box: shape.Envelope.Expand(Math.Max(reach, Tolerance))), cancellation)
            .ConfigureAwait(false)).Where(r => LrsSheet.Active(r, at)).Select(r => (r, RouteLine.Of(r.Shape))).OrderBy(r => r.r.Text(LrsField.RouteId), StringComparer.Ordinal)];

        if (shape is Point point)
        {
            var hit = Nearest(point.X, point.Y).FirstOrDefault();
            return hit.Row is null ? null : new OnNetwork(hit.Row, hit.M, null, null);
        }

        RouteLine line = RouteLine.Of(shape);

        if (line.IsEmpty)
        {
            return null;
        }

        var starts = Nearest(line.Start.X, line.Start.Y).ToArray();
        var ends = Nearest(line.End.X, line.End.Y).ToArray();
        var both = starts.Join(ends, s => s.Row, e => e.Row, (s, e) => (Start: s, End: e)).OrderBy(p => Math.Max(p.Start.Off, p.End.Off)).ToArray();

        if (both.Length > 0)
        {
            return new OnNetwork(both[0].Start.Row, Math.Min(both[0].Start.M, both[0].End.M), both[0].Start.Row, Math.Max(both[0].Start.M, both[0].End.M));
        }

        if (!spans)
        {
            return null;
        }

        foreach (var (start, end) in starts.SelectMany(s => ends.Select(e => (s, e))).OrderBy(p => Math.Max(p.s.Off, p.e.Off)))
        {
            if (start.Row.Text(LrsField.LineId) is { } on && Same(on, end.Row.Text(LrsField.LineId)))
            {
                return start.Row.Number(LrsField.LineOrder) <= end.Row.Number(LrsField.LineOrder)
                    ? new OnNetwork(start.Row, start.M, end.Row, end.M) : new OnNetwork(end.Row, end.M, start.Row, start.M);
            }
        }

        return null;

        IEnumerable<(SheetRow Row, double M, double Off)> Nearest(double x, double y) => routes
            .Select(r => (r.Row, r.Line, Place: r.Line.Nearest(x, y, Math.Max(reach, Tolerance)))).Where(r => r.Place is not null)
            .Select(r => (r.Row, r.Line.At(r.Place!.Value).M, r.Place!.Value.Offset)).Where(r => !double.IsNaN(r.M)).OrderBy(r => Math.Round(r.Offset, 9));
    }
}
