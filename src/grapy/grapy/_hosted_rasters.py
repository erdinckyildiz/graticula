"""Zones, classes, conversions and surfaces from points: the hosted raster tasks on one image (ADR-376 §5.5)."""
from __future__ import annotations

import json
import math

import numpy as np

from ._hosted import METRES, SQUARE_METRES, Refused, _unit, task
from ._hosted_grid import Grids, area_unit, codes, field_name


# ---- what the tasks share

def crop(grids, outside, *arrays):
    """Cuts the run's grid to the cells that are not ``outside``."""
    from ._raster import _Grid
    rows, columns = np.nonzero(~outside.all(1))[0], np.nonzero(~outside.all(0))[0]
    if not len(rows):
        raise Refused("The mask does not touch the image.")
    a, b, c, d = rows[0], rows[-1] + 1, columns[0], columns[-1] + 1
    g = grids.grid
    grids.grid = _Grid(g.left + c * g.width, g.top - a * g.height, g.width, g.height, b - a, d - c, g.srid)
    return [x[..., a:b, c:d] for x in (outside, *arrays)]


def classes_of(call, name):
    """The image's classes: value → (name, colour)."""
    return {int(c["value"]): (str(c["name"]), c.get("color")) for c in call.about(name).get("classes") or []}


def with_table(call, raster, name):
    """Gives a grapy raster the class table the server holds for its image."""
    from ._raster import _Rat
    known = classes_of(call, name)
    if known:
        coloured = all(c for _, c in known.values())
        fields = [("Value", "Integer", 5), ("Class_name", "String", 2)]
        fields += [("Red", "Integer", 6), ("Green", "Integer", 7), ("Blue", "Integer", 8)] if coloured else []
        raster._rat = _Rat(fields, [[v, n, *(c if coloured else ())] for v, (n, c) in sorted(known.items())])
    return raster


@task("CalculateImageServiceField", "raster")
def calculate_field(call):
    """An Arcade expression over each image's record; the server reads the records and writes the values (ADR-376 §5.9)."""
    import datetime
    from ._arcade import evaluate
    from ._arcade._values import Date, Feature
    with open(call.file("rows"), encoding="utf-8") as read:
        rows = json.load(read)
    values = []
    for row in rows:
        if row.get("AcquisitionDate"):
            row["AcquisitionDate"] = datetime.datetime.fromisoformat(row["AcquisitionDate"])
        try:
            value = evaluate(call.text("expression"), {"$feature": Feature(row, immutable=True)})
        except Exception as failed:
            raise Refused(f"The expression failed on '{row.get('Name')}': {failed}") from None
        values.append(value.epoch if isinstance(value, Date) else value.timestamp() * 1000 if isinstance(value, datetime.datetime) else value)
    call.value("values", values)


def say_classes(call, result, classes):
    """The names and colours of a classified result, for the service that is made of it."""
    call.rasters[result]["classes"] = [{"value": int(v), "name": str(n), **({"color": [int(x) for x in c]} if c else {})}
                                       for v, n, c in classes]


def zones(call, grids, name, field, multiple=False):
    """Zones on the grid: their numbers, where there is none, and what each number is called in the answer."""
    field = field_name(call, field) if field else None
    if call.is_raster(name):
        values, empty = grids.band(name, nearest=True)
        if np.issubdtype(values.dtype, np.floating):
            if not np.all(values[~empty] == np.round(values[~empty])):
                raise Refused(f"{name} holds fractions; zones are whole numbers.")
        values = values.astype(np.int64)
        known = classes_of(call, name)
        if field and field.lower() not in ("value", "objectid", "oid") and known:
            words = sorted({n for n, _ in known.values()})
            to = {v: words.index(n) + 1 for v, (n, _) in known.items()}
            found, back = np.unique(values, return_inverse=True)
            at = np.array([to.get(int(v), 0) for v in found])[back].reshape(values.shape)
            return np.where(empty, 0, at), empty | (at == 0), {i + 1: w for i, w in enumerate(words)}
        return np.where(empty, 0, values), empty, {}
    layer = call.layer(name)
    if field:
        numbers, words = codes(layer, field, "zoneField" if "one" in name else "classField")
        if not words and layer.field(field, name) and np.any(np.isfinite(numbers)) and np.nanmax(np.abs(numbers)) > 2 ** 52:
            raise Refused(f"'{field}' holds numbers too large to be zones.")
    else:
        numbers, words = np.arange(1, len(layer) + 1, dtype=float), {}
    values, empty = grids.burn(name, numbers)
    if empty.all():
        raise Refused(f"No feature of {name} touches the image.")
    return np.where(empty, 0, values).astype(np.int64), empty, words


STATISTICS = ("MEAN", "MAJORITY", "MAJORITY_COUNT", "MAJORITY_PERCENT", "MAXIMUM", "MEDIAN", "MINIMUM", "MINORITY", "MINORITY_COUNT",
              "MINORITY_PERCENT", "PERCENTILE", "RANGE", "SUM", "STD", "VARIETY")
WHOLE = ("MAJORITY", "MINORITY", "VARIETY")


class ByZone:
    """The statistics of values by zone, every zone at once."""

    def __init__(self, zone, values, percent=90.0, linear=True, wrap=None):
        order = np.lexsort((values, zone))
        self.zone, self.values = zone[order], values[order]
        self.zones, self.start, self.count = np.unique(self.zone, return_index=True, return_counts=True)
        self.percent, self.linear, self.wrap = percent, linear, wrap

    def _at(self, share, linear):
        """The value at a share of the way through each zone's ordered values."""
        place = share * (self.count - 1)
        low = np.floor(place).astype(np.int64)
        high = np.minimum(low + 1, self.count - 1)
        a, b = self.values[self.start + low].astype(float), self.values[self.start + high].astype(float)
        return a + (b - a) * (place - low) if linear else np.where(place - low < 0.5, a, b)

    def _often(self, least=False):
        """The value found most (or least) often in each zone — the smallest on a tie — and how often."""
        change = np.ones(len(self.values), bool)
        change[1:] = (self.values[1:] != self.values[:-1]) | (self.zone[1:] != self.zone[:-1])
        at = np.nonzero(change)[0]
        times = np.diff(np.append(at, len(self.values)))
        owner = np.searchsorted(self.zones, self.zone[at])
        order = np.lexsort((self.values[at], times if least else -times, owner))
        first = np.unique(owner[order], return_index=True)[1]
        pick = order[first]
        return self.values[at][pick], times[pick]

    def circular(self, kind):
        """Mean and standard deviation of angles (Mardia and Jupp 2000, §2.2–2.3): the wrap value is a full turn."""
        turn = 2 * math.pi / self.wrap
        c = np.add.reduceat(np.cos(self.values * turn), self.start) / self.count
        s = np.add.reduceat(np.sin(self.values * turn), self.start) / self.count
        if kind == "MEAN":
            return np.mod(np.arctan2(s, c), 2 * math.pi) / turn
        return np.sqrt(np.maximum(-2 * np.log(np.clip(np.hypot(c, s), 1e-300, 1)), 0)) / turn

    def get(self, kind):
        v, s = self.values, self.start
        if self.wrap and kind in ("MEAN", "STD"):
            return self.circular(kind)
        if kind == "MEAN":
            return np.add.reduceat(v.astype(float), s) / self.count
        if kind == "SUM":
            return np.add.reduceat(v.astype(float), s)
        if kind == "STD":
            mean = np.add.reduceat(v.astype(float), s) / self.count
            away = v - np.repeat(mean, self.count)
            return np.sqrt(np.add.reduceat(away * away, s) / self.count)
        if kind in ("MINIMUM", "MAXIMUM", "RANGE"):
            low, high = v[s], v[s + self.count - 1]
            return low if kind == "MINIMUM" else high if kind == "MAXIMUM" else high - low
        if kind == "MEDIAN":
            return self._at(0.5, True)
        if kind == "PERCENTILE":
            return self._at(self.percent / 100, self.linear)
        if kind == "VARIETY":
            new = np.ones(len(v), int)
            new[1:] = (v[1:] != v[:-1]) | (self.zone[1:] != self.zone[:-1])
            return np.add.reduceat(new, s)
        value, times = self._often(kind.startswith("MINORITY"))
        return times if kind.endswith("_COUNT") else 100.0 * times / self.count if kind.endswith("_PERCENT") else value


