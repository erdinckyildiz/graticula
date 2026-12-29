"""The grid a hosted raster task works on, and what is read onto it (ADR-376 §5.5).

A task names the image it follows. The grid is that image's own, changed by the caller's ``context``: another cell size,
an extent, a coordinate system, the alignment of a snap raster, a mask. Every other input is brought onto that grid —
images by resampling, features by burning them into cells — so that the computation itself sees one grid and no choice.
"""
from __future__ import annotations

import math
import os

import numpy as np

from ._hosted import SQUARE_METRES, Plane, Refused, _moved, _unit, metres

CELLS = 100_000_000


class Grids:
    """The run's grid. ``leader`` names the image that sets it; ``metric`` asks for a coordinate system in which a
    distance is a distance: longitude and latitude, and Web Mercator away from the equator, are warped to UTM or an equal
    area reference first (INFERRED: ArcGIS leaves that to the caller, and refuses or answers in stretched metres)."""

    def __init__(self, call, leader=None, metric=False, cells=CELLS, about=(), side=250):
        from ._raster import _Grid
        self.call, self.context = call, call.context or {}
        self._made = 0
        native = None
        if leader is not None:
            import rasterio
            with rasterio.open(call.raster_file(leader)) as read:
                if read.crs is None or read.crs.to_epsg() is None:
                    raise Refused(f"{leader} has no coordinate system, so nothing can be measured on it.")
                native = _Grid(read.transform.c, read.transform.f, read.transform.a, -read.transform.e, read.height, read.width,
                               read.crs.to_epsg())
        elif not about:
            raise Refused("There is no input to take the output's extent from.")
        box = self._box(native, about)
        srid = self._srid(native, box, metric)
        cell = self._cell(native, srid, box, side)
        if native is not None and srid == native.srid and not self.context.get("extent") and not self.context.get("snapRaster") and (
                cell is None or (math.isclose(cell[0], native.width) and math.isclose(cell[1], native.height))):
            self.grid = native
        else:
            left, bottom, right, top = _placed(box, 4326, srid) if native is None or srid != native.srid or self.context.get("extent") else (
                native.left, native.bottom, native.right, native.top)
            width, height = cell
            ox, oy = self._snap(srid) or ((native.left, native.top) if native is not None and srid == native.srid else (0.0, 0.0))
            left, right = ox + math.floor((left - ox) / width + 1e-6) * width, ox + math.ceil((right - ox) / width - 1e-6) * width
            bottom, top = oy + math.floor((bottom - oy) / height + 1e-6) * height, oy + math.ceil((top - oy) / height - 1e-6) * height
            self.grid = _Grid(left, top, width, height, max(1, round((top - bottom) / height)), max(1, round((right - left) / width)), srid)
        if self.grid.rows * self.grid.columns > cells:
            raise Refused(f"This works on {self.grid.rows * self.grid.columns:,} cells, more than the {cells:,} it may; ask for a "
                          "larger cell size or a smaller extent in context.")
        self.native = native
        self.mask = self._mask()

    # ---- the grid's own parts

    def _box(self, native, about):
        """The extent in longitude and latitude."""
        import shapely
        sent = self.context.get("extent")
        if isinstance(sent, dict) and "xmin" in sent:
            wkid = _wkid(sent.get("spatialReference"), native.srid if native is not None else 4326)
            box = _placed((float(sent["xmin"]), float(sent["ymin"]), float(sent["xmax"]), float(sent["ymax"])), wkid, 4326)
            if native is not None:
                own = _placed((native.left, native.bottom, native.right, native.top), native.srid, 4326)
                box = max(box[0], own[0]), max(box[1], own[1]), min(box[2], own[2]), min(box[3], own[3])
                if box[0] >= box[2] or box[1] >= box[3]:
                    raise Refused("context's extent does not touch the input.")
            return box
        if native is not None:
            return _placed((native.left, native.bottom, native.right, native.top), native.srid, 4326)
        boxes = [shapely.total_bounds(layer.shapes) for layer in about if layer is not None and len(layer)]
        if not boxes:
            raise Refused("There is no input to take the output's extent from.")
        box = min(b[0] for b in boxes), min(b[1] for b in boxes), max(b[2] for b in boxes), max(b[3] for b in boxes)
        room = max(box[2] - box[0], box[3] - box[1], 0.002) * 0.05
        return box[0] - room, box[1] - room, box[2] + room, box[3] + room

    def _srid(self, native, box, metric):
        import pyproj
        wanted = _wkid(self.context.get("outSR") or self.context.get("outputSpatialReference"), 0)
        if wanted and not (metric and not _measures(wanted)):
            pyproj.CRS.from_epsg(wanted)
            return wanted
        if native is not None and (not metric or _measures(native.srid)):
            return native.srid
        return Plane.zone(*box)

    def _cell(self, native, srid, box, side):
        sent = self.context.get("cellSize")
        if isinstance(sent, dict):
            sent = sent.get("distance") or sent.get("value")
        try:
            sent = float(sent) if sent not in (None, "") else None
        except (TypeError, ValueError):
            sent = None  # MaxOf, MinOf: the leader's own.
        for name in ("outputCellSize", "outputCellsize", "analysisCellSize"):
            if sent is None and self.call.has(name):
                sent = self.call.length(name) / unit_metres(srid)
        if sent is not None:
            if not sent > 0:
                raise Refused("The cell size is above zero.")
            return sent, sent
        if native is None:
            left, bottom, right, top = _placed(box, 4326, srid)
            size = max(right - left, top - bottom) / side
            return size, size
        if srid == native.srid:
            return native.width, native.height
        left, bottom, right, top = _placed(box, 4326, srid)
        whole = _placed(box, 4326, native.srid)
        size = math.sqrt((right - left) * (top - bottom) / max(1.0, (whole[2] - whole[0]) / native.width * (whole[3] - whole[1]) / native.height))
        return size, size

    def _snap(self, srid):
        import rasterio
        if not self.call.given("context.snapRaster"):
            return None
        with rasterio.open(self.call.raster_file("context.snapRaster")) as read:
            if read.crs is None or read.crs.to_epsg() != srid:
                raise Refused("context's snapRaster is in another coordinate system than the output.")
            return read.transform.c, read.transform.f

    def _mask(self):
        if not self.call.given("context.mask"):
            return None
        if self.call.is_raster("context.mask"):
            _, outside = self.band("context.mask", nearest=True, masked=False)
            return outside
        return self.burn("context.mask")[1]

    # ---- reading onto it

    @property
    def unit(self):
        """How many metres a unit of the grid's reference is."""
        return unit_metres(self.grid.srid)

    def length(self, name, default=None, unit_name=None):
        """A distance parameter in the grid's own units."""
        value = self.call.length(name, unit_name)
        return default if value is None else value / self.unit

    @property
    def geographic(self):
        import pyproj
        return pyproj.CRS.from_epsg(self.grid.srid).is_geographic

    def placed(self, values, empty, source, nearest=False, grid=None):
        """Cells of the grid ``source`` brought onto this run's grid, or onto ``grid``."""
        from rasterio.warp import Resampling, reproject
        g = grid or self.grid
        out = np.full((g.rows, g.columns), np.nan)
        coarser = g.srid == source.srid and g.width > 1.5 * source.width
        reproject(np.where(empty, np.nan, values).astype(np.float64), out, src_transform=source.transform(), src_crs=f"EPSG:{source.srid}",
                  dst_transform=g.transform(), dst_crs=f"EPSG:{g.srid}", src_nodata=np.nan, dst_nodata=np.nan,
                  resampling=Resampling.nearest if nearest else Resampling.average if coarser else Resampling.bilinear)
        gone = np.isnan(out)
        out = np.where(gone, 0, out)
        return out.astype(values.dtype) if nearest else out, gone

    def bands(self, name, nearest=False, masked=True, which=None, how=None):
        """An image's bands on the grid: ``(bands, rows, columns)`` and where each has no value. ``how`` names the
        resampling: nearest, bilinear, cubic or majority."""
        import rasterio
        from rasterio.warp import Resampling, reproject
        nearest = how in ("nearest", "majority") if how else nearest
        g = self.grid
        with rasterio.open(self.call.raster_file(name)) as read:
            wanted = list(which or range(1, read.count + 1))
            if max(wanted) > read.count:
                raise Refused(f"{name} has {read.count} bands; band {max(wanted)} was asked for.")
            t = read.transform
            own = (read.height, read.width) == (g.rows, g.columns) and read.crs and read.crs.to_epsg() == g.srid and np.allclose(
                (t.c, t.f, t.a, -t.e), (g.left, g.top, g.width, g.height), rtol=1e-9, atol=g.width * 1e-6)
            data = read.read(wanted, masked=True)
            whole = np.issubdtype(data.dtype, np.integer)
            if own:
                values, empty = data.data, np.ma.getmaskarray(data)
            else:
                source = np.where(np.ma.getmaskarray(data), np.nan, data.data.astype(np.float64))
                values = np.full((len(wanted), g.rows, g.columns), np.nan)
                way = Resampling.nearest if nearest else Resampling.bilinear
                if how:
                    way = {"nearest": Resampling.nearest, "bilinear": Resampling.bilinear, "cubic": Resampling.cubic,
                           "majority": Resampling.mode}[how]
                elif not nearest and (g.width > 2 * _sampled(t, read.crs, g)):
                    way = Resampling.average
                reproject(source, values, src_transform=t, src_crs=read.crs, dst_transform=g.transform(), dst_crs=f"EPSG:{g.srid}",
                          src_nodata=np.nan, dst_nodata=np.nan, resampling=way)
                empty = np.isnan(values)
                if whole and nearest:
                    values = np.where(empty, 0, values).astype(data.dtype)
        empty = empty | (~np.isfinite(values) if np.issubdtype(values.dtype, np.floating) else False)
        if masked and getattr(self, "mask", None) is not None:
            empty = empty | self.mask
        return values, empty

    def band(self, name, nearest=False, masked=True):
        """An image's first band on the grid, and where it has no value."""
        values, empty = self.bands(name, nearest, masked, (1,))
        return values[0], empty[0]

    def shapes(self, name, kinds=(0, 1, 2)):
        """Features in the grid's reference."""
        import pyproj
        layer = self.call.layer(name, kinds)
        if self.grid.srid == 4326:
            return layer, layer.shapes
        return layer, _moved(layer.shapes, pyproj.Transformer.from_crs(4326, self.grid.srid, always_xy=True))

    def burn(self, name, values=None):
        """Features as cells: each cell's value — the feature's number from 1, or ``values`` — and where there is none. A
        polygon takes the cells whose centre is in it, or the one it lies in when it is smaller than a cell."""
        layer, shapes = self.shapes(name)
        return self.burnt(shapes, np.arange(1, len(layer) + 1) if values is None else values)

    def burnt(self, shapes, values):
        from rasterio.features import rasterize
        import shapely
        g = self.grid
        size, out = (g.rows, g.columns), np.zeros((g.rows, g.columns), np.float64)
        empty = np.ones(size, bool)
        areas = [(s, i + 1) for i, s in enumerate(shapes) if shapely.get_dimensions(s) == 2]
        thin = [(s, i + 1) for i, s in enumerate(shapes) if shapely.get_dimensions(s) < 2]
        which = np.zeros(size, np.int32)
        if areas:
            small = [(shapely.point_on_surface(s), i) for s, i in areas if s.area < g.width * g.height * 4]
            if small:
                rasterize(small, out=which, transform=g.transform())
            rasterize(areas, out=which, transform=g.transform())
        if thin:
            rasterize(thin, out=which, transform=g.transform(), all_touched=True)
        hit = which > 0
        values = np.asarray(values, float)
        out[hit] = values[which[hit] - 1]
        empty[hit] = ~np.isfinite(out[hit])
        return np.where(empty, 0, out), empty

    def either(self, name, field=None):
        """An image or features as cells and their emptiness; ``field`` gives the features' values, else their number."""
        if self.call.is_raster(name):
            return self.band(name, nearest=True)
        values, layer = None, self.call.layer(name)
        if field:
            values = codes(layer, field, name)[0]
        out, empty = self.burn(name, values)
        return out.astype(np.int32) if np.all(out == np.round(out)) and np.abs(out).max(initial=0) < 2 ** 31 else out, empty

    # ---- handing on

    def raster(self, values, empty=None):
        """A grapy raster of cells on this grid."""
        from ._raster import Raster
        values = np.asarray(values)
        empty = np.zeros(values.shape[-2:], bool) if empty is None else empty
        if values.ndim == 3:
            return Raster._of_bands(list(values), [empty] * len(values) if empty.ndim == 2 else list(empty), self.grid)
        return Raster._of(values, empty.copy(), self.grid)

    def read(self, name, nearest=False):
        """An image as a grapy raster on this grid; None when it was not sent."""
        if not self.call.given(name):
            return None
        return self.raster(*self.band(name, nearest))

    def feature_class(self, name):
        """Features as a feature class in the grid's reference, for a tool that reads their fields; its rows are in the
        layer's order."""
        layer, shapes = self.shapes(name)
        return self.written(shapes, layer.rows)

    def written(self, shapes, rows):
        from shapely.geometry import mapping
        from . import _io
        import json
        self._made += 1
        path = os.path.join(self.call.directory, f"_f{self._made}")
        with open(path + ".json", "w", encoding="utf-8") as out:
            json.dump({"features": [{"properties": r, "geometry": mapping(s)} for s, r in zip(shapes, rows)]}, out)
        _io.geojson_to_gpkg(path + ".json", path + ".gpkg", self.grid.srid)
        return path + ".gpkg"

    def temporary(self, end=".tif"):
        self._made += 1
        return os.path.join(self.call.directory, f"_t{self._made}{end}")

    def write(self, result, values, empty=None, names=None):
        """Writes cells as a raster result."""
        import rasterio
        values = np.asarray(values)
        values = values[None] if values.ndim == 2 else values
        kind = {"int64": "int32", "bool": "uint8", "uint32": "int32", "int8": "int16", "uint64": "int32"}.get(values.dtype.name, values.dtype.name)
        if kind == "float64":
            kind = "float32"
        empty = np.zeros(values.shape, bool) if empty is None else np.broadcast_to(empty, values.shape)
        void = _void(kind, values, empty) if empty.any() else None
        folder = os.path.join(self.call.directory, "outputs")
        os.makedirs(folder, exist_ok=True)
        g = self.grid
        with rasterio.open(os.path.join(folder, f"{result}.tif"), "w", driver="GTiff", height=g.rows, width=g.columns, count=len(values),
                           dtype=kind, transform=g.transform(), crs=f"EPSG:{g.srid}", nodata=void, tiled=True, compress="deflate",
                           BIGTIFF="IF_SAFER") as out:
            for i, band in enumerate(values):
                out.write(np.where(empty[i], void if void is not None else 0, band).astype(kind), i + 1)
                if names:
                    out.set_band_description(i + 1, str(names[i]))
        self.call.rasters[result] = {"tiff": f"outputs/{result}.tif", **({"bands": [str(n) for n in names]} if names else {})}

    def give(self, result, raster):
        """Writes a grapy raster as a raster result."""
        if len(raster._arrays) == 1:
            return self.write(result, raster._array, raster._mask)
        return self.write(result, np.stack(raster._arrays), np.stack(raster._masks), raster._names)

    def lines(self, result, shapes, rows, to=None):
        """Writes shapes in the grid's reference as a feature result."""
        import pyproj
        back = _moved(shapes, pyproj.Transformer.from_crs(self.grid.srid, 4326, always_xy=True)) if len(shapes) and self.grid.srid != 4326 else shapes
        self.call.features(result, back, rows)

    def polygons(self, values, empty, connectivity=4):
        """The areas of equal value: ``(shape, value)`` in the grid's reference."""
        from rasterio.features import shapes
        import shapely.geometry
        kind = np.int32 if np.issubdtype(np.asarray(values).dtype, np.integer) or np.asarray(values).dtype == bool else np.float32
        return [(shapely.geometry.shape(s), v) for s, v in shapes(np.asarray(values, kind), mask=~empty, connectivity=connectivity,
                                                                 transform=self.grid.transform())]


