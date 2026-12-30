using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Admin;

/// <summary>
/// How far a connection attempt got.
/// </summary>
/// <remarks>
/// ADR-017 §3.3 requires these to be distinguishable: <em>one generic failure
/// covering all three is what makes registration hostile.</em> They are ordered,
/// and each one is reached only if the previous succeeded.
/// </remarks>
public enum ProbeOutcome
{
    /// <summary>Connected, privileged, and the data is usable.</summary>
    Usable,

    /// <summary>
    /// Could not connect at all — host, port, TLS, or credentials.
    /// </summary>
    /// <remarks>
    /// The administrator's next move is network or password. Nothing about the
    /// data is known yet, and claiming otherwise would send them to the wrong
    /// place.
    /// </remarks>
    CannotConnect,

    /// <summary>Connected, but lacking the rights to do anything useful.</summary>
    /// <remarks>
    /// A different person fixes this — usually a DBA, with a <c>grant</c>. Told
    /// apart from the above because the credential is <em>correct</em>.
    /// </remarks>
    InsufficientPrivilege,

    /// <summary>
    /// Connected and privileged, but the geometry cannot be served.
    /// </summary>
    /// <remarks>
    /// No PostGIS, no geometry columns, or geometry with no usable SRID. The
    /// credential and the grants are fine; the data is the problem.
    /// </remarks>
    UnusableGeometry,
}

/// <summary>A candidate layer found on a data source.</summary>
/// <param name="SchemaName">Its schema.</param>
/// <param name="TableName">Its table or view.</param>
/// <param name="GeometryColumn">The geometry column, or null for a table with none — ADR-213.</param>
/// <param name="Srid">Its SRID, or 0 if undeclared.</param>
/// <param name="GeometryType">The declared geometry type, or null if mixed.</param>
/// <param name="CandidateObjectIdColumn">
/// A unique integer column suitable as an ArcGIS object id, or null if there is
/// none — ADR-013 §2a's requirement, answered before publishing rather than at
/// the first query.
/// </param>
/// <param name="PrimaryKeyColumn">
/// Its single-column primary key, whatever the type, or null when it has none or the key
/// spans more than one column. Reported even when it cannot be an object id, because an
/// operator nominating an identity column wants to know what the table's own key is
/// before deciding to use something else.
/// </param>
/// <param name="IdentityCandidates">
/// Every single-column unique <c>int2</c>/<c>int4</c> column, the primary key first.
/// <see cref="SourceTable.CandidateObjectIdColumn"/> is the first of these, and is kept
/// because it is the one the console offers as a one-click nomination.
/// </param>
/// <param name="Writable">
/// Whether a write to it would succeed: our credential is granted one <em>and</em> the
/// relation itself accepts one.
/// <para>
/// <b>Both halves since 2026-09-10 — [D-231](../../../docs/architecture-debt.md).</b> This
/// said <i>whether our credential may write to it</i>, and that was the whole of what was
/// asked: a materialized view and a join view both reported writable, because the grant says
/// yes and the relation refuses. The sentence is corrected here as well as in the query,
/// because a doc comment that describes the old question is where the next reader learns the
/// wrong one.
/// </para>
/// </param>
/// <param name="WideIdentityCandidates">
/// The candidates whose values pass 32 bits, which an ArcGIS 10.x client cannot hold as an object id — V-77. Only a
/// file's columns can be: a database's candidates are <c>int2</c> and <c>int4</c>.
/// </param>
public readonly record struct SourceTable(
    string SchemaName,
    string TableName,
    string? GeometryColumn,
    int Srid,
    string? GeometryType,
    string? CandidateObjectIdColumn,
    string? PrimaryKeyColumn,
    IReadOnlyList<string> IdentityCandidates,
    bool Writable,
    IReadOnlyList<string>? WideIdentityCandidates = null)
{
    /// <summary>What the table is to an enterprise geodatabase, in a few words, or null — ADR-389.</summary>
    public string? Geodatabase { get; init; }
}