def _by_zone(call, zone, none, values, empty, ignore, percent="percentileValue"):
    """The zones' statistics over the cells that have both; a zone with an empty cell is left out unless they are ignored."""
    held = ~none & ~empty
    if not ignore:
        spoilt = np.unique(zone[~none & empty])
        held &= ~np.isin(zone, spoilt)
    if not held.any():
        raise Refused("No zone has a value under it.")
    whole = np.issubdtype(values.dtype, np.integer)
    how = call.choice("percentileInterpolationType", ("AUTO_DETECT", "NEAREST", "LINEAR"), "AUTO_DETECT")
    wrap = None
    if call.flag("circularCalculation", yes=("CIRCULAR",)):
        wrap = call.number("circularWrapValue", 360.0, least=1e-12)
    share = call.list(percent)
    return ByZone(zone[held], values[held], float(share[0]) if share else 90.0,
                  how == "LINEAR" or (how == "AUTO_DETECT" and not whole), wrap)


def _ignores(call, name):
    return call.flag(name, True, yes=("DATA",))


def _needs_whole(kind, values, name):
    if kind.split("_")[0] in WHOLE and not np.issubdtype(values.dtype, np.integer):
        raise Refused(f"{kind} counts values, so {name} must hold whole numbers.")


# ---- zones

def _zonal(call, zone_name, value_name, ignore_name):
    from ._hosted_cubes import cube_of, each_slice
    kind = call.choice("statisticType", STATISTICS, "MEAN")
    cube = cube_of(call, value_name) if call.flag("processAsMultidimensional", yes=("ALL_SLICES",)) else None
    if cube is not None:
        grids = Grids(call, value_name)
        zone, none, _ = zones(call, grids, zone_name, "zoneField")

        def one(values, empty):
            _needs_whole(kind, values, value_name)
            return _painted_zones(_by_zone(call, zone, none, values, empty, _ignores(call, ignore_name)), kind, zone, none)
        return each_slice(call, grids, cube, "outputRaster", one)
    grids = Grids(call, value_name)
    values, empty = grids.band(value_name)
    _needs_whole(kind, values, value_name)
    zone, none, _ = zones(call, grids, zone_name, "zoneField")
    out, void = _painted_zones(_by_zone(call, zone, none, values, empty, _ignores(call, ignore_name)), kind, zone, none)
    grids.write("outputRaster", out, void)


def _painted_zones(found, kind, zone, none):
    answer = found.get(kind)
    at = np.minimum(np.searchsorted(found.zones, zone), len(found.zones) - 1)
    void = none | (found.zones[at] != zone)
    out = answer[at]
    return np.where(void, 0, out if np.issubdtype(out.dtype, np.integer) else out.astype(np.float32)), void


@task("ZonalStatistics", "raster")
def zonal_statistics(call):
    _zonal(call, "inputZoneRasterOrFeatures", "inputValueRaster", "ignoreNodata")


@task("SummarizeRasterWithin", "raster")
def summarize_within(call):
    _zonal(call, "inputZoneLayer", "inputRasterLayertoSummarize", "ignoreMissingValues")


SHORT = {"MINIMUM": "MIN", "MAXIMUM": "MAX"}


@task("ZonalStatisticsAsTable", "raster")
def zonal_table(call):
    """A row per zone: its cells, its area and the statistics asked for."""
    from ._hosted_cubes import cube_of, shown
    value_name = "inputValueRaster"
    grids = Grids(call, value_name)
    zone, none, words = zones(call, grids, "inputZoneRasterOrFeatures", "zoneField")
    name = field_name(call, "zoneField") or "Value"
    asked = call.choice("statisticType", (*STATISTICS, "ALL", "MEAN_STD", "MIN_MAX", "MIN_MAX_MEAN"), "ALL")
    shares = [float(v) for v in call.list("percentileValues")] or [90.0]
    cube = cube_of(call, value_name) if call.flag("processAsMultidimensional", yes=("ALL_SLICES",)) else None
    if cube is None:
        slices = [({}, *grids.band(value_name))]
    else:
        slices = [({"Variable": v.name, **{d: shown(c[d]) for d in v.dims}}, *_on_grid(grids, cube, v, i))
                  for v in cube.variables.values() for i, c in enumerate(v.coords)]
    cell = abs(grids.grid.width * grids.grid.height) * grids.unit ** 2 if not grids.geographic else None
    rows = []
    for about, values, empty in slices:
        whole = np.issubdtype(values.dtype, np.integer)
        every = ["MINIMUM", "MAXIMUM", "RANGE", "MEAN", "STD", "SUM", *(["VARIETY", "MAJORITY", "MAJORITY_COUNT", "MAJORITY_PERCENT",
                 "MINORITY", "MINORITY_COUNT", "MINORITY_PERCENT"] if whole else []), "MEDIAN", "PERCENTILE"]
        wanted = {"ALL": every, "MEAN_STD": ["MEAN", "STD"], "MIN_MAX": ["MINIMUM", "MAXIMUM"],
                  "MIN_MAX_MEAN": ["MINIMUM", "MAXIMUM", "MEAN"]}.get(asked, [asked])
        for kind in wanted:
            _needs_whole(kind, values, value_name)
        found = _by_zone(call, zone, none, values, empty, _ignores(call, "ignoreNodata"), "percentileValues")
        columns = {}
        for kind in wanted:
            if kind != "PERCENTILE":
                columns[SHORT.get(kind, kind)] = found.get(kind)
                continue
            for share in shares:
                if not 0 <= share <= 100:
                    raise Refused("percentileValues lie from 0 to 100.")
                found.percent = share
                columns[f"PCT{share:g}"] = found.get(kind)
        area = _zone_areas(grids, zone, ~none & ~empty, found.zones) if cell is None else found.count * cell
        for i, z in enumerate(found.zones):
            rows.append({name: words.get(int(z), int(z)), **about, "COUNT": int(found.count[i]), "AREA": float(area[i]),
                         **{k: v[i] for k, v in columns.items()}})
    call.table("outputTable", rows)


def _on_grid(grids, cube, variable, index):
    """One slice's first band on the run's grid."""
    if grids.grid.same(cube.grid):
        return variable.data[index, 0], variable.mask[index, 0]
    return grids.placed(variable.data[index, 0], variable.mask[index, 0], cube.grid, nearest=False)


def _zone_areas(grids, zone, held, wanted):
    """Areas in square metres on a grid of longitude and latitude, from each row's cells on the ellipsoid."""
    import pyproj
    g = grids.grid
    turn = pyproj.Geod(ellps="WGS84")
    row = np.array([abs(turn.polygon_area_perimeter([0, g.width, g.width, 0], [t, t, t - g.height, t - g.height])[0])
                    for t in g.top - np.arange(g.rows) * g.height])
    per = np.repeat(row[:, None], g.columns, 1)[held]
    return np.bincount(np.searchsorted(wanted, zone[held]), per, len(wanted))


