using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Graticula.Geometries;

namespace Graticula.Cartography;

/// <summary>
/// Converts between a stored CIM renderer and Esri's REST <c>drawingInfo</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Both directions, and they are not symmetric.</b> `drawingInfo` is one symbol deep — a fill
/// with at most one outline, a stroke, or a marker with at most one outline — and CIM is a stack.
/// Coming in, a `drawingInfo` becomes the CIM that says the same thing and loses nothing. Going
/// out, a stack has to be flattened, and what did not fit is reported rather than dropped
/// quietly. That asymmetry is the whole reason
/// [ADR-052](../../../docs/adr/ADR-052-the-canonical-symbology-document-is-cim.md) moved the
/// canonical document: under ADR-033 the flattening happened at the moment of storage and could
/// not be undone.
/// </para>
/// <para>
/// <b>Alpha is rescaled in both directions.</b> `drawingInfo` writes 0–255 and CIM writes 0–100.
/// ADR-052 §3.3 and its condition 1.
/// </para>
/// </remarks>
public static class CimEsri
{
    /// <summary>Points per pixel, which is what CIM and a style disagree by.</summary>
    private const double PointsPerPixel = 0.75;

    /// <summary>
    /// Reads an Esri <c>drawingInfo</c> into the CIM renderer that says the same thing.
    /// </summary>
    /// <param name="drawingInfo">The document, with its <c>renderer</c>.</param>
    /// <param name="geometry">What the layer is made of.</param>
    /// <param name="keepUnusablePictures">
    /// False, the default, refuses an <c>esriPMS</c> whose picture this server cannot use. True keeps it
    /// as a <c>CIMPictureMarker</c> carrying what it was given, reported as a loss — ADR-099 §5.1, for
    /// <c>graticula tools migrate</c>, which carries a real server's layers across and must not lose a
    /// layer's whole drawing because one class names its picture by URL.
    /// </param>
    /// <returns>The renderer, and what could not be carried.</returns>
    public static CimWrite FromDrawingInfo(
        JsonObject drawingInfo, GeometryKind geometry, bool keepUnusablePictures = false)
    {
        ArgumentNullException.ThrowIfNull(drawingInfo);

        if (drawingInfo["renderer"] is not JsonObject renderer)
        {
            throw new SymbologyException(
                "A `drawingInfo` has a `renderer`, and this document has none.");
        }

        List<string> losses = keepUnusablePictures ? new KeptPictures() : new List<string>();
        string kind = Text(renderer["type"]) ?? string.Empty;

        JsonObject built = kind switch
        {
            "simple" => new JsonObject
            {
                ["type"] = Cim.Simple,
                ["label"] = Text(renderer["label"]) ?? string.Empty,
                ["description"] = Text(renderer["description"]) ?? string.Empty,
                ["symbol"] = Reference(renderer["symbol"], geometry, "the renderer", losses),
            },

            "uniqueValue" => Unique(renderer, geometry, losses),
            "classBreaks" => Breaks(renderer, geometry, losses),

            _ => throw new SymbologyException(
                $"'{kind}' is not a renderer this server converts. ADR-033 §5e accepts `simple`, "
                + "`uniqueValue` and `classBreaks`, and nothing beyond them: a renderer stored "
                + "but not drawn is a layer that looks styled and is not. The four a web map "
                + "may also carry are `heatmap`, `dotDensity`, `pieChart` and `dictionary`, and "
                + "each is refused for the same reason."),
        };

        // <b>Layer transparency folded into the colours, once.</b> An Esri `drawingInfo`
        // expresses opacity twice — in each symbol's alpha and again in the layer's
        // `transparency` — and a reader that carried both would multiply them, which is the
        // 45%-becomes-20% fault. CIM has no layer-level opacity, so folding it in is the only
        // way to keep it at all, and the derived face writes `transparency: 0` so the two can
        // never be applied together.
        if (Continuous(renderer, losses) is { Count: > 0 } variables)
        {
            built["visualVariables"] = variables;
        }

        // Whether each symbol layer is drawn across all features before the next one is (ADR-373).
        if (renderer["symbolLayerDrawing"] is JsonObject across)
        {
            built["symbolLayerDrawing"] = across.DeepClone();
        }

        if (Number(drawingInfo["transparency"]) is { } transparency and > 0)
        {
            Fold(built, Math.Clamp(100 - transparency, 0, 100) / 100.0);
        }

        // Named, because the reader before CIM became canonical named it and this one dropped it in silence (ADR-377).
        if (drawingInfo["labelingInfo"] is JsonArray { Count: > 0 })
        {
            losses.Add("`labelingInfo` was not stored: a layer here keeps no labels of its own. A web map does.");
        }

        return new CimWrite(built, losses);
    }

    /// <summary>Scales every colour's alpha in a renderer, in place.</summary>
    /// <remarks>
    /// <b>A walk rather than a parameter threaded through every writer.</b> The colours are
    /// written in six places and a factor passed to five of them is a factor somebody forgets in
    /// the sixth, where it fails as one symbol that is opaque when the rest are not.
    /// </remarks>
    /// <param name="node">Anywhere in the renderer.</param>
    /// <param name="factor">What to multiply alpha by, 0 to 1.</param>
    private static void Fold(JsonNode? node, double factor)
    {
        switch (node)
        {
            case JsonObject body:
                if (Text(body["type"]) == "CIMRGBColor"
                    && body["values"] is JsonArray values
                    && values.Count > 3)
                {
                    values[3] = Num(Math.Clamp((Number(values[3]) ?? 100) * factor, 0, 100));

                    return;
                }

                // The same colour as a web map writes it, an array with its alpha 0 to 255.
                if (body["color"] is JsonArray { Count: > 3 } plain)
                {
                    plain[3] = Num(Math.Clamp((Number(plain[3]) ?? 255) * factor, 0, 255));
                }

                foreach (KeyValuePair<string, JsonNode?> each in body)
                {
                    Fold(each.Value, factor);
                }

                break;

            case JsonArray array:
                foreach (JsonNode? each in array)
                {
                    Fold(each, factor);
                }

                break;

            default:
                break;
        }
    }

