using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Geometries;

/// <summary>What the engine is being asked to compute.</summary>
/// <remarks>
/// <b>This enum was <c>OverlayOperation</c> and had three members.</b> It grew on
/// 2026-08-15, when the project owner overturned the rule that decided which
/// operations this server offers — see <see cref="IGeometryEngine"/>. Overlay is
/// now one thing the engine does rather than the only one, which is why the type
/// no longer carries that name.
/// </remarks>
public enum EngineOperation
{
    /// <summary>What both cover.</summary>
    Intersect,

    /// <summary>What either covers.</summary>
    Union,

    /// <summary>What the first covers and the second does not.</summary>
    Difference,

    /// <summary>The pieces the first splits into along the second.</summary>
    Cut,

    /// <summary>Everything within a distance of the input.</summary>
    Buffer,

    /// <summary>The input's boundary moved sideways by a distance.</summary>
    Offset,

    /// <summary>The input made valid — self-intersections repaired.</summary>
    /// <remarks>
    /// <b>Not vertex reduction.</b> That is <see cref="Generalize"/>, and the two
    /// share a name in no vocabulary but ArcGIS's — where this one is
    /// <c>simplify</c> and the other is <c>generalize</c>.
    /// </remarks>
    Simplify,

    /// <summary>How two geometries are topologically related.</summary>
    Relate,

    /// <summary>The shortest distance between two geometries.</summary>
    Distance,

    /// <summary>
    /// Each input with the vertices within a tolerance removed, never made invalid by it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Topology-preserving, by owner decision 2026-09-11 —
    /// [D-236](../../docs/architecture-debt.md).</b> This was plain Douglas–Peucker in
    /// process, <c>GeometryOperations.Generalize</c>, while a query's
    /// <c>maxAllowableOffset</c> ran PostGIS's <c>ST_SimplifyPreserveTopology</c>. Two
    /// engines answered *simplify this to tolerance t* under one name and one unit, and
    /// over 2,000 real polygons they disagreed on 48.1% at 100 m — the unguarded one
    /// producing 23 self-intersecting polygons and deleting 348 features outright. The
    /// owner chose that neither face may return an invalid polygon and that both give the
    /// same answer, which is this.
    /// </para>
    /// <para>
    /// <b>One output per input, in order</b>, which is what ArcGIS's <c>generalize</c>
    /// returns and what the worker's other operations do not: they combine their inputs
    /// and flatten the result. A multipolygon going in comes back as one multipolygon.
    /// </para>
    /// </remarks>
    Generalize,

    /// <summary>
    /// Which of the first set lie within <see cref="EngineRequest.Distance"/> of the second set's geometries,
    /// as index pairs — the exact half of a distance filter (D-263).
    /// </summary>
    WithinDistance,

    /// <summary>The polygons that fill the gaps the second set's lines close against the first set's polygons (ADR-150).</summary>
    AutoComplete,

    /// <summary>The first geometry with part of it replaced by the second, a line crossing it twice (ADR-150).</summary>
    Reshape,

    /// <summary>Each line of the first set trimmed or extended against the second, one line (ADR-150).</summary>
    TrimExtend,

    /// <summary>
    /// Which of the first set are wrong in the way <see cref="EngineRequest.Pattern"/> names, where, and against which of the second set —
    /// what a data quality check asks of shapes (ADR-403 §5.4).
    /// </summary>
    Review,
}

/// <summary>Why a computation did not happen.</summary>
public enum EngineRefusal
{
    /// <summary>It did.</summary>
    None,

    /// <summary>
    /// The pre-flight estimate said the work would be too large.
    /// </summary>
    /// <remarks>
    /// <b>Off by default since 2026-08-15, and kept only as a knob.</b> It was
    /// measured leaky when it was introduced — finding 16 had it under-predicting
    /// an adversarial input by fourteen times — and a filter that is both leaky
    /// and refuses real work is the worst of both. The owner's decision made the
    /// choice: the deadline and the memory ceiling are the bounds, and an
    /// operator who wants a cheaper pre-filter can still set one.
    /// </remarks>
    TooLarge,

    /// <summary>It ran past its deadline and the worker was killed.</summary>
    Deadline,

    /// <summary>It exhausted the worker's memory limit and the worker died.</summary>
    OutOfMemory,

    /// <summary>The input was not something the engine could work with.</summary>
    Invalid,

    /// <summary>No worker could be obtained.</summary>
    Unavailable,
}

