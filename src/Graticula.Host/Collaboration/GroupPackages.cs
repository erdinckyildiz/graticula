using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Collaboration;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// Runs the jobs that pack a group's items and unpack them — ADR-383. Any node of a site may do it. A run whose node stopped is
/// failed and not begun again on its own (<see cref="JobKinds.RerunOf"/>).
/// </summary>
internal sealed partial class GroupPackages(
    IJobStore jobs, JobSignal signal, HostSettings settings, ILogger<GroupPackages> log, IServiceProvider services)
    : BackgroundService
{
    /// <summary>Jobs one member may have waiting or running.</summary>
    public const int MostAtOnce = 3;

    private const int Speaks = 1;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly string Who = "graticula/group-packages " + Environment.MachineName + "#" + Environment.ProcessId;

    private readonly LeaseSweep _leases = new();

    [LoggerMessage(EventId = 2411, Level = LogLevel.Warning, Message = "A group package job could not be claimed: {Reason}")]
    private partial void ClaimFailed(string reason);

    [LoggerMessage(EventId = 2412, Level = LogLevel.Information, Message = "The content of group {Group} was {What}: {Done} items, {Skipped} skipped, {Failed} failed.")]
    private partial void Carried(string group, string what, int done, int skipped, int failed);

    [LoggerMessage(EventId = 2413, Level = LogLevel.Warning, Message = "Carrying the content of group {Group} failed: {Reason}")]
    private partial void CarryFailed(string group, string reason);

    [LoggerMessage(EventId = 2414, Level = LogLevel.Error, Message = "Carrying the content of a group broke.")]
    private partial void CarryBroke(Exception failure);

    /// <summary>Where packages are written while they are made and read.</summary>
    public string Scratch => Path.Combine(settings.StatePath, "group-packages");

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        Swept();
        TimeSpan waiting = Idle;

        while (!stopping.IsCancellationRequested)
        {
            JobRecord? job;

            try
            {
                job = await jobs.ClaimAsync(JobKind.GroupPackage, Who, Speaks, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception unreachable)
            {
                ClaimFailed(unreachable.Message);
                await signal.WaitAsync(JobKind.GroupPackage, Patience, stopping).ConfigureAwait(false);
                continue;
            }

            if (job is null)
            {
                await _leases.SweepAsync(jobs, log, stopping).ConfigureAwait(false);
                await signal.WaitAsync(JobKind.GroupPackage, waiting, stopping).ConfigureAwait(false);
                waiting = waiting < Patience ? waiting * 2 : Patience;
                continue;
            }

            waiting = Idle;

            using (Graticula.Platform.Tenancy.TenantScope.EnterJob(job.Tenant))
            {
                await RunAsync(job, stopping).ConfigureAwait(false);
            }
        }
    }

    /// <summary>What a process that died left behind; a file of a run that is going on is held open or younger than a day.</summary>
    private void Swept()
    {
        try
        {
            Directory.CreateDirectory(Scratch);

            foreach (string old in Directory.EnumerateFiles(Scratch).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
            {
                File.Delete(old);
            }
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            // The first package says so, with the path.
        }
    }

    private async Task RunAsync(JobRecord job, CancellationToken stopping)
    {
        await using JobLeaseKeeper lease = JobLeaseKeeper.Hold(jobs, job.Id, Who, log, stopping);
        JsonObject detail = JsonNode.Parse(job.Detail ?? "{}") as JsonObject ?? [];
        GroupPackageAsk ask = GroupPackageAsk.Read(CollabJson.Object(detail, "ask"));

        try
        {
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            (JsonArray messages, JsonObject? result, GroupPackageOutcome outcome) = await CarryAsync(
                scope.ServiceProvider, ask, CollabJson.Text(detail, "member")!, CollabJson.Text(detail, "origin")!, job.Id,
                percent => jobs.ProgressAsync(job.Id, percent, lease.Working), lease.Working).ConfigureAwait(false);
            detail["messages"] = messages;
            detail["outcome"] = outcome.Written();
            detail["result"] = result;
            await jobs.FinishAsync(job.Id, JobStatus.Done, detail.ToJsonString(), null, stopping, Who).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping or the lease lost: the job stays the store's, for the sweep.
        }
        catch (Exception failed)
        {
            string why = failed is CollaborationException refused ? refused.Message : "The server failed at this; its log has the reason.";

            if (failed is CollaborationException)
            {
                CarryFailed(ask.GroupTitle, why);
            }
            else
            {
                CarryBroke(failed);
            }

            await jobs.FinishAsync(job.Id, JobStatus.Failed, detail.ToJsonString(), why, stopping, Who).ConfigureAwait(false);
        }
    }

    /// <summary>Does what was asked, now.</summary>
    /// <param name="scoped">The services.</param>
    /// <param name="ask">What was asked.</param>
    /// <param name="member">Who asked.</param>
    /// <param name="origin">This server's address.</param>
    /// <param name="operation">The run's id, for the audit log.</param>
    /// <param name="progress">Told how far along it is.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What was said on the way, what came of it, and what became of each item.</returns>
    public async Task<(JsonArray Messages, JsonObject? Result, GroupPackageOutcome Outcome)> CarryAsync(
        IServiceProvider scoped, GroupPackageAsk ask, string member, string origin, Guid operation, Func<int, Task> progress, CancellationToken cancellation)
    {
        GroupPackageOutcome outcome = new(ask.Import);

        if (ask.Import)
        {
            JsonArray said = await ImportAsync(scoped, ask, member, origin, outcome, progress, cancellation).ConfigureAwait(false);
            await AuditAsync(scoped, member, "group.import", ask, outcome, operation, cancellation).ConfigureAwait(false);
            return (said, new JsonObject { ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, outcome);
        }

        (string? file, JsonArray messages, RequestPrincipal principal) =
            await ExportAsync(scoped, ask, member, origin, outcome, progress, cancellation).ConfigureAwait(false);

        try
        {
            string? made = file is null ? null : await KeptAsync(scoped, ask, principal, file, cancellation).ConfigureAwait(false);

            if (made is not null)
            {
                messages.Add($"Added Export Package item with id '{made}' for group with id '{ask.Group:N}'.");
            }

            await AuditAsync(scoped, member, "group.export", ask, outcome, operation, cancellation).ConfigureAwait(false);
            return (messages, made is null ? null : new JsonObject { ["itemId"] = made, ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, outcome);
        }
        finally
        {
            if (file is not null)
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>Writes the package to a file of its own, which the caller of this deletes; no file when nothing was packed.</summary>
    public async Task<(string? File, JsonArray Messages, RequestPrincipal Principal)> ExportAsync(
        IServiceProvider scoped, GroupPackageAsk ask, string member, string origin, GroupPackageOutcome outcome, Func<int, Task> progress,
        CancellationToken cancellation)
    {
        (CollaborationCaller caller, RequestPrincipal principal) =
            await CollaborationCaller.CarryingAsync(scoped, member, origin, cancellation).ConfigureAwait(false);
        GroupPackage package = new(caller, Scratch, settings.ScenePackageMaximumBytes);
        JsonArray messages = [$"Starting export of items in group '{ask.GroupTitle}' with id '{ask.Group:N}'."];
        List<GroupPackage.Offer> offers = await package.OffersAsync(ask.Group, principal.Authorization.Allows(Privilege.AdminManageAllContent), cancellation)
            .ConfigureAwait(false);
        string file = Path.Combine(Scratch, $"{Guid.NewGuid():N}.epk");

        try
        {
            JsonObject self = await caller.GetAsync("/sharing/rest/portals/self", cancellation).ConfigureAwait(false);
            await package.ExportAsync(ask, offers, file, outcome, new JsonObject
            {
                ["url"] = origin, ["name"] = self["name"]?.DeepClone(), ["portalId"] = self["id"]?.DeepClone(),
                ["version"] = typeof(GroupPackages).Assembly.GetName().Version?.ToString(3),
            }, progress, cancellation).ConfigureAwait(false);
        }
        catch
        {
            File.Delete(file);
            throw;
        }

        messages.Add(outcome.Written().ToJsonString());
        Carried(ask.GroupTitle, "exported", outcome.Done.Count, outcome.Skipped.Count, outcome.Failed.Count);

        if (outcome.Done.Count > 0)
        {
            return (file, messages, principal);
        }

        File.Delete(file);
        return (null, messages, principal);
    }

    private async Task<string> KeptAsync(
        IServiceProvider scoped, GroupPackageAsk ask, RequestPrincipal principal, string file, CancellationToken cancellation)
    {
        IDocumentStore documents = scoped.GetRequiredService<IDocumentStore>();
        IContentFolderStore folders = scoped.GetRequiredService<IContentFolderStore>();
        DocumentKind kind = Documents.ExportPackageKind;
        string name = Documents.CleanFileName(ask.FileName, kind);
        string title = Path.GetFileNameWithoutExtension(name);
        string snippet = $"The content of the group {ask.GroupTitle}.";
        snippet = snippet.Length > WebMaps.MaximumSnippetLength ? snippet[..WebMaps.MaximumSnippetLength] : snippet;
        Document item;

        await using (FileStream content = File.OpenRead(file))
        {
            if (content.Length <= settings.DocumentMaximumBytes)
            {
                byte[] bytes = new byte[content.Length];
                await content.ReadExactlyAsync(bytes, cancellation).ConfigureAwait(false);
                item = await documents.CreateAsync(title, snippet, principal.Principal.Id, SharingScope.Private, name, kind, bytes, cancellation)
                    .ConfigureAwait(false);
            }
            else
            {
                (string recorded, string sha, long size) = await scoped.GetRequiredService<ScenePackageFiles>().KeepAsync(content, cancellation)
                    .ConfigureAwait(false);
                item = await documents.CreateFileAsync(
                    title, snippet, principal.Principal.Id, SharingScope.Private, name, kind, size, recorded, sha, cancellation).ConfigureAwait(false);
            }
        }

        if (ask.Folder is { Length: > 0 } folder && folder != "/")
        {
            Guid? into = ask.FolderByName ? null : Guid.Parse(folder);

            if (ask.FolderByName)
            {
                into = (await folders.CreateAsync(principal.Principal.Id, folder, cancellation).ConfigureAwait(false))?.Id
                    ?? (await folders.ListAsync(principal.Principal.Id, cancellation).ConfigureAwait(false))
                        .FirstOrDefault(f => string.Equals(f.Title, folder, StringComparison.OrdinalIgnoreCase))?.Id;
            }

            if (into is not null)
            {
                await folders.MoveDocumentAsync(item.Id, into, cancellation).ConfigureAwait(false);
            }
        }

        return item.Id;
    }

    /// <summary>A package's file, from its item: a path to read, and whether it is a copy to delete afterwards.</summary>
    public async Task<(string Path, bool Copy)> OpenAsync(IServiceProvider scoped, CollaborationCaller caller, string item, CancellationToken cancellation)
    {
        IDocumentStore documents = scoped.GetRequiredService<IDocumentStore>();

        // Asked as the member first: the store answers whoever asks.
        if (await caller.MaybeAsync($"/sharing/rest/content/items/{item}", cancellation, ("f", "json")).ConfigureAwait(false) is null
            || await documents.FindAsync(item, cancellation).ConfigureAwait(false) is not { } document)
        {
            throw new CollaborationException("The export package does not exist or is not shared with you.", 404);
        }

        if (!Documents.IsExportPackage(document.Kind))
        {
            throw new CollaborationException($"'{document.Title}' is not an export package.");
        }

        if (scoped.GetRequiredService<ScenePackageFiles>().PathOf(document.ContentFile) is { } large)
        {
            return (large, false);
        }

        Directory.CreateDirectory(Scratch);
        string file = Path.Combine(Scratch, $"{Guid.NewGuid():N}.epk");
        await File.WriteAllBytesAsync(file, await documents.ContentAsync(item, cancellation).ConfigureAwait(false) ?? [], cancellation).ConfigureAwait(false);
        return (file, true);
    }

    private async Task<JsonArray> ImportAsync(
        IServiceProvider scoped, GroupPackageAsk ask, string member, string origin, GroupPackageOutcome outcome, Func<int, Task> progress,
        CancellationToken cancellation)
    {
        (CollaborationCaller caller, RequestPrincipal principal) =
            await CollaborationCaller.CarryingAsync(scoped, member, origin, cancellation).ConfigureAwait(false);
        JsonArray messages = [$"Starting import of items from EPK item '{ask.Package}' to group '{ask.GroupTitle}'."];
        (string file, bool copy) = await OpenAsync(scoped, caller, ask.Package!, cancellation).ConfigureAwait(false);

        try
        {
            await new GroupPackage(caller, Scratch, settings.ScenePackageMaximumBytes).ImportAsync(
                ask, file, principal.Authorization.Allows(Privilege.AdminManageAllContent), outcome, progress, cancellation).ConfigureAwait(false);
        }
        finally
        {
            if (copy)
            {
                File.Delete(file);
            }
        }

        messages.Add(outcome.Written().ToJsonString());

        // What failed can only be tried again from the package, so it goes only when nothing did.
        if (!ask.Keep && outcome.Failed.Count == 0)
        {
            try
            {
                string owner = CollabJson.Text(await caller.GetAsync($"/sharing/rest/content/items/{ask.Package}", cancellation).ConfigureAwait(false), "owner") ?? member;
                await caller.FormAsync(CollaborationCaller.OwnerPath(owner, ask.Package!) + "/delete", cancellation).ConfigureAwait(false);
                messages.Add($"Deleted Export Package item with id '{ask.Package}'.");
            }
            catch (CollaborationException refused)
            {
                messages.Add($"The Export Package item with id '{ask.Package}' was not deleted: {refused.Message}");
            }
        }

        Carried(ask.GroupTitle, "imported", outcome.Done.Count, outcome.Skipped.Count, outcome.Failed.Count);
        return messages;
    }

    private static async Task AuditAsync(
        IServiceProvider scoped, string member, string action, GroupPackageAsk ask, GroupPackageOutcome outcome, Guid operation, CancellationToken cancellation)
    {
        (Principal Principal, PasswordHash? Credential)? found =
            await scoped.GetRequiredService<IIdentityStore>().FindForLoginAsync(member, cancellation).ConfigureAwait(false);
        await scoped.GetRequiredService<IAuditLog>().RecordAsync(
            new AuditEvent(found?.Principal.Id ?? Guid.Empty, member, null, action, ask.Group.ToString("N"),
                JsonSerializer.Serialize(new
                {
                    group = ask.GroupTitle, operation, done = outcome.Done.Count, skipped = outcome.Skipped.Count, failed = outcome.Failed.Count,
                }), outcome.Failed.Count == 0), cancellation).ConfigureAwait(false);
    }
}
