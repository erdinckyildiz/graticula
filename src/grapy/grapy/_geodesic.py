"""Geodesic buffers — D-397.

A geodesic buffer of distance *d* is the set of points whose distance *on the ellipsoid* from the shape is at most
*d*. It is built here from pieces, each buffered in its own azimuthal equidistant projection (AEQD) — PROJ's
ellipsoidal AEQD, which keeps every distance from its centre exact:

- a point is a piece centred on itself, so its circle is exact (only the polygon's vertices approximate it);
- a line, or a polygon's rings, is first densified in its own coordinates — ArcGIS Pro's GEODESIC is *shape
  preserving*: a segment is the straight line of the data's own coordinate system, densified, not a geodesic — and
  then cut into runs short enough that the AEQD's error, which grows with a run's length, stays small; a feature
  small enough is one piece;
- a polygon's buffer is the polygon with its rings' buffer added; a negative distance takes the rings' buffer away.

Each piece's buffer is projected back to the data's own reference and the pieces are joined there. Every vertex of
the result is checked against the ellipsoid by the tests (``test_geodesic_buffer.py``), and the result against
ArcGIS Pro 3.7's own (measured 2026-11-20; the tolerances are in that test's header).

A line's sides and ends (D-397, 2026-12-10): ``line_side`` LEFT or RIGHT keeps one side of the line, and with
``line_end_type`` ROUND adds a quarter circle at each end on that side; FLAT ends a line square at its end vertices —
the shapes ArcGIS Pro 3.7 writes, measured in ``tools/pro-compare/sweep/cases/geodesic.py``. Runs of a line overlap by
one densified step, so a one-sided run's square end is covered by its neighbour.

The antimeridian and the poles (D-397, 2026-12-10): in geographic coordinates a buffer that crosses the antimeridian
is cut there into parts at -180 and 180, and one that holds a pole is a polygon spanning every longitude, closed along
the pole's latitude — as Pro 3.7 writes both. Projected data takes the shape straight from each piece's AEQD; where
that crosses the projection's own seam (Web Mercator at 180°) the shape is cut in longitude and latitude first, as Pro
cuts it.
"""
from __future__ import annotations

import math

import numpy
import shapely
import shapely.affinity

_SEGMENTS_PER_QUARTER = 64      # a circle of 256 vertices; Pro 3.7 writes about 315 for a 100 km circle


class GeodesicRefusal(ValueError):
    """A geodesic buffer this module will not build — said with the reason."""


def _crs(srid):
    from pyproj import CRS
    return CRS.from_epsg(int(srid))


class _Frame:
    """The data's reference, its geographic reference, the transformations between them, and the ellipsoid."""

    def __init__(self, srid):
        from pyproj import Geod, Transformer
        self.source = _crs(srid)
        self.geographic = self.source.geodetic_crs if self.source.is_projected else self.source
        self.projected = self.source.is_projected
        self.forward = Transformer.from_crs(self.source, self.geographic, always_xy=True)
        self.back = Transformer.from_crs(self.geographic, self.source, always_xy=True) if self.projected else None
        ellipsoid = self.geographic.ellipsoid
        self.a = ellipsoid.semi_major_metre
        self.rf = ellipsoid.inverse_flattening or 0.0
        self.geod = Geod(a=self.a, rf=self.rf) if self.rf else Geod(a=self.a, b=self.a)

    def aeqd(self, lon, lat):
        from pyproj import CRS, Transformer
        shape = f"+a={self.a} +rf={self.rf}" if self.rf else f"+R={self.a}"
        centred = CRS.from_proj4(f"+proj=aeqd +lat_0={lat} +lon_0={lon} {shape} +units=m +no_defs +type=crs")
        return (Transformer.from_crs(self.geographic, centred, always_xy=True),
                Transformer.from_crs(centred, self.geographic, always_xy=True))

    def direct(self, there):
        """From the AEQD ``there`` projects into, straight to the data's own reference."""
        from pyproj import Transformer
        return Transformer.from_crs(there.target_crs, self.source, always_xy=True)

    def lonlat(self, xy):
        lon, lat = self.forward.transform(xy[:, 0], xy[:, 1])
        return numpy.column_stack([lon, lat])


def _run_length(distance):
    """How long a run of a line may be, in metres. Off its centre an AEQD stretches distances across the radial
    direction by about ρ²/6R²; a run's buffer is measured from points within half a run of the centre, so the error
    grows with the run and with the distance. 20 km below a 20 km buffer, shorter for a longer one — sized so the
    tests' measured error stays below 0.01 % of the distance, and checked by them rather than trusted."""
    if distance <= 20000:
        return 20000.0
    return max(20000.0 * math.sqrt(20000.0 / distance), 2000.0)


