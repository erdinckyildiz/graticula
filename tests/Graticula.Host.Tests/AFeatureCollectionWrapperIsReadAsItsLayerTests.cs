using System;
using System.Text.Json.Nodes;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-348 condition 1, 2026-12-26: a real model driving the assistant sent an analysis input as a web map holds a feature
/// collection — <c>{"featureCollection": {"layers": [{featureSet}]}}</c> — twice before the bare shape, and each refused
/// try put another approval card in front of the person. The wrapper is now read as the one layer inside it.
/// </summary>
public sealed class AFeatureCollectionWrapperIsReadAsItsLayerTests
{
    private const string Layer = "{\"featureSet\":{\"geometryType\":\"esriGeometryPoint\",\"features\":[{\"geometry\":{\"x\":1,\"y\":2}}]}}";

    [Fact]
    public void A_wrapper_with_one_layer_is_that_layer_and_keeps_the_outer_filter()
    {
        JsonNode? read = AnalysisCollections.Unwrapped(JsonNode.Parse("{\"featureCollection\":{\"layers\":[" + Layer + "]},\"filter\":\"a = 1\"}"), out string? why);

        Assert.Null(why);
        Assert.True(AnalysisCollections.IsCollection(read));
        Assert.Equal("esriGeometryPoint", read!["featureSet"]!["geometryType"]!.GetValue<string>());
        Assert.Equal("a = 1", read["filter"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"featureCollection\":{\"layers\":[]}}", "none.")]
    [InlineData("{\"featureCollection\":{\"layers\":[" + Layer + "," + Layer + "]}}", "2.")]
    [InlineData("{\"featureCollection\":{}}", "none.")]
    public void A_wrapper_without_exactly_one_layer_is_refused_and_says_how_many(string sent, string ends)
    {
        AnalysisCollections.Unwrapped(JsonNode.Parse(sent), out string? why);

        Assert.NotNull(why);
        Assert.EndsWith(ends, why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Layer)]
    [InlineData("{\"url\":\"https://h/rest/services/hosted/a/FeatureServer/0\"}")]
    public void Anything_else_is_returned_as_it_was(string sent)
    {
        JsonNode? node = JsonNode.Parse(sent);

        Assert.Same(node, AnalysisCollections.Unwrapped(node, out string? why));
        Assert.Null(why);
    }
}