    /// <summary>The renderer's visual variables, in Esri's REST vocabulary.</summary>
    /// <param name="projection">What the stored renderer says.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The `visualVariables` array.</returns>
    private static JsonArray Continuous(CimProjection projection, List<string> losses)
    {
        JsonArray variables = [];

        foreach (CimVary variable in projection.Vary)
        {
            JsonArray stops = [];

            for (int i = 0; i < variable.Stops.Count; i++)
            {
                JsonObject stop = new() { ["value"] = Num(variable.Stops[i]) };

                switch (variable.What)
                {
                    case CimVaries.Colour when i < variable.Colours.Count:
                        stop["color"] = Esri(variable.Colours[i]);
                        break;

                    case CimVaries.Size when i < variable.Numbers.Count:
                        stop["size"] = Num(variable.Numbers[i]);
                        break;

                    case CimVaries.Opacity when i < variable.Numbers.Count:
                        // Esri says transparency where this server says opacity.
                        stop["transparency"] = Num(Math.Clamp(
                            Math.Round(100 - (variable.Numbers[i] * 100), 2), 0, 100));
                        break;

                    default:
                        continue;
                }

                stops.Add(stop);
            }

            if (stops.Count < 2)
            {
                losses.Add(
                    $"A visual variable over `{variable.Field}` has fewer than two usable stops, "
                    + "so this face does not publish it.");

                continue;
            }

            variables.Add(new JsonObject
            {
                ["type"] = variable.What switch
                {
                    CimVaries.Colour => "colorInfo",
                    CimVaries.Size => "sizeInfo",
                    _ => "transparencyInfo",
                },
                ["field"] = variable.Field,
                ["stops"] = stops,
            });
        }

        return variables;
    }

    /// <summary>
    /// Reads Esri's `visualVariables` into the CIM ones.
    /// </summary>
    /// <remarks>
    /// <b>`rotationInfo` is named rather than read.</b> This renderer does not rotate a symbol,
    /// so accepting one would store a rotation that never happens and give somebody a map they
    /// cannot explain.
    /// </remarks>
    /// <param name="renderer">The Esri renderer.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM `visualVariables`, possibly empty.</returns>
    private static JsonArray Continuous(JsonObject renderer, List<string> losses)
    {
        JsonArray variables = [];

        foreach (JsonObject variable in Objects(renderer["visualVariables"]))
        {
            string kind = Text(variable["type"]) ?? string.Empty;
            string field = Text(variable["field"]) ?? Text(variable["valueExpression"]) ?? string.Empty;

            if (field.Length == 0)
            {
                losses.Add($"A `{kind}` names no field, so nothing varies.");
                continue;
            }

            List<double> values = [];
            List<JsonNode?> outputs = [];

            foreach (JsonObject stop in Objects(variable["stops"]))
            {
                if (Number(stop["value"]) is not { } at)
                {
                    continue;
                }

                JsonNode? output = kind switch
                {
                    "colorInfo" => stop["color"]?.DeepClone(),
                    "sizeInfo" => stop["size"]?.DeepClone(),
                    "transparencyInfo" => stop["transparency"]?.DeepClone(),
                    _ => null,
                };

                if (output is not null)
                {
                    values.Add(at);
                    outputs.Add(output);
                }
            }

            if (values.Count < 2)
            {
                losses.Add(
                    kind is "colorInfo" or "sizeInfo" or "transparencyInfo"
                        ? $"A `{kind}` over `{field}` has fewer than two stops this server can "
                            + "read, so nothing varies."
                        : $"A `{kind}` is not a visual variable this server draws. It varies "
                            + "colour, size and transparency by a field.");

                continue;
            }

            JsonArray data = new([.. values.Select(v => (JsonNode?)Num(v))]);

            variables.Add(kind switch
            {
                "colorInfo" => new JsonObject
                {
                    ["type"] = "CIMColorVisualVariable",
                    ["expression"] = "$feature." + field,
                    ["minValue"] = Num(values[0]),
                    ["maxValue"] = Num(values[^1]),
                    ["colorRamp"] = outputs.Count == 2
                        ? new JsonObject
                        {
                            ["type"] = "CIMLinearContinuousColorRamp",
                            ["fromColor"] = Cim.Colour(Colour(outputs[0])),
                            ["toColor"] = Cim.Colour(Colour(outputs[^1])),
                        }
                        : new JsonObject
                        {
                            ["type"] = "CIMFixedColorRamp",
                            ["colors"] = new JsonArray(
                                [.. outputs.Select(o => (JsonNode?)Cim.Colour(Colour(o)))]),
                        },
                },

                "sizeInfo" => new JsonObject
                {
                    ["type"] = "CIMSizeVisualVariable",
                    ["expression"] = "$feature." + field,
                    ["dataValues"] = data,
                    ["sizeValues"] = new JsonArray(
                        [.. outputs.Select(o => (JsonNode?)Num(Number(o) ?? 0))]),
                    ["minValue"] = Num(values[0]),
                    ["maxValue"] = Num(values[^1]),
                    ["minSize"] = Num(Number(outputs[0]) ?? 0),
                    ["maxSize"] = Num(Number(outputs[^1]) ?? 0),
                },

                _ => new JsonObject
                {
                    ["type"] = "CIMTransparencyVisualVariable",
                    ["field"] = field,
                    ["dataValues"] = data,
                    ["transparencyValues"] = new JsonArray(
                        [.. outputs.Select(o => (JsonNode?)Num(Number(o) ?? 0))]),
                },
            });
        }

        return variables;
    }

    /// <summary>One symbol per value.</summary>
    /// <param name="renderer">The Esri renderer.</param>
    /// <param name="geometry">What the layer is made of.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM renderer.</returns>
    private static JsonObject Unique(
        JsonObject renderer, GeometryKind geometry, List<string> losses)
    {
        // <b>`field1`, and the other two are named as lost.</b> Esri combines up to three with
        // a delimiter; this server classifies by one and ADR-052 §3.2 says so rather than
        // drawing by the first and letting a map be the notification.
        string? field = Text(renderer["field1"]) ?? Text(renderer["field"]);

        if (string.IsNullOrEmpty(field))
        {
            throw new SymbologyException(
                "A `uniqueValue` renderer names no `field1`, so there is nothing to classify by.");
        }

        // <b>All three, because ArcGIS classifies by three.</b> This reported the second and
        // third as lost until 2026-09-04, so a two-field renderer pasted in came back drawing as
        // though the second field were not there — the right shape and the wrong classes. Each
        // `uniqueValueInfo`'s `value` is the fields' values joined by `fieldDelimiter`, so the
        // split below is the inverse of what wrote it. ADR-052 §3.17.
        List<string> fields = [field];

        foreach (string extra in new[] { "field2", "field3" })
        {
            if (Text(renderer[extra]) is { Length: > 0 } also)
            {
                fields.Add(also);
            }
        }

        string delimiter = Text(renderer["fieldDelimiter"]) is { Length: > 0 } between
            ? between
            : ", ";

        JsonArray classes = [];

        foreach (JsonObject info in Objects(renderer["uniqueValueInfos"]))
        {
            string value = Text(info["value"]) ?? string.Empty;

            classes.Add(new JsonObject
            {
                ["label"] = Text(info["label"]) ?? value,
                ["visible"] = true,
                ["values"] = new JsonArray(
                    new JsonObject
                    {
                        ["type"] = "CIMUniqueValue",
                        ["fieldValues"] = Split(value, delimiter, fields.Count),
                    }),
                ["symbol"] = Reference(
                    info["symbol"], geometry, $"the class '{value}'", losses),
            });
        }

        if (classes.Count == 0)
        {
            throw new SymbologyException(
                "A `uniqueValue` renderer has no `uniqueValueInfos`, so it draws nothing.");
        }

        JsonObject built = new()
        {
            ["type"] = Cim.UniqueValue,
            ["fields"] = new JsonArray([.. fields.Select(f => (JsonNode?)f)]),
            ["fieldDelimiter"] = delimiter,
            ["groups"] = new JsonArray(new JsonObject { ["classes"] = classes }),
        };

        if (renderer["defaultSymbol"] is not null and not JsonValue)
        {
            built["useDefaultSymbol"] = true;
            built["defaultLabel"] = Text(renderer["defaultLabel"]) ?? "Other";
            built["defaultSymbol"] = Reference(
                renderer["defaultSymbol"], geometry, "the default symbol", losses);
        }

        return built;
    }