class _Path:
    """A line or a polygon's ring (``line`` False), densified, in longitude and latitude; ``ends`` says whether its
    first and last vertices are a line's true ends (a ring's, or a run's cut, are not)."""

    def __init__(self, lonlat, ends=(False, False), line=False):
        self.lonlat = lonlat
        self.ends = ends
        self.line = line


def _paths(shape, frame, step):
    """The shape's points and its lines and rings densified in its own coordinates to at most ``step`` metres, each as
    an array of longitude and latitude (lines as ``_Path``)."""
    points, lines = [], []

    def walk(geometry, ring=False):
        if geometry.is_empty:
            return
        kind = geometry.geom_type
        if kind in ("MultiPolygon", "MultiLineString", "MultiPoint", "GeometryCollection"):
            for part in geometry.geoms:
                walk(part)
        elif kind == "Polygon":
            walk(geometry.exterior, True)
            for interior in geometry.interiors:
                walk(interior, True)
        elif kind == "Point":
            points.append(frame.lonlat(numpy.asarray([[geometry.x, geometry.y]])))
        else:
            ring = ring or kind == "LinearRing"
            xy = numpy.asarray(geometry.coords)[:, :2]
            ll = frame.lonlat(xy)
            metres = numpy.asarray(frame.geod.inv(ll[:-1, 0], ll[:-1, 1], ll[1:, 0], ll[1:, 1])[2], dtype=float)
            counts = numpy.maximum(1, numpy.ceil(metres / step)).astype(int)
            if counts.max() > 1:
                out = [xy[:1]]
                for a, b, n in zip(xy[:-1], xy[1:], counts):
                    t = (numpy.arange(1, n + 1) / n)[:, None]
                    out.append(a + (b - a) * t)
                ll = frame.lonlat(numpy.vstack(out))
            lines.append(_Path(ll, (False, False) if ring else (True, True), not ring))

    walk(shape)
    return points, lines


def _runs(path, limit, geod):
    """A densified path cut into runs of at most ``limit`` metres. Each run reaches one step into its neighbours, so
    the square end of a one-sided or flat-ended run is covered by the next one; only the path's own ends keep their
    flag."""
    lonlat = path.lonlat
    metres = numpy.asarray(geod.inv(lonlat[:-1, 0], lonlat[:-1, 1], lonlat[1:, 0], lonlat[1:, 1])[2], dtype=float)
    cuts, start, length = [], 0, 0.0
    for i, step in enumerate(metres):
        if length + step > limit and i > start:
            cuts.append((start, i))
            start, length = i, 0.0
        length += step
    cuts.append((start, len(lonlat) - 1))
    runs = []
    for n, (a, b) in enumerate(cuts):
        first, last = n == 0, n == len(cuts) - 1
        lo, hi = (a if first else a - 1), (b if last else b + 1)
        runs.append(_Path(lonlat[max(lo, 0):hi + 1], (path.ends[0] and first, path.ends[1] and last), path.line))
    return runs


def _quarter(at, along, side, distance):
    """The quarter disc at ``at`` between the unit directions ``along`` and ``side``, reaching a hair (1e-5 of the
    distance) back over the one-sided strip it is joined to, whose square end GEOS places only to about 1e-4 m."""
    u, v = along * 2 * distance, side * 2 * distance
    back = at - along * distance * 1e-5
    corner = shapely.Polygon([back, at + u, at + u + v, back + v])
    return shapely.Point(at).buffer(distance, quad_segs=_SEGMENTS_PER_QUARTER).intersection(corner)


def _line_buffer(xy, ends, distance, side, flat):
    """One line's buffer in a plane: ``side`` FULL, LEFT or RIGHT, ``flat`` square ends — Pro's shapes (D-397). A
    one-sided buffer with round ends adds the quarter disc on its side at each true end; a cut end is left square, its
    neighbouring run covering it."""
    line = shapely.LineString(xy)
    if side == "FULL":
        if not flat:
            return line.buffer(distance, quad_segs=_SEGMENTS_PER_QUARTER)
        # A cut end is left square too: the neighbouring run, reaching one step past it, covers it, where a round cap
        # on a run that reaches a flat true end would stand out beyond it.
        return line.buffer(distance, quad_segs=_SEGMENTS_PER_QUARTER, cap_style="flat")
    sign = 1.0 if side == "LEFT" else -1.0
    body = line.buffer(sign * distance, quad_segs=_SEGMENTS_PER_QUARTER, single_sided=True)
    if flat:
        return body
    pieces = [body]
    for i, j, end in ((0, 1, ends[0]), (-1, -2, ends[1])):
        if not end:
            continue
        outward = numpy.asarray(xy[i], float) - numpy.asarray(xy[j], float)
        norm = numpy.hypot(*outward)
        if norm == 0:
            continue
        outward = outward / norm
        forward = -outward if i == 0 else outward
        left = numpy.asarray([-forward[1], forward[0]])
        pieces.append(_quarter(numpy.asarray(xy[i], float), outward, sign * left, distance))
    return _joined(pieces, distance * 1e-9)


