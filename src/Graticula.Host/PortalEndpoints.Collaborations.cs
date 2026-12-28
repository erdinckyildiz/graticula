using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Collaboration;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Distributed collaborations — <c>portals/{id}/collaborations</c> and everything under it, and the channel a guest reaches
/// its host by (ADR-372).
/// </summary>
/// <remarks>
/// The operations, their parameters and their answers are those ArcGIS Enterprise 12.2's REST reference documents, and
/// <c>updateItemDeletePolicy</c>, <c>configSync</c> and <c>schedule</c> are those the ArcGIS API for Python calls, so a script
/// written for a portal administers a collaboration here. What crosses between the two servers is this product's own,
/// because Esri's is not published: a collaboration is between two Graticula deployments.
/// </remarks>
internal static partial class PortalEndpoints
{
    private const string CollaborationsRefused = "Collaborations are managed by an administrator of the organization.";

    private static void MapCollaborations(WebApplication app)
    {
        string root = $"{Path}/portals/{{id}}";
        string one = $"{root}/collaborations/{{collaboration}}";
        string shelf = $"{one}/workspaces/{{workspace}}";

        void Read(string pattern, Delegate handler) => Discoverable(app, pattern, handler).Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();
        void Write(string pattern, Delegate handler) => app.MapPost(pattern, handler).Governed(SharingGovernedExtensions.ByPrivilege).DisableAntiforgery();

        Read($"{root}/collaborations", ListCollaborationsAsync);
        Write($"{root}/createCollaboration", CreateCollaborationAsync);
        Write($"{root}/validateCollaborationInvitation", ValidateInvitationAsync);
        Write($"{root}/acceptCollaborationInvitation", AcceptInvitationAsync);
        Write($"{root}/validateInvitationResponse", (HttpContext h, string id, CancellationToken t) => ValidateResponseAsync(h, id, null, t));

        Read(one, CollaborationAsync);
        Write($"{one}/updateInfo", UpdateCollaborationAsync);
        Write($"{one}/delete", DeleteCollaborationAsync);
        Write($"{one}/removeParticipation", LeaveCollaborationAsync);
        Read($"{one}/configSync", RefreshCollaborationAsync);
        Write($"{one}/addWorkspace", AddWorkspaceAsync);
        Write($"{one}/inviteParticipant", InviteParticipantAsync);
        Read($"{one}/exportInvitationResponse", ExportResponseAsync);
        Write($"{one}/validateInvitationResponse", (HttpContext h, string id, string collaboration, CancellationToken t) =>
            ValidateResponseAsync(h, id, collaboration, t));
        Write($"{one}/importInvitationResponse", ImportResponseAsync);

        Read($"{one}/invitations", CollaborationInvitationsAsync);
        Read($"{one}/invitations/{{invitation}}", InvitationAsync);
        Write($"{one}/invitations/{{invitation}}/refresh", RefreshInvitationAsync);
        Write($"{one}/invitations/{{invitation}}/invalidate", InvalidateInvitationAsync);

        Read($"{one}/participants", CollaborationParticipantsAsync);
        Read($"{one}/participants/{{participant}}", ParticipantAsync);
        Write($"{one}/participants/{{participant}}/updateParticipantAccessModes", UpdateAccessAsync);
        Write($"{one}/participants/{{participant}}/updateInfo", UpdateParticipantAsync);
        Write($"{one}/participants/{{participant}}/updateItemDeletePolicy", UpdateRetentionAsync);
        Write($"{one}/participants/{{participant}}/remove", RemoveParticipantAsync);

        Read($"{one}/workspaces", WorkspacesAsync);
        Read(shelf, WorkspaceAsync);
        Write($"{shelf}/updateInfo", UpdateWorkspaceAsync);
        Write($"{shelf}/delete", DeleteWorkspaceAsync);
        Write($"{shelf}/updatePortalGroupLink", UpdateGroupLinkAsync);
        Write($"{shelf}/removePortalGroupLink", RemoveGroupLinkAsync);
        Write($"{shelf}/updateServiceProxyConfig", UpdateServiceProxyAsync);
        Write($"{shelf}/deleteServiceProxyConfig", DeleteServiceProxyAsync);
        Write($"{shelf}/sync", SyncWorkspaceAsync);
        Read($"{shelf}/syncStatus", SyncStatusAsync);
        Read($"{shelf}/syncStatus/{{sync}}", SyncDetailAsync);
        Read($"{one}/workspaces/syncStatus/{{sync}}", (HttpContext h, string id, string collaboration, string sync, CancellationToken t) =>
            SyncDetailAsync(h, id, collaboration, string.Empty, sync, t));
        Read($"{shelf}/schedule", ScheduleAsync);

        foreach (string act in new[] { "update", "pause", "resume", "delete" })
        {
            Write($"{shelf}/schedule/{act}", (HttpContext h, string id, string collaboration, string workspace, CancellationToken t) =>
                ChangeScheduleAsync(h, id, collaboration, workspace, act, t));
        }

        // Studio's marks on the items that came from another organisation: the caller's own reading decides which it knows.
        app.MapGet($"{root}/collaborationItems", CollaborationItemsAsync).Governed(SharingGovernedExtensions.ByFiltering);

        // Asked by the other server, never by a person: the signature in its header is what admits it (ADR-372 §5.4).
        app.MapPost($"{Path}/collaborations/{{collaboration}}/channel/{{operation}}", ChannelAsync)
            .Governed("a collaboration's shared key, whatever the service's sharing").DisableAntiforgery();
    }

    // -------------------------------------------------------------------------------------------------------- shared

    private static CollaborationWork Work(HttpContext context) => context.RequestServices.GetRequiredService<CollaborationWork>();

