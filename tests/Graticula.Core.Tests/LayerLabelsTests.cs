using System.Linq;
using System.Text.Json.Nodes;

using Graticula.Cartography;
using Graticula.Features;
using Graticula.Geometries;

using Xunit;

namespace Graticula.Core.Tests;

/// <summary>ADR-379: a layer keeps its labels beside its renderer, serves them and draws them.</summary>
public sealed class LayerLabelsTests
{
    private const string Renderer =
        """{"type":"simple","symbol":{"type":"esriSMS","style":"esriSMSCircle","color":[1,2,3,255],"size":8}}""";

    private const string Named =
        """
        [{"labelExpressionInfo":{"expression":"$feature[\"NAME\"]"},"minScale":500000,"maxScale":0,
          "symbol":{"type":"esriTS","color":[10,20,30,255],"haloColor":[255,255,255,255],"haloSize":1.5,
                    "font":{"family":"Arial","size":12,"weight":"bold"}}}]
        """;

    private static readonly FieldDescription[] Columns =
    [
        new("name", FieldType.Text, true, 50), new("pop", FieldType.Integer, true, null),
    ];

    private static SymbologyWrite Store(string labels, string? replaces = null) => SymbologyConversion.Read(
        $$"""{"renderer":{{Renderer}},"labelingInfo":{{labels}} }""", GeometryKind.Point, Columns, replaces: replaces);

    [Fact]
    public void Labels_are_stored_and_served_with_the_columns_own_name()
    {
        SymbologyWrite stored = Store(Named);
        Assert.Empty(stored.Losses);

        JsonNode served = SymbologyConversion.ToDrawingInfo(stored.Canonical, "towns", GeometryKind.Point).DrawingInfo["labelingInfo"]![0]!;

        Assert.Equal("$feature[\"name\"]", (string?)served["labelExpressionInfo"]!["expression"]);
        Assert.Equal("[name]", (string?)served["labelExpression"]);
        Assert.Equal("esriServerPointLabelPlacementAboveRight", (string?)served["labelPlacement"]);
        Assert.Equal(500_000, (double)served["minScale"]!);
        Assert.Equal("bold", (string?)served["symbol"]!["font"]!["weight"]);
        Assert.Equal([10, 20, 30, 255], served["symbol"]!["color"]!.AsArray().Select(c => (int)c!));
    }

    [Fact]
    public void Labels_are_drawn_by_the_map_and_named_in_the_tile_style()
    {
        string stored = Store(Named).Canonical;

        SymbologyPlan plan = SymbologyPlan.Compile(stored);
        Assert.True(plan.HasLabels);
        Assert.Contains("name", plan.Fields);
        PlanLayer.Text text = Assert.IsType<PlanLayer.Text>(plan.Layers[^1]);
        Assert.Equal((new LabelSide(1, -1), true, true), (text.Side!.Value, text.ClearsMarker, text.Bold));
        Assert.NotNull(text.MinimumZoom);

        JsonObject style = SymbologyConversion.ToStyle(stored, "towns", GeometryKind.Point).Style["layers"]!.AsArray()
            .OfType<JsonObject>().Single(l => (string?)l["type"] == "symbol");
        Assert.Equal("{name}", (string?)style["layout"]!["text-field"]);
        Assert.Equal(16, (double)style["layout"]!["text-size"]!);
        Assert.Equal("bottom-left", (string?)style["layout"]!["text-anchor"]);
        Assert.Equal([0.6, -0.6], style["layout"]!["text-offset"]!.AsArray().Select(n => (double)n!));
        Assert.Null(style["layout"]!["text-font"]);
        Assert.Equal("rgba(10,20,30,1)", (string?)style["paint"]!["text-color"]);
        Assert.Equal(["name"], LayerLabels.Fields(LayerLabels.Of(stored)));
    }

    /// <summary>A renderer saved from a page that knows nothing of labels does not remove them; an empty list does.</summary>
    [Fact]
    public void A_document_that_says_nothing_about_labels_leaves_them()
    {
        string stored = Store(Named).Canonical;
        string renderer = $$"""{"renderer":{{Renderer}} }""";

        string kept = SymbologyConversion.Read(renderer, GeometryKind.Point, replaces: stored).Canonical;
        Assert.NotNull(LayerLabels.Of(kept));

        Assert.Null(LayerLabels.Of(Store("[]", stored).Canonical));
        Assert.Null(LayerLabels.Of(Store("null", stored).Canonical));

        // The canonical document is read back as it is, labels and all.
        SymbologyWrite again = SymbologyConversion.Read(stored, GeometryKind.Point, Columns);
        Assert.Equal(stored, again.Canonical);
        Assert.Empty(again.Losses);
    }

