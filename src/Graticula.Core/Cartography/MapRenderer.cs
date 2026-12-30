using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Cartography;

/// <summary>
/// Draws features onto a canvas, using a compiled style.
/// </summary>
/// <remarks>
/// <para>
/// <b>The Tier 1 half of rendering.</b> It decides what each feature looks like,
/// where every coordinate lands and which labels survive; it never decides how a
/// polygon is filled. Everything it touches is a type this repository owns, which is
/// what lets <see cref="IMapCanvas"/> have more than one implementation and what
/// keeps [build-vs-adopt-policy.md](../../../docs/build-vs-adopt-policy.md) §4's
/// rule checkable rather than aspirational.
/// </para>
/// <para>
/// <b>Buffers are reused across features and across layers.</b> One
/// <see cref="PixelPath"/>, one attribute view, one label placer, for the whole
/// image. [ADR-004](../../../docs/adr/ADR-004-rendering-engine.md) §0's objection to
/// rendering is an allocation measurement, and a renderer that allocated per feature
/// would prove it right on its first map.
/// </para>
/// <para>
/// <b>Labels are collected during the geometry pass and drawn after all of it.</b>
/// A label painted when its own feature is drawn ends up under whatever is drawn
/// next, which on any map with more than one layer is most of the names.
/// </para>
/// </remarks>
public sealed class MapRenderer
{
    private readonly IMapCanvas _canvas;
    private readonly PixelTransform _transform;
    private readonly PixelPath _path = new();
    private readonly LabelPlacer _labels = new();
    private readonly FeatureAttributes _attributes = new();
    private readonly Dictionary<PlanLayer.Heat, HeatField> _heat = [];
    private readonly PixelPath _wedge = new();
    private readonly double _zoom;

    /// <summary>Opens a renderer over a canvas.</summary>
    /// <param name="canvas">Where to draw.</param>
    /// <param name="transform">Map units to pixels.</param>
    /// <param name="geographic">Whether the CRS measures in degrees.</param>
    public MapRenderer(IMapCanvas canvas, PixelTransform transform, bool geographic)
    {
        ArgumentNullException.ThrowIfNull(canvas);

        _canvas = canvas;
        _transform = transform;
        _zoom = MapScale.Zoom(transform.UnitsPerPixel, geographic);
    }

    /// <summary>The zoom this map's resolution corresponds to.</summary>
    public double Zoom => _zoom;

    /// <summary>How many features have been drawn.</summary>
    public int Drawn { get; private set; }

    /// <summary>Paints the background.</summary>
    /// <param name="colour">The colour, which may be transparent.</param>
    public void Clear(Rgba colour) => _canvas.Clear(colour);

    /// <summary>
    /// Draws one layer's features.
    /// </summary>
    /// <remarks>
    /// <b>Feature-major, not layer-major, within a layer's style.</b> Each feature is
    /// converted to pixels once and then painted by every style layer that applies to
    /// it. Iterating the style outermost would re-project every coordinate once per
    /// style layer, which on a two-layer style doubles the arithmetic of the whole
    /// map to no effect on the image.
    /// </remarks>
    /// <param name="plan">The compiled style.</param>
    /// <param name="features">The features, already in the image's CRS.</param>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    public void Draw(SymbologyPlan plan, IEnumerable<Feature> features)
    {
        ArgumentNullException.ThrowIfNull(features);

        Pass pass = Begin(plan);

        foreach (Feature feature in features)
        {
            pass.Draw(feature);
        }
    }

    /// <summary>
    /// Opens a pass over one layer, so the caller can feed it features as they arrive.
    /// </summary>
    /// <remarks>
    /// <b>Because the features arrive asynchronously and materialising them does not
    /// scale.</b> A provider streams rows; collecting a whole layer's extent into a
    /// list before drawing any of it holds every geometry in the map at once, which
    /// on a dense extent is the largest allocation in the request and is exactly what
    /// [ADR-004](../../../docs/adr/ADR-004-rendering-engine.md) §0 warned about.
    /// Tier 1 stays synchronous and the iteration stays with whoever owns the reader.
    /// </remarks>
    /// <param name="plan">The compiled style.</param>
    /// <returns>The pass.</returns>
    public Pass Begin(SymbologyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        List<PlanLayer> applicable = [];

        foreach (PlanLayer layer in plan.Layers)
        {
            if (layer.DrawsAt(_zoom))
            {
                applicable.Add(layer);
            }
        }

        return new Pass(this, applicable);
    }

