using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// Runs topology work in worker processes, and kills the ones that run too long.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q-97's answer, chosen by the project owner: a worker process with a
/// pre-flight.</b>
/// <see href="../../benchmarks/geometry-overlay/RESULTS.md">Measurement</see>
/// invalidated A-042 — a 6,408-vertex adversarial input cost 153 seconds and
/// 16.7 GB where a real 72,919-vertex national outline cost 312 ms and 17 MB —
/// and the run that produced that figure took the host into swap and killed the
/// Docker daemon. One unauthenticated request would have done it.
/// </para>
/// <para>
/// <b>Three bounds, and only two of them are real.</b> The pre-flight refuses
/// obviously explosive inputs and is <em>known</em> to leak: finding 16 measured
/// it under-predicting by fourteen times. The deadline is a bound because the
/// process is killed. The memory ceiling is a bound because the worker's GC is
/// given a hard limit it cannot exceed — it dies rather than the machine.
/// </para>
/// <para>
/// <b>A killed worker is not reused.</b> There is no way to know what a process
/// was in the middle of when it died, and a pool that returns a killed worker to
/// service is a pool that hands the next caller somebody else's half-written
/// response. Retire it and start another.
/// </para>
/// <para>
/// <b>It was <c>OverlayWorkerPool</c> and ran three operations.</b> On
/// 2026-08-15 the owner overturned the rule that kept the rest out — the server
/// bounds cost, it does not decide usefulness — and nine operations now come
/// through here. Nothing about the bounds changed, because the bounds were never
/// about which operation it was: a deadline that kills the process and a heap
/// limit the process cannot exceed hold for a buffer exactly as they hold for an
/// intersection.
/// </para>
/// <para>
/// <b>The pool is small on purpose.</b> Each worker may allocate up to its
/// ceiling, so the server's exposure is workers × ceiling and nothing else. Two
/// workers at 1 GB is a number an operator can reason about; a worker per
/// request is not.
/// </para>
/// </remarks>
internal sealed class GeometryWorkerPool : IGeometryEngine, IAsyncDisposable
{
    /// <summary>How long an overlay may run before its worker is killed.</summary>
    /// <remarks>
    /// <b>Ten seconds, and the shape of the measurements is why.</b> Every real
    /// case in the corpus finished inside 350 ms, and the smallest adversarial
    /// input that matters took 17 seconds. Ten leaves the real work thirty times
    /// its measured cost and still refuses the attack — and the cost of being
    /// wrong is a refusal, not a wrong answer.
    /// </remarks>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private readonly TimeSpan _deadline;
    private readonly TimeSpan? _wait;
    private readonly long _maximumCandidatePairs;

    /// <summary>Ticks of idleness after which a worker is disposed, or zero to keep it for ever.</summary>
    /// <remarks>
    /// <b>A long rather than a TimeSpan, and set from the request path.</b> The budget is stored on
    /// the service (migration 21) so an administrator can change it, and this pool has no route to
    /// the platform store — so the endpoint that has already read the service row hands the value
    /// over. Ticks because a <c>TimeSpan</c> assignment is not atomic on a 32-bit runtime and a torn
    /// read here would be a reaper working to half a number.
    /// </remarks>
    private long _idleTicks;

    /// <summary>The deadline this pool enforces when a request names none.</summary>
    /// <remarks>
    /// <b>Exposed so the service document reports what is enforced rather than what is compiled
    /// in.</b> Until 2026-08-17 the document printed <see cref="Deadline"/> — correct only while
    /// nothing could change it, and the day the deadline became a setting it would have become a
    /// document that states a number the server does not use. That is the same fault as a control
    /// displaying a figure it did not read, and it was worth two of today's defects.
    /// </remarks>
    public TimeSpan EnforcedDeadline => _deadline;

    /// <summary>The pre-flight threshold this pool enforces, zero meaning none.</summary>
    public long EnforcedPreflightPairs => _maximumCandidatePairs;

    /// <summary>The wait budget this pool enforces when a request names none.</summary>
    public TimeSpan EnforcedWait => _wait ?? _deadline;

