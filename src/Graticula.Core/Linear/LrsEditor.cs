using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>What an edit did to a route, as the edit log keeps it.</summary>
/// <param name="Network">The route's network.</param>
/// <param name="Activity">What was done.</param>
/// <param name="RouteId">The route.</param>
/// <param name="ToRouteId">The last route of a run of a line; the route itself for one.</param>
/// <param name="From">When it holds from.</param>
/// <param name="To">When it holds to; null for on and on.</param>
/// <param name="Before">Where the route lay.</param>
/// <param name="After">Where it lies.</param>
/// <param name="Silent">Whether the events do not follow it.</param>
public sealed record RouteEdit(
    LrsNetwork Network, RouteActivity Activity, string RouteId, string ToRouteId, DateTimeOffset? From, DateTimeOffset? To, RouteLine Before,
    RouteLine After, bool Silent = false);

/// <summary>
/// Edits of routes, of the lines they are made of and of the points that measure them — ADR-378 §5.4. An edit holds from its effective
/// date to the end of the route's record that is there then; what was before stays, as a record that ended.
/// </summary>
/// <param name="sheet">The rows, read and changed.</param>
public sealed partial class LrsEditor(LrsSheet sheet)
{
    private static readonly double[] Quarters = [0.25, 0.5, 0.75];

    private readonly List<RouteEdit> _edits = [];
    private readonly HashSet<(int Network, string Line)> _lines = [];

    /// <summary>The system.</summary>
    public LrsDefinition Definition => sheet.Definition;

    /// <summary>The rows.</summary>
    public LrsSheet Sheet => sheet;

    /// <summary>What was done, in order.</summary>
    public IReadOnlyList<RouteEdit> Edits => _edits;

    private double Tolerance => sheet.Definition.Tolerance;

    // ---- a route at a moment -----------------------------------------------------------------------------------------

    /// <summary>A route's record at the date of an edit, with what it is made of.</summary>
    private sealed record Held(LrsNetwork Network, string Id, SheetRow Row, RouteLine Line, DateTimeOffset? From, DateTimeOffset? To)
    {
        public Stretch Range => Line.Range ?? default;

        public string? LineId => Row.Text(LrsField.LineId);

        public double Order => Row.Number(LrsField.LineOrder) ?? 0;

        /// <summary>Whether a stretch is all of it.</summary>
        public bool Whole(double a, double b) => a <= Range.From + Close && b >= Range.To - Close;

        public double Close => Math.Max(1e-6, Range.Length * 1e-9);

        /// <summary>
        /// A measure asked for, as that of the vertex it means: one written with fewer decimals than the route has would cut a
        /// sliver off it that is shorter than the tolerance.
        /// </summary>
        public double Snapped(double measure, double tolerance) => Line.At(measure) is not { } at ? measure
            : Line.Parts.SelectMany(p => p).Where(v => !double.IsNaN(v.M)).OrderBy(v => Math.Abs(v.M - measure)).Take(1)
                .Where(v => v.Flat(at) <= tolerance).Select(v => v.M).DefaultIfEmpty(measure).First();
    }

