using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;

namespace Graticula.Host;

/// <summary>
/// The datastore's size and who is filling it, measured at most once a minute — D-237.
/// </summary>
/// <remarks>
/// <para>
/// <b>Held, because the Operations screen asks every five seconds and the answer moves in
/// minutes.</b> The statement costs 37–81 ms on the development store plus 35–45 ms for the
/// database's own size (measured 2026-09-11), and it grows with the number of hosted tables. At
/// one sample per five seconds that is a query running against PostgreSQL for as long as
/// somebody leaves a tab open, to learn a number that changes when somebody uploads.
/// </para>
/// <para>
/// <b>The time it was measured travels with it</b>, so the report says how old it is rather
/// than letting a held figure pass for a live one — ADR-010 §6b's rule that cache state is
/// readable, applied to the one thing here that is a cache.
/// </para>
/// <para>
/// <b>One measurement at a time.</b> Two tabs opening Operations together would otherwise
/// both find the reading stale and both run the statement; the second waits and takes the
/// first one's answer.
/// </para>
/// </remarks>
public sealed class DatastoreUsageHold
{
    /// <summary>How long a reading is reused.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(60);

    /// <summary>How long a report waits for a new measurement before it says the one it has.</summary>
    /// <remarks>
    /// <b>The report is what the console draws its first page from.</b> On a store whose files were not in memory the
    /// statement took 13 seconds (measured 2026-12-28), and every page of the console was blank for as long.
    /// </remarks>
    public static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);

    private readonly object _gate = new();
    private readonly TimeProvider _clock;

    // A reference, so a reader outside the lock sees a whole reading or the previous one and
    // never half of each — which a two-field struct written under the lock could not promise.
    private volatile Reading? _last;
    private Task<Reading>? _measuring;

    /// <summary>Creates the hold on the system clock.</summary>
    public DatastoreUsageHold()
        : this(TimeProvider.System)
    {
    }

    /// <summary>Creates the hold on a given clock, which is how a test moves time.</summary>
    /// <param name="clock">The clock.</param>
    public DatastoreUsageHold(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        _clock = clock;
    }

    /// <summary>The most recent reading, measuring again when it is older than <see cref="Hold"/>.</summary>
    /// <param name="measure">
    /// How to measure — <see cref="IAdminCatalog.DatastoreUsageAsync"/> in the server. A
    /// function rather than the catalogue, so the hold can be tested without a catalogue's
    /// forty other members standing behind it. It is not cancelled by the request that asked first.
    /// </param>
    /// <param name="cancellationToken">Cancellation of the wait.</param>
    /// <returns>
    /// The reading and when it was taken. The one before it when the new one takes longer than <see cref="Patience"/>,
    /// and null when there is none before it.
    /// </returns>
    public async Task<Reading?> ReadAsync(
        Func<CancellationToken, Task<DatastoreUsage>> measure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(measure);

        if (Fresh(_last) is { } held)
        {
            return held;
        }

        Task<Reading> measuring;

        lock (_gate)
        {
            if (Fresh(_last) is { } meanwhile)
            {
                return meanwhile;
            }

            if (_measuring is not { IsCompleted: false })
            {
                _measuring = TakeAsync(measure);

                // Nobody may be waiting any more when it fails; the next caller measures again.
                _ = _measuring.ContinueWith(
                    static failed => _ = failed.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            measuring = _measuring;
        }

        try
        {
            return await measuring.WaitAsync(Patience, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!measuring.IsCompleted)
        {
            return _last;
        }
    }

    private async Task<Reading> TakeAsync(Func<CancellationToken, Task<DatastoreUsage>> measure)
    {
        DatastoreUsage usage = await measure(CancellationToken.None).ConfigureAwait(false);

        Reading taken = new(usage, _clock.GetUtcNow());
        _last = taken;

        return taken;
    }

    private Reading? Fresh(Reading? reading) =>
        reading is not null && _clock.GetUtcNow() - reading.At < Hold ? reading : null;

    /// <summary>One measurement.</summary>
    /// <param name="Usage">What it found.</param>
    /// <param name="At">When.</param>
    public sealed record Reading(DatastoreUsage Usage, DateTimeOffset At);
}