@task("ZonalGeometryAsTable", "raster")
def zonal_geometry(call):
    """Area, perimeter, thickness, centroid and the ellipse of each zone. The ellipse has the zone's own second moments
    and area (INFERRED: ArcGIS names an equal-area ellipse without its formula); the thickness is the radius of the
    largest circle inside the zone, to cell edges."""
    from scipy import ndimage
    name = "inputZoneRasterOrFeatures"
    grids = Grids(call, name if call.is_raster(name) else None, metric=True, about=() if call.is_raster(name) else (call.layer(name),))
    zone, none, words = zones(call, grids, name, "zoneField")
    label = field_name(call, "zoneField") or "Value"
    g = grids.grid
    padded = np.pad(np.where(none, 0, zone), 1)
    held = np.pad(~none, 1)
    numbers = np.unique(zone[~none])
    at = np.where(held, np.searchsorted(numbers, padded), -1)
    count = np.bincount(at[held], minlength=len(numbers))
    edge = np.zeros(len(numbers))
    for axis, size in ((0, g.width), (1, g.height)):
        for step in (1, -1):
            other = np.roll(at, step, axis)
            edge += np.bincount(at[held & (other != at)], minlength=len(numbers)) * size
    rows, columns = np.nonzero(held)
    own = at[held]
    x, y = g.left + (columns - 0.5) * g.width, g.top - (rows - 0.5) * g.height
    mx, my = np.bincount(own, x) / count, np.bincount(own, y) / count
    dx, dy = x - mx[own], y - my[own]
    xx = np.bincount(own, dx * dx) / count + g.width ** 2 / 12
    yy = np.bincount(own, dy * dy) / count + g.height ** 2 / 12
    xy = np.bincount(own, dx * dy) / count
    # The distance from each cell's centre to the nearest cell of another zone, less the half cell that lies outside.
    inner = np.zeros(len(numbers))
    for i, where in enumerate(ndimage.find_objects(at + 1)):
        where = tuple(slice(max(s.start - 1, 0), s.stop + 1) for s in where)
        inner[i] = ndimage.distance_transform_edt(at[where] == i, sampling=(g.height, g.width)).max() - min(g.width, g.height) / 2
    middle, spread = (xx + yy) / 2, np.sqrt(((xx - yy) / 2) ** 2 + xy ** 2)
    long, short = np.sqrt(middle + spread), np.sqrt(np.maximum(middle - spread, 1e-12))
    area = count * g.width * g.height
    fit = np.sqrt(area / (math.pi * long * short))
    turn = np.degrees(0.5 * np.arctan2(2 * xy, xx - yy)) % 180
    import pyproj
    lon, lat = pyproj.Transformer.from_crs(g.srid, 4326, always_xy=True).transform(mx, my)
    unit = grids.unit
    call.table("outputTable", [{
        label: words.get(int(z), int(z)), "AREA": area[i] * unit ** 2, "PERIMETER": edge[i] * unit, "THICKNESS": inner[i] * unit,
        "XCENTROID": mx[i], "YCENTROID": my[i], "MAJORAXIS": long[i] * fit[i] * unit, "MINORAXIS": short[i] * fit[i] * unit,
        "ORIENTATION": turn[i], "LONGITUDE": lon[i], "LATITUDE": lat[i]} for i, z in enumerate(numbers)])


@task("TabulateArea", "raster")
def tabulate_area(call):
    """The area of each class in each zone, in square metres."""
    a, b = "inputZoneRasterOrFeatures", "inputClassRasterOrFeatures"
    leader = a if call.is_raster(a) else b if call.is_raster(b) else None
    grids = Grids(call, leader, metric=True, about=() if leader else (call.layer(a), call.layer(b)))
    zone, none, words = zones(call, grids, a, "zoneField")
    kind, void, names = zones(call, grids, b, "classField")
    held = ~none & ~void
    if not held.any():
        raise Refused("The zones and the classes do not touch.")
    rows, columns = np.unique(zone[held]), np.unique(kind[held])
    table = np.zeros((len(rows), len(columns)))
    np.add.at(table, (np.searchsorted(rows, zone[held]), np.searchsorted(columns, kind[held])), 1)
    table *= grids.grid.width * grids.grid.height * grids.unit ** 2
    label, other = field_name(call, "zoneField") or "Value", field_name(call, "classField") or "Value"
    called = {int(c): names.get(int(c), int(c)) for c in columns}
    if call.flag("classesAsRows", yes=("CLASSES_AS_ROWS",)):
        call.table("outputTable", [
            {label: words.get(int(z), int(z)), (other if other.lower() != label.lower() else "Class"): called[int(c)], "Area": table[i, j]}
            for i, z in enumerate(rows) for j, c in enumerate(columns) if table[i, j] > 0])
        return
    fields = {int(c): str(called[int(c)]) if isinstance(called[int(c)], str) else f"{other}_{called[int(c)]}".replace("-", "m") for c in columns}
    call.table("outputTable", [{label: words.get(int(z), int(z)), **{fields[int(c)]: table[i, j] for j, c in enumerate(columns)}}
                               for i, z in enumerate(rows)])


# ---- masks, nibbling, NoData, copies

@task("ExtractByMask", "raster")
def extract_by_mask(call):
    name = "inputMaskRasterOrFeatures"
    if call.has("analysisExtent"):
        sent = call.json("analysisExtent")
        if not isinstance(sent, dict):
            raise Refused("analysisExtent is an extent: {\"xmin\": …, \"ymin\": …, \"xmax\": …, \"ymax\": …}.")
        call.context = {**call.context, "extent": sent}
    grids = Grids(call, "inputRaster")
    values, empty = grids.bands("inputRaster", nearest=True)
    outside = grids.band(name, nearest=True)[1] if call.is_raster(name) else grids.burn(name)[1]
    if outside.all():
        raise Refused("The mask does not touch the image.")
    if not call.has("analysisExtent"):
        outside, values, empty = crop(grids, outside, values, empty)
    if call.choice("extractionArea", ("INSIDE", "OUTSIDE"), "INSIDE") == "OUTSIDE":
        outside = ~outside
    grids.write("outputRaster", values, empty | outside, call.about("inputRaster").get("bands"))
    _keep_classes(call, "inputRaster", "outputRaster")


def _keep_classes(call, name, result):
    known = classes_of(call, name)
    if known:
        say_classes(call, result, [(v, n, c) for v, (n, c) in sorted(known.items())])


@task("Nibble", "raster")
def nibble(call):
    from . import sa
    grids = Grids(call, "inputRaster")
    raster = grids.raster(*grids.band("inputRaster", nearest=True))
    mask = grids.raster(*grids.band("inputMaskRaster", nearest=True))
    within = grids.raster(*grids.band("inputZoneRaster", nearest=True)) if call.given("inputZoneRaster") else None
    found = sa.Nibble(raster, mask, "ALL_VALUES" if call.flag("nibbleValues", True, yes=("ALL_VALUES",)) else "DATA_ONLY",
                      "PROCESS_NODATA" if call.flag("nibbleNodata", yes=("PROCESS_NODATA",)) else "PRESERVE_NODATA", within)
    grids.give("outputRaster", found)
    _keep_classes(call, "inputRaster", "outputRaster")


@task("DefineNodata", "raster")
def define_nodata(call):
    """A copy of the image in which the values named are NoData. INFERRED: ArcGIS changes the image service itself; here
    the image is left as it is and the answer is a new one."""
    grids = Grids(call, "inputRaster")
    values, empty = grids.bands("inputRaster", nearest=True)
    sent = call.json("nodata")
    if not isinstance(sent, dict) or not (sent.get("noDataValues") or sent.get("includedRanges")):
        raise Refused('nodata is {"noDataValues": [0]} or {"includedRanges": [0, 255]}.')
    several = len(values)
    void = np.zeros(values.shape, bool)
    if sent.get("noDataValues"):
        each = [float(v) for v in np.ravel(sent["noDataValues"])]
        each = each * several if len(each) == 1 else each
        if len(each) != several:
            raise Refused(f"noDataValues holds one value, or one for each of the {several} bands.")
        void |= values == np.array(each)[:, None, None]
    if sent.get("includedRanges"):
        limits = [float(v) for v in np.ravel(sent["includedRanges"])]
        limits = limits * several if len(limits) == 2 else limits
        if len(limits) != 2 * several:
            raise Refused(f"includedRanges holds a least and a greatest value, or both for each of the {several} bands.")
        low, high = np.array(limits[::2])[:, None, None], np.array(limits[1::2])[:, None, None]
        void |= (values < low) | (values > high)
    if call.flag("compositeValue"):
        void = np.broadcast_to(void.all(0), values.shape)
    grids.write("outputRaster", values, empty | void, call.about("inputRaster").get("bands"))
    _keep_classes(call, "inputRaster", "outputRaster")


