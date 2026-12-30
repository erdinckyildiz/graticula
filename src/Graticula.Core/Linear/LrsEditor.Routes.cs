using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;

namespace Graticula.Linear;

/// <summary>A route to make.</summary>
/// <param name="Centerlines">The object ids of its lines, in its direction.</param>
/// <param name="Flipped">Those that go the other way.</param>
/// <param name="FromMeasure">The measure of its start; null for 0.</param>
/// <param name="ToMeasure">The measure of its end; null for as long as it is.</param>
/// <param name="Attributes">Its values, with its name and when it begins and ends.</param>
public sealed record CreateRoute(
    IReadOnlyList<long> Centerlines, IReadOnlyCollection<long> Flipped, double? FromMeasure, double? ToMeasure,
    IReadOnlyDictionary<string, object?> Attributes);

/// <summary>A route to make longer.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="Effective">When it holds from.</param>
/// <param name="Centerlines">The object ids of the lines to add.</param>
/// <param name="Flipped">Those that go the other way.</param>
/// <param name="FromMeasure">The measure where what is added starts.</param>
/// <param name="ToMeasure">The measure where it ends.</param>
/// <param name="AtEnd">Whether it goes after the end of the route and not before its start.</param>
/// <param name="Recalibrates">Whether what comes after moves with it.</param>
/// <param name="NewRoute">The values of the route it becomes when its measures do not go on from the route's.</param>
public sealed record ExtendRoute(
    string? RouteId, DateTimeOffset? Effective, IReadOnlyList<long> Centerlines, IReadOnlyCollection<long> Flipped, double? FromMeasure,
    double? ToMeasure, bool AtEnd, bool Recalibrates = true, IReadOnlyDictionary<string, object?>? NewRoute = null);

/// <summary>A stretch of a route, or of a run of routes of a line, to put elsewhere.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="ToRouteId">The last route of the run; null for the route alone.</param>
/// <param name="Effective">When it holds from.</param>
/// <param name="Centerlines">The object ids of the new lines.</param>
/// <param name="Flipped">Those that go the other way.</param>
/// <param name="SourceFrom">Where the stretch starts on the route.</param>
/// <param name="SourceTo">Where it ends on the last route.</param>
/// <param name="FromMeasure">The measure where the new lines start.</param>
/// <param name="ToMeasure">The measure where they end.</param>
/// <param name="Recalibrates">Whether what comes after moves with it.</param>
/// <param name="NewRoute">The values of the route the new lines become, when they become one.</param>
/// <param name="NewDownstream">The values of the route that what comes after becomes, when it becomes one.</param>
/// <param name="AbandonedLine">The line the old stretch goes to, when it is kept.</param>
/// <param name="Abandoned">The values of the routes it becomes there.</param>
public sealed record RealignRoute(
    string? RouteId, string? ToRouteId, DateTimeOffset? Effective, IReadOnlyList<long> Centerlines, IReadOnlyCollection<long> Flipped,
    double SourceFrom, double SourceTo, double? FromMeasure, double? ToMeasure, bool Recalibrates = true,
    IReadOnlyDictionary<string, object?>? NewRoute = null, IReadOnlyDictionary<string, object?>? NewDownstream = null, string? AbandonedLine = null,
    IReadOnlyList<IReadOnlyDictionary<string, object?>>? Abandoned = null);

/// <summary>A stretch of a route, or of a run of routes of a line, to give to another route.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="ToRouteId">The last route of the run; null for the route alone.</param>
/// <param name="Effective">When it holds from.</param>
/// <param name="SourceFrom">Where the stretch starts on the route.</param>
/// <param name="SourceTo">Where it ends on the last route.</param>
/// <param name="RecalibratesSource">Whether what comes after it on its own route moves up.</param>
/// <param name="FromMeasure">The measure of its start on the other route.</param>
/// <param name="ToMeasure">The measure of its end there.</param>
/// <param name="KeepsPoints">Whether the calibration points inside go with it.</param>
/// <param name="TargetRouteId">The other route; null for new ones.</param>
/// <param name="RecalibratesTarget">Whether what comes after it on the other route moves on.</param>
/// <param name="NewLine">The line of the new routes; null for the line of the first route.</param>
/// <param name="NewRoutes">The values of the new routes: one for each, or one for all together.</param>
public sealed record ReassignRoute(
    string? RouteId, string? ToRouteId, DateTimeOffset? Effective, double? SourceFrom, double? SourceTo, bool RecalibratesSource, double? FromMeasure,
    double? ToMeasure, bool KeepsPoints, string? TargetRouteId, bool RecalibratesTarget, string? NewLine,
    IReadOnlyList<IReadOnlyDictionary<string, object?>>? NewRoutes);

/// <summary>A route, a stretch of one or a run of routes of a line, to end.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="ToRouteId">The last route of the run; null for the route alone.</param>
/// <param name="Effective">When it ends.</param>
/// <param name="From">Where the stretch starts; null for the start of the route.</param>
/// <param name="To">Where it ends; null for the end of the last route.</param>
/// <param name="Recalibrates">Whether what comes after moves up.</param>
public sealed record RetireRoute(string? RouteId, string? ToRouteId, DateTimeOffset? Effective, double? From, double? To, bool Recalibrates = true);

public sealed partial class LrsEditor
{
    /// <summary>Makes a route out of lines.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="asked">What was asked.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>Its id.</returns>
    public async Task<string> CreateAsync(LrsNetwork network, CreateRoute asked, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(asked);
        Editable(network);
        (IReadOnlyList<string> lines, RouteLine line) = await ChosenAsync(asked.Centerlines, asked.Flipped, cancellation).ConfigureAwait(false);
        SheetRow given = new(network.LayerId, 0, Guid.Empty, null, asked.Attributes);
        (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(given), LrsSheet.To(given));

        if (from is not null && to is not null && to <= from)
        {
            throw new LrsException("The route ends before it begins.");
        }

        IReadOnlyList<RouteVertex> marks = Marks(network, line, asked.FromMeasure ?? 0, asked.ToMeasure);
        (string id, _) = await MakeAsync(network, asked.Attributes, lines, marks, from, to, null, RouteActivity.Create, cancellation).ConfigureAwait(false);
        return id;
    }

