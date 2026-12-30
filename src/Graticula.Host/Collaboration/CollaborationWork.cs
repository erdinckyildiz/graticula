using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host.Collaboration;

/// <summary>A workspace between this deployment and one other, ready to be read and written.</summary>
/// <param name="Shelf">The group here and the record of what crossed.</param>
/// <param name="Mine">This side's link.</param>
/// <param name="Theirs">The other side's.</param>
internal sealed record CollabPlace(CollaborationShelf Shelf, CollabLink Mine, CollabLink Theirs)
{
    /// <summary>Whether what is shared here goes there.</summary>
    public bool Gives => Mine.Sends && Theirs.Receives;

    /// <summary>Whether what is shared there comes here.</summary>
    public bool Takes => Theirs.Sends && Mine.Receives;
}

/// <summary>
/// What both sides of a collaboration do: open a workspace, end one, and keep two synchronisations of one pair apart; and
/// what a host does when a guest asks (ADR-372 §5.4–§5.9). <see cref="CollaborationSync"/> is the guest's side.
/// </summary>
internal sealed class CollaborationWork(
    CollaborationStore store, CollaborationClient client, SecretProtector secrets, NpgsqlDataSource root)
{
    public CollaborationStore Store => store;

    public CollaborationClient Client => client;

    /// <summary>This deployment's own id in a collaboration, as it was when it joined.</summary>
    public static string Self(Collab c) => CollabJson.Text(c.Config, "self") ?? (c.Hosting ? c.HostPortal : string.Empty);

    public (byte[] Secret, int Version) Seal(string text) => (secrets.Protect(text), secrets.KeyVersion);

    public string Unseal(byte[] secret, int version) => secrets.Unprotect(secret, version);

    /// <summary>The key shared with a participant, or a refusal when there is none.</summary>
    public string KeyOf(CollabParticipant with) => with is { Secret: { } sealedKey, KeyVersion: { } version }
        ? Unseal(sealedKey, version)
        : throw new CollaborationException($"'{with.Name}' has no key in this collaboration.", 403);

    /// <summary>A file for one package, removed when it is done with.</summary>
    public static string Scratch()
    {
        string folder = Path.Combine(Path.GetTempPath(), "graticula-collaboration");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Guid.NewGuid().ToString("N") + ".zip");
    }

    public static void Drop(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
            // Swept with the machine's temporary files.
        }
    }

    // ------------------------------------------------------------------------------------------------------- places

    /// <summary>A workspace as this deployment meets one other in it, or null while no group is linked here.</summary>
    public async Task<CollabPlace?> PlaceAsync(
        IServiceProvider services, Collab c, CollabWorkspace w, string peer, CancellationToken cancellation)
    {
        List<CollabParticipant> all = await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);
        List<CollabLink> links = await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false);
        string self = Self(c);

        if (all.Find(p => p.Portal == peer) is not { } other || links.Find(l => l.Portal == self) is not { Group: not null } mine)
        {
            return null;
        }

        CollabLink theirs = links.Find(l => l.Portal == peer) ?? new CollabLink(w.Id, peer, "send", null, false, [], null, null, null);

        if (mine.Access != "sendAndReceive" || theirs.Access != "sendAndReceive" || !theirs.Linked)
        {
            // Edits go both ways only where items do.
            JsonObject config = CollabJson.Copy(mine.Config);
            config["enableFeatureServiceBidirectionalSync"] = false;
            mine = mine with { Config = config };
        }

        CollaborationShelf shelf = new(
            store, await CollaborationCaller.AsAsync(services, mine, cancellation).ConfigureAwait(false), c, w, mine, self,
            all.Find(p => p.Portal == self)?.Name ?? string.Empty, peer, other.Name, KeyOf(other));
        await shelf.ReadAsync(cancellation).ConfigureAwait(false);
        return new CollabPlace(shelf, mine, theirs);
    }

    /// <summary>
    /// Holds a pair of deployments' workspace for one piece of work, on one node of the site; null while another holds it.
    /// </summary>
    public async Task<IAsyncDisposable?> HoldAsync(Guid workspace, string peer, CancellationToken cancellation)
    {
        NpgsqlConnection connection = await root.OpenConnectionAsync(cancellation).ConfigureAwait(false);

        try
        {
            await using NpgsqlCommand take = new("select pg_try_advisory_lock(hashtextextended(@key, 372))", connection);
            take.Parameters.AddWithValue("key", $"{workspace:N}|{peer}");

            if (await take.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is true)
            {
                return new Held(connection, $"{workspace:N}|{peer}");
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await connection.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    private sealed class Held(NpgsqlConnection connection, string key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using NpgsqlCommand give = new("select pg_advisory_unlock(hashtextextended(@key, 372))", connection);
                give.Parameters.AddWithValue("key", key);
                await give.ExecuteScalarAsync().ConfigureAwait(false);
            }
            catch (DbException)
            {
                // The connection is gone, and the lock with it.
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------------------------------------------- ending

    /// <summary>What a participant said becomes of items when it leaves, in the two words both sides read.</summary>
    public static JsonObject Retention(CollabParticipant? of) => CollabJson.Object(of?.Config, "retention");

    /// <summary>Ends what one workspace shared with one other: items are removed or kept as the policies say.</summary>
    public async Task<List<string>> RetireAsync(
        IServiceProvider services, Collab c, CollabWorkspace w, string peer, CancellationToken cancellation)
    {
        List<CollabItem> records = [.. (await store.ItemsAsync(w.Id, cancellation).ConfigureAwait(false)).Where(r => r.Peer == peer)];
        List<CollabParticipant> all = await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);
        string self = Self(c);
        CollabLink? mine = (await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false)).Find(l => l.Portal == self);

        if (records.Count == 0 || mine is null || all.Find(p => p.Portal == peer) is not { } other)
        {
            await store.DeleteReferencesAsync(w.Id, peer, null, cancellation).ConfigureAwait(false);
            return [];
        }

        try
        {
            CollaborationShelf shelf = new(
                store, await CollaborationCaller.AsAsync(services, mine, cancellation).ConfigureAwait(false), c, w, mine, self,
                all.Find(p => p.Portal == self)?.Name ?? string.Empty, peer, other.Name, KeyOf(other));
            await shelf.ReadAsync(cancellation).ConfigureAwait(false);
            return await shelf.RetireAsync(
                Retention(all.Find(p => p.Portal == self)), portal => Retention(all.Find(p => p.Portal == portal)), cancellation).ConfigureAwait(false);
        }
        catch (CollaborationException refused)
        {
            // The member who linked the group is gone: what came stays, and the collaboration still ends.
            await store.DeleteReferencesAsync(w.Id, peer, null, cancellation).ConfigureAwait(false);
            return [.. records.Where(r => r.Received).Select(r => $"{r.Title}: {refused.Message}")];
        }
    }

    /// <summary>
    /// A host ends one guest's part. The guest is told at its next request, so its row stays until then, without its links.
    /// </summary>
    public async Task<List<string>> EndGuestAsync(
        IServiceProvider services, Collab c, CollabParticipant guest, bool told, CancellationToken cancellation)
    {
        List<string> left = [];

        if (guest.Status != "removed")
        {
            foreach (CollabWorkspace w in await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false))
            {
                left.AddRange(await RetireAsync(services, c, w, guest.Portal, cancellation).ConfigureAwait(false));
            }

            await store.DeleteLinksAsync(c.Id, guest.Portal, cancellation).ConfigureAwait(false);
        }

        if (told)
        {
            await store.DeleteParticipantAsync(c.Id, guest.Portal, cancellation).ConfigureAwait(false);

            if (c.State == "ended" && !(await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Exists(p => !p.Hosting))
            {
                await store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
            }
        }
        else
        {
            await store.SaveAsync(guest with { Status = "removed" }, cancellation).ConfigureAwait(false);
        }

        return left;
    }

    /// <summary>A host ends the whole collaboration.</summary>
    public async Task<List<string>> EndAsync(IServiceProvider services, Collab c, CancellationToken cancellation)
    {
        List<string> left = [];
        List<CollabParticipant> guests = [.. (await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Where(p => !p.Hosting)];

        foreach (CollabParticipant guest in guests)
        {
            left.AddRange(await EndGuestAsync(services, c, guest, told: false, cancellation).ConfigureAwait(false));
        }

        if (guests.Count == 0)
        {
            await store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
            return left;
        }

        // Its groups are free for another workspace now.
        await store.DeleteLinksAsync(c.Id, Self(c), cancellation).ConfigureAwait(false);
        await store.SaveAsync(c with { State = "ended" }, cancellation).ConfigureAwait(false);
        return left;
    }

    // --------------------------------------------------------------------------------------- what a host answers a guest

    /// <summary>The collaboration as a guest keeps it: who takes part, the workspaces, and who may do what in each.</summary>
    public async Task<JsonObject> StateAsync(Collab c, CollabParticipant guest, JsonObject said, CancellationToken cancellation)
    {
        if (c.State == "ended" || guest.Status == "removed")
        {
            List<CollabParticipant> had = await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);
            return new JsonObject
            {
                ["ended"] = c.State == "ended" ? "deleted" : "removed", ["retention"] = Retention(had.Find(p => p.Hosting)).DeepClone(),
            };
        }

        await store.SaveAsync(
            guest with
            {
                Status = "active", Name = Short(CollabJson.Text(said, "name"), 200) ?? guest.Name, Config = Config(guest.Config, CollabJson.Object(said, "config")),
                Seen = DateTimeOffset.UtcNow,
            }, cancellation).ConfigureAwait(false);
        List<CollabWorkspace> workspaces = await store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false);
        JsonArray shelves = [];

        foreach (CollabWorkspace w in workspaces)
        {
            List<CollabLink> links = await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false);

            if (links.Find(l => l.Portal == guest.Portal) is { } theirs)
            {
                JsonObject? now = CollabJson.Objects(said, "links").FirstOrDefault(l => CollabJson.Text(l, "workspace") == w.Id.ToString("N"));
                CollabLink next = theirs with { Linked = CollabJson.Flag(now ?? [], "linked"), Config = LinkConfig(CollabJson.Object(now, "config")) };

                if (next.Linked != theirs.Linked || !JsonNode.DeepEquals(next.Config, theirs.Config))
                {
                    await store.SaveAsync(next, cancellation).ConfigureAwait(false);
                }

                links = [.. links.Select(l => l.Portal == guest.Portal ? next : l)];
            }

            shelves.Add(new JsonObject
            {
                ["id"] = w.Id.ToString("N"), ["name"] = w.Name, ["description"] = w.Description, ["config"] = w.Config.DeepClone(),
                ["asked"] = w.Asked?.ToUnixTimeMilliseconds(),
                ["links"] = new JsonArray([.. links.Select(l => (JsonNode)new JsonObject
                {
                    ["portal"] = l.Portal, ["access"] = l.Access, ["linked"] = l.Linked, ["config"] = LinkConfig(l.Config),
                })]),
            });
        }

        return new JsonObject
        {
            ["name"] = c.Name, ["description"] = c.Description, ["config"] = new JsonObject { ["ownerUsername"] = CollabJson.Text(c.Config, "ownerUsername") },
            ["created"] = c.Created.ToUnixTimeMilliseconds(),
            ["workspaces"] = shelves,
            ["participants"] = new JsonArray([.. (await store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false))
                .Where(p => p.Status != "removed").Select(p => (JsonNode)new JsonObject
                {
                    ["portal"] = p.Portal, ["hosting"] = p.Hosting, ["status"] = p.Status, ["url"] = p.Url, ["name"] = p.Name, ["config"] = p.Config.DeepClone(),
                })]),
        };
    }

    private static string? Short(string? text, int most) => text is null || text.Length <= most ? text : text[..most];

    /// <summary>What a guest says about itself, and nothing else it may send.</summary>
    internal static JsonObject Config(JsonObject kept, JsonObject said)
    {
        JsonObject config = CollabJson.Copy(kept);

        foreach (string name in new[] { "contactFirstname", "contactLastname", "contactEmailAddress", "portalVersion" })
        {
            if (Short(CollabJson.Text(said, name), 200) is { } value)
            {
                config[name] = value;
            }
        }

        if (said["retention"] is JsonObject retention)
        {
            config["retention"] = new JsonObject
            {
                ["sent"] = CollabJson.Text(retention, "sent") == "remove" ? "remove" : "participants",
                ["received"] = CollabJson.Text(retention, "received") == "remove" ? "remove" : "keep",
            };
        }

        return config;
    }

    /// <summary>The part of a link's settings the other side is told.</summary>
    internal static JsonObject LinkConfig(JsonObject config) => new()
    {
        ["enableRealtimeSync"] = CollabJson.Flag(config, "enableRealtimeSync"),
        ["copyFeatureServiceData"] = CollabJson.Flag(config, "copyFeatureServiceData"),
        ["enableFeatureServiceBidirectionalSync"] = CollabJson.Flag(config, "enableFeatureServiceBidirectionalSync"),
        ["isServiceProxyEnabled"] = CollabJson.Text(config, "serviceProxyUser") is { Length: > 0 } || CollabJson.Flag(config, "isServiceProxyEnabled"),
    };

    /// <summary>What a workspace sends a guest now, and what the host has of the guest's.</summary>
    public static async Task<JsonObject> ManifestAsync(CollabPlace? place, CancellationToken cancellation)
    {
        if (place is null)
        {
            return new JsonObject { ["linked"] = false };
        }

        CollaborationShelf shelf = place.Shelf;
        List<CollabOffer> offers = place.Gives ? await shelf.OffersAsync(null, cancellation).ConfigureAwait(false) : [];

        if (place.Gives)
        {
            // The guest removes what this list no longer has, from its own record of it.
            foreach (CollabItem gone in shelf.Records.Where(r => !r.Received && !offers.Exists(o => o.Id == r.Local.ToString("N"))).ToList())
            {
                await shelf.ForgetAsync(gone, cancellation).ConfigureAwait(false);
            }
        }

        HashSet<string> here = [.. (await shelf.Export.GroupItemsAsync(place.Mine.Group!.Value, cancellation).ConfigureAwait(false))
            .Select(i => CollabJson.Text(i, "id")).OfType<string>()];
        JsonArray back = [];

        if (place is { Gives: true, Takes: true })
        {
            foreach ((CollabItem record, _, string data) in await shelf.BackAsync(cancellation).ConfigureAwait(false))
            {
                back.Add(new JsonObject { ["item"] = record.PeerItem, ["data"] = data });
            }
        }

        return new JsonObject
        {
            ["linked"] = true,
            ["gives"] = place.Gives,
            ["takes"] = place.Takes,
            ["items"] = new JsonArray([.. offers.Select(o => (JsonNode)new JsonObject
            {
                ["id"] = o.Id, ["title"] = o.Title, ["kind"] = o.Kind, ["form"] = o.Form, ["twoWay"] = o.TwoWay, ["stamp"] = o.Stamp, ["data"] = o.DataStamp,
                ["problem"] = o.Problem,
            })]),
            ["has"] = new JsonArray([.. shelf.Records.Where(r => r.Received && here.Contains(r.Local.ToString("N"))).Select(r => (JsonNode)r.PeerItem)]),
            ["back"] = back,
        };
    }

    /// <summary>Packs what a guest asked for.</summary>
    public static async Task PullAsync(CollabPlace place, JsonObject asked, string file, CancellationToken cancellation)
    {
        CollaborationShelf shelf = place.Shelf;
        JsonObject has = CollabJson.Object(asked, "has");

        if (CollabJson.Text(asked, "back") is { } back)
        {
            if (place is not { Gives: true, Takes: true } || shelf.Received(back) is not { TwoWay: true, Form: "copy" } record
                || await shelf.Import.ItemAsync(record.Local, cancellation).ConfigureAwait(false) is not { } copy)
            {
                throw new CollaborationException("This item has no edits to send back.", 404);
            }

            await shelf.PackBackAsync(record, copy, has, file, cancellation).ConfigureAwait(false);
            return;
        }

        CollabOffer? offer = place.Gives && CollabJson.Text(asked, "item") is { } id
            ? (await shelf.OffersAsync(id, cancellation).ConfigureAwait(false)).FirstOrDefault() : null;

        if (offer is null)
        {
            throw new CollaborationException("This item is no longer shared with the workspace.", 404);
        }

        if (offer.Problem is { } problem)
        {
            throw new CollaborationException(problem, 409);
        }

        await shelf.PackAsync(offer, has, file, cancellation).ConfigureAwait(false);
    }

    /// <summary>Puts here what a guest sent.</summary>
    public static async Task<JsonObject> PushAsync(CollabPlace place, string file, CancellationToken cancellation)
    {
        if (!place.Takes)
        {
            throw new CollaborationException("This workspace does not take items from your organization.", 403);
        }

        if (CollaborationShelf.IsBack(file))
        {
            if (!place.Gives)
            {
                throw new CollaborationException("This workspace does not take edits from your organization.", 403);
            }

            // Both sides changed the row: the guest's is written, and the host's next change of it goes to the guest.
            (_, long wrote) = await place.Shelf.TakeBackAsync(file, string.Empty, keepOwn: false, cancellation).ConfigureAwait(false);
            return new JsonObject { ["wrote"] = wrote };
        }

        (JsonObject told, bool made, _, _) = await place.Shelf.TakeAsync(file, null, keepOwn: false, cancellation).ConfigureAwait(false);
        told["made"] = made;
        return told;
    }

    /// <summary>Records what a guest says it did with what it was given.</summary>
    public static async Task ReportAsync(CollabPlace place, JsonObject said, CancellationToken cancellation)
    {
        CollaborationShelf shelf = place.Shelf;
        JsonObject gens = CollabJson.Object(said, "gens");
        string data = CollabJson.Text(said, "data") ?? string.Empty;

        if (CollabJson.Text(said, "back") is { } back)
        {
            if (shelf.Received(back) is { TwoWay: true } record)
            {
                await shelf.SentBackAsync(record, data, gens, cancellation).ConfigureAwait(false);
            }

            return;
        }

        if (place.Gives && CollabJson.Text(said, "item") is { } id
            && (await shelf.OffersAsync(id, cancellation).ConfigureAwait(false)).FirstOrDefault() is { } offer)
        {
            // What the guest has is what it was given, which may be older than what the item is now.
            await shelf.HasAsync(
                offer with { Form = CollabJson.Text(said, "form") ?? offer.Form, Stamp = CollabJson.Text(said, "stamp") ?? string.Empty, DataStamp = data },
                CollabJson.Object(said, "told"), gens, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Removes here what a guest no longer shares.</summary>
    public static async Task RemoveAsync(CollabPlace place, JsonObject said, CancellationToken cancellation)
    {
        if (CollabJson.Text(said, "item") is { } id && place.Shelf.Received(id) is { } record)
        {
            await place.Shelf.Import.RemoveAsync(record, cancellation).ConfigureAwait(false);
            await place.Shelf.ForgetAsync(record, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Keeps a guest's account of a synchronisation, from this side: what it sent is what was received here.</summary>
    public async Task DoneAsync(CollabWorkspace w, CollabParticipant guest, JsonObject said, CancellationToken cancellation)
    {
        // The id is the guest's word; made from it and the guest, it can name no other participant's record.
        Guid id = new(SHA256.HashData(Encoding.UTF8.GetBytes($"{guest.Portal}|{CollabJson.Text(said, "id")}")).AsSpan(0, 16));
        JsonObject detail = CollabJson.Object(said, "detail");

        await store.SaveAsync(new CollabSync(
            id, w.Id, guest.Portal, CollabJson.Text(said, "kind") is "realtime" ? "realtime" : "scheduled",
            CollabJson.Text(said, "status") is "failed" or "completed_with_failures" ? CollabJson.Text(said, "status")! : "completed",
            At(said, "started"), At(said, "ended"),
            new JsonObject { ["sent"] = Lines(detail, "received"), ["received"] = Lines(detail, "sent"), ["problem"] = Short(CollabJson.Text(detail, "problem"), 2000) }),
            cancellation).ConfigureAwait(false);
    }

    private static DateTimeOffset At(JsonObject said, string name)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        long millis = CollabJson.Number(said, name, 0);
        return millis > 0 && millis < now.AddHours(1).ToUnixTimeMilliseconds() ? DateTimeOffset.FromUnixTimeMilliseconds(millis) : now;
    }

    private static JsonArray Lines(JsonObject detail, string name) =>
        [.. CollabJson.Objects(detail, name).Take(2000).Select(l => (JsonNode)new JsonObject
        {
            ["item"] = Short(CollabJson.Text(l, "item"), 64), ["title"] = Short(CollabJson.Text(l, "title"), 300), ["kind"] = Short(CollabJson.Text(l, "kind"), 100),
            ["did"] = CollabJson.Text(l, "did") is "added" or "updated" or "removed" or "edits" or "skipped" ? CollabJson.Text(l, "did") : "failed",
            ["form"] = CollabJson.Text(l, "form") is "copy" or "reference" ? CollabJson.Text(l, "form") : "item",
            ["message"] = Short(CollabJson.Text(l, "message"), 2000),
        })];
}