@task("CopyRaster", "raster")
def copy_raster(call):
    """The image on another grid: another cell size, coordinate system or resampling, clipped to a shape."""
    import json as _json
    import shapely
    from ._hosted import _moved
    clip = call.json("clipSetting") or {}
    ring = clip.get("ClippingGeometry") or clip.get("clippingGeometry") if isinstance(clip, dict) else None
    size = call.json("outputCellsize")
    context = dict(call.context)
    if isinstance(size, dict) and size.get("x"):
        context.setdefault("cellSize", size["x"])
    elif size:
        context.setdefault("cellSize", size)
    if isinstance(clip, dict) and isinstance(clip.get("extent"), dict):
        context.setdefault("extent", clip["extent"])
    call.context = context
    grids = Grids(call, "inputRaster")
    how = call.choice("resamplingMethod", ("Nearest", "Bilinear", "Cubic", "Majority"), "Nearest")
    values, empty = grids.bands("inputRaster", how=how.lower())
    if ring:
        import pyproj
        from ._geometry import AsShape
        shape = AsShape(ring if not isinstance(ring, str) else _json.loads(ring), True)._shape
        srid = int((ring.get("spatialReference") or {}).get("latestWkid") or (ring.get("spatialReference") or {}).get("wkid") or grids.grid.srid)
        shape = _moved([shape], pyproj.Transformer.from_crs(3857 if srid == 102100 else srid, grids.grid.srid, always_xy=True))[0]
        if shape is None or shapely.is_empty(shape):
            raise Refused("clipSetting's geometry is empty.")
        outside = grids.burnt([shape], [1])[1]
        outside, values, empty = crop(grids, outside, values, empty)
        empty = empty | outside
    grids.write("outputRaster", values, empty, call.about("inputRaster").get("bands"))
    _keep_classes(call, "inputRaster", "outputRaster")


# ---- features and images

@task("ConvertFeatureToRaster", "raster")
def feature_to_raster(call):
    layer = call.layer("inputFeature")
    grids = Grids(call, about=(layer,))
    field = field_name(call, "valueField")
    if not field:
        values, empty = grids.burn("inputFeature")
        return grids.write("outputRaster", values.astype(np.int32), empty)
    known = layer.field(field, "valueField")
    if any(isinstance(r.get(known), str) for r in layer.rows):
        numbers, words = codes(layer, field, "valueField")
        values, empty = grids.burn("inputFeature", numbers)
        grids.write("outputRaster", values.astype(np.int32), empty)
        return say_classes(call, "outputRaster", [(v, w, None) for v, w in words.items()])
    numbers = layer.numbers(field, "valueField")
    values, empty = grids.burn("inputFeature", numbers)
    some = numbers[np.isfinite(numbers)]
    whole = len(some) and np.all(some == np.round(some)) and np.abs(some).max() < 2 ** 31
    grids.write("outputRaster", values.astype(np.int32 if whole else np.float32), empty)


POINTS = 2_000_000


@task("ConvertRasterToFeature", "raster")
def raster_to_feature(call):
    import shapely
    grids = Grids(call, "inputRaster")
    values, empty = grids.band("inputRaster", nearest=True)
    kind = call.choice("outputType", ("Point", "Line", "Polygon"), "Point")
    whole = np.issubdtype(values.dtype, np.integer)
    if kind != "Point" and not whole:
        raise Refused(f"inputRaster holds fractions; {kind.lower()}s are made of whole numbers only.")
    known = classes_of(call, "inputRaster")
    field = field_name(call, "field") or "Value"

    def named(value):
        out = {"gridcode" if whole else "grid_code": int(value) if whole else float(value)}
        if field.lower() not in ("value", "") and known:
            out[field] = known.get(int(value), (None, None))[0]
        return out
    g = grids.grid
    if kind == "Point":
        rows, columns = np.nonzero(~empty)
        if len(rows) > POINTS:
            raise Refused(f"The image has {len(rows):,} cells with a value; at most {POINTS:,} points are written. Ask for a larger cell "
                          "size in context.")
        shapes = shapely.points(g.left + (columns + 0.5) * g.width, g.top - (rows + 0.5) * g.height)
        return grids.lines("outputFeatures", shapes, [named(v) for v in values[rows, columns]])
    smooth = call.flag("simplifyLinesOrPolygons", True, yes=("SIMPLIFY",))
    if kind == "Line":
        found = _centre_lines(values, empty | (values == 0), g)
        if not found:
            raise Refused("No cell has a value other than zero, so there is no line.")
        shapes = np.array([s for s, _ in found], object)
        shapes = shapely.simplify(shapes, max(g.width, g.height) * 0.75) if smooth else shapes
        return grids.lines("outputFeatures", shapes, [named(v) for _, v in found])
    found = grids.polygons(values.astype(np.int32), empty)
    shapes, held = np.array([s for s, _ in found], object), [int(v) for _, v in found]
    if smooth and len(shapes):
        # Neighbours are simplified together, so no gap opens between them (GEOS's coverage simplification).
        thin = shapely.coverage_simplify(shapes, max(g.width, g.height) * 1.5)
        shapes = np.where(shapely.is_empty(thin) | ~shapely.is_valid(thin), shapes, thin)
    if call.flag("createMultipartFeatures", yes=("MULTIPLE_OUTER_PART",)):
        parts = {}
        for s, v in zip(shapes, held):
            parts.setdefault(v, []).append(s)
        held = sorted(parts)
        shapes = np.array([shapely.multipolygons(shapely.get_parts(np.array(parts[v], object))) for v in held], object)
    most = call.whole("maxVerticesPerFeature", None, 4)
    if most:
        pieces = [(p, v) for s, v in zip(shapes, held) for p in _diced(s, most)]
        shapes, held = np.array([p for p, _ in pieces], object), [v for _, v in pieces]
    grids.lines("outputFeatures", shapes, [named(v) for v in held])


def _diced(shape, most):
    """The polygon cut in halves until no piece has more than ``most`` vertices."""
    import shapely
    if shapely.get_num_coordinates(shape) <= most + 1:
        return [shape]
    a, b, c, d = shape.bounds
    boxes = ((shapely.box(a, b, (a + c) / 2, d), shapely.box((a + c) / 2, b, c, d)) if c - a > d - b
             else (shapely.box(a, b, c, (b + d) / 2), shapely.box(a, (b + d) / 2, c, d)))
    out = []
    for box in boxes:
        for piece in shapely.get_parts(shapely.intersection(shape, box)):
            if shapely.get_dimensions(piece) == 2 and piece.area > 0:
                out += _diced(piece, most)
    return out or [shape]


def _centre_lines(values, empty, g):
    """Lines along the middles of the cells of each value: the cells thinned to a width of one (Zhang and Suen 1984) and
    followed from end to end and from crossing to crossing."""
    import shapely
    out = []
    for value in np.unique(values[~empty]):
        on = _thinned(np.pad(~empty & (values == value), 1))
        cells = {(int(r), int(c)) for r, c in zip(*np.nonzero(on))}

        def beside(cell):
            r, c = cell
            straight = [(r + a, c + b) for a, b in ((0, 1), (1, 0), (0, -1), (-1, 0)) if (r + a, c + b) in cells]
            # A diagonal step only where no two straight ones make it.
            return straight + [(r + a, c + b) for a, b in ((1, 1), (1, -1), (-1, 1), (-1, -1))
                               if (r + a, c + b) in cells and (r + a, c) not in cells and (r, c + b) not in cells]
        links = {cell: beside(cell) for cell in cells}
        ends = [c for c in cells if len(links[c]) != 2]
        used = set()

        def follow(a, b):
            line = [a, b]
            used.update(((a, b), (b, a)))
            while len(links[line[-1]]) == 2:
                on_ = next((n for n in links[line[-1]] if n != line[-2]), None)
                if on_ is None or (line[-1], on_) in used:
                    break
                used.update(((line[-1], on_), (on_, line[-1])))
                line.append(on_)
            return line
        lines = [follow(a, b) for a in sorted(ends) for b in links[a] if (a, b) not in used]
        lines += [follow(a, b) for a in sorted(cells) for b in links[a] if (a, b) not in used]
        for line in lines:
            rc = np.array(line, float) - 1
            out.append((shapely.linestrings(np.column_stack([g.left + (rc[:, 1] + 0.5) * g.width, g.top - (rc[:, 0] + 0.5) * g.height])), value))
    return out


def _thinned(on):
    on = on.copy()
    while True:
        changed = False
        for turn in (0, 1):
            p = [np.roll(on, s, (0, 1)) for s in ((1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1), (0, 1), (1, 1))]
            around = sum(q.astype(np.int8) for q in p)
            rises = sum((~p[i] & p[(i + 1) % 8]).astype(np.int8) for i in range(8))
            n, e, s, w = p[0], p[2], p[4], p[6]
            free = (~(n & e & s) & ~(e & s & w)) if turn == 0 else (~(n & e & w) & ~(n & s & w))
            gone = on & (around >= 2) & (around <= 6) & (rises == 1) & free
            if gone.any():
                on &= ~gone
                changed = True
        if not changed:
            return on