    /// <summary>One layer being drawn, feature by feature.</summary>
    /// <remarks>
    /// The applicable style layers are resolved once when the pass opens rather than
    /// once per feature, which on a style with a zoom range is a comparison per
    /// feature per layer saved for nothing given up.
    /// </remarks>
    public sealed class Pass
    {
        private readonly MapRenderer _renderer;
        private readonly List<PlanLayer> _layers;

        internal Pass(MapRenderer renderer, List<PlanLayer> layers)
        {
            _renderer = renderer;
            _layers = layers;
        }

        /// <summary>Whether this pass would draw anything at all.</summary>
        public bool DrawsNothing => _layers.Count == 0;

        /// <summary>Draws one feature.</summary>
        /// <param name="feature">The feature, already in the image's CRS.</param>
        public void Draw(Feature feature)
        {
            ArgumentNullException.ThrowIfNull(feature);

            if (_layers.Count == 0 || feature.Geometry is not { IsEmpty: false } geometry)
            {
                return;
            }

            _renderer._attributes.Current = feature;

            StyleExpression.Context context = new(_renderer._attributes, _renderer._zoom);

            bool painted = false;
            _renderer._reach = 0;

            foreach (PlanLayer layer in _layers)
            {
                painted |= _renderer.Apply(layer, geometry, context);
            }

            if (painted)
            {
                _renderer.Drawn++;
            }
        }
    }

    /// <summary>Adds one feature's points to its layer's density surface.</summary>
    /// <remarks>
    /// <b>Every point of the geometry, not one per feature.</b> A multipoint of forty stations is
    /// forty contributions; treating it as one would make a heat map of features rather than of
    /// what they are made of, which is not what anybody counting incidents means. Lines and
    /// polygons contribute nothing: a density of areas is a different statistic and this renderer
    /// does not compute it.
    /// </remarks>
    private bool Accumulate(
        PlanLayer.Heat layer, Geometry geometry, in StyleExpression.Context context)
    {
        double radius = layer.RadiusOf(context);
        double weight = layer.WeightOf(context);

        if (radius <= 0 || weight == 0)
        {
            return false;
        }

        _heat.TryGetValue(layer, out HeatField? field);

        if (field is null)
        {
            field = new HeatField(_canvas.Width, _canvas.Height);
            _heat[layer] = field;
        }

        switch (geometry)
        {
            case Graticula.Geometries.Point point:
                field.Add(_transform.X(point.X), _transform.Y(point.Y), radius, weight);

                return true;

            case MultiPoint many:
                foreach (Graticula.Geometries.Point one in many.Parts)
                {
                    field.Add(_transform.X(one.X), _transform.Y(one.Y), radius, weight);
                }

                return many.Parts.Count > 0;

            default:
                return false;
        }
    }

    /// <summary>Scatters one feature's dots and draws the ones that land in the picture.</summary>
    /// <remarks>
    /// <para>
    /// <b>Scattered in the feature's own coordinates, then clipped.</b> A district straddling
    /// two tiles scatters over its whole area and each tile draws the dots that fall in it; the
    /// alternative — scattering into the visible part — puts the district's whole count into
    /// each half and doubles the density along every seam. <see cref="DotScatter"/> carries the
    /// argument.
    /// </para>
    /// <para>
    /// <b>Fields are drawn in order and the last one is on top.</b> That is the order the
    /// document lists them in, and it matters: on a crowded polygon the last field's dots are
    /// the ones a reader sees most of. Shuffling them together would be a different and arguably
    /// better map, and it would not be the one the document describes.
    /// </para>
    /// </remarks>
    private bool Scatter(
        PlanLayer.Dots layer, Geometry geometry, in StyleExpression.Context context)
    {
        if (layer.DotValue <= 0 || layer.DotSize <= 0)
        {
            return false;
        }

        bool drew = false;

        for (int i = 0; i < layer.Counted.Count; i++)
        {
            double value = StyleExpression.AsNumber(
                _attributes[layer.Counted[i]]) ?? 0;

            int dots = (int)Math.Round(value / layer.DotValue);

            if (dots <= 0)
            {
                continue;
            }

            // <b>The field's index is part of the seed.</b> Without it every field scatters into
            // exactly the same places and the last one drawn hides all the others, which reads
            // as a map of one variable.
            ulong seed = DotScatter.SeedFor(
                layer.Seed + i,
                _attributes.Current?.Id);

            MapSymbol.Marker mark = new(
                layer.Colours[i], layer.DotSize, Rgba.Transparent, 0);

            foreach ((double x, double y) in DotScatter.Inside(geometry, dots, seed))
            {
                double px = _transform.X(x);
                double py = _transform.Y(y);

                if (px < -layer.DotSize || py < -layer.DotSize
                    || px > _canvas.Width + layer.DotSize
                    || py > _canvas.Height + layer.DotSize)
                {
                    continue;
                }

                _canvas.DrawMarker(px, py, mark);
                drew = true;
            }
        }

        return drew;
    }

