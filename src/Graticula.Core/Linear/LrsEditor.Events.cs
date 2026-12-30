using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>The part of an event that lies on one route. A point begins and ends at one measure.</summary>
/// <param name="RouteId">The route.</param>
/// <param name="From">The smaller measure.</param>
/// <param name="To">The greater one.</param>
public sealed record EventPiece(string RouteId, double From, double To);

/// <summary>Where an event lies: from a measure of a route to a measure of the same route or of another on its line.</summary>
/// <param name="RouteId">The route it starts on.</param>
/// <param name="From">Where.</param>
/// <param name="ToRouteId">The route it ends on.</param>
/// <param name="To">Where.</param>
public sealed record EventSpan(string RouteId, double From, string ToRouteId, double To);

/// <summary>What adding events does to those that are there.</summary>
/// <param name="Merges">Whether an event that goes on from one with the same values makes it longer.</param>
/// <param name="RetiresOverlaps">Whether what lies under it ends.</param>
/// <param name="RetiresSameId">Whether those with its id end.</param>
/// <param name="ReplacesSameId">Whether those with its id go at every time.</param>
public sealed record EventAdding(bool Merges = false, bool RetiresOverlaps = false, bool RetiresSameId = false, bool ReplacesSameId = false);

/// <summary>Which events are meant.</summary>
/// <param name="EventId">Their id.</param>
/// <param name="FromDate">When they begin.</param>
/// <param name="Where">A condition already read and allowed.</param>
public sealed record EventPick(string? EventId, DateTimeOffset? FromDate, string? Where);

public sealed partial class LrsEditor
{
    /// <summary>The words of an event that lies where it says.</summary>
    public const string Found = "No Error";

    /// <summary>The words of an event whose route is not there.</summary>
    public const string NoRoute = "Route Not Found";

    /// <summary>The words of an event whose measures are not on its route.</summary>
    public const string NoMatch = "No Match";

    /// <summary>The words of an event of which a part is on its route.</summary>
    public const string PartialMatch = "Partial Match";

    // What two events may differ in and still be one: where they lie, and what the server writes.
    private static readonly HashSet<string> Placed = new(StringComparer.OrdinalIgnoreCase)
    {
        "objectid", "globalid", "creator", "createdate", "created_date", "editor", "editdate", "edited_date", "created_user", "last_edited_user",
        "last_edited_date", LrsField.RouteId, LrsField.RouteName, LrsField.ToRouteId, LrsField.ToRouteName, LrsField.Measure, LrsField.FromMeasure,
        LrsField.ToMeasure, LrsField.LocError, LrsField.FromReferentMethod, LrsField.FromReferentLocation, LrsField.FromReferentOffset,
        LrsField.ToReferentMethod, LrsField.ToReferentLocation, LrsField.ToReferentOffset, LrsField.DerivedRouteId, LrsField.DerivedRouteName,
        LrsField.DerivedFromMeasure, LrsField.DerivedToMeasure,
    };

    // ---- where an event lies -----------------------------------------------------------------------------------------

    /// <summary>The route record an event of a time is read on: the one there when it begins, or the first after.</summary>
    /// <param name="network">The network.</param>
    /// <param name="id">The route.</param>
    /// <param name="from">When the event begins.</param>
    /// <param name="to">When it ends.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>It, or null.</returns>
    public async Task<SheetRow?> RecordAsync(LrsNetwork network, string id, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellation)
    {
        IReadOnlyList<SheetRow> rows = await sheet.RoutesAsync(network, [id], cancellation).ConfigureAwait(false);
        return (from is null ? null : rows.LastOrDefault(r => LrsSheet.Active(r, from))) ?? rows.FirstOrDefault(r => LrsSheet.Overlaps(r, from, to));
    }

