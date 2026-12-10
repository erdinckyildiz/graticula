using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>
/// The newest timeline this process has seen for each PostgreSQL system, and the refusal of a primary below it —
/// ADR-319 §5.3. A promotion starts a new timeline, so a returned old primary is a primary on an older one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Checked on every physical connection a multi-host pool opens</b> (<see cref="StoreHosts.Build"/>), in one round trip:
/// whether the server is in recovery, its system identifier, and the timeline of its current WAL position. A standby is
/// let through — Npgsql's own target check turns it away from a read-write pool. A primary below the newest timeline
/// is refused with <see cref="StalePrimaryException"/>, and Npgsql then tries the next host (measured 2026-11-23).
/// </para>
/// <para>
/// <b>Remembered across a restart</b> in the file <see cref="Load"/> names, under the node's state path, so a node that
/// restarts while the old primary is back and unfenced still refuses it.
/// </para>
/// <para>
/// <b>And kept for the site</b> in the file <see cref="LoadShared"/> names, under the site's shared server directories
/// (ADR-012 phase 1), where a node that has never run — or whose state path was wiped — reads the newest timeline any node
/// of the site has seen, without the store (D-496). Every node writes it when it raises, merged with what is there, so
/// two nodes writing at once leave the higher of the two.
/// </para>
/// </remarks>
public static class StoreEpoch
{
    private const string Ask =
        "select pg_is_in_recovery(), (select system_identifier from pg_control_system()), "
        + "case when pg_is_in_recovery() then 0 "
        + "else ('x' || substr(pg_walfile_name(pg_current_wal_lsn()), 1, 8))::bit(32)::int end";

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Suspects = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<long, int> _newest = [];
    private static string? _file;
    private static string? _shared;

    private static int _witness; // 0: not asked; 1: waiting for every named host to answer; 2: they have
    private static bool _witnessForRestart; // D-564: the wait began because the primary restarted unseen, not for amnesia
    private static Dictionary<long, (int Timeline, DateTimeOffset Started)> _primaries = [];
    private static string? _primariesFile;

    /// <summary>
    /// D-496, a site without shared server directories: a serving node that remembers no timeline at all cannot tell a
    /// returned old primary from the current one while the other host is out of reach — both are, to it, the only
    /// primary it can see. Called once before it serves; from then until <see cref="Witnessed"/>, every primary is
    /// refused. A node that remembers a timeline, or a command run beside the site, is never asked this.
    /// </summary>
    /// <returns>True when this call began the wait — the process remembers nothing and had not been asked before.</returns>
    public static bool RequireWitness()
    {
        lock (Gate)
        {
            if (_newest.Count > 0 || _witness != 0)
            {
                return false;
            }

            _witness = 1;
            return true;
        }
    }

    /// <summary>
    /// D-564: a node that remembers a timeline, and finds the primary on it restarted since this node last saw it while some
    /// host the store names is out of reach, cannot tell whether a failover happened while it was away — the primary may be
    /// an old one that crashed, was replaced, and came back read-write. From this call until <see cref="Witnessed"/>,
    /// every primary is refused, as for a node that remembers nothing (<see cref="RequireWitness"/>).
    /// </summary>
    /// <returns>True when this call began the wait.</returns>
    public static bool RequireWitnessForRestart()
    {
        lock (Gate)
        {
            if (_witness != 0)
            {
                return false;
            }

            _witness = 1;
            _witnessForRestart = true;
            return true;
        }
    }

    /// <summary>
    /// Whether the primary of <paramref name="system"/> on <paramref name="timeline"/> started at another moment than the
    /// one this node remembers seeing — it restarted while this node was not watching (D-564). False when this node
    /// remembers no start for that system and timeline: a node that ran before the start was kept, or a newer timeline.
    /// </summary>
    /// <param name="system">The system identifier.</param>
    /// <param name="timeline">The primary's timeline.</param>
    /// <param name="started">Its <c>pg_postmaster_start_time()</c>.</param>
    /// <returns>True when it restarted unseen.</returns>
    public static bool RestartedUnseen(long system, int timeline, DateTimeOffset started)
    {
        lock (Gate)
        {
            return _primaries.TryGetValue(system, out (int Timeline, DateTimeOffset Started) seen)
                && seen.Timeline == timeline
                && seen.Started != started;
        }
    }

