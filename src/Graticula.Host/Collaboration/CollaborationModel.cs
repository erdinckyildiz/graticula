using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Graticula.Host.Collaboration;

/// <summary>What a collaboration refuses, in words the administrator reads — ADR-372.</summary>
internal sealed class CollaborationException : Exception
{
    public CollaborationException(string message, int status = 400)
        : base(message) => Status = status;

    public CollaborationException(string message, Exception inner)
        : base(message, inner) => Status = 502;

    /// <summary>The status the refusal is answered with.</summary>
    public int Status { get; }
}

/// <summary>A collaboration, as either side keeps it.</summary>
/// <param name="Id">Its id, the same on every side.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Hosting">Whether this deployment is its host.</param>
/// <param name="State"><c>active</c>; <c>pending</c>, a guest whose response the host has not imported; or <c>ended</c>.</param>
/// <param name="HostPortal">The host's organisation id.</param>
/// <param name="HostUrl">The host's address.</param>
/// <param name="HostName">The host's name.</param>
/// <param name="Config">Its settings: the retention policy and its owner.</param>
/// <param name="CreatedBy">Who made it here.</param>
/// <param name="Created">When.</param>
/// <param name="Changed">When it was last changed.</param>
internal sealed record Collab(
    Guid Id, string Name, string Description, bool Hosting, string State, string HostPortal, string HostUrl, string HostName,
    JsonObject Config, string CreatedBy, DateTimeOffset Created, DateTimeOffset Changed)
{
    /// <summary>
    /// How its host ended it, on a guest that has carried that out: <c>deleted</c>, or <c>removed</c> with this organisation
    /// alone. The row stays a month so that its administrator learns what happened; nothing is asked of anybody any more.
    /// </summary>
    public string? Closed => State == "ended" ? CollabJson.Text(Config, "closed") : null;
}

/// <summary>One deployment that takes part.</summary>
internal sealed record CollabParticipant(
    Guid Collaboration, string Portal, bool Hosting, string Status, string Url, string Name, JsonObject Config, byte[]? Secret,
    int? KeyVersion, DateTimeOffset? Seen, DateTimeOffset Created, DateTimeOffset Changed);

/// <summary>A workspace: the shelf a group on each side is linked to.</summary>
internal sealed record CollabWorkspace(
    Guid Id, Guid Collaboration, string Name, string Description, JsonObject Config, DateTimeOffset? Asked, DateTimeOffset Created,
    DateTimeOffset Changed)
{
    /// <summary>The largest item sent as a copy, in bytes.</summary>
    public long MaximumItemBytes => Math.Max(1, CollabJson.Number(Config, "maxItemSizeInMB", 1024)) * 1024 * 1024;

    /// <summary>The most one synchronisation sends in each direction, in bytes.</summary>
    public long MaximumPackageBytes => Math.Max(1, CollabJson.Number(Config, "maxReplicationPackageSizeInMB", 5120)) * 1024 * 1024;

    /// <summary>Whether a layer that cannot be sent as a copy is sent as a reference.</summary>
    public bool ReferenceWhenCopyFails => CollabJson.Flag(Config, "copyByRefIfCopyFail");
}