    /// <summary>
    /// The routes of a line, in their order, at the first moment of a time when the routes an event names are there together: a
    /// line is made up of others at another moment, and those of two moments do not lie one after another.
    /// </summary>
    private async Task<IReadOnlyList<(string Id, RouteLine Line)>> LineRoutesAsync(LrsNetwork network, string lineId, DateTimeOffset? from, DateTimeOffset? to,
        (string Id, RouteLine Line)? instead, IReadOnlyCollection<string> named, CancellationToken cancellation)
    {
        IReadOnlyList<SheetRow> all = await sheet.LineAsync(network, lineId, cancellation).ConfigureAwait(false);
        DateTimeOffset[] moments = [from ?? DateTimeOffset.MinValue, .. all.Select(LrsSheet.From).OfType<DateTimeOffset>()
            .Where(m => (from is null || m > from) && (to is null || m < to)).Distinct().Order()];
        bool There(string id, DateTimeOffset at) => (instead is { } was && Same(was.Id, id)) || all.Any(r => Same(r.Text(LrsField.RouteId) ?? string.Empty, id) && LrsSheet.Active(r, at));
        DateTimeOffset when = moments.Where(m => named.All(n => There(n, m))).Concat(moments.Where(m => all.Any(r => LrsSheet.Active(r, m)))).Append(moments[0]).First();
        List<(string, RouteLine)> routes = [];

        foreach (IGrouping<string, SheetRow> route in all.GroupBy(r => r.Text(LrsField.RouteId) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            if (instead is { } was && Same(was.Id, route.Key))
            {
                routes.Add(was);
            }
            else if (route.LastOrDefault(r => LrsSheet.Active(r, when)) is { } row)
            {
                routes.Add((route.Key, RouteLine.Of(row.Shape)));
            }
        }

        return routes;
    }

    private async Task<string?> LineOfAsync(LrsNetwork network, string routeId, CancellationToken cancellation) =>
        (await sheet.RoutesAsync(network, [routeId], cancellation).ConfigureAwait(false)).Select(r => r.Text(LrsField.LineId)).FirstOrDefault(l => l is not null);

    /// <summary>The parts of an event, route by route.</summary>
    /// <param name="network">The events' network.</param>
    /// <param name="events">The layer.</param>
    /// <param name="span">Where the event says it lies.</param>
    /// <param name="from">When the event begins.</param>
    /// <param name="to">When it ends.</param>
    /// <param name="instead">A route read as it was and not as it is.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>Them, or null when its two routes are not on one line.</returns>
    private async Task<IReadOnlyList<EventPiece>?> PiecesAsync(
        LrsNetwork network, LrsEvent events, EventSpan span, DateTimeOffset? from, DateTimeOffset? to, (string Id, RouteLine Line)? instead,
        CancellationToken cancellation)
    {
        if (!events.Spans || Same(span.RouteId, span.ToRouteId))
        {
            return [new EventPiece(span.RouteId, Math.Min(span.From, span.To), Math.Max(span.From, span.To))];
        }

        if (await LineOfAsync(network, span.RouteId, cancellation).ConfigureAwait(false) is not { } line)
        {
            return null;
        }

        IReadOnlyList<(string Id, RouteLine Line)> routes = await LineRoutesAsync(network, line, from, to, instead, [span.RouteId, span.ToRouteId], cancellation).ConfigureAwait(false);
        int first = Index(span.RouteId);
        int last = Index(span.ToRouteId);

        if (first < 0 || last < 0)
        {
            return null;
        }

        if (first > last)
        {
            (first, last, span) = (last, first, new EventSpan(span.ToRouteId, span.To, span.RouteId, span.From));
        }

        List<EventPiece> pieces = [];

        for (int i = first; i <= last; i++)
        {
            Stretch range = routes[i].Line.Range ?? default;
            pieces.Add(new EventPiece(routes[i].Id, i == first ? span.From : range.From, i == last ? span.To : range.To));
        }

        return pieces;

        int Index(string id)
        {
            for (int i = 0; i < routes.Count; i++)
            {
                if (Same(routes[i].Id, id))
                {
                    return i;
                }
            }

            return -1;
        }
    }

    /// <summary>Pieces put together into events: on a layer whose events span routes, those that go on from route to route are one.</summary>
    private async Task<IReadOnlyList<EventSpan>> SpansAsync(
        LrsNetwork network, LrsEvent events, IReadOnlyList<EventPiece> pieces, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellation)
    {
        if (!events.Spans || pieces.Count < 2)
        {
            return [.. pieces.Select(p => new EventSpan(p.RouteId, p.From, p.RouteId, p.To))];
        }

        List<EventSpan> spans = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (EventPiece piece in pieces)
        {
            if (seen.Contains(piece.RouteId))
            {
                continue;
            }

            string? line = await LineOfAsync(network, piece.RouteId, cancellation).ConfigureAwait(false);
            IReadOnlyList<(string Id, RouteLine Line)> routes = line is null ? [(piece.RouteId, RouteLine.Empty)]
                : await LineRoutesAsync(network, line, from, to, null, [piece.RouteId], cancellation).ConfigureAwait(false);
            bool goesOn = false;

            if (!routes.Any(r => Same(r.Id, piece.RouteId)))
            {
                routes = [(piece.RouteId, RouteLine.Empty)];
            }

            foreach ((string id, RouteLine route) in routes)
            {
                Stretch range = route.Range ?? new Stretch(double.NaN, double.NaN);
                double close = Near(range);
                EventPiece[] on = [.. pieces.Where(p => Same(p.RouteId, id)).OrderBy(p => p.From)];
                seen.Add(id);

                foreach (EventPiece p in on)
                {
                    if (goesOn && p.From <= range.From + close)
                    {
                        spans[^1] = spans[^1] with { ToRouteId = id, To = p.To };
                    }
                    else
                    {
                        spans.Add(new EventSpan(id, p.From, id, p.To));
                    }

                    goesOn = p.To >= range.To - close;
                }

                goesOn &= on.Length > 0;
            }
        }

        return spans;
    }

    private static double Near(Stretch range) => double.IsNaN(range.From) ? 1e-6 : Math.Max(1e-6, range.Length * 1e-9);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where an event says it lies.</summary>
    /// <param name="events">Its layer.</param>
    /// <param name="row">The event.</param>
    /// <returns>It, or null when its route or a measure is empty.</returns>
    public static EventSpan? SpanOf(LrsEvent events, SheetRow row)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(row);

        if (row.Text(LrsField.RouteId) is not { } route || row.Number(events.From) is not { } from)
        {
            return null;
        }

        if (!events.IsLine)
        {
            return new EventSpan(route, from, route, from);
        }

        return row.Number(LrsField.ToMeasure) is not { } to ? null
            : new EventSpan(route, from, events.Spans ? row.Text(LrsField.ToRouteId) ?? route : route, to);
    }

    /// <summary>The shape between two measures, with how well it was found.</summary>
    /// <param name="network">The network.</param>
    /// <param name="events">The layer the event is of.</param>
    /// <param name="span">Where.</param>
    /// <param name="from">When it begins.</param>
    /// <param name="to">When it ends.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>It, and the words of the outcome.</returns>
    public async Task<(Geometry? Shape, string Outcome)> ShapeAsync(
        LrsNetwork network, LrsEvent events, EventSpan? span, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(events);

        if (span is null)
        {
            return (null, NoMatch);
        }

        if (await PiecesAsync(network, events, span, from, to, null, cancellation).ConfigureAwait(false) is not { } pieces)
        {
            return (null, NoRoute);
        }

        RouteLine all = RouteLine.Empty;
        bool partial = false;

        foreach (EventPiece piece in pieces)
        {
            if (await RecordAsync(network, piece.RouteId, from, to, cancellation).ConfigureAwait(false) is not { } record)
            {
                return (null, NoRoute);
            }

            RouteLine line = RouteLine.Of(record.Shape);

            if (!events.IsLine)
            {
                return line.At(piece.From) is { } at ? (Point.Create(at.X, at.Y, at.Z, at.M), Found) : (null, NoMatch);
            }

            partial |= !line.Reaches(piece.From, piece.To);
            all = all.With(line.Between(piece.From, piece.To));
        }

        return all.IsEmpty ? (null, NoMatch) : (all.ToShape(), partial ? PartialMatch : Found);
    }

