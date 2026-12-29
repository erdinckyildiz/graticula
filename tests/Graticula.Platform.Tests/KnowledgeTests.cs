using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Platform.Catalog.Knowledge;
using Xunit;

namespace Graticula.Platform.Tests;

/// <summary>ADR-388: what a graph's types are, what a value of each is, and which questions are read.</summary>
public sealed class KnowledgeTests
{
    [Theory]
    [InlineData("MATCH (a:Person {name: 'Ada'})-[r:Knows*1..3]->(b) WHERE b.age > 3 AND NOT a = b RETURN DISTINCT a.name AS n, count(*) ORDER BY n DESC SKIP 1 LIMIT 5")]
    [InlineData("match p = (a)<-[:X|Y]-(b)--(c) return p, length(p)")]
    [InlineData("MATCH (a) OPTIONAL MATCH (a)-[r]->(b) WITH a, collect(b.name) AS names WHERE size(names) > 1 UNWIND names AS n RETURN a.`full name`, n;")]
    [InlineData("RETURN CASE WHEN $x IS NULL THEN 'none' ELSE $x END AS x // a word at the end")]
    [InlineData("MATCH (a) WHERE a.name IN ['x', \"it\\'s\"] OR (a)-[:Knows]->(:Person) OR a.name =~ 'A.*' RETURN *")]
    public void Reads_a_question(string text) => Assert.True(CypherQuery.Parse(text).Clauses[^1] is CypherProjection { Final: true });

    [Theory]
    [InlineData("")]
    [InlineData("MATCH (a) ")]
    [InlineData("MATCH (a RETURN a")]
    [InlineData("CREATE (a:Person) RETURN a")]
    [InlineData("MATCH (a) SET a.x = 1 RETURN a")]
    [InlineData("MATCH (a) DETACH DELETE a")]
    [InlineData("MATCH (a) RETURN a UNION MATCH (b) RETURN b")]
    [InlineData("CALL db.labels()")]
    [InlineData("MATCH (a)-[*]->(b) RETURN b LIMIT")]
    [InlineData("MATCH (a)-[*1..11]->(b) RETURN b")]
    [InlineData("MATCH (a) RETURN a; drop table principal")]
    [InlineData("MATCH (a) WHERE a.name = 'x RETURN a")]
    public void Says_why_a_question_is_not_read(string text) => Assert.True(Assert.Throws<CypherException>(() => CypherQuery.Parse(text)).Message.Length > 10);

    [Fact]
    public void A_question_that_is_too_long_or_too_deep_is_refused_and_not_a_fall_of_the_server()
    {
        Assert.Throws<CypherException>(() => CypherQuery.Parse("RETURN " + new string('1', CypherQuery.Longest)));
        Assert.Throws<CypherException>(() => CypherQuery.Parse("RETURN " + new string('(', 9000) + "1" + new string(')', 9000)));
        Assert.Throws<CypherException>(() => CypherQuery.Parse("RETURN 1" + string.Concat(Enumerable.Repeat("+1", 9000))));
        Assert.NotNull(CypherQuery.Parse("RETURN " + string.Concat(Enumerable.Repeat("NOT ", 1500)) + "true"));
        Assert.Throws<CypherException>(() => CypherQuery.Parse("RETURN " + new string('[', 9000) + new string(']', 9000)));
    }

    [Theory]
    [InlineData("integer", "\"12\"", "12")]
    [InlineData("integer", "1.5", null)]
    [InlineData("number", "1.5", "1.5")]
    [InlineData("yesno", "\"Yes\"", "true")]
    [InlineData("date", "\"2026-12-29T10:00:00Z\"", "\"2026-12-29\"")]
    [InlineData("date", "\"29.12.2026\"", null)]
    [InlineData("datetime", "\"2026-12-29T12:00:00+03:00\"", "\"2026-12-29T09:00:00Z\"")]
    [InlineData("choice", "\"red\"", "\"red\"")]
    [InlineData("choice", "\"blue\"", null)]
    [InlineData("link", "\"javascript:alert(1)\"", null)]
    [InlineData("link", "\"https://example.com/a\"", "\"https://example.com/a\"")]
    [InlineData("text", "{\"a\":1}", null)]
    [InlineData("place", "{\"type\":\"Point\",\"coordinates\":[29,41]}", "{\"type\":\"Point\",\"coordinates\":[29,41],\"bbox\":[29,41,29,41]}")]
    [InlineData("place", "{\"type\":\"Point\",\"coordinates\":[200,41]}", null)]
    [InlineData("place", "{\"type\":\"Polygon\",\"coordinates\":[]}", null)]
    public void Keeps_a_value_by_its_type(string type, string sent, string? kept)
    {
        KnowledgeProperty property = new("p", "P", type, false, ["red"]);
        JsonObject given = new() { ["p"] = JsonNode.Parse(sent) };

        if (kept is null)
        {
            Assert.Throws<CypherException>(() => KnowledgeModel.Values([property], given));
        }
        else
        {
            Assert.Equal(kept, KnowledgeModel.Values([property], given)["p"]!.ToJsonString());
        }
    }

    [Fact]
    public void What_has_to_be_there_is_asked_for_and_what_is_not_named_stays()
    {
        KnowledgeProperty[] all = [new("a", "A", "text", true, []), new("b", "B", "text", false, [])];
        Assert.Throws<CypherException>(() => KnowledgeModel.Values(all, new JsonObject { ["b"] = "x" }));
        Assert.Throws<CypherException>(() => KnowledgeModel.Values(all, new JsonObject { ["a"] = "x", ["c"] = "y" }));
        JsonObject was = new() { ["a"] = "x", ["b"] = "y" };
        Assert.Equal("""{"a":"x"}""", KnowledgeModel.Values(all, new JsonObject { ["b"] = null }, was).ToJsonString());
        Assert.Equal("y", (string?)was["b"]);
        Assert.Throws<CypherException>(() => KnowledgeModel.Values(all, new JsonObject { ["a"] = " " }, was));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("""{"entityTypes":[{"label":"x"}]}""")]
    [InlineData("""{"entityTypes":[{"name":"A"},{"name":"a"}]}""")]
    [InlineData("""{"entityTypes":[{"name":"A","title":"x"}]}""")]
    [InlineData("""{"entityTypes":[{"name":"A","properties":[{"name":"p","type":"blob"}]}]}""")]
    [InlineData("""{"entityTypes":[{"name":"A","key":"p","properties":[{"name":"p","type":"place"}]}]}""")]
    [InlineData("""{"entityTypes":[{"name":"A"}],"relationshipTypes":[{"name":"R","from":["B"]}]}""")]
    public void Says_why_a_graph_is_not_one(string text) => Assert.NotNull(KnowledgeModel.Read(text).Why);

    [Fact]
    public void An_empty_graph_has_no_types() => Assert.Empty(KnowledgeModel.Read("").Model!.Entities);
}
