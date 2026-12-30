using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace Graticula.Host.Collaboration;

/// <summary>This deployment as it introduces itself: its organisation's id and name, and the address it is asked at.</summary>
internal sealed record CollabHere(string Portal, string Name, string Url, string Version);

/// <summary>
/// The invitation a host makes, the response a guest makes of it, and what each side keeps — ADR-372 §5.3. Both are files a
/// person carries, as ArcGIS's are, so neither server has to reach the other before its administrator has agreed.
/// </summary>
internal sealed class CollaborationInvitations(CollaborationWork work)
{
    private const string Format = "graticula-collaboration-1";

    /// <summary>The longest an invitation stays open.</summary>
    internal const int MostHours = 24 * 30;

    private static JsonObject Contact(JsonObject config) => new()
    {
        ["contactFirstname"] = config["contactFirstname"]?.DeepClone(), ["contactLastname"] = config["contactLastname"]?.DeepClone(),
        ["contactEmailAddress"] = config["contactEmailAddress"]?.DeepClone(), ["portalVersion"] = config["portalVersion"]?.DeepClone(),
        ["retention"] = config["retention"]?.DeepClone(),
    };

    /// <summary>What an address is called in a file's name.</summary>
    public static string FileName(CollabInvitation i) => $"collaboration-{new Uri(i.GuestUrl).Host}.invite";

