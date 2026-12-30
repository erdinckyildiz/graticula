using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

/// <summary>
/// A notebook being run — ADR-385 §5.2: opened by a person to run its cells one by one, or run whole, once or on a schedule.
/// </summary>
/// <param name="Id">The session.</param>
/// <param name="Item">The notebook's item, without dashes.</param>
/// <param name="Owner">Whose session it is; the cells run with what this member may do.</param>
/// <param name="OwnerName">Their name.</param>
/// <param name="Whole">Whether the notebook is run whole and the session ends with it.</param>
/// <param name="State"><c>starting</c>, <c>ready</c> or <c>ended</c>.</param>
/// <param name="Why">Why it ended other than by being closed, or null.</param>
/// <param name="Origin">The server's address as the person reached it.</param>
/// <param name="Parameters">The values a whole run was given, as JSON, or null.</param>
/// <param name="Keep">Whether a whole run writes its outputs into the item.</param>
/// <param name="Task">The scheduled task that started it, or null.</param>
/// <param name="StopAsked">Whether the running cell was asked to stop.</param>
/// <param name="Failed">Whether a whole run ended with a cell that failed.</param>
/// <param name="Created">When it was opened.</param>
/// <param name="Ended">When it ended, or null.</param>
public sealed record NotebookSession(
    Guid Id, string Item, Guid Owner, string OwnerName, bool Whole, string State, string? Why, string Origin, string? Parameters, bool Keep,
    Guid? Task, bool StopAsked, bool Failed, DateTimeOffset Created, DateTimeOffset? Ended);

/// <summary>A cell sent to a session.</summary>
/// <param name="Sequence">Its place in the session.</param>
/// <param name="Cell">The cell's id in the notebook.</param>
/// <param name="Code">What is run.</param>
/// <param name="State"><c>queued</c>, <c>running</c>, <c>ok</c>, <c>error</c>, <c>stopped</c> or <c>skipped</c>.</param>
/// <param name="Count">The number beside the cell.</param>
/// <param name="Outputs">Its outputs, a JSON array of nbformat outputs.</param>
/// <param name="Seconds">How long it ran, or null.</param>
/// <param name="Version">Grows with every change, across the session.</param>
public sealed record NotebookCell(int Sequence, string Cell, string Code, string State, int? Count, string Outputs, double? Seconds, long Version);

/// <summary>Something run on a schedule — ADR-385 §5.6, the portal's <c>tasks</c>.</summary>
/// <param name="Id">The task.</param>
/// <param name="Owner">Whose it is; it runs with what this member may do.</param>
/// <param name="OwnerName">Their name.</param>
/// <param name="Title">Its title.</param>
/// <param name="Type">What it does: <c>ExecuteNotebook</c>.</param>
/// <param name="Item">The item it runs, without dashes.</param>
/// <param name="Cron">When, as a Quartz expression in UTC.</param>
/// <param name="Parameters">What it is given, as JSON.</param>
/// <param name="Most">How many times it runs at most, or null.</param>
/// <param name="Times">How many times it has run.</param>
/// <param name="Active">Whether it is on.</param>
/// <param name="Origin">The server's address as the person reached it.</param>
/// <param name="Created">When it was made.</param>
/// <param name="Changed">When it was changed.</param>
/// <param name="LastRun">When it last ran, or null.</param>
public sealed record PortalTask(
    Guid Id, Guid Owner, string OwnerName, string Title, string Type, string Item, string Cron, string Parameters, int? Most, int Times, bool Active,
    string Origin, DateTimeOffset Created, DateTimeOffset Changed, DateTimeOffset? LastRun);

/// <summary>Notebooks being run, and what is run on a schedule — ADR-385, migration 171.</summary>
public interface INotebookStore
{
    /// <summary>Opens a session and queues the job that holds it.</summary>
    /// <param name="session">The session; its state and times are the store's.</param>
    /// <param name="cells">For a whole run, the cells to run.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task OpenAsync(NotebookSession session, IReadOnlyList<(string Cell, string Code)> cells, CancellationToken cancellationToken);

    /// <summary>A session, or null.</summary>
    /// <param name="id">The session.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The session.</returns>
    Task<NotebookSession?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>A member's open session of a notebook, or null.</summary>
    /// <param name="item">The notebook.</param>
    /// <param name="owner">The member.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The session.</returns>
    Task<NotebookSession?> OpenOfAsync(string item, Guid owner, CancellationToken cancellationToken);