    /// <summary>Draws one feature's chart at its own point.</summary>
    /// <remarks>
    /// <para>
    /// <b>At the label point, which is the point a label would take.</b> A polygon's centroid can
    /// fall outside it — a crescent, a horseshoe — and a chart floating off its own district is
    /// worse than one slightly off centre. <see cref="GeometryMeasures.LabelPoint"/> already
    /// solves that problem for text and its answer is the right one here.
    /// </para>
    /// <para>
    /// <b>The base symbol is drawn first and only for an area.</b> It is the polygon's own fill,
    /// under the chart; on a point layer there is no area to fill and drawing one would invent a
    /// shape the data does not have.
    /// </para>
    /// </remarks>
    private bool Chart(
        PlanLayer.Pie layer, Geometry geometry, in StyleExpression.Context context)
    {
        double[] values = new double[layer.Sliced.Count];
        double total = 0;

        for (int i = 0; i < values.Length; i++)
        {
            double value = StyleExpression.AsNumber(_attributes[layer.Sliced[i]]) ?? 0;

            values[i] = value > 0 ? value : 0;
            total += values[i];
        }

        if (total <= 0)
        {
            return false;
        }

        if (layer.Under is { } under && (Rings(geometry) || Lines(geometry)))
        {
            _canvas.FillArea(_path, under);
        }

        if (GeometryMeasures.LabelPoint(geometry) is not { } anchor)
        {
            return false;
        }

        double diameter = layer.SmallestValue > 0
            ? PieSlices.SizeFor(total, layer.SmallestValue, layer.Size, layer.Flannery)
            : layer.Size;

        IReadOnlyList<int> figures = PieSlices.Wedges(
            _path, values, _transform.X(anchor.X), _transform.Y(anchor.Y), diameter / 2);

        bool drew = false;

        // <b>One fill per wedge, so each carries its own colour.</b> `FillArea` paints every
        // figure of the path in one colour, so the path is walked once per slice with only that
        // slice's figure in it. A pie of six fields is six calls, which is the price of six
        // colours.
        for (int i = 0; i < figures.Count; i++)
        {
            if (figures[i] < 0)
            {
                continue;
            }

            _wedge.Reset();
            _wedge.Begin(closed: true);

            PixelPath.Figure figure = _path.Figures[figures[i]];

            for (int at = figure.Start; at < figure.Start + figure.Count; at++)
            {
                _wedge.Add(
                    _path.Coordinates[at * 2],
                    _path.Coordinates[(at * 2) + 1]);
            }

            _wedge.End();

            _canvas.FillArea(_wedge, new MapSymbol.Area(layer.Colours[i], Rgba.Transparent, 0));

            drew = true;
        }

        return drew;
    }

    /// <summary>
    /// Composites every density surface this pass accumulated, and says how many it drew.
    /// </summary>
    /// <remarks>
    /// <b>Before the labels, and that is the only order that works.</b> A surface covers the
    /// whole image, so compositing it after the labels would paint over them; compositing it
    /// before means the labels sit on the map they describe. It is called from
    /// <see cref="FinishLabels"/> calls it, so a caller that draws labels gets the surface
    /// without asking. <b>Not every caller draws labels</b>: the thumbnail and preview path
    /// deliberately skips them — text at a hundred pixels across is a smear — and that path
    /// previewed a heat map as a fully transparent image while every unit test passed, because
    /// the comment here used to claim every caller called `FinishLabels`. It calls this one now.
    /// </remarks>
    /// <returns>How many surfaces were painted.</returns>
    public int FinishHeat()
    {
        int painted = 0;

        foreach ((PlanLayer.Heat layer, HeatField field) in _heat)
        {
            if (field.IsEmpty)
            {
                continue;
            }

            field.Paint(_canvas, layer.Ramp, layer.Ceiling, layer.Opacity);
            painted++;
        }

        _heat.Clear();

        return painted;
    }

    /// <summary>Draws the labels that fit, and returns how many did.</summary>
    /// <remarks>
    /// Called once, after every layer of the map. Labels from a layer drawn early
    /// compete with labels from a layer drawn late on equal terms except for order,
    /// which is what draw order means on a map.
    /// </remarks>
    /// <returns>How many labels were drawn.</returns>
    public int FinishLabels()
    {
        FinishHeat();

        return _labels.Draw(_canvas);
    }

