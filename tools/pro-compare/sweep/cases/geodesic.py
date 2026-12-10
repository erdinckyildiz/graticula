"""Buffers against ArcGIS Pro 3.7 — what D-397 left refused, and what measuring it found (2026-12-10).

Not a module of arcpy but a cut across the three buffer tools: ``line_side`` LEFT and RIGHT and ``line_end_type`` FLAT
under GEODESIC, and buffers that cross the antimeridian or reach a pole. Each case builds its own input, the same way
on both sides, in WGS 84 (EPSG 4326) or UTM 35N (the shared fixtures' reference).
"""
import os

CASES = {}
WGS84 = 4326


def case(name):
    def register(function):
        CASES[name] = function
        return function
    return register


def _fc(ap, I, name, kind, srid, wkts):
    path = os.path.join(I["gdb"], name)
    if ap.Exists(path):
        ap.management.Delete(path)
    sr = ap.SpatialReference(srid)
    ap.management.CreateFeatureclass(I["gdb"], name, kind, spatial_reference=sr)
    ap.management.AddField(path, "tag", "TEXT")
    with ap.da.InsertCursor(path, ["tag", "SHAPE@"]) as cursor:
        for n, wkt in enumerate(wkts, start=1):
            cursor.insertRow((f"f{n}", ap.FromWKT(wkt, sr)))
    return path


def _utm_line(ap, I):
    x0, y0 = I["x0"], I["y0"]
    return _fc(ap, I, "g_utm_line", "POLYLINE", I["srid"],
               [f"LINESTRING ({x0} {y0}, {x0 + 400} {y0 + 100}, {x0 + 500} {y0 + 450})"])


def _north_line(ap, I):
    """A 3-segment line at 60° N, about 170 km long, with a bend each way."""
    return _fc(ap, I, "g_north_line", "POLYLINE", WGS84,
               ["LINESTRING (24 60, 25.2 60.3, 26 60.1, 27 60.6)"])


@case("Buffer.GEODESIC.FLAT.utm")
def _(ap, I, O):
    return ap.analysis.Buffer(_utm_line(ap, I), O("out"), "40 Meters", "FULL", "FLAT", method="GEODESIC")


@case("Buffer.GEODESIC.LEFT.utm")
def _(ap, I, O):
    return ap.analysis.Buffer(_utm_line(ap, I), O("out"), "40 Meters", "LEFT", "ROUND", method="GEODESIC")


@case("Buffer.GEODESIC.RIGHT.utm")
def _(ap, I, O):
    return ap.analysis.Buffer(_utm_line(ap, I), O("out"), "40 Meters", "RIGHT", "ROUND", method="GEODESIC")


@case("Buffer.GEODESIC.LEFT.FLAT.utm")
def _(ap, I, O):
    return ap.analysis.Buffer(_utm_line(ap, I), O("out"), "40 Meters", "LEFT", "FLAT", method="GEODESIC")


@case("Buffer.GEODESIC.FLAT.north")
def _(ap, I, O):
    return ap.analysis.Buffer(_north_line(ap, I), O("out"), "20 Kilometers", "FULL", "FLAT", method="GEODESIC")


@case("Buffer.GEODESIC.LEFT.north")
def _(ap, I, O):
    return ap.analysis.Buffer(_north_line(ap, I), O("out"), "20 Kilometers", "LEFT", "ROUND", method="GEODESIC")


@case("Buffer.GEODESIC.RIGHT.FLAT.north")
def _(ap, I, O):
    return ap.analysis.Buffer(_north_line(ap, I), O("out"), "20 Kilometers", "RIGHT", "FLAT", method="GEODESIC")


@case("PairwiseBuffer.GEODESIC.north")
def _(ap, I, O):
    return ap.analysis.PairwiseBuffer(_north_line(ap, I), O("out"), "20 Kilometers", method="GEODESIC")


@case("Buffer.antimeridian.point")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_point", "POINT", WGS84, ["POINT (179.5 10)"])
    return ap.analysis.Buffer(path, O("out"), "100 Kilometers", method="GEODESIC")