    /// <summary>One symbol per range.</summary>
    /// <param name="renderer">The Esri renderer.</param>
    /// <param name="geometry">What the layer is made of.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM renderer.</returns>
    private static JsonObject Breaks(
        JsonObject renderer, GeometryKind geometry, List<string> losses)
    {
        if (Text(renderer["field"]) is not { Length: > 0 } field)
        {
            throw new SymbologyException(
                "A `classBreaks` renderer names no `field`, so there is nothing to classify by.");
        }

        JsonArray breaks = [];

        foreach (JsonObject info in Objects(renderer["classBreakInfos"]))
        {
            if (Number(info["classMaxValue"]) is not { } upper)
            {
                throw new SymbologyException(
                    "A class break has no numeric `classMaxValue`, so the range it stands for is "
                    + "not defined.");
            }

            breaks.Add(new JsonObject
            {
                ["upperBound"] = Num(upper),
                ["label"] = Text(info["label"])
                    ?? upper.ToString(CultureInfo.InvariantCulture),
                ["symbol"] = Reference(
                    info["symbol"], geometry, $"the break up to {upper}", losses),
            });
        }

        if (breaks.Count == 0)
        {
            throw new SymbologyException(
                "A `classBreaks` renderer has no `classBreakInfos`, so it draws nothing.");
        }

        JsonObject built = new()
        {
            ["type"] = Cim.ClassBreaks,
            ["field"] = field,
            ["breaks"] = breaks,
        };

        if (Number(renderer["minValue"]) is { } minimum)
        {
            built["minimumBreak"] = Num(minimum);
        }

        // What is drawn outside the classes, as `Unique` reads it. It was dropped in silence until ADR-377.
        if (renderer["defaultSymbol"] is not null and not JsonValue)
        {
            built["useDefaultSymbol"] = true;
            built["defaultLabel"] = Text(renderer["defaultLabel"]) ?? "Other";
            built["defaultSymbol"] = Reference(
                renderer["defaultSymbol"], geometry, "the default symbol", losses);
        }

        return built;
    }

    /// <summary>An Esri `heatmap` renderer.</summary>
    /// <remarks>
    /// <b>`radius` and `maxDensity`, not `blurRadius` and `maxPixelIntensity`.</b> The web map
    /// specification marks the second pair deprecated — they belong to the older Gaussian-blur
    /// heat map — and names the kernel-density pair as current. This server computes a kernel
    /// density, so it publishes the properties that mean that.
    /// </remarks>
    /// <param name="projection">What the renderer says.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The renderer.</returns>
    private static JsonObject HeatOut(CimProjection projection, List<string> losses)
    {
        if (projection.Heat is not { } surface)
        {
            throw new SymbologyException(
                "A heat map projection carries no surface, so there is nothing to publish.");
        }

        JsonArray stops = [];

        for (int i = 0; i < surface.Ramp.Count; i++)
        {
            stops.Add(new JsonObject
            {
                ["ratio"] = Num((double)i / (surface.Ramp.Count - 1)),
                ["color"] = Esri(surface.Ramp[i]),
            });
        }

        JsonObject built = new()
        {
            ["type"] = "heatmap",
            ["radius"] = Num(surface.Radius),
            ["colorStops"] = stops,
            ["minDensity"] = Num(0),
        };

        if (surface.Field is { Length: > 0 } weighted)
        {
            built["field"] = weighted;
        }

        if (surface.Ceiling is { } ceiling && ceiling > 0)
        {
            built["maxDensity"] = Num(ceiling);
        }
        else
        {
            // <b>Said out loud rather than left out.</b> Without a ceiling every image scales
            // against its own peak, so a client that caches two tiles of this layer is holding
            // two different scales. It is the document's choice and the reader should know.
            losses.Add(
                "The heat map has no `maxPixelIntensity`, so each image is scaled against its own "
                + "densest pixel. Two tiles of this layer are not comparable to each other.");
        }

        return built;
    }

    /// <summary>An Esri `dotDensity` renderer.</summary>
    /// <remarks>
    /// <b>`attributes`, not `fields`.</b> The web map specification names the counted columns in
    /// an array of objects each carrying its own `field`, `label` and `color`, which is a better
    /// shape than CIM's three parallel arrays: it cannot be given four fields and three colours.
    /// </remarks>
    /// <param name="projection">What the renderer says.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The renderer.</returns>
    private static JsonObject DotsOut(CimProjection projection, List<string> losses)
    {
        if (projection.Dots is not { } dots)
        {
            throw new SymbologyException(
                "A dot-density projection carries no scatter, so there is nothing to publish.");
        }

        JsonArray attributes = [];

        for (int i = 0; i < dots.Fields.Count; i++)
        {
            attributes.Add(new JsonObject
            {
                ["field"] = dots.Fields[i],
                ["label"] = dots.Fields[i],
                ["color"] = Esri(dots.Colours[i]),
            });
        }

        losses.Add(
            "A dot-density renderer scatters its dots at random inside each area, so a client "
            + "drawing this document and this server drawing it will not put the dots in the "
            + "same places. Both are correct; only the arrangement differs.");

        return new JsonObject
        {
            ["type"] = "dotDensity",
            ["attributes"] = attributes,
            ["dotValue"] = Num(dots.DotValue),
            ["referenceDotValue"] = Num(dots.DotValue),
            ["dotSize"] = Num(dots.DotSize),
            ["blendDots"] = false,
            ["outline"] = null,
        };
    }

