using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Host.Streams;

/// <summary>A stream's rules as they are kept.</summary>
/// <param name="Stream">The stream.</param>
/// <param name="Rules">The rules.</param>
/// <param name="Version">Counts the times they were saved.</param>
/// <param name="Origin">This server's address when they were saved, for the links in an alert.</param>
/// <param name="Secret">The feed's header value and the webhooks' signing secret, sealed together; or null.</param>
/// <param name="KeyVersion">The key they are sealed with.</param>
/// <param name="Feed">How the feed's last read went, and what is wrong with a layer.</param>
/// <param name="Tenant">The organization.</param>
/// <param name="Next">When its address is read next, or null.</param>
internal sealed record StreamRulesRow(
    Guid Stream, StreamRules Rules, long Version, string Origin, byte[]? Secret, int? KeyVersion, JsonObject Feed, Guid Tenant, DateTimeOffset? Next = null);

/// <summary>An alert as it is kept.</summary>
internal sealed record StreamAlertRow(
    long Id, Guid Stream, Guid Tenant, string Name, string Kind, string Track, string? Area, DateTimeOffset Raised, DateTimeOffset? Observed, JsonObject Detail,
    string? Delivery, int Attempts, string? Error);

/// <summary>Rules, tracks and alerts in the platform store — ADR-381 §5.3, migration 167. Row-level security keeps each organisation's own.</summary>
internal sealed class StreamRulesStore(NpgsqlDataSource root)
{
    /// <summary>How long an alert is listed.</summary>
    public static readonly TimeSpan KeepAlerts = TimeSpan.FromDays(30);

    /// <summary>The most alerts listed for a stream.</summary>
    public const int MostAlerts = 10_000;

    private const string AlertColumns = "id, stream_id, tenant_id, name, kind, track, area, raised_at, observed_at, detail::text, delivery, attempts, error";

    private NpgsqlCommand Command(string sql, params (string Name, object? Value)[] values) => With(TenantDataSources.Route(root).CreateCommand(sql), values);

    private static NpgsqlCommand With(NpgsqlCommand command, (string Name, object? Value)[] values)
    {
        foreach ((string name, object? value) in values)
        {
            command.Parameters.Add(value switch
            {
                JsonNode json => new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = json.ToJsonString() },
                null => new NpgsqlParameter(name, DBNull.Value),
                _ => new NpgsqlParameter(name, value),
            });
        }