    /// <summary>Draws an event where it says it lies, and writes how well that went.</summary>
    private async Task<string> PlaceAsync(LrsNetwork network, LrsEvent events, SheetRow row, CancellationToken cancellation)
    {
        EventSpan? span = SpanOf(events, row);
        (Geometry? shape, string outcome) = row.Text(LrsField.RouteId) is null ? (null, NoRoute)
            : await ShapeAsync(network, events, span, LrsSheet.From(row), LrsSheet.To(row), cancellation).ConfigureAwait(false);

        if (Moved(row.Shape, shape))
        {
            row.Shape = shape;
        }

        row[LrsField.LocError] = outcome;

        if (events.StoresRouteName && span is not null)
        {
            row[LrsField.RouteName] = await NameAsync(span.RouteId).ConfigureAwait(false) ?? row[LrsField.RouteName];

            if (events.Spans)
            {
                row[LrsField.ToRouteName] = await NameAsync(span.ToRouteId).ConfigureAwait(false) ?? row[LrsField.ToRouteName];
            }
        }

        return outcome;

        async Task<string?> NameAsync(string id) =>
            (await RecordAsync(network, id, LrsSheet.From(row), LrsSheet.To(row), cancellation).ConfigureAwait(false))?.Text(LrsField.RouteName);
    }

    private bool Moved(Geometry? was, Geometry? now) => (was, now) switch
    {
        (null, null) => false,
        (Point a, Point b) => a.IsEmpty != b.IsEmpty || Math.Abs(a.X - b.X) > 1e-9 || Math.Abs(a.Y - b.Y) > 1e-9 || Math.Abs((a.Z ?? 0) - (b.Z ?? 0)) > 1e-9
            || Math.Abs((a.M ?? 0) - (b.M ?? 0)) > 1e-9,
        (LineString or MultiLineString, MultiLineString) => Differs(RouteLine.Of(was), RouteLine.Of(now)),
        _ => true,
    };

    private static void Write(LrsEvent events, SheetRow row, EventSpan span)
    {
        row[LrsField.RouteId] = span.RouteId;
        row[events.From] = span.From;

        if (events.IsLine)
        {
            row[LrsField.ToMeasure] = span.To;
        }

        if (events.Spans)
        {
            row[LrsField.ToRouteId] = span.ToRouteId;
        }
    }

    /// <summary>
    /// Puts an event elsewhere for a time. It ends when there is nowhere; of several places the first keeps its id and the others
    /// are events of their own.
    /// </summary>
    private async Task<IReadOnlyList<SheetRow>> PutAsync(
        LrsNetwork network, LrsEvent events, SheetRow row, IReadOnlyList<EventSpan> spans, DateTimeOffset? from, DateTimeOffset? to, bool keepsOffset,
        CancellationToken cancellation)
    {
        if (spans.Count == 0)
        {
            sheet.Cut(row, from, to);
            return [];
        }

        List<SheetRow> made = [sheet.Carve(row, from, to)];

        foreach (EventSpan _ in spans.Skip(1))
        {
            SheetRow copy = sheet.Copy(made[0], LrsSheet.From(made[0]), LrsSheet.To(made[0]));
            copy[LrsField.EventId] = LrsSheet.NewId();
            made.Add(copy);
        }

        for (int i = 0; i < spans.Count; i++)
        {
            Write(events, made[i], spans[i]);
            await PlaceAsync(network, events, made[i], cancellation).ConfigureAwait(false);

            if (!keepsOffset)
            {
                await OffsetAsync(network, events, made[i], cancellation).ConfigureAwait(false);
            }
        }

        return made;
    }

    // ---- referents ---------------------------------------------------------------------------------------------------

