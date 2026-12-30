using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>Which rows of a layer are wanted; what is null asks for nothing in particular.</summary>
/// <param name="LayerId">The layer.</param>
/// <param name="Field">A field, for rows that hold one of some values in it.</param>
/// <param name="Values">The values, as text; an id is in braces and upper case.</param>
/// <param name="Network">The number the networkid field holds.</param>
/// <param name="Box">Where the shape lies.</param>
/// <param name="ObjectIds">The object ids.</param>
/// <param name="Where">A condition of the one who asked, already read and allowed.</param>
public sealed record LrsAsk(
    int LayerId, string? Field = null, IReadOnlyCollection<string>? Values = null, int? Network = null, Envelope? Box = null,
    IReadOnlyCollection<long>? ObjectIds = null, string? Where = null);

/// <summary>Reads rows of the system's layers.</summary>
/// <param name="ask">Which.</param>
/// <param name="cancellation">Cancels the read.</param>
/// <returns>Them.</returns>
public delegate Task<IReadOnlyList<SheetRow>> LrsReader(LrsAsk ask, CancellationToken cancellation);

/// <summary>The part of a linear referencing system an operation works on: the rows read, and what becomes of them.</summary>
/// <param name="definition">The system.</param>
/// <param name="reader">Reads rows that are not here yet.</param>
public sealed class LrsSheet(LrsDefinition definition, LrsReader reader)
{
    private readonly Dictionary<int, Dictionary<Guid, SheetRow>> _rows = [];
    private readonly HashSet<(int, string, int?, string)> _asked = [];

    /// <summary>The system.</summary>
    public LrsDefinition Definition => definition;

    /// <summary>Every row, those taken away too.</summary>
    public IEnumerable<SheetRow> All => _rows.OrderBy(l => l.Key).SelectMany(l => l.Value.Values);

    /// <summary>The rows an operation changed.</summary>
    public IEnumerable<SheetRow> Changed => All.Where(r => r.LayerId >= 0).Where(r => r.IsNew ? !r.IsGone : r.IsGone || r.Reshaped || r.Written.Count > 0);

    /// <summary>Rows, as the operation has left them so far.</summary>
    /// <param name="ask">Which.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them.</returns>
    public async Task<IReadOnlyList<SheetRow>> ReadAsync(LrsAsk ask, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(ask);

        if (ask.Values is { Count: 0 } || ask.ObjectIds is { Count: 0 })
        {
            return [];
        }

        if (!_rows.TryGetValue(ask.LayerId, out Dictionary<Guid, SheetRow>? there))
        {
            _rows[ask.LayerId] = there = [];
        }

        HashSet<Guid> read = [];
        LrsAsk rest = ask;

        // What was read by its values once is here, so an operation of many steps reads each route once.
        if (ask is { Values: { } wanted, Field: { } field, Box: null, ObjectIds: null, Where: null })
        {
            rest = ask with
            {
                Values = [.. wanted.Where(v => _asked.Add((ask.LayerId, field, ask.Network, v.ToUpperInvariant())))],
            };
        }

        // A layer with a number below nought is one the operation made for itself, and is nowhere to be read.
        if (ask.LayerId >= 0 && rest.Values is not { Count: 0 })
        {
            foreach (SheetRow row in await reader(rest, cancellation).ConfigureAwait(false))
            {
                read.Add(row.Id);
                there.TryAdd(row.Id, row);
            }
        }

        // A row changed or made here is judged by what it is now; the condition of the one who asked, by what it was.
        HashSet<string>? values = ask.Values is null ? null : new HashSet<string>(ask.Values, StringComparer.OrdinalIgnoreCase);
        return [.. there.Values.Where(r => !r.IsGone && Fits(r))];

        bool Fits(SheetRow row) =>
            (values is null || (row.Text(ask.Field!) is { } held && values.Contains(held)))
            && (ask.Network is null || row.Number(LrsField.NetworkId) == ask.Network)
            && (ask.ObjectIds is null || ask.ObjectIds.Contains(row.ObjectId))
            && (ask.Box is null || (row.Shape is { IsEmpty: false } shape && shape.Envelope.Intersects(ask.Box.Value)))
            && (ask.Where is null || read.Contains(row.Id));
    }

    /// <summary>Makes a row.</summary>
    /// <param name="layerId">Its layer.</param>
    /// <param name="shape">Its shape.</param>
    /// <param name="values">Its values.</param>
    /// <returns>It.</returns>
    public SheetRow Add(int layerId, Geometry? shape, IEnumerable<KeyValuePair<string, object?>> values)
    {
        SheetRow row = new(layerId, 0, Guid.NewGuid(), shape, values);

        if (!_rows.TryGetValue(layerId, out Dictionary<Guid, SheetRow>? there))
        {
            _rows[layerId] = there = [];
        }

        there[row.Id] = row;
        return row;
    }