/// <summary>What one deployment may do in a workspace, and — for this deployment — the group and how it sends.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Portal">Whose link it is.</param>
/// <param name="Access"><c>send</c>, <c>receive</c> or <c>sendAndReceive</c>.</param>
/// <param name="Group">The linked group, for this deployment's own link.</param>
/// <param name="Linked">Whether a group is linked there.</param>
/// <param name="Config">How layers are sent and when a synchronisation runs.</param>
/// <param name="ActsAs">The member who linked the group, whose rights every synchronisation has.</param>
/// <param name="Origin">This deployment's address when it was linked.</param>
/// <param name="Ran">When the schedule last ran.</param>
internal sealed record CollabLink(
    Guid Workspace, string Portal, string Access, Guid? Group, bool Linked, JsonObject Config, string? ActsAs, string? Origin,
    DateTimeOffset? Ran)
{
    public bool Sends => Access is "send" or "sendAndReceive";

    public bool Receives => Access is "receive" or "sendAndReceive";

    /// <summary>Whether feature layers are sent as copies rather than as references.</summary>
    public bool Copies => CollabJson.Flag(Config, "copyFeatureServiceData");

    /// <summary>Whether copies carry edits both ways.</summary>
    public bool TwoWay => Copies && CollabJson.Flag(Config, "enableFeatureServiceBidirectionalSync");

    /// <summary>Whether changes are sent as they are made rather than at an interval.</summary>
    public bool Immediate => CollabJson.Flag(Config, "enableRealtimeSync");

    /// <summary>When a synchronisation runs by itself: <c>startTime</c>, <c>interval</c> in hours, <c>repeatCount</c>, <c>runs</c> and <c>paused</c>.</summary>
    public JsonObject Schedule => CollabJson.Object(Config, "schedule");

    /// <summary>When the schedule next runs, or null when there is none, it is paused, or it has run as often as it was asked to.</summary>
    public DateTimeOffset? Next()
    {
        long hours = CollabJson.Number(Schedule, "interval", 0);
        long most = CollabJson.Number(Schedule, "repeatCount", -1);

        if (hours <= 0 || CollabJson.Flag(Schedule, "paused") || (most >= 0 && CollabJson.Number(Schedule, "runs", 0) > most))
        {
            return null;
        }

        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(CollabJson.Number(Schedule, "startTime", 0));

        if (Ran is not { } ran || ran < start)
        {
            return start;
        }

        // On the grid the start time makes, so that a run which took long does not push every later one.
        long since = (long)Math.Floor((ran - start).TotalHours / hours) + 1;
        return start.AddHours(since * hours);
    }

    /// <summary>The member whose reading a reference is served with, without its reader signing in; null for nobody.</summary>
    public string? ServesReferencesAs => CollabJson.Text(Config, "serviceProxyUser") is { Length: > 0 } name ? name : null;
}

/// <summary>An invitation the host made, or a guest accepted.</summary>
internal sealed record CollabInvitation(
    Guid Id, Guid Collaboration, string GuestUrl, string? GuestPortal, string Status, JsonObject Body, byte[] Secret, int KeyVersion,
    DateTimeOffset Created, DateTimeOffset Changed, DateTimeOffset Expires);

/// <summary>An item sent to or received from a peer.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Peer">The deployment on the other end of this pair.</param>
/// <param name="Local">The item here.</param>
/// <param name="PeerItem">The item there, empty until known.</param>
/// <param name="Received">Whether it came from the peer.</param>
/// <param name="Form"><c>item</c>, <c>copy</c> or <c>reference</c>.</param>
/// <param name="TwoWay">Whether edits go both ways.</param>
/// <param name="Title">Its title.</param>
/// <param name="Kind">Its item type.</param>
/// <param name="SourcePortal">The deployment it first came from.</param>
/// <param name="SourceName">That deployment's name.</param>
/// <param name="State">Stamps, generations and the addresses on both sides.</param>
/// <param name="Synced">When it last went across.</param>
internal sealed record CollabItem(
    Guid Workspace, string Peer, Guid Local, string PeerItem, bool Received, string Form, bool TwoWay, string Title, string Kind,
    string SourcePortal, string SourceName, JsonObject State, DateTimeOffset Synced);

/// <summary>One run of a workspace's synchronisation.</summary>
internal sealed record CollabSync(
    Guid Id, Guid Workspace, string Peer, string Kind, string Status, DateTimeOffset Started, DateTimeOffset? Ended, JsonObject Detail);

/// <summary>Reads of the small JSON settings.</summary>
internal static class CollabJson
{
    public static bool Flag(JsonObject from, string name) =>
        from[name] is JsonValue value && (value.TryGetValue(out bool flag) ? flag
            : value.TryGetValue(out string? text) && string.Equals(text, "true", StringComparison.OrdinalIgnoreCase));

    public static long Number(JsonObject from, string name, long otherwise) =>
        from[name] is JsonValue value
            ? value.TryGetValue(out long number) ? number
                : value.TryGetValue(out int small) ? small
                : value.TryGetValue(out double real) ? (long)real
                : value.TryGetValue(out string? text) && long.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out long read) ? read
                : otherwise
            : otherwise;

    public static string? Text(JsonNode? from, string name) =>
        (from as JsonObject)?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    public static JsonArray Array(JsonNode? from, string name) => (from as JsonObject)?[name] as JsonArray ?? [];

    public static JsonObject Object(JsonNode? from, string name) => (from as JsonObject)?[name] as JsonObject ?? new JsonObject();

    public static IEnumerable<JsonObject> Objects(JsonNode? from, string name)
    {
        foreach (JsonNode? one in Array(from, name))
        {
            if (one is JsonObject found)
            {
                yield return found;
            }
        }
    }

    public static JsonObject Copy(JsonNode? from) => from?.DeepClone() as JsonObject ?? new JsonObject();
}
