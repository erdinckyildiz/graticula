using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog.Knowledge;
using Npgsql;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>ADR-388: what is put into a graph, and what a question about it is answered.</summary>
[Trait("Category", "Integration")]
public sealed class KnowledgeStoreTests : PostgresFixture
{
    private static readonly System.Text.Json.JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Model = """
        { "entityTypes": [
            { "name": "Person", "title": "name", "key": "name", "properties": [ { "name": "name", "required": true }, { "name": "age", "type": "integer" }, { "name": "home", "type": "place" }, { "name": "born", "type": "date" } ] },
            { "name": "Company", "title": "name", "key": "name", "properties": [ { "name": "name" } ] } ],
          "relationshipTypes": [
            { "name": "Knows", "from": ["Person"], "to": ["Person"], "properties": [ { "name": "since", "type": "integer" } ] },
            { "name": "WorksFor", "from": ["Person"], "to": ["Company"] } ] }
        """;

    private static readonly KnowledgeModel Types = KnowledgeModel.Read(Model).Model!;

    private PostgresKnowledgeStore _store = null!;
    private string _item = string.Empty;

    private static JsonObject O(string json) => JsonNode.Parse(json)!.AsObject();

    private static KnowledgeEdits Edits(
        IReadOnlyList<KnowledgeNewEntity>? add = null, IReadOnlyList<KnowledgeNewRelation>? tie = null, IReadOnlyList<KnowledgeChange>? change = null, IReadOnlyList<Guid>? remove = null, bool match = false) =>
        new(add ?? [], tie ?? [], change ?? [], [], remove ?? [], [], match);

    private static KnowledgeNewRelation Tie(string type, string from, string to, string values = "{}") => new(type, new KnowledgeEnd(from), new KnowledgeEnd(to), O(values));

    /// <summary>Ada, Can, Efe and Naz know one another in a row; Ada and Can work for Harita; Pia is alone.</summary>
    private async Task ReadyAsync()
    {
        await MigrateAsync();
        _item = await ItemAsync();
        _store = new PostgresKnowledgeStore(DataSource);
        await _store.EditAsync(_item, Types, Edits(
            [
                new("a", "Person", O("""{"name":"Ada","age":36,"home":{"type":"Point","coordinates":[29,41]},"born":"1990-05-01"}""")), new("c", "Person", O("""{"name":"Can","age":41}""")),
                new("e", "Person", O("""{"name":"Efe","age":7}""")), new("n", "Person", O("""{"name":"Naz"}""")), new(null, "Person", O("""{"name":"Pia O'Neil-Öz","age":30}""")), new("h", "Company", O("""{"name":"Harita"}""")),
            ],
            [Tie("Knows", "a", "c", """{"since":2001}"""), Tie("Knows", "c", "e", """{"since":2010}"""), Tie("Knows", "e", "n"), Tie("WorksFor", "a", "h"), Tie("WorksFor", "c", "h")]), "ci", CancellationToken.None);
    }

    private async Task<string> ItemAsync()
    {
        Guid id = Guid.NewGuid();
        await using NpgsqlCommand command = DataSource.CreateCommand(
            "with i as (insert into item (id, title, kind) values (@id, @name, 'document')) insert into document (item_id, file_name, kind, size, content) select @id, 'g.json', 'knowledge', 0, ''::bytea");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", "graph-" + id.ToString("N")[..8]);
        await command.ExecuteNonQueryAsync();
        return id.ToString("N");
    }

    private async Task<string> Ask(string text, string given = "{}", int most = 100)
    {
        KnowledgeAnswer answer = await _store.AskAsync(_item, CypherQuery.Parse(text), O(given).ToDictionary(p => p.Key, p => p.Value), most, CancellationToken.None);
        return string.Join("|", answer.Rows.Select(r => string.Join(",", r.Select(v => v is null ? "null" : v is JsonObject o ? (string?)o["properties"]?["name"] ?? o.ToJsonString() : v.ToJsonString(Plain).Trim('"'))))) + (answer.More ? "|…" : string.Empty);
    }