    /// <summary>Runs one operation for an administrator, and says a refusal the way the portal does.</summary>
    private static async Task<IResult> CollaboratingAsync(HttpContext context, string portal, Func<IFormCollection, CollaborationStore, Task<IResult>> act)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!IsThisPortal(context, portal))
        {
            return PortalError(400, "This is another organization's id.");
        }

        if (current.Principal.IsAnonymous || !current.Authorization.IsAdministrator || current.HomeOrganisation is not null)
        {
            return PortalError(403, CollaborationsRefused);
        }

        if (!HttpMethods.IsGet(context.Request.Method) && VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change a collaboration from another site.");
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false) : FormCollection.Empty;

        try
        {
            return await act(form, Work(context).Store).ConfigureAwait(false);
        }
        catch (CollaborationException refused)
        {
            return PortalError(refused.Status, refused.Message);
        }
    }

    private static Guid IdOf(string text) => Guid.TryParse(text, out Guid id) ? id : Guid.Empty;

    private static async Task<Collab> CollabOfAsync(CollaborationStore store, string id, CancellationToken cancellation) =>
        await store.FindAsync(IdOf(id), cancellation).ConfigureAwait(false) is { State: not "ended" } found
            ? found : throw new CollaborationException("There is no such collaboration.", 404);

    /// <summary>A collaboration that runs, or one whose host ended it and whose note is still here.</summary>
    private static async Task<Collab> KnownAsync(CollaborationStore store, string id, CancellationToken cancellation) =>
        await store.FindAsync(IdOf(id), cancellation).ConfigureAwait(false) is { Closed: not null } closed
            ? closed : await CollabOfAsync(store, id, cancellation).ConfigureAwait(false);

    private static async Task<Collab> HostedAsync(CollaborationStore store, string id, CancellationToken cancellation) =>
        await CollabOfAsync(store, id, cancellation).ConfigureAwait(false) is { Hosting: true } found
            ? found : throw new CollaborationException("Only the collaboration's host can do this.", 403);

    private static async Task<CollabWorkspace> ShelfOfAsync(CollaborationStore store, Collab c, string id, CancellationToken cancellation) =>
        (await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Find(w => w.Id == IdOf(id))
            ?? throw new CollaborationException("There is no such workspace in this collaboration.", 404);

    private static async Task<CollabParticipant> TakerOfAsync(CollaborationStore store, Collab c, string id, CancellationToken cancellation) =>
        (await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(p => p.Status != "removed"
            && string.Equals(p.Portal, id == "self" ? CollaborationWork.Self(c) : id, StringComparison.OrdinalIgnoreCase))
            ?? throw new CollaborationException("There is no such participant in this collaboration.", 404);

    private static CollabHere Here(HttpContext context) => new(
        PortalId(context),
        context.Features.Get<TenantFeature>() is { Tenant: { } named } && (!named.IsDefault || named.Name != "Default") ? named.Name : "Graticula",
        Origin(context), Backups.ProductVersion());

    private static string Limited(string text, int most, string what, bool needed)
    {
        if (needed && text.Length == 0)
        {
            throw new CollaborationException($"{what} is required.");
        }

        return text.Length <= most ? text : throw new CollaborationException($"{what} is longer than {most} characters.");
    }

    private static bool? Asked(IFormCollection form, HttpContext context, string name) =>
        First(form, context, name) is { Length: > 0 } text ? bool.TryParse(text, out bool flag) ? flag
            : throw new CollaborationException($"{name} is true or false.") : null;

    private static long? Counted(IFormCollection form, HttpContext context, string name, long least, long most) =>
        First(form, context, name) is not { Length: > 0 } text ? null
            : long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value) && value >= least && value <= most ? value
            : throw new CollaborationException($"{name} is a whole number from {least} to {most}.");

    private static JsonObject ObjectOf(IFormCollection form, HttpContext context, string name)
    {
        if (First(form, context, name) is not { Length: > 0 } text)
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(text) as JsonObject ?? throw new CollaborationException($"{name} is a JSON object.");
        }
        catch (JsonException)
        {
            throw new CollaborationException($"{name} is a JSON object.");
        }
    }

    /// <summary><c>[{"workspace id": "access"}]</c>, as every access parameter of the reference is written.</summary>
    private static Dictionary<Guid, string> AccessOf(IFormCollection form, HttpContext context, string name)
    {
        Dictionary<Guid, string> found = [];

        try
        {
            foreach (JsonObject pair in (JsonNode.Parse(First(form, context, name) is { Length: > 0 } text ? text : "[]") as JsonArray ?? []).OfType<JsonObject>())
            {
                foreach ((string workspace, JsonNode? access) in pair)
                {
                    found[IdOf(workspace)] = CollaborationInvitations.Access(access is JsonValue v && v.TryGetValue(out string? mode) ? mode : null);
                }
            }
        }
        catch (JsonException)
        {
            throw new CollaborationException($"{name} is an array such as [{{\"workspace id\": \"sendAndReceive\"}}].");
        }

        return found;
    }

    private static async Task<byte[]> FileAsync(IFormCollection form, HttpContext context, string name, string json, CancellationToken cancellation)
    {
        const int Most = 1024 * 1024;

        if (form.Files.GetFile(name) is { Length: > 0 } file)
        {
            if (file.Length > Most)
            {
                throw new CollaborationException("The file is too large to be a collaboration's.");
            }

            using MemoryStream to = new();
            await file.CopyToAsync(to, cancellation).ConfigureAwait(false);
            return to.ToArray();
        }

        return First(form, context, json) is { Length: > 0 and < Most } text ? Encoding.UTF8.GetBytes(text)
            : throw new CollaborationException($"Send the file as {name}.");
    }

    private static Task SaidAsync(HttpContext context, Collab c, string action, object detail, CancellationToken cancellation) => AdminEndpoints.AuditAsync(
        context, context.RequestServices.GetRequiredService<IAuditLog>(), "collaboration." + action, c.Name, AdminEndpoints.Detail(detail), true, cancellation);

    private static readonly object Done = new { success = true };

    private static long Millis(DateTimeOffset at) => at.ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------------------------------------- collaborations

    private sealed record Told(object Document, string Name, string Description);

    /// <summary>One filter of the 12.1 list: <c>name:"Fire"</c>.</summary>
    private static Func<string, string, bool> Filtered(string text)
    {
        if (text.Length == 0)
        {
            return (_, _) => true;
        }

        Match read = Regex.Match(text, "^\\s*(name|description)\\s*:\\s*\"([^\"]*)\"\\s*$", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

        if (!read.Success)
        {
            throw new CollaborationException("filter is a field, a colon and a term in double quotation marks, such as name:\"Fire\". The fields are name and description.");
        }

        string term = read.Groups[2].Value;
        bool name = read.Groups[1].Value.Equals("name", StringComparison.OrdinalIgnoreCase);
        return (n, d) => (name ? n : d).Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private static int FailuresInARow(IEnumerable<CollabSync> newestFirst) =>
        newestFirst.Where(s => s.Ended is not null).TakeWhile(s => s.Status != "completed").Count();

    private static async Task<object> DescribeAsync(HttpContext context, CollaborationStore store, Collab c, CancellationToken cancellation)
    {
        List<CollabParticipant> all = await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);
        CollabParticipant? host = all.Find(p => p.Hosting);
        List<CollabInvitation> invitations = c.Hosting ? await store.InvitationsAsync(c.Id, cancellation).ConfigureAwait(false) : [];
        int failures = 0;
        DateTimeOffset? succeeded = null;
        HashSet<string> access = [];

        foreach (CollabWorkspace w in await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false))
        {
            List<CollabSync> syncs = await store.SyncsAsync(w.Id, 50, cancellation).ConfigureAwait(false);
            failures = Math.Max(failures, FailuresInARow(syncs));

            if (syncs.Find(s => s.Status == "completed")?.Ended is { } last && (succeeded is null || last > succeeded))
            {
                succeeded = last;
            }

            if ((await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false)).Find(l => l.Portal == CollaborationWork.Self(c)) is { } mine)
            {
                access.Add(mine.Access);
            }
        }

        return new
        {
            id = c.Id.ToString("N"),
            name = c.Name,
            description = c.Description,
            collaborationHostPortalId = c.HostPortal,
            config = new { ownerUsername = CollabJson.Text(c.Config, "ownerUsername") },
            created = Millis(c.Created),
            modified = Millis(c.Changed),
            accountId = PortalId(context),
            lastSyncFailureCount = failures,
            hostOrganizationName = c.HostName,
            hostOrganizationContact = CollabJson.Text(host?.Config, "contactEmailAddress"),
            hostOrganizationType = $"Graticula {CollabJson.Text(host?.Config, "portalVersion")}".TrimEnd(),
            invitationsPendingCount = invitations.Count(i => i.Status == "host_created"),

            // This server's own, beside the reference's: which side this is, how it stands, and where the host is.
            role = c.Hosting ? "host" : "guest",
            state = c.State,
            ended = c.Closed,
            receivedItemsDeleted = c.Closed is null ? (bool?)null : CollabJson.Text(CollabJson.Object(c.Config, "received"), "received") == "remove",
            accessModes = access.Order(StringComparer.Ordinal),
            lastSyncSuccess = succeeded is { } at ? Millis(at) : -1,
            organizationNames = all.Where(p => p.Status != "removed" && p.Portal != CollaborationWork.Self(c)).Select(p => p.Name),
            hostUrl = c.HostUrl,
            participantsCount = all.Count(p => p.Status != "removed"),
            problem = c.Hosting || c.Closed is not null ? null : context.RequestServices.GetService<CollaborationScheduler>()?.Problem(c.Id),
        };
    }

    private static Task<IResult> ListCollaborationsAsync(HttpContext context, string id, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Func<string, string, bool> wanted = Filtered(First(form, context, "filter"));
            List<object> found = [];
            List<object> closed = [];

            foreach (Collab c in await store.CollaborationsAsync(cancellation).ConfigureAwait(false))
            {
                if ((c.State != "ended" || c.Closed is not null) && wanted(c.Name, c.Description))
                {
                    (c.Closed is null ? found : closed).Add(await DescribeAsync(context, store, c, cancellation).ConfigureAwait(false));
                }
            }

            PortalPage.Page page = PortalPage.Of(found, context, form);
            return Results.Ok(new
            {
                total = page.Total, start = page.Start, num = page.Num, nextStart = page.NextStart, collaborations = page.Results,

                // Beside the list and not in it: a script asks each collaboration of the list for its workspaces.
                endedCollaborations = closed,
            });
        });

    private static Task<IResult> CollaborationAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) => Results.Ok(await DescribeAsync(
            context, store, await KnownAsync(store, collaboration, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false)));

    private static JsonObject ContactOf(IFormCollection form, HttpContext context, string prefix) => new()
    {
        ["contactFirstname"] = Limited(First(form, context, prefix + "ContactFirstname"), 100, "The contact's first name", false),
        ["contactLastname"] = Limited(First(form, context, prefix + "ContactLastname"), 100, "The contact's last name", false),
        ["contactEmailAddress"] = Mail(First(form, context, prefix + "ContactEmailAddress")),
    };

    private static string Mail(string text) => text.Length == 0 || (text.Length <= 200 && Regex.IsMatch(text, "^[^@\\s]+@[^@\\s]+$", RegexOptions.None, TimeSpan.FromSeconds(1)))
        ? text : throw new CollaborationException("The contact's email address is not an address.");

    private static Task<IResult> CreateCollaborationAsync(HttpContext context, string id, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
            CollabHere here = Here(context);

            // Its guests will be asked to reach it: an address no guest may use is said now rather than in the invitation.
            string url = Work(context).Client.Address(here.Url);
            string workspace = Limited(First(form, context, "workspaceName"), 100, "The workspace's name", true);
            string workspaceSays = Limited(First(form, context, "workspaceDescription"), 250, "The workspace's description", false);
            string access = CollaborationInvitations.Access(First(form, context, "accessMode") is { Length: > 0 } mode ? mode : "sendAndReceive");
            Guid? group = First(form, context, "portalGroupId") is { Length: > 0 } asked
                ? await LinkableAsync(context, store, IdOf(asked), Guid.Empty, cancellation).ConfigureAwait(false) : null;
            JsonObject about = CollaborationWork.Config(new JsonObject { ["portalVersion"] = here.Version }, ContactOf(form, context, "host"));
            Collab made = new(
                Guid.NewGuid(), Limited(First(form, context, "name"), 100, "The collaboration's name", true),
                Limited(First(form, context, "description"), 250, "The collaboration's description", false), true, "active", here.Portal, url, here.Name,
                new JsonObject { ["self"] = here.Portal, ["ownerUsername"] = current.Principal.Name }, current.QualifiedName, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

            if ((await store.CollaborationsAsync(cancellation).ConfigureAwait(false)).Exists(c =>
                c.State != "ended" && string.Equals(c.Name, made.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return PortalError(409, $"There is already a collaboration called '{made.Name}'.");
            }

            await store.SaveAsync(made, cancellation).ConfigureAwait(false);
            await store.SaveAsync(
                new CollabParticipant(made.Id, here.Portal, true, "active", url, here.Name, about, null, null, null, default, default), cancellation).ConfigureAwait(false);
            CollabWorkspace first = new(Guid.NewGuid(), made.Id, workspace, workspaceSays, Sizes(form, context, []), null, default, default);
            await store.SaveAsync(first, cancellation).ConfigureAwait(false);
            await store.SaveAsync(
                new CollabLink(first.Id, here.Portal, access, group, group is not null, Sending(form, context, []), group is null ? null : current.Principal.Name,
                    group is null ? null : Origin(context), null), cancellation).ConfigureAwait(false);
            await SaidAsync(context, made, "create", new { workspace }, cancellation).ConfigureAwait(false);

            return Results.Ok(new
            {
                success = true, collaboration = await DescribeAsync(context, store, made, cancellation).ConfigureAwait(false),
                collaborationWorkspaceId = first.Id.ToString("N"),
            });
        });

    private static Task<IResult> UpdateCollaborationAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            JsonObject config = CollabJson.Copy(c.Config);

            if (CollabJson.Text(ObjectOf(form, context, "config"), "ownerUsername") is { Length: > 0 and <= 200 } owner)
            {
                config["ownerUsername"] = owner;
            }

            Collab next = c with
            {
                Name = form.ContainsKey("name") ? Limited(First(form, context, "name"), 100, "The collaboration's name", true) : c.Name,
                Description = form.ContainsKey("description") ? Limited(First(form, context, "description"), 250, "The collaboration's description", false) : c.Description,
                Config = config,
            };
            await store.SaveAsync(next, cancellation).ConfigureAwait(false);
            await SaidAsync(context, next, "update", new { was = c.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        });

    private static IResult Ended(List<string> left) => Results.Ok(new { success = true, notRemoved = left });

    private static Task<IResult> DeleteCollaborationAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            List<string> left = await Work(context).EndAsync(context.RequestServices, c, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "delete", new { notRemoved = left }, cancellation).ConfigureAwait(false);
            return Ended(left);
        });

    private static Task<IResult> LeaveCollaborationAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await KnownAsync(store, collaboration, cancellation).ConfigureAwait(false);

            if (c.Hosting)
            {
                return PortalError(400, "The host does not leave its own collaboration. Delete it to end it for everybody.");
            }

            List<string> left = await context.RequestServices.GetRequiredService<CollaborationSync>()
                .LeaveAsync(context.RequestServices, c, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "leave", new { notRemoved = left }, cancellation).ConfigureAwait(false);
            return Ended(left);
        });

    private static Task<IResult> RefreshCollaborationAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false);

            if (!c.Hosting)
            {
                context.RequestServices.GetService<CollaborationScheduler>()?.Wake(c.Id);
                await context.RequestServices.GetRequiredService<CollaborationSync>().RefreshAsync(context.RequestServices, c, cancellation).ConfigureAwait(false);
            }

            return Results.Ok(Done);
        });

    // ---------------------------------------------------------------------------------------------------- invitations

    private static object Describe(CollabInvitation i) => new
    {
        id = i.Id.ToString("N"),
        collaborationId = i.Collaboration.ToString("N"),
        hostPortalId = CollabJson.Text(CollabJson.Object(i.Body, "invitationRequest"), "hostPortalId"),
        guestPortalId = i.GuestPortal ?? "unknown",
        guestPortalUrl = i.GuestUrl,
        status = i.Status,
        config = new { invitationRequestFilename = CollaborationInvitations.FileName(i) },
        invitationString = i.Body.ToJsonString(),
        created = Millis(i.Created),
        modified = Millis(i.Changed),
        expiration = Millis(i.Expires),
    };

    private static IResult Download(JsonObject body, string name) =>
        Results.File(JsonSerializer.SerializeToUtf8Bytes(body, IndentedFile), "application/octet-stream", name);

    private static readonly JsonSerializerOptions IndentedFile = new() { WriteIndented = true };

    private static Task<IResult> InviteParticipantAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            Dictionary<Guid, string> access = AccessOf(form, context, "collaborationWorkspacesParticipantConfigJSON");
            HashSet<Guid> known = [.. (await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Select(w => w.Id)];

            if (access.Count == 0 || access.Keys.Any(w => !known.Contains(w)))
            {
                return PortalError(400, "Say what the organization may do in at least one workspace of this collaboration.");
            }

            CollabInvitation made = await context.RequestServices.GetRequiredService<CollaborationInvitations>().InviteAsync(
                c, Here(context), First(form, context, "guestPortalUrl"), access, (int)(Counted(form, context, "expiration", 1, CollaborationInvitations.MostHours) ?? 24),
                cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "invite", new { guest = made.GuestUrl }, cancellation).ConfigureAwait(false);
            return Download(made.Body, CollaborationInvitations.FileName(made));
        });

    private static Task<IResult> CollaborationInvitationsAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            return Results.Ok(new { collaborationInvitations = (await store.InvitationsAsync(c.Id, cancellation).ConfigureAwait(false)).Select(Describe) });
        });

    private static async Task<CollabInvitation> InvitationOfAsync(CollaborationStore store, Collab c, string id, CancellationToken cancellation) =>
        (await store.InvitationsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(i => i.Id == IdOf(id))
            ?? throw new CollaborationException("There is no such invitation.", 404);

    private static Task<IResult> InvitationAsync(HttpContext context, string id, string collaboration, string invitation, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) => Results.Ok(Describe(await InvitationOfAsync(
            store, await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false), invitation, cancellation).ConfigureAwait(false))));

    private static Task<IResult> RefreshInvitationAsync(HttpContext context, string id, string collaboration, string invitation, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            CollabInvitation again = await context.RequestServices.GetRequiredService<CollaborationInvitations>().AgainAsync(
                c, Here(context), await InvitationOfAsync(store, c, invitation, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "invitation.renew", new { guest = again.GuestUrl }, cancellation).ConfigureAwait(false);
            return Download(again.Body, CollaborationInvitations.FileName(again));
        });

    private static Task<IResult> InvalidateInvitationAsync(HttpContext context, string id, string collaboration, string invitation, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            CollabInvitation gone = await InvitationOfAsync(store, c, invitation, cancellation).ConfigureAwait(false);
            await store.DeleteInvitationAsync(gone.Id, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "invitation.remove", new { guest = gone.GuestUrl }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        });

    private static Task<IResult> ValidateInvitationAsync(HttpContext context, string id, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, _) =>
        {
            JsonObject asked = await context.RequestServices.GetRequiredService<CollaborationInvitations>().CheckAsync(
                await FileAsync(form, context, "invitationFile", "invitationJSON", cancellation).ConfigureAwait(false), Here(context), cancellation).ConfigureAwait(false);

            // What Studio shows before anything is accepted.
            return Results.Ok(new
            {
                success = true,
                invitation = new
                {
                    collaborationName = CollabJson.Text(asked, "collaborationName"), collaborationDescription = CollabJson.Text(asked, "collaborationDescription"),
                    hostPortalUrl = CollabJson.Text(asked, "hostPortalUrl"), hostPortalName = CollabJson.Text(asked, "hostPortalName"),
                    hostContact = CollabJson.Object(asked, "hostConfig"), workspaces = CollabJson.Array(asked, "workspaces"),
                    expiration = CollabJson.Number(asked, "expiration", 0),
                },
            });
        });

    private static Task<IResult> AcceptInvitationAsync(HttpContext context, string id, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, _) =>
        {
            Collab c = await context.RequestServices.GetRequiredService<CollaborationInvitations>().AcceptAsync(
                await FileAsync(form, context, "invitationFile", "invitationJSON", cancellation).ConfigureAwait(false), Here(context), ContactOf(form, context, "guest"),
                context.Features.Get<RequestPrincipal>()!.QualifiedName, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "accept", new { host = c.HostUrl }, cancellation).ConfigureAwait(false);
            return Results.Ok(new { success = true, collaborationId = c.Id.ToString("N") });
        });

    private static Task<IResult> ExportResponseAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false);
            return c.Hosting || c.Config["response"] is not JsonObject response
                ? PortalError(400, "A guest that accepted an invitation has a response to export, and the host does not.")
                : Download(response, $"collaboration-{new Uri(Origin(context)).Host}.response");
        });

    private static Task<IResult> ValidateResponseAsync(HttpContext context, string id, string? collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab? c = collaboration is null ? null : await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            (CollabInvitation invitation, JsonObject response, _) = await context.RequestServices.GetRequiredService<CollaborationInvitations>().AnsweredAsync(
                await FileAsync(form, context, "invitationResponseFile", "invitationResponseJSON", cancellation).ConfigureAwait(false), c, cancellation).ConfigureAwait(false);
            return Results.Ok(new
            {
                success = true, collaborationId = invitation.Collaboration.ToString("N"), guestPortalUrl = invitation.GuestUrl,
                guestPortalName = CollabJson.Text(response, "guestPortalName"),
            });
        });

    private static Task<IResult> ImportResponseAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            CollabParticipant guest = await context.RequestServices.GetRequiredService<CollaborationInvitations>().TakeInAsync(
                await FileAsync(form, context, "invitationResponseFile", "invitationResponseJSON", cancellation).ConfigureAwait(false), c, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "participant.add", new { guest = guest.Url, name = guest.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(new { success = true, participantId = guest.Portal });
        });

    // --------------------------------------------------------------------------------------------------- participants

    private static object Describe(CollabParticipant p) => new
    {
        collaborationId = p.Collaboration.ToString("N"),
        portalInfo = new { id = p.Portal, url = p.Url, name = p.Name, description = string.Empty, portalType = "onpremises" },
        collaborationRole = p.Hosting ? "Host" : "Guest",
        status = p.Status,
        config = new
        {
            contactEmailAddress = CollabJson.Text(p.Config, "contactEmailAddress"),
            contactFirstname = CollabJson.Text(p.Config, "contactFirstname"),
            contactLastname = CollabJson.Text(p.Config, "contactLastname"),
            canRunAgent = !p.Hosting,
            portalVersion = CollabJson.Text(p.Config, "portalVersion"),
            lastConfigSync = p.Seen is { } seen ? Millis(seen) : (long?)null,
            deleteContributedItems = CollabJson.Text(CollaborationWork.Retention(p), "sent") == "remove",
            deleteReceivedItems = CollabJson.Text(CollaborationWork.Retention(p), "received") == "remove",
        },
        created = Millis(p.Created),
        modified = Millis(p.Changed),
    };

    private static Task<IResult> CollaborationParticipantsAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false);
            PortalPage.Page page = PortalPage.Of(
                [.. (await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Where(p => p.Status != "removed").Select(Describe)], context, form);
            return Results.Ok(new { total = page.Total, start = page.Start, num = page.Num, nextStart = page.NextStart, participants = page.Results });
        });

    private static Task<IResult> ParticipantAsync(HttpContext context, string id, string collaboration, string participant, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) => Results.Ok(Describe(await TakerOfAsync(
            store, await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false), participant, cancellation).ConfigureAwait(false))));

    private static Task<IResult> UpdateAccessAsync(HttpContext context, string id, string collaboration, string participant, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            CollabParticipant p = await TakerOfAsync(store, c, participant, cancellation).ConfigureAwait(false);
            Dictionary<Guid, string> access = AccessOf(form, context, "collaborationWorkspacesAccessJSON");
            List<CollabWorkspace> all = await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false);

            if (access.Count == 0 || access.Keys.Any(w => !all.Exists(x => x.Id == w)))
            {
                return PortalError(400, "Say the access in at least one workspace of this collaboration.");
            }

            foreach ((Guid w, string mode) in access)
            {
                CollabLink link = (await store.LinksAsync(w, cancellation).ConfigureAwait(false)).Find(l => l.Portal == p.Portal)
                    ?? new CollabLink(w, p.Portal, mode, null, false, [], null, null, null);
                await store.SaveAsync(link with { Access = mode }, cancellation).ConfigureAwait(false);
            }

            await SaidAsync(context, c, "participant.access", new { participant = p.Name, access = access.ToDictionary(a => a.Key.ToString("N"), a => a.Value) }, cancellation)
                .ConfigureAwait(false);
            return Results.Ok(Done);
        });

    /// <summary>A side says things about itself; the host may correct a guest's contact, as in ArcGIS.</summary>
    private static async Task<(Collab, CollabParticipant)> OwnTakerAsync(
        CollaborationStore store, string collaboration, string participant, bool hostToo, CancellationToken cancellation)
    {
        Collab c = await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false);
        CollabParticipant p = await TakerOfAsync(store, c, participant, cancellation).ConfigureAwait(false);
        return p.Portal == CollaborationWork.Self(c) || (hostToo && c.Hosting) ? (c, p)
            : throw new CollaborationException("This is set by the organization it is about.", 403);
    }

    private static Task<IResult> UpdateParticipantAsync(HttpContext context, string id, string collaboration, string participant, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            (Collab c, CollabParticipant p) = await OwnTakerAsync(store, collaboration, participant, false, cancellation).ConfigureAwait(false);
            JsonObject said = [];

            foreach (string name in ContactNames)
            {
                if (form.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } key)
                {
                    said[name] = Limited(form[key].ToString().Trim(), 100, "The contact's name", false);
                }
            }

            if (form.ContainsKey("contactEmailAddress"))
            {
                said["contactEmailAddress"] = Mail(form["contactEmailAddress"].ToString().Trim());
            }

            await store.SaveAsync(p with { Config = CollaborationWork.Config(p.Config, said) }, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "participant.contact", new { participant = p.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(new { success = true, collaborationId = c.Id.ToString("N"), portalId = p.Portal });
        });

    private static Task<IResult> UpdateRetentionAsync(HttpContext context, string id, string collaboration, string participant, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            (Collab c, CollabParticipant p) = await OwnTakerAsync(store, collaboration, participant, false, cancellation).ConfigureAwait(false);
            JsonObject before = CollaborationWork.Retention(p);
            JsonObject policy = new()
            {
                ["sent"] = Asked(form, context, "deleteContributedItems") is { } sent ? sent ? "remove" : "participants" : CollabJson.Text(before, "sent"),
                ["received"] = Asked(form, context, "deleteReceivedItems") is { } received ? received ? "remove" : "keep" : CollabJson.Text(before, "received"),
            };
            await store.SaveAsync(p with { Config = CollaborationWork.Config(p.Config, new JsonObject { ["retention"] = policy }) }, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "retention", new { sent = CollabJson.Text(policy, "sent"), received = CollabJson.Text(policy, "received") }, cancellation)
                .ConfigureAwait(false);
            return Results.Ok(Done);
        });

    private static Task<IResult> RemoveParticipantAsync(HttpContext context, string id, string collaboration, string participant, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (_, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            CollabParticipant p = await TakerOfAsync(store, c, participant, cancellation).ConfigureAwait(false);

            if (p.Hosting)
            {
                return PortalError(400, "The host does not leave its own collaboration. Delete it to end it for everybody.");
            }

            List<string> left = await Work(context).EndGuestAsync(context.RequestServices, c, p, told: false, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "participant.remove", new { participant = p.Name, notRemoved = left }, cancellation).ConfigureAwait(false);
            return Ended(left);
        });

    // ----------------------------------------------------------------------------------------------------- workspaces

    private static JsonObject Sizes(IFormCollection form, HttpContext context, JsonObject before)
    {
        JsonObject config = CollabJson.Copy(before);
        config["maxItemSizeInMB"] = Counted(form, context, "maxItemSizeInMB", 1, 1024 * 1024) ?? CollabJson.Number(before, "maxItemSizeInMB", 1024);
        config["maxReplicationPackageSizeInMB"] =
            Counted(form, context, "maxReplicationPackageSizeInMB", 1, 1024 * 1024) ?? CollabJson.Number(before, "maxReplicationPackageSizeInMB", 5120);
        config["copyByRefIfCopyFail"] = Asked(form, context, "copyByRefIfCopyFail") ?? CollabJson.Flag(before, "copyByRefIfCopyFail");
        config["bidirectionalSyncCapable"] = true;
        return config;
    }

    private static readonly string[] ContactNames = ["contactFirstname", "contactLastname"];

    private static readonly string[] SendingFields = ["enableRealtimeSync", "copyFeatureServiceData", "enableFeatureServiceBidirectionalSync"];

    /// <summary>How this side sends, as the group link's operation is asked.</summary>
    private static JsonObject Sending(IFormCollection form, HttpContext context, JsonObject before)
    {
        JsonObject config = CollabJson.Copy(before);

        foreach (string name in SendingFields)
        {
            config[name] = Asked(form, context, name) ?? CollabJson.Flag(before, name);
        }

        if (CollabJson.Flag(config, "enableFeatureServiceBidirectionalSync") && !CollabJson.Flag(config, "copyFeatureServiceData"))
        {
            throw new CollaborationException("Edits go both ways only between copies: send feature layers as copies as well.");
        }

        return config;
    }

    /// <summary>A group that can be linked: this organisation's, and no other workspace's.</summary>
    private static async Task<Guid> LinkableAsync(HttpContext context, CollaborationStore store, Guid group, Guid workspace, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!(await context.RequestServices.GetRequiredService<IGroupDirectory>().ListAsync(current.Principal.Id, true, cancellation).ConfigureAwait(false))
            .Any(g => g.Id == group))
        {
            throw new CollaborationException("There is no such group in this organization.", 404);
        }

        return await store.WorkspaceOfGroupAsync(group, cancellation).ConfigureAwait(false) is { } other && other != workspace
            ? throw new CollaborationException("This group is already linked to another workspace. A group belongs to one workspace at a time.", 409)
            : group;
    }

    private static async Task<Told> DescribeAsync(
        HttpContext context, CollaborationStore store, Collab c, CollabWorkspace w, IReadOnlyList<GroupSummary> groups, CancellationToken cancellation)
    {
        List<CollabLink> links = await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false);
        List<CollabParticipant> all = await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);
        List<CollabSync> syncs = await store.SyncsAsync(w.Id, 50, cancellation).ConfigureAwait(false);
        string self = CollaborationWork.Self(c);

        object Link(CollabLink l)
        {
            GroupSummary? group = l.Group is { } id ? groups.FirstOrDefault(g => g.Id == id) : null;
            JsonObject config = CollaborationWork.LinkConfig(l.Config);
            bool shown = CollabJson.Flag(config, "isServiceProxyEnabled");
            config.Remove("isServiceProxyEnabled");
            return new
            {
                portalId = l.Portal,
                portalName = all.Find(p => p.Portal == l.Portal)?.Name,
                portalGroupId = l.Portal == self ? l.Group?.ToString("N") : null,
                portalGroupName = group?.Title ?? group?.Name,
                config,
                accessMode = l.Access,
                canSyncWorkspace = l.Portal == self && !c.Hosting && l.Group is not null,
                isServiceProxyEnabled = shown,
                serviceProxyUsername = l.Portal == self ? l.ServesReferencesAs : null,
                linkedBy = l.Portal == self ? l.ActsAs : null,
                schedule = l.Portal == self && !c.Hosting ? Schedule(l) : null,
            };
        }

        List<CollabLink> linked = [.. links.Where(l => l.Portal == self ? l.Group is not null : l.Linked)];

        return new Told(
            new
            {
                id = w.Id.ToString("N"),
                name = w.Name,
                description = w.Description,
                collaborationId = c.Id.ToString("N"),
                config = new
                {
                    maxItemSizeInMB = CollabJson.Number(w.Config, "maxItemSizeInMB", 1024),
                    maxReplicationPackageSizeInMB = CollabJson.Number(w.Config, "maxReplicationPackageSizeInMB", 5120),
                    copyByRefIfCopyFail = w.ReferenceWhenCopyFails,
                    bidirectionalSyncCapable = true,
                },
                created = Millis(w.Created),
                modified = Millis(w.Changed),
                lastSyncSuccess = syncs.Find(s => s.Status == "completed")?.Ended is { } last ? Millis(last) : -1,
                lastSyncFailureCount = FailuresInARow(syncs),
                participantGroupLinksCount = linked.Count,
                bidirectionalSyncCapable = links.Count(l => l.Access == "sendAndReceive") > 1,
                participantGroupLinks = linked.Select(Link),
                participantsWithoutGroupLinks = links.Except(linked).Select(Link),
                itemsSent = (await store.ItemsAsync(w.Id, cancellation).ConfigureAwait(false)).Where(i => !i.Received).Select(i => i.Local).Distinct().Count(),
                itemsReceived = (await store.ItemsAsync(w.Id, cancellation).ConfigureAwait(false)).Count(i => i.Received),
                syncing = syncs.Exists(CollaborationSync.Running),
                syncAsked = w.Asked is { } asked && !syncs.Exists(s => s.Started >= asked) ? Millis(asked) : (long?)null,
            },
            w.Name, w.Description);
    }

    private static async Task<IReadOnlyList<GroupSummary>> LinkableGroupsAsync(HttpContext context, CancellationToken cancellation) =>
        await context.RequestServices.GetRequiredService<IGroupDirectory>()
            .ListAsync(context.Features.Get<RequestPrincipal>()!.Principal.Id, true, cancellation).ConfigureAwait(false);

    private static Task<IResult> WorkspacesAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false);
            Func<string, string, bool> wanted = Filtered(First(form, context, "filter"));
            IReadOnlyList<GroupSummary> groups = await LinkableGroupsAsync(context, cancellation).ConfigureAwait(false);
            List<object> found = [];

            foreach (CollabWorkspace w in (await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Where(w => wanted(w.Name, w.Description)))
            {
                found.Add((await DescribeAsync(context, store, c, w, groups, cancellation).ConfigureAwait(false)).Document);
            }

            PortalPage.Page page = PortalPage.Of(found, context, form);
            return Results.Ok(new { total = page.Total, start = page.Start, num = page.Num, nextStart = page.NextStart, workspaces = page.Results });
        });

    private static Task<IResult> InWorkspaceAsync(
        HttpContext context, string id, string collaboration, string workspace, Func<IFormCollection, CollaborationStore, Collab, CollabWorkspace, Task<IResult>> act,
        CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await CollabOfAsync(store, collaboration, cancellation).ConfigureAwait(false);
            return await act(form, store, c, await ShelfOfAsync(store, c, workspace, cancellation).ConfigureAwait(false)).ConfigureAwait(false);
        });

    private static Task<IResult> WorkspaceAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (_, store, c, w) => Results.Ok((await DescribeAsync(
            context, store, c, w, await LinkableGroupsAsync(context, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false)).Document), cancellation);

    private static Task<IResult> AddWorkspaceAsync(HttpContext context, string id, string collaboration, CancellationToken cancellation) =>
        CollaboratingAsync(context, id, async (form, store) =>
        {
            Collab c = await HostedAsync(store, collaboration, cancellation).ConfigureAwait(false);
            RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
            string name = Limited(First(form, context, "collaborationWorkspaceName"), 100, "The workspace's name", true);

            if ((await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Exists(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return PortalError(409, $"This collaboration already has a workspace called '{name}'.");
            }

            string says = Limited(First(form, context, "collaborationWorkspaceDescription"), 250, "The workspace's description", false);
            string access = CollaborationInvitations.Access(First(form, context, "accessMode") is { Length: > 0 } mode ? mode : "sendAndReceive");
            Guid? group = First(form, context, "portalGroupId") is { Length: > 0 } asked
                ? await LinkableAsync(context, store, IdOf(asked), Guid.Empty, cancellation).ConfigureAwait(false) : null;
            CollabWorkspace made = new(Guid.NewGuid(), c.Id, name, says, Sizes(form, context, []), null, default, default);
            JsonObject sending = Sending(form, context, []);
            await store.SaveAsync(made, cancellation).ConfigureAwait(false);
            await store.SaveAsync(
                new CollabLink(made.Id, CollaborationWork.Self(c), access, group, group is not null, sending, group is null ? null : current.Principal.Name,
                    group is null ? null : Origin(context), null), cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.add", new { workspace = name }, cancellation).ConfigureAwait(false);
            return Results.Ok(new { success = true, collaborationId = c.Id.ToString("N"), collaborationWorkspaceId = made.Id.ToString("N") });
        });

    private static Task<IResult> UpdateWorkspaceAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (form, store, c, w) =>
        {
            if (!c.Hosting)
            {
                return PortalError(403, "Only the collaboration's host can do this.");
            }

            string name = form.ContainsKey("name") ? Limited(First(form, context, "name"), 100, "The workspace's name", true) : w.Name;

            if ((await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Exists(o =>
                o.Id != w.Id && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return PortalError(409, $"This collaboration already has a workspace called '{name}'.");
            }

            await store.SaveAsync(
                w with
                {
                    Name = name,
                    Description = form.ContainsKey("description") ? Limited(First(form, context, "description"), 250, "The workspace's description", false) : w.Description,
                    Config = Sizes(form, context, w.Config),
                }, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.update", new { workspace = name }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        }, cancellation);

    private static Task<IResult> DeleteWorkspaceAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (_, store, c, w) =>
        {
            if (!c.Hosting)
            {
                return PortalError(403, "Only the collaboration's host can do this.");
            }

            List<string> left = [];

            foreach (CollabParticipant guest in (await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Where(p => !p.Hosting))
            {
                left.AddRange(await Work(context).RetireAsync(context.RequestServices, c, w, guest.Portal, cancellation).ConfigureAwait(false));
            }

            await store.DeleteWorkspaceAsync(w.Id, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.delete", new { workspace = w.Name, notRemoved = left }, cancellation).ConfigureAwait(false);
            return Ended(left);
        }, cancellation);

    private static async Task<CollabLink> OwnLinkAsync(CollaborationStore store, Collab c, CollabWorkspace w, CancellationToken cancellation) =>
        (await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false)).Find(l => l.Portal == CollaborationWork.Self(c))
            ?? throw new CollaborationException("The host has not given your organization access to this workspace.", 403);

    private static Task<IResult> UpdateGroupLinkAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (form, store, c, w) =>
        {
            RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
            CollabLink link = await OwnLinkAsync(store, c, w, cancellation).ConfigureAwait(false);
            Guid? group = First(form, context, "portalGroupId") is { Length: > 0 } asked
                ? await LinkableAsync(context, store, IdOf(asked), w.Id, cancellation).ConfigureAwait(false) : link.Group;

            if (group is null)
            {
                return PortalError(400, "Choose the group to link to this workspace.");
            }

            JsonObject config = Sending(form, context, link.Config);
            await store.SaveAsync(
                link with { Group = group, Linked = true, Config = config, ActsAs = current.Principal.Name, Origin = Origin(context) }, cancellation).ConfigureAwait(false);

            if (c.Hosting && Asked(form, context, "copyByRefIfCopyFail") is not null)
            {
                await store.SaveAsync(w with { Config = Sizes(form, context, w.Config) }, cancellation).ConfigureAwait(false);
            }

            await SaidAsync(context, c, "workspace.link", new { workspace = w.Name, group }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        }, cancellation);

    private static Task<IResult> RemoveGroupLinkAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (_, store, c, w) =>
        {
            CollabLink link = await OwnLinkAsync(store, c, w, cancellation).ConfigureAwait(false);
            await store.SaveAsync(link with { Group = null, Linked = false }, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.unlink", new { workspace = w.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        }, cancellation);

    private static Task<IResult> UpdateServiceProxyAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (form, store, c, w) =>
        {
            CollabLink link = await OwnLinkAsync(store, c, w, cancellation).ConfigureAwait(false);
            string name = First(form, context, "username") is { Length: > 0 } given ? given : CollabJson.Text(ObjectOf(form, context, "config"), "username") ?? string.Empty;
            (Principal Principal, PasswordHash? Credential)? found = name.Length == 0 ? null
                : await context.RequestServices.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false);

            if (found is not { } member || member.Principal.IsDisabled)
            {
                return PortalError(400, "Choose a member of this organization. What they may see is what the other organizations see without signing in.");
            }

            RequestPrincipal reader = await context.RequestServices.GetRequiredService<Authentication>().ForAsync(member.Principal, cancellation).ConfigureAwait(false);

            if (reader.Authorization.IsAdministrator)
            {
                return PortalError(400, "Choose a member who is not an administrator: a viewer who may see only what is shared with the group.");
            }

            JsonObject config = CollabJson.Copy(link.Config);
            config["serviceProxyUser"] = member.Principal.Name;
            await store.SaveAsync(link with { Config = config }, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.proxy", new { workspace = w.Name, member = member.Principal.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        }, cancellation);

    private static Task<IResult> DeleteServiceProxyAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (_, store, c, w) =>
        {
            CollabLink link = await OwnLinkAsync(store, c, w, cancellation).ConfigureAwait(false);
            JsonObject config = CollabJson.Copy(link.Config);
            config.Remove("serviceProxyUser");
            await store.SaveAsync(link with { Config = config }, cancellation).ConfigureAwait(false);

            // The addresses given out stop at once; the next synchronisation gives the others the services' own.
            await store.DeleteReferencesAsync(w.Id, null, null, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.proxy.remove", new { workspace = w.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        }, cancellation);

    // ------------------------------------------------------------------------------------------------ synchronisation

    private static Task<IResult> SyncWorkspaceAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (form, store, c, w) =>
        {
            Guid run;

            if (c.Hosting)
            {
                if ((await OwnLinkAsync(store, c, w, cancellation).ConfigureAwait(false)).Group is null)
                {
                    return PortalError(409, "Link a group to this workspace first.");
                }

                if (!(await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false)).Exists(l => l.Portal != CollaborationWork.Self(c) && l.Linked))
                {
                    return PortalError(409, "No other organization has linked a group to this workspace yet.");
                }

                // Every connection is the guest's to make: the guests are told at their next request, within a minute.
                run = Guid.NewGuid();
                await store.SaveAsync(w with { Asked = DateTimeOffset.UtcNow }, cancellation).ConfigureAwait(false);
            }
            else
            {
                run = await context.RequestServices.GetRequiredService<CollaborationSync>().StartAsync(c, w, cancellation).ConfigureAwait(false);

                // Without async=true the caller waits, as the reference says, for as long as this server lets a request run.
                while (Asked(form, context, "async") == false
                    && (await store.SyncsAsync(w.Id, 5, cancellation).ConfigureAwait(false)).Find(s => s.Id == run) is { Ended: null })
                {
                    await Task.Delay(500, cancellation).ConfigureAwait(false);
                }
            }

            await SaidAsync(context, c, "workspace.sync", new { workspace = w.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(new { success = true, jobId = run.ToString("N"), key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), requested = c.Hosting });
        }, cancellation);

    private static int CountOf(CollabSync s, params string[] did) => CollabJson.Objects(s.Detail, "sent").Concat(CollabJson.Objects(s.Detail, "received"))
        .Count(l => did.Contains(CollabJson.Text(l, "did"), StringComparer.Ordinal));

    private static string SummaryOf(CollabSync s) => s.Status switch
    {
        "in_progress" when !CollaborationSync.Running(s) => "The server stopped while this ran.",
        "in_progress" => "Synchronizing.",
        "failed" => CollabJson.Text(s.Detail, "problem") ?? "The synchronization failed.",
        "completed_with_failures" => "Completed sync with failures.",
        _ when CollabJson.Text(s.Detail, "waiting") is { } waiting => waiting,
        _ => CollabJson.Array(s.Detail, "sent").Count + CollabJson.Array(s.Detail, "received").Count == 0
            ? "Completed sync. Nothing had changed." : "Completed sync successfully.",
    };

    private static object StatusOf(CollabSync s) => new
    {
        syncId = s.Id.ToString("N"),
        syncExecType = s.Kind,
        startTime = Millis(s.Started),
        endTime = s.Ended is { } ended ? Millis(ended) : (long?)null,
        status = s.Status == "in_progress" && !CollaborationSync.Running(s) ? "failed" : s.Status,
        summary = SummaryOf(s),
        participantIds = new[] { s.Peer },
        totalCount = CollabJson.Array(s.Detail, "sent").Count + CollabJson.Array(s.Detail, "received").Count,
        succeededCount = CountOf(s, "added", "updated", "removed", "edits"),
        failedCount = CountOf(s, "failed"),
        notProcessedCount = CountOf(s, "skipped"),
    };

    /// <summary>
    /// The runs of a workspace, for an administrator and — since ArcGIS Enterprise 12.1 — a member of the group linked to it.
    /// </summary>
    private static async Task<IResult> ForMembersAsync(
        HttpContext context, string id, string collaboration, string workspace, Func<IFormCollection, CollaborationStore, Collab, CollabWorkspace, Task<IResult>> act,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        CollaborationStore store = Work(context).Store;

        if (!current.Principal.IsAnonymous && !current.Authorization.IsAdministrator && current.HomeOrganisation is null && IsThisPortal(context, id)
            && await store.FindAsync(IdOf(collaboration), cancellation).ConfigureAwait(false) is { State: not "ended" } c
            && (await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Find(w => w.Id == IdOf(workspace)) is { } shelf
            && (await store.LinksAsync(shelf.Id, cancellation).ConfigureAwait(false)).Find(l => l.Portal == CollaborationWork.Self(c))?.Group is { } group
            && (await context.RequestServices.GetRequiredService<IGroupDirectory>().ListAsync(current.Principal.Id, false, cancellation).ConfigureAwait(false))
                .Any(g => g.Id == group && g.Standing != GroupStanding.Outside))
        {
            try
            {
                return await act(
                    context.Request.HasFormContentType ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false) : FormCollection.Empty,
                    store, c, shelf).ConfigureAwait(false);
            }
            catch (CollaborationException refused)
            {
                return PortalError(refused.Status, refused.Message);
            }
        }

        return await InWorkspaceAsync(context, id, collaboration, workspace, act, cancellation).ConfigureAwait(false);
    }

    private static Task<IResult> SyncStatusAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        ForMembersAsync(context, id, collaboration, workspace, async (form, store, _, w) =>
        {
            string[] peers = First(form, context, "participants").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string kind = First(form, context, "syncExecType");
            string status = First(form, context, "status");
            string sync = First(form, context, "syncID") is { Length: > 0 } upper ? upper : First(form, context, "syncId");
            string between = First(form, context, "startTime");
            Match range = Regex.Match(between, "^\\[\\s*(\\d+)\\s+TO\\s+(\\d+)\\s*\\]$", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

            if (between.Length > 0 && !range.Success)
            {
                return PortalError(400, "startTime is a range in milliseconds, such as [1790272517797 TO 1790272845263].");
            }

            (long from, long to) = range.Success
                ? (long.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture)) : (0, long.MaxValue);

            // The reference's own example has the later moment first.
            (from, to) = from <= to ? (from, to) : (to, from);
            IEnumerable<CollabSync> found = (await store.SyncsAsync(w.Id, 200, cancellation).ConfigureAwait(false)).Where(s =>
                (peers.Length == 0 || peers.Contains(s.Peer, StringComparer.OrdinalIgnoreCase))
                && (kind.Length == 0 || s.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
                && (status.Length == 0 || s.Status.Equals(status, StringComparison.OrdinalIgnoreCase))
                && (sync.Length == 0 || s.Id == IdOf(sync))
                && Millis(s.Started) >= from && Millis(s.Started) <= to);
            return Results.Ok(new { status = found.Select(StatusOf) });
        }, cancellation);

    private static async Task<IResult> SyncDetailAsync(
        HttpContext context, string id, string collaboration, string workspace, string sync, CancellationToken cancellation)
    {
        if (workspace.Length == 0)
        {
            // The reference writes the address both with the workspace and without it.
            foreach (CollabWorkspace w in await Work(context).Store.WorkspacesAsync(IdOf(collaboration), cancellation).ConfigureAwait(false))
            {
                if ((await Work(context).Store.SyncsAsync(w.Id, 200, cancellation).ConfigureAwait(false)).Exists(s => s.Id == IdOf(sync)))
                {
                    workspace = w.Id.ToString("N");
                }
            }
        }

        return await ForMembersAsync(context, id, collaboration, workspace, async (_, store, c, w) =>
        {
            if ((await store.SyncsAsync(w.Id, 200, cancellation).ConfigureAwait(false)).Find(s => s.Id == IdOf(sync)) is not { } run)
            {
                return PortalError(404, "There is no such synchronization, or it is older than the last 200.");
            }

            object Task(string name, string way) => new
            {
                id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{run.Id}|{way}")).AsSpan(0, 16)).ToString("N"),
                syncId = run.Id.ToString("N"),
                peerPortalId = run.Peer,
                name,
                status = CollabJson.Objects(run.Detail, way).Any(l => CollabJson.Text(l, "did") is "failed" or "skipped") ? "completed_with_failures" : "completed",
                startTime = Millis(run.Started),
                endTime = run.Ended is { } ended ? Millis(ended) : (long?)null,
                direction = way,
                results = CollabJson.Objects(run.Detail, way).Select(l => new
                {
                    itemId = CollabJson.Text(l, "item"), title = CollabJson.Text(l, "title"), type = CollabJson.Text(l, "kind"), sentAs = CollabJson.Text(l, "form"),
                    action = CollabJson.Text(l, "did"), success = CollabJson.Text(l, "did") is not ("failed" or "skipped"), message = CollabJson.Text(l, "message"),
                }),
            };

            List<object> tasks = [];

            if (CollabJson.Array(run.Detail, "sent").Count > 0)
            {
                tasks.Add(Task("Send items to the participant", "sent"));
            }

            if (CollabJson.Array(run.Detail, "received").Count > 0)
            {
                tasks.Add(Task("Receive items from the participant", "received"));
            }

            return Results.Ok(new
            {
                syncId = run.Id.ToString("N"),
                syncExecType = run.Kind,
                startTime = Millis(run.Started),
                endTime = run.Ended is { } at ? Millis(at) : (long?)null,
                status = run.Status == "in_progress" && !CollaborationSync.Running(run) ? "failed" : run.Status,
                summary = SummaryOf(run),
                participants = new[]
                {
                    new
                    {
                        participantId = run.Peer,
                        participantName = (await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(p => p.Portal == run.Peer)?.Name,
                        totalCount = CollabJson.Array(run.Detail, "sent").Count + CollabJson.Array(run.Detail, "received").Count,
                        succeededCount = CountOf(run, "added", "updated", "removed", "edits"),
                        failedCount = CountOf(run, "failed"),
                        notProcessedCount = CountOf(run, "skipped"),
                        taskStatus = tasks,
                    },
                },
            });
        }, cancellation).ConfigureAwait(false);
    }

    private static object? Schedule(CollabLink link) => CollabJson.Number(link.Schedule, "interval", 0) <= 0 ? null : new
    {
        startTime = CollabJson.Number(link.Schedule, "startTime", 0),
        interval = CollabJson.Number(link.Schedule, "interval", 0),
        repeatCount = CollabJson.Number(link.Schedule, "repeatCount", -1),
        paused = CollabJson.Flag(link.Schedule, "paused"),
        nextRunTime = link.Next() is { } next ? Millis(next) : (long?)null,
        lastRunTime = link.Ran is { } ran ? Millis(ran) : (long?)null,
    };

    private static async Task<CollabLink> GuestLinkAsync(CollaborationStore store, Collab c, CollabWorkspace w, CancellationToken cancellation) =>
        c.Hosting ? throw new CollaborationException("A guest sets when a workspace is synchronized; the host asks for one with Sync.", 400)
            : await OwnLinkAsync(store, c, w, cancellation).ConfigureAwait(false);

    private static Task<IResult> ScheduleAsync(HttpContext context, string id, string collaboration, string workspace, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (_, store, c, w) =>
            Results.Ok(Schedule(await GuestLinkAsync(store, c, w, cancellation).ConfigureAwait(false)) ?? new { }), cancellation);

    private static Task<IResult> ChangeScheduleAsync(
        HttpContext context, string id, string collaboration, string workspace, string act, CancellationToken cancellation) =>
        InWorkspaceAsync(context, id, collaboration, workspace, async (form, store, c, w) =>
        {
            CollabLink link = await GuestLinkAsync(store, c, w, cancellation).ConfigureAwait(false);
            JsonObject config = CollabJson.Copy(link.Config);
            JsonObject schedule = CollabJson.Copy(link.Schedule);

            if (act == "delete")
            {
                config.Remove("schedule");
            }
            else
            {
                if (act == "update")
                {
                    schedule = new JsonObject
                    {
                        ["startTime"] = Counted(form, context, "startTime", 0, 253402300799999) ?? Millis(DateTimeOffset.UtcNow),
                        ["interval"] = Counted(form, context, "interval", 1, 24 * 366) ?? 24,
                        ["repeatCount"] = Counted(form, context, "repeatCount", -1, 1_000_000) ?? -1,
                        ["runs"] = 0,
                    };
                }
                else if (CollabJson.Number(schedule, "interval", 0) <= 0)
                {
                    return PortalError(400, "This workspace has no schedule.");
                }

                schedule["paused"] = act == "pause";
                config["schedule"] = schedule;
            }

            await store.SaveAsync(link with { Config = config }, cancellation).ConfigureAwait(false);
            await SaidAsync(context, c, "workspace.schedule." + act, new { workspace = w.Name }, cancellation).ConfigureAwait(false);
            return Results.Ok(Done);
        }, cancellation);

    // --------------------------------------------------------------------------------------------------- Studio's marks

    /// <summary>The items here that came from another organisation, of those the caller may see.</summary>
    private static async Task<IResult> CollaborationItemsAsync(HttpContext context, string id, CollaborationStore store, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!IsThisPortal(context, id) || current.Principal.IsAnonymous)
        {
            return Results.Ok(new { items = Array.Empty<object>() });
        }

        // An id says nothing of an item the caller cannot open; its source is told only for one they can.
        List<object> items = [];

        foreach ((Guid item, string name, string source, string form) in await store.ReceivedAsync(cancellation).ConfigureAwait(false))
        {
            if (current.Authorization.IsAdministrator || await ReadableItemAsync(context, item.ToString("N"), cancellation).ConfigureAwait(false) is not null)
            {
                items.Add(new { id = item.ToString("N"), collaboration = name, source, form });
            }
        }

        return Results.Ok(new { items });
    }

    // -------------------------------------------------------------------------------------------------- the channel

    private static IResult ChannelError(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    /// <summary>What a guest asks its host — ADR-372 §5.4. Judged by its header before its body is read.</summary>
    private static async Task<IResult> ChannelAsync(HttpContext context, string collaboration, string operation, CancellationToken cancellation)
    {
        CollaborationWork work = Work(context);
        CollaborationStore store = work.Store;
        string? header = context.Request.Headers[CollaborationSignatures.Header];

        if (await store.FindAsync(IdOf(collaboration), cancellation).ConfigureAwait(false) is not { Hosting: true } c
            || CollaborationSignatures.PortalOf(header) is not { } portal)
        {
            return ChannelError(404, "This server does not host that collaboration.");
        }

        if ((await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(p => p.Portal == portal && !p.Hosting) is not { Secret: not null } guest)
        {
            return ChannelError(403, "The host has not imported your organization's response yet, or no longer knows your organization.");
        }

        if (context.RequestServices.GetRequiredService<CollaborationSignatures>().Refusal(
                work.KeyOf(guest), header, context.Request.Method, $"/sharing/rest/collaborations/{c.Id:N}/channel/{operation}") is { } refusal)
        {
            return ChannelError(403, refusal);
        }

        // A guest that was removed, or whose collaboration ended, may ask how things stand and say that it knows.
        if ((guest.Status == "removed" || c.State == "ended") && operation is not ("state" or "leave"))
        {
            return ChannelError(410, "Your organization no longer takes part in this collaboration.");
        }

        List<CollabWorkspace> workspaces = await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false);
        string file = CollaborationWork.Scratch();
        bool kept = false;

        try
        {
            long most = operation == "push" ? workspaces.Select(w => w.MaximumItemBytes).DefaultIfEmpty(0).Max() + (16 * 1024 * 1024) : 64 * 1024 * 1024;

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = most;
            }

            string hash;

            await using (FileStream to = File.Create(file))
            {
                using IncrementalHash sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[128 * 1024];
                long read = 0;

                while (await context.Request.Body.ReadAsync(buffer, cancellation).ConfigureAwait(false) is > 0 and int some)
                {
                    read += some;

                    if (read > most)
                    {
                        return ChannelError(413, "The item is larger than this workspace takes.");
                    }

                    sum.AppendData(buffer, 0, some);
                    await to.WriteAsync(buffer.AsMemory(0, some), cancellation).ConfigureAwait(false);
                }

                hash = Convert.ToHexString(sum.GetHashAndReset());
            }

            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(CollaborationSignatures.BodyOf(header))))
            {
                return ChannelError(400, "The request's body is not the one that was signed.");
            }

            JsonObject said = operation == "push" ? []
                : JsonNode.Parse(await File.ReadAllBytesAsync(file, cancellation).ConfigureAwait(false)) as JsonObject ?? [];

            switch (operation)
            {
                case "state":
                    return Results.Json(await work.StateAsync(c, guest, said, cancellation).ConfigureAwait(false));

                case "leave":
                    await work.EndGuestAsync(context.RequestServices, c, guest, told: true, cancellation).ConfigureAwait(false);
                    return Results.Json(Done);
            }

            Guid id = operation == "push" ? CollaborationShelf.WorkspaceOf(file) : IdOf(CollabJson.Text(said, "workspace") ?? string.Empty);

            if (workspaces.Find(w => w.Id == id) is not { } shelf
                || !(await store.LinksAsync(id, cancellation).ConfigureAwait(false)).Exists(l => l.Portal == guest.Portal))
            {
                return ChannelError(404, "Your organization has no access to that workspace.");
            }

            if (operation == "done")
            {
                await work.DoneAsync(shelf, guest, said, cancellation).ConfigureAwait(false);
                return Results.Json(Done);
            }

            await using IAsyncDisposable? hold = await work.HoldAsync(id, guest.Portal, cancellation).ConfigureAwait(false);

            if (hold is null)
            {
                return ChannelError(409, "The host is still busy with your organization's last request. The next synchronization goes on from there.");
            }

            CollabPlace? place = await work.PlaceAsync(context.RequestServices, c, shelf, guest.Portal, cancellation).ConfigureAwait(false);

            if (operation == "manifest")
            {
                return Results.Json(await CollaborationWork.ManifestAsync(place, cancellation).ConfigureAwait(false));
            }

            if (place is null)
            {
                return ChannelError(409, "The host has no group linked to this workspace.");
            }

            switch (operation)
            {
                case "push":
                    return Results.Json(await CollaborationWork.PushAsync(place, file, cancellation).ConfigureAwait(false));

                case "pull":
                    await CollaborationWork.PullAsync(place, said, file, cancellation).ConfigureAwait(false);
                    kept = true;
                    return Results.File(
                        new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.DeleteOnClose | FileOptions.Asynchronous),
                        "application/zip");

                case "report":
                    await CollaborationWork.ReportAsync(place, said, cancellation).ConfigureAwait(false);
                    return Results.Json(Done);

                case "remove":
                    await CollaborationWork.RemoveAsync(place, said, cancellation).ConfigureAwait(false);
                    return Results.Json(Done);

                default:
                    return ChannelError(404, "This host does not know that request. Bring both servers to the same version.");
            }
        }
        catch (CollaborationException refused)
        {
            return ChannelError(refused.Status is >= 400 and < 600 ? refused.Status : 400, refused.Message);
        }
        catch (JsonException)
        {
            return ChannelError(400, "The request is not JSON.");
        }
        finally
        {
            if (!kept)
            {
                CollaborationWork.Drop(file);
            }
        }
    }
}