    /// <summary>An Esri `pieChart` renderer.</summary>
    /// <remarks>
    /// <b>`attributes` again, the same shape the dot-density renderer uses.</b> Each slice
    /// carries its own field, label and colour, so the three cannot come apart the way CIM's
    /// parallel arrays can.
    /// </remarks>
    /// <param name="projection">What the renderer says.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The renderer.</returns>
    private static JsonObject ChartOut(CimProjection projection, List<string> losses)
    {
        if (projection.Pie is not { } pie)
        {
            throw new SymbologyException(
                "A chart projection carries no chart, so there is nothing to publish.");
        }

        JsonArray attributes = [];

        for (int i = 0; i < pie.Fields.Count; i++)
        {
            attributes.Add(new JsonObject
            {
                ["field"] = pie.Fields[i],
                ["label"] = pie.Fields[i],
                ["color"] = Esri(pie.Colours[i]),
            });
        }

        JsonObject built = new()
        {
            ["type"] = "pieChart",
            ["attributes"] = attributes,
            ["size"] = Num(pie.Size),
            ["holePercentage"] = Num(0),
            ["defaultColor"] = Esri(new Rgba(180, 180, 180, 255)),
            ["defaultLabel"] = "No data",
        };

        if (pie.SmallestValue > 0)
        {
            losses.Add(
                "The chart is sized by the sum of its slices. A client reading this document "
                + "draws every chart at one size, because `size` is a single number and the "
                + "sizing lives in a visual variable this server does not publish.");
        }

        return built;
    }

    /// <summary>Wraps a converted symbol the way CIM carries one.</summary>
    /// <param name="node">The Esri symbol.</param>
    /// <param name="geometry">What the layer is made of.</param>
    /// <param name="where">Where it sits, for a message that can be acted on.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The reference.</returns>
    private static JsonObject Reference(
        JsonNode? node, GeometryKind geometry, string where, List<string> losses) =>

        // A map may already draw with a multilayer symbol, which is kept as it is written (ADR-373).
        node is JsonObject whole && Text(whole["type"]) == "CIMSymbolReference"
            ? (JsonObject)whole.DeepClone()
            : new()
            {
                ["type"] = "CIMSymbolReference",
                ["symbol"] = Symbol(node, geometry, where, losses),
            };

    /// <summary>
    /// One Esri symbol as a CIM symbol.
    /// </summary>
    /// <remarks>
    /// <b>The outline goes first in `symbolLayers` because CIM draws index zero on top.</b> An
    /// `esriSFS` is a fill with an outline over it, so the CIM that says the same thing lists the
    /// stroke before the fill. Listing them the other way round would bury every outline.
    /// </remarks>
    /// <param name="node">The symbol.</param>
    /// <param name="geometry">What the layer is made of.</param>
    /// <param name="where">Where it sits.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM symbol.</returns>
    private static JsonObject Symbol(
        JsonNode? node, GeometryKind geometry, string where, List<string> losses)
    {
        if (node is not JsonObject symbol)
        {
            throw new SymbologyException(
                $"There is no symbol at {where}, so the features it stands for would be drawn "
                + "with nothing.");
        }

        string kind = Text(symbol["type"]) ?? string.Empty;
        JsonArray layers = [];

        switch (kind)
        {
            case "esriSFS":
                if (symbol["outline"] is JsonObject fillOutline)
                {
                    layers.Add(Stroke(fillOutline, where, losses));
                }

                layers.Add(new JsonObject
                {
                    ["type"] = "CIMSolidFill",
                    ["enable"] = true,
                    ["color"] = Cim.Colour(Colour(symbol["color"])),
                });

                Style(symbol, "esriSFSSolid", where, losses);

                return new JsonObject
                {
                    ["type"] = "CIMPolygonSymbol",
                    ["symbolLayers"] = layers,
                };

            case "esriSLS":
                layers.Add(Stroke(symbol, where, losses));

                return new JsonObject
                {
                    ["type"] = "CIMLineSymbol",
                    ["symbolLayers"] = layers,
                };

            case "esriSMS":
                if (symbol["outline"] is JsonObject markerOutline)
                {
                    layers.Add(Stroke(markerOutline, where, losses));
                }

                layers.Add(Marker(symbol, where, losses));

                return new JsonObject
                {
                    ["type"] = "CIMPointSymbol",
                    ["symbolLayers"] = layers,
                };

            case "esriPMS":
                layers.Add(Picture(symbol, where, losses));

                return new JsonObject
                {
                    ["type"] = "CIMPointSymbol",
                    ["symbolLayers"] = layers,
                };

            case "esriPFS":
                // <b>A picture fill is still refused, and ADR-099 says why it is different.</b> A
                // picture marker is one image at a point, which every face can draw; a picture fill
                // tiles an image across an area, which the tile face would need a `fill-pattern`
                // sprite for and the raster faces a pattern shader, and nobody has asked for either.
                throw new SymbologyException(
                    $"The symbol at {where} is an `esriPFS`, which fills an area with a repeated "
                    + "picture. This server draws picture markers (`esriPMS`) but not picture fills, "
                    + "so it is refused rather than stored and drawn as a flat colour.");

            case "esriTS":
                throw new SymbologyException(
                    $"The symbol at {where} is a text symbol. Labelling is not in v1 (ADR-033 "
                    + "§5g), so a renderer that draws features as text is refused.");

            default:
                throw new SymbologyException(
                    $"'{kind}' at {where} is not a symbol this server reads. It reads `esriSFS`, "
                    + "`esriSLS`, `esriSMS` and `esriPMS`.");
        }
    }

    /// <summary>An <c>esriSLS</c> as a <c>CIMSolidStroke</c>.</summary>
    /// <param name="stroke">The Esri stroke.</param>
    /// <param name="where">Where it sits.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM layer.</returns>
    private static JsonObject Stroke(JsonObject stroke, string where, List<string> losses)
    {
        JsonObject built = new()
        {
            ["type"] = "CIMSolidStroke",
            ["enable"] = true,
            ["capStyle"] = "Butt",
            ["joinStyle"] = "Miter",

            // <b>Esri's line width is in points and so is CIM's</b>, so this one does not
            // convert. The style derivation is where points become pixels.
            ["width"] = Num(Number(stroke["width"]) ?? 1),
            ["color"] = Cim.Colour(Colour(stroke["color"])),
        };

        // <b>A dash style becomes a dash effect, which is where CIM keeps it.</b> Esri names a
        // handful of patterns; the numbers are this server's reading of those names, and a name
        // it does not know is reported rather than drawn solid in silence.
        if (Text(stroke["style"]) is { Length: > 0 } style && style != "esriSLSSolid")
        {
            double[]? template = style switch
            {
                "esriSLSDash" => [6, 3],
                "esriSLSDot" => [1, 3],
                "esriSLSDashDot" => [6, 3, 1, 3],
                "esriSLSDashDotDot" => [6, 3, 1, 3, 1, 3],
                "esriSLSNull" => [],
                _ => null,
            };

            if (template is null)
            {
                losses.Add(
                    $"The line at {where} has style `{style}`, which this server does not know. "
                    + "It is drawn solid.");
            }
            else if (template.Length == 0)
            {
                losses.Add(
                    $"The line at {where} is `esriSLSNull`, which draws nothing. This server "
                    + "draws every layer it is given, so it is drawn solid; remove the outline "
                    + "instead.");
            }
            else
            {
                built["effects"] = new JsonArray(
                    new JsonObject
                    {
                        ["type"] = "CIMGeometricEffectDashes",
                        ["dashTemplate"] = new JsonArray(
                            [.. template.Select(d => (JsonNode?)JsonValue.Create(d))]),
                        ["lineDashEnding"] = "NoConstraint",
                    });
            }
        }

        return built;
    }