    /// <summary>How far this feature's marker reaches from its point, in pixels. Its label is the last thing applied.</summary>
    private double _reach;

    private bool Apply(PlanLayer layer, Geometry geometry, in StyleExpression.Context context)
    {
        // <b>Before `Resolve`, because a heat layer has nothing to resolve.</b> A pixel's colour
        // in a density surface depends on every point near it, so there is no per-feature symbol
        // to return; the feature is added to a buffer and the surface is composited when the
        // features run out. ADR-052 §3.14.
        if (layer is PlanLayer.Heat heat)
        {
            return Accumulate(heat, geometry, context);
        }

        if (layer is PlanLayer.Dots dots)
        {
            return Scatter(dots, geometry, context);
        }

        if (layer is PlanLayer.Pie pie)
        {
            return Chart(pie, geometry, context);
        }

        if (layer.Resolve(context) is not { } symbol)
        {
            return false;
        }

        switch (symbol)
        {
            case MapSymbol.Area area:
                if (!Rings(geometry))
                {
                    return false;
                }

                _canvas.FillArea(_path, area);
                return true;

            case MapSymbol.Stroke stroke:
                // A line layer over a polygon strokes its rings, which is what a
                // MapLibre style means by putting one there and is how an outline
                // wider than a hairline is expressed at all.
                if (!Lines(geometry) && !Rings(geometry))
                {
                    return false;
                }

                _canvas.StrokeLine(_path, stroke);
                return true;

            case MapSymbol.Marker marker:
                _reach = Math.Max(_reach, marker.Radius + (marker.OutlineWidth / 2));
                return Markers(geometry, marker);

            case MapSymbol.Picture picture:
                _reach = Math.Max(_reach, Math.Max(picture.Width, picture.Height) / 2);
                return Pictures(geometry, picture);

            case MapSymbol.Label label:
                return Label(layer, geometry, label, context);

            default:
                throw new RenderException(
                    $"A style resolved to {symbol.GetType().Name}, which this renderer has no case "
                    + "for. Every MapSymbol needs one here; a new kind without one draws nothing "
                    + "and reports success.");
        }
    }

    private bool Label(
        PlanLayer layer, Geometry geometry, MapSymbol.Label symbol,
        in StyleExpression.Context context)
    {
        // <b>An empty label is no label</b> — V-64, the fourth ArcGIS review. The canvas refuses to measure
        // nothing, and a feature whose label field held an empty string would have failed the whole drawing.
        if (layer is not PlanLayer.Text text || text.TextOf(context) is not { Length: > 0 } content)
        {
            return false;
        }

        if (Anchor(geometry) is not { } anchor)
        {
            return false;
        }

        _labels.Offer(new LabelCandidate(
            content,
            symbol,
            _transform.X(anchor.X) + (text.Offset.Across * symbol.Size),
            _transform.Y(anchor.Y) + (text.Offset.Down * symbol.Size))
        {
            Side = text.Side,
            Clearance = text.ClearsMarker ? _reach : 0,
        });

        return true;
    }

    /// <summary>
    /// Where a feature's name goes: at a point, halfway along the longest line, inside the largest area — ADR-392.
    /// </summary>
    /// <remarks>
    /// Only the area had a place until 2026-12-29, so a point's or a line's name was read from the style and never drawn.
    /// </remarks>
    private static Graticula.Geometries.Point? Anchor(Geometry geometry)
    {
        switch (geometry)
        {
            case Graticula.Geometries.Point point:
                return point;

            case MultiPoint { Parts: [{ } first, ..] }:
                return first;

            case LineString line:
                return GeometryMeasures.Halfway(line);

            case MultiLineString { Parts.Count: > 0 } lines:
                return GeometryMeasures.Halfway(lines.Parts.MaxBy(GeometryMeasures.Length)!);

            default:
                return GeometryMeasures.LabelPoint(geometry);
        }
    }

    private bool Markers(Geometry geometry, MapSymbol.Marker symbol)
    {
        switch (geometry)
        {
            case Graticula.Geometries.Point point:
                _canvas.DrawMarker(_transform.X(point.X), _transform.Y(point.Y), symbol);
                return true;

            case MultiPoint many:
                foreach (Graticula.Geometries.Point part in many.Parts)
                {
                    _canvas.DrawMarker(_transform.X(part.X), _transform.Y(part.Y), symbol);
                }

                return many.Parts.Count > 0;

            default:
                // A marker style over a polygon draws at its label point, which is
                // what somebody styling a mixed layer means. Silently drawing
                // nothing would look like missing data.
                if (GeometryMeasures.LabelPoint(geometry) is { } anchor)
                {
                    _canvas.DrawMarker(_transform.X(anchor.X), _transform.Y(anchor.Y), symbol);
                    return true;
                }

                return false;
        }
    }

