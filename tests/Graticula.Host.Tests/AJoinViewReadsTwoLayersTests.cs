using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Graticula.Platform.Catalog;
using Graticula.Providers.PostGis;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>ADR-368: the relation a join view is made of, and ArcGIS's definition of one.</summary>
public sealed class AJoinViewReadsTwoLayersTests
{
    private static PostGisJoin Join(string mode, bool inner = false) => new(
        "visits", "objectid", inner, mode, [("code", "station")], ["objectid", "geom", "name"],
        [("reading", "reading"), ("name", "name_1")], [("seen", true)], [("rows", "", "join_count"), ("sum", "reading", "total")]);

    private static string Select(string mode, bool inner = false) =>
        Join(mode, inner).Sql("hosted.\"stations\"", "hosted.\"visits\"", "objectid");

    [Fact]
    public void One_match_keeps_one_row_for_each_feature_and_its_own_identity()
    {
        string sql = Select(JoinDefinition.First);

        Assert.Contains("left join lateral", sql, System.StringComparison.Ordinal);
        Assert.Contains("order by j.\"seen\" desc nulls last, j.\"objectid\" limit 1", sql, System.StringComparison.Ordinal);
        Assert.Contains("t.\"objectid\"", sql, System.StringComparison.Ordinal);
        Assert.Contains("j.\"name\" as \"name_1\"", sql, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Figures_count_the_matches_as_a_number_a_client_can_compare()
    {
        string sql = Select(JoinDefinition.Summary, inner: true);

        Assert.Contains("count(*)::integer as \"join_count\"", sql, System.StringComparison.Ordinal);
        Assert.Contains("sum(j.\"reading\")::double precision as \"total\"", sql, System.StringComparison.Ordinal);
        Assert.EndsWith("where m.\"join_count\" > 0", sql, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Every_match_makes_its_row_an_identity_of_its_own()
    {
        Assert.Contains("case when", Select(JoinDefinition.All), System.StringComparison.Ordinal);

        // The pairing the view writes: no two pairs share a number, and the largest pair a view takes is still exact.
        static long Pair(long a, long b) => a >= b ? (a * a) + a + b : (b * b) + a;
        HashSet<long> seen = [];

        for (long a = 0; a < 60; a++)
        {
            for (long b = 0; b < 60; b++)
            {
                Assert.True(seen.Add(Pair(a, b)));
            }
        }

        Assert.True(Pair(PostGisJoin.LargestPaired, PostGisJoin.LargestPaired) <= 9_007_199_254_740_991);
    }

    private static (AdminEndpoints.JoinViewRequest? Request, string Source, string? Wrong) Read(string related) =>
        ArcGisAdminEndpoints.ReadJoinLayer(JsonDocument.Parse(
            """{"adminLayerInfo":{"viewLayerDefinition":{"table":{"sourceServiceName":"stations","sourceLayerId":0,"relatedTables":["""
            + related + "]}}}}").RootElement);

    [Fact]
    public void An_ArcGIS_definition_with_a_top_filter_is_one_match()
    {
        (AdminEndpoints.JoinViewRequest? request, string source, string? wrong) = Read(
            """{"sourceServiceName":"visits","sourceLayerId":2,"type":"INNER","parentKeyFields":["code"],"keyFields":["station"],"sourceLayerFields":[{"name":"mm","source":"reading"}],"topFilter":{"orderByFields":"seen DESC","topCount":1}}""");

        Assert.Null(wrong);
        Assert.Equal("stations", source);
        Assert.Equal(("visits", 2, "inner", JoinDefinition.First), (request!.JoinService, request.JoinLayer, request.Type, request.Mode));
        Assert.Equal(new JoinPair("code", "station"), Assert.Single(request.On!));
        Assert.Equal(new JoinOrder("seen", true), Assert.Single(request.Order!));
        Assert.Equal(new AdminEndpoints.JoinFieldAsked("reading", "mm"), Assert.Single(request.Fields!));
    }

    [Fact]
    public void An_ArcGIS_definition_with_statistics_is_a_summary_and_one_with_neither_is_every_match()
    {
        Assert.Equal(JoinDefinition.Summary, Read(
            """{"sourceServiceName":"v","sourceLayerId":0,"parentKeyFields":["a"],"keyFields":["b"],"sourceLayerFields":[{"name":"s","source":"r","statisticType":"SUM"}]}""").Request!.Mode);
        Assert.Equal(JoinDefinition.All, Read(
            """{"sourceServiceName":"v","sourceLayerId":0,"parentKeyFields":["a"],"keyFields":["b"]}""").Request!.Mode);
    }

    [Theory]
    [InlineData("""{"sourceServiceName":"v","sourceLayerId":0,"parentKeyFields":["a"],"keyFields":["b"],"topFilter":{"topCount":2}}""", "topCount is 2")]
    [InlineData("""{"sourceServiceName":"v","sourceLayerId":0,"parentKeyFields":["a","c"],"keyFields":["b"]}""", "as many in one")]
    [InlineData("""{"sourceLayerId":0}""", "sourceServiceName")]
    [InlineData("""{"sourceServiceName":"v","sourceLayerId":0},{"sourceServiceName":"w","sourceLayerId":0}""", "one layer or table")]
    public void What_a_join_here_cannot_be_is_refused_by_name(string related, string said) =>
        Assert.Contains(said, Read(related).Wrong, System.StringComparison.Ordinal);

    [Fact]
    public void A_kept_definition_reads_back_as_it_was()
    {
        JoinDefinition kept = new(3, "left", JoinDefinition.Summary, [new("a", "b")], ["a"], [], [], [new("sum", "r", "total")]);
        JoinDefinition read = JoinDefinition.Read(kept.ToJson())!;

        Assert.Equal((kept.Layer, kept.Type, kept.Mode, kept.KeepsUnmatched), (read.Layer, read.Type, read.Mode, read.KeepsUnmatched));
        Assert.True(kept.On.SequenceEqual(read.On) && kept.Statistics.SequenceEqual(read.Statistics));
    }
}
