using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Graticula.Host.Notebooks.Remote;

/// <summary>A machine that joined by address, or was asked to, as its row in <c>notebook_machine</c> says — ADR-397 §5.2.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">What the administrator called it.</param>
/// <param name="Joined">When it took its code, or null while it has not.</param>
/// <param name="CodeExpires">Until when a code that was made and not taken is good.</param>
/// <param name="Up">Whether it is connected to a server of this site.</param>
/// <param name="LastSeen">When it last was.</param>
/// <param name="Address">Where it connected from.</param>
/// <param name="Version">The build it runs.</param>
/// <param name="ConfiguredState">started, stopped or maintenance.</param>
/// <param name="Offer">What it offers.</param>
internal sealed record JoinedMachine(
    Guid Id, string Name, DateTimeOffset? Joined, DateTimeOffset? CodeExpires, bool Up, DateTimeOffset? LastSeen, string? Address, string? Version,
    string ConfiguredState, NotebookOffer? Offer);

/// <summary>
/// The machines that joined by address: their rows, and the connections of those that are connected to this server — ADR-397.
/// </summary>
internal sealed partial class NotebookLinks(NpgsqlDataSource store, JobSignal signal, ILogger<NotebookLinks> log)
{
    /// <summary>How long a code is good for.</summary>
    public static readonly TimeSpan CodeLives = TimeSpan.FromHours(1);

    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, NotebookLink> _links = new();

    [LoggerMessage(EventId = 2623, Level = LogLevel.Information, Message = "The machine for notebooks '{Name}' is connected from {Address}.")]
    private partial void Connected(string name, string address);

    [LoggerMessage(EventId = 2624, Level = LogLevel.Warning, Message = "The machine for notebooks '{Name}' is no longer connected; the notebooks it ran have ended.")]
    private partial void Gone(string name);

    [LoggerMessage(EventId = 2625, Level = LogLevel.Warning, Message = "The machine for notebooks '{Name}' could not be written to the store: {Reason}")]
    private partial void Unwritten(string name, string reason);

    /// <summary>Whether a joined machine is connected to this server.</summary>
    public bool Any => !_links.IsEmpty;

    /// <summary>A place on a connected machine, the one with the fewest notebooks first tried by name; null when none has one.</summary>
    public NotebookLink? Hold() => _links.Values.OrderBy(l => l.Held).ThenBy(l => l.Name, StringComparer.Ordinal).FirstOrDefault(l => l.TryHold());