    /// <summary>
    /// How long a worker may sit idle before it is disposed, or <see cref="TimeSpan.Zero"/> for
    /// never.
    /// </summary>
    /// <remarks>
    /// <b>Settable at runtime, unlike the per-request bounds, because it is not a property of a
    /// request.</b> The reaper reads it on each sweep, so a change takes effect on the next one.
    /// </remarks>
    public TimeSpan IdleBudget
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _idleTicks));
        set => Interlocked.Exchange(ref _idleTicks, value.Ticks);
    }

    /// <summary>
    /// The pre-flight threshold, in candidate segment pairs.
    /// </summary>
    /// <remarks>
    /// <b>Zero, meaning no pre-flight, since 2026-08-15.</b> The number below is
    /// why the old default was 100,000 and is kept because it is the reasoning
    /// behind <see cref="PreflightAbove"/>, which an operator can still choose.
    /// <b>Set above the real corpus and below the attack, which is the only
    /// honest way to place it.</b> The largest real case measured 48,066 pairs
    /// at 62 ms; the 200-teeth comb measured 131,049 at 3.4 seconds. 100,000
    /// admits every real case measured and turns the larger combs away before
    /// any arithmetic happens. It does <em>not</em> catch the 100-teeth comb at
    /// 33,129 pairs and 884 ms — finding 16 says nothing at this layer will —
    /// and that case is what the deadline is for.
    /// </remarks>
    public const long MaximumCandidatePairs = 0;

    /// <summary>
    /// The pre-flight threshold that was the default until 2026-08-15.
    /// </summary>
    /// <remarks>
    /// <b>Kept as a named constant rather than deleted, because an operator may
    /// still want it</b> — a deployment that would rather refuse a heavy request
    /// in 80 ms than spend ten seconds on it can pass this. It stopped being the
    /// default when the owner ruled that the server does not decide for the
    /// caller: the pre-flight was measured leaky (finding 16, under-predicting
    /// fourteenfold) and a filter that both leaks and turns real work away is
    /// the worst of the two options. The deadline and the heap limit are the
    /// bounds; this is a cost optimisation.
    /// </remarks>
    public const long PreflightAbove = 100_000;

    /// <summary>The heap a worker may not exceed.</summary>
    /// <remarks>
    /// Passed as <c>DOTNET_GCHeapHardLimit</c>, which the runtime enforces by
    /// throwing <see cref="OutOfMemoryException"/> rather than by asking the
    /// operating system for more. That is what turns "16.7 GB" into "this
    /// request failed".
    /// </remarks>
    public const long HeapLimitBytes = 1L << 30;

    /// <summary>
    /// The worker executable, in its own directory beside the server's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Beside the host rather than on the PATH or in configuration.</b> The
    /// two are built and shipped together and their versions have to match — the
    /// pipe protocol is private between them — so making the location
    /// configurable would create a way to pair mismatched builds and nothing
    /// else.
    /// </para>
    /// <para>
    /// <b>In its own subdirectory, and that was a bug before it was a
    /// decision.</b> Copying the executable alone next to the host left
    /// NetTopologySuite behind, and every overlay answered "Could not load file
    /// or assembly" — from inside the worker, where the host could only report
    /// it as an invalid request. The worker has its own dependency closure and
    /// needs somewhere to put it.
    /// </para>
    /// </remarks>
    public static string ExecutableBesideThisOne()
    {
        string name = OperatingSystem.IsWindows()
            ? "Graticula.Overlay.Worker.exe"
            : "Graticula.Overlay.Worker";

        return Path.Combine(AppContext.BaseDirectory, "overlay", name);
    }

    /// <summary>How many worker processes this pool has ever launched.</summary>
    /// <remarks>
    /// <b>Exposed for one test, and the test it replaced was counting the wrong
    /// thing.</b> "A worker is reused rather than launched per request" was
    /// asserted by counting processes named Graticula.Overlay.Worker on the
    /// whole machine — which also counts the ones belonging to the other test
    /// classes running in parallel, and to any server the developer happens to
    /// have running. It failed intermittently for a year of afternoons and was
    /// written off as flaky twice. A counter on the pool measures what the
    /// sentence actually claims.
    /// </remarks>
    internal int WorkersStarted => _started;

    private int _started;

    private readonly SemaphoreSlim _slots;
    private readonly ConcurrentBag<Worker> _idle = [];
    private readonly string _executable;
    private readonly ILogger _log;
    private readonly Timer _reaper;
    private bool _disposed;

    /// <summary>Creates a pool.</summary>
    /// <param name="executable">The worker executable.</param>
    /// <param name="workers">How many may run at once.</param>
    /// <param name="loggerFactory">For the kill record.</param>
    /// <param name="deadline">
    /// How long an overlay may run, or null for <see cref="Deadline"/>.
    /// <b>Overridable so the bound can be tested.</b> Proving that a deadline
    /// kills a worker needs an overlay that outlives it, and the cheapest
    /// adversarial input that outlives ten seconds also allocates gigabytes —
    /// so the test shortens the deadline instead of enlarging the input.
    /// </param>
    /// <param name="maximumCandidatePairs">
    /// The pre-flight threshold, or null for <see cref="MaximumCandidatePairs"/>.
    /// </param>
    /// <param name="wait">
    /// How long a request may queue for a free worker, or null for <paramref name="deadline"/>.
    /// <b>Its own budget since 2026-08-17</b>, from ArcGIS Server Manager's Pooling page, which
    /// the owner pointed at: waiting and working are separate boxes there and were one number here.
    /// </param>
    /// <param name="idle">
    /// How long a worker may sit unused before it is disposed, or null for
    /// <see cref="DefaultIdleBudget"/>. Zero keeps workers for ever, which is what this pool did
    /// until the same conversation.
    /// </param>
    public GeometryWorkerPool(
        string executable,
        int workers,
        ILoggerFactory loggerFactory,
        TimeSpan? deadline = null,
        long? maximumCandidatePairs = null,
        TimeSpan? wait = null,
        TimeSpan? idle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _executable = executable;
        _slots = new SemaphoreSlim(workers, workers);
        _log = loggerFactory.CreateLogger("overlay");
        _deadline = deadline ?? Deadline;
        _wait = wait;
        _maximumCandidatePairs = maximumCandidatePairs ?? MaximumCandidatePairs;
        IdleBudget = idle ?? DefaultIdleBudget;

        // <b>One timer, and it sweeps rather than schedules per worker.</b> A per-worker timer
        // would be one timer per process for a job that is cheap to do in a batch, and the
        // granularity nobody needs: reclaiming a process thirty seconds late costs nothing.
        _reaper = new Timer(
            static state => ((GeometryWorkerPool)state!).Reap(),
            this,
            SweepPeriod,
            SweepPeriod);
    }

    /// <summary>
    /// How long a worker may sit unused before it is disposed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Half an hour, taken from the reference and kept because the arithmetic agrees.</b>
    /// ArcGIS Server Manager's Pooling page has *the maximum time an idle instance can be kept
    /// running* at 1800 seconds; the owner supplied it and asked whether these were good examples.
    /// They are, and this one closed a real gap: workers went into a bag on return and came out
    /// again for ever, so a deployment that ran one overlay at nine in the morning held two worker
    /// processes until it was restarted.
    /// </para>
    /// <para>
    /// <b>The cost is one cold start, and it is 650 ms rather than the 60 ms this comment first
    /// claimed.</b> Measured after a real reclaim: the same trivial overlay took 674 ms
    /// end-to-end cold against 26 ms warm, of which the overlay itself was 112 ms and 1 ms — so
    /// most of it is process launch, runtime start and first-call JIT. The number was written
    /// before it was measured, which is the thing §3 exists to stop, and it was wrong by an order
    /// of magnitude.
    /// </para>
    /// <para>
    /// <b>Half an hour is the right trade at 650 ms, which is why the default did not change.</b>
    /// A deployment quiet for thirty minutes is not one whose next request is measured in
    /// milliseconds; against that, two processes each able to have grown to a 1 GB ceiling are
    /// memory nobody is getting back. <see cref="RentAsync"/> warms outside the caller's *deadline*
    /// — deliberately, because a cold start inside a ten-second budget was once a rare unexplained
    /// timeout — but it is still 650 ms of the caller's wall clock, and saying otherwise would be
    /// the same mistake twice.
    /// </para>
    /// </remarks>
    public static readonly TimeSpan DefaultIdleBudget = TimeSpan.FromMinutes(30);

    /// <summary>How often the reaper looks, which bounds how late a reclaim can be.</summary>
    private static readonly TimeSpan SweepPeriod = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Disposes workers that have been idle longer than <see cref="IdleBudget"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It takes from the bag and puts back what it keeps</b>, because a <c>ConcurrentBag</c>
    /// cannot be inspected without removing. Taking everything and returning the young ones is the
    /// only correct shape; the alternative — a lock around the bag — would put a lock on the hot
    /// path to serve the cold one.
    /// </para>
    /// <para>
    /// <b>A worker rented right now is not in the bag</b>, so this cannot reclaim one that is
    /// working. That is the property that makes a sweep safe without coordinating with
    /// <see cref="ComputeAsync"/> at all.
    /// </para>
    /// </remarks>
    /// <summary>Runs one sweep and reports how many workers it disposed.</summary>
    /// <returns>How many were reclaimed.</returns>
    /// <remarks>
    /// <b>Internal rather than private, so a test can drive the sweep instead of waiting for it.</b>
    /// The alternative is a thirty-second test, and a test that sleeps for the period under test is
    /// a test nobody runs. The timer calls the same method.
    /// </remarks>
    internal int ReapForTest() => Reap();

    private int Reap()
    {
        TimeSpan budget = IdleBudget;

        if (budget <= TimeSpan.Zero || _disposed)
        {
            return 0;
        }

        List<Worker> keep = [];
        int reclaimed = 0;

        while (_idle.TryTake(out Worker? worker))
        {
            if (worker.Healthy && DateTimeOffset.UtcNow - worker.IdleSince < budget)
            {
                keep.Add(worker);
                continue;
            }

            worker.Dispose();
            reclaimed++;
        }

        foreach (Worker worker in keep)
        {
            _idle.Add(worker);
        }

        if (reclaimed > 0)
        {
            Log.OverlayWorkersReclaimed(_log, reclaimed, (long)budget.TotalSeconds, null);
        }

        return reclaimed;
    }

    /// <summary>Whether the worker executable is where it should be.</summary>
    /// <remarks>
    /// Checked once at startup rather than on the first request, so a packaging
    /// mistake is a line in the log at boot instead of a 503 the first time
    /// somebody uses the feature.
    /// </remarks>
    public bool Available => SiblingProcess.Installed(_executable);

    /// <inheritdoc/>
    public async Task<EngineResult> ComputeAsync(
        EngineRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request.Left);
        ArgumentNullException.ThrowIfNull(request.Right);

        // <b>The request's bound if it named one, otherwise this pool's.</b> Added 2026-08-17 so
        // an administrator can set the timeout through the admin API: the deadline is applied per
        // operation, so nothing about the pool has to be rebuilt for a new value to take effect —
        // which is the answer to *"neden ben max timeout süresi tanımlayamıyorum?"* and the
        // correction to the claim that live reconfiguration was needed for it.
        TimeSpan deadline = request.Deadline ?? _deadline;
        long preflight = request.PreflightPairs ?? _maximumCandidatePairs;

        if (!Available)
        {
            return new EngineResult(
                [],
                EngineRefusal.Unavailable,
                $"The geometry worker is not installed at '{_executable}', and neither is the "
                + $"portable '{Path.GetFileName(SiblingProcess.Portable(_executable))}' beside "
                + "it. These operations run in a separate process so they can be killed on a "
                + "deadline (Q-97), and without it they are not offered.",
                0,
                0);
        }

        // <b>Its own budget since 2026-08-17, and it used to be the work's deadline.</b> The
        // comment here already argued for the split — a caller queued behind two long overlays
        // should be told the server is busy rather than left holding a connection — and then used
        // one number for both. ArcGIS Server Manager's Pooling page keeps them apart, with
        // *the maximum time a client can use a service* and *the maximum time a client will wait
        // to get* one as separate boxes; the owner pointed at it, and the shape is right.
        TimeSpan wait = request.Wait ?? _wait ?? deadline;

        if (!await _slots.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            return new EngineResult(
                [],
                EngineRefusal.Unavailable,
                $"Every geometry worker is busy and this request waited {wait.TotalSeconds:0} "
                + "seconds for one. This work runs in a small pool of processes so that its "
                + "memory cost is bounded; try again shortly. The wait and the work have separate "
                + "budgets — this one ran out of patience, not out of time.",
                0,
                0);
        }

        Worker? worker = null;

        try
        {
            worker = await RentAsync(cancellationToken).ConfigureAwait(false);

            return await worker
                .ComputeAsync(request, deadline, preflight, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (worker is not null)
            {
                if (worker.Healthy)
                {
                    worker.IdleSince = DateTimeOffset.UtcNow;
                    _idle.Add(worker);
                }
                else
                {
                    // Killed, crashed, or out of memory. Whatever it was doing,
                    // it is not a process to hand to the next caller.
                    worker.Dispose();
                }
            }

            _slots.Release();
        }
    }

    /// <summary>
    /// An idle worker, or a new one that has already been warmed.
    /// </summary>
    /// <remarks>
    /// <b>Warmed outside the deadline, because the deadline bounds the overlay
    /// and not the runtime's start-up.</b> Found by a test: after a worker was
    /// killed, the very next request — a trivial two-square intersection — also
    /// hit its deadline, because it was paying for a cold process launch inside
    /// its own budget. At the production deadline of ten seconds that is
    /// invisible; it would have surfaced as a rare, unexplained timeout after
    /// every kill, which is the worst way for it to surface.
    /// </remarks>
    private async Task<Worker> RentAsync(CancellationToken cancellationToken)
    {
        while (_idle.TryTake(out Worker? idle))
        {
            if (idle.Healthy)
            {
                return idle;
            }

            idle.Dispose();
        }

        Worker started = Worker.Start(_executable, _log);

        Interlocked.Increment(ref _started);

        await started.WarmUpAsync(cancellationToken).ConfigureAwait(false);

        return started;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _reaper.DisposeAsync().ConfigureAwait(false);


        while (_idle.TryTake(out Worker? worker))
        {
            worker.Dispose();
        }

        _slots.Dispose();
        await ValueTask.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>One worker process and the pipe to it.</summary>
    private sealed class Worker : IDisposable
    {
        private readonly Process _process;
        private readonly ILogger _log;
        private readonly byte[] _header = new byte[4];
        private bool _broken;

        private Worker(Process process, ILogger log)
        {
            _process = process;
            _log = log;
        }

        public bool Healthy => !_broken && !_process.HasExited;

        /// <summary>When this worker was last returned to the pool.</summary>
        /// <remarks>
        /// Set on return rather than on rent, because *idle since* is the question the reaper asks
        /// and a worker that has never been returned is not in the bag to be asked about.
        /// </remarks>
        public DateTimeOffset IdleSince { get; set; } = DateTimeOffset.UtcNow;

        public static Worker Start(string executable, ILogger log)
        {
            // <b>D-235: the image has no apphost to launch, only the portable assembly.</b>
            // `SiblingProcess` answers with whichever is there; a null here means neither, and
            // `Available` has already been asked by every caller that could reach this.
            ProcessStartInfo start = SiblingProcess.StartInfo(executable)
                ?? throw new InvalidOperationException(
                    $"The geometry worker is not installed at '{executable}'.");

            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;

            // Left attached, so a stack trace from the worker reaches the
            // server's own stderr instead of vanishing.
            start.RedirectStandardError = false;
            start.UseShellExecute = false;
            start.CreateNoWindow = true;

            // <b>The memory bound, and it is the runtime's rather than ours.</b>
            // GCHeapHardLimit makes the worker throw OutOfMemoryException at the
            // ceiling instead of asking the operating system for more — which is
            // what stops one request taking the machine into swap.
            start.Environment["DOTNET_GCHeapHardLimit"] =
                HeapLimitBytes.ToString("X", CultureInfo.InvariantCulture);

            // Workstation, non-concurrent: a background GC thread per worker is
            // cost with nothing to buy, and server GC would size itself to the
            // machine rather than to the ceiling.
            start.Environment["DOTNET_gcServer"] = "0";
            start.Environment["DOTNET_gcConcurrent"] = "0";

            Process process = Process.Start(start)
                ?? throw new InvalidOperationException(
                    $"The overlay worker at '{executable}' did not start.");

            return new Worker(process, log);
        }

        /// <summary>
        /// How long a newly launched worker has to become responsive.
        /// </summary>
        /// <remarks>
        /// Generous, because it covers process creation and runtime start-up on
        /// a machine that may be busy — and because exceeding it is a broken
        /// installation rather than an expensive request, so a long wait costs
        /// nothing in the case that matters.
        /// </remarks>
        private static readonly TimeSpan StartUp = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Sends one trivial request, so the first real one is not timed
        /// against a cold runtime.
        /// </summary>
        /// <remarks>
        /// An empty request, which the worker answers <c>Invalid</c> — the reply
        /// is not the point, the round trip is. It proves the pipe works and
        /// that the runtime has started before any deadline begins.
        /// </remarks>
        public async Task WarmUpAsync(CancellationToken cancellationToken)
        {
            try
            {
                await ComputeAsync(
                    new EngineRequest(EngineOperation.Union, [], [], 0),
                    StartUp,
                    long.MaxValue,
                    cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A worker that cannot answer a trivial request is broken, and
                // ComputeAsync has already marked it so. The caller finds out
                // when its own request fails, with a message about the real
                // request rather than about a warm-up it never made.
            }
        }

        public async Task<EngineResult> ComputeAsync(
            EngineRequest work,
            TimeSpan deadline,
            long maximumCandidatePairs,
            CancellationToken cancellationToken)
        {
            Stopwatch clock = Stopwatch.StartNew();

            byte[] request = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Operation = work.Operation.ToString(),
                Left = Encode(work.Left),
                Right = Encode(work.Right),
                Srid = work.Srid,
                MaximumCandidatePairs = maximumCandidatePairs,
                Distance = work.Distance,
                Pattern = work.Pattern,
                UnionResults = work.UnionResults,
                Selves = work.Selves,
            });

            using CancellationTokenSource timer =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            timer.CancelAfter(deadline);

            try
            {
                BinaryPrimitives.WriteInt32LittleEndian(_header, request.Length);

                await _process.StandardInput.BaseStream
                    .WriteAsync(_header, timer.Token).ConfigureAwait(false);

                await _process.StandardInput.BaseStream
                    .WriteAsync(request, timer.Token).ConfigureAwait(false);

                await _process.StandardInput.BaseStream.FlushAsync(timer.Token)
                    .ConfigureAwait(false);

                byte[] response = await ReadFrameAsync(timer.Token).ConfigureAwait(false);

                Reply reply = JsonSerializer.Deserialize<Reply>(response)
                    ?? throw new InvalidDataException("The worker replied with null.");

                if (!reply.Healthy)
                {
                    // OutOfMemory leaves the worker's heap in an unknown state,
                    // so it is retired even though it answered.
                    _broken = reply.Refusal == "OutOfMemory";
                }

                return reply.ToResult(clock.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // <b>The deadline, and this is the only line that is a bound.</b>
                // Killing the process is what stops the work; everything else in
                // this class is bookkeeping around that fact.
                Kill();

                Log.OverlayKilled(_log, (long)deadline.TotalMilliseconds, null);

                return new EngineResult(
                    [],
                    EngineRefusal.Deadline,
                    $"'{work.Operation}' ran longer than {deadline.TotalSeconds:0.##} seconds and "
                    + "was stopped. Topological cost grows with the number of edge crossings "
                    + "rather than with the size of the input, so a small pair of shapes can be "
                    + "an expensive one — see benchmarks/geometry-overlay. Reduce the inputs, or "
                    + "send fewer of them at once.",
                    0,
                    clock.ElapsedMilliseconds);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException)
            {
                Kill();

                return new EngineResult(
                    [],
                    EngineRefusal.Unavailable,
                    "The geometry worker stopped responding. The request was not completed.",
                    0,
                    clock.ElapsedMilliseconds);
            }
        }

        private async Task<byte[]> ReadFrameAsync(CancellationToken cancellationToken)
        {
            await ReadExactlyAsync(_header, cancellationToken).ConfigureAwait(false);

            int length = BinaryPrimitives.ReadInt32LittleEndian(_header);

            if (length is < 0 or > 256 * 1024 * 1024)
            {
                throw new InvalidDataException($"The worker announced a {length}-byte frame.");
            }

            byte[] frame = new byte[length];

            await ReadExactlyAsync(frame, cancellationToken).ConfigureAwait(false);

            return frame;
        }

        private async Task ReadExactlyAsync(byte[] destination, CancellationToken cancellationToken)
        {
            int filled = 0;

            while (filled < destination.Length)
            {
                int read = await _process.StandardOutput.BaseStream
                    .ReadAsync(destination.AsMemory(filled), cancellationToken)
                    .ConfigureAwait(false);

                if (read == 0)
                {
                    throw new IOException("The overlay worker closed its output.");
                }

                filled += read;
            }
        }

        private void Kill()
        {
            _broken = true;

            try
            {
                if (!_process.HasExited)
                {
                    // <b>Not entireProcessTree.</b> That overload enumerates
                    // every process on the machine to find descendants, which
                    // allocates enough to matter — under a parallel test run it
                    // threw OutOfMemoryException from inside the kill, which is
                    // a memorable way to learn that a safety mechanism can be
                    // the thing that fails. The worker spawns nothing, so there
                    // is no tree to walk.
                    _process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
                // Already gone, which is the outcome being asked for.
            }
        }

        public void Dispose()
        {
            Kill();
            _process.Dispose();
        }

        private static string[] Encode(IReadOnlyList<Geometry> geometries)
        {
            string[] encoded = new string[geometries.Count];

            for (int i = 0; i < geometries.Count; i++)
            {
                encoded[i] = Convert.ToBase64String(WkbWriter.ToArray(geometries[i]));
            }

            return encoded;
        }

        private sealed class Reply
        {
            public List<string> Geometries { get; set; } = [];

            public string Refusal { get; set; } = string.Empty;

            public string? Message { get; set; }

            public long CandidatePairs { get; set; }

            public long Milliseconds { get; set; }

            public double? Scalar { get; set; }

            public string? Matrix { get; set; }

            public List<int[]>? Pairs { get; set; }

            public List<int>? Indexes { get; set; }

            public List<string>? Words { get; set; }

            public bool Healthy => Refusal.Length == 0 || Refusal == "TooLarge";

            public EngineResult ToResult(long elapsed)
            {
                List<Geometry> geometries = [];

                foreach (string wkb in Geometries)
                {
                    geometries.Add(WkbReader.Read(Convert.FromBase64String(wkb)));
                }

                EngineRefusal refusal = Refusal switch
                {
                    "" => EngineRefusal.None,
                    "TooLarge" => EngineRefusal.TooLarge,
                    "OutOfMemory" => EngineRefusal.OutOfMemory,
                    _ => EngineRefusal.Invalid,
                };

                return new EngineResult(geometries, refusal, Message, CandidatePairs, elapsed)
                {
                    Scalar = Scalar,
                    Matrix = Matrix,
                    Pairs = Pairs,
                    Indexes = Indexes,
                    Words = Words,
                };
            }
        }
    }
}
