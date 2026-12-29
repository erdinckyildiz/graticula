using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Collaboration;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// ArcGIS Enterprise's Export Group Content and Import Group Content — ADR-383: <c>community/groups/{id}/export</c>,
/// <c>import</c> and <c>importPreview/{item}</c>, and <c>portals/{id}/jobs/{job}</c>, which says how one is going.
/// </summary>
/// <remarks>For the group's owner and an administrator, as there; a manager of the group is neither.</remarks>
internal static partial class PortalEndpoints
{
    /// <summary>The folder a package, and what is imported, goes in when none is named — ArcGIS's.</summary>
    private const string ExportsFolder = "Exports";

    private static void MapGroupPackages(WebApplication app)
    {
        string group = $"{Path}/community/groups/{{id:length(32)}}";

        app.MapPost($"{group}/export", ExportGroupAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{group}/import", ImportGroupAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        Discoverable(app, $"{group}/importPreview/{{item:length(32)}}", ImportPreviewAsync)
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        Discoverable(app, $"{Path}/portals/{{id}}/jobs/{{job}}", PortalJobAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
    }

    /// <summary>The group and who asks, or the refusal.</summary>
    private static async Task<(GroupSummary? Group, RequestPrincipal Current, IResult? Refusal)> CarriedGroupAsync(
        HttpContext context, IGroupDirectory groups, string id, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return (null, current, PortalError(403, "Send a token to carry a group's content from another site."));
        }

        if (await GroupByIdAsync(context, groups, id, cancellation).ConfigureAwait(false) is not { } group)
        {
            return (null, current, NoGroup(id));
        }

        return group.Standing == GroupStanding.Owner || current.Authorization.Allows(Privilege.AdminManageAllContent)
            ? (group, current, null)
            : (null, current, PortalError(403, "A group's content is exported and imported by the group's owner or an administrator."));
    }

    private static string[] ItemIdsOf(string said) =>
        [.. said.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(i => i.ToLowerInvariant()).Distinct()];

    /// <summary>The folder a request names: an id of the caller's, <c>/</c>, or a name; or why not.</summary>
    private static async Task<(string? Folder, bool ByName, string? Refusal)> CarriedFolderAsync(
        HttpContext context, RequestPrincipal current, string folderId, string name, CancellationToken cancellation)
    {
        if (folderId == "/")
        {
            return ("/", false, null);
        }

        if (folderId.Length > 0)
        {
            return Guid.TryParse(folderId, out Guid folder)
                && await context.RequestServices.GetRequiredService<Graticula.Platform.Catalog.IContentFolderStore>().FindAsync(folder, cancellation)
                    .ConfigureAwait(false) is { } found && found.Owner == current.Principal.Id
                ? (folder.ToString("N"), false, null)
                : (null, false, "The folder does not exist.");
        }

        return name.Length > 128 ? (null, false, "A folder's name is at most 128 characters.") : (name.Length == 0 ? ExportsFolder : name, true, null);
    }

    private static async Task<IResult> ExportGroupAsync(HttpContext context, IGroupDirectory groups, string id, CancellationToken cancellation)
    {
        (GroupSummary? found, RequestPrincipal current, IResult? refusal) = await CarriedGroupAsync(context, groups, id, cancellation).ConfigureAwait(false);

        if (found is not { } group)
        {
            return refusal!;
        }

        IFormCollection form = await FormOf(context, cancellation).ConfigureAwait(false);
        GroupPackages packages = context.RequestServices.GetRequiredService<GroupPackages>();
        string title = group.Title ?? group.Name;
        string[] only = ItemIdsOf(First(form, context, "itemIdList"));

        if (Flag(form, context, "previewOnly"))
        {
            try
            {
                (CollaborationCaller caller, RequestPrincipal principal) = await CollaborationCaller.CarryingAsync(
                    context.RequestServices, current.Principal.Name, Origin(context), cancellation).ConfigureAwait(false);
                List<GroupPackage.Offer> offers = await new GroupPackage(caller, packages.Scratch, 0).OffersAsync(
                    group.Id, principal.Authorization.Allows(Privilege.AdminManageAllContent), cancellation).ConfigureAwait(false);
                offers = [.. offers.Where(o => only.Length == 0 || only.Contains(o.Id))];
                List<GroupPackage.Offer> carried = [.. offers.Where(o => o.Form is not null)];

                return Results.Json(new
                {
                    total = carried.Count,
                    start = 1,
                    num = carried.Count,
                    nextStart = -1,
                    results = carried.Select(o => new
                    {
                        id = o.Id, type = o.Type, title = o.Title, size = CollabJson.Number(o.Item, "size", -1), owner = CollabJson.Text(o.Item, "owner"),
                        created = o.Item["created"], modified = o.Item["modified"], canExport = true,
                    }),
                    itemsSkipped = offers.Where(o => o.Form is null).Select(o => GroupPackageOutcome.Line(o.Id, o.Title, o.Type, o.Why)),
                });
            }
            catch (CollaborationException refused)
            {
                return PortalError(refused.Status, refused.Message);
            }
        }

        string fileName = First(form, context, "outputFilename");

        if (fileName.Length > 180)
        {
            return PortalError(400, "A package's name is at most 180 characters.");
        }

        fileName = System.IO.Path.GetFileName(fileName.Replace('\\', '/'));

        if (fileName.Length == 0)
        {
            string stem = string.Concat(title.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            fileName = $"{(stem.Length > 120 ? stem[..120] : stem)}_{DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}";
        }

        fileName = fileName.EndsWith(".epk", StringComparison.OrdinalIgnoreCase) ? fileName : fileName + ".epk";
        (string? folder, bool byName, string? unknown) = await CarriedFolderAsync(
            context, current, First(form, context, "exportContentFolderId"), First(form, context, "exportContentFolder"), cancellation).ConfigureAwait(false);

        if (unknown is not null)
        {
            return PortalError(400, unknown);
        }

        GroupPackageAsk ask = new(false, group.Id, title, only, Folder: folder, FolderByName: byName, FileName: fileName);

        if (Flag(form, context, "async"))
        {
            return await QueuedAsync(context, current, ask, cancellation).ConfigureAwait(false);
        }

        // ArcGIS's rule: without a job the answer is the file, which a JSON answer cannot be.
        if (First(form, context, "f") is "json" or "pjson")
        {
            return PortalError(400, "Ask with async=true to be answered in JSON, or with f=html to be answered with the package itself.");
        }

        try
        {
            GroupPackageOutcome outcome = new(false);
            (string? file, _, _) = await packages.ExportAsync(
                context.RequestServices, ask, current.Principal.Name, Origin(context), outcome, _ => Task.CompletedTask, cancellation).ConfigureAwait(false);

            if (file is null)
            {
                return Results.Json(outcome.Written());
            }

            FileStream package = new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            return Results.File(package, "application/octet-stream", fileName);
        }
        catch (CollaborationException refused)
        {
            return PortalError(refused.Status, refused.Message);
        }
    }

    private static async Task<IResult> ImportGroupAsync(HttpContext context, IGroupDirectory groups, string id, CancellationToken cancellation)
    {
        (GroupSummary? found, RequestPrincipal current, IResult? refusal) = await CarriedGroupAsync(context, groups, id, cancellation).ConfigureAwait(false);

        if (found is not { } group)
        {
            return refusal!;
        }

        IFormCollection form = await FormOf(context, cancellation).ConfigureAwait(false);

        if (!Guid.TryParse(First(form, context, "itemId"), out Guid package))
        {
            return PortalError(400, "'itemId' names the export package's item. Add the .epk file as an item first.");
        }

        if (Flag(form, context, "previewOnly"))
        {
            return await PreviewedAsync(context, current, package.ToString("N"), 1, 100, cancellation).ConfigureAwait(false);
        }

        string receiver = First(form, context, "folderOwnerUsername");
        string? given = receiver.Length > 0 && !string.Equals(receiver, current.Principal.Name, StringComparison.OrdinalIgnoreCase) ? receiver : null;

        if (given is not null && !current.Authorization.Allows(Privilege.AdminManageAllContent))
        {
            return PortalError(403, "Putting items into another member's folder is for an administrator who may manage all content.");
        }

        string folderId = First(form, context, "folderId");
        (string? folder, bool byName, string? unknown) = given is not null
            ? (folderId.Length > 0 ? folderId : First(form, context, "importContentFolder") is { Length: > 0 } theirs ? theirs : "/", false, null)
            : await CarriedFolderAsync(context, current, folderId, First(form, context, "importContentFolder"), cancellation).ConfigureAwait(false);

        if (unknown is not null)
        {
            return PortalError(400, unknown);
        }

        GroupPackageAsk ask = new(
            true, group.Id, group.Title ?? group.Name, ItemIdsOf(First(form, context, "itemIdList")), package.ToString("N"),
            Flag(form, context, "overwriteExistingItems"), Flag(form, context, "keepPackageItemAfterImport"), folder, byName, given);

        // Read now, so that a file which is not a package is refused here and not by a job later.
        if (await UnreadableAsync(context, current, ask.Package!, cancellation).ConfigureAwait(false) is { } unreadable)
        {
            return unreadable;
        }

        if (Flag(form, context, "async"))
        {
            return await QueuedAsync(context, current, ask, cancellation).ConfigureAwait(false);
        }

        try
        {
            (_, _, GroupPackageOutcome outcome) = await context.RequestServices.GetRequiredService<GroupPackages>().CarryAsync(
                context.RequestServices, ask, current.Principal.Name, Origin(context), Guid.NewGuid(), _ => Task.CompletedTask, cancellation)
                .ConfigureAwait(false);
            JsonObject answer = outcome.Written();
            answer["success"] = outcome.Failed.Count == 0;
            return Results.Json(answer);
        }
        catch (CollaborationException refused)
        {
            return PortalError(refused.Status, refused.Message);
        }
    }

    private static async Task<IResult> ImportPreviewAsync(
        HttpContext context, IGroupDirectory groups, string id, string item, CancellationToken cancellation)
    {
        (GroupSummary? found, RequestPrincipal current, IResult? refusal) = await CarriedGroupAsync(context, groups, id, cancellation).ConfigureAwait(false);

        if (found is null)
        {
            return refusal!;
        }

        IFormCollection form = await FormOf(context, cancellation).ConfigureAwait(false);
        int start = int.TryParse(First(form, context, "start"), CultureInfo.InvariantCulture, out int from) ? Math.Max(1, from) : 1;
        int num = int.TryParse(First(form, context, "num"), CultureInfo.InvariantCulture, out int many) ? Math.Clamp(many, 1, 100) : 25;
        return await PreviewedAsync(context, current, item, start, num, cancellation).ConfigureAwait(false);
    }

    private static async Task<IResult?> UnreadableAsync(HttpContext context, RequestPrincipal current, string item, CancellationToken cancellation)
    {
        IResult answered = await PreviewedAsync(context, current, item, 1, 0, cancellation).ConfigureAwait(false);
        return answered is IStatusCodeHttpResult { StatusCode: >= 400 } or not Microsoft.AspNetCore.Http.HttpResults.JsonHttpResult<JsonObject> ? answered : null;
    }

    private static async Task<IResult> PreviewedAsync(
        HttpContext context, RequestPrincipal current, string item, int start, int num, CancellationToken cancellation)
    {
        GroupPackages packages = context.RequestServices.GetRequiredService<GroupPackages>();

        try
        {
            (CollaborationCaller caller, _) = await CollaborationCaller.CarryingAsync(
                context.RequestServices, current.Principal.Name, Origin(context), cancellation).ConfigureAwait(false);
            (string file, bool copy) = await packages.OpenAsync(context.RequestServices, caller, item, cancellation).ConfigureAwait(false);

            try
            {
                return Results.Json(await new GroupPackage(caller, packages.Scratch, 0).PreviewAsync(
                    GroupPackage.Manifest(file), item, start, num, cancellation).ConfigureAwait(false));
            }
            finally
            {
                if (copy)
                {
                    File.Delete(file);
                }
            }
        }
        catch (CollaborationException refused)
        {
            return PortalError(refused.Status, refused.Message);
        }
    }

    private static async Task<IResult> QueuedAsync(
        HttpContext context, RequestPrincipal current, GroupPackageAsk ask, CancellationToken cancellation)
    {
        IJobStore jobs = context.RequestServices.GetRequiredService<IJobStore>();
        IReadOnlyList<JobRecord> going = await jobs.ListAsync(current.Principal.Id, false, true, cancellation).ConfigureAwait(false);

        if (going.Count(j => j.Kind == JobKind.GroupPackage) >= GroupPackages.MostAtOnce)
        {
            return PortalError(429, "You have several exports or imports going. Wait for one to end.");
        }

        string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        JobRecord job = await jobs.CreateAsync(
            current.Principal.Id, JobKind.GroupPackage, ask.GroupTitle, new JsonObject
            {
                ["ask"] = ask.Written(), ["member"] = current.Principal.Name, ["origin"] = Origin(context),
                ["key"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))),
            }.ToJsonString(), cancellation).ConfigureAwait(false);
        context.RequestServices.GetRequiredService<JobSignal>().Wake(JobKind.GroupPackage);
        return Results.Ok(new { jobId = job.Id.ToString("N"), key });
    }