    private static void Editable(LrsNetwork network)
    {
        if (network.DerivedFrom is not null)
        {
            throw new LrsException($"The routes of {network.Name} are made from the lines of another network. Edit the routes of that one.");
        }
    }

    /// <summary>Adds lines before the start of a route or after its end.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="asked">What was asked.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task ExtendAsync(LrsNetwork network, ExtendRoute asked, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(asked);
        Editable(network);
        Held held = await HoldAsync(network, asked.RouteId, asked.Effective, cancellation).ConfigureAwait(false);
        (IReadOnlyList<string> lines, RouteLine line) = await ChosenAsync(asked.Centerlines, asked.Flipped, cancellation).ConfigureAwait(false);

        if (asked.AtEnd)
        {
            double away = Math.Min(line.Start.Flat(held.Line.End), line.End.Flat(held.Line.End));
            line = asked.Flipped.Count == 0 && line.End.Flat(held.Line.End) < line.Start.Flat(held.Line.End) ? line.Turned() : line;
            bool touches = away <= Tolerance;
            double goesOn = touches ? held.Range.To : OverGap(network, held.Range.To, away);
            double from = asked.FromMeasure ?? goesOn;

            // Two measures in one place are an equation, and what is after it is another route.
            if (from < held.Range.To - held.Close || (touches && Math.Abs(from - goesOn) > held.Close))
            {
                await GoesOnAsAsync(held, lines, Marks(network, line, from, asked.ToMeasure), asked.NewRoute, after: true, cancellation).ConfigureAwait(false);
                return;
            }

            Use(network, held.Id, lines, held.From, held.To);

            foreach (RouteVertex mark in Marks(network, line, from, asked.ToMeasure))
            {
                await MarkAsync(network, held.Id, mark, held.From, held.To, cancellation).ConfigureAwait(false);
            }
        }
        else
        {
            double away = Math.Min(line.Start.Flat(held.Line.Start), line.End.Flat(held.Line.Start));
            line = asked.Flipped.Count == 0 && line.Start.Flat(held.Line.Start) < line.End.Flat(held.Line.Start) ? line.Turned() : line;
            bool touches = away <= Tolerance;
            double length = Marks(network, line, 0, null)[^1].M;
            double start = held.Range.From;
            double from = asked.FromMeasure ?? (asked.ToMeasure is { } end ? end - length : asked.Recalibrates ? start : start - length);
            double to = asked.ToMeasure ?? from + length;
            double goesOn = touches ? to : OverGap(network, to, away);

            if (asked.Recalibrates)
            {
                await RemeasureAsync(held, _ => true, m => m + goesOn - start, cancellation).ConfigureAwait(false);
            }
            else if (to > start + held.Close || (touches && Math.Abs(to - start) > held.Close))
            {
                await GoesOnAsAsync(held, lines, Marks(network, line, from, to), asked.NewRoute, after: false, cancellation).ConfigureAwait(false);
                return;
            }

            Use(network, held.Id, lines, held.From, held.To);

            foreach (RouteVertex mark in Marks(network, line, from, to))
            {
                await MarkAsync(network, held.Id, mark, held.From, held.To, cancellation).ConfigureAwait(false);
            }
        }

