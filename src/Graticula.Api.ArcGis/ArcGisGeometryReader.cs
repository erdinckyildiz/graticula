using System;
using System.Collections.Generic;
using System.Text.Json;
using Graticula.Geometries;

namespace Graticula.Api.ArcGis;

/// <summary>
/// Reads ArcGIS JSON geometry into our model.
/// </summary>
/// <remarks>
/// <para>
/// The inverse of <see cref="ArcGisGeometryWriter"/>, and the harder direction.
/// ADR-005 §3.3c: ArcGIS carries a polygon as a <b>flat bag of rings</b> with the
/// part structure encoded in winding order — clockwise is a shell, counter-clockwise
/// is a hole in the shell that precedes it. Our model has that structure
/// explicitly, so reading means <em>reconstructing</em> it, and reconstructing it
/// wrongly merges two polygons into one or turns a hole into an island.
/// </para>
/// <para>
/// <b>Errors are returned, never thrown.</b> <c>applyEdits</c> reports a result
/// per feature, so one unreadable geometry in a batch of five hundred must
/// produce one failure and four hundred and ninety-nine successes — not an
/// exception that loses the other results.
/// </para>
/// <para>
/// <b>Nothing here is lenient about losing data.</b> Z and M are refused rather
/// than dropped (ADR-008 §4.5a) on a filter and a geometry operation, and read whole on an edit
/// (<see cref="TryReadForEdit"/>, ADR-077 §10). A spatial reference that disagrees with the layer is
/// refused on a filter and, since 2026-09-15, carried to the writer to project on an edit
/// (<see cref="TryReadForEdit"/>, Q-153). Closing an unclosed ring adds the vertex the
/// format already implies and loses nothing.
/// </para>
/// </remarks>
public static class ArcGisGeometryReader
{
    /// <summary>Reads a geometry, or explains why it could not be read.</summary>
    /// <param name="json">The <c>geometry</c> member of an ArcGIS feature.</param>
    /// <param name="layerSrid">The layer's SRID, which the geometry must match.</param>
    /// <param name="geometry">The geometry, on success.</param>
    /// <param name="error">Why not, on failure.</param>
    public static bool TryRead(
        JsonElement json, int layerSrid, out Geometry? geometry, out string? error) =>
        TryRead(json, layerSrid, forEdit: false, out geometry, out _, out error);

    /// <summary>
    /// Reads a geometry sent to be stored — by <c>applyEdits</c> — which may be in another spatial
    /// reference and may wind its polygon rings the GeoJSON way.
    /// </summary>
    /// <param name="json">The <c>geometry</c> member of an ArcGIS feature.</param>
    /// <param name="layerSrid">The layer's SRID.</param>
    /// <param name="geometry">The geometry, on success.</param>
    /// <param name="sourceSrid">
    /// The reference the geometry declares, when it is not the layer's, for the writer to project from;
    /// null when it is the layer's or declares none.
    /// </param>
    /// <param name="error">Why not, on failure.</param>
    /// <returns>Whether it could be read.</returns>
    /// <remarks>
    /// <para>
    /// <b>Q-153, owner decision 2026-09-15: project and normalise on write.</b> A client declares its
    /// reference, so projecting it is not a side effect it cannot know about — and a form that sends 4326
    /// to a 3857 layer failed outright. A query filter still refuses a mismatched reference, because a
    /// filter projected in silence searches somewhere else; this overload is the edit's.
    /// </para>
    /// <para>
    /// <b>A polygon whose first ring is counter-clockwise is read the other way round</b>: counter-clockwise
    /// rings are shells and clockwise ones their holes, which is how GeoJSON winds a polygon and what a
    /// script building Esri JSON from it sends. The alternative was refusing it, and a hole before any shell
    /// has no other reading.
    /// </para>
    /// </remarks>
    public static bool TryReadForEdit(
        JsonElement json, int layerSrid, out Geometry? geometry, out int? sourceSrid, out string? error) =>
        TryRead(json, layerSrid, forEdit: true, out geometry, out sourceSrid, out error);