# ---- surfaces from points

@task("CalculateDensity", "raster")
def density(call):
    """Silverman's (1986) quartic kernel over points, or along lines; a polygon counts at its centre (INFERRED)."""
    import shapely
    from ._hosted_features import _silverman, kernel_density, weighted_points
    name = "inputPointOrLineFeatures"
    layer = call.layer(name)
    grids = Grids(call, metric=True, about=(layer,))
    layer, shapes = grids.shapes(name)
    lines = layer.dimension == 1
    if layer.dimension == 2:
        shapes = shapely.centroid(shapes)
    weight = np.ones(len(layer))
    field = field_name(call, "countField")
    if field and field.upper() != "NONE":
        weight = np.nan_to_num(layer.numbers(field, "countField"))
        if (weight < 0).any() or weight.sum() == 0:
            raise Refused("countField holds negative values, or nothing but zeros.")
    xy, mass = weighted_points(shapes, weight, lines)
    g, unit = grids.grid, grids.unit
    radius = grids.length("searchDistance") or _silverman(xy, mass, len(layer) if lines else weight.sum())
    call.say(f"Search distance: {radius * unit:,.0f} metres.")
    cell = g.width
    if radius < cell:
        raise Refused("searchDistance is smaller than a cell; give a longer one or a smaller cell size.")
    if radius / cell > 5000:
        raise Refused("searchDistance spans more than 5,000 cells; ask for a larger cell size.")
    if call.given("inBarriers"):
        values = _density_around(call, grids, xy, mass, radius)
    else:
        values = kernel_density(xy, mass, radius, cell, g.left, g.top, g.rows, g.columns)
    per = call.choice("outputAreaUnits", ("SQUARE_KILOMETERS", "SQUARE_MILES"), "SQUARE_KILOMETERS")
    values *= SQUARE_METRES[_unit(per.replace("_", ""))] / unit ** 2 / ((METRES["mile" if "MILE" in per else "kilometer"] / unit) if lines else 1)
    empty = grids.mask if grids.mask is not None else np.zeros(values.shape, bool)
    grids.write("outputRaster", np.maximum(values, 0).astype(np.float32), empty)


def _density_around(call, grids, xy, mass, radius):
    """The kernel measured along the shortest way round the barriers, over the grid's sixteen-neighbour graph."""
    from scipy.sparse import coo_matrix
    from scipy.sparse.csgraph import dijkstra
    g = grids.grid
    wall = ~grids.burn("inBarriers")[1]
    if len(xy) > 5000 or g.rows * g.columns > 1_000_000:
        raise Refused("With inBarriers a density takes at most 5,000 points and 1,000,000 cells; ask for a larger cell size.")
    cells = np.arange(g.rows * g.columns).reshape(g.rows, g.columns)
    a, b, w = [], [], []
    for dr, dc in ((0, 1), (1, 0), (1, 1), (1, -1), (1, 2), (2, 1), (1, -2), (2, -1)):
        c0, c1 = max(0, -dc), g.columns - max(0, dc)
        here, there = cells[: g.rows - dr, c0:c1], cells[dr:, c0 + dc:c1 + dc]
        open_ = ~wall.ravel()[here] & ~wall.ravel()[there]
        if abs(dr) + abs(dc) > 1:
            # A step between cells that touch at a corner, or jumps one, passes the cells beside it: none may be wall.
            for r, c in ({(0, dc), (dr, 0)} if max(abs(dr), abs(dc)) == 1 else {(0, int(np.sign(dc))), (dr - int(dr > 1), dc - int(np.sign(dc)) * (abs(dc) > 1)), (1, int(np.sign(dc)))}):
                open_ &= ~wall.ravel()[cells[r: g.rows - dr + r, c0 + c:c1 + c]]
        a.append(here[open_])
        b.append(there[open_])
        w.append(np.full(open_.sum(), math.hypot(dr * g.height, dc * g.width)))
    size = cells.size
    graph = coo_matrix((np.concatenate(w), (np.concatenate(a), np.concatenate(b))), (size, size)).tocsr()
    row = np.clip(((g.top - xy[:, 1]) / g.height).astype(int), 0, g.rows - 1)
    column = np.clip(((xy[:, 0] - g.left) / g.width).astype(int), 0, g.columns - 1)
    start, back = np.unique(cells[row, column], return_inverse=True)
    weight = np.bincount(back.ravel(), mass)
    out = np.zeros(size)
    for i in range(0, len(start), 50):
        far = dijkstra(graph, directed=False, indices=start[i:i + 50], limit=radius)
        near = np.where(np.isfinite(far), far, radius)
        out += ((1 - (near / radius) ** 2) ** 2 * (near < radius) * weight[i:i + 50, None]).sum(0)
    out *= 3 / (math.pi * radius ** 2)
    out[wall.ravel()] = 0
    return out.reshape(g.rows, g.columns)


@task("InterpolatePoints", "raster")
def interpolate(call):
    """Ordinary kriging whose semivariogram is fitted locally: one model for every ``sizeOfLocalModels`` points, the
    three nearest models blended at each cell. INFERRED: the page names empirical Bayesian kriging, whose simulated
    semivariograms are not published in full."""
    import shapely
    from scipy.cluster.vq import kmeans2
    from scipy.spatial import cKDTree
    from ._hosted_features import Kriging
    name = "inputPointFeatures"
    layer = call.layer(name, (0,))
    values = layer.numbers(field_name(call, "interpolateField") or "", "interpolateField")
    grids = Grids(call, metric=True, about=(layer,))
    layer, shapes = grids.shapes(name)
    good = np.isfinite(values)
    xy = shapely.get_coordinates(shapely.centroid(shapes[good]))
    xy, where = np.unique(xy, axis=0, return_inverse=True)
    z = np.bincount(where.ravel(), values[good]) / np.bincount(where.ravel())
    if len(xy) < 10:
        raise Refused(f"There are {len(xy)} places with a value; interpolation needs at least 10.")
    speed = call.choice("optimizeFor", ("SPEED", "BALANCE", "ACCURACY"), "BALANCE")
    size = call.whole("sizeOfLocalModels", {"SPEED": 50, "BALANCE": 75, "ACCURACY": 200}[speed], 30, 500)
    near = min(call.whole("numberOfNeighbors", {"SPEED": 8, "BALANCE": 12, "ACCURACY": 20}[speed], 1, 64), len(xy))
    ordered = np.sort(z)
    normal = None
    if call.flag("transformData"):
        from scipy.special import ndtri
        normal = ndtri((np.arange(len(z)) + 0.5) / len(z))
        z = np.interp(z, ordered, normal)
    count = max(1, round(len(xy) / size * 1.5))
    if count > 1:
        centres = np.unique(kmeans2(xy, count, seed=1, minit="++")[0], axis=0)
        centres = centres[np.isfinite(centres).all(1)]
        nearest = cKDTree(xy).query(centres, k=min(size, len(xy)))[1]
        models = []
        for own in nearest:
            whole = Kriging(xy, z) if len(own) == len(xy) else Kriging(xy[own], z[own])
            whole.xy, whole.z, whole.tree = xy, z, models[0].tree if models else cKDTree(xy)
            models.append(whole)
    else:
        centres, models = xy.mean(0)[None], [Kriging(xy, z)]
    g = grids.grid
    if g.rows * g.columns > 4_000_000:
        raise Refused("An interpolation works on at most 4,000,000 cells; ask for a larger cell size.")
    gx, gy = np.meshgrid(g.left + (np.arange(g.columns) + 0.5) * g.width, g.top - (np.arange(g.rows) + 0.5) * g.height)
    empty = grids.mask if grids.mask is not None else np.zeros(gx.shape, bool)
    places = np.column_stack([gx[~empty], gy[~empty]])
    blend = min(3, len(models))
    far, which = cKDTree(centres).query(places, k=blend)
    far, which = far.reshape(-1, blend), which.reshape(-1, blend)
    share = 1 / np.maximum(far, g.width) ** 2
    share /= share.sum(1, keepdims=True)
    guess, wide = np.zeros(len(places)), np.zeros(len(places))
    for i, model in enumerate(models):
        rows, column = np.nonzero(which == i)
        if len(rows):
            value, error = model.predict(places[rows], near)
            np.add.at(guess, rows, share[rows, column] * value)
            np.add.at(wide, rows, share[rows, column] * error)
    if normal is not None:
        high, low = np.interp(guess + wide, normal, ordered), np.interp(guess - wide, normal, ordered)
        guess, wide = np.interp(guess, normal, ordered), (high - low) / 2
    for result, found in (("outputRaster", guess), ("outputErrorRaster", wide)):
        if result == "outputErrorRaster" and not call.flag("outputPredictionError"):
            continue
        cells = np.zeros(gx.shape, np.float32)
        cells[~empty] = found
        grids.write(result, cells, empty)
    call.say(f"{len(models)} local model{'s' if len(models) > 1 else ''} of about {min(size, len(xy))} points, {near} neighbours for each cell.")


