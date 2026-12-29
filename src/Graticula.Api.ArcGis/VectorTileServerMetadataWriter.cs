using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Graticula.Cartography;
using Graticula.Catalog;
using Graticula.Geometries;

namespace Graticula.Api.ArcGis;

/// <summary>
/// The documents an ArcGIS client reads before it asks for a single tile.
/// </summary>
/// <remarks>
/// <para>
/// <b>Written from the published REST specification only</b> (CLAUDE.md §5). The
/// field names, the <c>tile/{z}/{y}/{x}.pbf</c> template and the LOD table are
/// documented behaviour; nothing here reproduces Esri source or undocumented
/// internals.
/// </para>
/// <para>
/// <b>This is where a tile service is discovered or is invisible.</b> The
/// FeatureServer surface taught this lesson expensively: the query endpoint
/// worked perfectly and no client could find it, because <c>/rest/info</c>, the
/// catalogue and the service document did not exist. A tile endpoint with no
/// service document is the same failure with a different noun.
/// </para>
/// </remarks>
public static class VectorTileServerMetadataWriter
{
    /// <summary>Tile pixel size the LOD table is computed for.</summary>
    /// <remarks>
    /// <b>512, not 256.</b> Esri's own vector basemaps declare 512, and the LOD
    /// <c>scale</c> values follow from it. This does not change which tile covers
    /// what — the z/x/y grid is identical either way — it changes the scale a
    /// renderer associates with a level, so declaring 256 while serving the
    /// standard grid makes every label and line width come out at half size.
    /// </remarks>
    public const int TileSize = 512;

    /// <summary>Resolution in metres per pixel at level 0, for a 512-pixel tile.</summary>
    /// <remarks>The Web Mercator span, 40075016.6855785 m, divided by 512.</remarks>
    public const double Level0Resolution = 78271.51696402048;

    /// <summary>Scale denominator at level 0, for a 512-pixel tile at 96 dpi.</summary>
    public const double Level0Scale = 295828763.795777;

    /// <summary>Web Mercator half-extent in metres.</summary>
    public const double WorldExtent = 20037508.342788905;

    /// <summary>
    /// The VectorTileServer service document.
    /// </summary>
    /// <param name="serviceName">The service name.</param>
    /// <param name="sourceLayerNames">
    /// The layer names written inside each tile, one per layer in the service.
    /// A tile carries all of them, so a client reading this document knows which
    /// <c>source-layer</c> values to expect before it fetches one.
    /// </param>
    /// <param name="extent">The data's extent, or null when it is unknown.</param>
    /// <param name="maxZoom">Deepest level served.</param>
    /// <param name="srid">
    /// The reference <paramref name="extent"/> is expressed in — the layers' own,
    /// not the tile grid's. The grid is Web Mercator here; the data need not be. A service cut on
    /// another grid (ADR-096) is written by the overload that takes a scheme.
    /// </param>
    /// <param name="copyrightText">The service's credits — copyright and attribution — or null for none.</param>
    /// <returns>The document.</returns>
    /// <param name="range">The range the service draws in, or none — ADR-070.</param>
    public static object Service(
        string serviceName,
        IReadOnlyList<string> sourceLayerNames,
        Envelope? extent,
        int maxZoom,
        int srid,

        // ADR-070, on the end and optional: the range the whole service draws in — see the caller.
        Graticula.Cartography.VisibleScaleRange range = default,

        // Its owner's credits, which the SDK's attribution reads. On the end and optional, like the range.
        string? copyrightText = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentNullException.ThrowIfNull(sourceLayerNames);

        // <b>Refused rather than declared, and finding out why cost a working tile
        // layer.</b> On 2026-08-16 this writer was changed to declare whatever
        // reference the extent was in, on the reasoning that saying the truth beats
        // saying Web Mercator about degrees. That is right about honesty and wrong
        // about the format: a vector tile service's tiling scheme *is* Web Mercator,
        // and clients read `fullExtent` in the scheme's reference. Handed a document
        // whose extent said 4326 while `tileInfo` said 102100, the ArcGIS JS
        // VectorTileLayer read the metadata, the style and the sprites — and then
        // requested no tile at all, silently. Measured in the server log.
        //
        // So the extent must arrive already in Web Mercator, and a caller that has
        // not projected it is refused here instead of producing a document that
        // loads nothing. D-49.
        if (srid is not (3857 or 102100))
        {
            throw new ArgumentOutOfRangeException(
                nameof(srid),
                srid,
                "A vector tile service's extent must be in Web Mercator, because its tiling "
                + "scheme is. Project the layer's extent before writing the document — a "
                + "document whose fullExtent and tileInfo disagree makes a client fetch the "
                + "metadata and then no tiles.");
        }

        object full = ExtentOf(extent, srid);

        return new
        {
            currentVersion = FeatureServerMetadataWriter.CurrentVersion,
            name = serviceName,
            copyrightText = copyrightText ?? string.Empty,
            // V-63: the tile map is offered, and named where the ArcGIS JS API looks for it.
            capabilities = "TilesOnly,Tilemap",
            tileMap = "tilemap",
            type = "indexedVector",

            // Relative, so the service works behind a reverse proxy that mounts
            // it somewhere other than the root. An absolute URL built from the
            // request host is the classic way a service works in development and
            // returns unreachable links in production.
            tiles = new[] { "tile/{z}/{y}/{x}.pbf" },
            defaultStyles = "resources/styles",

            // Said explicitly rather than left out. exportTilesAllowed absent is
            // read by some clients as "unknown", and offering a bulk export we
            // do not implement produces a failure at the least convenient moment.
            exportTilesAllowed = false,
            initialExtent = full,
            fullExtent = full,
            minScale = range.MinScale,
            maxScale = range.MaxScale,
            maxzoom = maxZoom,
            tileInfo = TileInfo(maxZoom),
            // <b>No cacheInfo, deliberately.</b> The first version declared
            // storageFormat "compactV2", copied from what an Esri-published
            // service reports. We have no bundle cache — tiles are built per
            // request — so it was a claim about our storage that was simply
            // untrue, and the kind a client could reasonably act on. Describing
            // a capability we do not have is worse than describing none.
            resourceInfo = new
            {
                styleVersion = 8,

                // The tile bytes themselves are not gzipped. Declaring gzip while
                // sending raw bytes is the failure this field exists to prevent,
                // in the other direction. Since 2026-09-28 the response may be
                // brotli or gzip on the wire (ADR-068 §9), but that is HTTP
                // Content-Encoding, undone by the client's HTTP stack before a
                // renderer sees the bytes, so this still says "none".
                tileCompression = "none",
            },
        };
    }