    /// <summary>An <c>esriPMS</c> as a <c>CIMPictureMarker</c>.</summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-099: the picture comes from <c>imageData</c>, never from <c>url</c>.</b> ArcGIS writes
    /// both, and its <c>url</c> is usually a name relative to a layer's image resources on the server
    /// that wrote it — which this server does not hold and will not fetch. A document with
    /// <c>imageData</c> carries the picture itself; one without it is refused, and a <c>url</c> that
    /// is a <c>data:</c> URI is read like CIM's.
    /// </para>
    /// <para>
    /// <b><c>width</c> and <c>height</c> are points, and the height becomes CIM's <c>size</c>.</b> A
    /// width out of proportion to the picture becomes <c>scaleX</c>. The web map specification puts
    /// <c>angle</c> counter-clockwise from east and CIM turns counter-clockwise by default, so it is
    /// copied as the vector marker's is.
    /// </para>
    /// </remarks>
    /// <param name="marker">The Esri marker.</param>
    /// <param name="where">Where it sits.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM layer.</returns>
    private static JsonObject Picture(JsonObject marker, string where, List<string> losses)
    {
        MarkerPicture picture;

        try
        {
            picture = Text(marker["imageData"]) is { Length: > 0 } data
                ? MarkerPicture.FromBase64(data, Text(marker["contentType"]), where)
                : MarkerPicture.FromUrl(Text(marker["url"]), where);
        }
        catch (SymbologyException why) when (losses is KeptPictures)
        {
            return Kept(marker, where, why.Message, losses);
        }

        double height = Number(marker["height"]) is { } tall && tall > 0
            ? tall
            : Math.Round(picture.PixelHeight * PointsPerPixel, 4);

        double width = Number(marker["width"]) is { } wide && wide > 0
            ? wide
            : height * picture.Aspect;

        double scaleX = Math.Round(width / (height * picture.Aspect), 6);

        if (marker["outline"] is JsonObject)
        {
            losses.Add(
                $"The picture marker at {where} has an `outline`, which a picture marker does not "
                + "draw. It is not stored.");
        }

        return Cim.PictureLayer(new CimPicture(
            picture,
            height,
            scaleX > 0 ? scaleX : 1,
            Number(marker["xoffset"]) ?? 0,
            Number(marker["yoffset"]) ?? 0,
            Number(marker["angle"]) ?? 0));
    }

    /// <summary>
    /// An <c>esriPMS</c> whose picture cannot be used, kept as the <c>CIMPictureMarker</c> it says — ADR-099 §5.1.
    /// </summary>
    /// <remarks>
    /// <b>Kept rather than dropped, because it is the source's.</b> ADR-052 stores what it does not understand
    /// rather than losing it, and a picture named by URL is exactly that: a later edit with the picture in it
    /// replaces it, and nothing here ever fetches the URL. Read back, the marker is a loss and — where it is the
    /// symbol's only layer — a grey marker of its size, as <c>Cim.Project</c> reads any unusable picture.
    /// </remarks>
    private static JsonObject Kept(JsonObject marker, string where, string why, List<string> losses)
    {
        losses.Add(
            why + " It is kept in the stored document as it was given, and drawn as a grey marker of its size "
            + "until the picture itself is stored.");

        string url = Text(marker["imageData"]) is { Length: > 0 } data
            ? $"data:{Text(marker["contentType"]) ?? "image/png"};base64,{data}"
            : Text(marker["url"]) ?? string.Empty;

        return new JsonObject
        {
            ["type"] = "CIMPictureMarker",
            ["enable"] = true,
            ["anchorPointUnits"] = "Relative",
            ["size"] = Num(Number(marker["height"]) ?? Number(marker["width"]) ?? 8),
            ["rotation"] = Num(Number(marker["angle"]) ?? 0),
            ["offsetX"] = Num(Number(marker["xoffset"]) ?? 0),
            ["offsetY"] = Num(Number(marker["yoffset"]) ?? 0),
            ["url"] = url,
        };
    }

    /// <summary>The losses of a read that keeps an unusable picture rather than refusing it.</summary>
    private sealed class KeptPictures : List<string>;

    /// <summary>An <c>esriSMS</c> as a <c>CIMVectorMarker</c>.</summary>
    /// <param name="marker">The Esri marker.</param>
    /// <param name="where">Where it sits.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The CIM layer.</returns>
    private static JsonObject Marker(JsonObject marker, string where, List<string> losses)
    {
        Style(marker, "esriSMSCircle", where, losses);

        Rgba colour = Colour(marker["color"]);

        // <b>A marker graphic, because that is where a `CIMVectorMarker` keeps its colour.</b>
        // The graphic's geometry is a unit circle: this server draws a disc, and writing a
        // circle here says so in the document rather than only in the renderer.
        return new JsonObject
        {
            ["type"] = "CIMVectorMarker",
            ["enable"] = true,
            ["size"] = Num(Number(marker["size"]) ?? 8),
            ["rotation"] = Num(Number(marker["angle"]) ?? 0),
            ["markerGraphics"] = new JsonArray(
                new JsonObject
                {
                    ["type"] = "CIMMarkerGraphic",
                    ["geometry"] = new JsonObject
                    {
                        ["x"] = Num(0),
                        ["y"] = Num(0),
                    },
                    ["symbol"] = new JsonObject
                    {
                        ["type"] = "CIMPolygonSymbol",
                        ["symbolLayers"] = new JsonArray(
                            new JsonObject
                            {
                                ["type"] = "CIMSolidFill",
                                ["enable"] = true,
                                ["color"] = Cim.Colour(colour),
                            }),
                    },
                }),
        };
    }