        return command;
    }

    private static StreamRulesRow? Row(NpgsqlDataReader r) =>
        StreamRules.Read(r.GetString(1)) is not { } rules ? null : new StreamRulesRow(
            r.GetGuid(0), rules, r.GetInt64(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetFieldValue<byte[]>(4), r.IsDBNull(5) ? null : r.GetInt32(5),
            JsonNode.Parse(r.GetString(6)) as JsonObject ?? [], r.GetGuid(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8));

    private const string RowColumns = "stream_id, definition::text, version, origin, secret, key_version, feed::text, tenant_id, next_at";

    /// <summary>A stream's rules, or null when it has none.</summary>
    public async Task<StreamRulesRow?> FindAsync(Guid stream, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command($"select {RowColumns} from stream_rules where stream_id = @id", ("id", stream));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? Row(r) : null;
    }

    /// <summary>Saves a stream's rules; what was wrong before is forgotten, and a feed is read at once.</summary>
    public async Task SaveAsync(Guid stream, StreamRules rules, string origin, byte[]? secret, int? keyVersion, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            insert into stream_rules (stream_id, definition, origin, secret, key_version, next_at)
            values (@id, @definition, @origin, @secret, @key, case when @fed then now() end)
            on conflict (stream_id) do update set definition = excluded.definition, origin = excluded.origin, secret = excluded.secret, key_version = excluded.key_version,
                next_at = excluded.next_at, version = stream_rules.version + 1, feed = '{}'::jsonb, changed_at = now()
            """,
            ("id", stream), ("definition", JsonNode.Parse(rules.ToJson())), ("origin", origin), ("fed", rules.Feed is { IsSocket: false }));
        command.Parameters.Add(new NpgsqlParameter("secret", NpgsqlDbType.Bytea) { Value = (object?)secret ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Integer) { Value = (object?)keyVersion ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Takes a stream's rules, its tracks and its alerts away.</summary>
    public async Task<bool> DeleteAsync(Guid stream, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("delete from stream_rules where stream_id = @id", ("id", stream));
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false) > 0;
    }

    /// <summary>Every stream with rules a clock is needed for: a feed, a silent alert or a history that is deleted by age.</summary>
    public async Task<List<StreamRulesRow>> TimedAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"select {RowColumns} from stream_rules where definition ? 'feed' or definition @? '$.alerts[*] ? (@.when == \"silent\")' or definition #>> '{{history,days}}' is not null");
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<StreamRulesRow> rows = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            if (Row(r) is { } row)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    /// <summary>Takes a feed's turn when it is due, setting the next one, so that a slow read is not begun twice.</summary>
    public async Task<bool> TakeTurnAsync(StreamRulesRow row, DateTimeOffset now, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "update stream_rules set next_at = @next where stream_id = @id and version = @version and next_at <= @now",
            ("id", row.Stream), ("version", row.Version), ("now", now), ("next", now.AddSeconds(row.Rules.Feed!.EverySeconds)));
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false) == 1;
    }

    /// <summary>Records how a feed's read went, or what is wrong with a layer, unless the rules were saved again since.</summary>
    public async Task NoteAsync(Guid stream, long version, JsonObject said, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "update stream_rules set feed = feed || @said where stream_id = @id and version = @version", ("id", stream), ("version", version), ("said", said));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------ tracks

    /// <summary>
    /// The stream's tracks, held for one batch on every node: what is read is still so when it is written, and two batches of one
    /// stream are taken one after the other.
    /// </summary>
    internal sealed class Turn(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid stream) : IAsyncDisposable
    {
        private NpgsqlCommand Command(string sql, params (string Name, object? Value)[] values)
        {
            NpgsqlCommand command = With(new NpgsqlCommand(sql, connection, transaction), values);
            command.Parameters.Add(new NpgsqlParameter("stream", stream));
            return command;
        }

        /// <summary>The tracks of these names that there are.</summary>
        public async Task<Dictionary<string, StreamTrack>> TracksAsync(IReadOnlyCollection<string> names, CancellationToken cancellation)
        {
            await using NpgsqlCommand command = Command("select track, state::text from stream_track where stream_id = @stream and track = any(@names)", ("names", names.ToArray()));
            return await ReadAsync(command, cancellation).ConfigureAwait(false);
        }

        /// <summary>The tracks last heard before a time, of which this alert has not been said.</summary>
        public async Task<Dictionary<string, StreamTrack>> SilentAsync(string alert, DateTimeOffset before, int most, CancellationToken cancellation)
        {
            await using NpgsqlCommand command = Command(
                """
                select track, state::text from stream_track
                where stream_id = @stream and heard_at < @before and coalesce(state #>> array['a', @alert, 'on'], 'false') <> 'true'
                order by heard_at limit @most
                """, ("before", before), ("alert", alert), ("most", most));
            return await ReadAsync(command, cancellation).ConfigureAwait(false);
        }

        private static async Task<Dictionary<string, StreamTrack>> ReadAsync(NpgsqlCommand command, CancellationToken cancellation)
        {
            Dictionary<string, StreamTrack> tracks = new(StringComparer.Ordinal);
            await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                tracks[r.GetString(0)] = StreamTrack.Read(r.GetString(1));
            }

            return tracks;
        }

        /// <summary>Writes tracks; <paramref name="heard"/> is when they were heard, or null to leave that as it was.</summary>
        public async Task WriteAsync(IEnumerable<KeyValuePair<string, StreamTrack>> tracks, DateTimeOffset? heard, CancellationToken cancellation)
        {
            KeyValuePair<string, StreamTrack>[] all = [.. tracks];

            if (all.Length == 0)
            {
                return;
            }

            await using NpgsqlCommand command = heard is { } at
                ? Command(
                    """
                    insert into stream_track (stream_id, track, heard_at, state) select @stream, t.track, @at, t.state::jsonb from unnest(@names, @states) as t(track, state)
                    on conflict (stream_id, track) do update set heard_at = excluded.heard_at, state = excluded.state
                    """, ("at", at), ("names", all.Select(t => t.Key).ToArray()), ("states", all.Select(t => t.Value.ToJson()).ToArray()))
                : Command(
                    "update stream_track s set state = t.state::jsonb from unnest(@names, @states) as t(track, state) where s.stream_id = @stream and s.track = t.track",
                    ("names", all.Select(t => t.Key).ToArray()), ("states", all.Select(t => t.Value.ToJson()).ToArray()));
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>Lists alerts, to be sent when their rule names an address.</summary>
        public async Task RaiseAsync(IReadOnlyList<StreamRaised> raised, CancellationToken cancellation)
        {
            if (raised.Count == 0)
            {
                return;
            }

            JsonArray rows = [.. raised.Select(r => (JsonNode)new JsonObject
            {
                ["name"] = r.Rule.Name,
                ["kind"] = r.Rule.When,
                ["track"] = r.Track,
                ["area"] = r.Area,
                ["observed"] = r.At is { } at && StreamExpression.Moment(at) is { } when ? when.ToString("O", CultureInfo.InvariantCulture) : null,
                ["detail"] = StreamAlerts.Detail(r),
                ["send"] = r.Rule.Webhook is not null,
            })];
            await using NpgsqlCommand command = Command(
                """
                insert into stream_alert (stream_id, name, kind, track, area, observed_at, detail, delivery, next_at)
                select @stream, r.name, r.kind, r.track, r.area, r.observed, r.detail, case when r.send then 'waiting' end, case when r.send then now() end
                from jsonb_to_recordset(@rows) as r(name text, kind text, track text, area text, observed timestamptz, detail jsonb, send boolean)
                """, ("rows", rows));
            await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>Keeps what was written.</summary>
        public Task CommitAsync(CancellationToken cancellation) => transaction.CommitAsync(cancellation);

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            try
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Takes a stream's turn on the site.</summary>
    public async Task<Turn> TurnAsync(Guid stream, CancellationToken cancellation)
    {
        NpgsqlConnection connection = await TenantDataSources.Route(root).OpenConnectionAsync(cancellation).ConfigureAwait(false);

        try
        {
            NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
            await using NpgsqlCommand take = new(StreamLatestWriter.LockSql, connection, transaction);
            take.Parameters.AddWithValue("key", "stream-rules:" + stream.ToString("N"));
            await take.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            return new Turn(connection, transaction, stream);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------------ alerts

    private static StreamAlertRow Alert(NpgsqlDataReader r) => new(
        r.GetInt64(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
        r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8), JsonNode.Parse(r.GetString(9)) as JsonObject ?? [],
        r.IsDBNull(10) ? null : r.GetString(10), r.GetInt32(11), r.IsDBNull(12) ? null : r.GetString(12));

    /// <summary>A stream's alerts, newest first.</summary>
    public async Task<List<StreamAlertRow>> AlertsAsync(Guid stream, long? before, int most, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"select {AlertColumns} from stream_alert where stream_id = @id and id < @before order by id desc limit @most",
            ("id", stream), ("before", before ?? long.MaxValue), ("most", most));
        return await AlertsAsync(command, cancellation).ConfigureAwait(false);
    }

    /// <summary>Claims alerts that are due to be sent, for two minutes, after which another node may.</summary>
    public async Task<List<StreamAlertRow>> DueAsync(int most, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            update stream_alert set attempts = attempts + 1, next_at = now() + interval '2 minutes'
            where id in (select id from stream_alert where delivery = 'waiting' and next_at <= now() order by next_at limit @most for update skip locked)
            returning {AlertColumns}
            """, ("most", most));
        return await AlertsAsync(command, cancellation).ConfigureAwait(false);
    }

    private static async Task<List<StreamAlertRow>> AlertsAsync(NpgsqlCommand command, CancellationToken cancellation)
    {
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<StreamAlertRow> rows = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            rows.Add(Alert(r));
        }

        return rows;
    }

    /// <summary>Records how a delivery went: sent, to be tried again at a time, or given up.</summary>
    public async Task DeliveredAsync(long id, string? error, DateTimeOffset? again, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "update stream_alert set delivery = @state, error = @error::text, next_at = @again::timestamptz where id = @id",
            ("id", id), ("state", error is null ? "sent" : again is null ? "failed" : "waiting"), ("error", error), ("again", again));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Deletes alerts past their age or their number, and tracks not heard for as long as any alert could wait for them.</summary>
    public async Task PruneAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            delete from stream_alert where raised_at < now() - @keep;
            delete from stream_alert a using (
                select stream_id, id, row_number() over (partition by stream_id order by id desc) as n from stream_alert) o
            where a.id = o.id and o.n > @most;
            delete from stream_track t using stream_rules r where r.stream_id = t.stream_id
                and t.heard_at < now() - greatest(interval '30 days', 2 * make_interval(mins => coalesce(
                    (select max((a ->> 'minutes')::float8) from jsonb_array_elements(coalesce(r.definition -> 'alerts', '[]'::jsonb)) a), 0)::int));
            """, ("keep", KeepAlerts), ("most", MostAlerts));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }
}