    [Fact]
    public async Task A_question_is_answered()
    {
        await ReadyAsync();

        (string Asked, string Answered)[] all =
        [
            ("MATCH (p:Person) RETURN p.name ORDER BY p.name LIMIT 2", "Ada|Can"),
            ("MATCH (p:Person) RETURN p.name ORDER BY p.name DESC SKIP 3", "Can|Ada"),
            ("MATCH (p:Person {name: 'Ada'}) RETURN p", "Ada"),
            ("MATCH (p:Person) WHERE p.age > 30 AND p.age <= 41 RETURN p.name AS n ORDER BY n", "Ada|Can"),
            ("MATCH (p:Person) WHERE p.age IS NULL RETURN p.name", "Naz"),
            ("MATCH (p:Person) WHERE NOT p.age > 30 RETURN p.name ORDER BY p.age", "Efe|Pia O'Neil-Öz"),
            ("MATCH (p) WHERE p.name CONTAINS \"O'Neil\" RETURN p.age", "30"),
            ("MATCH (p) WHERE p.name STARTS WITH 'A' OR p.name ENDS WITH 'ita' RETURN p.name ORDER BY p.name", "Ada|Harita"),
            ("MATCH (p) WHERE p.name =~ '[AC].*' RETURN count(p)", "2"),
            ("MATCH (p) WHERE p.name IN ['Ada', $other] RETURN count(*) AS c", "2"),
            ("MATCH (a)-[r:Knows]->(b) WHERE r.since >= 2005 RETURN a.name, b.name, r.since", "Can,Efe,2010"),
            ("MATCH (a:Person {name:'Can'})-[:Knows]-(b) RETURN b.name ORDER BY b.name", "Ada|Efe"),
            ("MATCH (a:Person {name:'Can'})<-[:Knows]-(b) RETURN b.name", "Ada"),
            ("MATCH (a:Person {name:'Ada'})-[:Knows*1..3]->(b) RETURN b.name ORDER BY b.name", "Can|Efe|Naz"),
            ("MATCH (a:Person {name:'Ada'})-[:Knows*2]->(b) RETURN b.name", "Efe"),
            ("MATCH p = (a:Person {name:'Ada'})-[:Knows*1..5]->(b {name:'Naz'}) RETURN length(p), size(nodes(p))", "3,4"),
            ("MATCH (a)-[:WorksFor]->(c:Company)<-[:WorksFor]-(b) RETURN a.name, b.name ORDER BY a.name", "Ada,Can|Can,Ada"),
            ("MATCH (c:Company)<-[:WorksFor]-(p) WITH c, p ORDER BY p.age RETURN c.name, count(p), collect(p.age), avg(p.age), min(p.name), max(p.age)", "Harita,2,[36, 41],38.5,Ada,41"),
            ("MATCH (p:Person) OPTIONAL MATCH (p)-[:WorksFor]->(c) RETURN p.name, c.name ORDER BY p.name LIMIT 3", "Ada,Harita|Can,Harita|Efe,null"),
            ("MATCH (p:Person) WHERE NOT (p)-[:Knows]-() RETURN p.name", "Pia O'Neil-Öz"),
            ("MATCH (p:Person) WHERE p.age > 0 WITH p ORDER BY p.age DESC LIMIT 1 MATCH (p)-[:Knows]->(q) RETURN p.name, q.name", "Can,Efe"),
            ("MATCH (p:Person)-[:Knows]-(q) WITH p, count(q) AS n WHERE n > 1 RETURN p.name, n ORDER BY p.name", "Can,2|Efe,2"),
            ("UNWIND [3, 1, 2] AS x RETURN x * 2 + 1 AS y ORDER BY y", "3|5|7"),
            ("RETURN CASE WHEN 1 < 2 THEN 'yes' ELSE 'no' END AS a, 7 / 2, 7.0 / 2, toUpper('ab') + 'c', coalesce(null, 5)", "yes,3,3.5,ABc,5"),
            ("MATCH (p:Person) WHERE p.born < '2000-01-01' RETURN p.name", "Ada"),
            ("MATCH (p) WHERE inBox(p.home, 28, 40, 30, 42) RETURN p.name", "Ada"),
            ("MATCH (p) WHERE inBox(p.home, 30, 40, 31, 42) RETURN p.name", ""),
            ("MATCH (a)-[r]->(b) RETURN type(r) AS t, count(*) AS n ORDER BY n DESC", "Knows,3|WorksFor,2"),
            ("MATCH (a:Person)-->(b:Company|Person) RETURN count(DISTINCT a)", "3"),
            ("MATCH (a {name: 'Ada'}), (b {name: 'Naz'}) RETURN a.name, b.name", "Ada,Naz"),
            ("MATCH (p:Person) RETURN DISTINCT p.age > 20 AS older ORDER BY older", "false|true|null"),
            ("RETURN 1 / 0", "null"),
            ("RETURN 1" + string.Concat(Enumerable.Repeat("+1", 100)), "101"),
            ("RETURN [1, 2, 3][0], [1, 2, 3][-1], [1, 2, 3][1..], {a: {b: 4}}.a.b, 'x' < 3, 4.0 / 2 / 4", "1,3,[2, 3],4,null,0.5"),
        ];

        List<string> wrong = [];

        foreach ((string asked, string answered) in all)
        {
            string got;

            try
            {
                got = await Ask(asked, """{"other":"Can"}""");
            }
#pragma warning disable CA1031 // Every question is tried and every fault named at once.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                got = failed.GetType().Name + ": " + failed.Message;
            }

            if (got.Replace(", ", ",", StringComparison.Ordinal) != answered.Replace(", ", ",", StringComparison.Ordinal))
            {
                wrong.Add($"{asked}\n    {answered}\n    {got}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal("Ada|…", await Ask("MATCH (p:Person) RETURN p.name ORDER BY p.name", most: 1));
        Assert.Equal("", await Ask("MATCH (p {name: $x}) RETURN p", """{"x":"' or true --"}"""));

        foreach (string bad in new[] { "MATCH (a) RETURN b", "MATCH (a) RETURN a.name, nosuch(a)", "MATCH (a) RETURN $gone", "MATCH (a) WHERE a.name =~ '(' RETURN a", "MATCH (a)-[a]->(b) RETURN a", "RETURN count(count(1))", "RETURN 1" + string.Concat(Enumerable.Repeat("+1", 900)), "MATCH (a) WHERE true" + string.Concat(Enumerable.Repeat(" AND true", 900)) + " RETURN a", "RETURN " + string.Concat(Enumerable.Repeat("sqrt(", 60)) + "1" + new string(')', 60) })
        {
            Exception? refused = await Record.ExceptionAsync(() => Ask(bad));
            Assert.True(refused is CypherException, $"{bad[..Math.Min(bad.Length, 60)]} was not refused: {refused?.GetType().Name ?? "it was answered"}");
        }
    }

    [Fact]
    public async Task Another_graph_is_not_reached()
    {
        await ReadyAsync();
        string mine = _item;
        _item = await ItemAsync();
        await _store.EditAsync(_item, Types, Edits([new("x", "Person", O("""{"name":"Zeynep"}"""))]), "ci", CancellationToken.None);
        Assert.Equal("Zeynep", await Ask("MATCH (n) RETURN n.name"));
        Assert.Equal("0", await Ask("MATCH (n)-[r]-() RETURN count(*)"));
        KnowledgeEntity other = (await _store.ListAsync(mine, "Person", null, "name", false, 0, 1, null, CancellationToken.None)).Entities[0];
        await Assert.ThrowsAsync<CypherException>(() => _store.EditAsync(_item, Types, Edits(tie: [Tie("Knows", other.Id.ToString(), other.Id.ToString())]), "ci", CancellationToken.None));
        await Assert.ThrowsAsync<KnowledgeConflictException>(() => _store.EditAsync(_item, Types, Edits(change: [new(other.Id, O("{}"), null)]), "ci", CancellationToken.None));
        Assert.Equal(0, (await _store.EditAsync(_item, Types, Edits(remove: [other.Id]), "ci", CancellationToken.None)).Removed);
        Assert.Empty((await _store.FindAsync(_item, [other.Id], CancellationToken.None)).Entities);
    }

    [Fact]
    public async Task What_is_written_is_all_of_it_or_nothing_and_a_key_is_ones_own()
    {
        await ReadyAsync();
        await Assert.ThrowsAsync<CypherException>(() => _store.EditAsync(_item, Types, Edits([new(null, "Person", O("""{"name":"Yeni"}""")), new(null, "Person", O("""{"name":"Ada"}"""))]), "ci", CancellationToken.None));
        Assert.Equal("0", await Ask("MATCH (n {name:'Yeni'}) RETURN count(n)"));
        await Assert.ThrowsAsync<CypherException>(() => _store.EditAsync(_item, Types, Edits([new("h2", "Company", O("""{"name":"B"}""")), new("p2", "Person", O("""{"name":"P"}"""))], [Tie("WorksFor", "h2", "p2")]), "ci", CancellationToken.None));

        // The same again, matched by the key: changed and not made twice.
        KnowledgeEdits again = Edits([new("a", "Person", O("""{"name":"Ada","age":37}""")), new("h", "Company", O("""{"name":"Harita"}""")), new("z", "Company", O("""{"name":"Zirve"}"""))],
            [Tie("WorksFor", "a", "h"), new("WorksFor", new KnowledgeEnd(null, "Person", "Can"), new KnowledgeEnd("z"), [])], match: true);
        KnowledgeEdited done = await _store.EditAsync(_item, Types, again, "ci", CancellationToken.None);
        Assert.Equal((2, 3), (done.Added, done.Changed));
        Assert.Equal("37,1990-05-01", await Ask("MATCH (n {name:'Ada'}) RETURN n.age, n.born"));
        Assert.Equal("Harita|Zirve", await Ask("MATCH ({name:'Can'})-[:WorksFor]->(c) RETURN c.name ORDER BY c.name"));

        KnowledgeEntity ada = (await _store.FindAsync(_item, [done.Entities[0]], CancellationToken.None)).Entities[0];
        await _store.EditAsync(_item, Types, Edits(change: [new(ada.Id, O("""{"age":null}"""), ada.Version)]), "ci", CancellationToken.None);
        await Assert.ThrowsAsync<KnowledgeConflictException>(() => _store.EditAsync(_item, Types, Edits(change: [new(ada.Id, O("""{"age":1}"""), ada.Version)]), "ci", CancellationToken.None));

        Assert.Equal(3, (await _store.EditAsync(_item, Types, Edits(remove: [ada.Id]), "ci", CancellationToken.None)).Removed);
        Assert.Equal(4, (await _store.CountsAsync(_item, CancellationToken.None)).Entities["Person"]);
        Assert.Equal(2, await _store.ClearAsync(_item, "WorksFor", true, CancellationToken.None));
    }

    [Fact]
    public async Task What_is_in_a_graph_fits_its_new_types_or_they_are_refused()
    {
        await ReadyAsync();

        static string Changed(string from, string to)
        {
            from = from.Replace('\'', '"');
            Assert.Contains(from, Model, StringComparison.Ordinal);
            return Model.Replace(from, to.Replace('\'', '"'), StringComparison.Ordinal);
        }

        Task Fit(string model) => _store.FitAsync(_item, Types, KnowledgeModel.Read(model).Model!, CancellationToken.None);
        await Assert.ThrowsAsync<CypherException>(() => Fit(Changed("{ 'name': 'Knows', 'from': ['Person'], 'to': ['Person'], 'properties': [ { 'name': 'since', 'type': 'integer' } ] },", "")));
        await Assert.ThrowsAsync<CypherException>(() => Fit(Changed("'name': 'age', 'type': 'integer'", "'name': 'age', 'type': 'date'")));
        await Assert.ThrowsAsync<CypherException>(() => Fit(Changed("'name': 'WorksFor', 'from': ['Person']", "'name': 'WorksFor', 'from': ['Company']")));
        Assert.Equal("4", await Ask("MATCH (n:Person) RETURN count(n.age)"));

        await Fit(Changed("{ 'name': 'age', 'type': 'integer' }, ", ""));
        Assert.Equal("0", await Ask("MATCH (n:Person) RETURN count(n.age)"));

        KnowledgeModel loose = KnowledgeModel.Read(Changed("'key': 'name', 'properties': [ { 'name': 'name' } ]", "'properties': [ { 'name': 'name' } ]")).Model!;
        await _store.FitAsync(_item, Types, loose, CancellationToken.None);
        await _store.EditAsync(_item, loose, Edits([new(null, "Company", O("""{"name":"x"}""")), new(null, "Company", O("""{"name":"x"}"""))]), "ci", CancellationToken.None);
        await Assert.ThrowsAsync<CypherException>(() => _store.FitAsync(_item, loose, Types, CancellationToken.None));
    }

    [Fact]
    public async Task What_is_near_and_the_way_between_two_are_found()
    {
        await ReadyAsync();
        Guid Id(IEnumerable<KnowledgeEntity> of, string name) => of.First(e => (string?)e.Properties["name"] == name).Id;
        IReadOnlyList<KnowledgeEntity> all = (await _store.ListAsync(_item, null, null, null, false, 0, 100, null, CancellationToken.None)).Entities;

        KnowledgePart? way = await _store.WayAsync(_item, Id(all, "Naz"), Id(all, "Harita"), 6, CancellationToken.None);
        Assert.Equal(["Naz", "Efe", "Can", "Harita"], way!.Entities.Select(e => (string?)e.Properties["name"]));
        Assert.Equal(["Knows", "Knows", "WorksFor"], way.Relations.Select(r => r.Type));
        Assert.Null(await _store.WayAsync(_item, Id(all, "Naz"), Id(all, "Harita"), 2, CancellationToken.None));
        Assert.Null(await _store.WayAsync(_item, Id(all, "Naz"), Id(all, "Pia O'Neil-Öz"), 10, CancellationToken.None));

        KnowledgePart near = await _store.AroundAsync(_item, [Id(all, "Can")], null, 100, CancellationToken.None);
        Assert.Equal((4, 3), (near.Entities.Count, near.Relations.Count));
        Assert.True((await _store.AroundAsync(_item, [Id(all, "Can")], "Knows", 1, CancellationToken.None)).More);

        // What is on a chart already is not followed again, so that the next hundred are others.
        Assert.Empty((await _store.AroundAsync(_item, [Id(all, "Can")], null, 100, CancellationToken.None, [.. near.Entities.Select(e => e.Id)])).Relations);
        KnowledgePart rest = await _store.AroundAsync(_item, [Id(all, "Can")], null, 100, CancellationToken.None, [Id(all, "Can"), Id(all, "Harita")]);
        Assert.All(rest.Relations, r => Assert.Equal("Knows", r.Type));
        Assert.Equal(2, rest.Relations.Count);
        IReadOnlyList<KnowledgeTies> ties = await _store.TiesAsync(_item, Id(all, "Can"), CancellationToken.None);
        Assert.Equal((3, 1), (ties.Sum(t => t.Count), ties.Where(t => t is { Type: "WorksFor", Out: true }).Sum(t => t.Count)));

        List<string?> every = [];

        await foreach (KnowledgeEntity e in _store.AllAsync(_item, "Person", null, "age", true, null, CancellationToken.None))
        {
            every.Add((string?)e.Properties["name"]);
        }

        Assert.Equal(all.Count(e => e.Type == "Person"), every.Count);
        Assert.Equal(["Can", "Ada"], every.Take(2));

        Assert.Equal("Pia O'Neil-Öz", (string?)Assert.Single((await _store.ListAsync(_item, null, "neil ö", null, false, 0, 10, null, CancellationToken.None)).Entities).Properties["name"]);
        Assert.Equal("Ada", (string?)(await _store.ListAsync(_item, null, "ad", null, false, 0, 10, new Dictionary<string, string> { ["Person"] = "name" }, CancellationToken.None)).Entities[0].Properties["name"]);
        Assert.Empty((await _store.ListAsync(_item, null, "' | !", null, false, 0, 10, null, CancellationToken.None)).Entities);
        Assert.Equal(["Can", "Ada"], (await _store.ListAsync(_item, "Person", null, "age", true, 0, 2, null, CancellationToken.None)).Entities.Select(e => (string?)e.Properties["name"]));
    }
}
