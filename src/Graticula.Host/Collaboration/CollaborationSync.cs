using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Collaboration;

/// <summary>
/// The guest's side of a synchronisation — ADR-372 §5.4, §5.5. Every connection goes from the guest to the host, so a host
/// needs no way into a guest's network: the guest asks what the host has, sends what changed here, fetches what changed
/// there, and tells the host how it went.
/// </summary>
internal sealed partial class CollaborationSync(CollaborationWork work, IServiceProvider services, TimeProvider clock, ILogger<CollaborationSync> log)
{
    /// <summary>How long an item that failed and has not changed is left alone, unless somebody asks for a synchronisation.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (string Stamp, DateTimeOffset Until)> _failed = new(StringComparer.Ordinal);

    // ---------------------------------------------------------------------------------------------------- the settings

    /// <summary>
    /// Brings the host's account of the collaboration here and tells it this side's; null when the collaboration has ended
    /// and is gone from here.
    /// </summary>
    public async Task<Collab?> RefreshAsync(IServiceProvider provided, Collab c, CancellationToken cancellation)
    {
        string self = CollaborationWork.Self(c);
        List<CollabParticipant> all = await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);
        CollabParticipant host = all.Find(p => p.Hosting) ?? throw new CollaborationException("This collaboration has no host.", 409);
        CollabParticipant me = all.Find(p => p.Portal == self) ?? throw new CollaborationException("This organization is not in the collaboration.", 409);
        string key = work.KeyOf(host);

        if (c.State == "ended")
        {
            // Left here before the host could be told.
            await work.Client.AskAsync(c.HostUrl, c.Id, self, key, "leave", [], cancellation).ConfigureAwait(false);
            await work.Store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
            return null;
        }