def _joined(parts, tolerance):
    """The union of parts that meet along an edge computed twice — a quarter disc beside a one-sided strip, the two
    halves of a cap cut at the antimeridian — each snapped onto the others first, so a rounding error between the
    two copies of the edge leaves no sliver and no second part."""
    whole = parts[0]
    for part in parts[1:]:
        whole = shapely.union(whole, shapely.snap(part, whole, tolerance))
    return whole


def _wrap(geometry):
    """A polygon in unwrapped longitudes cut at every antimeridian and each cut moved into [-180, 180]."""
    lo, _, hi, _ = geometry.bounds
    if lo >= -180 and hi <= 180:
        return geometry
    parts = []
    for k in range(int(math.floor((lo + 180) / 360)), int(math.floor((hi + 180) / 360)) + 1):
        window = shapely.box(-180 + 360 * k, -90, 180 + 360 * k, 90)
        cut = geometry.intersection(window)
        if not cut.is_empty:
            parts.append(shapely.affinity.translate(cut, -360 * k, 0))
    return _joined(parts, 1e-9) if parts else shapely.Polygon()


def _unwrapped(lonlat):
    lon = numpy.degrees(numpy.unwrap(numpy.radians(lonlat[:, 0])))
    return numpy.column_stack([lon, lonlat[:, 1]])


def _geographic(disc, home, pole):
    """A piece's buffer, built in an AEQD, in longitude and latitude: unwrapped along each ring, a ring around a pole
    closed along the pole's latitude, then cut at the antimeridian (``_wrap``)."""
    def ring_lonlat(ring):
        xy = numpy.asarray(ring.coords)
        lon, lat = home.transform(xy[:, 0], xy[:, 1])
        return _unwrapped(numpy.column_stack([lon, lat]))

    out = []
    for polygon in getattr(disc, "geoms", [disc]):
        if polygon.is_empty:
            continue
        shell = ring_lonlat(polygon.exterior)
        turn = shell[-1, 0] - shell[0, 0]
        if abs(turn) > 180:
            if pole is None:
                raise GeodesicRefusal("the buffer would wind round a pole it does not hold")
            closing = numpy.asarray([[shell[-1, 0], pole], [shell[0, 0], pole]])
            outer = shapely.make_valid(shapely.Polygon(numpy.vstack([shell, closing])))
        else:
            outer = shapely.make_valid(shapely.Polygon(shell))
        middle = (shell[:, 0].min() + shell[:, 0].max()) / 2
        for interior in polygon.interiors:
            hole = ring_lonlat(interior)
            if abs(hole[-1, 0] - hole[0, 0]) > 180:
                raise GeodesicRefusal("a hole in the buffer would wind round a pole")
            hole[:, 0] -= 360 * round((hole[:, 0].mean() - middle) / 360)
            outer = outer.difference(shapely.make_valid(shapely.Polygon(hole)))
        out.append(_wrap(outer))
    return shapely.union_all(out)


def _seamless(geometry):
    """Whether a shape projected back is whole: finite, valid, and no edge far longer than the rest (a ring that
    jumped across a projection's seam)."""
    for polygon in getattr(geometry, "geoms", [geometry]):
        for ring in [polygon.exterior, *polygon.interiors]:
            xy = numpy.asarray(ring.coords)
            if not numpy.isfinite(xy).all():
                return False
            edges = numpy.hypot(*numpy.diff(xy, axis=0).T)
            if len(edges) > 4 and edges.max() > 50 * max(numpy.median(edges), 1e-9):
                return False
    return geometry.is_valid