    /// <summary>Makes an invitation for one address and what it may do in each workspace.</summary>
    public async Task<CollabInvitation> InviteAsync(
        Collab c, CollabHere here, string address, Dictionary<Guid, string> access, int hours, CancellationToken cancellation)
    {
        string guest = CollaborationClient.AddressOfGuest(address);

        if (string.Equals(new Uri(guest).Authority, new Uri(here.Url).Authority, StringComparison.OrdinalIgnoreCase))
        {
            throw new CollaborationException("This is your own organization's address. Give the address of the organization you are inviting.");
        }

        if ((await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Exists(p => !p.Hosting && p.Status != "removed" && p.Url == guest))
        {
            throw new CollaborationException($"{guest} already takes part in this collaboration.", 409);
        }

        foreach (CollabInvitation old in await work.Store.InvitationsAsync(c.Id, cancellation).ConfigureAwait(false))
        {
            if (old.GuestUrl == guest && old.Status == "host_created")
            {
                // One open invitation for one organisation: the newest.
                await work.Store.DeleteInvitationAsync(old.Id, cancellation).ConfigureAwait(false);
            }
        }

        CollabInvitation made = new(Guid.NewGuid(), c.Id, guest, null, "host_created", [], [], 0, default, default, default);
        return await WriteAsync(c, here, made, access, hours, cancellation).ConfigureAwait(false);
    }

    /// <summary>Makes an invitation again: a new key and a new expiry, so the file handed out before no longer works.</summary>
    public async Task<CollabInvitation> AgainAsync(Collab c, CollabHere here, CollabInvitation old, CancellationToken cancellation)
    {
        if (old.Status != "host_created")
        {
            throw new CollaborationException("This invitation was already used or removed.", 409);
        }

        JsonObject request = CollabJson.Object(old.Body, "invitationRequest");
        Dictionary<Guid, string> access = CollabJson.Objects(request, "workspaces")
            .Where(w => Guid.TryParse(CollabJson.Text(w, "id"), out _))
            .ToDictionary(w => Guid.Parse(CollabJson.Text(w, "id")!), w => CollabJson.Text(w, "accessMode") ?? "send");
        return await WriteAsync(c, here, old, access, (int)CollabJson.Number(request, "hours", 24), cancellation).ConfigureAwait(false);
    }

    private async Task<CollabInvitation> WriteAsync(
        Collab c, CollabHere here, CollabInvitation i, Dictionary<Guid, string> access, int hours, CancellationToken cancellation)
    {
        List<CollabWorkspace> workspaces = await work.Store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false);
        CollabParticipant? host = (await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(p => p.Hosting);
        (string mine, string open) = CollaborationKeys.New();
        (byte[] secret, int version) = work.Seal(mine);
        DateTimeOffset until = DateTimeOffset.UtcNow.AddHours(Math.Clamp(hours, 1, MostHours));
        JsonObject body = new()
        {
            ["invitationRequest"] = new JsonObject
            {
                ["format"] = Format, ["id"] = i.Id.ToString("N"), ["collaborationId"] = c.Id.ToString("N"), ["collaborationName"] = c.Name,
                ["collaborationDescription"] = c.Description, ["hostPortalId"] = here.Portal, ["hostPortalUrl"] = here.Url, ["hostPortalName"] = here.Name,
                ["hostConfig"] = Contact(host?.Config ?? []), ["guestPortalUrl"] = i.GuestUrl, ["hours"] = Math.Clamp(hours, 1, MostHours),
                ["workspaces"] = new JsonArray([.. workspaces.Where(w => access.ContainsKey(w.Id)).Select(w => (JsonNode)new JsonObject
                {
                    ["id"] = w.Id.ToString("N"), ["name"] = w.Name, ["description"] = w.Description, ["accessMode"] = access[w.Id],
                })]),
                ["publicKey"] = open, ["nonce"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["expiration"] = until.ToUnixTimeMilliseconds(),
            },
        };
        CollabInvitation made = i with { Body = body, Secret = secret, KeyVersion = version, Expires = until, Created = DateTimeOffset.UtcNow, Changed = DateTimeOffset.UtcNow };
        await work.Store.SaveAsync(made, cancellation).ConfigureAwait(false);
        return made;
    }

    // ------------------------------------------------------------------------------------------------------ the guest

    private static JsonObject Read(byte[] file, string what)
    {
        JsonObject? read = null;

        try
        {
            read = JsonNode.Parse(file) as JsonObject;
        }
        catch (JsonException)
        {
            // Said below.
        }

        if (read?[what] is JsonObject found)
        {
            return CollabJson.Text(found, "format") == Format ? found
                : throw new CollaborationException(
                    "This file was made by another kind of server or another version. A collaboration is between Graticula servers; ArcGIS's own invitations "
                    + "use a protocol that is not published.");
        }

        throw new CollaborationException(read?[what == "invitationRequest" ? "invitationResponse" : "invitationRequest"] is not null
            ? what == "invitationRequest" ? "This is a response file. The organization that made the invitation imports it."
                : "This is an invitation file. The organization that was invited accepts it."
            : what == "invitationRequest" ? "This is not a collaboration's invitation file." : "This is not a collaboration's response file.");
    }

    /// <summary>Why this organisation cannot accept an invitation, or what the invitation says.</summary>
    public async Task<JsonObject> CheckAsync(byte[] file, CollabHere here, CancellationToken cancellation)
    {
        JsonObject asked = Read(file, "invitationRequest");

        if (!Guid.TryParse(CollabJson.Text(asked, "collaborationId"), out Guid id) || !Guid.TryParse(CollabJson.Text(asked, "id"), out _)
            || CollabJson.Text(asked, "publicKey") is null || CollabJson.Text(asked, "nonce") is null
            || CollabJson.Text(asked, "hostPortalId") is not { Length: > 0 and <= 64 } || CollabJson.Text(asked, "guestPortalUrl") is not { } guest)
        {
            throw new CollaborationException("The invitation file is not complete. Ask the host to send it again.");
        }

        if (CollabJson.Text(asked, "hostPortalId") == here.Portal)
        {
            throw new CollaborationException("This invitation was made by your own organization. Send it to the organization it is for.");
        }

        if (CollabJson.Number(asked, "expiration", 0) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            throw new CollaborationException("This invitation has expired. Ask the host to download it again, which renews it.");
        }

        if (!Uri.TryCreate(guest, UriKind.Absolute, out Uri? meant)
            || !string.Equals(meant.Host, new Uri(here.Url).Host, StringComparison.OrdinalIgnoreCase))
        {
            throw new CollaborationException(
                $"This invitation is for {guest}, and you are signed in at {here.Url}. Sign in at the address it is for, or ask the host for one with this address.");
        }

        work.Client.Address(CollabJson.Text(asked, "hostPortalUrl"));

        if (await work.Store.FindAsync(id, cancellation).ConfigureAwait(false) is { State: "active" } already)
        {
            throw new CollaborationException($"Your organization already takes part in '{already.Name}'.", 409);
        }

        return asked;
    }

    /// <summary>Accepts an invitation: the collaboration is here, pending, and the response can be downloaded.</summary>
    public async Task<Collab> AcceptAsync(byte[] file, CollabHere here, JsonObject contact, string by, CancellationToken cancellation)
    {
        JsonObject asked = await CheckAsync(file, here, cancellation).ConfigureAwait(false);
        Guid id = Guid.Parse(CollabJson.Text(asked, "collaborationId")!);
        string nonce = CollabJson.Text(asked, "nonce")!;
        string hostPortal = CollabJson.Text(asked, "hostPortalId")!;
        string hostUrl = work.Client.Address(CollabJson.Text(asked, "hostPortalUrl"));
        (string mine, string open) = CollaborationKeys.New();
        string key = CollaborationKeys.Agree(mine, CollabJson.Text(asked, "publicKey")!, nonce, id, here.Portal);
        JsonObject about = CollaborationWork.Config(new JsonObject { ["portalVersion"] = here.Version }, contact);
        JsonObject response = new()
        {
            ["format"] = Format, ["id"] = CollabJson.Text(asked, "id"), ["collaborationId"] = id.ToString("N"), ["guestPortalId"] = here.Portal,
            ["guestPortalUrl"] = CollabJson.Text(asked, "guestPortalUrl"), ["guestPortalName"] = here.Name, ["guestConfig"] = Contact(about), ["publicKey"] = open,
        };
        response["proof"] = CollaborationKeys.Prove(key, Said(response));

        if (await work.Store.FindAsync(id, cancellation).ConfigureAwait(false) is { } before)
        {
            // An invitation accepted again, or one after leaving: what was kept of the first is of no use to the second.
            await work.Store.DeleteAsync(before.Id, cancellation).ConfigureAwait(false);
        }

        (byte[] secret, int version) = work.Seal(key);
        Collab made = new(
            id, Cut(CollabJson.Text(asked, "collaborationName"), 100), Cut(CollabJson.Text(asked, "collaborationDescription"), 250), false, "pending", hostPortal,
            hostUrl, Cut(CollabJson.Text(asked, "hostPortalName"), 200),
            new JsonObject { ["self"] = here.Portal, ["response"] = new JsonObject { ["invitationResponse"] = response } }, by, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        try
        {
            await work.Store.SaveAsync(made, cancellation).ConfigureAwait(false);
        }
        catch (PostgresException taken) when (taken.SqlState is "23505" or "42501")
        {
            throw new CollaborationException(
                "The host is an organization of this same server. Two organizations of one server work together through a partnered collaboration, which "
                + "copies nothing.", 409);
        }

        await work.Store.SaveAsync(
            new CollabParticipant(
                id, hostPortal, true, "active", hostUrl, made.HostName, CollaborationWork.Config([], CollabJson.Object(asked, "hostConfig")), secret, version, null,
                default, default), cancellation).ConfigureAwait(false);
        await work.Store.SaveAsync(
            new CollabParticipant(id, here.Portal, false, "pending", CollabJson.Text(asked, "guestPortalUrl")!, here.Name, about, null, null, null, default, default),
            cancellation).ConfigureAwait(false);

        foreach (JsonObject w in CollabJson.Objects(asked, "workspaces"))
        {
            if (Guid.TryParse(CollabJson.Text(w, "id"), out Guid workspace))
            {
                await work.Store.SaveAsync(
                    new CollabWorkspace(
                        workspace, id, Cut(CollabJson.Text(w, "name"), 100), Cut(CollabJson.Text(w, "description"), 250), [], null, default, default), cancellation)
                    .ConfigureAwait(false);
                await work.Store.SaveAsync(
                    new CollabLink(workspace, here.Portal, Access(CollabJson.Text(w, "accessMode")), null, false, [], null, null, null), cancellation)
                    .ConfigureAwait(false);
            }
        }

        return made;
    }

    internal static string Access(string? mode) => mode switch
    {
        "send" or "receive" or "sendAndReceive" => mode,
        _ => throw new CollaborationException($"'{mode}' is not an access mode. It is send, receive or sendAndReceive."),
    };

    private static string Cut(string? text, int most) => text is null ? string.Empty : text.Length <= most ? text : text[..most];

    /// <summary>What the proof is made over: the response without it, its names in order, since the database keeps no order.</summary>
    internal static string Said(JsonObject response)
    {
        JsonObject bare = Ordered(response);
        bare.Remove("proof");
        return bare.ToJsonString();
    }

    private static JsonObject Ordered(JsonObject from) =>
        new(from.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, p.Value is JsonObject inner ? Ordered(inner) : p.Value?.DeepClone())));

    // ------------------------------------------------------------------------------------------------------- the host

    /// <summary>Checks a response, and says which invitation it answers and the key both sides now have.</summary>
    public async Task<(CollabInvitation Invitation, JsonObject Response, string Key)> AnsweredAsync(
        byte[] file, Collab? c, CancellationToken cancellation)
    {
        JsonObject response = Read(file, "invitationResponse");
        CollabInvitation? invitation = Guid.TryParse(CollabJson.Text(response, "id"), out Guid id)
            ? (await work.Store.InvitationsAsync(c?.Id, cancellation).ConfigureAwait(false)).Find(i => i.Id == id) : null;

        if (invitation is null || invitation.Status is not "host_created")
        {
            throw new CollaborationException(invitation is null
                ? "No invitation of this collaboration matches this response. It may have been removed, or made by another collaboration."
                : "This response was already imported.", 409);
        }

        if (invitation.Expires <= DateTimeOffset.UtcNow)
        {
            throw new CollaborationException("The invitation expired before the response was imported. Download the invitation again and ask the guest to accept it.");
        }

        JsonObject request = CollabJson.Object(invitation.Body, "invitationRequest");
        string portal = CollabJson.Text(response, "guestPortalId") ?? string.Empty;

        if (portal.Length is 0 or > 64 || CollabJson.Text(response, "publicKey") is not { } open)
        {
            throw new CollaborationException("The response file is not complete. Ask the guest to download it again.");
        }

        string key = CollaborationKeys.Agree(
            work.Unseal(invitation.Secret, invitation.KeyVersion), open, CollabJson.Text(request, "nonce")!, invitation.Collaboration, portal);

        return CollaborationKeys.Proved(key, Said(response), CollabJson.Text(response, "proof"))
            ? (invitation, response, key)
            : throw new CollaborationException(
                "This response does not match the invitation. If the invitation was downloaded again, the guest must accept the new one.");
    }

    /// <summary>Takes a guest in.</summary>
    public async Task<CollabParticipant> TakeInAsync(byte[] file, Collab c, CancellationToken cancellation)
    {
        (CollabInvitation invitation, JsonObject response, string key) = await AnsweredAsync(file, c, cancellation).ConfigureAwait(false);
        string portal = CollabJson.Text(response, "guestPortalId")!;
        List<CollabParticipant> all = await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);

        if (all.Exists(p => p.Portal == portal && p.Status != "removed"))
        {
            throw new CollaborationException("That organization already takes part in this collaboration.", 409);
        }

        (byte[] secret, int version) = work.Seal(key);
        CollabParticipant guest = new(
            c.Id, portal, false, "active", invitation.GuestUrl, Cut(CollabJson.Text(response, "guestPortalName"), 200),
            CollaborationWork.Config([], CollabJson.Object(response, "guestConfig")), secret, version, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await work.Store.SaveAsync(guest, cancellation).ConfigureAwait(false);
        HashSet<Guid> still = [.. (await work.Store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false)).Select(w => w.Id)];

        foreach (JsonObject w in CollabJson.Objects(CollabJson.Object(invitation.Body, "invitationRequest"), "workspaces"))
        {
            if (Guid.TryParse(CollabJson.Text(w, "id"), out Guid id) && still.Contains(id))
            {
                await work.Store.SaveAsync(new CollabLink(id, portal, Access(CollabJson.Text(w, "accessMode")), null, false, [], null, null, null), cancellation)
                    .ConfigureAwait(false);
            }
        }

        // Its private half has done its work.
        (byte[] spent, int spentVersion) = work.Seal(string.Empty);
        await work.Store.SaveAsync(invitation with { Status = "accepted", GuestPortal = portal, Secret = spent, KeyVersion = spentVersion }, cancellation)
            .ConfigureAwait(false);
        return guest;
    }
}