    private static bool TryRead(
        JsonElement json, int layerSrid, bool forEdit, out Geometry? geometry, out int? sourceSrid, out string? error)
    {
        geometry = null;
        sourceSrid = null;
        error = null;

        if (json.ValueKind != JsonValueKind.Object)
        {
            error = "The geometry must be a JSON object.";
            return false;
        }

        if (forEdit)
        {
            sourceSrid = DeclaredOther(json, layerSrid);
        }
        else if (!SpatialReferenceMatches(json, layerSrid, out error))
        {
            return false;
        }

        GeometryOrdinates declared =
            (Declares(json, "hasZ") ? GeometryOrdinates.Z : GeometryOrdinates.None)
            | (Declares(json, "hasM") ? GeometryOrdinates.M : GeometryOrdinates.None);

        // <b>Refused, not flattened — on a filter and a geometry operation.</b> Those read x and y, so
        // accepting a geometry that declares Z or M would silently discard an ordinate the client sent.
        // ADR-008 §4.5a states the rule for the read direction; this is the same rule on the way in.
        // <b>An edit reads them whole since ADR-077 §10</b>, and the writer decides whether the row can
        // hold what was sent.
        if (declared != GeometryOrdinates.None && !forEdit)
        {
            error =
                $"This geometry declares Z or M ordinates, and {Ordinates.TwoDimensional}. "
                + "Accepting it would silently discard them, so it is refused instead. Send the "
                + "geometry with x and y alone; there is no layer here that would keep the rest "
                + "(ADR-074).";
            return false;
        }

        if (json.TryGetProperty("rings", out JsonElement rings))
        {
            return TryReadPolygon(rings, forEdit, declared, out geometry, out error);
        }

        if (json.TryGetProperty("paths", out JsonElement paths))
        {
            return TryReadPaths(paths, declared, out geometry, out error);
        }

        if (json.TryGetProperty("points", out JsonElement points))
        {
            return TryReadMultipoint(points, declared, out geometry, out error);
        }

        if (json.TryGetProperty("x", out JsonElement x))
        {
            return TryReadPoint(x, json, forEdit, declared, out geometry, out error);
        }

        error =
            "The geometry has none of 'rings', 'paths', 'points' or 'x', so its type cannot be "
            + "determined. Envelopes are accepted as a query filter and are not a feature "
            + "geometry.";
        return false;
    }

    private static bool TryReadPoint(
        JsonElement x, JsonElement json, bool forEdit, GeometryOrdinates declared, out Geometry? geometry, out string? error)
    {
        geometry = null;
        error = null;

        // ArcGIS spells an empty point as a null x. It is a legitimate value —
        // a feature may exist with attributes and no location.
        if (x.ValueKind == JsonValueKind.Null)
        {
            geometry = Point.Empty;
            return true;
        }

        if (!json.TryGetProperty("y", out JsonElement y))
        {
            error = "A point has 'x' and no 'y'.";
            return false;
        }

        if (!TryNumber(x, out double xv) || !TryNumber(y, out double yv))
        {
            error = "A point's 'x' and 'y' must be numbers.";
            return false;
        }

        if (!forEdit)
        {
            geometry = new Point(xv, yv);
            return true;
        }

        // <b>A point says Z with a `z` member</b> — ArcGIS point JSON has no `hasZ` of its own, and a client
        // that sends one also sends `z`. Either is a declaration, and one without the other is refused
        // rather than read as half of it.
        if (!TryPointOrdinate(json, "z", GeometryOrdinates.Z, declared, out double? z, out error)
            || !TryPointOrdinate(json, "m", GeometryOrdinates.M, declared, out double? m, out error))
        {
            return false;
        }

        geometry = Point.Create(xv, yv, z, m);
        return true;
    }

    private static bool TryPointOrdinate(
        JsonElement json, string name, GeometryOrdinates which, GeometryOrdinates declared, out double? value, out string? error)
    {
        value = null;
        error = null;
        bool present = json.TryGetProperty(name, out JsonElement member) && member.ValueKind != JsonValueKind.Null;

        if (!present)
        {
            if ((declared & which) != 0 && which == GeometryOrdinates.M && json.TryGetProperty(name, out _))
            {
                value = double.NaN;
                return true;
            }

            if ((declared & which) != 0)
            {
                error = $"The point declares has{name.ToUpperInvariant()} and has no '{name}'.";
                return false;
            }

            return true;
        }

        if (!TryNumber(member, out double number))
        {
            error = $"A point's '{name}' must be a number.";
            return false;
        }

        value = number;
        return true;
    }

