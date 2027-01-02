using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Notifications;

/// <summary>A workflow store that tells members what a move of a job asks of them, once it is kept — ADR-400 §5.3.</summary>
/// <remarks>Every way a job moves ends in these two writes, whoever moved it, so no endpoint has to remember to tell.</remarks>
internal sealed class NotifyingWorkflowStore(IWorkflowStore inner, Notifier notifier) : IWorkflowStore
{
    /// <inheritdoc/>
    public async Task<WorkflowJob> CreateAsync(
        WorkflowJob job, Func<WorkflowJobState, (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened)> start, CancellationToken cancellationToken)
    {
        WorkflowJob made = await inner.CreateAsync(job, start, cancellationToken).ConfigureAwait(false);
        await notifier.JobMovedAsync(made, null, made.State, made.State.Creator, cancellationToken).ConfigureAwait(false);
        return made;
    }

    /// <inheritdoc/>
    public async Task<bool> SaveAsync(WorkflowJob job, WorkflowJobState state, IReadOnlyList<WorkflowHappening> happened, CancellationToken cancellationToken)
    {
        if (!await inner.SaveAsync(job, state, happened, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await notifier.JobMovedAsync(job, job.State, state, (happened.Count > 0 ? happened[^1].By : null), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public Task SavedAsync(string item, Guid member, string hash, CancellationToken cancellationToken) => inner.SavedAsync(item, member, hash, cancellationToken);

    /// <inheritdoc/>
    public Task<Guid?> AuthorAsync(string item, string hash, CancellationToken cancellationToken) => inner.AuthorAsync(item, hash, cancellationToken);

    /// <inheritdoc/>
    public Task<string?> NameAsync(Guid member, CancellationToken cancellationToken) => inner.NameAsync(member, cancellationToken);

    /// <inheritdoc/>
    public Task<WorkflowJob?> FindAsync(Guid id, CancellationToken cancellationToken) => inner.FindAsync(id, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) => inner.DeleteAsync(id, cancellationToken);

    /// <inheritdoc/>
    public Task<WorkflowJobPage> ListAsync(WorkflowJobQuery query, CancellationToken cancellationToken) => inner.ListAsync(query, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<WorkflowJob>> ChildrenAsync(Guid parent, CancellationToken cancellationToken) => inner.ChildrenAsync(parent, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<(WorkflowJob Job, Guid Tenant)>> WorkingAsync(CancellationToken cancellationToken) => inner.WorkingAsync(cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<WorkflowEvent>> EventsAsync(Guid job, CancellationToken cancellationToken) => inner.EventsAsync(job, cancellationToken);

    /// <inheritdoc/>
    public Task SayAsync(Guid job, WorkflowHappening happened, CancellationToken cancellationToken) => inner.SayAsync(job, happened, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<WorkflowFile>> FilesAsync(Guid job, CancellationToken cancellationToken) => inner.FilesAsync(job, cancellationToken);

    /// <inheritdoc/>
    public Task AddFileAsync(Guid job, WorkflowFile file, byte[] content, CancellationToken cancellationToken) => inner.AddFileAsync(job, file, content, cancellationToken);

    /// <inheritdoc/>
    public Task<byte[]?> FileAsync(Guid job, Guid file, CancellationToken cancellationToken) => inner.FileAsync(job, file, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> DeleteFileAsync(Guid job, Guid file, CancellationToken cancellationToken) => inner.DeleteFileAsync(job, file, cancellationToken);
}