    /// <summary>How many sessions of a member's have not ended.</summary>
    /// <param name="owner">The member.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The count.</returns>
    Task<int> OpenCountAsync(Guid owner, CancellationToken cancellationToken);

    /// <summary>A member's sessions that have not ended, whole runs with them, the oldest first.</summary>
    /// <param name="owner">The member.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The sessions.</returns>
    Task<IReadOnlyList<NotebookSession>> OpenAllAsync(Guid owner, CancellationToken cancellationToken);

    /// <summary>Whether no server has taken a session up yet: every place for one is taken.</summary>
    /// <param name="id">The session.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True while it waits.</returns>
    Task<bool> WaitsAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>A notebook's whole runs, the newest first.</summary>
    /// <param name="item">The notebook, or null for any.</param>
    /// <param name="task">The task they were started by, or null for any.</param>
    /// <param name="most">How many.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The runs.</returns>
    Task<IReadOnlyList<NotebookSession>> RunsAsync(string? item, Guid? task, int most, CancellationToken cancellationToken);

    /// <summary>Says what a session is doing.</summary>
    /// <param name="id">The session.</param>
    /// <param name="state">Its state.</param>
    /// <param name="why">Why it ended, or null.</param>
    /// <param name="failed">Whether a cell of a whole run failed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task StateAsync(Guid id, string state, string? why, bool failed, CancellationToken cancellationToken);

    /// <summary>Asks a session to stop its cell, and to skip what waits; or, answered, clears the asking.</summary>
    /// <param name="id">The session.</param>
    /// <param name="asked">Whether it is asked.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task StopAsync(Guid id, bool asked, CancellationToken cancellationToken);

    /// <summary>Queues cells in a session that has not ended.</summary>
    /// <param name="id">The session.</param>
    /// <param name="cells">The cells.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>False when the session has ended.</returns>
    Task<bool> QueueAsync(Guid id, IReadOnlyList<(string Cell, string Code)> cells, CancellationToken cancellationToken);

    /// <summary>The next cell waiting, now running; or null.</summary>
    /// <param name="id">The session.</param>
    /// <param name="count">The number it is given.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The cell.</returns>
    Task<NotebookCell?> NextAsync(Guid id, int count, CancellationToken cancellationToken);

    /// <summary>Adds outputs to a cell, and says how it ended when it has.</summary>
    /// <param name="id">The session.</param>
    /// <param name="sequence">The cell.</param>
    /// <param name="outputs">The outputs to add, a JSON array.</param>
    /// <param name="state">How it ended, or null while it runs.</param>
    /// <param name="seconds">How long it ran, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task AddAsync(Guid id, int sequence, string outputs, string? state, double? seconds, CancellationToken cancellationToken);

    /// <summary>Marks every cell still waiting as skipped.</summary>
    /// <param name="id">The session.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task SkipAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The cells of a session changed after a version, in their order.</summary>
    /// <param name="id">The session.</param>
    /// <param name="after">The version last seen; 0 for all.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The cells.</returns>
    Task<IReadOnlyList<NotebookCell>> CellsAsync(Guid id, long after, CancellationToken cancellationToken);

    /// <summary>Removes sessions that ended before a time.</summary>
    /// <param name="open">For sessions a person opened.</param>
    /// <param name="whole">For whole runs.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many.</returns>
    Task<int> SweepAsync(DateTimeOffset open, DateTimeOffset whole, CancellationToken cancellationToken);

    /// <summary>The tasks of a member, or every active one with its tenant.</summary>
    /// <param name="owner">The member, or null for every active task.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The tasks.</returns>
    Task<IReadOnlyList<(PortalTask Task, Guid Tenant)>> TasksAsync(Guid? owner, CancellationToken cancellationToken);

    /// <summary>A task, or null.</summary>
    /// <param name="id">The task.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The task.</returns>
    Task<PortalTask?> TaskAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Writes a task, new or changed.</summary>
    /// <param name="task">The task.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task WriteTaskAsync(PortalTask task, CancellationToken cancellationToken);

    /// <summary>Notes that a task has run, and turns it off when it has run as often as it may.</summary>
    /// <param name="id">The task.</param>
    /// <param name="at">When.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RanAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Removes a task. Its runs stay until they are swept.</summary>
    /// <param name="id">The task.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether there was one.</returns>
    Task<bool> DeleteTaskAsync(Guid id, CancellationToken cancellationToken);
}