# ---- segments and classes

@task("Segment", "raster")
def segment(call):
    from ._segment import SegmentMeanShift
    grids = Grids(call, "inputRaster", cells=25_000_000)
    values, empty = grids.bands("inputRaster", nearest=True)
    bands = [int(v) for v in call.list("bandIndexes")] if call.has("bandIndexes") else None
    if bands is None and len(values) not in (1, 3):
        bands = [1, 2, 3][:len(values)] if len(values) >= 3 else [1]
    if bands and max(bands) > len(values):
        raise Refused(f"bandIndexes names band {max(bands)}; the image has {len(values)}.")
    picked = np.array([b - 1 for b in bands]) if bands else slice(None)
    source = grids.raster(values[picked] if len(values) > 1 else values[0], empty[picked].any(0) if len(values) > 1 else empty[0])
    found = SegmentMeanShift(source, call.number("spectralDetail", 15.5, 1, 20), call.whole("spatialDetail", 15, 1, 20),
                             call.whole("minimumSegmentSizeInPixels", 20, 1), None, call.whole("maximumSegmentSizeInPixels", -1, -1))
    grids.give("outputRaster", found)


ATTRIBUTES = ("COLOR", "MEAN", "STD", "COUNT", "COMPACTNESS", "RECTANGULARITY")


def _spectrum(call, grids, segmented, attributes):
    """The bands a classifier reads: the image's own, and each cell's segment's attributes when segments are given."""
    values, empty = grids.bands("inputRaster", nearest=True)
    names = [f"Band_{k + 1}" for k in range(len(values))]
    stack, void = [values.astype(np.float64)], empty.any(0)
    if segmented:
        from ._segment import ComputeSegmentAttributes
        cut, gone = grids.bands(segmented, nearest=True)
        if len(cut) not in (1, 3):
            raise Refused(f"{segmented} is a segmented image of one or three bands, as Segment writes.")
        table = ComputeSegmentAttributes(grids.raster(cut if len(cut) > 1 else cut[0], gone.any(0)),
                                         grids.raster(values if len(values) > 1 else values[0], void), ";".join(attributes))
        rows = {r[0]: r for r in table._rat.rows}
        index = np.where(table._mask, 0, table._array).astype(np.int64)
        for k, (name, *_) in enumerate(table._rat.fields):
            if k == 0:
                continue
            by = np.zeros(int(index.max()) + 1)
            for v, row in rows.items():
                by[v] = row[k] if row[k] is not None else 0
            stack.append(by[index][None])
            names.append(name)
        void = void | gone.any(0)
    return np.concatenate(stack), void, names


@task("TrainClassifier", "raster")
def train_classifier(call):
    """Learns the classes of an image from samples; the answer is the definition Classify takes. INFERRED: the definition
    is this server's own document, since Esri does not publish an .ecd's layout."""
    import json as _json
    import os
    from . import _classify
    from ._hosted import _read_esri
    from ._hosted_forest import Forest
    sent = call.json("inputTrainingSampleJSON")
    if not isinstance(sent, dict):
        raise Refused("inputTrainingSampleJSON is a feature set whose features have a Classname and a Classvalue.")
    samples = _read_esri(sent, "inputTrainingSampleJSON").valid() if sent.get("type") != "FeatureCollection" else None
    if samples is None:
        from ._hosted import _read_features
        path = os.path.join(call.directory, "_samples.geojson")
        with open(path, "w", encoding="utf-8") as out:
            _json.dump(sent, out)
        samples = _read_features(path, "inputTrainingSampleJSON").valid()
    if not len(samples):
        raise Refused("inputTrainingSampleJSON has no samples with a shape.")
    grids = Grids(call, "inputRaster")
    how = call.json("classifierParameters")
    if isinstance(how, str):
        how = {"method": how}
    if not isinstance(how, dict) or str(how.get("method", "")).lower() not in ("rt", "svm", "mlc", "knn"):
        raise Refused('classifierParameters is {"method": "rt" | "svm" | "mlc" | "knn", "params": {…}}.')
    method = str(how["method"]).lower()
    params = {str(k).lower(): v for k, v in (how.get("params") or {}).items()}
    segmented = "segmentedRaster" if call.given("segmentedRaster") else None
    attributes = [a.upper() for a in call.list("segmentAttributes")] or ["COLOR", "MEAN"]
    for a in attributes:
        if a not in ATTRIBUTES:
            raise Refused(f"segmentAttributes are of {', '.join(ATTRIBUTES)}; '{a}' was sent.")
    values, void, names = _spectrum(call, grids, segmented, attributes)
    import pyproj
    from ._hosted import _moved
    shapes = _moved(samples.shapes, pyproj.Transformer.from_crs(4326, grids.grid.srid, always_xy=True)) if grids.grid.srid != 4326 else samples.shapes
    value, name = samples.field("classvalue", "inputTrainingSampleJSON"), samples.field("classname", "inputTrainingSampleJSON")
    held = grids.written(shapes, [{"classvalue": int(r[value]), "classname": str(r[name])} for r in samples.rows])
    labels, called = _classify._training(held, grids.grid, "TrainClassifier")
    most = int(float(params.get("maxsampleclass", 1000 if method != "svm" else 500)))
    path = os.path.join(call.directory, "definition.ecd")
    raster = grids.raster(values, void)
    if method == "rt":
        x, y = _classify._samples(np.moveaxis(values, 0, -1), void, labels, most)
        numbers = np.unique(y)
        if len(numbers) < 2:
            raise Refused("The samples hold one class; a classifier needs two or more.")
        forest = Forest.train(x, np.searchsorted(numbers, y), min(500, max(1, int(float(params.get("maxnumtrees", 50))))),
                              min(60, max(1, int(float(params.get("maxtreedepth", 30))))), len(numbers))
        document = {"format": "grapy-ecd", "version": 1, "classifier": "RandomTrees", "bands": len(values), "additional_bands": 0,
                    "classes": [{"value": int(v), "name": called[int(v)], "count": int((y == v).sum())} for v in numbers],
                    "forest": forest.document()}
    else:
        if method == "mlc":
            _classify.TrainMaximumLikelihoodClassifier(raster, held, path)
        elif method == "svm":
            _classify.TrainSupportVectorMachineClassifier(raster, held, path, None, most)
        else:
            _classify.TrainKNearestNeighborClassifier(raster, held, path, None, int(float(params.get("numofneighbors", 1))), most)
        with open(path, encoding="utf-8") as read:
            document = _json.load(read)
    fields = {f.lower(): f for f in samples.fields}
    if {"red", "green", "blue"} <= set(fields):
        colours = {int(r[value]): [int(float(r.get(fields[c]) or 0)) for c in ("red", "green", "blue")] for r in samples.rows}
        for c in document["classes"]:
            c["color"] = colours.get(c["value"])
    document["variables"] = names
    if segmented:
        document["segmentAttributes"] = attributes
    call.value("output_Classifier_Definition", document)
    call.say(f"{sum(c.get('count', 0) for c in document['classes']):,} cells in {len(document['classes'])} classes: "
             + ", ".join(c["name"] for c in document["classes"]) + ".")


