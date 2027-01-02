using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Graticula.Host.Runs;

/// <summary>Why a run could not go on, in words for whoever asked for it.</summary>
internal class RunException : Exception
{
    public RunException()
    {
    }

    public RunException(string message)
        : base(message)
    {
    }

    public RunException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Runs the items of one kind, those asked for and those whose time has come — ADR-403 §5.5. On one node of a site, one item after another:
/// each reads whole layers, and two at once would be slower together than one by one.
/// </summary>
/// <remarks>
/// <b>With the rights of whoever saved the item, never of whoever pressed the button</b>, as a workflow's steps are (ADR-387 §5.4). When
/// that is not known — the item came by a collaboration, a package or a restore — it is not run, and says to save it.
/// </remarks>
internal abstract class ItemRunner(ItemRunStore store, IServiceProvider services, string singleton, SiteSingletons? site) : BackgroundService
{
    /// <summary>What a run that failed unexpectedly says.</summary>
    protected abstract string Unexpected { get; }

    /// <summary>Logs that the runs could not be looked for.</summary>
    protected abstract void LookFailed(string reason);

    /// <summary>Logs that a run failed unexpectedly.</summary>
    protected abstract void RunFailed(string item, Exception failure);

    /// <summary>When an item with this content runs by itself, or null.</summary>
    protected abstract RunSchedule? ScheduleOf(string content);

    /// <summary>Does what the item is for. What it throws as a <see cref="RunException"/> is said to the reader.</summary>
    protected abstract Task WorkAsync(IServiceProvider scope, ItemRun run, RunResults results, CancellationToken cancellation);

    /// <summary>Is told of a run that failed, once it is kept.</summary>
    protected virtual Task FailedAsync(ItemRun run, string why, CancellationToken cancellation) => Task.CompletedTask;

    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Says there is something to do.</summary>
    public void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Somebody else woke it at the same moment.
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            bool any = false;

            try
            {
                if (site is null || await site.LeadsAsync(singleton, stoppingToken).ConfigureAwait(false))
                {
                    await AskDueAsync(stoppingToken).ConfigureAwait(false);
                    await store.SweepAsync(stoppingToken).ConfigureAwait(false);

                    if (await store.TakeAsync(stoppingToken).ConfigureAwait(false) is { } taken)
                    {
                        any = true;
                        await RunAsync(taken.Run, taken.Tenant, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The store may be away for a while; the next look asks again.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                LookFailed(failed.Message);
            }

            try
            {
                if (!any)
                {
                    await _wake.WaitAsync(Idle, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Asks for a run of each item whose time has come, and says when it comes again.</summary>
    private async Task AskDueAsync(CancellationToken cancellation)
    {
        foreach ((string item, Guid tenant) in await store.DueAsync(cancellation).ConfigureAwait(false))
        {
            using (TenantScope.EnterJob(tenant))
            {
                RunSchedule? schedule = await ContentAsync(item, cancellation).ConfigureAwait(false) is { } content ? ScheduleOf(Encoding.UTF8.GetString(content)) : null;
                await store.NextAsync(item, schedule?.NextAfter(DateTimeOffset.UtcNow), cancellation).ConfigureAwait(false);

                if (schedule is not null)
                {
                    await store.AskAsync(item, null, cancellation).ConfigureAwait(false);
                }
            }
        }
    }

    protected async Task<byte[]?> ContentAsync(string item, CancellationToken cancellation) =>
        await services.GetRequiredService<IDocumentStore>().ContentAsync(item, cancellation).ConfigureAwait(false);

    private async Task RunAsync(ItemRun run, Guid tenant, CancellationToken stopping)
    {
        using IDisposable within = TenantScope.EnterJob(tenant);
        using CancellationTokenSource ends = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        RunResults results = new();
        Task beating = BeatAsync(run.Id, results, ends);
        string? why = null;

        try
        {
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            await WorkAsync(scope.ServiceProvider, run, results, ends.Token).ConfigureAwait(false);
        }
        catch (RunException wrong)
        {
            why = wrong.Message;
        }
        catch (OperationCanceledException)
        {
            // The server stops, and the run is taken up again; or the item was deleted, and nobody is left to tell.
            return;
        }
#pragma warning disable CA1031 // The run is said to have failed, and may be asked for again.
        catch (Exception failed)
#pragma warning restore CA1031
        {
            RunFailed(run.Item, failed);
            why = Unexpected;
        }
        finally
        {
            await ends.CancelAsync().ConfigureAwait(false);
            await beating.ConfigureAwait(false);
        }

        await store.EndAsync(run.Id, why, results.Json(), stopping).ConfigureAwait(false);

        if (why is not null)
        {
            await FailedAsync(run, why, stopping).ConfigureAwait(false);
        }
    }

    /// <summary>Says every some seconds that the run goes on, and ends it when its item was deleted.</summary>
    private async Task BeatAsync(Guid id, RunResults results, CancellationTokenSource ends)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ends.Token).ConfigureAwait(false);

                if (!await store.BeatAsync(id, results.Json(), ends.Token).ConfigureAwait(false))
                {
                    await ends.CancelAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // It is over.
        }
#pragma warning disable CA1031 // The store may be away for a moment; the run itself finds out.
        catch (Exception failed)
#pragma warning restore CA1031
        {
            LookFailed(failed.Message);
        }
    }

    /// <summary>Whoever an item is run for, with the rights they have now.</summary>
    /// <param name="scope">The services.</param>
    /// <param name="name">Who saved it.</param>
    /// <param name="gone">What is said when they may no longer sign in, their name in place of {0}.</param>
    /// <param name="cancellation">Ends it.</param>
    protected static async Task<RequestPrincipal> ActorAsync(IServiceProvider scope, string name, string gone, CancellationToken cancellation) =>
        await scope.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false) is { } found && !found.Principal.IsDisabled
            ? await scope.GetRequiredService<Authentication>().ForAsync(found.Principal, cancellation).ConfigureAwait(false)
            : throw new RunException(gone.Replace("{0}", name, StringComparison.Ordinal));
}

/// <summary>What the parts of a run came to so far, written by the run and read by the beat.</summary>
internal sealed class RunResults
{
    private readonly Lock _lock = new();
    private readonly List<JsonObject> _parts = [];

    public void Add(JsonObject part)
    {
        lock (_lock)
        {
            _parts.Add(part);
        }
    }

    public void Set(JsonObject part, Action<JsonObject> how)
    {
        lock (_lock)
        {
            how(part);
        }
    }

    public JsonArray Json()
    {
        lock (_lock)
        {
            return new JsonArray([.. _parts.Select(r => r.DeepClone())]);
        }
    }
}