    /// <summary>The place a referent names: an event of a point layer by its id, or an intersection by its id.</summary>
    /// <param name="method">The layer the referent is of.</param>
    /// <param name="location">Its id.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>It, or null.</returns>
    public async Task<Point?> ReferentAsync(double? method, string? location, CancellationToken cancellation)
    {
        if (method is not { } layer || string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        string? field = Definition.EventsOf((int)layer) is { IsLine: false } ? LrsField.EventId
            : Definition.Intersections.Any(i => i.LayerId == (int)layer) ? LrsField.IntersectionId : null;
        return field is null ? null
            : (await sheet.ReadAsync(new LrsAsk((int)layer, field, [location]), cancellation).ConfigureAwait(false))
                .Select(r => r.Shape).OfType<Point>().FirstOrDefault(p => !p.IsEmpty);
    }

    /// <summary>The measure of an offset from a referent on a route; null when the referent is not there or not on it.</summary>
    private async Task<double?> FromReferentAsync(
        LrsNetwork network, LrsEvent events, SheetRow row, RouteLine line, bool end, CancellationToken cancellation)
    {
        (string method, string location, string offset) = end
            ? (LrsField.ToReferentMethod, LrsField.ToReferentLocation, LrsField.ToReferentOffset)
            : (LrsField.FromReferentMethod, LrsField.FromReferentLocation, LrsField.FromReferentOffset);
        return row.Number(offset) is { } far && events.ReferentUnit is { } unit
            && await ReferentAsync(row.Number(method), row.Text(location), cancellation).ConfigureAwait(false) is { } place
            && line.Nearest(place.X, place.Y, Reach(line)) is { } on && line.At(on).M is double at && !double.IsNaN(at)
            ? at + (far * unit.Metres() / network.Unit.Metres()) : null;
    }

    private double Reach(RouteLine line) => Math.Max(Tolerance * 10, line.Length * 1e-6);

    /// <summary>Writes how far an event is from its referents now.</summary>
    private async Task OffsetAsync(LrsNetwork network, LrsEvent events, SheetRow row, CancellationToken cancellation)
    {
        if (events.ReferentUnit is not { } unit || SpanOf(events, row) is not { } span)
        {
            return;
        }

        foreach ((string id, double measure, string method, string location, string offset) in new[]
                 {
                     (span.RouteId, span.From, LrsField.FromReferentMethod, LrsField.FromReferentLocation, LrsField.FromReferentOffset),
                     (span.ToRouteId, span.To, LrsField.ToReferentMethod, LrsField.ToReferentLocation, LrsField.ToReferentOffset),
                 }.Take(events.IsLine ? 2 : 1))
        {
            if (await ReferentAsync(row.Number(method), row.Text(location), cancellation).ConfigureAwait(false) is { } place
                && await RecordAsync(network, id, LrsSheet.From(row), LrsSheet.To(row), cancellation).ConfigureAwait(false) is { } record
                && RouteLine.Of(record.Shape) is { } line && line.Nearest(place.X, place.Y, Reach(line)) is { } on)
            {
                row[offset] = Math.Round((measure - line.At(on).M) * network.Unit.Metres() / unit.Metres(), 9);
            }
        }
    }

    // ---- editing events ----------------------------------------------------------------------------------------------

    private LrsNetwork Of(LrsEvent events) =>
        Definition.Network(events.NetworkId) ?? throw new LrsException($"{events.Name} belongs to a network that is not there.");

    /// <summary>Adds an event.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="attributes">Its values.</param>
    /// <param name="how">What it does to those that are there.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <param name="mustLie">Whether it is refused when it does not lie on its route.</param>
    /// <returns>It, or the one it made longer.</returns>
    public async Task<SheetRow> AddEventAsync(
        LrsEvent events, IReadOnlyDictionary<string, object?> attributes, EventAdding how, CancellationToken cancellation, bool mustLie = true)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(how);
        LrsNetwork network = Of(events);
        SheetRow given = new(events.LayerId, 0, Guid.Empty, null, attributes);
        Dictionary<string, object?> values = new(attributes, StringComparer.OrdinalIgnoreCase)
        {
            [LrsField.FromDate] = LrsSheet.From(given),
            [LrsField.ToDate] = LrsSheet.To(given),
        };
        bool named = given.Text(LrsField.EventId) is not null;

        if (!named)
        {
            values[LrsField.EventId] = LrsSheet.NewId();
        }

        SheetRow row = sheet.Add(events.LayerId, null, values);
        await SettleAsync(network, events, row, mustLie, cancellation).ConfigureAwait(false);
        (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(row), LrsSheet.To(row));

        if (named && (how.RetiresSameId || how.ReplacesSameId))
        {
            foreach (SheetRow old in (await sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.EventId, [row.Text(LrsField.EventId)!]), cancellation).ConfigureAwait(false))
                         .Where(r => r != row))
            {
                if (how.ReplacesSameId)
                {
                    LrsSheet.Remove(old);
                }
                else
                {
                    sheet.Cut(old, from, to);
                }
            }
        }

        if (!events.IsLine || (!how.Merges && !how.RetiresOverlaps) || SpanOf(events, row) is not { } span
            || await PiecesAsync(network, events, span, from, to, null, cancellation).ConfigureAwait(false) is not { } mine)
        {
            return row;
        }

        if (how.Merges)
        {
            foreach (SheetRow other in await OnRoutesAsync(network, events, mine.Select(p => p.RouteId), cancellation).ConfigureAwait(false))
            {
                if (other == row || LrsSheet.From(other) != from || LrsSheet.To(other) != to || !Alike(row, other, named)
                    || SpanOf(events, other) is not { } there
                    || await PiecesAsync(network, events, there, from, to, null, cancellation).ConfigureAwait(false) is not { } theirs)
                {
                    continue;
                }

                EventPiece[] both = [.. mine.Concat(theirs).GroupBy(p => p.RouteId, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(g => RouteLine.Merged(g.Select(p => new Stretch(p.From, p.To)), 1e-6).Select(s => new EventPiece(g.Key, s.From, s.To)))];
                IReadOnlyList<EventSpan> spans = await SpansAsync(network, events, both, from, to, cancellation).ConfigureAwait(false);

                if (spans.Count != 1)
                {
                    continue;
                }

                // The end the new event moved is measured from what the new event was; the other stays.
                if (spans[0].From < there.From || !Same(spans[0].RouteId, there.RouteId))
                {
                    Take(row, other, LrsField.FromReferentMethod, LrsField.FromReferentLocation, LrsField.FromReferentOffset);
                }

                if (spans[0].To > there.To || !Same(spans[0].ToRouteId, there.ToRouteId))
                {
                    Take(row, other, LrsField.ToReferentMethod, LrsField.ToReferentLocation, LrsField.ToReferentOffset);
                }

                LrsSheet.Remove(row);
                row = other;
                mine = both;
                Write(events, row, spans[0]);
                await PlaceAsync(network, events, row, cancellation).ConfigureAwait(false);
            }
        }

        if (how.RetiresOverlaps)
        {
            foreach (SheetRow other in await OnRoutesAsync(network, events, mine.Select(p => p.RouteId), cancellation).ConfigureAwait(false))
            {
                if (other == row || !LrsSheet.Overlaps(other, from, to) || SpanOf(events, other) is not { } there
                    || await PiecesAsync(network, events, there, LrsSheet.From(other), LrsSheet.To(other), null, cancellation).ConfigureAwait(false) is not { } theirs)
                {
                    continue;
                }

                EventPiece[] left = [.. theirs.SelectMany(p => RouteLine
                    .Without(new Stretch(p.From, p.To), mine.Where(m => Same(m.RouteId, p.RouteId)).Select(m => new Stretch(m.From, m.To)))
                    .Where(s => s.Length > 1e-6).Select(s => new EventPiece(p.RouteId, s.From, s.To)))];

                if (!left.SequenceEqual(theirs))
                {
                    await PutAsync(network, events, other, await SpansAsync(network, events, left, from, to, cancellation).ConfigureAwait(false), from, to, false, cancellation)
                        .ConfigureAwait(false);
                }
            }
        }

        return row;

        static void Take(SheetRow from, SheetRow to, params string[] fields)
        {
            foreach (string field in fields.Where(f => from.Values.ContainsKey(f)))
            {
                to[field] = from[field];
            }
        }
    }

    /// <summary>The events that lie on routes, at every time; those that only pass over them on their line too.</summary>
    private async Task<IReadOnlyList<SheetRow>> OnRoutesAsync(
        LrsNetwork network, LrsEvent events, IEnumerable<string> routes, CancellationToken cancellation)
    {
        HashSet<string> ids = new(routes, StringComparer.OrdinalIgnoreCase);

        if (events.Spans)
        {
            foreach (string id in ids.ToArray())
            {
                if (await LineOfAsync(network, id, cancellation).ConfigureAwait(false) is { } line)
                {
                    ids.UnionWith((await sheet.LineAsync(network, line, cancellation).ConfigureAwait(false)).Select(r => r.Text(LrsField.RouteId)).OfType<string>());
                }
            }
        }

        return await sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.RouteId, ids), cancellation).ConfigureAwait(false);
    }

    private static bool Alike(SheetRow a, SheetRow b, bool named) => a.Values.Keys.Union(b.Values.Keys, StringComparer.OrdinalIgnoreCase)
        .Where(k => !Placed.Contains(k) && !Same(k, LrsField.FromDate) && !Same(k, LrsField.ToDate) && (named || !Same(k, LrsField.EventId)))
        .All(k => a.Number(k) is { } x && b.Number(k) is { } y ? x == y : a.Text(k) == b.Text(k));

    /// <summary>Reads what an event says, puts it in order and draws it.</summary>
    private async Task SettleAsync(LrsNetwork network, LrsEvent events, SheetRow row, bool mustLie, CancellationToken cancellation)
    {
        (DateTimeOffset? from, DateTimeOffset? to) = (LrsSheet.From(row), LrsSheet.To(row));

        if (from is not null && to is not null && to <= from)
        {
            throw new LrsException($"Event '{row.Text(LrsField.EventId)}' ends before it begins.");
        }

        string id = row.Text(LrsField.RouteId) ?? (mustLie ? throw new LrsException($"An event of {events.Name} needs its route: give {LrsField.RouteId}.") : string.Empty);
        SheetRow? record = id.Length == 0 ? null : await RecordAsync(network, id, from, to, cancellation).ConfigureAwait(false);

        if (record is null)
        {
            if (mustLie)
            {
                throw new LrsException($"There is no route '{id}' in {network.Name} on {Day(from, "any date")}, so the event has no place.");
            }
        }
        else
        {
            RouteLine line = RouteLine.Of(record.Shape);
            row[LrsField.RouteId] = record.Text(LrsField.RouteId);
            row[events.From] = row.Number(events.From) ?? await FromReferentAsync(network, events, row, line, false, cancellation).ConfigureAwait(false);

            if (events.IsLine)
            {
                row[LrsField.ToMeasure] = row.Number(LrsField.ToMeasure) ?? await FromReferentAsync(network, events, row, line, true, cancellation).ConfigureAwait(false);
            }

            if (events.Spans && row.Text(LrsField.ToRouteId) is null)
            {
                row[LrsField.ToRouteId] = record.Text(LrsField.RouteId);
            }

            if (events.IsLine && SpanOf(events, row) is { } span && Same(span.RouteId, span.ToRouteId))
            {
                if (span.From == span.To && mustLie)
                {
                    throw new LrsException($"A line event of {events.Name} begins and ends at {LrsSheet.Say(span.From)}. Give two measures that differ.");
                }

                if (span.From > span.To)
                {
                    Write(events, row, span with { From = span.To, To = span.From });
                }
            }

            if (mustLie && SpanOf(events, row) is null)
            {
                throw new LrsException(events.IsLine
                    ? $"A line event of {events.Name} needs {LrsField.FromMeasure} and {LrsField.ToMeasure}."
                    : $"An event of {events.Name} needs its measure: give {LrsField.Measure}.");
            }
        }

        string outcome = await PlaceAsync(network, events, row, cancellation).ConfigureAwait(false);

        if (mustLie && outcome is NoMatch or NoRoute && mustLie)
        {
            Stretch range = RouteLine.Of(record!.Shape).Range ?? default;
            throw new LrsException(outcome == NoRoute
                ? $"Routes '{id}' and '{row.Text(LrsField.ToRouteId)}' are not on one line on {Day(from, "any date")}."
                : $"The event is not on route '{id}', which runs from {LrsSheet.Say(range.From)} to {LrsSheet.Say(range.To)}.");
        }
    }

    private async Task<IReadOnlyList<SheetRow>> PickedAsync(LrsEvent events, EventPick pick, CancellationToken cancellation)
    {
        if (pick.EventId is null && pick.Where is null)
        {
            throw new LrsException("Say which events are meant: give eventId or where.");
        }

        SheetRow[] found = [.. (await sheet.ReadAsync(
            new LrsAsk(events.LayerId, pick.EventId is null ? null : LrsField.EventId, pick.EventId is null ? null : [pick.EventId], Where: pick.Where), cancellation)
            .ConfigureAwait(false)).Where(r => pick.FromDate is null || LrsSheet.From(r) == pick.FromDate)];
        return found.Length == 0 && pick.EventId is { } id ? throw new LrsException($"There is no event '{id}' in {events.Name}.") : found;
    }

    /// <summary>Changes events.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="pick">Which.</param>
    /// <param name="attributes">The values to write.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>Them.</returns>
    public async Task<IReadOnlyList<SheetRow>> UpdateEventsAsync(
        LrsEvent events, EventPick pick, IReadOnlyDictionary<string, object?> attributes, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        LrsNetwork network = Of(events);
        IReadOnlyList<SheetRow> rows = await PickedAsync(events, pick, cancellation).ConfigureAwait(false);

        foreach (SheetRow row in rows)
        {
            foreach ((string field, object? value) in attributes)
            {
                row[field] = value;
            }

            if (attributes.Keys.Any(k => Placed.Contains(k) || Same(k, LrsField.FromDate) || Same(k, LrsField.ToDate)))
            {
                await SettleAsync(network, events, row, true, cancellation).ConfigureAwait(false);
            }
        }

        return rows;
    }

    /// <summary>Takes events away.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="pick">Which.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>How many.</returns>
    public async Task<int> DeleteEventsAsync(LrsEvent events, EventPick pick, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(events);
        IReadOnlyList<SheetRow> rows = await PickedAsync(events, pick, cancellation).ConfigureAwait(false);

        foreach (SheetRow row in rows)
        {
            LrsSheet.Remove(row);
        }

        return rows.Count;
    }

    /// <summary>Cuts a line event in two at a measure, for a time.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="objectId">The event.</param>
    /// <param name="routeId">The route the measure is of; needed when the event runs over several.</param>
    /// <param name="measure">Where.</param>
    /// <param name="from">When the time begins.</param>
    /// <param name="to">When it ends.</param>
    /// <param name="first">Values for the first half.</param>
    /// <param name="second">Values for the second.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>The two.</returns>
    public async Task<IReadOnlyList<SheetRow>> SplitEventAsync(
        LrsEvent events, long objectId, string? routeId, double measure, DateTimeOffset? from, DateTimeOffset? to,
        IReadOnlyDictionary<string, object?>? first, IReadOnlyDictionary<string, object?>? second, CancellationToken cancellation)
    {
        LrsNetwork network = Of(events);
        SheetRow row = await EventAsync(events, objectId, cancellation).ConfigureAwait(false);
        (from, to) = During(row, from, to);
        EventSpan span = SpanOf(events, row) ?? throw new LrsException($"Event {objectId} has no measures.");
        bool spans = !Same(span.RouteId, span.ToRouteId);

        if (spans && routeId is null)
        {
            throw new LrsException($"Event {objectId} runs over several routes, so say which route the measure is of: give routeId.");
        }

        routeId ??= span.RouteId;
        IReadOnlyList<EventPiece> pieces = await PiecesAsync(network, events, span, from, to, null, cancellation).ConfigureAwait(false) ?? [];
        int at = pieces.ToList().FindIndex(p => Same(p.RouteId, routeId) && measure > p.From && measure < p.To);

        if (at < 0)
        {
            throw new LrsException($"Measure {LrsSheet.Say(measure)} of route '{routeId}' is not inside event {objectId}.");
        }

        IReadOnlyList<SheetRow> made = await PutAsync(
            network, events, row,
            [new EventSpan(span.RouteId, pieces[0].From, routeId, measure), new EventSpan(routeId, measure, span.ToRouteId, pieces[^1].To)], from, to, false, cancellation)
            .ConfigureAwait(false);
        Also(made[0], first);
        Also(made[1], second);
        return made;
    }

    private static void Also(SheetRow row, IReadOnlyDictionary<string, object?>? values)
    {
        foreach ((string field, object? value) in values ?? new Dictionary<string, object?>())
        {
            if (!Placed.Contains(field) && !Same(field, LrsField.FromDate) && !Same(field, LrsField.ToDate) && !(Same(field, LrsField.EventId) && value is null))
            {
                row[field] = value;
            }
        }
    }

    private async Task<SheetRow> EventAsync(LrsEvent events, long objectId, CancellationToken cancellation) => !events.IsLine
        ? throw new LrsException($"{events.Name} holds points, and a point is neither split nor merged.")
        : (await sheet.ReadAsync(new LrsAsk(events.LayerId, ObjectIds: [objectId]), cancellation).ConfigureAwait(false)).SingleOrDefault()
          ?? throw new LrsException($"There is no event {objectId} in {events.Name}.");

    private static (DateTimeOffset? From, DateTimeOffset? To) During(SheetRow row, DateTimeOffset? from, DateTimeOffset? to)
    {
        (from, to) = (LrsSheet.Later(from, LrsSheet.From(row)), LrsSheet.Earlier(to, LrsSheet.To(row)));
        return from is not null && to is not null && to <= from
            ? throw new LrsException($"Event {row.ObjectId} is not there at that time: it is there from {Day(LrsSheet.From(row), "the beginning")} to {Day(LrsSheet.To(row), "now")}.")
            : (from, to);
    }

    /// <summary>Makes one line event of several that go on from each other, for a time.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="objectIds">Them.</param>
    /// <param name="keep">The one whose id and values stay.</param>
    /// <param name="from">When the time begins.</param>
    /// <param name="to">When it ends.</param>
    /// <param name="attributes">Values to write.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>It.</returns>
    public async Task<SheetRow> MergeEventsAsync(
        LrsEvent events, IReadOnlyList<long> objectIds, long keep, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyDictionary<string, object?>? attributes,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        LrsNetwork network = Of(events);

        if (objectIds.Distinct().Count() < 2 || !objectIds.Contains(keep))
        {
            throw new LrsException("Merging needs two or more objectIds, and objectIdToPreserve is one of them.");
        }

        List<SheetRow> rows = [];

        foreach (long objectId in objectIds.Distinct())
        {
            SheetRow row = await EventAsync(events, objectId, cancellation).ConfigureAwait(false);
            (from, to) = During(row, from, to);
            rows.Add(row);
        }

        List<EventPiece> pieces = [];

        foreach (SheetRow row in rows)
        {
            pieces.AddRange(
                await PiecesAsync(network, events, SpanOf(events, row) ?? throw new LrsException($"Event {row.ObjectId} has no measures."), from, to, null, cancellation)
                    .ConfigureAwait(false) ?? []);
        }

        IReadOnlyList<EventSpan> spans = await SpansAsync(
            network, events,
            [.. pieces.GroupBy(p => p.RouteId, StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => RouteLine.Merged(g.Select(p => new Stretch(p.From, p.To)), 1e-6).Select(s => new EventPiece(g.Key, s.From, s.To)))],
            from, to, cancellation).ConfigureAwait(false);

        if (spans.Count != 1)
        {
            throw new LrsException("The events do not go on from each other, so they do not make one.");
        }

        SheetRow kept = rows.Single(r => r.ObjectId == keep);

        // The two ends are measured from what the events that had them were.
        SheetRow start = rows.First(r => SpanOf(events, r) is { } s && Same(s.RouteId, spans[0].RouteId) && s.From == spans[0].From);
        SheetRow end = rows.First(r => SpanOf(events, r) is { } s && Same(s.ToRouteId, spans[0].ToRouteId) && s.To == spans[0].To);
        Dictionary<string, object?> referents = [];

        foreach (string field in new[] { LrsField.FromReferentMethod, LrsField.FromReferentLocation, LrsField.FromReferentOffset }.Where(start.Values.ContainsKey))
        {
            referents[field] = start[field];
        }

        foreach (string field in new[] { LrsField.ToReferentMethod, LrsField.ToReferentLocation, LrsField.ToReferentOffset }.Where(end.Values.ContainsKey))
        {
            referents[field] = end[field];
        }

        foreach (SheetRow row in rows.Where(r => r != kept))
        {
            sheet.Cut(row, from, to);
        }

        SheetRow made = (await PutAsync(network, events, kept, spans, from, to, true, cancellation).ConfigureAwait(false))[0];

        foreach ((string field, object? value) in referents)
        {
            made[field] = value;
        }

        Also(made, attributes);
        return made;
    }

    /// <summary>Draws events again where they say they lie.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="rows">Them.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many do not lie there wholly.</returns>
    public async Task<int> GenerateEventsAsync(LrsEvent events, IEnumerable<SheetRow> rows, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(rows);
        LrsNetwork network = Of(events);
        int off = 0;

        foreach (SheetRow row in rows.ToArray())
        {
            off += await PlaceAsync(network, events, row, cancellation).ConfigureAwait(false) == Found ? 0 : 1;

            if (events.HasDerived)
            {
                await DeriveMeasuresAsync(events, row, cancellation).ConfigureAwait(false);
            }
        }

        return off;
    }

    // ---- when a route comes to be ------------------------------------------------------------------------------------

    /// <summary>
    /// Draws the events that waited for a route, or for its measures, which this edit has made: they were loaded before it.
    /// An event that has its place stays as it is, and one whose route was edited in another way waits for <see cref="FollowAsync"/>.
    /// </summary>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many have a place now that had none.</returns>
    public async Task<int> PlaceWaitingAsync(CancellationToken cancellation)
    {
        int placed = 0;

        foreach (LrsNetwork network in Definition.Networks)
        {
            HashSet<string> later = new(_edits.Where(e => e.Network.Id == network.Id && !e.Silent && e.Activity != RouteActivity.Create)
                .SelectMany(e => new[] { e.RouteId, e.ToRouteId }), StringComparer.OrdinalIgnoreCase);
            string[] made = [.. sheet.Changed.Where(r => r.LayerId == network.LayerId && !r.IsGone && r.Shape is { IsEmpty: false })
                .Select(r => r.Text(LrsField.RouteId)).OfType<string>().Where(id => !later.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase)];

            if (made.Length == 0)
            {
                continue;
            }

            foreach (LrsEvent events in Definition.Events.Where(e => e.NetworkId == network.Id))
            {
                IEnumerable<SheetRow> there = await sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.RouteId, made, Where: Waiting), cancellation).ConfigureAwait(false);

                if (events.Spans)
                {
                    there = there.Union(await sheet.ReadAsync(new LrsAsk(events.LayerId, LrsField.ToRouteId, made, Where: Waiting), cancellation).ConfigureAwait(false));
                }

                foreach (SheetRow row in there.Where(r => r.Shape is null && r.Text(LrsField.LocError) is null or NoRoute or NoMatch).ToArray())
                {
                    await SettleAsync(network, events, row, false, cancellation).ConfigureAwait(false);
                    placed += row.Shape is null ? 0 : 1;

                    if (events.HasDerived)
                    {
                        await DeriveMeasuresAsync(events, row, cancellation).ConfigureAwait(false);
                    }
                }
            }
        }

        return placed;
    }

    private const string Waiting = $"{LrsField.LocError} IS NULL OR {LrsField.LocError} IN ('{NoRoute}', '{NoMatch}')";

    // ---- after a route was edited ------------------------------------------------------------------------------------

    /// <summary>Lets a layer's events follow an edit of a route.</summary>
    /// <param name="events">The layer.</param>
    /// <param name="edit">What was done.</param>
    /// <param name="cancellation">Cancels the reads.</param>
    /// <returns>How many events changed.</returns>
    public async Task<int> FollowAsync(LrsEvent events, RouteEdit edit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(edit);

        if (edit.Silent || events.NetworkId != edit.Network.Id || edit.Activity is RouteActivity.Create or RouteActivity.Rename or RouteActivity.Delete)
        {
            return 0;
        }

        LrsNetwork network = Of(events);
        EventRule rule = events.After(edit.Activity);
        int changed = 0;

        foreach (SheetRow row in (await OnRoutesAsync(network, events, [edit.RouteId], cancellation).ConfigureAwait(false)).Where(r => LrsSheet.Overlaps(r, edit.From, edit.To)))
        {
            if (SpanOf(events, row) is not { } span
                || await PiecesAsync(network, events, span, LrsSheet.Later(LrsSheet.From(row), edit.From), LrsSheet.Earlier(LrsSheet.To(row), edit.To), (edit.RouteId, edit.Before), cancellation)
                    .ConfigureAwait(false) is not { } was
                || !was.Any(p => Same(p.RouteId, edit.RouteId)))
            {
                continue;
            }

            IReadOnlyList<EventPiece> now = await AfterAsync(network, events, row, was, edit, rule, cancellation).ConfigureAwait(false);
            bool stays = now.Count == was.Count && now.Zip(was).All(p => Same(p.First.RouteId, p.Second.RouteId)
                && Math.Abs(p.First.From - p.Second.From) < 1e-6 && Math.Abs(p.First.To - p.Second.To) < 1e-6);
            (DateTimeOffset? from, DateTimeOffset? to) = (edit.From, edit.To);

            if (stays)
            {
                // The measures hold and the ground under them may have moved.
                (Geometry? shape, _) = await ShapeAsync(network, events, span, LrsSheet.Later(LrsSheet.From(row), from), LrsSheet.Earlier(LrsSheet.To(row), to), cancellation)
                    .ConfigureAwait(false);

                if (!Moved(row.Shape, shape))
                {
                    continue;
                }

                now = was;
            }
            else if (rule == EventRule.Retire)
            {
                now = [];
            }

            await PutAsync(
                network, events, row, await SpansAsync(network, events, now, from, to, cancellation).ConfigureAwait(false), from, to,
                rule == EventRule.HonorReferentLocation, cancellation).ConfigureAwait(false);
            changed++;
        }

        return changed;
    }

    /// <summary>Where the parts of an event are after an edit.</summary>
    private async Task<IReadOnlyList<EventPiece>> AfterAsync(
        LrsNetwork network, LrsEvent events, SheetRow row, IReadOnlyList<EventPiece> was, RouteEdit edit, EventRule rule, CancellationToken cancellation)
    {
        List<EventPiece> now = [];

        foreach (EventPiece piece in was)
        {
            if (!Same(piece.RouteId, edit.RouteId))
            {
                now.Add(piece);
                continue;
            }

            if (rule is EventRule.Move or EventRule.HonorRouteMeasure)
            {
                // A route that is gone holds nothing.
                now.AddRange(edit.After.IsEmpty ? [] : [piece]);
                continue;
            }

            if (rule == EventRule.HonorReferentLocation && !edit.After.IsEmpty
                && await FromReferentAsync(network, events, row, edit.After, false, cancellation).ConfigureAwait(false) is { } start)
            {
                double end = !events.IsLine ? start
                    : await FromReferentAsync(network, events, row, edit.After, true, cancellation).ConfigureAwait(false) ?? start + piece.To - piece.From;
                now.Add(piece with { From = Math.Min(start, end), To = Math.Max(start, end) });
                continue;
            }

            now.AddRange(await StayAsync(network, events, piece, edit, rule, cancellation).ConfigureAwait(false));
        }

        return now;
    }

    private async Task<IReadOnlyList<EventPiece>> StayAsync(
        LrsNetwork network, LrsEvent events, EventPiece piece, RouteEdit edit, EventRule rule, CancellationToken cancellation)
    {
        if (!events.IsLine)
        {
            if (edit.Before.At(piece.From) is not { } at)
            {
                return [];
            }

            if (On(edit.After, at) is { } measure)
            {
                return [new EventPiece(piece.RouteId, measure, measure)];
            }

            if (rule == EventRule.Snap)
            {
                foreach ((string id, RouteLine line) in await OthersAsync(network, edit, new Envelope(at.X, at.Y, at.X, at.Y), cancellation).ConfigureAwait(false))
                {
                    if (On(line, at) is { } there)
                    {
                        return [new EventPiece(id, there, there)];
                    }
                }
            }

            return [];
        }

        RouteLine old = edit.Before.Between(piece.From, piece.To);

        if (old.IsEmpty)
        {
            return [];
        }

        List<Stretch> on = edit.After.IsEmpty ? [] : [.. RouteLine.Merged(edit.After.Locate(old, Tolerance), 1e-6)];

        if (rule == EventRule.Cover && on.Count > 0)
        {
            // What was added belongs to the events that touch it.
            Stretch[] added = [.. RouteLine.Without(edit.After.Range!.Value, edit.After.Locate(edit.Before, Tolerance)).Where(s => s.Length > 1e-6)];
            double near = Near(edit.After.Range!.Value) + (Tolerance * Definition.Scale(network) * 2);
            on = [.. RouteLine.Merged(on.Select(s =>
            {
                foreach (Stretch a in added.Where(a => a.From <= s.To + near && a.To >= s.From - near))
                {
                    s = new Stretch(Math.Min(s.From, a.From), Math.Max(s.To, a.To));
                }

                return s;
            }).ToArray(), 1e-6)];
        }

        List<EventPiece> pieces = [.. on.Select(s => new EventPiece(piece.RouteId, s.From, s.To))];

        if (rule == EventRule.Snap)
        {
            // What the route left behind goes to a route that is there.
            RouteLine rest = edit.After.IsEmpty ? old : RouteLine
                .Without(new Stretch(0, old.Length), old.Shared(edit.After, Tolerance)).Where(s => s.Length > Tolerance)
                .Aggregate(RouteLine.Empty, (l, s) => l.With(old.Along(s.From, s.To)));

            foreach ((string id, RouteLine line) in rest.IsEmpty ? []
                         : await OthersAsync(network, edit, rest.ToShape()!.Envelope, cancellation).ConfigureAwait(false))
            {
                pieces.AddRange(line.Locate(rest, Tolerance).Select(s => new EventPiece(id, s.From, s.To)));
                rest = RouteLine.Without(new Stretch(0, rest.Length), rest.Shared(line, Tolerance)).Where(s => s.Length > Tolerance)
                    .Aggregate(RouteLine.Empty, (l, s) => l.With(rest.Along(s.From, s.To)));

                if (rest.IsEmpty)
                {
                    break;
                }
            }
        }

        return pieces;

        double? On(RouteLine line, RouteVertex at)
        {
            double[] measures = [.. line.Near(at.X, at.Y, Tolerance).Select(n => line.At(n).M).Where(m => !double.IsNaN(m))];
            return measures.Length == 0 ? null : measures.MinBy(m => Math.Abs(m - at.M));
        }
    }

    /// <summary>The other routes near a place at the date of an edit.</summary>
    private async Task<IReadOnlyList<(string Id, RouteLine Line)>> OthersAsync(LrsNetwork network, RouteEdit edit, Envelope box, CancellationToken cancellation) =>
        [.. (await sheet.ReadAsync(new LrsAsk(network.LayerId, Box: box.Expand(Tolerance)), cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Active(r, edit.From ?? edit.To?.AddTicks(-1)) && !Same(r.Text(LrsField.RouteId), edit.RouteId))
            .OrderBy(r => r.Text(LrsField.RouteId), StringComparer.Ordinal).Select(r => (r.Text(LrsField.RouteId)!, RouteLine.Of(r.Shape)))];
}