        await FinishAsync(held, RouteActivity.Extend, cancellation).ConfigureAwait(false);
    }

    /// <summary>What is added becomes a route of its own beside the one it is added to.</summary>
    private async Task GoesOnAsAsync(
        Held held, IReadOnlyList<string> lines, IReadOnlyList<RouteVertex> marks, IReadOnlyDictionary<string, object?>? values, bool after,
        CancellationToken cancellation)
    {
        if (values is null || !held.Network.SupportsLines)
        {
            throw new LrsException(
                $"The measures do not go on from those of route '{held.Id}', so what is added is another route."
                + (held.Network.SupportsLines ? " Give newRouteAttributes with its name." : $" {held.Network.Name} has no lines; make a new route instead."));
        }

        (string, string, double) at = await BesideAsync(held, after, cancellation).ConfigureAwait(false);
        await MakeAsync(held.Network, values, lines, marks, held.From, held.To, at, RouteActivity.Create, cancellation).ConfigureAwait(false);
    }

    /// <summary>The place on a line beside one of its routes.</summary>
    private async Task<(string Id, string Name, double Order)> BesideAsync(Held held, bool after, CancellationToken cancellation)
    {
        string line = held.LineId ?? throw new LrsException($"Route '{held.Id}' is on no line.");
        double[] orders = [.. (await sheet.LineAsync(held.Network, line, cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Overlaps(r, held.From, held.To) && r.Text(LrsField.RouteId) != held.Id).Select(r => r.Number(LrsField.LineOrder)).OfType<double>()];
        double order = after
            ? orders.Where(o => o > held.Order).Select(o => (o + held.Order) / 2).DefaultIfEmpty(held.Order + 100).Min()
            : orders.Where(o => o < held.Order).Select(o => (o + held.Order) / 2).DefaultIfEmpty(held.Order / 2).Max();

        // No whole number lies between: the line is numbered anew, by hundreds.
        if (Math.Round(order) == held.Order || orders.Contains(Math.Round(order)))
        {
            int place = 1;

            foreach (IGrouping<double?, SheetRow> same in (await sheet.LineAsync(held.Network, line, cancellation).ConfigureAwait(false))
                         .GroupBy(r => r.Number(LrsField.LineOrder)).ToArray())
            {
                foreach (SheetRow row in same)
                {
                    row[LrsField.LineOrder] = (long)(place * 100);
                }

                place++;
            }

            order = (held.Row.Number(LrsField.LineOrder) ?? 0) + (after ? 50 : -50);
        }

        return (line, held.Row.Text(LrsField.LineName) ?? string.Empty, order);
    }

    /// <summary>The routes of a line from one to another, each with the stretch that is meant of it.</summary>
    private async Task<IReadOnlyList<(Held Route, double From, double To)>> RunAsync(
        LrsNetwork network, string? id, string? toId, DateTimeOffset? at, double? from, double? to, CancellationToken cancellation)
    {
        Held first = await HoldAsync(network, id, at, cancellation).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(toId) || string.Equals(toId, first.Id, StringComparison.OrdinalIgnoreCase))
        {
            (double a, double b) = (from is { } x ? first.Snapped(x, Tolerance) : first.Range.From, to is { } y ? first.Snapped(y, Tolerance) : first.Range.To);
            (a, b) = (Math.Max(Math.Min(a, b), first.Range.From), Math.Min(Math.Max(a, b), first.Range.To));
            return b - a > first.Close ? [(first, a, b)]
                : throw new LrsException($"Route '{first.Id}' runs from {LrsSheet.Say(first.Range.From)} to {LrsSheet.Say(first.Range.To)}; the stretch asked for is not on it.");
        }

        if (!network.SupportsLines)
        {
            throw new LrsException($"{network.Name} has no lines, so an edit is of one route: leave toRouteId out.");
        }

        Held last = await HoldAsync(network, toId, at, cancellation).ConfigureAwait(false);

        if (first.LineId is null || !string.Equals(first.LineId, last.LineId, StringComparison.OrdinalIgnoreCase))
        {
            throw new LrsException($"Routes '{first.Id}' and '{last.Id}' are not on one line.");
        }

        if (first.Order > last.Order)
        {
            (first, last, from, to) = (last, first, to, from);
        }

        List<(Held, double, double)> run = [];

        foreach (SheetRow row in (await sheet.LineAsync(network, first.LineId!, cancellation).ConfigureAwait(false))
                     .Where(r => LrsSheet.Active(r, at) && r.Number(LrsField.LineOrder) >= first.Order && r.Number(LrsField.LineOrder) <= last.Order).ToArray())
        {
            Held held = await HoldAsync(network, row.Text(LrsField.RouteId), at, cancellation).ConfigureAwait(false);
            run.Add((
                held, held.Id == first.Id ? Math.Clamp(from is { } x ? held.Snapped(x, Tolerance) : held.Range.From, held.Range.From, held.Range.To) : held.Range.From,
                held.Id == last.Id ? Math.Clamp(to is { } y ? held.Snapped(y, Tolerance) : held.Range.To, held.Range.From, held.Range.To) : held.Range.To));
        }

        return [.. run.Where(r => r.Item3 - r.Item2 > r.Item1.Close)];
    }

    /// <summary>Ends a route, a stretch of one, or a run of routes of a line.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="asked">What was asked.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task RetireAsync(LrsNetwork network, RetireRoute asked, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(asked);
        Editable(network);

        foreach ((Held held, double a, double b) in await RunAsync(network, asked.RouteId, asked.ToRouteId, asked.Effective, asked.From, asked.To, cancellation).ConfigureAwait(false))
        {
            await LeaveAsync(held, a, b, asked.Recalibrates, RouteActivity.Retire, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Takes a stretch out of a route, or ends it when the stretch is all of it; what comes after moves up if it is to.</summary>
    private async Task<Taken> LeaveAsync(Held held, double a, double b, bool recalibrates, RouteActivity activity, CancellationToken cancellation)
    {
        if (held.Whole(a, b))
        {
            Taken all = new(
                [.. (await SequenceAsync(held, cancellation).ConfigureAwait(false)).Select(r => r.Text(LrsField.CenterlineId)).OfType<string>().Distinct()],
                held.Line, [.. (await PointsAsync(held, cancellation).ConfigureAwait(false)).Select(PlaceOf)]);
            await EndAsync(held, cancellation).ConfigureAwait(false);
            Log(held.Network, activity, held.Id, held.Id, held.From, null, held.Line, RouteLine.Empty, held.Row);
            return all;
        }

        Taken taken = await TakeAsync(held, a, b, cancellation).ConfigureAwait(false);

        if (recalibrates && b < held.Range.To - held.Close)
        {
            bool atStart = a <= held.Range.From + held.Close;
            double goesOn = atStart ? held.Range.From
                : OverGap(held.Network, a, held.Line.Between(held.Range.From, a).End.Flat(held.Line.Between(b, held.Range.To).Start));
            await RemeasureAsync(held, m => m >= b - held.Close, m => m + goesOn - b, cancellation).ConfigureAwait(false);
        }

        await FinishAsync(held, activity, cancellation, where: new Stretch(a, b)).ConfigureAwait(false);
        return taken;
    }

    /// <summary>Runs a stretch of a route over other lines.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="asked">What was asked.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task RealignAsync(LrsNetwork network, RealignRoute asked, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(asked);
        Editable(network);
        IReadOnlyList<(Held Route, double From, double To)> run =
            await RunAsync(network, asked.RouteId, asked.ToRouteId, asked.Effective, asked.SourceFrom, asked.SourceTo, cancellation).ConfigureAwait(false);
        (Held held, double a, double b) = run[0];
        (IReadOnlyList<string> lines, RouteLine line) = await ChosenAsync(asked.Centerlines, asked.Flipped, cancellation).ConfigureAwait(false);

        // The new lines go the way of the route: their start is nearer to where the stretch starts.
        if (asked.Flipped.Count == 0)
        {
            RouteLine old = held.Line.Between(a, b);
            double straight = line.Start.Flat(old.Start) + line.End.Flat(old.End);
            double turned = line.End.Flat(old.Start) + line.Start.Flat(old.End);
            line = turned < straight ? line.Turned() : line;
        }

        double from = asked.FromMeasure ?? a;
        IReadOnlyList<RouteVertex> marks = Marks(network, line, from, asked.ToMeasure);
        double to = marks[^1].M;
        List<Taken> left = [];

        foreach ((Held route, double start, double end) in run.Skip(1))
        {
            left.Add(await LeaveAsync(route, start, end, asked.Recalibrates, RouteActivity.Realign, cancellation).ConfigureAwait(false));
        }

        if (asked.NewRoute is not null)
        {
            if (!network.SupportsLines)
            {
                throw new LrsException($"{network.Name} has no lines, so the new lines stay in the route: leave newRealignRouteAttributes out.");
            }

            (string, string, double) place = await BesideAsync(held, after: a > held.Range.From + held.Close, cancellation).ConfigureAwait(false);
            bool goesOn = a > held.Range.From + held.Close && b < held.Range.To - held.Close;

            if (goesOn && asked.NewDownstream is { } downstream)
            {
                // What comes after the stretch is a route of its own, after the new one.
                double shift = asked.Recalibrates ? to - b : 0;
                Taken rest = await TakeAsync(held, b, held.Range.To, cancellation).ConfigureAwait(false);
                Held shorter = held with { Line = held.Line.Between(held.Range.From, b) };
                left.Insert(0, await TakeAsync(shorter, a, b, cancellation).ConfigureAwait(false));
                await FinishAsync(held, RouteActivity.Realign, cancellation, where: new Stretch(a, b)).ConfigureAwait(false);
                (string made, _) = await MakeAsync(network, asked.NewRoute, lines, marks, held.From, held.To, place, RouteActivity.Create, cancellation).ConfigureAwait(false);
                Held next = await HoldAsync(network, made, held.From, cancellation).ConfigureAwait(false);
                (string, string, double) afterwards = await BesideAsync(next, after: true, cancellation).ConfigureAwait(false);
                await MakeAsync(
                    network, downstream, rest.Centerlines,
                    [.. rest.Points.Append(rest.Line.Start with { M = b }).Append(rest.Line.End).Select(p => p with { M = p.M + shift })], held.From, held.To,
                    afterwards, RouteActivity.Create, cancellation).ConfigureAwait(false);
            }
            else
            {
                left.Insert(0, await LeaveAsync(held, a, b, asked.Recalibrates && !goesOn, RouteActivity.Realign, cancellation).ConfigureAwait(false));
                await MakeAsync(network, asked.NewRoute, lines, marks, held.From, held.To, place, RouteActivity.Create, cancellation).ConfigureAwait(false);
            }
        }
        else
        {
            bool before = a > held.Range.From + held.Close;
            bool after = b < held.Range.To - held.Close;

            if (before && line.Start.Flat(held.Line.Between(held.Range.From, a).End) <= Tolerance && Math.Abs(from - a) > held.Close)
            {
                throw new LrsException(
                    $"The new lines start where route '{held.Id}' measures {LrsSheet.Say(a)}, so they cannot start at {LrsSheet.Say(from)} and be the same route."
                    + (network.SupportsLines ? " Give newRealignRouteAttributes for a route of their own." : string.Empty));
            }

            left.Insert(0, held.Whole(a, b) ? await AllAsync().ConfigureAwait(false) : await TakeAsync(held, a, b, cancellation).ConfigureAwait(false));

            if (after)
            {
                double gap = line.End.Flat(held.Line.Between(b, held.Range.To).Start);
                double goesOn = gap <= Tolerance ? to : OverGap(network, to, gap);

                if (asked.Recalibrates)
                {
                    await RemeasureAsync(held, m => m >= b - held.Close, m => m + goesOn - b, cancellation).ConfigureAwait(false);
                }
                else if (to > b + held.Close || (gap <= Tolerance && Math.Abs(to - b) > held.Close))
                {
                    throw new LrsException(
                        $"The new lines end at {LrsSheet.Say(to)} where the route goes on from {LrsSheet.Say(b)}. Recalibrate what comes after, or end them at {LrsSheet.Say(b)}.");
                }
            }

            Use(network, held.Id, lines, held.From, held.To);

            foreach (RouteVertex mark in marks)
            {
                await MarkAsync(network, held.Id, mark, held.From, held.To, cancellation).ConfigureAwait(false);
            }

            await FinishAsync(held, RouteActivity.Realign, cancellation, run[^1].Route.Id, new Stretch(from, to)).ConfigureAwait(false);
        }

        if (asked.AbandonedLine is { Length: > 0 } abandoned)
        {
            if (!network.SupportsLines)
            {
                throw new LrsException($"{network.Name} has no lines, so there is none to put the old stretch on: leave abandonedLineName out.");
            }

            await KeepAsync(network, left, await LineNamedAsync(network, abandoned, cancellation).ConfigureAwait(false), asked.Abandoned ?? [], null, null, true, held.From, held.To,
                cancellation).ConfigureAwait(false);
        }

        async Task<Taken> AllAsync()
        {
            IReadOnlyList<SheetRow> uses = await SequenceAsync(held, cancellation).ConfigureAwait(false);
            IReadOnlyList<SheetRow> points = await PointsAsync(held, cancellation).ConfigureAwait(false);
            Taken all = new([.. uses.Select(r => r.Text(LrsField.CenterlineId)).OfType<string>().Distinct()], held.Line, [.. points.Select(PlaceOf)]);

            foreach (SheetRow row in uses.Concat(points))
            {
                sheet.Cut(row, held.From, held.To);
            }

            return all;
        }
    }

    /// <summary>Makes routes of what was taken out of others: one for each piece, or one for all together.</summary>
    private async Task<IReadOnlyList<string>> KeepAsync(
        LrsNetwork network, IReadOnlyList<Taken> pieces, (string Id, string Name, double Order)? line,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> attributes, double? from, double? to, bool points, DateTimeOffset? begins, DateTimeOffset? ends,
        CancellationToken cancellation)
    {
        if (attributes.Count != pieces.Count && attributes.Count != 1)
        {
            throw new LrsException($"Give the attributes of {(pieces.Count == 1 ? "one new route" : $"{pieces.Count} new routes, or of one that holds them all")}.");
        }

        List<string> made = [];
        IReadOnlyList<Taken>[] groups = attributes.Count == pieces.Count ? [.. pieces.Select(p => (IReadOnlyList<Taken>)[p])] : [pieces];

        for (int g = 0; g < groups.Length; g++)
        {
            RouteLine whole = groups[g].Select(p => p.Line).Aggregate((x, y) => x.With(y));
            (double? start, double? end) = groups.Length == 1 ? (from, to) : (null, null);
            List<RouteVertex> marks = [.. Marks(network, RouteLine.Joined([whole], Tolerance), start ?? 0, end)];

            if (points && groups[g].Count == 1)
            {
                marks.AddRange(Scaled(groups[g][0], marks[0].M, marks[^1].M));
            }

            (string, string, double)? on = line is { } l ? (l.Id, l.Name, l.Order + (g * 100)) : null;
            (string id, _) = await MakeAsync(
                network, attributes[g], [.. groups[g].SelectMany(p => p.Centerlines)], marks, begins, ends, on, RouteActivity.Create, cancellation).ConfigureAwait(false);
            made.Add(id);
        }

        return made;
    }

    /// <summary>The calibration points inside a stretch, with measures shared out over a new range.</summary>
    private static IEnumerable<RouteVertex> Scaled(Taken taken, double from, double to)
    {
        if (taken.Line.Range is not { Length: > 0 } range)
        {
            return [];
        }

        double near = range.Length * 1e-6;
        return taken.Points.Where(p => p.M > range.From + near && p.M < range.To - near)
            .Select(p => p with { M = from + ((p.M - range.From) * (to - from) / range.Length) });
    }

    /// <summary>Gives a stretch of a route to another route, or to new ones.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="asked">What was asked.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The routes it went to.</returns>
    public async Task<IReadOnlyList<string>> ReassignAsync(LrsNetwork network, ReassignRoute asked, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(asked);
        Editable(network);
        IReadOnlyList<(Held Route, double From, double To)> run =
            await RunAsync(network, asked.RouteId, asked.ToRouteId, asked.Effective, asked.SourceFrom, asked.SourceTo, cancellation).ConfigureAwait(false);
        Held first = run[0].Route;

        if (asked.TargetRouteId is null && asked.NewRoutes is not { Count: > 0 })
        {
            throw new LrsException("Name the route the stretch goes to in reassignRouteId, or describe new ones in newRouteAttributes.");
        }

        if (asked.TargetRouteId is { } same && run.Any(r => string.Equals(r.Route.Id, same, StringComparison.OrdinalIgnoreCase)))
        {
            throw new LrsException($"Route '{same}' cannot be given a part of itself.");
        }

        // The new routes' place on the line is found while the old route is still there.
        (string Id, string Name, double Order)? line = !network.SupportsLines || asked.TargetRouteId is not null ? null
            : asked.NewLine is { Length: > 0 } named ? await LineNamedAsync(network, named, cancellation).ConfigureAwait(false)
            : await BesideAsync(first, after: run[0].From > first.Range.From + first.Close || first.Whole(run[0].From, run[0].To), cancellation).ConfigureAwait(false);
        List<Taken> pieces = [];

        foreach ((Held held, double a, double b) in run)
        {
            pieces.Add(await LeaveAsync(held, a, b, asked.RecalibratesSource, RouteActivity.Reassign, cancellation).ConfigureAwait(false));
        }

        if (asked.TargetRouteId is not { } target)
        {
            return await KeepAsync(
                network, pieces, line, asked.NewRoutes!, asked.FromMeasure, asked.ToMeasure, asked.KeepsPoints, first.From, first.To, cancellation).ConfigureAwait(false);
        }

        Held other = await HoldAsync(network, target, asked.Effective, cancellation).ConfigureAwait(false);
        RouteLine whole = RouteLine.Joined([pieces.Select(p => p.Line).Aggregate((x, y) => x.With(y))], Tolerance);
        double toEnd = Math.Min(whole.Start.Flat(other.Line.End), whole.End.Flat(other.Line.End));
        double toStart = Math.Min(whole.Start.Flat(other.Line.Start), whole.End.Flat(other.Line.Start));
        bool inside = asked.FromMeasure is { } m && m > other.Range.From + other.Close && m < other.Range.To - other.Close;
        bool atEnd = !inside && (asked.FromMeasure is { } given ? given >= other.Range.To - other.Close : toEnd <= toStart);
        bool turned = atEnd ? whole.End.Flat(other.Line.End) < whole.Start.Flat(other.Line.End)
            : !inside && whole.Start.Flat(other.Line.Start) < whole.End.Flat(other.Line.Start);

        if (inside && other.Line.At(asked.FromMeasure!.Value) is { } where)
        {
            turned = whole.End.Flat(where) < whole.Start.Flat(where);
        }

        whole = turned ? whole.Turned() : whole;
        double from = asked.FromMeasure ?? (atEnd ? toEnd <= Tolerance ? other.Range.To : OverGap(network, other.Range.To, toEnd) : other.Range.From);
        List<RouteVertex> marks = [.. Marks(network, whole, from, asked.ToMeasure)];
        double to = marks[^1].M;

        if (atEnd && toEnd <= Tolerance && Math.Abs(from - other.Range.To) > other.Close)
        {
            throw new LrsException($"Route '{other.Id}' ends at {LrsSheet.Say(other.Range.To)} where the stretch is added, so it goes on from there.");
        }

        if (!atEnd && asked.RecalibratesTarget)
        {
            double next = (await PointsAsync(other, cancellation).ConfigureAwait(false)).Select(p => p.Number(LrsField.Measure)!.Value)
                .Where(p => inside ? p > from + other.Close : p >= from - other.Close).DefaultIfEmpty(to).Min();
            double goesOn = inside || toStart <= Tolerance ? to : OverGap(network, to, toStart);
            await RemeasureAsync(other, p => p >= next - other.Close, p => p + goesOn - next, cancellation).ConfigureAwait(false);
        }
        else if (!atEnd && !inside && to > other.Range.From + other.Close)
        {
            throw new LrsException($"The stretch would end at {LrsSheet.Say(to)} and route '{other.Id}' starts at {LrsSheet.Say(other.Range.From)}. Recalibrate the route, or end the stretch at {LrsSheet.Say(other.Range.From)}.");
        }

        if (asked.KeepsPoints && pieces.Count == 1)
        {
            marks.AddRange(turned ? Scaled(pieces[0], to, from) : Scaled(pieces[0], from, to));
        }

        Use(network, other.Id, pieces.SelectMany(p => p.Centerlines), other.From, other.To);

        foreach (RouteVertex mark in marks)
        {
            await MarkAsync(network, other.Id, mark, other.From, other.To, cancellation).ConfigureAwait(false);
        }

        await FinishAsync(other, RouteActivity.Reassign, cancellation, where: new Stretch(from, to)).ConfigureAwait(false);
        return [other.Id];
    }

    /// <summary>Turns a route round: what was its end is its start.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="id">The route.</param>
    /// <param name="effective">When it holds from.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task ReverseAsync(LrsNetwork network, string? id, DateTimeOffset? effective, CancellationToken cancellation)
    {
        Editable(network);
        Held held = await HoldAsync(network, id, effective, cancellation).ConfigureAwait(false);
        await RemeasureAsync(held, _ => true, m => held.Range.From + held.Range.To - m, cancellation).ConfigureAwait(false);
        await FinishAsync(held, RouteActivity.Reverse, cancellation).ConfigureAwait(false);
    }

    /// <summary>Calls routes, or a line, something else at every time.</summary>
    /// <param name="network">Their network.</param>
    /// <param name="was">What they are called.</param>
    /// <param name="now">What they will be called.</param>
    /// <param name="isLine">Whether it is the name of a line.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task RenameAsync(LrsNetwork network, string? was, string? now, bool isLine, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);

        if (string.IsNullOrWhiteSpace(was) || string.IsNullOrWhiteSpace(now))
        {
            throw new LrsException("Renaming needs existingRouteOrLineName and newRouteOrLineName.");
        }

        if (isLine && !network.SupportsLines)
        {
            throw new LrsException($"{network.Name} has no lines.");
        }

        string field = isLine ? LrsField.LineName : LrsField.RouteName;
        IReadOnlyList<SheetRow> rows = await sheet.ReadAsync(new LrsAsk(network.LayerId, field, [was]), cancellation).ConfigureAwait(false);

        if (rows.Count == 0)
        {
            throw new LrsException($"There is no {(isLine ? "line" : "route")} called '{was}' in {network.Name}.");
        }

        if (!string.Equals(was, now, StringComparison.OrdinalIgnoreCase)
            && (await sheet.ReadAsync(new LrsAsk(network.LayerId, field, [now]), cancellation).ConfigureAwait(false))
                .Any(o => isLine || rows.Any(r => LrsSheet.Overlaps(o, LrsSheet.From(r), LrsSheet.To(r)))))
        {
            throw new LrsException($"There is a {(isLine ? "line" : "route")} called '{now}' in {network.Name} already.");
        }

        foreach (SheetRow row in rows)
        {
            row[field] = now;

            if (row.Text(LrsField.LineId) is { } line)
            {
                _lines.Add((network.Id, line));
            }
        }

        if (isLine)
        {
            return;
        }

        string[] ids = [.. rows.Select(r => r.Text(LrsField.RouteId)).OfType<string>().Distinct()];

        foreach (LrsEvent events in Definition.Events.Where(e => e.NetworkId == network.Id && e.StoresRouteName))
        {
            foreach (SheetRow row in await sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.RouteId, ids), cancellation).ConfigureAwait(false))
            {
                row[LrsField.RouteName] = now;
            }

            if (events.Spans)
            {
                foreach (SheetRow row in await sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.ToRouteId, ids), cancellation).ConfigureAwait(false))
                {
                    row[LrsField.ToRouteName] = now;
                }
            }
        }
    }

    /// <summary>Takes routes away at every time, and what the caller names with them.</summary>
    /// <param name="network">Their network.</param>
    /// <param name="ids">Them; null for those with no id.</param>
    /// <param name="nameless">Those with no id, read by the caller.</param>
    /// <param name="centerlines">Whether the lines no other route has go too.</param>
    /// <param name="events">Whether their events go too.</param>
    /// <param name="points">Whether their calibration points go too.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many records went.</returns>
    public async Task<int> DeleteAsync(
        LrsNetwork network, IReadOnlyCollection<string> ids, IReadOnlyList<SheetRow> nameless, bool centerlines, bool events, bool points,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(nameless);
        Editable(network);
        IReadOnlyList<SheetRow> routes = await sheet.RoutesAsync(network, ids, cancellation).ConfigureAwait(false);

        if (ids.FirstOrDefault(i => !routes.Any(r => string.Equals(r.Text(LrsField.RouteId), i, StringComparison.OrdinalIgnoreCase))) is { } unknown)
        {
            throw new LrsException($"There is no route '{unknown}' in {network.Name}.");
        }

        IReadOnlyList<SheetRow> sequence = await sheet.SequenceAsync(network, ids, cancellation).ConfigureAwait(false);
        string[] lines = [.. sequence.Select(r => r.Text(LrsField.CenterlineId)).OfType<string>().Distinct()];

        foreach (SheetRow row in routes.Concat(nameless).Concat(sequence).ToArray())
        {
            if (row.Text(LrsField.LineId) is { } line && row.LayerId == network.LayerId)
            {
                _lines.Add((network.Id, line));
            }

            LrsSheet.Remove(row);
        }

        if (centerlines)
        {
            HashSet<string> used = [.. (await sheet.UsesAsync(lines, cancellation).ConfigureAwait(false)).Select(r => r.Text(LrsField.CenterlineId)).OfType<string>()];

            foreach (SheetRow row in await sheet.CenterlinesAsync([.. lines.Where(l => !used.Contains(l))], cancellation).ConfigureAwait(false))
            {
                LrsSheet.Remove(row);
            }
        }

        if (points)
        {
            foreach (SheetRow row in await sheet.CalibrationsAsync(network, ids, cancellation).ConfigureAwait(false))
            {
                LrsSheet.Remove(row);
            }
        }

        if (events)
        {
            foreach (LrsEvent layer in Definition.Events.Where(e => e.NetworkId == network.Id))
            {
                foreach (SheetRow row in await sheet.ReadAsync(new LrsAsk(layer.LayerId, LrsField.RouteId, ids), cancellation).ConfigureAwait(false))
                {
                    LrsSheet.Remove(row);
                }
            }
        }

        return routes.Count + nameless.Count;
    }

    // ---- calibration points ------------------------------------------------------------------------------------------

    /// <summary>Gives a route's measure at a place.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="id">The route.</param>
    /// <param name="at">Where, with the measure.</param>
    /// <param name="from">When it holds from.</param>
    /// <param name="to">When it holds to.</param>
    /// <param name="recalibrates">Whether what comes after moves as far.</param>
    /// <param name="replaces">Whether a point in the same place ends.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task CalibrateAsync(
        LrsNetwork network, string? id, RouteVertex at, DateTimeOffset? from, DateTimeOffset? to, bool recalibrates, bool replaces,
        CancellationToken cancellation)
    {
        Editable(network);
        Held held = await HoldAsync(network, id, from, cancellation, measured: false).ConfigureAwait(false);

        if (held.Line.Nearest(at.X, at.Y, Math.Max(Tolerance * 10, held.Line.Length * 1e-6)) is not { } place)
        {
            throw new LrsException($"The calibration point is not on route '{held.Id}'.");
        }

        RouteVertex on = held.Line.At(place);
        double was = on.M;

        foreach (SheetRow point in await PointsAsync(held, cancellation).ConfigureAwait(false))
        {
            if (PlaceOf(point).Flat(on) <= Tolerance && (replaces || Math.Abs(PlaceOf(point).M - was) <= held.Close))
            {
                sheet.Cut(point, held.From, held.To);
            }
        }

        if (recalibrates && !double.IsNaN(was))
        {
            await RemeasureAsync(held, m => m > was + held.Close, m => m + at.M - was, cancellation).ConfigureAwait(false);
        }

        await MarkAsync(network, held.Id, on with { M = at.M }, held.From, LrsSheet.Earlier(held.To, to), cancellation).ConfigureAwait(false);
        await FinishAsync(held, RouteActivity.Calibrate, cancellation).ConfigureAwait(false);
        await ThenAsync(held, cancellation).ConfigureAwait(false);
    }

    /// <summary>Changes a calibration point, or takes it away.</summary>
    /// <param name="objectId">The point.</param>
    /// <param name="measure">Its measure; null to keep it.</param>
    /// <param name="from">When it begins; null to keep it.</param>
    /// <param name="to">When it ends, inside; null to keep it.</param>
    /// <param name="recalibrates">Whether what comes after moves as far.</param>
    /// <param name="gone">Whether it goes.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>When every read is done.</returns>
    public async Task RecalibrateAsync(
        long objectId, double? measure, DateTimeOffset? from, Given<DateTimeOffset?> to, bool recalibrates, bool gone, CancellationToken cancellation)
    {
        SheetRow point = (await sheet.ReadAsync(new LrsAsk(Definition.CalibrationLayerId, ObjectIds: [objectId]), cancellation).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new LrsException($"There is no calibration point {objectId}.");
        LrsNetwork network = Definition.Network((int)(point.Number(LrsField.NetworkId) ?? 0))
            ?? throw new LrsException($"Calibration point {objectId} is in no network.");
        Editable(network);
        string id = point.Text(LrsField.RouteId) ?? throw new LrsException($"Calibration point {objectId} is on no route.");
        double was = point.Number(LrsField.Measure) ?? double.NaN;
        DateTimeOffset? begins = LrsSheet.From(point);
        List<Held> records = [];

        foreach (SheetRow route in (await sheet.RoutesAsync(network, [id], cancellation).ConfigureAwait(false))
                     .Where(r => LrsSheet.Overlaps(r, begins, LrsSheet.To(point)) || (from is not null && LrsSheet.Overlaps(r, from, LrsSheet.To(point)))))
        {
            records.Add(new Held(network, id, route, RouteLine.Of(route.Shape), LrsSheet.From(route), LrsSheet.To(route)));
        }

        if (gone)
        {
            LrsSheet.Remove(point);
        }
        else
        {
            if (from is not null)
            {
                point[LrsField.FromDate] = from;
            }

            if (to.Is)
            {
                point[LrsField.ToDate] = to.Value;
            }

            if (measure is { } now)
            {
                foreach (Held held in records.Where(_ => recalibrates))
                {
                    await RemeasureAsync(held, m => m > was + held.Close, m => m + now - was, cancellation).ConfigureAwait(false);
                }

                point[LrsField.Measure] = now;
            }
        }

        foreach (Held held in records)
        {
            await FinishAsync(held, RouteActivity.Calibrate, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Builds the later records of a route again, whose points may begin before them.</summary>
    private async Task ThenAsync(Held held, CancellationToken cancellation)
    {
        foreach (SheetRow later in (await sheet.RoutesAsync(held.Network, [held.Id], cancellation).ConfigureAwait(false))
                     .Where(r => !r.IsNew && held.To is { } end && LrsSheet.From(r) >= end))
        {
            (RouteLine line, _, _) = await BuildAsync(held.Network, held.Id, LrsSheet.From(later), cancellation).ConfigureAwait(false);

            if (!line.IsEmpty && Differs(RouteLine.Of(later.Shape), line))
            {
                later.Shape = line.ToShape();
            }
        }
    }

    private bool Differs(RouteLine a, RouteLine b) => a.Parts.Count != b.Parts.Count
        || a.Parts.Zip(b.Parts).Any(p => p.First.Count != p.Second.Count
            || p.First.Zip(p.Second).Any(v => v.First.Flat(v.Second) > Tolerance || !(Math.Abs(v.First.M - v.Second.M) <= 1e-9 || (double.IsNaN(v.First.M) && double.IsNaN(v.Second.M)))));

    // ---- centerlines -------------------------------------------------------------------------------------------------

    /// <summary>Cuts a line in two at a place.</summary>
    /// <param name="objectId">The line.</param>
    /// <param name="x">Across.</param>
    /// <param name="y">Up.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The new line.</returns>
    public async Task<SheetRow> SplitCenterlineAsync(long objectId, double x, double y, CancellationToken cancellation)
    {
        SheetRow row = await CenterlineAsync(objectId, cancellation).ConfigureAwait(false);
        RouteLine line = RouteLine.Of(row.Shape);

        if (line.Nearest(x, y, Math.Max(Tolerance * 10, line.Length * 1e-3)) is not { } place)
        {
            throw new LrsException($"The place is not on centerline {objectId}.");
        }

        return place.Along <= Tolerance || place.Along >= line.Length - Tolerance
            ? throw new LrsException("A centerline is not split at its end.")
            : await SplitAsync(row, place.Along, cancellation).ConfigureAwait(false);
    }

    private async Task<SheetRow> CenterlineAsync(long objectId, CancellationToken cancellation) =>
        (await sheet.ReadAsync(new LrsAsk(Definition.CenterlineLayerId, ObjectIds: [objectId]), cancellation).ConfigureAwait(false)).SingleOrDefault()
        ?? throw new LrsException($"There is no centerline {objectId}.");

    /// <summary>Makes each part of lines a line of its own.</summary>
    /// <param name="objectIds">The lines.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The new lines.</returns>
    public async Task<IReadOnlyList<SheetRow>> SinglePartsAsync(IReadOnlyList<long> objectIds, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        List<SheetRow> made = [];

        foreach (long objectId in objectIds.Distinct())
        {
            SheetRow row = await CenterlineAsync(objectId, cancellation).ConfigureAwait(false);
            RouteLine line = RouteLine.Of(row.Shape);

            foreach (IReadOnlyList<RouteVertex> part in line.Parts.Skip(1))
            {
                string id = LrsSheet.NewId();
                made.Add(sheet.Add(row.LayerId, new RouteLine([part]).ToShape(), new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase)
                {
                    [LrsField.CenterlineId] = Guid.Parse(id),
                }));
                await AlsoAsync(IdOf(row), id, cancellation).ConfigureAwait(false);
            }

            if (line.Parts.Count > 1)
            {
                row.Shape = new RouteLine([line.Parts[0]]).ToShape();
            }
        }

        return made;
    }

    /// <summary>Makes one line of several that go on from each other and belong to the same routes.</summary>
    /// <param name="objectIds">Them.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The new line.</returns>
    public async Task<SheetRow> MergeCenterlinesAsync(IReadOnlyList<long> objectIds, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(objectIds);

        if (objectIds.Distinct().Count() < 2)
        {
            throw new LrsException("Choose two or more centerlines to merge.");
        }

        List<SheetRow> rows = [];

        foreach (long objectId in objectIds.Distinct())
        {
            rows.Add(await CenterlineAsync(objectId, cancellation).ConfigureAwait(false));
        }

        RouteLine whole = RouteLine.Joined(rows.Select(r => RouteLine.Of(r.Shape)), Tolerance);

        if (whole.Parts.Count != 1)
        {
            throw new LrsException("The centerlines do not go on from each other, so they do not make one line.");
        }

        IReadOnlyList<SheetRow> uses = await sheet.UsesAsync([.. rows.Select(IdOf)], cancellation).ConfigureAwait(false);
        string[] same = [.. rows.Select(r => string.Join(";", uses.Where(u => u.Text(LrsField.CenterlineId) == IdOf(r))
            .Select(u => $"{u.Text(LrsField.NetworkId)}|{u.Text(LrsField.RouteId)}|{LrsSheet.From(u):O}|{LrsSheet.To(u):O}").Distinct().Order(StringComparer.Ordinal)))];

        if (same.Distinct().Count() > 1)
        {
            throw new LrsException("The centerlines do not belong to the same routes at the same times, so they are not merged.");
        }

        Guid id = Guid.NewGuid();
        string kept = IdOf(rows[0]);
        SheetRow made = sheet.Add(rows[0].LayerId, whole.ToShape(), new Dictionary<string, object?>(rows[0].Values, StringComparer.OrdinalIgnoreCase)
        {
            [LrsField.CenterlineId] = id,
        });

        foreach (SheetRow use in uses)
        {
            if (use.Text(LrsField.CenterlineId) == kept)
            {
                use[LrsField.CenterlineId] = id;
            }
            else
            {
                LrsSheet.Remove(use);
            }
        }

        rows.ForEach(LrsSheet.Remove);
        return made;
    }
}

/// <summary>A value that may have been left out, which is not the same as empty.</summary>
/// <typeparam name="T">What it is.</typeparam>
/// <param name="Value">It.</param>
/// <param name="Is">Whether it was given.</param>
public readonly record struct Given<T>(T Value, bool Is = true);
