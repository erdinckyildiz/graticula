using System;
using System.Linq;
using System.Text.Json.Nodes;
using Graticula.Cartography;
using Graticula.Geometries;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>
/// The two directions between CIM and Esri's REST <c>drawingInfo</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-052 conditions 1 and 5.</b> Condition 1 is the alpha rescale: `drawingInfo` writes
/// 0–255 and CIM writes 0–100, so every colour crosses a scale twice and getting it backwards
/// makes every layer either opaque or invisible. Condition 5 is the round trip through the
/// richest shape the reader supports.
/// </para>
/// <para>
/// <b>The round trip is asserted on the way out, not on the way in.</b> Comparing the two CIM
/// documents would compare this code with itself; comparing the `drawingInfo` that goes in with
/// the one that comes out compares it with the vocabulary somebody actually pasted.
/// </para>
/// </remarks>
public sealed class CimEsriTests
{
    [Theory]
    [InlineData(255)]
    [InlineData(128)]
    [InlineData(64)]
    [InlineData(1)]
    [InlineData(0)]
    public void A_colours_alpha_survives_the_journey_through_CIMs_nought_to_a_hundred(byte alpha)
    {
        JsonObject drawingInfo = Simple(
            System.String.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{{\"type\":\"esriSFS\",\"style\":\"esriSFSSolid\","
                + $"\"color\":[12,34,56,{alpha}],"
                + $"\"outline\":{{\"type\":\"esriSLS\",\"style\":\"esriSLSSolid\","
                + $"\"color\":[7,8,9,{alpha}],\"width\":1.5}}}}"));

        CimWrite stored = CimEsri.FromDrawingInfo(drawingInfo, GeometryKind.Polygon);

        DerivedDrawingInfo back = CimEsri.ToDrawingInfo(stored.Renderer, "parcels");

        JsonObject symbol = (JsonObject)back.DrawingInfo["renderer"]!["symbol"]!;

        // <b>Within one, because 0-100 cannot address all 256 values.</b> A larger tolerance
        // would let a scale that is wrong by a factor pass; a smaller one would fail on
        // arithmetic that is correct.
        Assert.InRange((int)((JsonArray)symbol["color"]!)[3]!, alpha - 1, alpha + 1);

        Assert.InRange(
            (int)((JsonArray)symbol["outline"]!["color"]!)[3]!, alpha - 1, alpha + 1);

        // <b>And the colour itself did not move at all.</b> Red, green and blue are 0-255 in
        // both vocabularies, so anything but an exact match here is a rescale applied to the
        // wrong three channels.
        Assert.Equal(12, (int)((JsonArray)symbol["color"]!)[0]!);
        Assert.Equal(34, (int)((JsonArray)symbol["color"]!)[1]!);
        Assert.Equal(56, (int)((JsonArray)symbol["color"]!)[2]!);
    }

    /// <summary>
    /// <b>ADR-052 condition 1's other half: a renderer ArcGIS Pro wrote, not one written here.</b>
    /// </summary>
    /// <remarks>
    /// Saved by Pro 3.7 as a <c>.lyrx</c> on 2026-10-14 (<c>tools/arcpy-probe/pro-written-cim.py</c>), from a fill
    /// set to red at 50 % opacity and an outline set to opaque black, and copied here as Pro wrote it. The
    /// round trip above uses the specification's examples, and this test reads the product's output.
    /// </remarks>
    [Fact]
    public void A_renderer_ArcGIS_Pro_wrote_reads_its_opaque_as_255_and_its_half_as_128()
    {
        JsonObject written = (JsonObject)JsonNode.Parse(
            """
            {"type": "CIMSimpleRenderer", "sampleSize": 10000, "patch": "Default", "symbol": {"type": "CIMSymbolReference",
             "symbol": {"type": "CIMPolygonSymbol", "symbolLayers": [{"type": "CIMSolidStroke", "enable": true,
             "capStyle": "Round", "joinStyle": "Round", "lineStyle3D": "Strip", "miterLimit": 10, "width": 0.7,
             "height3D": 1, "anchor3D": "Center", "color": {"type": "CIMRGBColor", "values": [0, 0, 0, 100]}},
             {"type": "CIMSolidFill", "enable": true, "color": {"type": "CIMRGBColor", "values": [200, 30, 30, 50]}}],
             "angleAlignment": "Map"}}}
            """)!;

        DerivedDrawingInfo read = CimEsri.ToDrawingInfo(written, "squares");

        JsonObject symbol = (JsonObject)read.DrawingInfo["renderer"]!["symbol"]!;

        Assert.Equal(255, (int)((JsonArray)symbol["outline"]!["color"]!)[3]!);
        Assert.InRange((int)((JsonArray)symbol["color"]!)[3]!, 127, 129);
        Assert.Equal(200, (int)((JsonArray)symbol["color"]!)[0]!);
        Assert.Empty(read.Losses);
    }

    [Fact]
    public void A_fill_with_an_outline_comes_back_as_a_fill_with_an_outline()
    {
        JsonObject drawingInfo = Simple(
            """
            {"type":"esriSFS","style":"esriSFSSolid","color":[204,187,68,255],
             "outline":{"type":"esriSLS","style":"esriSLSDash","color":[68,51,17,255],
             "width":2}}
            """);

        CimWrite stored = CimEsri.FromDrawingInfo(drawingInfo, GeometryKind.Polygon);

        Assert.Empty(stored.Losses);

        // <b>The outline is listed first in `symbolLayers`.</b> CIM draws index zero on top and
        // an outline is over its fill, so any other order buries every outline ever authored.
        JsonArray layers = (JsonArray)stored.Renderer["symbol"]!["symbol"]!["symbolLayers"]!;

        Assert.Equal("CIMSolidStroke", (string?)layers[0]!["type"]);
        Assert.Equal("CIMSolidFill", (string?)layers[1]!["type"]);

        DerivedDrawingInfo back = CimEsri.ToDrawingInfo(stored.Renderer, "parcels");

        JsonObject symbol = (JsonObject)back.DrawingInfo["renderer"]!["symbol"]!;

        Assert.Equal("esriSFS", (string?)symbol["type"]);
        Assert.Equal("esriSLS", (string?)symbol["outline"]!["type"]);
        Assert.Equal("esriSLSDash", (string?)symbol["outline"]!["style"]);
        Assert.Equal(2.0, (double?)symbol["outline"]!["width"]);
        Assert.Empty(back.Losses);
    }

    [Fact]
    public void A_classified_renderer_keeps_its_field_its_values_and_its_symbols()
    {
        JsonObject drawingInfo = new()
        {
            ["renderer"] = JsonNode.Parse(
                """
                {
                  "type": "uniqueValue",
                  "field1": "kind",
                  "uniqueValueInfos": [
                    { "value": "road", "label": "Road", "symbol":
                      {"type":"esriSLS","style":"esriSLSSolid","color":[200,0,0,255],"width":3} },
                    { "value": "track", "label": "Track", "symbol":
                      {"type":"esriSLS","style":"esriSLSSolid","color":[0,0,200,255],"width":1} }
                  ]
                }
                """),
        };

        CimWrite stored = CimEsri.FromDrawingInfo(drawingInfo, GeometryKind.LineString);

        DerivedDrawingInfo back = CimEsri.ToDrawingInfo(stored.Renderer, "roads");

        JsonObject renderer = (JsonObject)back.DrawingInfo["renderer"]!;

        Assert.Equal("uniqueValue", (string?)renderer["type"]);
        Assert.Equal("kind", (string?)renderer["field1"]);

        JsonArray infos = (JsonArray)renderer["uniqueValueInfos"]!;

        Assert.Equal(2, infos.Count);
        Assert.Equal("road", (string?)infos[0]!["value"]);
        Assert.Equal("Road", (string?)infos[0]!["label"]);
        Assert.Equal(3.0, (double?)infos[0]!["width"] ?? (double?)infos[0]!["symbol"]!["width"]);
        Assert.Equal("track", (string?)infos[1]!["value"]);
        Assert.Equal(1.0, (double?)infos[1]!["symbol"]!["width"]);
    }

    [Fact]
    public void A_stack_deeper_than_an_Esri_symbol_is_flattened_and_the_flattening_is_named()
    {
        // <b>The case ADR-052 was decided for.</b> A road as a wide casing under a narrow fill
        // is two strokes. Under ADR-033 this was flattened at the moment of storage and could
        // not be recovered; now the store keeps both and only this face loses one.
        JsonObject renderer = (JsonObject)JsonNode.Parse(
            """
            {
              "type": "CIMSimpleRenderer",
              "label": "road",
              "symbol": { "type": "CIMSymbolReference", "symbol": {
                "type": "CIMLineSymbol",
                "symbolLayers": [
                  { "type": "CIMSolidStroke", "width": 2,
                    "color": { "type": "CIMRGBColor", "values": [255, 255, 255, 100] } },
                  { "type": "CIMSolidStroke", "width": 5,
                    "color": { "type": "CIMRGBColor", "values": [0, 0, 0, 100] } }
                ] } }
            }
            """)!;

        DerivedDrawingInfo derived = CimEsri.ToDrawingInfo(renderer, "roads");

        JsonObject symbol = (JsonObject)derived.DrawingInfo["renderer"]!["symbol"]!;

        // <b>The narrow white one, because it is on top.</b> `symbolLayers[0]` is drawn over
        // the rest, and it is what somebody looking at the map sees.
        Assert.Equal("esriSLS", (string?)symbol["type"]);
        Assert.Equal(2.0, (double?)symbol["width"]);
        Assert.Equal(255, (int)((JsonArray)symbol["color"]!)[0]!);

        string said = Assert.Single(derived.Losses);

        Assert.Contains("2 layers", said, StringComparison.Ordinal);
        Assert.Contains("kept in the stored document", said, StringComparison.Ordinal);

        // <b>And the map draws both.</b> The whole claim is that only this one face loses the
        // casing, so the style derivation has to still have it.
        DerivedStyle style = CimStyle.ToMapLibre(renderer, "roads");

        Assert.Equal(2, ((JsonArray)style.Style["layers"]!).Count);
    }

    /// <summary>ADR-373: what a flat symbol leaves out goes beside it, whole, and comes back in as it went out.</summary>
    [Fact]
    public void A_symbol_of_several_layers_is_published_whole_beside_the_flat_one_and_stored_as_it_came()
    {
        JsonObject info = (JsonObject)JsonNode.Parse(
            """
            {"renderer":{"type":"simple","symbolLayerDrawing":{"type":"CIMSymbolLayerDrawing","useSymbolLayerDrawing":true},
              "symbol":{"type":"CIMSymbolReference","primitiveName":"x","symbol":{"type":"CIMLineSymbol","symbolLayers":[
                {"type":"CIMVectorMarker","enable":true,"size":8,"colorLocked":true,
                 "markerPlacement":{"type":"CIMMarkerPlacementAlongLineSameSize","placementTemplate":[40],"angleToLine":true},
                 "animations":[{"type":"CIMSymbolAnimationMoveAlongLine"}],
                 "frame":{"xmin":-5,"ymin":-5,"xmax":5,"ymax":5},
                 "markerGraphics":[{"type":"CIMMarkerGraphic","geometry":{"rings":[[[-5,-5],[5,0],[-5,5],[-5,-5]]]},
                   "symbol":{"type":"CIMPolygonSymbol","symbolLayers":[{"type":"CIMSolidFill","enable":true,"color":[20,30,40,128]}]}}]},
                {"type":"CIMSolidStroke","enable":true,"width":3,"color":[10,20,30,255]}]}}}}
            """)!;

        CimWrite stored = CimEsri.FromDrawingInfo(info, GeometryKind.LineString);
        JsonObject renderer = (JsonObject)CimEsri.ToDrawingInfo(stored.Renderer, "roads").DrawingInfo["renderer"]!;

        Assert.Equal("esriSLS", (string?)renderer["symbol"]!["type"]);
        Assert.Equal(10, (int)((JsonArray)renderer["symbol"]!["color"]!)[0]!);
        Assert.True(JsonNode.DeepEquals(info["renderer"]!["symbol"]!["symbol"], renderer["cimSymbol"]!["symbol"]));
        Assert.True((bool)renderer["symbolLayerDrawing"]!["useSymbolLayerDrawing"]!);
    }

    [Fact]
    public void A_symbol_an_Esri_symbol_carries_whole_is_published_once()
    {
        CimWrite stored = CimEsri.FromDrawingInfo(
            Simple(
                """
                {"type":"esriSFS","style":"esriSFSSolid","color":[1,2,3,255],
                 "outline":{"type":"esriSLS","style":"esriSLSSolid","color":[4,5,6,255],"width":2}}
                """),
            GeometryKind.Polygon);

        Assert.Null(CimEsri.ToDrawingInfo(stored.Renderer, "parcels").DrawingInfo["renderer"]!["cimSymbol"]);
    }

    [Fact]
    public void Each_class_and_the_default_carry_their_own_whole_symbol()
    {
        const string Line =
            """
            {"type":"CIMSymbolReference","symbol":{"type":"CIMLineSymbol","symbolLayers":[
              {"type":"CIMSolidStroke","enable":true,"width":2,"color":[255,255,255,255]},
              {"type":"CIMSolidStroke","enable":true,"width":5,"color":[0,0,0,255]}]}}
            """;
        JsonObject info = (JsonObject)JsonNode.Parse(
            $$"""
            {"renderer":{"type":"uniqueValue","field1":"kind","defaultLabel":"Other","defaultSymbol":{{Line}},
              "uniqueValueInfos":[{"value":"a","label":"A","symbol":{{Line}} },
                {"value":"b","label":"B","symbol":{"type":"esriSLS","style":"esriSLSSolid","color":[9,9,9,255],"width":1} } ] } }
            """)!;

        JsonObject renderer = (JsonObject)CimEsri.ToDrawingInfo(
            CimEsri.FromDrawingInfo(info, GeometryKind.LineString).Renderer, "roads").DrawingInfo["renderer"]!;
        JsonArray infos = (JsonArray)renderer["uniqueValueInfos"]!;

        Assert.Equal(2, ((JsonArray)infos[0]!["cimSymbol"]!["symbol"]!["symbolLayers"]!).Count);
        Assert.Null(infos[1]!["cimSymbol"]);
        Assert.NotNull(renderer["defaultCimSymbol"]);
    }

    /// <summary>The tile style draws the line and not a disc at every vertex, and says what it left out.</summary>
    [Fact]
    public void A_mark_along_a_line_is_not_a_circle_layer()
    {
        JsonObject info = (JsonObject)JsonNode.Parse(
            """
            {"renderer":{"type":"simple","symbol":{"type":"CIMSymbolReference","symbol":{"type":"CIMLineSymbol","symbolLayers":[
              {"type":"CIMVectorMarker","enable":true,"size":8,"markerGraphics":[{"type":"CIMMarkerGraphic","symbol":{"type":"CIMPolygonSymbol",
                "symbolLayers":[{"type":"CIMSolidFill","enable":true,"color":[10,20,30,255]}]}}]},
              {"type":"CIMSolidStroke","enable":true,"width":3,"color":[10,20,30,255]}]}}}}
            """)!;

        DerivedStyle style = CimStyle.ToMapLibre(CimEsri.FromDrawingInfo(info, GeometryKind.LineString).Renderer, "roads");

        JsonNode only = Assert.Single((JsonArray)style.Style["layers"]!)!;
        Assert.Equal("line", (string)only["type"]!);
        Assert.Contains(style.Losses, loss => loss.Contains("vertex", StringComparison.Ordinal));
    }

    /// <summary>A layer's transparency reaches a colour however it is written: the array of a web map, 0 to 255, too.</summary>
    [Fact]
    public void Transparency_is_folded_into_a_colour_written_as_an_array()
    {
        JsonObject info = (JsonObject)JsonNode.Parse(
            """
            {"transparency":50,"renderer":{"type":"simple","symbol":{"type":"CIMSymbolReference","symbol":{"type":"CIMLineSymbol",
              "symbolLayers":[{"type":"CIMSolidStroke","enable":true,"width":3,"color":[10,20,30,200]}]}}}}
            """)!;

        JsonNode colour = CimEsri.FromDrawingInfo(info, GeometryKind.LineString).Renderer["symbol"]!["symbol"]!["symbolLayers"]![0]!["color"]!;

        Assert.Equal(100.0, (double)colour[3]!);
    }

    /// <summary>
    /// A picture marker with no picture in it is refused, because nothing is fetched.
    /// </summary>
    /// <remarks>
    /// <b>This test asserted the opposite premise until 2026-09-29</b> — every `esriPMS` refused, because
    /// there was no sprite library. ADR-099 accepts one that carries its picture as `imageData`
    /// (<c>PictureMarkerTests</c>); what is still refused is one that only names a file, since reading it
    /// would mean fetching it.
    /// </remarks>
    [Fact]
    public void A_picture_symbol_that_only_names_its_file_is_refused_because_nothing_is_fetched()
    {
        JsonObject drawingInfo = Simple(
            """{"type":"esriPMS","url":"pin.png","width":12,"height":12}""");

        SymbologyException why = Assert.Throws<SymbologyException>(
            () => CimEsri.FromDrawingInfo(drawingInfo, GeometryKind.Point));

        Assert.Contains("pin.png", why.Message, StringComparison.Ordinal);
        Assert.Contains("imageData", why.Message, StringComparison.Ordinal);
    }

    /// <summary>Wraps one Esri symbol in the simplest renderer.</summary>
    /// <param name="symbol">The symbol's JSON.</param>
    /// <returns>The <c>drawingInfo</c>.</returns>
    private static JsonObject Simple(string symbol) =>
        new()
        {
            ["renderer"] = new JsonObject
            {
                ["type"] = "simple",
                ["label"] = "all",
                ["symbol"] = JsonNode.Parse(symbol),
            },
        };

    /// <summary>Labels sent with a <c>drawingInfo</c> are not kept, and the write says so; empty ones are nothing to say.</summary>
    [Theory]
    [InlineData("""[{"labelExpression":"[name]"}]""", 1)]
    [InlineData("[]", 0)]
    [InlineData("null", 0)]
    public void Labels_that_are_not_kept_are_named(string labels, int expected)
    {
        SymbologyWrite read = SymbologyConversion.Read(
            """{"renderer":{"type":"simple","symbol":{"type":"esriSLS","style":"esriSLSSolid","color":[1,2,3,255],"width":1}},"labelingInfo":"""
            + labels + "}",
            GeometryKind.LineString);

        Assert.Equal(expected, read.Losses.Count(l => l.Contains("labelingInfo", StringComparison.Ordinal)));
    }
}