    /// <summary>
    /// Remembers the start of the primary a node writes to — the newest timeline's, unfenced — so that a restart of it
    /// while the node is down is seen when the node starts (<see cref="RestartedUnseen"/>). Not while waiting for a
    /// witness: a node restarted again during that wait must still see the restart it has not resolved.
    /// </summary>
    /// <param name="system">The system identifier.</param>
    /// <param name="timeline">The primary's timeline.</param>
    /// <param name="started">Its <c>pg_postmaster_start_time()</c>.</param>
    public static void SeenPrimary(long system, int timeline, DateTimeOffset started)
    {
        lock (Gate)
        {
            if (_witness == 1 || timeline != _newest.GetValueOrDefault(system)
                || (_primaries.TryGetValue(system, out (int Timeline, DateTimeOffset Started) seen)
                    && seen.Timeline == timeline && seen.Started == started))
            {
                return;
            }

            _primaries[system] = (timeline, started);
            WritePrimaries();
        }
    }

    /// <summary>
    /// Every host the store names answered one round of probes — so whatever timelines exist have been seen
    /// (<see cref="Observe"/>) and any primary below the newest fenced — and primaries are judged by timeline alone again.
    /// </summary>
    /// <returns>True when this ended a wait.</returns>
    public static bool Witnessed() => Interlocked.CompareExchange(ref _witness, 2, 1) == 1;

    /// <summary>Whether this node is waiting to reach every host before it writes to any (<see cref="RequireWitness"/>).</summary>
    public static bool AwaitingWitness => Volatile.Read(ref _witness) == 1;

    /// <summary>Said when a connection is refused, so the host can log it; null in a process that does not listen.</summary>
    public static Action<string>? Refused { get; set; }

    /// <summary>Said when a newer timeline is seen, so the host can log it.</summary>
    public static Action<long, int>? Raised { get; set; }