        List<CollabWorkspace> workspaces = await work.Store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false);
        Dictionary<Guid, CollabLink> mine = [];
        JsonArray links = [];

        foreach (CollabWorkspace w in workspaces)
        {
            if ((await work.Store.LinksAsync(w.Id, cancellation).ConfigureAwait(false)).Find(l => l.Portal == self) is { } link)
            {
                mine[w.Id] = link;
                links.Add(new JsonObject
                {
                    ["workspace"] = w.Id.ToString("N"), ["linked"] = link.Group is not null, ["config"] = CollaborationWork.LinkConfig(link.Config),
                });
            }
        }

        JsonObject state = await work.Client.AskAsync(
            c.HostUrl, c.Id, self, key, "state", new JsonObject { ["name"] = me.Name, ["config"] = me.Config.DeepClone(), ["links"] = links }, cancellation)
            .ConfigureAwait(false);

        if (CollabJson.Text(state, "ended") is not null)
        {
            await work.Store.SaveAsync(host with { Config = With(host.Config, "retention", state["retention"]) }, cancellation).ConfigureAwait(false);

            foreach (CollabWorkspace w in workspaces)
            {
                Left(c, await work.RetireAsync(provided, c, w, host.Portal, cancellation).ConfigureAwait(false));
            }

            await work.Client.AskAsync(c.HostUrl, c.Id, self, key, "leave", [], cancellation).ConfigureAwait(false);
            string how = CollabJson.Text(state, "ended")!;
            JsonObject closed = CollabJson.Copy(c.Config);
            closed["closed"] = how;
            closed["received"] = new JsonObject
            {
                // Either side may have asked for it, and what the page says is what became of the items.
                ["received"] = CollabJson.Text(CollaborationWork.Retention(me), "received") == "remove"
                    || CollabJson.Text(CollabJson.Object(state, "retention"), "sent") == "remove" ? "remove" : "keep",
            };

            // Its groups are free for another workspace, and its administrator reads for a month that the host ended it.
            await work.Store.DeleteLinksAsync(c.Id, self, cancellation).ConfigureAwait(false);
            await work.Store.SaveAsync(c with { State = "ended", Config = closed }, cancellation).ConfigureAwait(false);
            LogEnded(log, c.Name, how);
            return null;
        }

        JsonObject config = CollabJson.Copy(c.Config);
        config["ownerUsername"] = CollabJson.Text(CollabJson.Object(state, "config"), "ownerUsername");
        List<JsonObject> participants = [.. CollabJson.Objects(state, "participants")];
        JsonObject? hosting = participants.Find(p => CollabJson.Flag(p, "hosting"));
        Collab now = c with
        {
            Name = CollabJson.Text(state, "name") ?? c.Name, Description = CollabJson.Text(state, "description") ?? string.Empty, State = "active",
            HostName = CollabJson.Text(hosting, "name") ?? c.HostName, Config = config,
        };

        if (now.Name != c.Name || now.Description != c.Description || now.State != c.State || now.HostName != c.HostName
            || !JsonNode.DeepEquals(now.Config, c.Config))
        {
            await work.Store.SaveAsync(now, cancellation).ConfigureAwait(false);
        }

        foreach (JsonObject p in participants)
        {
            string portal = CollabJson.Text(p, "portal") ?? string.Empty;

            if (portal.Length == 0 || portal == self)
            {
                continue;
            }

            CollabParticipant? had = all.Find(x => x.Portal == portal);
            CollabParticipant next = (had ?? new CollabParticipant(c.Id, portal, false, "active", string.Empty, string.Empty, [], null, null, null, default, default)) with
            {
                Hosting = CollabJson.Flag(p, "hosting"), Status = CollabJson.Text(p, "status") ?? "active",

                // The host's address here is the one its invitation gave, which this side can reach.
                Url = had?.Hosting == true ? had.Url : CollabJson.Text(p, "url") ?? string.Empty,
                Name = CollabJson.Text(p, "name") ?? string.Empty, Config = CollabJson.Copy(p["config"]),
                Secret = null, KeyVersion = null,
            };
            await work.Store.SaveAsync(next with { Seen = next.Hosting ? clock.GetUtcNow() : null }, cancellation).ConfigureAwait(false);
        }

        foreach (CollabParticipant gone in all.Where(p => p.Portal != self && !p.Hosting && !participants.Exists(x => CollabJson.Text(x, "portal") == p.Portal)))
        {
            await work.Store.DeleteParticipantAsync(c.Id, gone.Portal, cancellation).ConfigureAwait(false);
        }

        if (me.Status != "active")
        {
            await work.Store.SaveAsync(me with { Status = "active" }, cancellation).ConfigureAwait(false);
        }

        HashSet<Guid> kept = [];

        foreach (JsonObject one in CollabJson.Objects(state, "workspaces"))
        {
            if (!Guid.TryParse(CollabJson.Text(one, "id"), out Guid id))
            {
                continue;
            }

            kept.Add(id);
            long asked = CollabJson.Number(one, "asked", 0);
            CollabWorkspace? had = workspaces.Find(w => w.Id == id);
            CollabWorkspace next = new(
                id, c.Id, CollabJson.Text(one, "name") ?? string.Empty, CollabJson.Text(one, "description") ?? string.Empty, CollabJson.Copy(one["config"]),
                asked > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(asked) : null, default, default);

            if (had is null || had.Name != next.Name || had.Description != next.Description || had.Asked != next.Asked || !JsonNode.DeepEquals(had.Config, next.Config))
            {
                await work.Store.SaveAsync(next, cancellation).ConfigureAwait(false);
            }

            List<CollabLink> has = had is null ? [] : await work.Store.LinksAsync(id, cancellation).ConfigureAwait(false);
            List<JsonObject> told = [.. CollabJson.Objects(one, "links")];

            foreach (JsonObject l in told)
            {
                string portal = CollabJson.Text(l, "portal") ?? string.Empty;
                string access = CollabJson.Text(l, "access") is "receive" or "sendAndReceive" ? CollabJson.Text(l, "access")! : "send";
                CollabLink? before = has.Find(x => x.Portal == portal);
                CollabLink after = portal == self
                    ? (before ?? new CollabLink(id, self, access, null, false, [], null, null, null)) with { Access = access }
                    : new CollabLink(id, portal, access, null, CollabJson.Flag(l, "linked"), CollabJson.Copy(l["config"]), null, null, null);

                if (before is null || before.Access != after.Access || before.Linked != after.Linked || !JsonNode.DeepEquals(before.Config, after.Config))
                {
                    await work.Store.SaveAsync(after, cancellation).ConfigureAwait(false);
                }
            }
        }

        foreach (CollabWorkspace gone in workspaces.Where(w => !kept.Contains(w.Id)))
        {
            Left(c, await work.RetireAsync(provided, c, gone, host.Portal, cancellation).ConfigureAwait(false));
            await work.Store.DeleteWorkspaceAsync(gone.Id, cancellation).ConfigureAwait(false);
        }

        return now;
    }

    private static JsonObject With(JsonObject config, string name, JsonNode? value)
    {
        JsonObject next = CollabJson.Copy(config);
        next[name] = value?.DeepClone();
        return next;
    }

    private void Left(Collab c, List<string> left)
    {
        foreach (string one in left)
        {
            LogKept(log, c.Name, one);
        }
    }

    /// <summary>This guest leaves. The host is told now, or by the schedule when it can be reached again.</summary>
    /// <returns>What could not be removed here, in words.</returns>
    public async Task<List<string>> LeaveAsync(IServiceProvider provided, Collab c, CancellationToken cancellation)
    {
        List<string> left = [];
        string self = CollaborationWork.Self(c);
        List<CollabParticipant> all = await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false);

        if (all.Find(p => p.Hosting) is not { } host)
        {
            await work.Store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
            return left;
        }

        if (c.State == "active")
        {
            try
            {
                // The host learns this side's last policy before it is asked to act on it.
                await RefreshAsync(provided, c, cancellation).ConfigureAwait(false);
            }
            catch (CollaborationException)
            {
                // Told later, with the policy as it knew it.
            }
        }

        if (await work.Store.FindAsync(c.Id, cancellation).ConfigureAwait(false) is { Closed: not null })
        {
            // The host had ended it already: there is nobody to tell, and leaving is putting the note of it away.
            await work.Store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
            return left;
        }

        foreach (CollabWorkspace w in await work.Store.WorkspacesAsync(c.Id, cancellation).ConfigureAwait(false))
        {
            left.AddRange(await work.RetireAsync(provided, c, w, host.Portal, cancellation).ConfigureAwait(false));
        }

        await work.Store.DeleteLinksAsync(c.Id, self, cancellation).ConfigureAwait(false);

        if (c.State == "pending")
        {
            // The host has not taken this side in, so there is nothing to tell it.
            await work.Store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
            return left;
        }

        if (await work.Store.FindAsync(c.Id, cancellation).ConfigureAwait(false) is null)
        {
            return left;
        }

        await work.Store.SaveAsync(c with { State = "ended" }, cancellation).ConfigureAwait(false);

        try
        {
            await work.Client.AskAsync(c.HostUrl, c.Id, self, work.KeyOf(host), "leave", [], cancellation).ConfigureAwait(false);
            await work.Store.DeleteAsync(c.Id, cancellation).ConfigureAwait(false);
        }
        catch (CollaborationException)
        {
            // Asked again by the schedule until the host answers, for a month.
        }

        return left;
    }

    // ------------------------------------------------------------------------------------------------ synchronisation

    /// <summary>Starts a synchronisation somebody asked for, and answers with its id at once.</summary>
    public async Task<Guid> StartAsync(Collab c, CollabWorkspace w, CancellationToken cancellation)
    {
        CollabParticipant host = (await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(p => p.Hosting)
            ?? throw new CollaborationException("This collaboration has no host.", 409);

        if ((await work.Store.LinksAsync(w.Id, cancellation).ConfigureAwait(false)).Find(l => l.Portal == CollaborationWork.Self(c)) is not { Group: not null })
        {
            throw new CollaborationException("Link a group to this workspace first.", 409);
        }

        if (c.State == "pending")
        {
            throw new CollaborationException("The host has not imported this organization's response yet, so there is nothing to synchronize with.", 409);
        }

        if ((await work.Store.SyncsAsync(w.Id, 1, cancellation).ConfigureAwait(false)).Exists(s => Running(s)))
        {
            throw new CollaborationException("A synchronization of this workspace is already running.", 409);
        }

        CollabSync run = new(Guid.NewGuid(), w.Id, host.Portal, "scheduled", "in_progress", clock.GetUtcNow(), null, []);
        await work.Store.SaveAsync(run, cancellation).ConfigureAwait(false);
        Guid tenant = TenantScope.Effective;

        _ = Task.Run(
            async () =>
            {
                using IDisposable job = TenantScope.EnterJob(tenant);
                using IServiceScope scope = services.CreateScope();

                try
                {
                    Collab? now = await RefreshAsync(scope.ServiceProvider, c, CancellationToken.None).ConfigureAwait(false);
                    CollabWorkspace? still = now is null ? null
                        : (await work.Store.WorkspacesAsync(c.Id, CancellationToken.None).ConfigureAwait(false)).Find(x => x.Id == w.Id);

                    if (now is not null && still is not null)
                    {
                        await RunAsync(scope.ServiceProvider, now, still, "scheduled", asked: true, run, CancellationToken.None).ConfigureAwait(false);
                    }
                }
#pragma warning disable CA1031 // Recorded as the run's own failure, which is where its reader looks.
                catch (Exception failed)
#pragma warning restore CA1031
                {
                    await FailAsync(run, failed).ConfigureAwait(false);
                }
            },
            CancellationToken.None);

        return run.Id;
    }

    /// <summary>Whether a run is still going, and not one that a restart cut off.</summary>
    internal static bool Running(CollabSync run) => run.Status == "in_progress" && run.Started > DateTimeOffset.UtcNow.AddHours(-6);

    private async Task FailAsync(CollabSync run, Exception failed)
    {
        if (failed is not CollaborationException)
        {
            LogFailed(log, run.Workspace, failed);
        }

        try
        {
            await work.Store.SaveAsync(
                run with
                {
                    Status = "failed", Ended = clock.GetUtcNow(),
                    Detail = new JsonObject { ["problem"] = failed is CollaborationException said ? said.Message : "The synchronization stopped with an error. The server's log says what it was." },
                }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException)
        {
            // The workspace went away with the collaboration while it was synchronising.
        }
    }

    private sealed class Run(CancellationToken cancellation)
    {
        public CancellationToken Cancellation { get; } = cancellation;

        public JsonArray Sent { get; } = [];

        public JsonArray Received { get; } = [];

        public string? Problem { get; set; }

        public long Out { get; set; }

        public long In { get; set; }

        public static void Say(JsonArray to, string id, string title, string kind, string form, string did, string? message = null) =>
            to.Add(new JsonObject { ["item"] = id, ["title"] = title, ["kind"] = kind, ["form"] = form, ["did"] = did, ["message"] = message });

        public int Count(string did) => Sent.Concat(Received).Count(l => CollabJson.Text(l, "did") == did);
    }

    /// <summary>One synchronisation of one workspace.</summary>
    /// <param name="provided">Services of the run's own scope.</param>
    /// <param name="c">The collaboration, as just refreshed.</param>
    /// <param name="w">The workspace.</param>
    /// <param name="kind"><c>scheduled</c> or <c>realtime</c>; a real-time run that finds nothing to do leaves no record.</param>
    /// <param name="asked">Whether somebody asked for it, so that what failed before is tried again.</param>
    /// <param name="record">The record already made for it, or null.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task RunAsync(
        IServiceProvider provided, Collab c, CollabWorkspace w, string kind, bool asked, CollabSync? record, CancellationToken cancellation)
    {
        CollabParticipant host = (await work.Store.ParticipantsAsync(c.Id, cancellation).ConfigureAwait(false)).Find(p => p.Hosting)
            ?? throw new CollaborationException("This collaboration has no host.", 409);
        await using IAsyncDisposable? hold = await work.HoldAsync(w.Id, host.Portal, cancellation).ConfigureAwait(false);

        if (hold is null)
        {
            if (record is not null)
            {
                await FailAsync(record, new CollaborationException("A synchronization of this workspace was already running.", 409)).ConfigureAwait(false);
            }

            return;
        }

        DateTimeOffset started = record?.Started ?? clock.GetUtcNow();
        record ??= new CollabSync(Guid.NewGuid(), w.Id, host.Portal, kind, "in_progress", started, null, []);

        if (kind != "realtime")
        {
            await work.Store.SaveAsync(record, cancellation).ConfigureAwait(false);
        }

        Run run = new(cancellation);
        bool linked = true;

        try
        {
            linked = await CrossAsync(provided, c, w, host, asked, run).ConfigureAwait(false);
        }
        catch (CollaborationException refused)
        {
            run.Problem = refused.Message;
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            LogFailed(log, w.Id, failed);
            run.Problem = "The synchronization stopped with an error. The server's log says what it was.";
        }

        await work.Store.RanAsync(w.Id, CollaborationWork.Self(c), started, CancellationToken.None).ConfigureAwait(false);
        bool quiet = run.Sent.Count == 0 && run.Received.Count == 0;

        if (kind == "realtime" && quiet && (run.Problem is null || await SaidAsync(w, run.Problem).ConfigureAwait(false)))
        {
            return;
        }

        int failures = run.Count("failed") + run.Count("skipped");
        CollabSync ended = record with
        {
            Status = run.Problem is not null ? "failed" : failures > 0 ? "completed_with_failures" : "completed", Ended = clock.GetUtcNow(),
            Detail = new JsonObject
            {
                ["sent"] = run.Sent, ["received"] = run.Received, ["problem"] = run.Problem,
                ["waiting"] = linked ? null : "The host has not linked a group to this workspace yet.",
            },
        };
        await work.Store.SaveAsync(ended, CancellationToken.None).ConfigureAwait(false);

        if (linked)
        {
            try
            {
                await work.Client.AskAsync(
                    c.HostUrl, c.Id, CollaborationWork.Self(c), work.KeyOf(host), "done",
                    new JsonObject
                    {
                        ["workspace"] = w.Id.ToString("N"), ["id"] = ended.Id.ToString("N"), ["kind"] = ended.Kind, ["status"] = ended.Status,
                        ["started"] = ended.Started.ToUnixTimeMilliseconds(), ["ended"] = ended.Ended!.Value.ToUnixTimeMilliseconds(),
                        ["detail"] = ended.Detail.DeepClone(),
                    }, cancellation).ConfigureAwait(false);
            }
            catch (CollaborationException)
            {
                // The host's own list misses this run; nothing that crossed depends on it.
            }
        }
    }

    /// <summary>Whether the last run already said this problem, so that a real-time workspace does not say it every minute.</summary>
    private async Task<bool> SaidAsync(CollabWorkspace w, string problem) =>
        await work.Store.SyncsAsync(w.Id, 1, CancellationToken.None).ConfigureAwait(false) is [{ } last, ..]
            && CollabJson.Text(last.Detail, "problem") == problem && last.Started > clock.GetUtcNow() - Rest;

    private bool Resting(string key, string stamp, bool asked)
    {
        if (asked)
        {
            _failed.TryRemove(key, out _);
            return false;
        }

        return _failed.TryGetValue(key, out (string Stamp, DateTimeOffset Until) was) && was.Stamp == stamp && was.Until > clock.GetUtcNow();
    }

    private void Failed(string key, string stamp)
    {
        DateTimeOffset now = clock.GetUtcNow();

        foreach ((string old, (string Stamp, DateTimeOffset Until) was) in _failed)
        {
            if (was.Until <= now)
            {
                _failed.TryRemove(old, out _);
            }
        }

        _failed[key] = (stamp, now + Rest);
    }

    private async Task<bool> CrossAsync(IServiceProvider provided, Collab c, CollabWorkspace w, CollabParticipant host, bool asked, Run run)
    {
        CancellationToken cancellation = run.Cancellation;

        if (await work.PlaceAsync(provided, c, w, host.Portal, cancellation).ConfigureAwait(false) is not { } place)
        {
            throw new CollaborationException("No group is linked to this workspace here.", 409);
        }

        CollaborationShelf shelf = place.Shelf;
        string self = CollaborationWork.Self(c);
        string key = work.KeyOf(host);
        string id = w.Id.ToString("N");

        Task<JsonObject> AskAsync(string operation, JsonObject body)
        {
            body["workspace"] = id;
            return work.Client.AskAsync(c.HostUrl, c.Id, self, key, operation, body, cancellation);
        }

        async Task<JsonObject> SendAsync(string file)
        {
            run.Out += new FileInfo(file).Length;
            return await work.Client.SendAsync(c.HostUrl, c.Id, self, key, "push", file, cancellation).ConfigureAwait(false);
        }

        async Task FetchAsync(JsonObject body, string file)
        {
            body["workspace"] = id;
            run.In += await work.Client.FetchAsync(
                c.HostUrl, c.Id, self, key, "pull", body, file, w.MaximumItemBytes + (16 * 1024 * 1024), cancellation).ConfigureAwait(false);
        }

        // One item's failure is said and the rest go on.
        async Task EachAsync(JsonArray lines, string item, string title, string kind, string form, string stamp, Func<string, Task<string?>> cross)
        {
            string resting = $"{id}|{(ReferenceEquals(lines, run.Sent) ? "out" : "in")}|{item}";

            if (Resting(resting, stamp, asked))
            {
                return;
            }

            if ((ReferenceEquals(lines, run.Sent) ? run.Out : run.In) >= w.MaximumPackageBytes)
            {
                Run.Say(lines, item, title, kind, form, "skipped",
                    $"This synchronization reached the workspace's {w.MaximumPackageBytes / 1024 / 1024} MB, so the item waits for the next one.");
                return;
            }

            string file = CollaborationWork.Scratch();

            try
            {
                if (await cross(file).ConfigureAwait(false) is { } did)
                {
                    int bar = did.IndexOf('|', StringComparison.Ordinal);
                    Run.Say(lines, item, title, kind, form, bar < 0 ? did : did[..bar], bar < 0 ? null : did[(bar + 1)..]);
                }

                _failed.TryRemove(resting, out _);
            }
            catch (CollaborationException refused) when (refused.Status != 502 || !refused.Message.Contains("could not be reached", StringComparison.Ordinal))
            {
                Run.Say(lines, item, title, kind, form, "failed", refused.Message);
                Failed(resting, stamp);
            }
            finally
            {
                CollaborationWork.Drop(file);
            }
        }

        JsonObject manifest = await AskAsync("manifest", []).ConfigureAwait(false);

        if (!CollabJson.Flag(manifest, "linked"))
        {
            return false;
        }

        bool gives = place.Gives && CollabJson.Flag(manifest, "takes");
        bool takes = place.Takes && CollabJson.Flag(manifest, "gives");
        bool both = gives && takes;

        // First what was edited here in the copies that came from there: a row changed on both sides is then this side's.
        if (both)
        {
            foreach ((CollabItem record, JsonObject item, string data) in await shelf.BackAsync(cancellation).ConfigureAwait(false))
            {
                if (CollabJson.Text(CollabJson.Object(record.State, "sent"), "data") == data)
                {
                    continue;
                }

                await EachAsync(run.Sent, record.Local.ToString("N"), record.Title, record.Kind, "copy", data, async file =>
                {
                    JsonObject packed = await shelf.PackBackAsync(record, item, null, file, cancellation).ConfigureAwait(false);
                    bool nothing = CollaborationShelf.Empty(packed);

                    if (!nothing)
                    {
                        await SendAsync(file).ConfigureAwait(false);
                    }

                    await shelf.SentBackAsync(record, data, CollabJson.Object(packed, "gens"), cancellation).ConfigureAwait(false);
                    return nothing ? null : "edits";
                }).ConfigureAwait(false);
            }
        }

        // Then what is shared here.
        List<CollabOffer> offers = gives ? await shelf.OffersAsync(null, cancellation).ConfigureAwait(false) : [];
        HashSet<string> there = [.. CollabJson.Array(manifest, "has").Select(i => i?.GetValue<string>()).OfType<string>()];

        foreach (CollabOffer offer in offers)
        {
            CollabItem? record = shelf.Sent(offer.Id);
            JsonObject sent = CollabJson.Object(record?.State, "sent");

            if (offer.Problem is null && record is not null && there.Contains(offer.Id) && record.Form == offer.Form && record.TwoWay == offer.TwoWay
                && CollabJson.Text(sent, "stamp") == offer.Stamp && CollabJson.Text(sent, "data") == offer.DataStamp)
            {
                continue;
            }

            await EachAsync(run.Sent, offer.Id, offer.Title, offer.Kind, offer.Form, $"{offer.Stamp}|{offer.DataStamp}|{offer.Problem}", async file =>
            {
                if (offer.Problem is { } problem)
                {
                    throw new CollaborationException(problem);
                }

                // Gone from there: all of it goes again.
                JsonObject packed = await shelf.PackAsync(offer, record is null || there.Contains(offer.Id) ? null : [], file, cancellation).ConfigureAwait(false);
                JsonObject told = await SendAsync(file).ConfigureAwait(false);
                await shelf.HasAsync(offer, told, CollabJson.Object(packed, "gens"), cancellation).ConfigureAwait(false);
                return Did(CollabJson.Flag(told, "made"), CollabJson.Array(told, "notes"), CollabJson.Text(packed, "fallbackWhy"));
            }).ConfigureAwait(false);
        }

        if (gives)
        {
            foreach (CollabItem gone in shelf.Records.Where(r => !r.Received && !offers.Exists(o => o.Id == r.Local.ToString("N"))).ToList())
            {
                await EachAsync(run.Sent, gone.Local.ToString("N"), gone.Title, gone.Kind, gone.Form, "removed", async _ =>
                {
                    await AskAsync("remove", new JsonObject { ["item"] = gone.Local.ToString("N") }).ConfigureAwait(false);
                    await shelf.ForgetAsync(gone, cancellation).ConfigureAwait(false);
                    return "removed";
                }).ConfigureAwait(false);
            }
        }

        // Then the edits the host made to its copies of what is shared here.
        if (both)
        {
            foreach (JsonObject back in CollabJson.Objects(manifest, "back"))
            {
                string item = CollabJson.Text(back, "item") ?? string.Empty;
                string data = CollabJson.Text(back, "data") ?? string.Empty;

                if (shelf.Sent(item) is not { TwoWay: true, Form: "copy" } record || CollabJson.Text(CollabJson.Object(record.State, "got"), "data") == data)
                {
                    continue;
                }

                await EachAsync(run.Received, item, record.Title, record.Kind, "copy", data, async file =>
                {
                    await FetchAsync(
                        new JsonObject
                        {
                            ["back"] = item,
                            ["has"] = new JsonObject { ["gens"] = CollabJson.Object(CollabJson.Object(record.State, "got"), "gens").DeepClone() },
                        }, file).ConfigureAwait(false);
                    (CollabItem kept, long wrote) = await shelf.TakeBackAsync(file, data, keepOwn: true, cancellation).ConfigureAwait(false);
                    await AskAsync("report", new JsonObject
                    {
                        ["back"] = item, ["data"] = data, ["gens"] = CollabJson.Object(CollabJson.Object(kept.State, "got"), "gens").DeepClone(),
                    }).ConfigureAwait(false);
                    return wrote > 0 ? "edits" : null;
                }).ConfigureAwait(false);
            }
        }

        // And last what the host shares.
        if (takes)
        {
            HashSet<string> here = [.. (await shelf.Export.GroupItemsAsync(place.Mine.Group!.Value, cancellation).ConfigureAwait(false))
                .Select(i => CollabJson.Text(i, "id")).OfType<string>()];
            List<JsonObject> listed = [.. CollabJson.Objects(manifest, "items")];

            foreach (JsonObject one in listed)
            {
                string item = CollabJson.Text(one, "id") ?? string.Empty;
                string form = CollabJson.Text(one, "form") ?? "item";
                string stamp = CollabJson.Text(one, "stamp") ?? string.Empty;
                string data = CollabJson.Text(one, "data") ?? string.Empty;
                bool twoWay = CollabJson.Flag(one, "twoWay");
                CollabItem? record = shelf.Received(item);
                JsonObject got = CollabJson.Object(record?.State, "got");
                bool present = record is not null && here.Contains(record.Local.ToString("N"));

                if (one["problem"] is null && present && record!.Form == form && record.TwoWay == twoWay && CollabJson.Text(got, "stamp") == stamp
                    && CollabJson.Text(got, "data") == data)
                {
                    continue;
                }

                await EachAsync(
                    run.Received, item, CollabJson.Text(one, "title") ?? item, CollabJson.Text(one, "kind") ?? string.Empty, form,
                    $"{stamp}|{data}|{CollabJson.Text(one, "problem")}", async file =>
                    {
                        if (CollabJson.Text(one, "problem") is { } problem)
                        {
                            throw new CollaborationException(problem);
                        }

                        bool same = present && record!.Form == "copy" && form == "copy";
                        await FetchAsync(
                            new JsonObject
                            {
                                ["item"] = item,
                                ["has"] = same ? new JsonObject { ["data"] = got["data"]?.DeepClone(), ["gens"] = got["gens"]?.DeepClone() } : [],
                            }, file).ConfigureAwait(false);
                        (JsonObject told, bool made, _, _) = await shelf.TakeAsync(file, (stamp, data), keepOwn: twoWay, cancellation).ConfigureAwait(false);
                        await AskAsync("report", new JsonObject
                        {
                            ["item"] = item, ["form"] = form, ["stamp"] = stamp, ["data"] = data, ["told"] = told.DeepClone(),
                            ["gens"] = CollabJson.Object(CollabJson.Object(shelf.Received(item)?.State, "got"), "gens").DeepClone(),
                        }).ConfigureAwait(false);
                        return Did(made, CollabJson.Array(told, "notes"), CollabJson.Text(told, "fallback") is { Length: > 0 }
                            ? "The host could not send a copy, so this is a reference to its layer." : null);
                    }).ConfigureAwait(false);
            }

            foreach (CollabItem gone in shelf.Records.Where(r => r.Received && !listed.Exists(o =>
                string.Equals(CollabJson.Text(o, "id"), r.PeerItem, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                await EachAsync(run.Received, gone.PeerItem, gone.Title, gone.Kind, gone.Form, "removed", async _ =>
                {
                    await shelf.Import.RemoveAsync(gone, cancellation).ConfigureAwait(false);
                    await shelf.ForgetAsync(gone, cancellation).ConfigureAwait(false);
                    return "removed";
                }).ConfigureAwait(false);
            }
        }

        return true;
    }

    private static string Did(bool made, JsonArray notes, string? why)
    {
        string said = string.Join(' ', notes.Select(n => n?.GetValue<string>()).Append(why).Where(n => !string.IsNullOrWhiteSpace(n)));
        return (made ? "added" : "updated") + (said.Length > 0 ? "|" + said : string.Empty);
    }

    [LoggerMessage(EventId = 3720, Level = LogLevel.Information, Message = "The collaboration '{Name}' ended ({How}) and was removed here.")]
    private static partial void LogEnded(ILogger logger, string name, string how);

    [LoggerMessage(EventId = 3721, Level = LogLevel.Warning, Message = "The collaboration '{Name}' ended and an item could not be removed: {What}")]
    private static partial void LogKept(ILogger logger, string name, string what);

    [LoggerMessage(EventId = 3722, Level = LogLevel.Warning, Message = "The synchronization of workspace {Workspace} stopped with an error.")]
    private static partial void LogFailed(ILogger logger, Guid workspace, Exception failed);
}

/// <summary>
/// Runs each guest's synchronisations when they are due — ADR-372 §5.5. Once a minute it asks each host how the collaboration
/// stands, which also says whether the host asked for a synchronisation, and runs the workspaces whose time has come.
/// </summary>
internal sealed partial class CollaborationScheduler(
    CollaborationSync sync, CollaborationStore store, IServiceProvider services, TimeProvider clock, ILogger<CollaborationScheduler> log,
    SiteSingletons? site = null) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private const int AtOnce = 4;

    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly ConcurrentDictionary<Guid, (int Times, DateTimeOffset Until, string Why)> _waiting = new();
    private readonly SemaphoreSlim _slots = new(AtOnce, AtOnce);
    private DateTimeOffset _forgot = DateTimeOffset.MinValue;

    public override void Dispose()
    {
        _slots.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Every, clock);

        try
        {
            do
            {
                try
                {
                    if (site is null || await site.LeadsAsync(SiteSingletons.Collaborations, stoppingToken).ConfigureAwait(false))
                    {
                        await PassAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception failed) when (failed is not OperationCanceledException)
                {
                    LogPassFailed(log, failed);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // The server is stopping.
        }
    }

    internal async Task PassAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();

        if (now - _forgot > TimeSpan.FromHours(6))
        {
            await store.ForgetEndedAsync(cancellation).ConfigureAwait(false);
            _forgot = now;
        }

        List<(Guid Tenant, Guid Collaboration)> joined = await store.GuestingAsync(cancellation).ConfigureAwait(false);

        // What a collaboration that is gone left behind.
        foreach (Guid gone in _running.Keys.Concat(_waiting.Keys).Except(joined.Select(j => j.Collaboration)))
        {
            _waiting.TryRemove(gone, out _);

            if (_running.TryGetValue(gone, out Task? last) && last.IsCompleted)
            {
                _running.TryRemove(gone, out _);
            }
        }

        foreach ((Guid tenant, Guid id) in joined)
        {
            if ((_running.TryGetValue(id, out Task? busy) && !busy.IsCompleted) || (_waiting.TryGetValue(id, out var wait) && wait.Until > now))
            {
                continue;
            }

            _running[id] = Task.Run(() => OneAsync(tenant, id, cancellation), cancellation);
        }
    }

    private async Task OneAsync(Guid tenant, Guid id, CancellationToken cancellation)
    {
        await _slots.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            using IDisposable job = TenantScope.EnterJob(tenant);
            using IServiceScope scope = services.CreateScope();

            if (await store.FindAsync(id, cancellation).ConfigureAwait(false) is not { } c
                || await sync.RefreshAsync(scope.ServiceProvider, c, cancellation).ConfigureAwait(false) is not { } now)
            {
                return;
            }

            foreach (CollabWorkspace w in await store.WorkspacesAsync(id, cancellation).ConfigureAwait(false))
            {
                List<CollabLink> links = await store.LinksAsync(w.Id, cancellation).ConfigureAwait(false);

                if (links.Find(l => l.Portal == CollaborationWork.Self(now)) is not { Group: not null } mine)
                {
                    continue;
                }

                bool asked = w.Asked is { } at && (mine.Ran is not { } ran || at > ran);
                bool due = mine.Next() is { } next && next <= clock.GetUtcNow();

                if (due && !asked)
                {
                    await store.SaveAsync(mine with { Config = Counted(mine) }, cancellation).ConfigureAwait(false);
                }

                // Either side may send as changes are made. The connection is this side's to open in both cases.
                if (asked || due || mine.Immediate || links.Exists(l => l.Portal == now.HostPortal && l is { Linked: true, Immediate: true, Sends: true }))
                {
                    await sync.RunAsync(scope.ServiceProvider, now, w, asked || due ? "scheduled" : "realtime", asked, null, cancellation).ConfigureAwait(false);
                }
            }

            _waiting.TryRemove(id, out _);
        }
        catch (CollaborationException refused)
        {
            // Pending until the host imports the response, or the host is away: asked less and less often, up to a quarter hour.
            int times = _waiting.TryGetValue(id, out var was) ? was.Times + 1 : 1;
            _waiting[id] = (times, clock.GetUtcNow().AddMinutes(Math.Min(15, times)), refused.Message);

            if (was.Why != refused.Message)
            {
                LogRefused(log, id, refused.Message);
            }
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            LogPassFailed(log, failed);
        }
        finally
        {
            _slots.Release();
        }
    }

    private static JsonObject Counted(CollabLink mine)
    {
        JsonObject config = CollabJson.Copy(mine.Config);
        JsonObject schedule = CollabJson.Copy(mine.Schedule);
        schedule["runs"] = CollabJson.Number(schedule, "runs", 0) + 1;
        config["schedule"] = schedule;
        return config;
    }

    /// <summary>Why the last request to a collaboration's host failed, for its page; null when it did not.</summary>
    public string? Problem(Guid collaboration) => _waiting.TryGetValue(collaboration, out var was) ? was.Why : null;

    /// <summary>Asks the host again at the next minute, whatever failed before.</summary>
    public void Wake(Guid collaboration) => _waiting.TryRemove(collaboration, out _);

    [LoggerMessage(EventId = 3723, Level = LogLevel.Warning, Message = "The collaborations' pass failed; the next minute will try again.")]
    private static partial void LogPassFailed(ILogger logger, Exception failed);

    [LoggerMessage(EventId = 3724, Level = LogLevel.Information, Message = "Collaboration {Collaboration} waits for its host: {Why}")]
    private static partial void LogRefused(ILogger logger, Guid collaboration, string why);
}