    /// <summary>
    /// Derives an Esri <c>drawingInfo</c> from a stored CIM renderer.
    /// </summary>
    /// <remarks>
    /// <b>This is where a stack becomes one symbol, so this is where the losses are.</b> An
    /// `esriSFS` is a fill with at most one outline; a CIM polygon symbol can be four fills under
    /// three strokes. The topmost of each kind is what this face publishes and everything else is
    /// named, because a road drawn here as a single line when the map draws it as a casing and a
    /// fill is a difference somebody has to be able to find out about without comparing pictures.
    /// </remarks>
    /// <param name="renderer">The stored CIM renderer.</param>
    /// <param name="layerName">What the layer is called, for messages.</param>
    /// <returns>The <c>drawingInfo</c> and what it could not carry.</returns>
    public static DerivedDrawingInfo ToDrawingInfo(JsonObject renderer, string layerName)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentException.ThrowIfNullOrWhiteSpace(layerName);

        CimProjection projection = Cim.Project(renderer);
        List<string> losses = [.. projection.NotDrawn];

        JsonObject built = projection.Kind switch
        {
            Cim.Simple => Whole(
                new JsonObject
                {
                    ["type"] = "simple",
                    ["symbol"] = Flatten(projection.Classes[0].Symbol, "this layer", losses),
                    ["label"] = projection.Classes[0].Label,
                    ["description"] = string.Empty,
                },
                "cimSymbol",
                projection.Classes[0].Symbol),

            Cim.UniqueValue => UniqueOut(projection, losses),
            Cim.ClassBreaks => BreaksOut(projection, losses),
            Cim.HeatMap => HeatOut(projection, losses),
            Cim.DotDensity => DotsOut(projection, losses),
            Cim.Chart => ChartOut(projection, losses),

            _ => throw new SymbologyException(
                $"'{projection.Kind}' has no Esri renderer to derive for '{layerName}'."),
        };

        // <b>`transparency: 0`, said rather than left out.</b> The layer's opacity is already
        // inside every colour's alpha; a face that omitted the property would let a client
        // supply its own default and a face that echoed it would apply it twice.
        // <b>The variables ride on the renderer, exactly as they do in CIM.</b> Esri's REST
        // face spells them `colorInfo`, `sizeInfo` and `transparencyInfo` and hangs them off the
        // renderer, so this is a rename rather than a restructuring.
        if (Continuous(projection, losses) is { Count: > 0 } variables)
        {
            built["visualVariables"] = variables;
        }

        if (renderer["symbolLayerDrawing"] is JsonObject across)
        {
            built["symbolLayerDrawing"] = across.DeepClone();
        }

