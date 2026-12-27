using System;
using System.Collections.Generic;
using Graticula.Host;
using Graticula.Providers.PostGis;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>What becomes of a feature two versions changed, and how the version service reads what it is asked — ADR-369.</summary>
public sealed class AVersionsEditsMeetTheDefaultsTests
{
    private static readonly string[] Stamps = ["edited"];

    private static BranchRow Row(string name, int code, string shape = "P", string edited = "0") =>
        new($$"""{"name":"{{name}}","code":{{code}},"edited":"{{edited}}"}""", shape);

    [Fact]
    public void ChangesToDifferentAttributesConflictByObjectAndMergeByAttribute()
    {
        BranchRow was = Row("a", 1), mine = Row("b", 1), theirs = Row("a", 2, "Q");

        Assert.Equal("updateUpdate", BranchMerge.Of(mine, was, theirs, false, Stamps).Conflict);

        BranchMerge merged = BranchMerge.Of(mine, was, theirs, true, Stamps);
        Assert.Null(merged.Conflict);
        Assert.Contains("\"name\":\"b\"", merged.Row!.Attributes, StringComparison.Ordinal);
        Assert.Contains("\"code\":2", merged.Row.Attributes, StringComparison.Ordinal);
        Assert.Equal("Q", merged.Row.Shape);
    }

    [Fact]
    public void TheSameAttributeIsAConflictSettledForTheVersion()
    {
        BranchMerge merged = BranchMerge.Of(Row("b", 1), Row("a", 1), Row("c", 1), true, Stamps);

        Assert.Equal("updateUpdate", merged.Conflict);
        Assert.Contains("\"name\":\"b\"", merged.Row!.Attributes, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSameChangeTwiceIsNoConflictAndLeavesNothingToPost()
    {
        BranchMerge merged = BranchMerge.Of(Row("b", 1, edited: "1"), Row("a", 1), Row("b", 1, edited: "2"), false, Stamps);

        Assert.Null(merged.Conflict);
        Assert.True(merged.Nothing);
    }

    [Fact]
    public void ADeletionMeetsAChangeInEitherDirection()
    {
        Assert.Equal("deleteUpdate", BranchMerge.Of(null, Row("a", 1), Row("b", 1), false, Stamps).Conflict);
        Assert.Equal("updateDelete", BranchMerge.Of(Row("b", 1), Row("a", 1), null, false, Stamps).Conflict);
        Assert.Null(BranchMerge.Of(null, Row("a", 1), Row("a", 1, edited: "9"), false, Stamps).Conflict);
        Assert.True(BranchMerge.Of(null, Row("a", 1), null, false, Stamps).Nothing);
    }

    [Theory]
    [InlineData("ci.roads", null, true)]
    [InlineData("ci.roads", "ROAD", true)]
    [InlineData("ci.roads", "ci.%", true)]
    [InlineData("ci.roads", "*roads", true)]
    [InlineData("ci.roads", "c%o*s", true)]
    [InlineData("ci.roads", "roads%", false)]
    [InlineData("aba", "ab%ba", false)]
    [InlineData("ci.roads", "x", false)]
    public void ANameFilterIsAPartOrAPattern(string name, string? filter, bool passes) =>
        Assert.Equal(passes, VersionManagementEndpoints.Matches(name, filter));

    [Fact]
    public void RowsAreReadByLayerAndALayerThatIsNotThereIsNamed()
    {
        Dictionary<int, IReadOnlyList<long>> rows =
            VersionManagementEndpoints.Rows("""[{"layerId":0,"objectIds":[1,2]},{"layerId":0,"objectIds":[2,3]}]""", id => id == 0)!;

        Assert.Equal([1L, 2L, 3L], rows[0]);
        Assert.Null(VersionManagementEndpoints.Rows(" ", _ => true));
        Assert.Contains("layer 7", Assert.Throws<VersionRefusedException>(
            () => VersionManagementEndpoints.Rows("""[{"layerId":7,"objectIds":[]}]""", _ => false)).Message, StringComparison.Ordinal);
        Assert.Throws<VersionRefusedException>(() => VersionManagementEndpoints.Rows("[1]", _ => true));
        Assert.Throws<VersionRefusedException>(() => VersionManagementEndpoints.Rows("no", _ => true));
    }
}