@case("Buffer.antimeridian.west")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_west", "POINT", WGS84, ["POINT (-179.7 -20)"])
    return ap.analysis.Buffer(path, O("out"), "60 Kilometers", method="GEODESIC")


@case("Buffer.antimeridian.line")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_line", "POLYLINE", WGS84, ["LINESTRING (179 0, 179.8 0.5)"])
    return ap.analysis.Buffer(path, O("out"), "50 Kilometers", method="GEODESIC")


@case("Buffer.antimeridian.planar_wgs84")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_planar", "POINT", WGS84, ["POINT (179.5 10)"])
    return ap.analysis.Buffer(path, O("out"), "100 Kilometers")


@case("MultipleRingBuffer.antimeridian")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_rings", "POINT", WGS84, ["POINT (179.5 10)"])
    return ap.analysis.MultipleRingBuffer(path, O("out"), [30, 80], "Kilometers", "distance", "NONE", "FULL", "GEODESIC")


@case("PairwiseBuffer.antimeridian")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_pw", "POINT", WGS84, ["POINT (179.5 10)"])
    return ap.analysis.PairwiseBuffer(path, O("out"), "100 Kilometers", method="GEODESIC")


@case("Buffer.pole.north")
def _(ap, I, O):
    path = _fc(ap, I, "g_pole_n", "POINT", WGS84, ["POINT (30 89.5)"])
    return ap.analysis.Buffer(path, O("out"), "100 Kilometers", method="GEODESIC")


@case("Buffer.pole.south")
def _(ap, I, O):
    path = _fc(ap, I, "g_pole_s", "POINT", WGS84, ["POINT (-60 -89.8)"])
    return ap.analysis.Buffer(path, O("out"), "50 Kilometers", method="GEODESIC")


@case("Buffer.PLANAR.LEFT.utm")
def _(ap, I, O):
    return ap.analysis.Buffer(_utm_line(ap, I), O("out"), "40 Meters", "LEFT", "ROUND")


@case("Buffer.PLANAR.RIGHT.FLAT.utm")
def _(ap, I, O):
    return ap.analysis.Buffer(_utm_line(ap, I), O("out"), "40 Meters", "RIGHT", "FLAT")


@case("Buffer.antimeridian.webmercator")
def _(ap, I, O):
    path = _fc(ap, I, "g_am_wm", "POINT", 3857, ["POINT (19981848.6 1118889.97)"])     # 179.5 E, 10 N
    return ap.analysis.Buffer(path, O("out"), "100 Kilometers", method="GEODESIC")


@case("Buffer.pole.polarstereographic")
def _(ap, I, O):
    path = _fc(ap, I, "g_pole_ps", "POINT", 3413, ["POINT (20000 -30000)"])
    return ap.analysis.Buffer(path, O("out"), "100 Kilometers", method="GEODESIC")


@case("MultipleRingBuffer.NONE.utm")
def _(ap, I, O):
    return ap.analysis.MultipleRingBuffer(_utm_line(ap, I), O("out"), [10, 30], "Meters", "distance", "NONE")


@case("MultipleRingBuffer.NONE.OUTSIDE_ONLY.utm")
def _(ap, I, O):
    x0, y0 = I["x0"], I["y0"]
    path = _fc(ap, I, "g_utm_square", "POLYGON", I["srid"],
               [f"POLYGON (({x0} {y0}, {x0} {y0 + 100}, {x0 + 100} {y0 + 100}, {x0 + 100} {y0}, {x0} {y0}))"])
    return ap.analysis.MultipleRingBuffer(path, O("out"), [10, 30], "Meters", "distance", "NONE", "OUTSIDE_ONLY")


@case("MultipleRingBuffer.ALL.OUTSIDE_ONLY.utm")
def _(ap, I, O):
    x0, y0 = I["x0"], I["y0"]
    path = _fc(ap, I, "g_utm_square2", "POLYGON", I["srid"],
               [f"POLYGON (({x0} {y0}, {x0} {y0 + 100}, {x0 + 100} {y0 + 100}, {x0 + 100} {y0}, {x0} {y0}))"])
    return ap.analysis.MultipleRingBuffer(path, O("out"), [10, 30], "Meters", "distance", "ALL", "OUTSIDE_ONLY")