    private static bool TryReadMultipoint(
        JsonElement points, GeometryOrdinates declared, out Geometry? geometry, out string? error)
    {
        geometry = null;

        if (!TryReadPositions(points, declared, out List<Point>? parts, out error))
        {
            return false;
        }

        geometry = new MultiPoint(parts!);
        return true;
    }

    private static bool TryReadPaths(JsonElement paths, GeometryOrdinates declared, out Geometry? geometry, out string? error)
    {
        geometry = null;
        error = null;

        if (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() == 0)
        {
            error = "'paths' must be a non-empty array.";
            return false;
        }

        List<LineString> lines = [];

        foreach (JsonElement path in paths.EnumerateArray())
        {
            if (!TryReadSequence(path, minimum: 2, declared, out XySequence coordinates, out error))
            {
                return false;
            }

            lines.Add(new LineString(coordinates));
        }

        // One path is a LineString, several a MultiLineString. ArcGIS calls both
        // a Polyline; the distinction is ours and is what ADR-005 §3.3c warns
        // must not be lost on the way back out.
        geometry = lines.Count == 1 ? lines[0] : new MultiLineString(lines);
        return true;
    }

    /// <summary>
    /// Rebuilds shells and holes from a flat ring list, using winding.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The rule: clockwise starts a new polygon, counter-clockwise is a hole
    /// in the one before it.</b> That is what ArcGIS means, and it is why a
    /// polygon and its reversal are different geometries here rather than the
    /// same one drawn backwards.
    /// </para>
    /// <para>
    /// <b>A hole before any shell is refused</b> rather than promoted to a
    /// shell. It is a genuinely malformed geometry — a hole belongs to
    /// something — and guessing would produce a feature the client did not send.
    /// </para>
    /// </remarks>
    private static bool TryReadPolygon(
        JsonElement rings, bool shellsMayBeCounterClockwise, GeometryOrdinates declared, out Geometry? geometry, out string? error)
    {
        geometry = null;
        error = null;

        if (rings.ValueKind != JsonValueKind.Array || rings.GetArrayLength() == 0)
        {
            error = "'rings' must be a non-empty array.";
            return false;
        }

        List<(LinearRing Shell, List<LinearRing> Holes)> polygons = [];

        // Which winding is a shell: ArcGIS's clockwise, unless an edit's first ring says otherwise (Q-153).
        bool? shellIsCounterClockwise = shellsMayBeCounterClockwise ? null : false;

        foreach (JsonElement ring in rings.EnumerateArray())
        {
            if (!TryReadSequence(ring, minimum: 4, declared, out XySequence coordinates, out error))
            {
                return false;
            }

            LinearRing linear = new(Close(coordinates));
            shellIsCounterClockwise ??= linear.IsCounterClockwise;

            if (linear.IsCounterClockwise == shellIsCounterClockwise)
            {
                polygons.Add((linear, []));
                continue;
            }

            if (polygons.Count == 0)
            {
                error =
                    "The first ring is counter-clockwise, which ArcGIS reads as a hole — and a "
                    + "hole cannot come before the shell it belongs to. Order the rings shell "
                    + "first, clockwise, with its holes after it.";
                return false;
            }

            polygons[^1].Holes.Add(linear);
        }

        geometry = polygons.Count == 1
            ? new Polygon(polygons[0].Shell, polygons[0].Holes)
            : new MultiPolygon([.. polygons.ConvertAll(p => new Polygon(p.Shell, p.Holes))]);

        return true;
    }

    /// <summary>
    /// Closes a ring whose last position is not its first.
    /// </summary>
    /// <remarks>
    /// The one leniency in this reader, and it is safe because it is not a
    /// guess: a ring is closed by definition, so the missing vertex is already
    /// implied by the format. Real clients do send unclosed rings, and refusing
    /// them would fail an edit for a reason the user cannot act on.
    /// </remarks>
    private static XySequence Close(XySequence coordinates)
    {
        ReadOnlySpan<double> xy = coordinates.AsSpan();

        if (xy.Length >= 4 && xy[0] == xy[^2] && xy[1] == xy[^1])
        {
            return coordinates;
        }

        double[] closed = new double[xy.Length + 2];
        xy.CopyTo(closed);
        closed[^2] = xy[0];
        closed[^1] = xy[1];

        // The implied vertex is the first one, so it carries the first one's Z and M.
        return XySequence.Wrap(
            closed,
            coordinates.HasZ ? [.. coordinates.ZSpan(), coordinates.Z(0)] : null,
            coordinates.HasM ? [.. coordinates.MSpan(), coordinates.M(0)] : null);
    }