    [Theory]
    [InlineData("""[{"labelExpression":"[name]","where":"pop > 5"}]""", "pop > 5")]
    [InlineData("""[{"labelExpressionInfo":{"expression":"Upper($feature.name)"}}]""", "one field's value")]
    [InlineData("""[{"labelExpression":"[nothing]"}]""", "no such field")]
    public void A_label_that_cannot_be_drawn_is_left_out_and_named(string labels, string said)
    {
        SymbologyWrite stored = Store(labels);

        Assert.Contains(said, Assert.Single(stored.Losses), System.StringComparison.Ordinal);
        Assert.Null(LayerLabels.Of(stored.Canonical));
        Assert.Null(SymbologyConversion.ToDrawingInfo(stored.Canonical, "towns", GeometryKind.Point).DrawingInfo["labelingInfo"]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[5]")]
    [InlineData("""[{"labelExpression":"[name]","minScale":10,"maxScale":500}]""")]
    [InlineData("""[{"labelExpression":"[name]","symbol":{"font":{"size":-1}}}]""")]
    public void Labels_that_are_not_labels_are_refused(string labels) =>
        Assert.Throws<SymbologyException>(() => Store(labels));

    private static Drawn Draw(Graticula.Geometries.Geometry shape, GeometryKind kind, string symbol, string? placed = null)
    {
        string stored = SymbologyConversion.Read(
            $$"""{"renderer":{"type":"simple","symbol":{{symbol}}},"labelingInfo":[{"labelExpression":"[name]","labelPlacement":"{{placed}}"}]}""", kind, Columns).Canonical;
        Drawn canvas = new(200, 200);
        MapRenderer renderer = new(canvas, new PixelTransform(new Envelope(0, 0, 100, 100), 200, 200), geographic: false);
        MapRenderer.Pass pass = renderer.Begin(SymbologyPlan.Compile(stored));
        pass.Draw(new Feature("1", shape, new FeatureSchema(["name", "pop"]), ["Ada", 5]));
        renderer.FinishLabels();
        return canvas;
    }

    /// <summary>ADR-392: only an area's name was drawn.</summary>
    [Fact]
    public void A_point_s_and_a_line_s_name_are_drawn()
    {
        const string Line = """{"type":"esriSLS","style":"esriSLSSolid","color":[0,0,0,255],"width":1}""";
        (string text, double x, double _) = Assert.Single(Draw(new Point(50, 50), GeometryKind.Point, Round, "esriServerPointLabelPlacementAboveCenter").Names);
        Assert.Equal(("Ada", 100.0), (text, x));

        // 100 long: halfway is the corner's far side, not the middle vertex.
        (_, x, double y) = Assert.Single(Draw(
            new LineString(XySequence.Wrap([10, 10, 30, 10, 30, 90])), GeometryKind.LineString, Line).Names);
        Assert.Equal((60.0, 120.0), (x, y));
    }

    private const string Round = """{"type":"esriSMS","size":15,"color":[1,2,3,255]}""";

    /// <summary>ADR-392: the text's nearest edge is at the marker's, on the side it was given. Its box here is 20 by 10.</summary>
    [Theory]
    [InlineData("AboveCenter", 100, 88)]
    [InlineData("BelowCenter", 100, 118)]
    [InlineData("CenterRight", 120, 103)]
    [InlineData("CenterLeft", 80, 103)]
    [InlineData("CenterCenter", 100, 103)]
    [InlineData("AboveRight", 117.07, 90.93)]
    public void A_point_s_name_stands_clear_of_its_marker(string side, double x, double y)
    {
        (_, double atX, double atY) = Assert.Single(
            Draw(new Point(50, 50), GeometryKind.Point, Round, "esriServerPointLabelPlacement" + side).Names);
        Assert.Equal((x, y), (System.Math.Round(atX, 2), System.Math.Round(atY, 2)));
    }

    /// <summary>ADR-392: the outline was a `line` layer over a point, which draws nothing.</summary>
    [Fact]
    public void A_marker_s_outline_is_the_circle_s_own()
    {
        const string Ringed =
            """{"type":"esriSMS","style":"esriSMSCircle","color":[1,2,3,255],"size":9,"outline":{"type":"esriSLS","style":"esriSLSSolid","color":[200,0,0,128],"width":1.5}}""";
        MapSymbol.Marker marker = Assert.Single(Draw(new Point(50, 50), GeometryKind.Point, Ringed).Markers);
        Assert.Equal((2.0, (byte)200, (byte)128), (marker.OutlineWidth, marker.OutlineColour.R, marker.OutlineColour.A));

        string stored = SymbologyConversion.Read($$"""{"renderer":{"type":"simple","symbol":{{Ringed}} } }""", GeometryKind.Point, Columns).Canonical;
        JsonObject style = SymbologyConversion.ToStyle(stored, "towns", GeometryKind.Point).Style;
        JsonObject one = Assert.IsType<JsonObject>(Assert.Single(style["layers"]!.AsArray()));
        Assert.Equal("circle", (string?)one["type"]);

        // And the style read back keeps it.
        JsonNode back = SymbologyConversion.ToDrawingInfo(
            SymbologyConversion.Read(style.ToJsonString(), GeometryKind.Point, Columns).Canonical, "towns", GeometryKind.Point).DrawingInfo;
        Assert.Equal(1.5, (double)back["renderer"]!["symbol"]!["outline"]!["width"]!);
    }

    private sealed class Drawn(int width, int height) : IMapCanvas
    {
        public System.Collections.Generic.List<(string Text, double X, double Y)> Names { get; } = [];

        public System.Collections.Generic.List<MapSymbol.Marker> Markers { get; } = [];

        public int Width => width;

        public int Height => height;

        public void Clear(Rgba colour)
        {
        }

        public void FillArea(PixelPath path, MapSymbol.Area symbol)
        {
        }

        public void StrokeLine(PixelPath path, MapSymbol.Stroke symbol)
        {
        }

        public void DrawMarker(double x, double y, MapSymbol.Marker symbol) => Markers.Add(symbol);

        public void DrawPicture(double x, double y, MapSymbol.Picture symbol)
        {
        }

        public PixelBox MeasureLabel(string text, MapSymbol.Label symbol, double x, double y) =>
            new(x - 10, y - 8, x + 10, y + 2);

        public void DrawLabel(string text, MapSymbol.Label symbol, double x, double y) => Names.Add((text, x, y));

        public void DrawImage(
            System.ReadOnlySpan<Rgba> pixels, int imageWidth, int imageHeight, PixelBox destination)
        {
        }

        public byte[] Encode(MapImageFormat format, int quality) => [];

        public void Dispose()
        {
        }
    }
}