    /// <summary>Reads the remembered timelines from <paramref name="path"/> and writes there from now on.</summary>
    /// <param name="path">The file, under the node's state path.</param>
    public static void Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        lock (Gate)
        {
            _file = path;
            Merge(Read(path));

            // D-564: beside it, and only in the node's own state — the start a node saw is its own observation.
            _primariesFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, PrimariesFileName);
            _primaries = ReadPrimaries(_primariesFile);
        }
    }

    /// <summary>The file, beside <see cref="Load"/>'s, that keeps the start of the primary this node last wrote to.</summary>
    public const string PrimariesFileName = "store-primary.json";

    private static Dictionary<long, (int Timeline, DateTimeOffset Started)> ReadPrimaries(string path)
    {
        Dictionary<long, (int, DateTimeOffset)> read = [];

        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize<Dictionary<string, PrimarySeen>>(File.ReadAllText(path)) is { } stored)
            {
                foreach ((string system, PrimarySeen seen) in stored)
                {
                    read[long.Parse(system, CultureInfo.InvariantCulture)] = (seen.Timeline, seen.Started);
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or OverflowException
                                      or UnauthorizedAccessException)
        {
            // Unreadable, it remembers no start, which is how every node was before D-564.
        }

        return read;
    }

    private static void WritePrimaries()
    {
        if (_primariesFile is null)
        {
            return;
        }

        Dictionary<string, PrimarySeen> written = [];
        foreach ((long system, (int timeline, DateTimeOffset started)) in _primaries)
        {
            written[system.ToString(CultureInfo.InvariantCulture)] = new PrimarySeen(timeline, started);
        }

        WriteAtomically(_primariesFile, JsonSerializer.Serialize(written));
    }

    /// <summary>A primary's timeline and the moment its server started, as a node last saw them.</summary>
    /// <param name="Timeline">The timeline.</param>
    /// <param name="Started">Its <c>pg_postmaster_start_time()</c>.</param>
    private sealed record PrimarySeen(int Timeline, DateTimeOffset Started);

    /// <summary>
    /// Reads the site's remembered timelines from <paramref name="path"/>, in the shared server directories, and writes
    /// there too from now on (D-496). Call after <see cref="Load"/>; either may be the only one.
    /// </summary>
    /// <param name="path">The file, under the site's shared server directories.</param>
    public static void LoadShared(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        lock (Gate)
        {
            _shared = path;
            Dictionary<long, int> before = new(_newest);
            Merge(Read(path));

            // What this node knew and the site's file did not — a node that ran before the directories were shared —
            // goes there now, so the next new node reads it.
            if (before.Count > 0)
            {
                Write(path);
            }
        }
    }

    private static Dictionary<long, int> Read(string path)
    {
        Dictionary<long, int> read = [];

        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path)) is { } stored)
            {
                foreach ((string system, int timeline) in stored)
                {
                    read[long.Parse(system, CultureInfo.InvariantCulture)] = timeline;
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or OverflowException
                                      or UnauthorizedAccessException)
        {
            // An unreadable file remembers nothing, which is D-496's case and no worse.
        }

        return read;
    }

    private static void Merge(Dictionary<long, int> read)
    {
        foreach ((long system, int timeline) in read)
        {
            _newest[system] = Math.Max(_newest.GetValueOrDefault(system), timeline);
        }
    }

    /// <summary>The newest timeline seen for a system, or 0.</summary>
    /// <param name="system">The system identifier.</param>
    /// <returns>The timeline.</returns>
    public static int Newest(long system)
    {
        lock (Gate)
        {
            return _newest.GetValueOrDefault(system);
        }
    }

    /// <summary>Every system's newest timeline, for the store's report.</summary>
    /// <returns>A copy.</returns>
    public static IReadOnlyDictionary<long, int> All()
    {
        lock (Gate)
        {
            return new Dictionary<long, int>(_newest);
        }
    }

    /// <summary>Records a primary's timeline; raises and remembers the newest.</summary>
    /// <param name="system">The system identifier.</param>
    /// <param name="timeline">The timeline.</param>
    /// <returns>True when it was newer than any seen.</returns>
    public static bool Observe(long system, int timeline)
    {
        lock (Gate)
        {
            if (timeline <= _newest.GetValueOrDefault(system))
            {
                return false;
            }

            _newest[system] = timeline;
            Save();
        }

        Raised?.Invoke(system, timeline);
        return true;
    }

    /// <summary>
    /// ADR-319 §5.4: a host this node has voted down is refused for <paramref name="hold"/>, even if it answers again,
    /// so the node cannot write to it in the window before it learns of a promotion.
    /// </summary>
    /// <param name="address">The host, as <see cref="StoreHosts.Address"/> names it.</param>
    /// <param name="hold">How long.</param>
    public static void Suspect(string address, TimeSpan hold)
    {
        DateTimeOffset until = DateTimeOffset.UtcNow + hold;
        Suspects.AddOrUpdate(address, until, (_, was) => was > until ? was : until);
    }

    /// <summary>Lifts a suspicion — the host was promoted, or the hold lapsed with no promotion.</summary>
    /// <param name="address">The host.</param>
    public static void Clear(string address) => Suspects.TryRemove(address, out _);

    /// <summary>Whether a host is suspect now.</summary>
    /// <param name="address">The host.</param>
    /// <returns>True while held.</returns>
    public static bool IsSuspect(string address) =>
        Suspects.TryGetValue(address, out DateTimeOffset until) && until > DateTimeOffset.UtcNow;

    /// <summary>The physical connection check, for a synchronous open.</summary>
    /// <param name="connection">The connection just opened.</param>
    public static void Check(NpgsqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Suspected(connection);

        using NpgsqlCommand ask = new(Ask, connection);
        using NpgsqlDataReader read = ask.ExecuteReader();
        read.Read();
        Judge(connection, read.GetBoolean(0), read.GetInt64(1), read.GetInt32(2));
    }

    /// <summary>The physical connection check, for an asynchronous open.</summary>
    /// <param name="connection">The connection just opened.</param>
    /// <returns>When checked.</returns>
    public static async Task CheckAsync(NpgsqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Suspected(connection);

        await using NpgsqlCommand ask = new(Ask, connection);
        await using NpgsqlDataReader read = await ask.ExecuteReaderAsync().ConfigureAwait(false);
        await read.ReadAsync().ConfigureAwait(false);
        Judge(connection, read.GetBoolean(0), read.GetInt64(1), read.GetInt32(2));
    }

    private static void Suspected(NpgsqlConnection connection)
    {
        string address = StoreHosts.Address(connection.Host ?? "localhost", connection.Port);

        if (IsSuspect(address))
        {
            string said = $"The platform store at {address} is held out: this node voted that it could not reach it, and a "
                + "standby may be being promoted (ADR-319 §5.4).";
            Refused?.Invoke(said);
            throw new StalePrimaryException(said);
        }
    }

    private static void Judge(NpgsqlConnection connection, bool recovering, long system, int timeline)
    {
        if (recovering)
        {
            return;
        }

        if (AwaitingWitness)
        {
            string said = "The platform store at " + StoreHosts.Address(connection.Host ?? "localhost", connection.Port)
                + (Volatile.Read(ref _witnessForRestart)
                    ? " is a primary that has restarted since this node last wrote to it, and this node has not yet reached "
                        + "every host the store names: a failover may have happened while it was down, so it cannot tell the "
                        + "current primary from an old one that has come back, and writes to neither until it reaches them all "
                        + "(ADR-319 §5.3, D-564). "
                    : " is a primary, and this node remembers no timeline of the store and has not yet reached every host it "
                        + "names: it cannot tell the current primary from an old one that has come back, so it writes to neither "
                        + "until it reaches them all (ADR-319 §5.3, D-496). ")
                + "Start the standby, or name only the primary in "
                + "Graticula:PlatformStore while the standby does not exist.";
            Refused?.Invoke(said);
            throw new StalePrimaryException(said);
        }

        int newest = Newest(system);

        if (timeline < newest)
        {
            string said = "The platform store at " + StoreHosts.Address(connection.Host ?? "localhost", connection.Port)
                + " is a primary on timeline " + timeline.ToString(CultureInfo.InvariantCulture) + ", and this node has seen timeline "
                + newest.ToString(CultureInfo.InvariantCulture) + ": it is an old primary that has come back, and nothing is "
                + "written to it (ADR-319 §5.3). Rewind it and start it as the standby (deployment.md §1.6).";
            Refused?.Invoke(said);
            throw new StalePrimaryException(said);
        }

        Observe(system, timeline);
    }

    private static void Save()
    {
        // Another node may have raised the site's further since this one read it: what is there is merged, never lowered.
        if (_shared is not null)
        {
            Merge(Read(_shared));
        }

        if (_file is not null)
        {
            Write(_file);
        }

        if (_shared is not null)
        {
            Write(_shared);
        }
    }

    private static void Write(string file)
    {
        Dictionary<string, int> written = [];
        foreach ((long system, int timeline) in _newest)
        {
            written[system.ToString(CultureInfo.InvariantCulture)] = timeline;
        }

        WriteAtomically(file, JsonSerializer.Serialize(written));
    }

    private static void WriteAtomically(string file, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);

            // A name of this process's own: on the shared directories another node may be writing beside it.
            string temporary = string.Create(
                CultureInfo.InvariantCulture, $"{file}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temporary, json);
                File.Move(temporary, file, overwrite: true);
            }
            finally
            {
                // Gone after a move; left behind by a failed one, which on the shared directories nobody else would clear.
                File.Delete(temporary);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept in memory still; the next raise tries again.
        }
    }

    /// <summary>A primary refused because it is older than the newest seen, or held out by this node's own vote.</summary>
    public sealed class StalePrimaryException : NpgsqlException
    {
        /// <summary>Creates the refusal.</summary>
        /// <param name="message">What it says.</param>
        public StalePrimaryException(string message)
            : base(message)
        {
        }

        /// <summary>Creates the refusal.</summary>
        public StalePrimaryException()
        {
        }

        /// <summary>Creates the refusal.</summary>
        /// <param name="message">What it says.</param>
        /// <param name="inner">What it wraps.</param>
        public StalePrimaryException(string message, Exception inner)
            : base(message, inner)
        {
        }
    }
}