/// <summary>One computation, as the caller describes it.</summary>
/// <param name="Operation">Which computation.</param>
/// <param name="Left">The first operand, one or more geometries.</param>
/// <param name="Right">
/// The second operand. Empty for <see cref="EngineOperation.Union"/> of a single
/// set, and for the operations that take one geometry and a number.
/// </param>
/// <param name="Srid">The reference every operand is in.</param>
/// <remarks>
/// <b>A record rather than a parameter list, because the parameter list stopped
/// fitting.</b> <c>Buffer</c> needs a distance, <c>Relate</c> needs a pattern,
/// and the three overlays need neither. Threading optional positional arguments
/// through two process boundaries is how a protocol acquires arguments nobody
/// can account for.
/// </remarks>
public readonly record struct EngineRequest(
    EngineOperation Operation,
    IReadOnlyList<Geometry> Left,
    IReadOnlyList<Geometry> Right,
    int Srid)
{
    /// <summary>
    /// How long this operation may run, or null for the engine's own bound.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>On the request, because the bound is part of what was asked for.</b> The owner, on
    /// being told the deadline was a configuration-file setting and not an API one: *"iyi de neden
    /// yok. yani ben neden max timeout süresi tanımlayamıyorum?"* — fine, but why not; why can't I
    /// define a maximum timeout? The answer given was that changing it would mean rebuilding the
    /// worker pool under in-flight requests, and that was wrong: the pool applies the deadline
    /// per operation, so only the number ever needed to move.
    /// </para>
    /// <para>
    /// <b>Null rather than a default here, so there is one place the default lives.</b> An engine
    /// that received zero could not tell *no answer* from *no time at all*, and a caller that had
    /// to know the default in order to pass it would be a second copy of it.
    /// </para>
    /// <para>
    /// It is on the request rather than on the engine because a deadline is a property of a
    /// request in exactly the way a spatial reference is: two callers may legitimately want
    /// different ones from the same engine, and an administrator setting one per service is that
    /// case.
    /// </para>
    /// </remarks>
    public TimeSpan? Deadline { get; init; }

    /// <summary>
    /// A pre-flight threshold in candidate segment pairs — zero meaning none — or null for the
    /// engine's own.
    /// </summary>
    /// <remarks>
    /// <b>Here because the alternative shipped for ten minutes and was caught by measurement.</b>
    /// The first version of the settable bounds added <see cref="Deadline"/> to this record and
    /// left the pre-flight to the engine's field — so <c>PUT /admin/services/Geometry/limits</c>
    /// stored a threshold, the service document reported it, and the engine ignored it. A request
    /// with 130,324 candidate pairs succeeded against a stored threshold of 100,000. That is the
    /// same fault as a control displaying a figure it did not read, one layer down: a setting that
    /// is *stored and reported and does nothing* is worse than one that does not exist, because a
    /// deployment believes it is protected.
    /// </remarks>
    public long? PreflightPairs { get; init; }

    /// <summary>
    /// How long this operation may wait for a free worker, or null for the engine's own bound.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A second budget, because waiting and working are different costs.</b> Taken from ArcGIS
    /// Server Manager's *Pooling* page, which the owner supplied and which splits them: *the
    /// maximum time a client can use a service* and *the maximum time a client will wait to get
    /// a service* are two boxes with 600 and 60 seconds in them. Ours had one number doing both
    /// jobs, and the comment beside it argued for the split it was not making — *"a caller queued
    /// behind two long overlays should be told the server is busy, not left holding a
    /// connection"* — while bounding the wait by the work's deadline.
    /// </para>
    /// <para>
    /// <b>The two are independent in the direction that matters.</b> A deployment can accept long
    /// work and still refuse to hold a connection: thirty seconds of overlay is reasonable and
    /// thirty seconds of queueing behind somebody else's is a request that should have been told
    /// *busy* immediately. Merged, one number cannot express that.
    /// </para>
    /// </remarks>
    public TimeSpan? Wait { get; init; }

    /// <summary>
    /// The distance for <see cref="EngineOperation.Buffer"/> and
    /// <see cref="EngineOperation.Offset"/>, in the units of the reference.
    /// </summary>
    /// <remarks>
    /// <b>Negative is meaningful and is not an error.</b> A negative buffer
    /// shrinks a polygon and may empty it; a negative offset puts the curve on
    /// the other side. Rejecting the sign would remove half of each operation.
    /// </remarks>
    public double Distance { get; init; }

    /// <summary>
    /// A DE-9IM pattern for <see cref="EngineOperation.Relate"/>, or null to
    /// return the matrix itself.
    /// </summary>
    public string? Pattern { get; init; }

    /// <summary>Whether a buffer's results are merged into one — ArcGIS's <c>unionResults</c>; otherwise one a geometry.</summary>
    public bool UnionResults { get; init; }

    /// <summary>For <see cref="EngineOperation.Review"/>: for each of the first set, its own place in the second, or -1 — a feature is not compared with itself.</summary>
    public IReadOnlyList<int>? Selves { get; init; }
}

