using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Host.Collaboration;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-372: what two servers agree on, what they sign, which addresses a reference opens and when a synchronisation runs.
/// All of it is decided without a network or a database.
/// </summary>
public sealed class ACollaborationIsBetweenTwoServersTests
{
    private const string Nonce = "AAECAwQFBgcICQoLDA0ODw==";
    private static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset Noon = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A page of features is looked up by id in clauses the server reads: a longer one is refused, and the synchronisation with it.</summary>
    [Fact]
    public void Features_are_asked_for_by_id_in_clauses_short_enough_to_be_read()
    {
        string clause = CollaborationImport.AnyOf(new string('g', 63), Enumerable.Repeat(Id.ToString(), CollaborationImport.IdsAtOnce));
        Assert.InRange(clause.Length, CollaborationImport.IdsAtOnce * 36, Graticula.Features.WhereClause.MaximumLength);
    }

    [Fact]
    public void Both_sides_derive_one_key_from_the_public_halves_and_nobody_else_does()
    {
        (string hostPrivate, string hostPublic) = CollaborationKeys.New();
        (string guestPrivate, string guestPublic) = CollaborationKeys.New();
        (string otherPrivate, _) = CollaborationKeys.New();
        string host = CollaborationKeys.Agree(hostPrivate, guestPublic, Nonce, Id, "GUEST");

        Assert.Equal(host, CollaborationKeys.Agree(guestPrivate, hostPublic, Nonce, Id, "GUEST"));
        Assert.NotEqual(host, CollaborationKeys.Agree(otherPrivate, hostPublic, Nonce, Id, "GUEST"));
        Assert.NotEqual(host, CollaborationKeys.Agree(guestPrivate, hostPublic, Nonce, Id, "ANOTHER"));
        Assert.NotEqual(host, CollaborationKeys.Agree(guestPrivate, hostPublic, Nonce, Guid.Empty, "GUEST"));
        Assert.Throws<CollaborationException>(() => CollaborationKeys.Agree(hostPrivate, "not a key", Nonce, Id, "GUEST"));
    }

    [Fact]
    public void A_response_is_proved_whatever_order_the_database_gives_its_names_back_in()
    {
        JsonObject made = new() { ["id"] = "7", ["guest"] = new JsonObject { ["b"] = 1, ["a"] = 2 }, ["proof"] = "x" };
        JsonObject read = new() { ["guest"] = new JsonObject { ["a"] = 2, ["b"] = 1 }, ["id"] = "7" };

        Assert.Equal(CollaborationInvitations.Said(made), CollaborationInvitations.Said(read));
        read["id"] = "8";
        Assert.NotEqual(CollaborationInvitations.Said(made), CollaborationInvitations.Said(read));
    }