@task("Classify", "raster")
def classify(call):
    from . import _classify
    from ._hosted_forest import Forest
    document = call.json("inputClassifierDefinition")
    if not isinstance(document, dict) or document.get("format") != "grapy-ecd":
        raise Refused("inputClassifierDefinition is the document TrainClassifier answered; a definition from ArcGIS Pro cannot be read, "
                      "since its layout is not published.")
    segmented = document.get("segmentAttributes")
    if segmented and not call.given("additionalInputRaster"):
        raise Refused("This classifier was trained with segments, so additionalInputRaster, the segmented image, is needed.")
    grids = Grids(call, "inputRaster")
    values, void, _ = _spectrum(call, grids, "additionalInputRaster" if segmented else None, segmented or ())
    if len(values) != document["bands"]:
        raise Refused(f"The classifier was trained on {document['bands']} bands; this image gives {len(values)}.")
    kinds = [c["value"] for c in document["classes"]]
    if document["classifier"] == "RandomTrees":
        index = np.zeros(void.shape, np.int64)
        index[~void] = Forest.read(document["forest"]).predict(np.moveaxis(values, 0, -1)[~void])
    else:
        index = _classify._classify(np.moveaxis(values, 0, -1), void, grids.grid, document, "Classify")._array
    grids.write("outputRaster", np.where(void, 0, np.array(kinds)[np.where(void, 0, index)]).astype(np.int32), void)
    say_classes(call, "outputRaster", [(c["value"], c["name"], c.get("color")) for c in document["classes"]])


@task("ComputeChangeRaster", "raster")
def change(call):
    from ._change import ComputeChangeRaster
    grids = Grids(call, "inputFromRaster")
    kind = call.choice("computeChangeMethod", ("DIFFERENCE", "RELATIVE_DIFFERENCE", "CATEGORICAL_DIFFERENCE", "SPECTRAL_EUCLIDEAN_DISTANCE",
                                               "SPECTRAL_ANGLE_DIFFERENCE", "BAND_WITH_MOST_CHANGE"), "DIFFERENCE")
    named = kind == "CATEGORICAL_DIFFERENCE"
    pair = []
    for name in ("inputFromRaster", "inputToRaster"):
        values, empty = grids.bands(name, nearest=named, which=(1,) if named else None)
        pair.append(grids.raster(values if len(values) > 1 else values[0], empty if len(values) > 1 else empty[0]))
        if named:
            with_table(call, pair[-1], name)
    if len(pair[0]._arrays) != len(pair[1]._arrays):
        raise Refused("The two images have different numbers of bands.")
    found = ComputeChangeRaster(*pair, kind, call.list("fromClasses") or None, call.list("toClasses") or None,
                                call.choice("filterMethod", ("ALL", "CHANGED_PIXELS_ONLY", "UNCHANGED_PIXELS_ONLY"), "ALL"),
                                call.choice("transitionClassColors", ("AVERAGE", "FROM_COLOR", "TO_COLOR"), "AVERAGE"))
    grids.give("outputRaster", found)
    if named and found._rat is not None:
        fields = [f[0] for f in found._rat.fields]
        colour = [fields.index(c) for c in ("Red", "Green", "Blue")] if "Red" in fields else None
        say_classes(call, "outputRaster", [(r[0], r[fields.index("Class_name")], [r[k] for k in colour] if colour else None)
                                           for r in found._rat.rows])


# ---- the best regions of a suitability surface

SHAPES = ("CIRCLE", "ELLIPSE", "EQUILATERAL_TRIANGLE", "SQUARE", "PENTAGON", "HEXAGON", "OCTAGON")
WORTH = ("HIGHEST_AVERAGE_VALUE", "HIGHEST_SUM", "HIGHEST_MEDIAN_VALUE", "HIGHEST_VALUE", "LOWEST_VALUE", "GREATEST_CORE_AREA",
         "HIGHEST_SUM_OF_CORE_UTILITY_VALUES", "GREATEST_EDGE")
SEEDS = 3600


def _reach(shape, turn, dx, dy, area):
    """How far a cell lies from the seed in units of the shape's own edge: 1 on the outline of a shape of ``area``."""
    angle = math.radians(turn)
    a, b = dx * math.cos(angle) - dy * math.sin(angle), dx * math.sin(angle) + dy * math.cos(angle)
    if shape == "CIRCLE":
        return np.hypot(a, b) / math.sqrt(area / math.pi)
    if shape == "ELLIPSE":
        # Twice as long north to south as it is wide (INFERRED: the page gives no proportion).
        short = math.sqrt(area / (2 * math.pi))
        return np.hypot(a / short, b / (2 * short))
    sides = {"EQUILATERAL_TRIANGLE": 3, "SQUARE": 4, "PENTAGON": 5, "HEXAGON": 6, "OCTAGON": 8}[shape]
    inner = math.sqrt(area / (sides * math.tan(math.pi / sides)))
    out = np.full(np.shape(a), -np.inf)
    for k in range(sides):
        way = math.pi + 2 * math.pi * k / sides      # one side lies to the south, so a corner or a side points north
        out = np.maximum(out, a * math.sin(way) + b * math.cos(way))
    return out / inner