    private static bool TryReadPositions(
        JsonElement array, GeometryOrdinates declared, out List<Point>? points, out string? error)
    {
        points = null;
        error = null;

        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
        {
            error = "'points' must be a non-empty array.";
            return false;
        }

        List<Point> read = [];

        foreach (JsonElement position in array.EnumerateArray())
        {
            if (!TryReadPosition(position, declared, out double x, out double y, out double z, out double m, out error))
            {
                return false;
            }

            read.Add(Point.Create(
                x, y, (declared & GeometryOrdinates.Z) != 0 ? z : null, (declared & GeometryOrdinates.M) != 0 ? m : null));
        }

        points = read;
        return true;
    }

    private static bool TryReadSequence(
        JsonElement array, int minimum, GeometryOrdinates declared, out XySequence coordinates, out string? error)
    {
        coordinates = XySequence.Empty;
        error = null;

        if (array.ValueKind != JsonValueKind.Array)
        {
            error = "Each ring or path must be an array of positions.";
            return false;
        }

        int count = array.GetArrayLength();

        if (count < minimum)
        {
            error = $"A ring or path needs at least {minimum} positions; this one has {count}.";
            return false;
        }

        double[] xy = new double[count * 2];
        double[]? zs = (declared & GeometryOrdinates.Z) != 0 ? new double[count] : null;
        double[]? ms = (declared & GeometryOrdinates.M) != 0 ? new double[count] : null;
        int at = 0;
        int vertex = 0;

        foreach (JsonElement position in array.EnumerateArray())
        {
            if (!TryReadPosition(position, declared, out double x, out double y, out double z, out double m, out error))
            {
                return false;
            }

            xy[at++] = x;
            xy[at++] = y;

            if (zs is not null)
            {
                zs[vertex] = z;
            }

            if (ms is not null)
            {
                ms[vertex] = m;
            }

            vertex++;
        }

        coordinates = XySequence.Wrap(xy, zs, ms);
        return true;
    }

    private static bool TryReadPosition(
        JsonElement position, GeometryOrdinates declared, out double x, out double y, out double z, out double m, out string? error)
    {
        x = 0;
        y = 0;
        z = 0;
        m = 0;
        error = null;

        bool withZ = (declared & GeometryOrdinates.Z) != 0;
        bool withM = (declared & GeometryOrdinates.M) != 0;
        int stride = 2 + (withZ ? 1 : 0) + (withM ? 1 : 0);

        if (position.ValueKind != JsonValueKind.Array || position.GetArrayLength() < 2)
        {
            error = "A position must be an array of at least two numbers.";
            return false;
        }

        // A number beyond what hasZ and hasM declared is an ordinate the client did not admit to, and
        // accepting it drops data silently. With nothing declared this is the pre-ADR-077 refusal.
        if (position.GetArrayLength() > stride)
        {
            error = declared == GeometryOrdinates.None
                ? "A position carries more than two numbers, so it has a Z or M ordinate that "
                  + "'hasZ' and 'hasM' did not declare. Undeclared, it would be discarded silently, and that is "
                  + "refused rather than done (ADR-074); an edit that declares them stores them (ADR-077)."
                : $"A position carries {position.GetArrayLength()} numbers, and the geometry declares {stride}: "
                  + "x, y" + (withZ ? ", z" : string.Empty) + (withM ? ", m" : string.Empty) + ". The rest would be "
                  + "discarded silently, so it is refused (ADR-077).";
            return false;
        }

        // <b>Short of what was declared is refused, not padded.</b> A missing Z is not zero metres, and a
        // measure invented to fill a slot is a wrong measure nobody can tell from a right one.
        if (position.GetArrayLength() < stride)
        {
            error = $"A position carries {position.GetArrayLength()} numbers, and the geometry declares "
                + (withZ && withM ? "hasZ and hasM" : withZ ? "hasZ" : "hasM")
                + $", so each needs {stride}: x, y" + (withZ ? ", z" : string.Empty) + (withM ? ", m" : string.Empty)
                + ", in that order (ADR-077).";
            return false;
        }

        if (!TryNumber(position[0], out x) || !TryNumber(position[1], out y))
        {
            error = "A position's values must be numbers.";
            return false;
        }

        if ((withZ && !TryNumber(position[2], out z)) || (withM && !TryMeasure(position[withZ ? 3 : 2], out m)))
        {
            error = "A position's z and m must be numbers; a null is not an elevation or a measure (ADR-077).";
            return false;
        }

        return true;
    }