def _sampled(t, crs, g):
    """The source's cell measured in the grid's units, roughly."""
    x, y = t.c, t.f
    a, b, c, d = _placed((x, y + 10 * t.e, x + 10 * t.a, y), crs, g.srid)
    return max((c - a) / 10, (d - b) / 10)


def _void(kind, values, empty):
    """A NoData value none of the cells has."""
    if kind.startswith("float"):
        return -3.4028234663852886e38 if kind == "float32" else float(np.finfo(kind).min)
    info, there = np.iinfo(kind), values[~empty]
    if there.size == 0:
        return info.min if info.min < 0 else info.max
    for void in ((info.min, info.max) if info.min < 0 else (info.max, info.min)):
        if not (there == void).any():
            return void
    spare = np.setdiff1d(np.arange(info.min, info.max + 1), there) if kind in ("uint8", "int16", "uint16") else []
    if len(spare):
        return int(spare[-1])
    raise Refused("Every value the cell type has is in use, so none is left to mark the empty cells.")


def _wkid(reference, default):
    if isinstance(reference, (int, float)):
        return int(reference)
    if isinstance(reference, dict):
        found = int(reference.get("latestWkid") or reference.get("wkid") or default)
        return 3857 if found == 102100 else found
    if isinstance(reference, str) and reference.strip().isdigit():
        return int(reference)
    return default


