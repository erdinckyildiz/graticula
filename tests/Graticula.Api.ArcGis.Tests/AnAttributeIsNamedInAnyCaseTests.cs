using System.Collections.Generic;
using Graticula.Api.ArcGis;
using Graticula.Catalog;
using Graticula.Features;
using Xunit;

namespace Graticula.Api.ArcGis.Tests;

/// <summary>
/// applyEdits finds a column by its name in any case, as ArcGIS does.
/// </summary>
/// <remarks>
/// A definition that names <c>ImagePath</c> is stored as <c>imagepath</c>, and the client that wrote the definition
/// writes its features with the name it chose. Every one of them was refused until 2026-12-28.
/// </remarks>
public sealed class AnAttributeIsNamedInAnyCaseTests
{
    private static readonly LayerDefinition Layer = new(
        name: "cameras",
        schemaName: "public",
        tableName: "cameras",
        geometryColumn: "geom",
        srid: 4326,
        identityColumn: "objectid",
        integerIdentityColumn: "objectid",
        isHosted: true);

    private static readonly IReadOnlyList<FieldDescription> Fields =
    [
        new FieldDescription("objectid", FieldType.Integer, false, null),
        new FieldDescription("imagepath", FieldType.Text, true, null),
        new FieldDescription("Note", FieldType.Text, true, null),
        new FieldDescription("note", FieldType.Text, true, null),
    ];

    private static ApplyEditsRequest.Parsed Parse(string? adds, string? updates = null) =>
        ApplyEditsRequest.TryParse(adds, updates, null, rollbackOnFailure: false, Layer, Fields, out _)!;

    [Fact]
    public void The_column_is_found_whatever_the_case() =>
        Assert.Equal("a.jpg", Assert.Single(
            Parse("""[{"attributes":{"ImagePath":"a.jpg"},"geometry":{"x":1,"y":2}}]""").Batch.Adds).Attributes["imagepath"]);

    [Fact]
    public void The_object_id_is_found_whatever_the_case() =>
        Assert.Empty(Parse(null, """[{"attributes":{"OBJECTID":7,"IMAGEPATH":"b.jpg"}}]""").RejectedUpdates);

    [Fact]
    public void The_exact_name_wins_when_both_are_sent() =>
        Assert.Equal("exact", Assert.Single(
            Parse("""[{"attributes":{"imagepath":"exact","ImagePath":"other"},"geometry":{"x":1,"y":2}}]""").Batch.Adds).Attributes["imagepath"]);

    [Fact]
    public void Two_columns_that_differ_by_case_only_need_their_exact_names()
    {
        ApplyEditsRequest.Parsed exact = Parse("""[{"attributes":{"Note":"n"},"geometry":{"x":1,"y":2}}]""");

        Assert.Equal("n", Assert.Single(exact.Batch.Adds).Attributes["Note"]);
        Assert.Contains("'NOTE' is not a column", Assert.Single(
            Parse("""[{"attributes":{"NOTE":"n"},"geometry":{"x":1,"y":2}}]""").RejectedAdds).Error, System.StringComparison.Ordinal);
    }
}