    [Fact]
    public void A_signed_request_is_honoured_once_and_only_as_it_was_signed()
    {
        FakeTimeProvider clock = new(Noon);
        CollaborationSignatures sender = new(clock), receiver = new(clock);
        string key = Convert.ToBase64String(new byte[32]);
        string header = sender.Sign(key, "GUEST", "POST", "/a", "hash");

        Assert.Equal("GUEST", CollaborationSignatures.PortalOf(header));
        Assert.NotNull(receiver.Refusal(key, header, "POST", "/b"));
        Assert.NotNull(receiver.Refusal(key, header, "GET", "/a"));
        Assert.NotNull(receiver.Refusal(key, header.Replace("body=hash", "body=other", StringComparison.Ordinal), "POST", "/a"));
        Assert.NotNull(receiver.Refusal(Convert.ToBase64String(new byte[] { 1 }), header, "POST", "/a"));
        Assert.Null(receiver.Refusal(key, header, "POST", "/a"));
        Assert.Contains("already received", receiver.Refusal(key, header, "POST", "/a"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_request_from_another_time_is_refused()
    {
        FakeTimeProvider clock = new(Noon);
        CollaborationSignatures signatures = new(clock);
        string key = Convert.ToBase64String(new byte[32]);
        string header = signatures.Sign(key, "GUEST", "GET", "/a", string.Empty);
        clock.Advance(CollaborationSignatures.Drift + TimeSpan.FromSeconds(1));

        Assert.Contains("clocks", signatures.Refusal(key, header, "GET", "/a"), StringComparison.Ordinal);
        Assert.NotNull(signatures.Refusal(key, null, "GET", "/a"));
        Assert.NotNull(signatures.Refusal(key, "v2;" + header[3..], "GET", "/a"));
    }

    [Theory]
    [InlineData("/FeatureServer", true)]
    [InlineData("/FeatureServer/0", true)]
    [InlineData("/FeatureServer/0/query", true)]
    [InlineData("/FeatureServer/0/12/attachments/3", true)]
    [InlineData("/VectorTileServer/tile/3/4/5.pbf", true)]
    [InlineData("/VectorTileServer/resources/styles/root.json", true)]
    [InlineData("/FeatureServer/0/applyEdits", false)]
    [InlineData("/FeatureServer/applyEdits", false)]
    [InlineData("/FeatureServer/0/query/APPLYEDITS", false)]
    [InlineData("/FeatureServer/createReplica", false)]
    [InlineData("/FeatureServer/0/12/addAttachment", false)]
    [InlineData("/FeatureServer/somethingNew", false)]
    [InlineData("/VersionManagementServer", false)]
    [InlineData("/ParcelFabricServer/build", false)]
    [InlineData("/GPServer/Tool/submitJob", false)]
    [InlineData("/admin/services", false)]
    [InlineData("/", false)]
    public void A_reference_address_only_reads(string rest, bool reads) => Assert.Equal(reads, CollaborationReferences.Reads(rest));

    [Fact]
    public void A_schedule_keeps_the_times_its_start_makes()
    {
        Assert.Equal(Noon, Link(new() { ["interval"] = 6 }, null).Next());
        Assert.Equal(Noon.AddHours(6), Link(new() { ["interval"] = 6 }, Noon.AddMinutes(1)).Next());

        // One that ran late, or was missed while the server was down, does not move the ones after it.
        Assert.Equal(Noon.AddHours(24), Link(new() { ["interval"] = 6 }, Noon.AddHours(19)).Next());
        Assert.Null(Link(new() { ["interval"] = 6, ["paused"] = true }, null).Next());
        Assert.Null(Link(new() { ["interval"] = 0 }, null).Next());

        // repeatCount counts the runs after the first.
        Assert.NotNull(Link(new() { ["interval"] = 6, ["repeatCount"] = 2, ["runs"] = 2 }, Noon).Next());
        Assert.Null(Link(new() { ["interval"] = 6, ["repeatCount"] = 2, ["runs"] = 3 }, Noon).Next());

        static CollabLink Link(JsonObject schedule, DateTimeOffset? ran)
        {
            schedule["startTime"] = Noon.ToUnixTimeMilliseconds();
            return new(Guid.Empty, "P", "send", Guid.Empty, true, new JsonObject { ["schedule"] = schedule }, "ada", null, ran);
        }
    }

    [Theory]
    [InlineData("send", true, false)]
    [InlineData("receive", false, true)]
    [InlineData("sendAndReceive", true, true)]
    public void Access_says_which_way_items_go(string access, bool sends, bool receives)
    {
        CollabLink link = new(Guid.Empty, "P", CollaborationInvitations.Access(access), null, false, [], null, null, null);
        Assert.Equal((sends, receives), (link.Sends, link.Receives));
        Assert.Throws<CollaborationException>(() => CollaborationInvitations.Access("everything"));
        Assert.Throws<CollaborationException>(() => CollaborationInvitations.Access(null));
    }

    [Fact]
    public void A_document_follows_its_layers_to_their_copies_and_leaves_a_longer_name_alone()
    {
        const string There = "https://a.example.com/rest/services/hosted/roads";
        const string Here = "https://b.example.com/rest/services/hosted/roads_2";
        List<CollabPair> pairs = [new(There, Here), new(There + "_old", Here + "_old"), new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")];

        Assert.Equal(
            $"{{\"url\":\"{Here}/FeatureServer/0\",\"old\":\"{Here}_old/FeatureServer/0\",\"itemId\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"other\":\"{There}_new/FeatureServer\"}}",
            CollaborationImport.Rewrite(
                $"{{\"url\":\"{There}/FeatureServer/0\",\"old\":\"{There}_old/FeatureServer/0\",\"itemId\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"other\":\"{There}_new/FeatureServer\"}}",
                pairs));
        Assert.Contains(Here.Replace("/", "\\/", StringComparison.Ordinal) + "\\/FeatureServer", CollaborationImport.Rewrite(
            There.Replace("/", "\\/", StringComparison.Ordinal) + "\\/FeatureServer", pairs), StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_is_the_same_row_however_a_server_writes_it()
    {
        JsonObject a = Parse("""{"attributes":{"OBJECTID":1,"GlobalID":"{ABCDEF01-2345-6789-ABCD-EF0123456789}","Name":"x","Size":2,"Note":null},"geometry":{"x":1,"y":2,"spatialReference":{"wkid":3857}}}""");
        JsonObject b = Parse("""{"attributes":{"name":"x","size":2.0,"objectid":9,"globalid":"abcdef01-2345-6789-abcd-ef0123456789"},"geometry":{"y":2.0,"x":1.0}}""");
        JsonObject c = Parse("""{"attributes":{"name":"x","size":2.0},"geometry":{"y":2.0,"x":1.5}}""");

        Assert.Equal(CollaborationRows.Hash(a), CollaborationRows.Hash(b));
        Assert.NotEqual(CollaborationRows.Hash(b), CollaborationRows.Hash(c));
        Assert.Equal(CollaborationExport.IdOf("{ABCDEF01-2345-6789-ABCD-EF0123456789}"), CollaborationExport.IdOf("abcdef01-2345-6789-abcd-ef0123456789"));

        static JsonObject Parse(string text) => (JsonObject)JsonNode.Parse(text)!;
    }

    [Fact]
    public void A_guest_changes_only_what_it_may_say_about_itself()
    {
        JsonObject config = CollaborationWork.Config(
            new() { ["contactFirstname"] = "Ada", ["self"] = "KEPT" },
            new() { ["contactFirstname"] = "Bo", ["self"] = "TAKEN", ["retention"] = new JsonObject { ["sent"] = "remove", ["received"] = "anything" } });

        Assert.Equal("Bo", (string?)config["contactFirstname"]);
        Assert.Equal("KEPT", (string?)config["self"]);
        Assert.Equal("remove", (string?)config["retention"]!["sent"]);
        Assert.Equal("keep", (string?)config["retention"]!["received"]);

        // Who serves the references stays on the side that chose the member; the other side is told only that somebody does.
        JsonObject told = CollaborationWork.LinkConfig(new() { ["serviceProxyUser"] = "ada", ["copyFeatureServiceData"] = true });
        Assert.Null(told["serviceProxyUser"]);
        Assert.True((bool)told["isServiceProxyEnabled"]!);
    }
}