    /// <summary>Draws a picture at each point of a geometry — ADR-099.</summary>
    /// <remarks>
    /// <b>The same places a circle marker takes</b>: every part of a multipoint, and the label point of
    /// a line or an area, so a picture renderer over a mixed layer draws where a marker renderer would.
    /// </remarks>
    private bool Pictures(Geometry geometry, MapSymbol.Picture symbol)
    {
        switch (geometry)
        {
            case Graticula.Geometries.Point point:
                _canvas.DrawPicture(_transform.X(point.X), _transform.Y(point.Y), symbol);
                return true;

            case MultiPoint many:
                foreach (Graticula.Geometries.Point part in many.Parts)
                {
                    _canvas.DrawPicture(_transform.X(part.X), _transform.Y(part.Y), symbol);
                }

                return many.Parts.Count > 0;

            default:
                if (GeometryMeasures.LabelPoint(geometry) is { } anchor)
                {
                    _canvas.DrawPicture(_transform.X(anchor.X), _transform.Y(anchor.Y), symbol);
                    return true;
                }

                return false;
        }
    }

    /// <summary>Fills the path with a geometry's rings, closed.</summary>
    private bool Rings(Geometry geometry)
    {
        _path.Reset();

        switch (geometry)
        {
            case Polygon polygon:
                AddPolygon(polygon);
                break;

            case MultiPolygon many:
                foreach (Polygon part in many.Parts)
                {
                    AddPolygon(part);
                }

                break;

            default:
                return false;
        }

        _path.End();
        return !_path.IsEmpty;
    }

    /// <summary>Fills the path with a geometry's lines, open.</summary>
    private bool Lines(Geometry geometry)
    {
        _path.Reset();

        switch (geometry)
        {
            case LineString line:
                AddFigure(line.Coordinates, closed: false);
                break;

            case MultiLineString many:
                foreach (LineString part in many.Parts)
                {
                    AddFigure(part.Coordinates, closed: false);
                }

                break;

            default:
                return false;
        }

        _path.End();
        return !_path.IsEmpty;
    }

    private void AddPolygon(Polygon polygon)
    {
        AddFigure(polygon.Shell.Coordinates, closed: true);

        foreach (LinearRing hole in polygon.Holes)
        {
            AddFigure(hole.Coordinates, closed: true);
        }
    }

    private void AddFigure(XySequence coordinates, bool closed)
    {
        if (coordinates.Count == 0)
        {
            return;
        }

        _path.Begin(closed);

        for (int i = 0; i < coordinates.Count; i++)
        {
            _path.Add(_transform.X(coordinates.X(i)), _transform.Y(coordinates.Y(i)));
        }
    }

    /// <summary>
    /// One feature's attributes, by name, without building a dictionary per feature.
    /// </summary>
    /// <remarks>
    /// <b>A view, reused.</b> <see cref="Feature"/> already resolves a name against
    /// its schema; copying that into a fresh dictionary for every feature of every
    /// map would allocate once per feature for no information gained.
    /// </remarks>
    private sealed class FeatureAttributes : IReadOnlyDictionary<string, object?>
    {
        /// <summary>The feature being drawn.</summary>
        public Feature? Current { get; set; }

        /// <inheritdoc/>
        public IEnumerable<string> Keys => Current?.Schema.Names ?? [];

        /// <inheritdoc/>
        public IEnumerable<object?> Values
        {
            get
            {
                foreach (string name in Keys)
                {
                    yield return Current?[name];
                }
            }
        }

        /// <inheritdoc/>
        public int Count => Current?.Schema.Names.Count ?? 0;

        /// <inheritdoc/>
        public object? this[string key] =>
            TryGetValue(key, out object? value)
                ? value
                : throw new KeyNotFoundException($"No attribute '{key}'.");

        /// <inheritdoc/>
        public bool ContainsKey(string key) => TryGetValue(key, out _);

        /// <inheritdoc/>
        public bool TryGetValue(string key, out object? value)
        {
            value = null;

            if (Current is null)
            {
                return false;
            }

            try
            {
                value = Current[key];
                return true;
            }
            catch (KeyNotFoundException)
            {
                // A style naming a column the layer does not have is a real case —
                // one style over two layers, or a column since renamed — and it
                // resolves to null rather than failing the map.
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <inheritdoc/>
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            foreach (string name in Keys)
            {
                yield return new KeyValuePair<string, object?>(name, Current?[name]);
            }
        }

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