    /// <summary>
    /// The VectorTileServer service document for a service cut on a tiling scheme — ADR-096.
    /// </summary>
    /// <param name="serviceName">The service name.</param>
    /// <param name="sourceLayerNames">The layer names written inside each tile.</param>
    /// <param name="extent">The data's extent <b>in the scheme's reference</b>, or null when it is unknown.</param>
    /// <param name="scheme">The grid the service is cut on.</param>
    /// <param name="range">The range the service draws in, or none — ADR-070.</param>
    /// <param name="copyrightText">The service's credits — copyright and attribution — or null for none.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// <para>
    /// <b>Web Mercator is the document above, unchanged</b> — the same call with the same numbers, so no
    /// Mercator service's document moves by a byte.
    /// </para>
    /// <para>
    /// <b>Any other scheme states itself in every place a client reads a reference.</b> D-49 is the lesson:
    /// a <c>fullExtent</c> in one reference and a <c>tileInfo</c> in another made the ArcGIS JS client read
    /// the metadata and request no tile. So the extent, the initial extent and the tile grid all carry the
    /// scheme's wkid, the origin is the scheme's top-left, and each level of detail is the scheme's own
    /// resolution and the scale that resolution makes at 96 dpi — which is how a client matches levels
    /// with a basemap in the same grid. <c>minLOD</c> and <c>maxLOD</c> name the level range, as a service
    /// published from ArcGIS Pro in a custom grid does. What a client does with it has not been watched
    /// yet (ADR-096 §6).
    /// </para>
    /// </remarks>
    public static object Service(
        string serviceName,
        IReadOnlyList<string> sourceLayerNames,
        Envelope? extent,
        Graticula.Tiles.VectorTileScheme scheme,
        Graticula.Cartography.VisibleScaleRange range = default,
        string? copyrightText = null)
    {
        ArgumentNullException.ThrowIfNull(scheme);

        if (scheme.IsWebMercator)
        {
            return Service(serviceName, sourceLayerNames, extent, scheme.MaxLevel, 3857, range, copyrightText);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentNullException.ThrowIfNull(sourceLayerNames);

        Envelope box = extent ?? scheme.Frame;
        object reference = new { wkid = scheme.Srid, latestWkid = scheme.Srid };

        object full = new
        {
            xmin = box.MinX,
            ymin = box.MinY,
            xmax = box.MaxX,
            ymax = box.MaxY,
            spatialReference = reference,
        };

        return new
        {
            currentVersion = FeatureServerMetadataWriter.CurrentVersion,
            name = serviceName,
            copyrightText = copyrightText ?? string.Empty,
            capabilities = "TilesOnly,Tilemap",
            tileMap = "tilemap",
            type = "indexedVector",
            tiles = new[] { "tile/{z}/{y}/{x}.pbf" },
            defaultStyles = "resources/styles",
            exportTilesAllowed = false,
            initialExtent = full,
            fullExtent = full,
            minScale = range.MinScale,
            maxScale = range.MaxScale,
            minLOD = 0,
            maxLOD = scheme.MaxLevel,
            maxzoom = scheme.MaxLevel,
            tileInfo = new
            {
                rows = TileSize,
                cols = TileSize,
                dpi = 96,
                format = "pbf",
                origin = new { x = scheme.OriginX, y = scheme.OriginY },
                spatialReference = reference,
                lods = Enumerable.Range(0, scheme.LevelCount).Select(level => new
                {
                    level,
                    resolution = scheme.Resolution(level),
                    scale = scheme.Scale(level),
                }).ToArray(),
            },
            resourceInfo = new
            {
                styleVersion = 8,
                tileCompression = "none",
            },
        };
    }

    /// <summary>
    /// The tiling scheme: origin, spatial reference and one entry per level.
    /// </summary>
    private static object TileInfo(int maxZoom) => new
    {
        rows = TileSize,
        cols = TileSize,
        dpi = 96,
        format = "pbf",

        // Top-left of the world, which is where XYZ row 0 begins. An origin at
        // the bottom-left is the TMS scheme and produces a map that is upside
        // down while looking entirely plausible.
        origin = new { x = -WorldExtent, y = WorldExtent },
        spatialReference = new { wkid = 102100, latestWkid = 3857 },
        lods = Enumerable.Range(0, maxZoom + 1).Select(level => new
        {
            level,
            resolution = Level0Resolution / Math.Pow(2, level),
            scale = Level0Scale / Math.Pow(2, level),
        }).ToArray(),
    };

    /// <summary>
    /// A Mapbox GL style, which is what <c>resources/styles/root.json</c> serves.
    /// </summary>
    /// <param name="sourceLayers">
    /// Each layer inside the tiles and what to draw it as, in draw order.
    /// </param>
    /// <returns>The style document.</returns>
    /// <remarks>
    /// <para>
    /// <b>A default style, and it is deliberately plain.</b> Cartography is a
    /// Tier 1 concern this project has not started, and a style document is the
    /// smallest possible placeholder that makes a service visible in a client
    /// rather than blank. Anything more decorative here would be an unrecorded
    /// cartographic decision.
    /// </para>
    /// <para>
    /// <b>The source URL is <c>../../</c></b> — two levels up from
    /// <c>resources/styles/root.json</c> is the service root, which is what the
    /// client re-reads to find the tile template. Getting this wrong yields a
    /// style that loads and a map that stays empty, with nothing in the console.
    /// </para>
    /// </remarks>
    /// <param name="fontStack">
    /// The font stack the server can actually serve, or null when it shipped
    /// without glyphs. It becomes the <c>glyphs</c> URL, and a style without one
    /// cannot draw a label at all — which is what this server did until
    /// 2026-08-15.
    /// </param>
    /// <param name="ranges">Each source layer's visible range, by name, or null — ADR-070.</param>
    /// <param name="level0Scale">The service's tiling scheme's level-zero scale, or null for Web Mercator — ADR-096.</param>
    /// <param name="name">
    /// The style's <c>name</c> — the service's, or null for none. <b>Added 2026-09-29, and what it fixes is
    /// not measured.</b> ArcGIS Pro names a vector tile service added by its URL "Vector Tile Layer" rather
    /// than after the service; the style specification Esri's style resource follows (Mapbox GL / MapLibre,
    /// version 8) defines <c>name</c> as the style's human-readable name, and the generated style had none.
    /// A probe of Pro 3.6 through <c>arcpy</c> on 2026-09-29 named Esri's own <c>World_Basemap_v2</c> the same
    /// way and ignored a style <c>name</c> too, so this is the documented field rather than Pro's source
    /// (INFERRED, D-285).
    /// </param>
    public static object Style(
        IReadOnlyList<(string Name, GeometryKind Geometry, string? Symbology)> sourceLayers,
        string? fontStack = null,

        // <b>ADR-070: each source layer's visible range, as style zooms.</b> On the end and optional.
        // A style layer's own zooms are narrowed to it, never widened: a symbol authored to start at
        // zoom 14 on a layer visible from 12 still starts at 14.
        IReadOnlyDictionary<string, Graticula.Cartography.VisibleScaleRange>? ranges = null,

        // <b>ADR-096: the level-zero scale of the service's tiling scheme</b>, or null for Web Mercator's.
        // A style's zoom counts the scheme's own levels, so a range narrows it against that scheme's scales.
        double? level0Scale = null,

        // On the end and optional, so every caller that names none writes the style it wrote before.
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(sourceLayers);

        Dictionary<string, object> style = new() { ["version"] = 8 };

        if (!string.IsNullOrWhiteSpace(name))
        {
            style["name"] = name;
        }

        style["sources"] = new Dictionary<string, object>
        {
            ["esri"] = new { type = "vector", url = "../../" },
        };

        // A dictionary rather than an anonymous type, because the style spec
        // spells it "source-layer" and a C# member cannot carry a hyphen.
        // The alternative is a naming policy on the serialiser, which would
        // then apply to every other document this assembly writes and rename
        // fields ArcGIS clients match exactly.
        //
        // A label needs glyphs, so a server without them publishes none (ADR-379): a client told of a text layer and
        // no `glyphs` refuses the whole style.
        object[] layers = [.. sourceLayers
            .SelectMany(source => Narrowed(
                StyleLayers(source),
                ranges is not null && ranges.TryGetValue(source.Name, out Graticula.Cartography.VisibleScaleRange r)
                    ? r
                    : default,
                level0Scale))
            .Where(layer => Lettered(layer, fontStack))];

        if (fontStack is { Length: > 0 })
        {
            // <b>{fontstack} and {range} are the client's placeholders, not
            // ours.</b> They are left in the URL literally; a client substitutes
            // the stack from each layer's text-font and the range it needs. The
            // default written here is the stack we have, so a style that names
            // nothing still resolves.
            style["glyphs"] = "../fonts/{fontstack}/{range}.pbf";
            style["sprite"] = "../sprites/sprite";
        }
        else if (layers.Any(DrawsAnIcon))
        {
            // <b>A picture marker needs the sprite whether or not the server has glyphs</b> — ADR-099.
            // The sheet is where its icon is, and a style naming an icon with no `sprite` draws nothing.
            style["sprite"] = "../sprites/sprite";
        }

        return Merge(style, new { layers });
    }

    /// <summary>Gives a text layer the server's own font stack, and says whether the layer can be published.</summary>
    private static bool Lettered(object layer, string? fontStack)
    {
        if (layer is not Dictionary<string, object> one
            || !one.TryGetValue("layout", out object? layout)
            || layout is not System.Text.Json.Nodes.JsonObject block
            || !block.ContainsKey("text-field"))
        {
            return true;
        }

        if (fontStack is not { Length: > 0 })
        {
            return false;
        }

        if (!block.ContainsKey("text-font"))
        {
            block["text-font"] = new System.Text.Json.Nodes.JsonArray(fontStack);
        }

        return true;
    }

    /// <summary>Whether a style layer draws an icon from the sprite sheet.</summary>
    /// <param name="layer">One of the layers <see cref="StyleLayers"/> built.</param>
    /// <returns>True for a `symbol` layer with an `icon-image`.</returns>
    private static bool DrawsAnIcon(object layer) =>
        layer is Dictionary<string, object> one
        && one.TryGetValue("layout", out object? layout)
        && layout is System.Text.Json.Nodes.JsonObject block
        && block.ContainsKey("icon-image");

    /// <summary>
    /// The style layers a stored symbology asks for, or null when there is none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every layer of the stack, not the one that matches the geometry.</b> This returned a
    /// single style layer until 2026-09-03 and dropped the rest, so a road authored as a casing
    /// under a fill drew correctly in WMS and in MapServer and arrived here as one line —
    /// measured on a two-layer polygon symbol whose outline vanished from the published style
    /// while both drawing faces painted it. A stack surviving to the map and not to the style is
    /// the drift ADR-033 §7's first condition exists to stop.
    /// </para>
    /// <para>
    /// <b>Derived, not parsed (ADR-052).</b> The stored document is a CIM renderer, so reading
    /// it here as a MapLibre style would find no `layers` array, answer null, and fall through
    /// to the generated appearance — a styled layer quietly reverting to its default colour on
    /// this face alone.
    /// </para>
    /// </remarks>
    /// <param name="sourceLayerName">The source layer these draw from.</param>
    /// <param name="geometryType">What it is made of.</param>
    /// <param name="symbology">The stored document, or null.</param>
    /// <returns>One style layer per symbol layer, bottom first, or null.</returns>
    private static List<object>? Authored(
        string sourceLayerName, GeometryKind geometryType, string? symbology)
    {
        if (string.IsNullOrWhiteSpace(symbology))
        {
            return null;
        }

        try
        {
            if (SymbologyConversion.ToStyle(symbology, sourceLayerName, geometryType).Style
                is not { } document
                || document["layers"] is not System.Text.Json.Nodes.JsonArray layers)
            {
                return null;
            }

            List<object> drawn = [];

            foreach (System.Text.Json.Nodes.JsonNode? node in layers)
            {
                if (node is not System.Text.Json.Nodes.JsonObject layer
                    || layer["type"]?.GetValue<string>() is not { Length: > 0 } kind)
                {
                    continue;
                }

                // <b>The id is the derivation's, which numbers the levels.</b> Two style layers
                // sharing one id is a style no client loads, and that is what naming them all
                // after the source layer would produce.
                Dictionary<string, object> one = new()
                {
                    ["id"] = layer["id"]?.GetValue<string>() is { Length: > 0 } given
                        ? given
                        : $"{sourceLayerName}-{drawn.Count}",
                    ["type"] = kind,
                    ["source"] = "esri",
                    ["source-layer"] = sourceLayerName,
                };

                foreach (string property in
                         new[] { "paint", "layout", "filter", "minzoom", "maxzoom" })
                {
                    if (layer[property] is { } value)
                    {
                        one[property] = value.DeepClone();
                    }
                }

                drawn.Add(one);
            }

            return drawn.Count == 0 ? null : drawn;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
        catch (SymbologyException)
        {
            // <b>A document this server cannot derive falls back to the generated appearance.</b>
            // The layer is still drawn and the admin page is where the refusal is explained; a
            // style service that answered 500 would take the whole map down for one layer.
            return null;
        }
    }

    /// <summary>Style layers with their zooms narrowed to a visible range — ADR-070.</summary>
    private static List<object> Narrowed(
        List<object> styleLayers, Graticula.Cartography.VisibleScaleRange range, double? level0Scale)
    {
        if (!range.IsLimited)
        {
            return styleLayers;
        }

        foreach (object layer in styleLayers)
        {
            if (layer is not Dictionary<string, object> one)
            {
                continue;
            }

            if ((level0Scale is { } minBase ? range.StyleMinZoomOn(minBase) : range.StyleMinZoom) is { } min)
            {
                one["minzoom"] = Math.Round(Math.Max(min, ZoomOf(one, "minzoom") ?? 0), 6);
            }

            if ((level0Scale is { } maxBase ? range.StyleMaxZoomOn(maxBase) : range.StyleMaxZoom) is { } max)
            {
                one["maxzoom"] = Math.Round(Math.Min(max, ZoomOf(one, "maxzoom") ?? 24), 6);
            }
        }

        return styleLayers;
    }

    private static double? ZoomOf(Dictionary<string, object> layer, string key) =>
        layer.TryGetValue(key, out object? value)
            ? value switch
            {
                System.Text.Json.Nodes.JsonNode node when node.GetValueKind() == System.Text.Json.JsonValueKind.Number
                    => node.GetValue<double>(),
                double d => d,
                int i => i,
                _ => null,
            }
            : null;

    private static Dictionary<string, object> Merge(
        Dictionary<string, object> head, object tail)
    {
        foreach (System.Reflection.PropertyInfo property in tail.GetType().GetProperties())
        {
            head[property.Name] = property.GetValue(tail)!;
        }

        return head;
    }

    /// <summary>
    /// One style layer, keyed and painted by its geometry.
    /// </summary>
    /// <remarks>
    /// <b>The colour comes from <see cref="GeneratedSymbology"/> now, and that is the whole
    /// of ADR-033 §5b on this face.</b> It used to be two constants — every line
    /// <c>#1f6f8b</c> and every fill <c>#8fb8cc</c> — so a map of six layers was six
    /// shades of the same blue, which is the complaint ADR-028 §2A wrote down and could
    /// not fix from here. The same call decides the feature service's `drawingInfo`, so
    /// the two faces agree by construction rather than by two people remembering.
    /// </remarks>
    private static List<object> StyleLayers(
        (string Name, GeometryKind Geometry, string? Symbology) source)
    {
        (string sourceLayerName, GeometryKind geometryType, string? symbology) = source;

        ArgumentException.ThrowIfNullOrWhiteSpace(sourceLayerName);

        // <b>The stored document wins, and this is the half of §5d that had to arrive
        // with the other one.</b> Deriving the feature face from a canonical document
        // while this face kept generating its own would have made the two disagree
        // about the same layer — which is exactly the drift §7's first condition was
        // written to prevent, arriving by the back door of a half-finished change.
        if (Authored(sourceLayerName, geometryType, symbology) is { Count: > 0 } authored)
        {
            return authored;
        }

        Appearance appearance = GeneratedSymbology.For(sourceLayerName, geometryType);

        Dictionary<string, object> paint = appearance.Kind switch
        {
            AppearanceKind.Marker => new()
            {
                ["circle-radius"] = appearance.Size,
                ["circle-color"] = appearance.Colour,
                ["circle-opacity"] = appearance.Opacity,
                ["circle-stroke-color"] = appearance.Outline!,
                ["circle-stroke-width"] = appearance.OutlineWidth,
            },
            AppearanceKind.Line => new()
            {
                ["line-color"] = appearance.Colour,
                ["line-width"] = appearance.Size,
                ["line-opacity"] = appearance.Opacity,
            },
            _ => new()
            {
                ["fill-color"] = appearance.Colour,
                ["fill-outline-color"] = appearance.Outline!,
                ["fill-opacity"] = appearance.Opacity,
            },
        };

        string type = appearance.Kind switch
        {
            AppearanceKind.Marker => "circle",
            AppearanceKind.Line => "line",
            _ => "fill",
        };

        return [new Dictionary<string, object>
        {
            ["id"] = sourceLayerName,
            ["type"] = type,
            ["source"] = "esri",
            ["source-layer"] = sourceLayerName,
            ["paint"] = paint,
        }];
    }

    /// <summary>An extent, or the whole world when the layer's is unknown.</summary>
    /// <remarks>
    /// <para>
    /// <b>Never omitted.</b> A client with no extent either shows the whole world
    /// or refuses to add the layer, and both look like the service is broken.
    /// <c>ST_EstimatedExtent</c> returns nothing for a table that has never been
    /// analysed, which is exactly the state a freshly loaded table is in.
    /// </para>
    /// <para>
    /// <b>It declares the reference the numbers are actually in, which
    /// <c>tileInfo</c> deliberately does not have to match.</b> The tile grid is
    /// Web Mercator by construction — z/x/y is defined on it — but the data's
    /// extent is whatever the layer is stored in. Until 2026-08-16 this stamped
    /// Web Mercator on both, so a layer stored in EPSG:4326 advertised
    /// <c>{24.7, 34.9, 45.6, 42.8}</c> as metres: a box a few tens of metres off
    /// West Africa, for data covering Turkey. A client that zooms to the declared
    /// extent went to the Gulf of Guinea, the tiles it then requested were empty,
    /// and the map looked broken with nothing in any log. The FeatureServer writer
    /// had this right all along — it declares the layer's own SRID beside its
    /// extent — which is why the same layer's <em>Map</em> worked and its
    /// <em>Tiles</em> did not. D-49.
    /// </para>
    /// </remarks>
    private static object ExtentOf(Envelope? extent, int srid)
    {
        _ = srid;   // Validated by the caller; kept so the requirement is in the signature.

        Envelope box = extent ?? new Envelope(-WorldExtent, -WorldExtent, WorldExtent, WorldExtent);

        return new
        {
            xmin = box.MinX,
            ymin = box.MinY,
            xmax = box.MaxX,
            ymax = box.MaxY,

            // 102100 is the ArcGIS well-known id for Web Mercator and clients match
            // on that spelling rather than on 3857.
            spatialReference = new { wkid = 102100, latestWkid = 3857 },
        };
    }
}