def _placed(box, a, b):
    if a == b or str(a) == f"EPSG:{b}":
        return box
    from rasterio.warp import transform_bounds
    return transform_bounds(f"EPSG:{a}" if isinstance(a, int) else a, f"EPSG:{b}", *box)


def _measures(srid):
    """Whether distances in this reference are distances on the ground."""
    import pyproj
    crs = pyproj.CRS.from_epsg(srid)
    return crs.is_projected and srid not in (3857, 3395, 102100)


def unit_metres(srid):
    import pyproj
    crs = pyproj.CRS.from_epsg(srid)
    return 111_319.49 if crs.is_geographic else float(crs.axis_info[0].unit_conversion_factor)


def codes(layer, field, what):
    """A field as whole numbers — a number field's own values, or 1, 2, 3 … for text — and the text each stands for."""
    known = layer.field(field, what)
    sent = [row.get(known) for row in layer.rows]
    some = [v for v in sent if v is not None]
    if all(isinstance(v, (int, float)) and not isinstance(v, bool) and float(v) == int(v) for v in some):
        return np.array([np.nan if v is None else float(v) for v in sent]), {}
    names = sorted({str(v) for v in some})
    at = {n: i + 1 for i, n in enumerate(names)}
    return np.array([np.nan if v is None else float(at[str(v)]) for v in sent]), {i: n for n, i in at.items()}


def field_name(call, name):
    """A field parameter sent as a name, or as ``{"name": …, "type": …}``."""
    sent = call.json(name)
    return sent.get("name") if isinstance(sent, dict) else sent if sent not in ("",) else None


def area_unit(name):
    if _unit(name) not in SQUARE_METRES:
        raise Refused(f"'{name}' is not a unit of area.")
    return SQUARE_METRES[_unit(name)]


__all__ = ["Grids", "codes", "field_name", "area_unit", "unit_metres", "metres"]