    private async Task<Held> HoldAsync(LrsNetwork network, string? id, DateTimeOffset? at, CancellationToken cancellation, bool measured = true)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new LrsException("The edit names no route: its routeId is required.");
        }

        IReadOnlyList<SheetRow> every = await sheet.RoutesAsync(network, [id], cancellation).ConfigureAwait(false);

        if (every.Count == 0)
        {
            throw new LrsException($"There is no route '{id}' in {network.Name}.");
        }

        SheetRow row = every.LastOrDefault(r => LrsSheet.Active(r, at))
            ?? throw new LrsException($"Route '{id}' is not there on {Day(at)}. It is there {string.Join(" and ", every.Select(r => $"from {Day(LrsSheet.From(r), "the beginning")} to {Day(LrsSheet.To(r), "now")}"))}.");
        Held held = new(network, row.Text(LrsField.RouteId)!, row, RouteLine.Of(row.Shape), LrsSheet.Later(at, LrsSheet.From(row)), LrsSheet.To(row));
        return !measured || held.Line.Range is not null ? held
            : throw new LrsException($"Route '{id}' has no measures. Add calibration points to it first.");
    }

    private static string Day(DateTimeOffset? at, string none = "that date") =>
        at is { } day ? day.ToString(day.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : none;

    private async Task<IReadOnlyList<SheetRow>> SequenceAsync(Held held, CancellationToken cancellation) =>
        [.. (await sheet.SequenceAsync(held.Network, [held.Id], cancellation).ConfigureAwait(false)).Where(r => LrsSheet.Active(r, At(held)))];

    private async Task<IReadOnlyList<SheetRow>> PointsAsync(Held held, CancellationToken cancellation) =>
        [.. (await sheet.CalibrationsAsync(held.Network, [held.Id], cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Active(r, At(held)) && r.Number(LrsField.Measure) is not null).OrderBy(r => r.Number(LrsField.Measure))];

    // A record with no beginning is looked at when it begins to be sure of: at its end, or now.
    private static DateTimeOffset? At(Held held) => held.From ?? (held.To is { } to ? to.AddTicks(-1) : null);

    /// <summary>A route's line out of what it is made of at a moment.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="id">The route.</param>
    /// <param name="at">The moment; null for now and later.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>The line, the points that do not lie on it, and how many lines it is made of.</returns>
    public async Task<(RouteLine Line, IReadOnlyList<Calibration> Off, int Centerlines)> BuildAsync(
        LrsNetwork network, string id, DateTimeOffset? at, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        string[] centerlines = [.. (await sheet.SequenceAsync(network, [id], cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Active(r, at)).Select(r => r.Text(LrsField.CenterlineId)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, SheetRow> lines = (await sheet.CenterlinesAsync(centerlines, cancellation).ConfigureAwait(false))
            .DistinctBy(r => r.Text(LrsField.CenterlineId), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(r => r.Text(LrsField.CenterlineId)!, StringComparer.OrdinalIgnoreCase);
        List<Calibration> points = [.. (await sheet.CalibrationsAsync(network, [id], cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Active(r, at) && r.Shape is Point { IsEmpty: false } && r.Number(LrsField.Measure) is not null)
            .Select(r => new Calibration(PlaceOf(r), r.Id))];
        RouteLine joined = RouteLine.Joined(centerlines.Where(lines.ContainsKey).Select(c => RouteLine.Of(lines[c].Shape)), Tolerance);
        return (joined.Calibrated(points, Tolerance, out IReadOnlyList<Calibration> off), off, lines.Count);
    }

    private static RouteVertex PlaceOf(SheetRow point) =>
        point.Shape is Point at ? new RouteVertex(at.X, at.Y, at.Z ?? 0, point.Number(LrsField.Measure) ?? double.NaN) : default;

    /// <summary>Writes a route's record for the time of the edit, out of what it is made of now.</summary>
    private async Task<RouteLine> FinishAsync(Held held, RouteActivity activity, CancellationToken cancellation, string? toRoute = null, Stretch? where = null)
    {
        (RouteLine after, _, int lines) = await BuildAsync(held.Network, held.Id, At(held), cancellation).ConfigureAwait(false);

        if (lines == 0 || after.IsEmpty)
        {
            throw new LrsException($"Nothing of route '{held.Id}' would be left on {Day(held.From)}. Retire the whole route.");
        }

        SheetRow row = sheet.Carve(held.Row, held.From, held.To);
        row.Shape = after.ToShape();
        Log(held.Network, activity, held.Id, toRoute ?? held.Id, held.From, held.To, held.Line, after, row, where);
        return after;
    }

    private void Log(
        LrsNetwork network, RouteActivity activity, string id, string toId, DateTimeOffset? from, DateTimeOffset? to, RouteLine before, RouteLine after,
        SheetRow? route, Stretch? where = null)
    {
        _edits.Add(new RouteEdit(network, activity, id, toId, from, to, before, after, CalibratesSilently && activity == RouteActivity.Calibrate));

        if (route?.Text(LrsField.LineId) is { } line)
        {
            _lines.Add((network.Id, line));
        }

        if (!Enum.IsDefined(activity) || activity is RouteActivity.Reverse or RouteActivity.Rename or RouteActivity.Delete)
        {
            return;
        }

        RouteLine shown = after.IsEmpty || activity == RouteActivity.Retire ? before : after;

        if (where is { } stretch && shown.Between(stretch.From, stretch.To) is { IsEmpty: false } part)
        {
            shown = part;
        }

        sheet.Add(sheet.Definition.RedlineLayerId, shown.ToShape(), new Dictionary<string, object?>
        {
            [LrsField.RouteId] = id,
            [LrsField.RouteName] = route?.Text(LrsField.RouteName),
            [LrsField.FromMeasure] = shown.Range?.From,
            [LrsField.ToMeasure] = shown.Range?.To,
            [LrsField.EffectiveDate] = from,
            [LrsField.ActivityType] = (long)activity,
            [LrsField.NetworkId] = (long)network.Id,
        });
    }

    // ---- the points that measure -------------------------------------------------------------------------------------

    private async Task<SheetRow?> MarkAsync(
        LrsNetwork network, string route, RouteVertex at, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellation)
    {
        // Two points of a route in one place with one measure say one thing.
        if ((await sheet.CalibrationsAsync(network, [route], cancellation).ConfigureAwait(false)).Any(
            r => LrsSheet.Active(r, from) && LrsSheet.Overlaps(r, from, to) && PlaceOf(r).Flat(at) <= Tolerance && Math.Abs(PlaceOf(r).M - at.M) < 1e-6))
        {
            return null;
        }

        return sheet.Add(sheet.Definition.CalibrationLayerId, Point.Create(at.X, at.Y, at.Z, null), new Dictionary<string, object?>
        {
            [LrsField.RouteId] = route,
            [LrsField.NetworkId] = (long)network.Id,
            [LrsField.Measure] = at.M,
            [LrsField.FromDate] = from,
            [LrsField.ToDate] = to,
        });
    }

    private async Task RemeasureAsync(Held held, Func<double, bool> which, Func<double, double> measure, CancellationToken cancellation)
    {
        foreach (SheetRow point in await PointsAsync(held, cancellation).ConfigureAwait(false))
        {
            double was = point.Number(LrsField.Measure)!.Value;

            if (which(was) && Math.Abs(measure(was) - was) > 1e-9)
            {
                sheet.Carve(point, held.From, held.To)[LrsField.Measure] = measure(was);
            }
        }
    }

    /// <summary>The measure on the far side of a gap.</summary>
    /// <param name="network">The network, for its rule.</param>
    /// <param name="before">The measure on this side.</param>
    /// <param name="distance">The straight distance over the gap, in the layers' units.</param>
    /// <returns>It.</returns>
    public double OverGap(LrsNetwork network, double before, double distance)
    {
        ArgumentNullException.ThrowIfNull(network);
        return network.Gap switch
        {
            GapRule.AddingEuclideanDistance => before + (distance * Definition.Scale(network)),
            GapRule.AddingIncrement => before + network.GapOffset,
            _ => network.GapOffset <= 0 ? before : (Math.Floor((before / network.GapOffset) + 1e-9) + 1) * network.GapOffset,
        };
    }

    /// <summary>
    /// The calibration points a new line needs: at both ends of each part, and two inside a part that ends where it begins, so that
    /// its direction is known.
    /// </summary>
    /// <param name="network">The network.</param>
    /// <param name="line">The line, going the way its measures grow.</param>
    /// <param name="from">The measure of its start.</param>
    /// <param name="to">The measure of its end; null for as long as it is.</param>
    /// <returns>The points.</returns>
    public IReadOnlyList<RouteVertex> Marks(LrsNetwork network, RouteLine line, double from, double? to)
    {
        ArgumentNullException.ThrowIfNull(line);
        double scale = Definition.Scale(network);

        // The gaps take what their rule says, and the lines share the rest.
        IReadOnlyList<RouteVertex> plain = Along(scale);

        if (to is not { } wanted || line.IsEmpty)
        {
            return plain;
        }

        if (wanted <= from)
        {
            throw new LrsException("The measure at the end of a route must be greater than the one at its start.");
        }

        double gaps = plain[^1].M - from - (line.Length * scale);
        double rest = wanted - from - gaps;

        if (rest <= 0)
        {
            throw new LrsException($"The gaps of the route take {LrsSheet.Say(gaps)}, and there is no measure left for its lines.");
        }

        List<RouteVertex> marks = [.. Along(rest / line.Length)];
        marks[^1] = marks[^1] with { M = wanted };
        return marks;

        List<RouteVertex> Along(double each)
        {
            List<RouteVertex> marks = [];
            double measure = from;

            for (int p = 0; p < line.Parts.Count; p++)
            {
                RouteLine part = new([line.Parts[p]]);

                if (p > 0)
                {
                    measure = OverGap(network, measure, line.Parts[p - 1][^1].Flat(line.Parts[p][0]));
                }

                marks.Add(part.Start with { M = measure });

                if (part.Start.Flat(part.End) <= Tolerance)
                {
                    for (int third = 1; third <= 2; third++)
                    {
                        marks.Add(part.Along(0, part.Length * third / 3).End with { M = measure + (part.Length * third / 3 * each) });
                    }
                }

                measure += part.Length * each;
                marks.Add(part.End with { M = measure });
            }

            return marks;
        }
    }

    // ---- lines -------------------------------------------------------------------------------------------------------

    private void Use(LrsNetwork network, string route, IEnumerable<string> centerlines, DateTimeOffset? from, DateTimeOffset? to)
    {
        foreach (string centerline in centerlines.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            sheet.Add(sheet.Definition.SequenceTableId, null, new Dictionary<string, object?>
            {
                [LrsField.NetworkId] = (long)network.Id,
                [LrsField.CenterlineId] = Guid.Parse(centerline),
                [LrsField.RouteId] = route,
                [LrsField.FromDate] = from,
                [LrsField.ToDate] = to,
            });
        }
    }

    /// <summary>The lines a client chose, joined the way they are to be measured.</summary>
    private async Task<(IReadOnlyList<string> Ids, RouteLine Line)> ChosenAsync(
        IReadOnlyList<long> objectIds, IReadOnlyCollection<long> flipped, CancellationToken cancellation)
    {
        if (objectIds.Count == 0)
        {
            throw new LrsException("Choose at least one centerline: centerlineObjectIds is empty.");
        }

        Dictionary<long, SheetRow> rows = (await sheet.ReadAsync(
            new LrsAsk(sheet.Definition.CenterlineLayerId, ObjectIds: objectIds), cancellation).ConfigureAwait(false)).ToDictionary(r => r.ObjectId);
        List<string> ids = [];
        List<RouteLine> lines = [];

        foreach (long objectId in objectIds.Distinct())
        {
            if (!rows.TryGetValue(objectId, out SheetRow? row))
            {
                throw new LrsException($"There is no centerline {objectId}.");
            }

            RouteLine line = RouteLine.Of(row.Shape);

            if (line.IsEmpty)
            {
                throw new LrsException($"Centerline {objectId} has no line.");
            }

            ids.Add(IdOf(row));
            lines.Add(flipped.Contains(objectId) ? line.Turned() : line);
        }

        return (ids, RouteLine.Joined(lines, Tolerance));
    }

    /// <summary>A centerline's id, given to it now when it was drawn without one.</summary>
    private static string IdOf(SheetRow centerline)
    {
        if (centerline.Text(LrsField.CenterlineId) is { } id)
        {
            return id;
        }

        string made = LrsSheet.NewId();
        centerline[LrsField.CenterlineId] = Guid.Parse(made);
        return made;
    }

    /// <summary>Cuts a line in two and gives every route that has it both halves. The routes stay as they are.</summary>
    private async Task<SheetRow> SplitAsync(SheetRow centerline, double along, CancellationToken cancellation)
    {
        RouteLine line = RouteLine.Of(centerline.Shape);
        string id = IdOf(centerline);
        string second = LrsSheet.NewId();
        Dictionary<string, object?> values = new(centerline.Values, StringComparer.OrdinalIgnoreCase) { [LrsField.CenterlineId] = Guid.Parse(second) };
        SheetRow made = sheet.Add(centerline.LayerId, line.Along(along, line.Length).ToShape(), values);
        centerline.Shape = line.Along(0, along).ToShape();
        await AlsoAsync(id, second, cancellation).ConfigureAwait(false);
        return made;
    }

    /// <summary>Gives every route that has a line another one too.</summary>
    private async Task AlsoAsync(string id, string other, CancellationToken cancellation)
    {
        foreach (SheetRow use in await sheet.UsesAsync([id], cancellation).ConfigureAwait(false))
        {
            sheet.Add(use.LayerId, null, new Dictionary<string, object?>(use.Values, StringComparer.OrdinalIgnoreCase)
            {
                [LrsField.CenterlineId] = Guid.Parse(other),
            });
        }
    }

    /// <summary>Cuts the lines of a route at a measure, where one goes through it.</summary>
    private async Task CutAtAsync(Held held, double measure, CancellationToken cancellation)
    {
        foreach (RouteVertex at in held.Line.Everywhere(measure).ToArray())
        {
            foreach (SheetRow centerline in await LinesOfAsync(held, cancellation).ConfigureAwait(false))
            {
                RouteLine line = RouteLine.Of(centerline.Shape);

                if (line.Nearest(at.X, at.Y, Tolerance) is { } place && place.Along > Tolerance && place.Along < line.Length - Tolerance
                    && line.Start.Flat(at) > Tolerance && line.End.Flat(at) > Tolerance)
                {
                    await SplitAsync(centerline, place.Along, cancellation).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task<IReadOnlyList<SheetRow>> LinesOfAsync(Held held, CancellationToken cancellation) =>
        await sheet.CenterlinesAsync(
            [.. (await SequenceAsync(held, cancellation).ConfigureAwait(false)).Select(r => r.Text(LrsField.CenterlineId)).OfType<string>().Distinct()],
            cancellation).ConfigureAwait(false);

    /// <summary>What was taken out of a route.</summary>
    private sealed record Taken(IReadOnlyList<string> Centerlines, RouteLine Line, IReadOnlyList<RouteVertex> Points);

    /// <summary>Takes a stretch out of a route for the time of the edit, and marks the ends it leaves.</summary>
    private async Task<Taken> TakeAsync(Held held, double a, double b, CancellationToken cancellation)
    {
        await CutAtAsync(held, a, cancellation).ConfigureAwait(false);
        await CutAtAsync(held, b, cancellation).ConfigureAwait(false);
        List<string> taken = [];
        Dictionary<string, SheetRow> lines = (await LinesOfAsync(held, cancellation).ConfigureAwait(false))
            .ToDictionary(r => r.Text(LrsField.CenterlineId)!, StringComparer.OrdinalIgnoreCase);

        foreach (SheetRow use in await SequenceAsync(held, cancellation).ConfigureAwait(false))
        {
            if (use.Text(LrsField.CenterlineId) is { } id && lines.TryGetValue(id, out SheetRow? row) && Within(RouteLine.Of(row.Shape)))
            {
                taken.Add(id);
                sheet.Cut(use, held.From, held.To);
            }
        }

        if (taken.Count == 0)
        {
            throw new LrsException($"Route '{held.Id}' has no line between {LrsSheet.Say(a)} and {LrsSheet.Say(b)}.");
        }

        List<RouteVertex> points = [];

        foreach (SheetRow point in await PointsAsync(held, cancellation).ConfigureAwait(false))
        {
            RouteVertex at = PlaceOf(point);

            if (at.M >= a - held.Close && at.M <= b + held.Close)
            {
                points.Add(at);
                sheet.Cut(point, held.From, held.To);
            }
        }

        if (a > held.Range.From + held.Close && held.Line.Between(held.Range.From, a) is { IsEmpty: false } before)
        {
            await MarkAsync(held.Network, held.Id, before.End with { M = a }, held.From, held.To, cancellation).ConfigureAwait(false);
        }

        if (b < held.Range.To - held.Close && held.Line.Between(b, held.Range.To) is { IsEmpty: false } after)
        {
            await MarkAsync(held.Network, held.Id, after.Start with { M = b }, held.From, held.To, cancellation).ConfigureAwait(false);
        }

        return new Taken(taken, held.Line.Between(a, b), points);

        // A line is in the stretch when its middle and both its quarters are.
        bool Within(RouteLine line) => Quarters.All(q =>
        {
            RouteVertex at = line.Along(0, line.Length * q).End;
            return held.Line.Near(at.X, at.Y, Tolerance).Any(n => held.Line.At(n).M is double m && m > a - held.Close && m < b + held.Close);
        });
    }

    /// <summary>Ends a route from the date of the edit on.</summary>
    private async Task EndAsync(Held held, CancellationToken cancellation)
    {
        foreach (SheetRow row in await sheet.RoutesAsync(held.Network, [held.Id], cancellation).ConfigureAwait(false))
        {
            sheet.Cut(row, held.From, null);
        }

        foreach (SheetRow row in (await sheet.SequenceAsync(held.Network, [held.Id], cancellation).ConfigureAwait(false))
                     .Concat(await sheet.CalibrationsAsync(held.Network, [held.Id], cancellation).ConfigureAwait(false)))
        {
            sheet.Cut(row, held.From, null);
        }

        if (held.LineId is { } line)
        {
            _lines.Add((held.Network.Id, line));
        }
    }

    // ---- names -------------------------------------------------------------------------------------------------------

    /// <summary>Makes a route's record.</summary>
    private async Task<(string Id, RouteLine Line)> MakeAsync(
        LrsNetwork network, IReadOnlyDictionary<string, object?> attributes, IReadOnlyList<string> centerlines, IReadOnlyList<RouteVertex> marks,
        DateTimeOffset? from, DateTimeOffset? to, (string Id, string Name, double Order)? line, RouteActivity? activity, CancellationToken cancellation)
    {
        Dictionary<string, object?> values = new(attributes, StringComparer.OrdinalIgnoreCase);
        string? name = Convert.ToString(values.GetValueOrDefault(LrsField.RouteName), CultureInfo.InvariantCulture);
        string id = RouteIdOf(network, values);
        values[LrsField.RouteId] = id;
        values[LrsField.FromDate] = from;
        values[LrsField.ToDate] = to;

        if (string.IsNullOrWhiteSpace(name) && network.MakesRouteIds)
        {
            throw new LrsException($"A new route of {network.Name} needs a name: give {LrsField.RouteName} in its attributes.");
        }

        if (network.SupportsLines)
        {
            if (line is not { } on)
            {
                on = await LineNamedAsync(network, Convert.ToString(values.GetValueOrDefault(LrsField.LineName), CultureInfo.InvariantCulture), cancellation)
                    .ConfigureAwait(false);
            }

            (values[LrsField.LineId], values[LrsField.LineName], values[LrsField.LineOrder]) = (on.Id, on.Name, (long)Math.Round(on.Order));
        }

        await FreeAsync(network, id, name, from, to, cancellation).ConfigureAwait(false);
        Use(network, id, centerlines, from, to);

        foreach (RouteVertex mark in marks)
        {
            await MarkAsync(network, id, mark, from, to, cancellation).ConfigureAwait(false);
        }

        (RouteLine shape, _, _) = await BuildAsync(network, id, from ?? (to is { } end ? end.AddTicks(-1) : null), cancellation).ConfigureAwait(false);
        SheetRow row = sheet.Add(network.LayerId, shape.ToShape(), values);

        if (activity is { } done)
        {
            Log(network, done, id, id, from, to, RouteLine.Empty, shape, row);
        }
        else if (values.GetValueOrDefault(LrsField.LineId) is string lineId)
        {
            _lines.Add((network.Id, lineId));
        }

        return (id, shape);
    }

    /// <summary>A line of a network by its name, with the place after its last route.</summary>
    private async Task<(string Id, string Name, double Order)> LineNamedAsync(LrsNetwork network, string? name, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new LrsException($"A new route of {network.Name} needs the name of its line: give {LrsField.LineName} in its attributes.");
        }

        IReadOnlyList<SheetRow> there = await sheet.ReadAsync(new LrsAsk(network.LayerId, LrsField.LineName, [name]), cancellation).ConfigureAwait(false);
        return there.Count == 0
            ? (LrsSheet.NewId(), name, 100)
            : (there[0].Text(LrsField.LineId) ?? LrsSheet.NewId(), there[0].Text(LrsField.LineName)!, (there.Max(r => r.Number(LrsField.LineOrder)) ?? 0) + 100);
    }

    /// <summary>Refuses a route id or a name another route has at the same time.</summary>
    private async Task FreeAsync(
        LrsNetwork network, string id, string? name, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellation)
    {
        if ((await sheet.RoutesAsync(network, [id], cancellation).ConfigureAwait(false)).Any(r => LrsSheet.Overlaps(r, from, to)))
        {
            throw new LrsException($"There is a route '{id}' in {network.Name} at that time already.");
        }

        if (!string.IsNullOrWhiteSpace(name)
            && (await sheet.ReadAsync(new LrsAsk(network.LayerId, LrsField.RouteName, [name]), cancellation).ConfigureAwait(false))
                .Any(r => LrsSheet.Overlaps(r, from, to) && !string.Equals(r.Text(LrsField.RouteId), id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new LrsException($"There is a route called '{name}' in {network.Name} at that time already.");
        }
    }

    /// <summary>A route's id: made here, put together from its fields, or as it was given.</summary>
    /// <param name="network">The network.</param>
    /// <param name="values">The route's values.</param>
    /// <returns>The id.</returns>
    public static string RouteIdOf(LrsNetwork network, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(values);

        if (network.RouteIdFields.Count > 0)
        {
            return string.Join(network.RouteIdSeparator, network.RouteIdFields.Select(f => Part(f, Convert.ToString(values.GetValueOrDefault(f.Name), CultureInfo.InvariantCulture))));
        }

        if (network.MakesRouteIds)
        {
            return Convert.ToString(values.GetValueOrDefault(LrsField.RouteId), CultureInfo.InvariantCulture) is { Length: > 0 } wanted
                ? throw new LrsException($"The server makes the route ids of {network.Name}, so a new route cannot be given '{wanted}'. Leave {LrsField.RouteId} out.")
                : LrsSheet.NewId();
        }

        return Convert.ToString(values.GetValueOrDefault(LrsField.RouteId), CultureInfo.InvariantCulture) is { Length: > 0 } given
            ? given
            : throw new LrsException($"A new route of {network.Name} needs its id: give {LrsField.RouteId} in its attributes.");
    }

    /// <summary>One field's part of a route id.</summary>
    private static string Part(RouteIdField field, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return !field.AllowsNull ? throw new LrsException($"The route id needs a value for {field.Name}.")
                : field.PadsNull && field.Length > 0 ? Fill(string.Empty) : string.Empty;
        }

        if (field.Lookup is { } lookup && !field.AnyValue && !lookup.ContainsKey(value))
        {
            throw new LrsException($"'{value}' is not a value of {field.Name}. Its values are {string.Join(", ", lookup.Keys.Take(20))}.");
        }

        if (field.Length > 0 && value.Length > field.Length)
        {
            throw new LrsException($"'{value}' is longer than the {field.Length} characters of {field.Name}.");
        }

        return field.Length > 0 ? Fill(value) : value;

        string Fill(string text)
        {
            char pad = field.Padding.Length > 0 ? field.Padding[0] : ' ';
            return field.Place switch
            {
                "Left" => text.PadLeft(field.Length, pad),
                "Right" => text.PadRight(field.Length, pad),
                "LeftAndRight" => text.PadLeft(text.Length + ((field.Length - text.Length) / 2), pad).PadRight(field.Length, pad),
                _ => text,
            };
        }
    }
}