        return new DerivedDrawingInfo(
            new JsonObject
            {
                ["renderer"] = built,
                ["transparency"] = Num(0),
            },
            losses);
    }

    /// <summary>A `uniqueValue` renderer from the projection.</summary>
    /// <param name="projection">What the stored renderer says.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The Esri renderer.</returns>
    private static JsonObject UniqueOut(CimProjection projection, List<string> losses)
    {
        JsonArray infos = [];

        foreach (CimClass one in projection.Classes)
        {
            // <b>One `uniqueValueInfo` per value, not per class.</b> Esri's info carries a
            // single `value`; a CIM class that lists three would otherwise publish one of them
            // and drop two without saying so.
            foreach (string value in one.Values.Count == 0 ? [string.Empty] : one.Values)
            {
                infos.Add((JsonNode)Whole(
                    new JsonObject
                    {
                        ["value"] = value,
                        ["label"] = one.Label,
                        ["description"] = string.Empty,
                        ["symbol"] = Flatten(one.Symbol, $"the class '{one.Label}'", losses),
                    },
                    "cimSymbol",
                    one.Symbol));
            }
        }

        JsonObject built = new()
        {
            ["type"] = "uniqueValue",
            ["field1"] = projection.Field,

            // <b>Three fields, because ArcGIS classifies by three and this server now carries
            // them.</b> `field2` and `field3` were written as literal nulls until 2026-09-04 and
            // the delimiter as a literal comma, which was honest while the reader took only the
            // first field and became a lie the moment it took three. ADR-052 §3.17.
            ["field2"] = projection.Fields.Count > 1 ? projection.Fields[1] : null,
            ["field3"] = projection.Fields.Count > 2 ? projection.Fields[2] : null,
            ["fieldDelimiter"] = projection.Delimiter,
            ["defaultSymbol"] = projection.Default is null
                ? null
                : Flatten(projection.Default, "the default symbol", losses),
            ["defaultLabel"] = projection.Default is null ? null : "Other",
            ["uniqueValueInfos"] = infos,
        };

        return Whole(built, "defaultCimSymbol", projection.Default);
    }

    /// <summary>Puts the whole symbol beside the one an Esri symbol can carry, where the two differ — ADR-373.</summary>
    /// <remarks>
    /// <b>Beside it and not in its place.</b> `symbol` stays what every client reads; this server's own maps read this one
    /// and draw all its layers, in their order and moving where they move.
    /// </remarks>
    /// <param name="entry">The renderer, or one class of it.</param>
    /// <param name="name">What the whole symbol is published as.</param>
    /// <param name="symbol">The symbol.</param>
    /// <returns><paramref name="entry"/>.</returns>
    private static JsonObject Whole(JsonObject entry, string name, CimSymbol? symbol)
    {
        if (symbol?.Document is { } document && Richer(document))
        {
            entry[name] = new JsonObject
            {
                ["type"] = "CIMSymbolReference",
                ["symbol"] = document.DeepClone(),
            };
        }

        return entry;
    }

    /// <summary>Whether a symbol holds more than one fill, one stroke or one plain circle.</summary>
    private static bool Richer(JsonObject symbol)
    {
        int fills = 0;
        int strokes = 0;
        int marks = 0;

        foreach (JsonObject layer in Objects(symbol["symbolLayers"]))
        {
            if (layer["enable"] is JsonValue enabled && enabled.TryGetValue(out bool on) && !on)
            {
                continue;
            }

            if (layer["animations"] is JsonArray { Count: > 0 } || layer["markerPlacement"] is JsonObject)
            {
                return true;
            }

            switch (Text(layer["type"]))
            {
                case "CIMSolidFill":
                    fills++;
                    break;

                case "CIMSolidStroke":
                    strokes++;
                    break;

                case "CIMVectorMarker" when Shaped(layer):
                    return true;

                case "CIMVectorMarker" or "CIMPictureMarker":
                    marks++;
                    break;

                case "CIMHatchFill":
                    return true;

                default:
                    break;
            }
        }

        return fills > 1 || strokes > 1 || marks > 1 || (marks > 0 && fills + strokes > 0);
    }

    /// <summary>Whether a vector marker is something other than the disc it is published as.</summary>
    /// <remarks>A circle is written with an arc, or with many short sides; what has a few long ones is a shape.</remarks>
    private static bool Shaped(JsonObject marker)
    {
        JsonObject[] graphics = [.. Objects(marker["markerGraphics"])];

        return graphics.Length > 1
            || graphics.Any(graphic => graphic["textString"] is not null
                || (graphic["geometry"] is JsonObject shape
                    && shape["rings"] is JsonArray { Count: > 0 } rings
                    && (rings.Count > 1 || rings[0] is JsonArray { Count: < 12 })));
    }

    /// <summary>One class key split back into a value per field.</summary>
    /// <remarks>
    /// <b>Split from the left, and the last part keeps whatever is left.</b> A delimiter that
    /// appears inside a value would otherwise turn one class into two — *Ada / Bahce / 3* split
    /// on " / " for two fields is `Ada` and `Bahce / 3`, which is what the writer joined and so
    /// what the reader must return. Splitting into as many parts as there are fields is the only
    /// way back that survives a value containing the delimiter.
    /// </remarks>
    /// <param name="value">The joined key.</param>
    /// <param name="delimiter">What joined it.</param>
    /// <param name="fields">How many fields the renderer classifies by.</param>
    /// <returns>One entry per field.</returns>
    private static JsonArray Split(string value, string delimiter, int fields)
    {
        if (fields <= 1)
        {
            return new JsonArray(value);
        }

        string[] parts = value.Split(delimiter, fields, StringSplitOptions.None);
        JsonArray built = [];

        for (int i = 0; i < fields; i++)
        {
            built.Add(i < parts.Length ? parts[i] : string.Empty);
        }

        return built;
    }

    /// <summary>A `classBreaks` renderer from the projection.</summary>
    /// <param name="projection">What the stored renderer says.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The Esri renderer.</returns>
    private static JsonObject BreaksOut(CimProjection projection, List<string> losses)
    {
        JsonArray infos = [];

        // <b>The first class starts at the floor, not at nothing.</b> `classMinValue` of the
        // first break used to be null and `minValue` was the literal 0 whatever the document
        // said, so a classification floored at 1,000 published itself as one floored at zero and
        // a client drew four hundred extra features into the bottom class. D-205.
        double? previous = projection.Floor;

        foreach (CimClass one in projection.Classes)
        {
            infos.Add((JsonNode)Whole(
                new JsonObject
                {
                    ["classMinValue"] = previous is { } bottom ? Num(bottom) : null,
                    ["classMaxValue"] = one.UpperBound is { } top ? Num(top) : null,
                    ["label"] = one.Label,
                    ["description"] = string.Empty,
                    ["symbol"] = Flatten(one.Symbol, $"the break '{one.Label}'", losses),
                },
                "cimSymbol",
                one.Symbol));

            previous = one.UpperBound;
        }

        JsonObject built = new()
        {
            ["type"] = "classBreaks",
            ["field"] = projection.Field,
            ["minValue"] = Num(projection.Floor ?? 0),
            ["classBreakInfos"] = infos,
        };

        if (projection.Default is { } outside)
        {
            built["defaultSymbol"] = Flatten(outside, "the default symbol", losses);
            built["defaultLabel"] = "Other";
        }

        return built;
    }

    /// <summary>
    /// One CIM symbol as the single Esri symbol this face can carry.
    /// </summary>
    /// <param name="symbol">The stack.</param>
    /// <param name="where">Where it sits, for a message that can be acted on.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The Esri symbol.</returns>
    private static JsonObject Flatten(CimSymbol symbol, string where, List<string> losses)
    {
        // <b>Topmost, because that is what a reader sees.</b> The stack is bottom first, so the
        // last of each kind is the one on top.
        CimFill? fill = symbol.Paints.OfType<CimFill>().LastOrDefault();
        CimStroke? stroke = symbol.Paints.OfType<CimStroke>().LastOrDefault();

        // <b>A picture and a vector marker are both the one marker an Esri symbol has</b>, so the
        // topmost of the two is published — ADR-099.
        CimPaint? topMarker = symbol.Paints.LastOrDefault(p => p is CimMarker or CimPicture);

        // <b>A mark along a line, or inside an area, does not make a point symbol of it.</b> A client that is given one for
        // a layer of lines draws nothing (ADR-373).
        if (Text(symbol.Document?["type"]) is "CIMLineSymbol" or "CIMPolygonSymbol" && (fill is not null || stroke is not null))
        {
            topMarker = null;
        }

        CimMarker? marker = topMarker as CimMarker;

        int carried = (fill is null ? 0 : 1) + (stroke is null ? 0 : 1) + (topMarker is null ? 0 : 1);

        if (topMarker is CimPicture picture)
        {
            if (symbol.Paints.Count > carried || stroke is not null || fill is not null)
            {
                losses.Add(
                    $"The symbol for {where} draws a picture with {symbol.Paints.Count - 1} other "
                    + "layer(s). An Esri picture marker is the picture alone, so this face publishes "
                    + "the picture; the rest is drawn by this server and by the tile style, and is "
                    + "kept in the stored document.");
            }

            return PictureOut(picture);
        }

        if (symbol.Paints.Count > carried)
        {
            losses.Add(
                $"The symbol for {where} is built from {symbol.Paints.Count} layers and an Esri "
                + $"symbol carries {carried}. The topmost of each kind is published; the rest are "
                + "drawn by this server and by the tile style, and are kept in the stored "
                + "document.");
        }

        if (marker is not null)
        {
            JsonObject point = new()
            {
                ["type"] = "esriSMS",
                ["style"] = "esriSMSCircle",
                ["color"] = Esri(marker.Colour),
                ["size"] = Num(marker.Size),
                ["angle"] = Num(0),
                ["xoffset"] = Num(0),
                ["yoffset"] = Num(0),
            };

            if (stroke is not null)
            {
                point["outline"] = Line(stroke, where, losses);
            }

            return point;
        }

        if (fill is not null)
        {
            JsonObject area = new()
            {
                ["type"] = "esriSFS",
                ["style"] = "esriSFSSolid",
                ["color"] = Esri(fill.Colour),
            };

            if (stroke is not null)
            {
                area["outline"] = Line(stroke, where, losses);
            }

            return area;
        }

        if (stroke is not null)
        {
            return Line(stroke, where, losses);
        }

        throw new SymbologyException(
            $"The symbol at {where} has no layer that becomes an Esri symbol.");
    }

    /// <summary>A picture as an <c>esriPMS</c>, with the picture in it.</summary>
    /// <remarks>
    /// <b><c>imageData</c> is what makes a client draw it.</b> ArcGIS Pro, the JavaScript SDK and
    /// Field Maps read a picture marker's image from <c>imageData</c> and <c>contentType</c> when they
    /// are present, and fetch <c>url</c> relative to the layer only when they are not — and this
    /// server serves no per-layer image resource to fetch. <c>url</c> carries the picture's name in
    /// the generated sprite sheet so that two symbols using one picture are visibly the same.
    /// </remarks>
    /// <param name="picture">The picture and how it is drawn.</param>
    /// <returns>The Esri symbol.</returns>
    private static JsonObject PictureOut(CimPicture picture) =>
        new()
        {
            ["type"] = "esriPMS",
            ["url"] = picture.Picture.Name,
            ["imageData"] = picture.Picture.Base64,
            ["contentType"] = picture.Picture.ContentType,
            ["width"] = Num(Math.Round(picture.Width, 4)),
            ["height"] = Num(Math.Round(picture.Size, 4)),
            ["angle"] = Num(picture.Rotation),
            ["xoffset"] = Num(picture.OffsetX),
            ["yoffset"] = Num(picture.OffsetY),
        };

    /// <summary>A stroke as an <c>esriSLS</c>.</summary>
    /// <param name="stroke">The stroke.</param>
    /// <param name="where">Where it sits.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    /// <returns>The Esri line.</returns>
    private static JsonObject Line(CimStroke stroke, string where, List<string> losses)
    {
        string style = "esriSLSSolid";

        if (stroke.Dashes is { Length: > 0 } template)
        {
            // <b>Named back where the name exists, and reported where it does not.</b> Esri's
            // line styles are a fixed handful and a dash template is an arbitrary sequence, so
            // most templates have no name and the honest answer is *dashed, but not this
            // dashed*.
            style = template switch
            {
                [6, 3] => "esriSLSDash",
                [1, 3] => "esriSLSDot",
                [6, 3, 1, 3] => "esriSLSDashDot",
                [6, 3, 1, 3, 1, 3] => "esriSLSDashDotDot",
                _ => "esriSLSDash",
            };

            if (style == "esriSLSDash" && template is not [6, 3])
            {
                losses.Add(
                    $"The line at {where} is dashed on a pattern of "
                    + $"[{string.Join(", ", template)}]. Esri's line styles are a fixed set of "
                    + "names, so this face publishes `esriSLSDash` and the exact pattern is "
                    + "drawn by this server and by the tile style only.");
            }
        }

        return new JsonObject
        {
            ["type"] = "esriSLS",
            ["style"] = style,
            ["color"] = Esri(stroke.Colour),
            ["width"] = Num(stroke.Width),
        };
    }

    /// <summary>A colour as Esri writes one: four channels, all 0-255.</summary>
    /// <param name="colour">The colour.</param>
    /// <returns>The array.</returns>
    private static JsonArray Esri(Rgba colour) =>
        new(Num(colour.R), Num(colour.G), Num(colour.B), Num(colour.A));

    /// <summary>Reports a symbol style this server draws as if it were the plain one.</summary>
    /// <param name="symbol">The symbol.</param>
    /// <param name="plain">The style that needs no comment.</param>
    /// <param name="where">Where it sits.</param>
    /// <param name="losses">Collects what could not be carried.</param>
    private static void Style(
        JsonObject symbol, string plain, string where, List<string> losses)
    {
        if (Text(symbol["style"]) is { Length: > 0 } style && style != plain)
        {
            losses.Add(
                $"The symbol at {where} has style `{style}`, and was converted to `{plain}`. A "
                + "hatch or a picture fill needs a sprite image, and this server has no sprite "
                + "library (ADR-027 condition 5), so the shape is drawn as a flat colour.");
        }
    }

    /// <summary>An Esri colour array, whose alpha is 0–255.</summary>
    /// <param name="node">The colour.</param>
    /// <returns>The colour, opaque grey when it cannot be read.</returns>
    private static Rgba Colour(JsonNode? node)
    {
        if (node is not JsonArray array || array.Count < 3)
        {
            return new Rgba(136, 136, 136, 255);
        }

        byte At(int i) =>
            (byte)Math.Clamp(
                Math.Round(Number(array[i]) ?? 0, MidpointRounding.AwayFromZero), 0, 255);

        return new Rgba(At(0), At(1), At(2), array.Count > 3 ? At(3) : (byte)255);
    }

    /// <summary>
    /// A number that reads back as whatever type asks for it.
    /// </summary>
    /// <remarks>
    /// <b>Not <c>JsonValue.Create</c>, and the difference is a whole class of defect.</b> A
    /// <c>JsonValue</c> created from an <c>int</c> is a <c>JsonValue&lt;int&gt;</c> and refuses
    /// <c>GetValue&lt;double&gt;</c>; one created from a <c>double</c> refuses
    /// <c>GetValue&lt;int&gt;</c>. Both serialise identically, so the document on the wire looks
    /// right and every consumer that reads it in memory throws. Going through a
    /// <c>JsonElement</c> gives a value backed by the parser, which converts the way a document
    /// read from text does. Measured twice on 2026-09-03, in the round trip and in the Esri
    /// face.
    /// </remarks>
    /// <param name="value">The number.</param>
    /// <returns>The node.</returns>
    private static JsonValue Num(double value) =>
        JsonValue.Create(JsonSerializer.SerializeToElement(value))!;

    /// <summary>The objects of an array property.</summary>
    /// <param name="node">The property.</param>
    /// <returns>Its objects.</returns>
    private static IEnumerable<JsonObject> Objects(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];

    /// <summary>A string property, or null.</summary>
    /// <param name="node">The property.</param>
    /// <returns>Its text.</returns>
    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>A number property, or null.</summary>
    /// <param name="node">The property.</param>
    /// <returns>Its value.</returns>
    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        // <b>Asked in several types, because a `JsonValue` remembers the one it was made
        // with.</b> A number that came from `JsonNode.Parse` is backed by a `JsonElement` and
        // answers to `double`; one this server built with `JsonValue.Create(12)` is a
        // `JsonValue<int>` and does not. Measured 2026-09-03: every colour survived a document
        // read from text and every colour came back opaque grey through a document built in
        // memory, which is exactly the round trip a `PUT` performs.
        if (value.TryGetValue(out double asDouble))
        {
            return asDouble;
        }

        if (value.TryGetValue(out int asInt))
        {
            return asInt;
        }

        if (value.TryGetValue(out long asLong))
        {
            return asLong;
        }

        if (value.TryGetValue(out byte asByte))
        {
            return asByte;
        }

        return value.TryGetValue(out decimal asDecimal) ? (double)asDecimal : null;
    }

    /// <summary>Unused for now; kept so the two directions read side by side.</summary>
    /// <param name="points">A CIM measurement.</param>
    /// <returns>The same in pixels.</returns>
    internal static double Pixels(double points) => points / PointsPerPixel;
}

/// <summary>A CIM renderer built from another vocabulary, and what was lost reaching it.</summary>
/// <param name="Renderer">The renderer to store.</param>
/// <param name="Losses">One sentence per thing that did not survive.</param>
public sealed record CimWrite(JsonObject Renderer, IReadOnlyList<string> Losses);