def _piece(parts, distance, frame, side="FULL", flat=False):
    """The buffer of some points and paths (``_Path``), built in one AEQD at their middle, in the data's own
    reference."""
    every = numpy.vstack([p if isinstance(p, numpy.ndarray) else p.lonlat for p in parts])
    lo, hi = every.min(axis=0), every.max(axis=0)
    middle = (lo + hi) / 2
    there, home = frame.aeqd(middle[0], middle[1])
    local = []
    for part in parts:
        if isinstance(part, numpy.ndarray):
            x, y = there.transform(part[:, 0], part[:, 1])
            local.append(shapely.Point(x[0], y[0]).buffer(distance, quad_segs=_SEGMENTS_PER_QUARTER))
            continue
        x, y = there.transform(part.lonlat[:, 0], part.lonlat[:, 1])
        xy = numpy.column_stack([x, y])
        if part.line:
            local.append(_line_buffer(xy, part.ends, distance, side, flat))
        else:                                   # a polygon's ring has no side or end
            local.append(shapely.LineString(xy).buffer(distance, quad_segs=_SEGMENTS_PER_QUARTER))
    disc = shapely.union_all(local)
    poles = numpy.column_stack(there.transform([middle[0], middle[0]], [90.0, -90.0]))
    held = [lat for lat, p in zip((90.0, -90.0), poles) if disc.contains(shapely.Point(p))]
    pole = held[0] if held else None

    crossed = False
    for polygon in getattr(disc, "geoms", [disc]):
        for ring in [polygon.exterior, *polygon.interiors]:
            xy = numpy.asarray(ring.coords)
            lon, _ = home.transform(xy[:, 0], xy[:, 1])
            crossed = crossed or bool(numpy.any(numpy.abs(numpy.diff(lon)) > 180))
    if pole is None and not crossed:
        def homeward(xy):
            lon, lat = home.transform(xy[:, 0], xy[:, 1])
            if frame.back is None:
                return numpy.column_stack([lon, lat])
            return numpy.column_stack(frame.back.transform(lon, lat))
        return shapely.transform(disc, homeward)
    if frame.back is not None:
        # A projection that holds the pole or the antimeridian whole (a polar one) takes the shape straight from the
        # AEQD; one whose seam it crosses (Web Mercator at 180°) is cut in longitude and latitude first, as Pro cuts it.
        direct = frame.direct(there)
        straight = shapely.transform(disc, lambda xy: numpy.column_stack(direct.transform(xy[:, 0], xy[:, 1])))
        if _seamless(straight):
            return straight
    cut = _geographic(disc, home, pole)
    if frame.back is None:
        return cut
    parts = [shapely.make_valid(shapely.transform(part, lambda xy: numpy.column_stack(
        frame.back.transform(xy[:, 0], xy[:, 1])))) for part in getattr(cut, "geoms", [cut])]
    if not all(numpy.isfinite(shapely.get_coordinates(part)).all() for part in parts):
        raise GeodesicRefusal("the buffer reaches a point the data's projection cannot hold")
    return shapely.union_all(parts)


def buffer(shape, distance, srid, line_side="FULL", line_end_type="ROUND"):
    """``shape``, in EPSG ``srid``, buffered by ``distance`` metres on the ellipsoid, in the same reference.
    ``line_side`` LEFT or RIGHT and ``line_end_type`` FLAT shape a line's buffer as Pro's do; a polygon's rings and a
    point have no side or end."""
    if shape is None or shape.is_empty or distance == 0:
        return shape
    areal = shape.geom_type in ("Polygon", "MultiPolygon")
    if distance < 0 and not areal:
        return shapely.Polygon()
    side = str(line_side or "FULL").upper()
    side = side if side in ("LEFT", "RIGHT") else "FULL"
    flat = str(line_end_type or "ROUND").upper() == "FLAT"
    frame = _Frame(srid)
    size = abs(distance)
    limit = _run_length(size)
    points, lines = _paths(shape, frame, limit / 16)

    # A feature whose whole extent is under a run is one piece, so a city's buildings cost one projection each.
    every = numpy.vstack(points + [p.lonlat for p in lines])
    lo, hi = every.min(axis=0), every.max(axis=0)
    extent = frame.geod.inv(lo[0], lo[1], hi[0], hi[1])[2]
    if extent <= limit and not points:
        pieces = [_piece(lines, size, frame, side, flat)]
    else:
        pieces = [_piece([p], size, frame) for p in points]
        for line in lines:
            pieces += [_piece([run], size, frame, side, flat) for run in _runs(line, limit, frame.geod)]
    around = shapely.union_all(pieces)
    if not areal:
        return around
    return shapely.union(shape, around) if distance > 0 else shapely.difference(shape, around)


def distances(lonlat, shape, srid, step):
    """The geodesic distance in metres from each (longitude, latitude) to ``shape`` — to a polygon's rings, a line or
    points — over the shape densified to ``step`` of its own units, each measured in an AEQD centred on the point,
    which is exact from its centre. Independent of ``buffer``'s construction; the tests check a buffer's vertices
    with it."""
    frame = _Frame(srid)
    dense = shapely.segmentize(shape, step)
    target = dense.boundary if dense.geom_type in ("Polygon", "MultiPolygon") else dense
    target = shapely.transform(target, frame.lonlat)
    out = []
    for lon, lat in lonlat:
        there, _ = frame.aeqd(lon, lat)

        def local(xy, there=there):
            x, y = there.transform(xy[:, 0], xy[:, 1])
            return numpy.column_stack([x, y])

        out.append(shapely.Point(0, 0).distance(shapely.transform(target, local)))
    return numpy.asarray(out)