@task("LocateRegions", "raster")
def locate_regions(call):
    """The best regions of a suitability surface: from many seeds a region is grown in which each cell is worth its
    suitability and what it does for the region's shape, and the best that keep the distances asked for are taken.
    INFERRED: every region has the same share of the total area, held within the least and greatest a region may have;
    a combination is sought from each of the best candidates rather than among all of them."""
    from scipy import ndimage
    from ._raster import _Grid
    grids = Grids(call, "inputRaster", metric=True)
    whole = grids.grid
    full, full_empty = grids.band("inputRaster")
    full = np.where(full_empty, 0, full).astype(float)
    count = whole.rows * whole.columns
    goal = {"LOW": 147_456, "MEDIUM": 262_144, "HIGH": 589_824, "MAXIMUM": count,
            "BASED_ON_INPUT": count if count <= 500_000 else 147_456}[
        call.choice("regionResolution", ("BASED_ON_INPUT", "LOW", "MEDIUM", "HIGH", "MAXIMUM"), "BASED_ON_INPUT")]
    if goal > 4_000_000:
        raise Refused("regionResolution MAXIMUM works on at most 4,000,000 cells; ask for a larger cell size or a lower resolution.")
    held = ~full_empty
    taken = np.zeros(held.shape, bool)
    if call.given("inExistingRegions"):
        taken = ~grids.either("inExistingRegions")[1]
        taken &= held
    if count > goal:
        size = math.sqrt(count / goal)
        rows, columns = max(1, round(whole.rows / size)), max(1, round(whole.columns / size))
        grid = _Grid(whole.left, whole.top, whole.width * whole.columns / columns, whole.height * whole.rows / rows, rows, columns, whole.srid)
        z, empty = grids.placed(full, full_empty, whole, nearest=False, grid=grid)
        existing = ~grids.placed(np.ones(taken.shape), ~taken, whole, nearest=True, grid=grid)[1] if taken.any() else np.zeros(z.shape, bool)
    else:
        grid, z, empty, existing = whole, full, full_empty, taken
    if empty.all():
        raise Refused("inputRaster has no values.")
    free = ~empty & ~existing
    cell = grid.width * grid.height
    per = grids.unit ** -2
    unit = call.choice("areaUnits", ("SQUARE_MAP_UNITS", "SQUARE_MILES", "SQUARE_KILOMETERS", "HECTARES", "ACRES", "SQUARE_METERS",
                                     "SQUARE_YARDS", "SQUARE_FEET"), "SQUARE_MAP_UNITS")
    scale = 1.0 if unit == "SQUARE_MAP_UNITS" else area_unit(unit.replace("_", "")) * per
    several = call.whole("numberOfRegions", 1, 1, 30)
    total = (call.number("totalArea", None, 0) or 0) * scale or 0.1 * (~empty).sum() * cell
    least, greatest = (call.number(n, None, 0) for n in ("minimumArea", "maximumArea"))
    area = total / several
    if least and greatest and least > greatest:
        raise Refused("minimumArea is greater than maximumArea.")
    if least and least * scale > area or greatest and greatest * scale < area:
        raise Refused(f"totalArea shared among {several} regions gives each {area / scale:,.4g}, outside minimumArea and maximumArea.")
    cells = max(1, round(area / cell))
    if cells * several > free.sum():
        raise Refused("totalArea is more than the area that is free.")
    apart = call.length("minimumDistance", "distanceUnits", default=0.0) / grids.unit
    near = call.length("maximumDistance", "distanceUnits")
    near = near / grids.unit if near else None
    shape = call.choice("regionShape", SHAPES, "CIRCLE")
    turn = call.number("regionOrientation", 0.0, 0, 360)
    trade = call.number("shapeTradeoff", 50.0, 0, 100) / 100
    worth = call.choice("evaluationMethod", WORTH, "HIGHEST_AVERAGE_VALUE")
    around = np.ones((3, 3), bool) if call.choice("numberOfNeighbors", ("FOUR", "EIGHT"), "EIGHT") == "EIGHT" else None
    filled = call.flag("noIslands", True, yes=("NO_ISLANDS",))
    if apart > 0 and existing.any():
        free = free & (ndimage.distance_transform_edt(~existing, sampling=(grid.height, grid.width)) >= apart)
    low, high = z[free].min(initial=np.inf), z[free].max(initial=-np.inf)
    good = (z - low) / (high - low) if high > low else np.ones(z.shape)
    asked = call.choice("regionSeeds", ("BASED_ON_INPUT", "SMALL", "MEDIUM", "LARGE", "MAXIMUM"), "BASED_ON_INPUT")
    n = int(free.sum())
    seeds = {"SMALL": min(1600, n // 10), "MEDIUM": min(2500, n // 5), "LARGE": min(3600, n * 3 // 10), "MAXIMUM": n}.get(
        asked, n if count <= 100_000 else min(1600, n // 10))
    # Growing from every cell of a large image takes hours and finds the regions its neighbours do.
    seeds = max(1, min(seeds, SEEDS, int(4e9 / (cells * 30 + 20_000) / 12)))
    places = _spread_seeds(free, good, seeds)
    call.say(f"{len(places):,} seeds, regions of {cells:,} cells on a grid of {grid.columns} × {grid.rows}.")
    reach = math.sqrt(cells * cell) * (1.6 if shape != "ELLIPSE" else 2.2) + 2 * grid.width

    def value(r, c, wide):
        """What each cell of the seed's surroundings is worth to its region."""
        h, w = int(wide / grid.height) + 1, int(wide / grid.width) + 1
        window = slice(max(0, r - h), r + h + 1), slice(max(0, c - w), c + w + 1)
        dy = (r - np.arange(window[0].start, min(grid.rows, window[0].stop))) * grid.height
        dx = (np.arange(window[1].start, min(grid.columns, window[1].stop)) - c) * grid.width
        far = _reach(shape, turn, *np.meshgrid(dx, dy), cells * cell)
        return window, trade * (1 - far) + (1 - trade) * good[window]

    def grown(r, c, open_, exact=False):
        window, score = value(r, c, reach)
        here = r - window[0].start, c - window[1].start
        can = open_[window]
        if can.sum() < cells or exact:
            window, score = value(r, c, reach * 2.5)
            here, can = (r - window[0].start, c - window[1].start), open_[window]
            if can.sum() < cells:
                return None
        if exact:
            part = _grow_exactly(score, can, here, cells, around is not None)
            return (window, part) if part.sum() == cells else None
        order = np.sort(score[can])
        a, b, best = 0, len(order) - cells, None
        while b >= a:
            m = (a + b + 1) // 2
            on = can & (score >= order[m])
            on[here] = True
            label, _ = ndimage.label(on, around)
            part = label == label[here]
            if part.sum() >= cells:
                best, a = part, m + 1
            else:
                b = m - 1
        return None if best is None else (window, best)

    def judged(window, part):
        inside = ndimage.binary_fill_holes(part) & ~empty[window] & ~existing[window] if filled else part
        v = z[window][inside]
        if worth in ("GREATEST_CORE_AREA", "HIGHEST_SUM_OF_CORE_UTILITY_VALUES"):
            core = ndimage.binary_erosion(np.pad(inside, 1), np.ones((3, 3)))[1:-1, 1:-1]
            return inside, float(core.sum()) if worth == "GREATEST_CORE_AREA" else float(z[window][core].sum())
        if worth == "GREATEST_EDGE":
            p = np.pad(inside, 1)
            edge = (p[1:] != p[:-1]).sum() * grid.width + (p[:, 1:] != p[:, :-1]).sum() * grid.height
            return inside, float(edge / (2 * math.sqrt(math.pi * inside.sum() * cell)))
        return inside, float({"HIGHEST_AVERAGE_VALUE": np.mean, "HIGHEST_SUM": np.sum, "HIGHEST_MEDIAN_VALUE": np.median,
                              "HIGHEST_VALUE": np.max, "LOWEST_VALUE": np.min}[worth](v))

    candidates = []
    for r, c in places:
        found = grown(int(r), int(c), free)
        if found:
            candidates.append((judged(*found)[1], int(r), int(c)))
    if not candidates:
        raise Refused(f"No contiguous free area holds a region of {area / scale:,.4g}.")
    candidates.sort(reverse=True)
    how = call.choice("selectionMethod", ("BASED_ON_NUMBER_OF_REGIONS", "COMBINATORIAL", "SEQUENTIAL"), "BASED_ON_NUMBER_OF_REGIONS")
    together = how == "COMBINATORIAL" or (how != "SEQUENTIAL" and several <= 8)

    def chosen(first):
        """The regions taken one after another, the best first, beginning with candidate ``first``."""
        open_, out, gained = free.copy(), np.zeros(z.shape, np.int32), 0.0
        far = ndimage.distance_transform_edt(~existing, sampling=(grid.height, grid.width)) if existing.any() and near else None
        for _, r, c in [candidates[first], *candidates]:
            if out.max(initial=0) == several:
                break
            if not open_[r, c] or (near and far is not None and far[r, c] > near + reach):
                continue
            found = grown(r, c, open_, exact=True)
            if not found:
                continue
            window, part = found
            if near and far is not None and far[window][part].min() > near:
                continue
            inside, gain = judged(window, part)
            inside &= open_[window]
            out[window][inside] = out.max() + 1
            gained += gain
            away = ndimage.distance_transform_edt(out == 0, sampling=(grid.height, grid.width))
            if near:
                far = away
            open_ &= (out == 0) & ((away > apart) if apart > 0 else True)
        return out.max(initial=0), gained, out

    best = None
    for first in range(min(12 if together and several > 1 else 1, len(candidates))):
        found = chosen(first)
        if best is None or found[:2] > best[:2]:
            best = found
    if best[0] < several:
        call.warn(f"{best[0]} of the {several} regions could be placed with these areas and distances.")
    if best[0] == 0:
        raise Refused("No region could be placed with these areas and distances.")
    out = best[2]
    if grid is not whole:
        out, gone = grids.placed(out, out == 0, grid, nearest=True, grid=whole)
        out = np.where(gone | full_empty, 0, out).astype(np.int32)
    grids.write("outputRaster", out, out == 0)


def _spread_seeds(free, good, count):
    """Seeds spread evenly over the free cells, the best cell of each neighbourhood."""
    rows, columns = np.nonzero(free)
    if len(rows) <= count:
        return np.column_stack([rows, columns])
    side = max(1.0, math.sqrt(len(rows) / count))
    block = (rows // side).astype(np.int64) * 1_000_003 + (columns // side).astype(np.int64)
    order = np.lexsort((-good[rows, columns], block))
    first = np.unique(block[order], return_index=True)[1]
    pick = order[first]
    if len(pick) > count:
        pick = pick[np.argsort(-good[rows[pick], columns[pick]])[:count]]
    return np.column_stack([rows[pick], columns[pick]])


def _grow_exactly(score, can, here, cells, eight):
    """Cell by cell, the neighbour worth most each time, until the region has its area."""
    import heapq
    part = np.zeros(can.shape, bool)
    seen = np.zeros(can.shape, bool)
    line = [(-score[here], *here)]
    seen[here] = True
    steps = ((0, 1), (1, 0), (0, -1), (-1, 0)) + (((1, 1), (1, -1), (-1, 1), (-1, -1)) if eight else ())
    rows, columns = can.shape
    held = 0
    while line and held < cells:
        _, r, c = heapq.heappop(line)
        part[r, c] = True
        held += 1
        for dr, dc in steps:
            a, b = r + dr, c + dc
            if 0 <= a < rows and 0 <= b < columns and can[a, b] and not seen[a, b]:
                seen[a, b] = True
                heapq.heappush(line, (-score[a, b], a, b))
    return part