    /// <summary>The reference a geometry declares when it is not the layer's, canonicalised; otherwise null.</summary>
    private static int? DeclaredOther(JsonElement json, int layerSrid)
    {
        if (!json.TryGetProperty("spatialReference", out JsonElement reference)
            || reference.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        int? wkid = reference.TryGetProperty("latestWkid", out JsonElement latest)
                && latest.TryGetInt32(out int latestValue)
            ? latestValue
            : reference.TryGetProperty("wkid", out JsonElement plain) && plain.TryGetInt32(out int value)
                ? value
                : null;

        return wkid is { } declared && Canonical(declared) != Canonical(layerSrid) ? Canonical(declared) : null;
    }

    private static bool SpatialReferenceMatches(JsonElement json, int layerSrid, out string? error)
    {
        error = null;

        if (!json.TryGetProperty("spatialReference", out JsonElement reference)
            || reference.ValueKind != JsonValueKind.Object)
        {
            // Absent means "the layer's", which is what ArcGIS clients assume
            // and what every ArcGIS server does.
            return true;
        }

        int? wkid = reference.TryGetProperty("latestWkid", out JsonElement latest)
                && latest.TryGetInt32(out int latestValue)
            ? latestValue
            : reference.TryGetProperty("wkid", out JsonElement plain) && plain.TryGetInt32(out int value)
                ? value
                : null;

        if (wkid is null || Canonical(wkid.Value) == Canonical(layerSrid))
        {
            return true;
        }

        // <b>Refused, not reprojected.</b> Reprojecting would move somebody's geometry as a side
        // effect, and the client would have no way to know it happened. **The sentence says which
        // operation, because this function serves two of them** — a spatial filter on a query, and every
        // geometry in `applyEdits`. It said *does not reproject on write* for both until 2026-08-19,
        // which sent a reader looking at their edit permissions over a filter that never wrote anything.
        error =
            $"The geometry declares spatial reference {wkid} and the layer is {layerSrid}. This "
            + "server does not reproject a geometry it was given — on a filter that would silently "
            + "search somewhere else, and on an edit it would move the feature — so send it in the "
            + "layer's own spatial reference. 102100 and 102113 are accepted for 3857, because they "
            + "are Esri's own codes for the same projection.";
        return false;
    }

    /// <summary>
    /// The one code a spatial reference is compared as.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>102100 is not a mistake for 3857 — it is Esri's own code for the same projection</b>, Web
    /// Mercator Auxiliary Sphere, and every ArcGIS client sends it. 102113 is the older spelling of the
    /// same thing.
    /// </para>
    /// <para>
    /// <b>This existed in the query parser and not here, and the independent Correctness gate found the
    /// gap on 2026-08-19.</b> `FeatureServerQueryParameters` canonicalised for `inSR`, `outSR` and
    /// envelope filters — its own comment says *comparing the numbers alone refuses the SDK on every
    /// request against a 3857 layer, which is exactly what happened* — while this function, which is the
    /// one every **non-envelope** filter and every **`applyEdits`** geometry goes through, compared
    /// integers. So the same spatial reference was honoured for a box and refused for a polygon, and an
    /// ordinary edit from a Web Mercator client would have been refused too. Measured: the polygon
    /// refused, the identical envelope answered.
    /// </para>
    /// <para>
    /// <b>It lives here rather than in the host now</b>, because this is the layer that reads geometry
    /// and the host's copy can defer to it. Two implementations of one rule is how the first one came to
    /// be missing.
    /// </para>
    /// </remarks>
    public static int Canonical(int wkid) => wkid switch
    {
        102100 or 102113 => 3857,
        _ => wkid,
    };

    private static bool Declares(JsonElement json, string property) =>
        json.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.True;

    /// <summary>A measure: a number, or null or "NaN" for a vertex that has none, as ArcGIS writes a route that is not measured.</summary>
    private static bool TryMeasure(JsonElement value, out double number)
    {
        if (value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && value.ValueEquals("NaN")))
        {
            number = double.NaN;
            return true;
        }

        return TryNumber(value, out number);
    }

    private static bool TryNumber(JsonElement value, out double number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number);
    }
}