/// <summary>The result, or the reason there is none.</summary>
/// <param name="Geometries">What came back, empty when there is no geometry.</param>
/// <param name="Refusal">Why not, or <see cref="EngineRefusal.None"/>.</param>
/// <param name="Message">A sentence for the caller.</param>
/// <param name="CandidatePairs">What the pre-flight counted, for diagnosis.</param>
/// <param name="Milliseconds">How long it took, including the pre-flight.</param>
/// <remarks>
/// <b>Three of these fields are mutually exclusive and the type does not say
/// so.</b> An operation answers with geometry, with a number, or with a matrix,
/// never with two. A closed union of three shapes would say it in the type; it
/// would also mean three wire formats and three deserialisers for a difference
/// the caller resolves by knowing which operation it asked for. Recorded as the
/// compromise it is rather than defended.
/// </remarks>
public readonly record struct EngineResult(
    IReadOnlyList<Geometry> Geometries,
    EngineRefusal Refusal,
    string? Message,
    long CandidatePairs,
    long Milliseconds)
{
    /// <summary>The answer to <see cref="EngineOperation.Distance"/>.</summary>
    public double? Scalar { get; init; }

    /// <summary>
    /// The nine-character DE-9IM matrix from <see cref="EngineOperation.Relate"/>.
    /// </summary>
    public string? Matrix { get; init; }

    /// <summary>
    /// Which pairs satisfied a <see cref="EngineOperation.Relate"/> pattern.
    /// </summary>
    /// <remarks>
    /// <b>Index pairs into the request's own lists</b> — the left index and the
    /// right index, in that order. Returning the geometries again would repeat
    /// input the caller already has, and for two sets of thirty a full match is
    /// nine hundred of them.
    /// </remarks>
    public IReadOnlyList<int[]>? Pairs { get; init; }

    /// <summary>
    /// For an operation answered per input, the input each geometry answers — one each, in order, except a cut, whose
    /// pieces say which target they came from (ArcGIS's <c>cutIndexes</c>).
    /// </summary>
    public IReadOnlyList<int>? Indexes { get; init; }

    /// <summary>For <see cref="EngineOperation.Review"/> of validity: what is wrong with each, as a word of its own.</summary>
    public IReadOnlyList<string>? Words { get; init; }
}

/// <summary>
/// The geometry operations that need a topology engine, bounded by something
/// other than trust.
/// </summary>
/// <remarks>
/// <para>
/// <b>A port, and the isolation it describes is the whole decision.</b>
/// <see href="../../../benchmarks/geometry-overlay/RESULTS.md">Measurement</see>
/// invalidated A-042: a 6,408-vertex adversarial input cost 153 seconds and
/// 16.7 GB where a real 72,919-vertex national outline cost 312 ms and 17 MB. No
/// property of the input bounds the work — vertex count fails outright, and
/// candidate pairs under-predict by an order of magnitude. The only quantity
/// that bounds the work is the work itself.
/// </para>
/// <para>
/// <b>So the bound is a process, not a number</b> (Q-97, owner's choice). An
/// implementation runs the work somewhere it can be killed, with a memory
/// ceiling it cannot exceed. In-process is not an option: OverlayNG offers no
/// cooperative cancellation, <c>Thread.Abort</c> does not exist on .NET Core,
/// and the run that produced the 16.7 GB figure took the host into swap and
/// killed the Docker daemon with it.
/// </para>
/// <para>
/// <b>What this port is <em>for</em> changed on 2026-08-15, and the owner
/// changed it.</b> It used to hold three operations because the rest were judged
/// too dangerous to offer; six more had been refused with a sentence about
/// overlay, and the surface was described as splitting "by cost shape, not by
/// usefulness". The owner's instruction was that this is not the server's call
/// to make: <em>if a caller wants to do something absurd, let them; we put a
/// timeout on it.</em> That is now the rule. <b>The server bounds cost; it does
/// not decide usefulness.</b> Every operation that needs a topology engine comes
/// through here, and every one of them is bounded the same way — by a deadline
/// that kills the process and a heap limit the process cannot exceed.
/// </para>
/// <para>
/// <b>The bound has to be the process, and a timeout alone would not have
/// been enough.</b> A deadline answers the 153 seconds. It does not answer the
/// 16.7 GB, which is not slow — it is an allocation the host cannot survive, and
/// on a request the server could still be measuring when the machine goes into
/// swap. Both bounds together are what make the owner's rule implementable, and
/// the reason it is implementable today is that Q-97 already built them.
/// </para>
/// <para>
/// <b>Every failure is a value here, not an exception.</b> A deadline and an
/// out-of-memory are ordinary outcomes of these operations rather than faults —
/// they are what the design exists to produce — and a caller that must handle
/// them is better served by a result it cannot ignore than by a catch it can
/// forget.
/// </para>
/// </remarks>
public interface IGeometryEngine
{
    /// <summary>Computes, or refuses.</summary>
    /// <param name="request">What to compute.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result, or the refusal.</returns>
    Task<EngineResult> ComputeAsync(EngineRequest request, CancellationToken cancellationToken);
}