    /// <summary>How a job is going — for whoever asked for it, an administrator, and a member who has its key.</summary>
    private static async Task<IResult> PortalJobAsync(HttpContext context, string id, string job, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!IsThisPortal(context, id))
        {
            return Unknown("Portal");
        }

        if (current.Principal.IsAnonymous || !Guid.TryParse(job, out Guid wanted))
        {
            return Unknown("Job");
        }

        IFormCollection form = await FormOf(context, cancellation).ConfigureAwait(false);
        string key = First(form, context, "key");
        JobRecord? found = await context.RequestServices.GetRequiredService<IJobStore>().FindAsync(
            wanted, current.Principal.Id, key.Length > 0 || current.Authorization.Allows(Privilege.AdminManageAllContent), cancellation).ConfigureAwait(false);

        if (found is not { Kind: JobKind.GroupPackage } record || JsonNode.Parse(record.Detail ?? "{}") is not JsonObject detail)
        {
            return Unknown("Job");
        }

        bool allowed = record.Owner == current.Principal.Id || current.Authorization.Allows(Privilege.AdminManageAllContent)
            || (key.Length > 0 && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))),
                Encoding.UTF8.GetBytes(CollabJson.Text(detail, "key") ?? string.Empty)));

        if (!allowed)
        {
            return Unknown("Job");
        }

        JsonObject ask = CollabJson.Object(detail, "ask");
        JsonArray messages = CollabJson.Array(detail, "messages").DeepClone().AsArray();

        if (record.Failure is { } why)
        {
            messages.Add(why);
        }

        return Results.Json(new JsonObject
        {
            ["id"] = record.Id.ToString("N"),
            ["definition"] = new JsonObject
            {
                ["type"] = CollabJson.Flag(ask, "import") ? "import" : "export", ["operationId"] = record.Id.ToString("N"),
                ["groupId"] = ask["group"]?.DeepClone(), ["groupTitle"] = ask["groupTitle"]?.DeepClone(),
            },
            ["status"] = record.Status switch
            {
                JobStatus.Queued => "queued",
                JobStatus.Running => "processing",
                JobStatus.Done => "completed",

                // enum-default-is-deliberate: a run that was stopped, and any state a newer server has, did not do what was asked.
                _ => "failed",
            },
            ["progress"] = record.Progress,
            ["created"] = record.Created.ToUnixTimeMilliseconds(),
            ["modified"] = (record.Finished ?? record.Started ?? record.Created).ToUnixTimeMilliseconds(),
            ["messages"] = messages,
            ["outcome"] = detail["outcome"]?.DeepClone(),
            ["result"] = detail["result"]?.DeepClone(),
        });
    }
}
