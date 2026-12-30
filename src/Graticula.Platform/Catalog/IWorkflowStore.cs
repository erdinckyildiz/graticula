using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Catalog;

/// <summary>A job in the store — ADR-387 §5.2.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Item">The workflow's item, without dashes.</param>
/// <param name="TemplateId">The template it was created from.</param>
/// <param name="Template">That template as it was then, as JSON.</param>
/// <param name="Author">Whoever had saved the workflow then, with whose rights the server does the job's steps; null when it is not known.</param>
/// <param name="State">What its moves change.</param>
/// <param name="Parent">The job that created it, or null.</param>
/// <param name="Origin">The server's address as its creator reached it.</param>
/// <param name="Version">Grows with every change.</param>
/// <param name="Created">When it was created.</param>
/// <param name="Changed">When it last changed.</param>
/// <param name="Closed">When it was done or cancelled, or null.</param>
public sealed record WorkflowJob(
    Guid Id, string Item, string TemplateId, string Template, Guid? Author, WorkflowJobState State, Guid? Parent, string Origin, long Version,
    DateTimeOffset Created, DateTimeOffset Changed, DateTimeOffset? Closed);

/// <summary>Something that happened to a job, as its history has it.</summary>
/// <param name="Id">Its place in the history.</param>
/// <param name="Kind">What: a move's word, or <c>comment</c>.</param>
/// <param name="By">Who, or empty for the server.</param>
/// <param name="Step">The step's name, or null.</param>
/// <param name="Text">What else, or null.</param>
/// <param name="At">When.</param>
public sealed record WorkflowEvent(long Id, string Kind, string By, string? Step, string? Text, DateTimeOffset At);

/// <summary>A file added to a job.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="By">Who added it.</param>
/// <param name="At">When.</param>
public sealed record WorkflowFile(Guid Id, string Name, long Size, string By, DateTimeOffset At);

/// <summary>Which jobs are asked for.</summary>
/// <param name="Item">Of one workflow, or null for all.</param>
/// <param name="Statuses">With one of these states; empty for all.</param>
/// <param name="Waits">Waiting on one of these: <c>m:member</c>, <c>g:group</c> or <c>*</c>; null for whoever.</param>
/// <param name="Text">With this in the title, or with this number.</param>
/// <param name="Template">Of this template.</param>
/// <param name="Priority">Of this priority.</param>
/// <param name="Creator">Created by this member.</param>
/// <param name="Overdue">Only those past their day.</param>
/// <param name="Sort"><c>new</c>, <c>due</c>, <c>priority</c> or <c>changed</c>.</param>
/// <param name="Skip">How many to pass over.</param>
/// <param name="Take">How many to answer.</param>
/// <param name="Today">The day it is, for what is overdue.</param>
/// <param name="Number">Of this number, or null.</param>
public sealed record WorkflowJobQuery(
    string? Item, IReadOnlyList<string> Statuses, IReadOnlyList<string>? Waits, string? Text, string? Template, string? Priority, string? Creator,
    bool Overdue, string Sort, int Skip, int Take, DateOnly Today, int? Number = null);

/// <summary>A page of jobs, and how many there are in all.</summary>
/// <param name="Jobs">The page.</param>
/// <param name="Total">How many there are.</param>
public sealed record WorkflowJobPage(IReadOnlyList<WorkflowJob> Jobs, int Total);

/// <summary>The jobs of workflows, in the platform store — ADR-387, migration 172.</summary>
public interface IWorkflowStore
{
    /// <summary>Remembers who saved a workflow's content, by the content's hash.</summary>
    /// <param name="item">The workflow.</param>
    /// <param name="member">Who.</param>
    /// <param name="hash">The content's SHA-256, in hexadecimal.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Nothing.</returns>
    Task SavedAsync(string item, Guid member, string hash, CancellationToken cancellationToken);

    /// <summary>Who saved a workflow's content as it is now, or null when that is not known.</summary>
    /// <param name="item">The workflow.</param>
    /// <param name="hash">The hash of the content it has now.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Who.</returns>
    Task<Guid?> AuthorAsync(string item, string hash, CancellationToken cancellationToken);

    /// <summary>The name a member signs in with, or null when there is none of that id.</summary>
    /// <param name="member">The member.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The name.</returns>
    Task<string?> NameAsync(Guid member, CancellationToken cancellationToken);

    /// <summary>Creates a job, with the next number of its workflow.</summary>
    /// <param name="job">The job; its number is given here.</param>
    /// <param name="start">Puts the numbered job at its first step.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job as created.</returns>
    Task<WorkflowJob> CreateAsync(
        WorkflowJob job, Func<WorkflowJobState, (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened)> start, CancellationToken cancellationToken);

    /// <summary>A job, or null.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job.</returns>
    Task<WorkflowJob?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Keeps a job's new state when nobody changed it meanwhile.</summary>
    /// <param name="job">The job as it was read.</param>
    /// <param name="state">What it has become.</param>
    /// <param name="happened">What happened.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>False when it had changed.</returns>
    Task<bool> SaveAsync(WorkflowJob job, WorkflowJobState state, IReadOnlyList<WorkflowHappening> happened, CancellationToken cancellationToken);

    /// <summary>Removes a job with its history and files.</summary>
    /// <param name="id">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether there was one.</returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The jobs a query asks for.</summary>
    /// <param name="query">The query.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A page.</returns>
    Task<WorkflowJobPage> ListAsync(WorkflowJobQuery query, CancellationToken cancellationToken);

    /// <summary>The jobs a job created.</summary>
    /// <param name="parent">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The jobs.</returns>
    Task<IReadOnlyList<WorkflowJob>> ChildrenAsync(Guid parent, CancellationToken cancellationToken);

    /// <summary>The jobs with something for the server to do, and whose tenant each is.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The jobs.</returns>
    Task<IReadOnlyList<(WorkflowJob Job, Guid Tenant)>> WorkingAsync(CancellationToken cancellationToken);

    /// <summary>What happened to a job, first to last.</summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Its history.</returns>
    Task<IReadOnlyList<WorkflowEvent>> EventsAsync(Guid job, CancellationToken cancellationToken);

    /// <summary>Adds to a job's history without changing the job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="happened">What.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Nothing.</returns>
    Task SayAsync(Guid job, WorkflowHappening happened, CancellationToken cancellationToken);

    /// <summary>The files of a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The files.</returns>
    Task<IReadOnlyList<WorkflowFile>> FilesAsync(Guid job, CancellationToken cancellationToken);

    /// <summary>Adds a file to a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="file">The file.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Nothing.</returns>
    Task AddFileAsync(Guid job, WorkflowFile file, byte[] content, CancellationToken cancellationToken);

    /// <summary>A file's bytes, or null.</summary>
    /// <param name="job">The job.</param>
    /// <param name="file">The file.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The bytes.</returns>
    Task<byte[]?> FileAsync(Guid job, Guid file, CancellationToken cancellationToken);

    /// <summary>Removes a file.</summary>
    /// <param name="job">The job.</param>
    /// <param name="file">The file.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether there was one.</returns>
    Task<bool> DeleteFileAsync(Guid job, Guid file, CancellationToken cancellationToken);
}