    /// <summary>Whether any machine has joined, connected or not: notebooks are then run by machines for them alone.</summary>
    public async Task<bool> JoinedAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand any = store.CreateCommand("select exists (select 1 from notebook_machine where key_hash is not null)");
        return (bool)(await any.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<JoinedMachine>> ListAsync(CancellationToken cancellation)
    {
        List<JoinedMachine> machines = [];
        await using NpgsqlCommand read = store.CreateCommand(
            """
            select id, name, joined_at, code_expires, coalesce(last_seen > now() - @silence, false), last_seen, address, version, configured_state, offer
              from notebook_machine order by name
            """);
        read.Parameters.AddWithValue("silence", SiteNode.Silence);
        await using NpgsqlDataReader row = await read.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        DateTimeOffset? At(int i) => row.IsDBNull(i) ? null : row.GetFieldValue<DateTimeOffset>(i);
        string? Text(int i) => row.IsDBNull(i) ? null : row.GetString(i);

        while (await row.ReadAsync(cancellation).ConfigureAwait(false))
        {
            machines.Add(new JoinedMachine(
                row.GetGuid(0), row.GetString(1), At(2), At(3), row.GetBoolean(4), At(5), Text(6), Text(7), row.GetString(8),
                Text(9) is { } offer ? NotebookOffer.From(offer) : null));
        }

        return machines;
    }

    /// <summary>
    /// Makes a code for a machine: a new one, or one of this name that is not connected, which takes it in place of its key. Null when it is
    /// connected, or a server of the site has the name.
    /// </summary>
    /// <returns>The code, which is kept as a hash alone.</returns>
    public async Task<(string Code, DateTimeOffset Expires)?> InviteAsync(string name, CancellationToken cancellation)
    {
        string code = SessionToken.Generate();
        await using NpgsqlCommand write = store.CreateCommand(
            """
            insert into notebook_machine (id, name, code_hash, code_expires)
            select @id, @name, @hash, now() + @lives where not exists (select 1 from site_node where name = @name)
            on conflict (name) do update set code_hash = excluded.code_hash, code_expires = excluded.code_expires
             where notebook_machine.last_seen is null or notebook_machine.last_seen < now() - @silence
            returning code_expires
            """);
        write.Parameters.AddWithValue("id", Guid.NewGuid());
        write.Parameters.AddWithValue("name", name);
        write.Parameters.AddWithValue("hash", SessionToken.HashOf(code));
        write.Parameters.AddWithValue("lives", CodeLives);
        write.Parameters.AddWithValue("silence", SiteNode.Silence);
        await using NpgsqlDataReader row = await write.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await row.ReadAsync(cancellation).ConfigureAwait(false) ? (code, row.GetFieldValue<DateTimeOffset>(0)) : null;
    }

    /// <summary>Takes a code: the machine's id, name and key, or null when the code is not one that is good.</summary>
    public async Task<(Guid Id, string Name, string Key)?> JoinAsync(string code, CancellationToken cancellation)
    {
        string key = SessionToken.Generate();
        await using NpgsqlCommand take = store.CreateCommand(
            """
            update notebook_machine set key_hash = @key, joined_at = now(), code_hash = null, code_expires = null
             where code_hash = @code and code_expires > now()
            returning id, name
            """);
        take.Parameters.AddWithValue("key", SessionToken.HashOf(key));
        take.Parameters.AddWithValue("code", SessionToken.HashOf(code));
        await using NpgsqlDataReader row = await take.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await row.ReadAsync(cancellation).ConfigureAwait(false) ? (row.GetGuid(0), row.GetString(1), key) : null;
    }

    /// <summary>The name of the machine whose id and key these are, or null.</summary>
    public async Task<string?> KnownAsync(Guid id, string key, CancellationToken cancellation)
    {
        await using NpgsqlCommand read = store.CreateCommand("select name, key_hash from notebook_machine where id = @id and key_hash is not null");
        read.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader row = await read.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await row.ReadAsync(cancellation).ConfigureAwait(false)
            && CryptographicOperations.FixedTimeEquals(row.GetFieldValue<byte[]>(1), SessionToken.HashOf(key)) ? row.GetString(0) : null;
    }

    /// <summary>Sets a machine's state; false when there is none of this id.</summary>
    public async Task<string?> SetStateAsync(Guid id, string state, CancellationToken cancellation)
    {
        await using NpgsqlCommand set = store.CreateCommand("update notebook_machine set configured_state = @state where id = @id returning name");
        set.Parameters.AddWithValue("id", id);
        set.Parameters.AddWithValue("state", state);

        if (await set.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is not string name)
        {
            return null;
        }

        // Another server of the site that holds its connection reads it at its next beat.
        if (_links.TryGetValue(id, out NotebookLink? link))
        {
            link.State = state;
            signal.Wake(JobKind.Notebook);
        }

        return name;
    }

    /// <summary>Removes a machine: its key is good for nothing from now, and its connection is closed.</summary>
    public async Task<string?> RemoveAsync(Guid id, CancellationToken cancellation)
    {
        await using NpgsqlCommand remove = store.CreateCommand("delete from notebook_machine where id = @id returning name");
        remove.Parameters.AddWithValue("id", id);
        string? name = await remove.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as string;

        if (_links.TryGetValue(id, out NotebookLink? link))
        {
            link.Close();
        }

        return name;
    }

    /// <summary>Holds a machine's connection until it ends.</summary>
    public async Task ServeAsync(Guid id, string name, string address, string version, WebSocket socket, CancellationToken cancellation)
    {
        using CancellationTokenSource closing = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        using NotebookWire wire = new(socket, closing.Token);
        NotebookOffer? offer;

        using (CancellationTokenSource slow = CancellationTokenSource.CreateLinkedTokenSource(closing.Token))
        {
            // What it offers is the first thing it sends.
            slow.CancelAfter(TimeSpan.FromSeconds(30));
            await using CancellationTokenRegistration end = slow.Token.Register(socket.Abort);

            try
            {
                offer = await wire.ReceiveAsync().ConfigureAwait(false) is (NotebookFrame.Offer, _, var said)
                    ? NotebookOffer.From(System.Text.Encoding.UTF8.GetString(said)) : null;
            }
            catch (Exception broken) when (NotebookWire.IsGone(broken) || broken is System.IO.InvalidDataException)
            {
                return;
            }
        }

        if (offer is not { Packages: not null })
        {
            return;
        }

        NotebookLink link = new(id, name, wire, offer, closing);
        _links.AddOrUpdate(id, link, (_, old) =>
        {
            // It came back before the old connection was known to be dead.
            old.Close();
            return link;
        });

        Task beating = BeatAsync(link, address, version, closing.Token);
        Connected(name, address);

        try
        {
            await link.ReadAsync(() => signal.Wake(JobKind.Notebook)).ConfigureAwait(false);
        }
        finally
        {
            await closing.CancelAsync().ConfigureAwait(false);
            await beating.ConfigureAwait(false);

            if (_links.TryRemove(new KeyValuePair<Guid, NotebookLink>(id, link)))
            {
                Gone(name);
                await LeftAsync(link).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Every ten seconds: says that it is up and what it offers, and reads what an administrator set.</summary>
    private async Task BeatAsync(NotebookLink link, string address, string version, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await using NpgsqlCommand beat = store.CreateCommand(
                    """
                    update notebook_machine set last_seen = now(), address = @address, version = @version, offer = @offer
                     where id = @id and key_hash is not null returning configured_state
                    """);
                beat.Parameters.AddWithValue("id", link.Id);
                beat.Parameters.AddWithValue("address", address);
                beat.Parameters.AddWithValue("version", version);
                beat.Parameters.AddWithValue("offer", link.Offer.Json());

                if (await beat.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is not string state)
                {
                    // An administrator removed it at another server of the site.
                    link.Close();
                    return;
                }

                link.State = state;
                signal.Wake(JobKind.Notebook);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure) when (StoreOutage.Is(failure) || failure is InvalidOperationException or NpgsqlException)
            {
                Unwritten(link.Name, failure.Message);
            }

            try
            {
                await Task.Delay(Beat, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Shown down at once, not when its last beat is old.</summary>
    private async Task LeftAsync(NotebookLink link)
    {
        try
        {
            await using NpgsqlCommand left = store.CreateCommand("update notebook_machine set last_seen = now() - 2 * @silence where id = @id");
            left.Parameters.AddWithValue("id", link.Id);
            left.Parameters.AddWithValue("silence", SiteNode.Silence);
            await left.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failure) when (StoreOutage.Is(failure) || failure is InvalidOperationException or NpgsqlException)
        {
            Unwritten(link.Name, failure.Message);
        }
    }
}