    /// <summary>Takes a row away.</summary>
    /// <param name="row">It.</param>
    public static void Remove(SheetRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.IsGone = true;
    }

    /// <summary>A copy of a row that begins and ends at other times.</summary>
    /// <param name="row">The row.</param>
    /// <param name="from">When it begins.</param>
    /// <param name="to">When it ends.</param>
    /// <returns>The copy.</returns>
    public SheetRow Copy(SheetRow row, DateTimeOffset? from, DateTimeOffset? to)
    {
        ArgumentNullException.ThrowIfNull(row);
        Dictionary<string, object?> values = new(row.Values, StringComparer.OrdinalIgnoreCase)
        {
            [LrsField.FromDate] = from,
            [LrsField.ToDate] = to,
        };
        return Add(row.LayerId, row.Shape, values);
    }

    // ---- time --------------------------------------------------------------------------------------------------------

    /// <summary>When a row begins; null for always.</summary>
    /// <param name="row">The row.</param>
    /// <returns>It.</returns>
    public static DateTimeOffset? From(SheetRow row) => row.Moment(LrsField.FromDate);

    /// <summary>When a row ends; null for never.</summary>
    /// <param name="row">The row.</param>
    /// <returns>It.</returns>
    public static DateTimeOffset? To(SheetRow row) => row.Moment(LrsField.ToDate);

    /// <summary>Whether a row is there at a moment. It is there when it begins and not when it ends.</summary>
    /// <param name="row">The row.</param>
    /// <param name="at">The moment; null for the end of time.</param>
    /// <returns>Whether it is.</returns>
    public static bool Active(SheetRow row, DateTimeOffset? at) =>
        at is null ? To(row) is null : (From(row) is not { } from || from <= at) && (To(row) is not { } to || at < to);

    /// <summary>Whether a row is there at some moment of a time.</summary>
    /// <param name="row">The row.</param>
    /// <param name="from">When the time begins; null for always.</param>
    /// <param name="to">When it ends; null for never.</param>
    /// <returns>Whether it is.</returns>
    public static bool Overlaps(SheetRow row, DateTimeOffset? from, DateTimeOffset? to) => Overlap(From(row), To(row), from, to);

    /// <summary>Whether two times have a moment in common.</summary>
    /// <param name="from1">When the first begins.</param>
    /// <param name="to1">When it ends.</param>
    /// <param name="from2">When the second begins.</param>
    /// <param name="to2">When it ends.</param>
    /// <returns>Whether they do.</returns>
    public static bool Overlap(DateTimeOffset? from1, DateTimeOffset? to1, DateTimeOffset? from2, DateTimeOffset? to2) =>
        (from1 is null || to2 is null || from1 < to2) && (from2 is null || to1 is null || from2 < to1);

    /// <summary>The later of two beginnings; null is always.</summary>
    /// <param name="a">One.</param>
    /// <param name="b">The other.</param>
    /// <returns>It.</returns>
    public static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null || a > b ? a : b;

    /// <summary>The earlier of two ends; null is never.</summary>
    /// <param name="a">One.</param>
    /// <param name="b">The other.</param>
    /// <returns>It.</returns>
    public static DateTimeOffset? Earlier(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null || a < b ? a : b;

    /// <summary>Takes a row out of a time, and leaves it before and after.</summary>
    /// <param name="row">The row.</param>
    /// <param name="from">When the time begins.</param>
    /// <param name="to">When it ends; null for never.</param>
    public void Cut(SheetRow row, DateTimeOffset? from, DateTimeOffset? to)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!Overlaps(row, from, to))
        {
            return;
        }

        (DateTimeOffset? begins, DateTimeOffset? ends) = (From(row), To(row));

        if (to is not null && (ends is null || ends > to))
        {
            Copy(row, to, ends);
        }