/// <summary>What a probe found.</summary>
/// <param name="Outcome">How far it got.</param>
/// <param name="Message">A sentence an administrator can act on.</param>
/// <param name="ServerVersion">The database version, if we got that far.</param>
/// <param name="PostgisVersion">The PostGIS version, if present.</param>
/// <param name="Tables">What could be published, if we got that far.</param>
/// <param name="Skipped">
/// What was found and cannot be published, each with the reason — ADR-066. A folder of files is
/// where this matters: a file with no reference, or two geometry families, or a name that is not
/// an identifier, is something the operator put there on purpose and needs to be told about, where
/// a PostGIS table without a geometry column is simply not a candidate.
/// </param>
public sealed record ProbeResult(
    ProbeOutcome Outcome,
    string Message,
    string? ServerVersion,
    string? PostgisVersion,
    IReadOnlyList<SourceTable> Tables,
    IReadOnlyList<SkippedTable>? Skipped = null)
{
    /// <summary>Whether anything can be published from this source.</summary>
    public bool CanPublish => Outcome == ProbeOutcome.Usable && Tables.Count > 0;
}

/// <summary>Something a probe found and cannot publish.</summary>
/// <param name="Name">What it is called — for a GeoParquet folder, the file name.</param>
/// <param name="Reason">Why it cannot be published, in a sentence the operator can act on.</param>
public readonly record struct SkippedTable(string Name, string Reason);

/// <summary>What databases a server offers the credential that asked.</summary>
/// <param name="Outcome">How far the attempt got, using the probe's own vocabulary.</param>
/// <param name="Message">A sentence an administrator can act on.</param>
/// <param name="Databases">The names, alphabetically, or empty when the attempt failed.</param>
/// <remarks>
/// <para>
/// <b>A registration form that asks somebody to type a database name is a form that catches a
/// typo at the fourth step.</b> The name is the one field on it that the server can answer
/// itself, and it can only answer once the host and the credential are right — which makes
/// filling the list a test of everything above it. Owner, 2026-09-05, asking for the dialog
/// ArcGIS Pro opens: *user pass girdikten sonra comboya basınca eğer ki her şey doğruysa*.
/// </para>
/// <para>
/// <b>It reaches nowhere that <see cref="IDataSourceProbe.ProbeAsync"/> does not.</b> Both take a
/// host and a credential from the same privilege holder and open a connection to it, so this adds
/// no target and no capability — it reads less of what it finds than the probe does.
/// </para>
/// </remarks>
public sealed record DatabaseListing(
    ProbeOutcome Outcome,
    string Message,
    IReadOnlyList<string> Databases);

/// <summary>
/// Tests a data source without creating anything.
/// </summary>
/// <remarks>
/// <para>
/// ADR-017 §3.3's <b>dry run that creates no state</b>. It is the difference
/// between registration that tells you what is wrong and registration that
/// leaves a broken row behind for you to find later.
/// </para>
/// <para>
/// <b>It also answers the ADR-013 §2a question up front</b>: whether each table
/// has an integer column usable as an ArcGIS object id. Discovering that at the
/// first client query — which is what happened before this existed — means the
/// layer was published, looked fine, and failed for a reason the publisher never
/// saw.
/// </para>
/// </remarks>
public interface IDataSourceProbe
{
    /// <summary>Connects, checks rights, and lists what could be published.</summary>
    /// <param name="connectionString">The candidate connection string.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was found. Never throws for an expected failure.</returns>
    Task<ProbeResult> ProbeAsync(string connectionString, CancellationToken cancellationToken);

    /// <summary>The databases this credential can see on that server.</summary>
    /// <param name="connectionString">Where and as whom to connect.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The names, or why there are none. Never throws for an expected failure.</returns>
    Task<DatabaseListing> ListDatabasesAsync(
        string connectionString, CancellationToken cancellationToken);
}