        if (from is not null && (begins is null || begins < from))
        {
            row[LrsField.ToDate] = from;
        }
        else
        {
            Remove(row);
        }
    }

    /// <summary>The row of a time alone: what was before and after it stays as rows of their own.</summary>
    /// <param name="row">The row.</param>
    /// <param name="from">When the time begins.</param>
    /// <param name="to">When it ends; null for never.</param>
    /// <returns>The row of the time, which is this one when it begins no earlier.</returns>
    public SheetRow Carve(SheetRow row, DateTimeOffset? from, DateTimeOffset? to)
    {
        ArgumentNullException.ThrowIfNull(row);
        (DateTimeOffset? begins, DateTimeOffset? ends) = (From(row), To(row));

        if (to is not null && (ends is null || ends > to))
        {
            Copy(row, to, ends);
            row[LrsField.ToDate] = to;
            ends = to;
        }

        if (from is null || (begins is not null && begins >= from))
        {
            return row;
        }

        row[LrsField.ToDate] = from;
        return Copy(row, from, ends);
    }

    // ---- what the system is made of ----------------------------------------------------------------------------------

    /// <summary>An id as the layers hold it.</summary>
    /// <param name="id">The id.</param>
    /// <returns>In braces and upper case.</returns>
    public static string Written(Guid id) => id.ToString("B").ToUpperInvariant();

    /// <summary>A new id.</summary>
    /// <returns>It.</returns>
    public static string NewId() => Written(Guid.NewGuid());

    /// <summary>A number as text.</summary>
    /// <param name="value">The number.</param>
    /// <returns>It.</returns>
    public static string Say(double value) => Math.Round(value, 6).ToString(CultureInfo.InvariantCulture);

    /// <summary>The rows of routes, at every time.</summary>
    /// <param name="network">Their network.</param>
    /// <param name="ids">Their ids.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them, the earlier first.</returns>
    public async Task<IReadOnlyList<SheetRow>> RoutesAsync(LrsNetwork network, IReadOnlyCollection<string> ids, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        return [.. (await ReadAsync(new LrsAsk(network.LayerId, LrsField.RouteId, ids), cancellation).ConfigureAwait(false))
            .OrderBy(r => r.Text(LrsField.RouteId), StringComparer.Ordinal).ThenBy(r => From(r) ?? DateTimeOffset.MinValue)];
    }

    /// <summary>The route a client names, at a moment.</summary>
    /// <param name="network">Its network.</param>
    /// <param name="id">Its id.</param>
    /// <param name="at">The moment; null for now and later.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>It, or null.</returns>
    public async Task<SheetRow?> RouteAsync(LrsNetwork network, string id, DateTimeOffset? at, CancellationToken cancellation) =>
        (await RoutesAsync(network, [id], cancellation).ConfigureAwait(false)).LastOrDefault(r => Active(r, at));

    /// <summary>The routes of a line, at every time.</summary>
    /// <param name="network">Their network.</param>
    /// <param name="lineId">The line.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them in their order.</returns>
    public async Task<IReadOnlyList<SheetRow>> LineAsync(LrsNetwork network, string lineId, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        return [.. (await ReadAsync(new LrsAsk(network.LayerId, LrsField.LineId, [lineId]), cancellation).ConfigureAwait(false))
            .OrderBy(r => r.Number(LrsField.LineOrder) ?? double.MaxValue).ThenBy(r => From(r) ?? DateTimeOffset.MinValue)];
    }

    /// <summary>The rows that say which lines routes are made of, at every time.</summary>
    /// <param name="network">The routes' network.</param>
    /// <param name="routeIds">The routes.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them.</returns>
    public Task<IReadOnlyList<SheetRow>> SequenceAsync(LrsNetwork network, IReadOnlyCollection<string> routeIds, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        return ReadAsync(new LrsAsk(definition.SequenceTableId, LrsField.RouteId, routeIds, network.Id), cancellation);
    }

    /// <summary>The rows that say which routes lines belong to, in every network and at every time.</summary>
    /// <param name="centerlineIds">The lines.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them.</returns>
    public Task<IReadOnlyList<SheetRow>> UsesAsync(IReadOnlyCollection<string> centerlineIds, CancellationToken cancellation) =>
        ReadAsync(new LrsAsk(definition.SequenceTableId, LrsField.CenterlineId, centerlineIds), cancellation);

    /// <summary>The calibration points of routes, at every time.</summary>
    /// <param name="network">The routes' network.</param>
    /// <param name="routeIds">The routes.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them.</returns>
    public Task<IReadOnlyList<SheetRow>> CalibrationsAsync(LrsNetwork network, IReadOnlyCollection<string> routeIds, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(network);
        return ReadAsync(new LrsAsk(definition.CalibrationLayerId, LrsField.RouteId, routeIds, network.Id), cancellation);
    }

    /// <summary>Lines by their ids.</summary>
    /// <param name="ids">The ids.</param>
    /// <param name="cancellation">Cancels the read.</param>
    /// <returns>Them.</returns>
    public Task<IReadOnlyList<SheetRow>> CenterlinesAsync(IReadOnlyCollection<string> ids, CancellationToken cancellation) =>
        ReadAsync(new LrsAsk(definition.CenterlineLayerId, LrsField.CenterlineId, ids), cancellation);
}
