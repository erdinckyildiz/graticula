"""Images over time and depth, and several images together: the hosted tasks on multidimensional images, samples,
regression and collections (ADR-376 §5.5).

A multidimensional image comes as the slices its service keeps (ADR-159): one GeoTIFF each, with a variable and its
value along every dimension. A multidimensional answer goes back the same way. What a slice is — and what a trend or a
change analysis knows about itself — is written into the file too, as the tag ``GRATICULA_SLICE``, so that a later task
reads it from the image itself."""
from __future__ import annotations

import json
import math
import os

import numpy as np

from . import _mdim
from ._hosted import Refused, task
from ._hosted_grid import Grids

TAG = "GRATICULA_SLICE"
SLICES = 500


# ---- slices in and out

def shown(value):
    return _mdim.iso(value) if isinstance(value, np.datetime64) else float(value)


def _listed(call, name):
    """The images behind a parameter: ``(file, variable, dimensions, attributes, name)`` each."""
    import rasterio
    path = call.file(name)
    entries = [{"file": os.path.relpath(call.raster_file(name), call.directory)}]
    if path.endswith(".slices.json"):
        with open(path, encoding="utf-8") as read:
            entries = json.load(read)["slices"]
    out = []
    for entry in entries:
        file = os.path.join(call.directory, entry["file"])
        with rasterio.open(file) as read:
            own = json.loads(read.tags().get(TAG, "{}"))
        variable = entry.get("variable") or own.get("variable")
        dimensions = dict(own.get("dimensions") or {})
        dimensions.update(entry.get("dimensions") or {})
        if entry.get("time") is not None and variable:
            dimensions[_mdim.TIME] = np.datetime64(int(entry["time"]), "ms").astype("datetime64[s]")
        dimensions = {d: v if isinstance(v, np.datetime64) else _mdim.to_time(v) if d == _mdim.TIME else float(v)
                      for d, v in dimensions.items()}
        out.append((file, variable, dimensions, own, entry.get("name") or os.path.basename(file)))
    return out


def cube_of(call, name):
    """The multidimensional image sent for the parameter, or None when it is a plain one."""
    import rasterio
    from ._raster import _Grid
    if not call.is_raster(name):
        return None
    listed = _listed(call, name)
    if not all(v for _, v, *_ in listed):
        return None
    grid, found = None, {}
    for file, variable, dimensions, own, _ in listed:
        with rasterio.open(file) as read:
            t = read.transform
            here = _Grid(t.c, t.f, t.a, -t.e, read.height, read.width, read.crs.to_epsg())
            data = read.read(masked=True)
        grid = grid or here
        values, empty = data.data, np.ma.getmaskarray(data)
        if np.issubdtype(values.dtype, np.floating):
            empty = empty | ~np.isfinite(values)
        if not here.same(grid):
            placed = [Grids.placed(None, v, e, here, True, grid) for v, e in zip(values, empty)]
            values, empty = np.stack([p[0] for p in placed]), np.stack([p[1] for p in placed])
        found.setdefault(variable, []).append((dimensions, values, empty, own))
    variables = []
    for variable, slices in found.items():
        dims = list(slices[0][0])
        if any(set(s[0]) != set(dims) for s in slices) or len({len(s[1]) for s in slices}) > 1:
            raise Refused(f"The slices of '{variable}' do not share the same dimensions and bands.")
        dims.sort(key=lambda d: d != _mdim.TIME)
        slices.sort(key=lambda s: [_mdim._key(s[0][d]) for d in dims])
        own = slices[0][3]
        variables.append(_mdim.Variable(variable, dims, [s[0] for s in slices], np.stack([s[1] for s in slices]),
                                        np.stack([s[2] for s in slices]), own.get("attributes"), own.get("bands")))
    return _mdim.Cube(grid, variables)


def needed(call, name, context=True):
    """The multidimensional image, on the grid the context asks for."""
    cube = cube_of(call, name)
    if cube is None:
        raise Refused(f"{name} is not a multidimensional image: its images have no variable and no dimensions.")
    if context and any(call.context.get(k) for k in ("extent", "outSR", "cellSize", "mask", "snapRaster")):
        cube = _moved(call, name, cube)
    return cube


def _moved(call, name, cube):
    grids = Grids(call, name)
    if grids.grid.same(cube.grid) and grids.mask is None:
        return cube
    out = []
    for v in cube.variables.values():
        data, void = [], []
        for i in range(len(v.coords)):
            pairs = [(v.data[i, b], v.mask[i, b]) if grids.grid.same(cube.grid) else grids.placed(
                v.data[i, b], v.mask[i, b], cube.grid, np.issubdtype(v.data.dtype, np.integer)) for b in range(v.bands)]
            data.append(np.stack([p[0] for p in pairs]))
            void.append(np.stack([p[1] for p in pairs]) | (grids.mask if grids.mask is not None else False))
        out.append(_mdim.Variable(v.name, v.dims, v.coords, np.stack(data), np.stack(void), v.attrs, v.band_names, v.dim_attrs))
    return _mdim.Cube(grids.grid, out)


def give(call, result, cube):
    """Writes a multidimensional answer: a GeoTIFF for each slice."""
    if not isinstance(cube, _mdim.Cube):
        cube = cube._cube if hasattr(cube, "_cube") else cube
    if not isinstance(cube, _mdim.Cube):
        grids = _On(call, cube._grid)
        return grids.give(result, cube)
    total = sum(len(v.coords) for v in cube.variables.values())
    if total > SLICES:
        raise Refused(f"The answer would have {total:,} slices; at most {SLICES:,} are kept.")
    if not total:
        raise Refused("The answer has no slices.")
    grids, slices, n = _On(call, cube.grid), [], 0
    for v in cube.variables.values():
        for i, at in enumerate(v.coords):
            part = result if total == 1 else f"{result}.{n}"
            dimensions = {d: shown(at[d]) for d in v.dims}
            about = {"variable": v.name, "dimensions": dimensions, **({"bands": v.band_names} if v.band_names else {}),
                     **({"attributes": {k: a for k, a in v.attrs.items() if isinstance(a, (str, int, float))}} if v.attrs else {})}
            grids.write(part, v.data[i], v.mask[i], v.band_names)
            _tag(call, part, about)
            time = dimensions.pop(_mdim.TIME, None)
            slices.append({"tiff": f"outputs/{part}.tif", "variable": v.name, "dimensions": dimensions, "bands": v.band_names,
                           "time": int(at[_mdim.TIME].astype("datetime64[ms]").astype(np.int64)) if time else None})
            if part != result:
                del call.rasters[part]
            n += 1
    call.rasters[result] = {"slices": slices}


def _tag(call, part, about):
    import rasterio
    with rasterio.open(os.path.join(call.directory, "outputs", f"{part}.tif"), "r+") as out:
        out.update_tags(**{TAG: json.dumps(about)})


class _On(Grids):
    """A grid that is already known, for its writing."""

    def __init__(self, call, grid):
        self.call, self.context, self.grid, self.native, self.mask, self._made = call, call.context, grid, grid, None, 0


def each_slice(call, grids, cube, result, one):
    """The same work on every slice: ``one`` takes a slice's cells and where it has none, and answers the same."""
    from ._hosted_rasters import _on_grid
    out = []
    for v in cube.variables.values():
        done = [one(*_on_grid(grids, cube, v, i)) for i in range(len(v.coords))]
        out.append(_mdim.Variable(v.name, v.dims, v.coords, np.stack([d[0] for d in done]), np.stack([d[1] for d in done]), None,
                                  None, v.dim_attrs))
    give(call, result, _mdim.Cube(grids.grid, out))


def _variables(call, name="variables"):
    return [str(v).split("(")[0].strip() for v in call.list(name)] or None


def _ignore(call, name="ignoreNoData"):
    return "DATA" if call.flag(name, True, yes=("DATA",)) else "NODATA"


def _run(function, *a, **k):
    """grapy's own refusals, as the caller reads them."""
    from ._runtime import ExecuteError
    try:
        return function(*a, **k)
    except (ValueError, TypeError, ExecuteError, NotImplementedError) as failed:
        raise Refused(str(failed).split(": ", 1)[-1] if ": " in str(failed)[:60] else str(failed)) from failed


def _dimension(call, cube, name="dimension", needed_=False):
    sent = call.text(name)
    every = list(dict.fromkeys(d for v in cube.variables.values() for d in v.dims))
    if not sent:
        if needed_:
            raise Refused(f"{name} is required: {', '.join(every)}.")
        return None
    for d in every:
        if d.lower() == sent.lower():
            return d
    if sent.lower() == "stdz" and len([d for d in every if d != _mdim.TIME]) == 1:
        return next(d for d in every if d != _mdim.TIME)
    raise Refused(f"{name}: the image has no dimension '{sent}'; it has {', '.join(every)}.")


MULTI = "inputMultidimensionalRaster"
OUT = "outputMultidimensionalRaster"


@task("AggregateMultidimensionalRaster", "raster")
def aggregate(call):
    from ._mdimtools import AggregateMultidimensionalRaster
    if call.has("aggregationFunction"):
        raise Refused("aggregationFunction takes a raster function of ArcGIS's own format, which is not run here; use aggregationMethod.")
    cube = needed(call, MULTI)
    ranges = call.json("intervalRanges")
    if isinstance(ranges, list):
        ranges = ";".join(f"{r['minValue']} {r['maxValue']}" for r in ranges)
    way = call.choice("aggregationDefinition", ("ALL", "INTERVAL_KEYWORD", "INTERVAL_VALUE", "INTERVAL_RANGES"), "ALL")
    give(call, OUT, _run(
        AggregateMultidimensionalRaster, _mdim.raster_of(cube), _dimension(call, cube, needed_=True),
        call.choice("aggregationMethod", ("MEAN", "MAXIMUM", "MAJORITY", "MINIMUM", "MINORITY", "MEDIAN", "PERCENTILE", "RANGE", "STD", "SUM",
                                          "VARIETY"), "MEAN"),
        _variables(call), way, call.text("intervalKeyword"), call.number("intervalValue"), call.text("intervalUnit"), ranges, None, _ignore(call),
        "NO_DIMENSIONS" if call.flag("dimensionless", yes=("NO_DIMENSIONS",)) else "DIMENSIONS", call.number("percentileValue", 90, 0, 100),
        {"LINEAR": "LINEAR"}.get(call.choice("percentileInterpolationType", ("NEAREST", "LINEAR", "AUTO_DETECT"), "NEAREST"), "NEAREST")))


@task("SubsetMultidimensionalRaster", "raster")
def subset_task(call):
    from ._mdmore import subset
    cube = needed(call, MULTI)
    way = call.choice("dimensionDefinition", ("ALL", "BY_RANGES", "BY_ITERATION", "BY_VALUE", "BY_VALUES"), "ALL")
    kept = {}

    def known(sent):
        call._sent["_dimension"] = sent
        return _dimension(call, cube, "_dimension", True)
    if way == "BY_RANGES":
        for r in call.list("dimensionRanges"):
            kept.setdefault(known(r.get("dimension")), []).append((r.get("minValue"), r.get("maxValue")))
    elif way in ("BY_VALUE", "BY_VALUES"):
        for r in call.list("dimensionValues"):
            values = r.get("value")
            kept.setdefault(known(r.get("dimension")), []).extend(values if isinstance(values, list) else [values])
    elif way == "BY_ITERATION":
        d = _dimension(call, cube, needed_=True)
        kept[d] = (call.text("startOfFirstIteration"), call.text("endOfFirstIteration"), call.number("iterationStep", 1, 1e-9),
                   call.text("iterationUnit"))
    if way != "ALL" and not kept:
        raise Refused(f"With {way}, the dimension's {'ranges' if way == 'BY_RANGES' else 'values'} are needed.")
    give(call, "result", _run(subset, cube, _variables(call), kept))


@task("GenerateMultidimensionalAnomaly", "raster")
def anomaly(call):
    from ._mdimtools import GenerateMultidimensionalAnomaly
    cube = needed(call, MULTI)
    mean = None
    if call.given("referenceMeanRaster"):
        mean = cube_of(call, "referenceMeanRaster")
        mean = _mdim.raster_of(mean) if mean is not None else _On(call, cube.grid).raster(*_On(call, cube.grid).bands("referenceMeanRaster"))
    give(call, OUT, _run(
        GenerateMultidimensionalAnomaly, _mdim.raster_of(cube), _variables(call),
        call.choice("method", ("DIFFERENCE_FROM_MEAN", "PERCENT_DIFFERENCE_FROM_MEAN", "PERCENT_OF_MEAN", "Z_SCORE", "DIFFERENCE_FROM_MEDIAN",
                               "PERCENT_DIFFERENCE_FROM_MEDIAN", "PERCENT_OF_MEDIAN"), "DIFFERENCE_FROM_MEAN"),
        call.text("calculationInterval", "ALL"), _ignore(call, "ignoreNodata"), mean))


@task("GenerateTrendRaster", "raster")
def trend(call):
    from ._mdimtools import GenerateTrendRaster
    cube = needed(call, MULTI)
    give(call, "result", _run(
        GenerateTrendRaster, _mdim.raster_of(cube), _dimension(call, cube, needed_=True), _variables(call),
        call.choice("trendLineType", ("LINEAR", "POLYNOMIAL", "HARMONIC", "MANN-KENDALL", "SEASONAL-KENDALL"), "LINEAR"),
        call.whole("frequency"), _ignore(call), call.number("cycleLength"), call.choice("cycleUnit", ("DAYS", "YEARS"), "YEARS"),
        "RMSE" if call.flag("RMSE", True) else "NO_RMSE", "R2" if call.flag("R2") else "NO_R2",
        "SLOPEPVALUE" if call.flag("slopePValue") else "NO_SLOPEPVALUE", call.choice("seasonalPeriod", ("DAYS", "MONTHS"), "DAYS")))


@task("PredictUsingTrendRaster", "raster")
def predict(call):
    from ._mdimtools import PredictUsingTrendRaster
    cube = needed(call, MULTI)
    if not any(v.attrs.get("grapy_trend") for v in cube.variables.values()):
        raise Refused(f"{MULTI} is not a trend image GenerateTrendRaster made here.")
    values = call.list("dimensionValues")
    give(call, OUT, _run(
        PredictUsingTrendRaster, _mdim.raster_of(cube), _variables(call),
        call.choice("dimensionDefinition", ("BY_VALUE", "BY_INTERVAL"), "BY_VALUE"), values or None, call.text("start"), call.text("end"),
        call.number("intervalValue", 1), call.text("intervalUnit")))


@task("FindArgumentStatistics", "raster")
def argument(call):
    from ._mdimtools import FindArgumentStatistics
    name = "inputRaster"
    cube = cube_of(call, name)
    if cube is None:
        grids = Grids(call, name)
        values, empty = grids.bands(name)
        if len(values) < 2:
            raise Refused(f"{name} has one band and no dimensions, so there is nothing to compare.")
        raster, dimension = grids.raster(values, empty), None
    else:
        cube = needed(call, name)
        raster, dimension = _mdim.raster_of(cube), _dimension(call, cube, needed_=True)
    give(call, "result", _run(
        FindArgumentStatistics, raster, dimension, call.choice("dimensionDefinition", ("ALL", "INTERVAL_KEYWORD"), "ALL"),
        call.text("intervalKeyword"), _variables(call), call.choice(
            "statisticsType", ("ARGUMENT_MIN", "ARGUMENT_MAX", "ARGUMENT_MEDIAN", "DURATION"), "ARGUMENT_MIN"),
        call.number("minValue"), call.number("maxValue"), call.number("multipleOccurrenceValue"), _ignore(call)))


def _table(call, result, path):
    from ._hosted_terrain import table_rows
    call.table(result, table_rows(path))


@task("MultidimensionalPrincipalComponents", "raster")
def components(call):
    from ._mdimtools import MultidimensionalPrincipalComponents
    cube = needed(call, MULTI)
    mode = call.choice("mode", ("DIMENSION_REDUCTION", "SPATIAL_REDUCTION"), "DIMENSION_REDUCTION")
    here = {k: os.path.join(call.directory, f"_{k}") for k in ("pc", "loadings", "eigen")}
    flat = mode == "DIMENSION_REDUCTION"
    a, b, c = here["pc"] + (".tif" if flat else ".gpkg"), here["loadings"] + (".gpkg" if flat else ".tif"), here["eigen"] + ".gpkg"
    _run(MultidimensionalPrincipalComponents, _mdim.raster_of(cube), mode, _dimension(call, cube, needed_=True), a, b, c,
         (_variables(call, "variable") or [None])[0], call.text("numberOfPrincipalComponents", "95%"))
    for result, path in (("outputPrincipalComponentsName", a), ("outputLoadingsName", b)):
        if path.endswith(".tif"):
            from ._raster import _open_bands
            _On(call, cube.grid).give(result, _open_bands(path, "MultidimensionalPrincipalComponents"))
        else:
            _table(call, result, path)
    if call.out("outputEigenValuesTableName"):
        _table(call, "outputEigenValuesName", c)


OVERLAPS = {"FIRST": None, "LAST": None, "MIN": np.fmin, "MAX": np.fmax, "MEAN": np.add, "SUM": np.add}


def _join(cubes, how):
    """Several multidimensional images as one: every variable and every slice, over all their extents."""
    from ._raster import _Grid
    g = cubes[0].grid
    for cube in cubes[1:]:
        if cube.grid.srid != g.srid:
            raise Refused("The images are in different coordinate systems.")
    left = min(c.grid.left for c in cubes)
    left = g.left - math.ceil((g.left - left) / g.width - 1e-6) * g.width
    top = max(c.grid.top for c in cubes)
    top = g.top + math.ceil((top - g.top) / g.height - 1e-6) * g.height
    columns = math.ceil((max(c.grid.right for c in cubes) - left) / g.width - 1e-6)
    rows = math.ceil((top - min(c.grid.bottom for c in cubes)) / g.height - 1e-6)
    grid = _Grid(left, top, g.width, g.height, rows, columns, g.srid)
    names = list(dict.fromkeys(n for c in cubes for n in c.variables))
    out = []
    for name in names:
        held = {}
        first = next(c.variables[name] for c in cubes if name in c.variables)
        for cube in cubes:
            v = cube.variables.get(name)
            if v is None:
                continue
            if set(v.dims) != set(first.dims) or v.bands != first.bands:
                raise Refused(f"The variable '{name}' has other dimensions or bands in one of the images.")
            for i, at in enumerate(v.coords):
                key = tuple(_mdim._key(at[d]) for d in first.dims)
                whole = np.issubdtype(v.data.dtype, np.integer)
                pairs = [(v.data[i, b], v.mask[i, b]) if grid.same(cube.grid) else Grids.placed(None, v.data[i, b], v.mask[i, b], cube.grid, whole, grid)
                         for b in range(v.bands)]
                values, empty = np.stack([p[0] for p in pairs]), np.stack([p[1] for p in pairs])
                if key not in held:
                    held[key] = [at, values, empty, (~empty).astype(np.int32)]
                    continue
                own = held[key]
                both = ~own[2] & ~empty
                fresh = own[2] & ~empty
                if how == "LAST":
                    fresh = ~empty
                merged = own[1].astype(np.result_type(own[1], values, *([np.float64] if how in ("MEAN", "SUM") else [])))
                if OVERLAPS[how] is not None:
                    merged[both] = OVERLAPS[how](merged[both], values[both])
                merged[fresh] = values[fresh]
                own[1], own[2], own[3] = merged, own[2] & empty, own[3] + ~empty
        slices = [held[k] for k in sorted(held)]
        if how == "MEAN":
            for s in slices:
                s[1] = np.where(s[3] > 1, s[1] / np.maximum(s[3], 1), s[1])
        out.append(_mdim.Variable(name, first.dims, [s[0] for s in slices], np.stack([s[1] for s in slices]), np.stack([s[2] for s in slices]),
                                  first.attrs, first.band_names, first.dim_attrs))
    return _mdim.Cube(grid, out)


@task("MergeMultidimensionalRasters", "raster")
def merge(call):
    names = call.many("inputMultidimensionalRasters")
    if len(names) < 2:
        raise Refused("inputMultidimensionalRasters lists two or more images.")
    give(call, OUT, _join([needed(call, n, False) for n in names],
                          call.choice("resolveOverlapMethod", tuple(OVERLAPS), "FIRST")))


@task("ManageMultidimensionalRaster", "raster")
def manage(call):
    """The image with slices or variables added, replaced or taken away."""
    from ._mdmore import subset
    name, more = "targetMultidimensionalRaster", call.many("inputMultidimensionalRasters")
    mode = call.choice("manageMode", ("ADD_DIMENSION", "APPEND_SLICES", "APPEND_VARIABLES", "REPLACE_SLICES", "DELETE_VARIABLES",
                                      "REMOVE_DIMENSION", "TRUNCATE_DIMENSION_VALUES", "REMOVE_SLICES"), "APPEND_SLICES")
    target = cube_of(call, name)
    if target is None:
        if mode != "ADD_DIMENSION":
            raise Refused(f"{name} is not a multidimensional image; ADD_DIMENSION makes it one.")
        grids = Grids(call, name)
        values, empty = grids.bands(name, nearest=True)
        target = _mdim.Cube(grids.grid, [_mdim.Variable((_variables(call) or ["Value"])[0], [], [{}], values[None], empty[None])])
    chosen = [v.name for v in (target.chosen(_variables(call)) if _variables(call) else target.variables.values())]
    dimension = call.text("dimensionName")

    def value(text):
        return _run(_mdim.dim_value, dimension, text)
    if mode in ("APPEND_SLICES", "APPEND_VARIABLES", "REPLACE_SLICES"):
        if not more:
            raise Refused(f"With {mode}, inputMultidimensionalRasters lists the images to take from.")
        others = [needed(call, n, False) for n in more]
        others = [_mdim.Cube(o.grid, [v for v in o.variables.values() if not call.has("variables") or v.name in chosen or mode == "APPEND_VARIABLES"
                                      and v.name in _variables(call)]) for o in others]
        others = [o for o in others if o.variables]
        if not others:
            raise Refused("The images have none of the variables named.")
        if mode == "APPEND_VARIABLES":
            again = [n for o in others for n in o.variables if n in target.variables]
            if again:
                raise Refused(f"The image has the variable '{again[0]}' already.")
        result = _join([target, *others], "LAST" if mode == "REPLACE_SLICES" else "FIRST")
        if not result.grid.same(target.grid):
            call.warn("The images reach beyond the target; its extent has grown to hold them.")
        call.say(f"{sum(len(v.coords) for v in result.variables.values()) - sum(len(v.coords) for v in target.variables.values())} slices were added.")
        return give(call, "updatedTargetMultidimensionalRaster", result)
    kept = []
    for v in target.variables.values():
        if v.name not in chosen:
            kept.append(v)
            continue
        if mode == "DELETE_VARIABLES":
            if not call.has("variables"):
                raise Refused("variables names what is to be deleted.")
            continue
        v = v.copy()
        if mode == "ADD_DIMENSION":
            if not dimension or not call.has("dimensionValue"):
                raise Refused("dimensionName and dimensionValue are needed.")
            if dimension in v.dims:
                raise Refused(f"The variable '{v.name}' has the dimension '{dimension}' already.")
            v.dims.append(dimension)
            v.coords = [{**c, dimension: value(call.text("dimensionValue"))} for c in v.coords]
        else:
            if dimension and dimension not in v.dims:
                raise Refused(f"The variable '{v.name}' has no dimension '{dimension}'; it has {', '.join(v.dims)}.")
            if not dimension and mode != "REMOVE_DIMENSION":
                raise Refused("dimensionName is needed.")
            if mode == "REMOVE_DIMENSION":
                for d in [dimension] if dimension else list(v.dims):
                    if len(v.values(d)) > 1:
                        raise Refused(f"The variable '{v.name}' has {len(v.values(d))} values along {d}; one slice is needed to take it away.")
                    v.dims.remove(d)
                    v.coords = [{k: x for k, x in c.items() if k != d} for c in v.coords]
            elif mode == "TRUNCATE_DIMENSION_VALUES":
                if dimension != _mdim.TIME:
                    raise Refused("Only StdTime values are truncated: the values of other dimensions here are single numbers, not ranges.")
                unit = call.choice("truncationUnit", ("SECOND", "MINUTE", "HOUR", "DAY", "MONTH", "YEAR"))
                if not unit:
                    raise Refused("truncationUnit is needed.")
                v.coords = [{**c, dimension: c[dimension].astype(f"datetime64[{dict(SECOND='s', MINUTE='m', HOUR='h', DAY='D', MONTH='M', YEAR='Y')[unit]}]")
                             .astype("datetime64[s]")} for c in v.coords]
                keys = {tuple(_mdim._key(c[d]) for d in v.dims) for c in v.coords}
                if len(keys) < len(v.coords):
                    raise Refused(f"Two slices of '{v.name}' would have the same date.")
            else:
                values = np.array([_mdim._key(c[dimension]) for c in v.coords])
                if call.choice("dimensionDefinition", ("BY_VALUES", "BY_RANGES"), "BY_VALUES") == "BY_RANGES":
                    low, high = (_mdim._key(value(call.text(k))) if call.has(k) else x for k, x in (("minValue", -np.inf), ("maxValue", np.inf)))
                    gone = (values >= low) & (values <= high)
                else:
                    gone = np.isin(np.round(values, 9), [round(_mdim._key(value(x)), 9) for x in call.list("dimensionValue")])
                if not gone.any():
                    raise Refused(f"No slice of '{v.name}' is at that {dimension}.")
                if gone.all():
                    continue
                keep = np.nonzero(~gone)[0]
                v = _mdim.Variable(v.name, v.dims, [v.coords[i] for i in keep], v.data[keep], v.mask[keep], v.attrs, v.band_names, v.dim_attrs)
        kept.append(v)
    if not kept:
        raise Refused("Nothing of the image would be left.")
    del subset
    give(call, "updatedTargetMultidimensionalRaster", _mdim.Cube(target.grid, kept))


# ---- change over time

def _band_list(call, name, count):
    chosen = [int(v) for v in call.list(name)]
    if chosen and (min(chosen) < 1 or max(chosen) > count):
        raise Refused(f"{name}: the image's bands are 1 to {count}.")
    return chosen or None


@task("AnalyzeChangesUsingCCDC", "raster")
def ccdc(call):
    from ._change import AnalyzeChangesUsingCCDC
    cube = needed(call, MULTI)
    bands = cube.variable().bands
    give(call, "outputCCDCAnalysisRaster", _run(
        AnalyzeChangesUsingCCDC, _mdim.raster_of(cube), _band_list(call, "bandsForDetectingChange", bands),
        _band_list(call, "bandsForTemporalMasking", bands), call.number("chiSquaredThreshold", 0.99, 0, 1),
        call.whole("minAnomalyObservations", 6, 1), call.number("updateFrequency", 1, 0)))


@task("AnalyzeChangesUsingLandTrendr", "raster")
def landtrendr(call):
    from ._change import AnalyzeChangesUsingLandTrendr
    cube = needed(call, MULTI)
    snap = call.text("snappingDate", "06-30")
    give(call, "outputLandTrendrAnalysisRaster", _run(
        AnalyzeChangesUsingLandTrendr, _mdim.raster_of(cube), call.text("processingBand"), snap, call.whole("maxNumSegments", 5, 1),
        call.whole("vertextCountOvershoot", 2, 0), call.number("spikeThreshold", 0.9, 0, 1), call.number("recoveryThreshold", 0.25, 0, 1),
        "PREVENT_ONE_YEAR_RECOVERY" if call.flag("preventOneYearRecovery", True) else "ALLOW_ONE_YEAR_RECOVERY",
        "INCREASING_TREND" if call.flag("increasingRecoveryTrend", True) else "DECREASING_TREND", call.whole("minNumObservations", 6, 2),
        call.number("bestModelProportion", 1.25, 0), call.number("pvalueThreshold", 0.01, 0, 1),
        "INCLUDE_OTHER_BANDS" if call.flag("outputOtherBands") else "EXCLUDE_OTHER_BANDS"))


@task("DetectChangeUsingChangeAnalysisRaster", "raster")
def detect(call):
    from ._change import DetectChangeUsingChangeAnalysisRaster
    cube = needed(call, "inputChangeAnalysisRaster")
    if not any(v.attrs.get("grapy_change") for v in cube.variables.values()):
        raise Refused("inputChangeAnalysisRaster is not one AnalyzeChangesUsingCCDC or AnalyzeChangesUsingLandTrendr made here.")
    sent = []
    for word, low, high in (("Year", "minYear", "maxYear"), ("Duration", "minDuration", "maxDuration"), ("Magnitude", "minMagnitude", "maxMagnitude"),
                            ("StartValue", "minStartValue", "maxStartValue"), ("EndValue", "minEndValue", "maxEndValue")):
        on = call.flag(f"filterBy{word}")
        if on and not (call.has(low) and call.has(high)):
            raise Refused(f"filterBy{word} needs {low} and {high}.")
        said = {"Year": "YEAR", "Duration": "DURATION", "Magnitude": "MAGNITUDE", "StartValue": "START_VALUE", "EndValue": "END_VALUE"}[word]
        sent += [f"FILTER_BY_{said}" if on else f"NO_FILTER_BY_{said}", call.number(low) if on else None, call.number(high) if on else None]
    found = _run(DetectChangeUsingChangeAnalysisRaster, _mdim.raster_of(cube),
                 call.choice("changeType", ("TIME_OF_LATEST_CHANGE", "TIME_OF_EARLIEST_CHANGE", "TIME_OF_LARGEST_CHANGE", "NUM_OF_CHANGES",
                                            "TIME_OF_LONGEST_CHANGE", "TIME_OF_SHORTEST_CHANGE", "TIME_OF_FASTEST_CHANGE", "TIME_OF_SLOWEST_CHANGE"),
                             "TIME_OF_LATEST_CHANGE"),
                 call.whole("maxNumberOfChanges", 1, 1),
                 call.choice("segmentDate", ("BEGINNING_OF_SEGMENT", "END_OF_SEGMENT"), "BEGINNING_OF_SEGMENT"),
                 call.choice("changeDirection", ("ALL", "INCREASE", "DECREASE"), "ALL"), *sent)
    _On(call, cube.grid).give("outputRaster", found)


# ---- counting classes, and sampling

@task("SummarizeCategoricalRaster", "raster")
def summarize_classes(call):
    from ._hosted_rasters import classes_of
    name = "inputCategoricalRaster"
    cube = cube_of(call, name)
    grids = Grids(call, name)
    if cube is None:
        slices = [({}, *grids.band(name, nearest=True))]
    else:
        v = cube.variable()
        along = _dimension(call, cube)
        slices = [({d: shown(c[d]) for d in v.dims if along in (None, d)},
                   *((v.data[i, 0], v.mask[i, 0]) if grids.grid.same(cube.grid) else grids.placed(v.data[i, 0], v.mask[i, 0], cube.grid, True)))
                  for i, c in enumerate(v.coords)]
    known = classes_of(call, name)
    for _, values, empty in slices:
        if not np.issubdtype(values.dtype, np.integer) and not np.all(values[~empty] == np.round(values[~empty])):
            raise Refused(f"{name} holds fractions; classes are whole numbers.")
    areas = [({}, np.ones((grids.grid.rows, grids.grid.columns), bool))]
    if call.given("areaOfInterest"):
        layer, shapes = grids.shapes("areaOfInterest", (2,))
        field = call.text("areaOfInterestIdField")
        label = layer.field(field, "areaOfInterestIdField") if field else "AOI_ID"
        areas = [({label: r[label] if field else i}, ~grids.burnt([s], [1])[1]) for r, i, s in zip(layer.rows, layer.ids, shapes)]
    kinds = np.unique(np.concatenate([np.unique(v[~e]) for _, v, e in slices])).astype(np.int64)
    if len(kinds) > 1000:
        raise Refused(f"{name} holds {len(kinds):,} different values, too many to be classes.")
    rows = {}
    for area, inside in areas:
        for at, values, empty in slices:
            key = (*area.values(), *at.values())
            row = rows.setdefault(key, {**area, **at, **{known.get(int(k), (f"C_{int(k)}".replace("-", "m"),))[0]: 0 for k in kinds}, "NoData": 0})
            held, count = np.unique(values[inside & ~empty], return_counts=True)
            for k, n in zip(held, count):
                row[known.get(int(k), (f"C_{int(k)}".replace("-", "m"),))[0]] += int(n)
            row["NoData"] += int((inside & empty).sum())
    call.table("outputSummaryTable", list(rows.values()))


STATS = ("MINIMUM", "MAXIMUM", "MEDIAN", "MEAN", "SUM", "MAJORITY", "MINORITY", "STD", "PERCENTILE")


@task("Sample", "raster")
def sample(call):
    """The values under places: a row for each place and slice, or for each place a column for each slice."""
    import pyproj
    import shapely
    from ._hosted import _moved as project
    names = call.many("inRasters")
    if not names:
        raise Refused("inRasters lists at least one image.")
    images = []           # (column, dimensions, grid, values, empty)
    for k, name in enumerate(names):
        said = str(call.about(name).get("name") or f"Raster_{k + 1}")
        cube = cube_of(call, name)
        if cube is None:
            grids = Grids(call, name)
            values, empty = grids.bands(name)
            for b in range(len(values)):
                images.append((said if len(values) == 1 else f"{said}_{b + 1}", {}, grids.grid, values[b], empty[b]))
            continue
        for v in cube.variables.values():
            for i, at in enumerate(v.coords):
                for b in range(v.bands):
                    images.append((v.name if v.bands == 1 else f"{v.name}_{v.names_of_bands()[b]}", {d: at[d] for d in v.dims}, cube.grid,
                                   v.data[i, b], v.mask[i, b]))
    where = "inLocationData"
    about = []
    if call.is_raster(where):
        grids = Grids(call, where)
        values, empty = grids.band(where, nearest=True)
        r, c = np.nonzero(~empty)
        if len(r) > 200_000:
            raise Refused(f"inLocationData has {len(r):,} cells with a value; at most 200,000 are sampled.")
        g = grids.grid
        x, y = g.left + (c + 0.5) * g.width, g.top - (r + 0.5) * g.height
        shapes = project(shapely.points(x, y), pyproj.Transformer.from_crs(g.srid, 4326, always_xy=True)) if g.srid != 4326 else shapely.points(x, y)
        about = [{"LocationID": i + 1, "Location_Value": v} for i, v in enumerate(values[r, c].tolist())]
        layer = None
    else:
        layer = call.layer(where)
        shapes = layer.shapes
        field = call.text("uniqueIdField")
        field = layer.field(field, "uniqueIdField") if field else None
        about = [{field or "LocationID": r[field] if field else i} for r, i in zip(layer.rows, layer.ids)]
    way = call.choice("resamplingType", ("NEAREST", "BILINEAR", "CUBIC"), "NEAREST")
    share = call.number("percentileValue", 90, 0, 100)
    statistic = call.choice("statisticsType", STATS)
    buffer = call.number("bufferDistance", 0, 0)
    if buffer:
        # The page measures it in the location's own unit, and the locations arrive here in degrees; so it is metres (INFERRED).
        from ._hosted import Layer, Plane
        plane = Plane.over(Layer(shapes, [{}] * len(shapes), [], []))
        shapes = plane.back(shapely.buffer(plane.project(shapes), buffer))
    ranges = _acquired(call, layer, len(shapes))
    columns = list(dict.fromkeys(i[0] for i in images))
    dims = list(dict.fromkeys(d for i in images for d in i[1]))
    placed, picked = {}, []
    for column, at, grid, values, empty in images:
        if grid.srid not in placed:
            placed[grid.srid] = shapes if grid.srid == 4326 else project(shapes, pyproj.Transformer.from_crs(4326, grid.srid, always_xy=True))
        picked.append(_under(placed[grid.srid], grid, values, empty, way, statistic or "MEAN", share))
    wide = call.choice("layout", ("ROW_WISE", "COLUMN_WISE"), "ROW_WISE") == "COLUMN_WISE"
    if wide and (len(columns) > 1 or len(dims) != 1):
        raise Refused("COLUMN_WISE is for one variable along one dimension.")
    centre = shapely.centroid(shapes)
    x, y = shapely.get_x(centre), shapely.get_y(centre)
    keys = list(dict.fromkeys(tuple((d, _mdim._key(i[1][d])) for d in dims if d in i[1]) for i in images))
    rows, kept = [], []
    for p in range(len(shapes)):
        base = {**about[p], "X": float(x[p]), "Y": float(y[p])}
        inside = [not ranges or all(low <= _mdim._key(i[1][d]) <= high for d, low, high in ranges[p] if d in i[1]) for i in images]
        if ranges:
            row = dict(base)
            for column in columns:
                held = np.array([v[p] for v, i, ok in zip(picked, images, inside) if ok and i[0] == column], float)
                held = held[np.isfinite(held)]
                row[column] = _statistic(held, statistic or "MEAN", share) if len(held) else None
            rows.append(row)
            kept.append(p)
        elif wide:
            rows.append({**base, **{f"{columns[0]}_{str(shown(i[1][dims[0]])).replace(':', '').replace('-', '').replace('.', '_')}": v[p]
                                    for v, i in zip(picked, images)}})
            kept.append(p)
        else:
            for key in keys:
                row = dict(base)
                for v, i in zip(picked, images):
                    if tuple((d, _mdim._key(i[1][d])) for d in dims if d in i[1]) == key:
                        row.update({d: shown(i[1][d]) for d in i[1]})
                        row[i[0]] = v[p]
                rows.append(row)
                kept.append(p)
    if len(rows) > 500_000:
        raise Refused(f"The answer would have {len(rows):,} rows; at most 500,000 are written.")
    if call.flag("generateFeatureClass", yes=("FEATURE_CLASS",)):
        call.features("outSample", np.array(shapes, object)[kept], rows)
    else:
        call.table("outSample", rows)


def _acquired(call, layer, count):
    """For each place, the ranges of dimension values its samples are taken from."""
    sent = call.list("acquisitionDefinition")
    if not sent:
        return None
    fields = {f.lower(): f for f in layer.fields} if layer is not None else {}

    def read(text, dimension, row):
        value = layer.rows[row].get(fields[str(text).lower()]) if str(text).lower() in fields else text
        if value in (None, ""):
            return None
        if dimension == _mdim.TIME and isinstance(value, (int, float)):
            return _mdim._key(np.datetime64(int(value), "ms").astype("datetime64[s]"))
        return _mdim._key(_run(_mdim.dim_value, dimension, str(value).replace("+00:00", "") if dimension == _mdim.TIME else value))
    out = []
    for p in range(count):
        mine = []
        for d in sent:
            dimension = str(d.get("dimension") or _mdim.TIME)
            start = read(d.get("startFieldOrVal"), dimension, p)
            if start is None:
                mine.append((dimension, np.inf, -np.inf))
                continue
            end = read(d.get("endFieldOrVal"), dimension, p) if d.get("endFieldOrVal") not in (None, "") else start
            before, after = (abs(float(d.get(k) or 0)) for k in ("relValOrDaysBefore", "relValOrDaysAfter"))
            mine.append((dimension, start - before - 1e-9, end + after + 1e-9))
        out.append(mine)
    return out


def _statistic(values, kind, share):
    if kind in ("MAJORITY", "MINORITY"):
        held, count = np.unique(values, return_counts=True)
        return float(held[count.argmax() if kind == "MAJORITY" else count.argmin()])
    return float({"MINIMUM": np.min, "MAXIMUM": np.max, "MEDIAN": np.median, "MEAN": np.mean, "SUM": np.sum, "STD": np.std,
                  "PERCENTILE": lambda v: np.percentile(v, share)}[kind](values))


def _under(shapes, grid, values, empty, way, kind, share):
    """Each place's value: the cell under a point, or a statistic of the cells of a line or an area."""
    import shapely
    from scipy import ndimage
    out = np.full(len(shapes), np.nan)
    flat = shapely.get_type_id(shapes) == 0
    if flat.any():
        c = (shapely.get_x(shapes[flat]) - grid.left) / grid.width - 0.5
        r = (grid.top - shapely.get_y(shapes[flat])) / grid.height - 0.5
        inside = (c >= -0.5) & (c <= grid.columns - 0.5) & (r >= -0.5) & (r <= grid.rows - 0.5)
        got = np.full(len(c), np.nan)
        rr, cc = np.clip(np.round(r[inside]), 0, grid.rows - 1).astype(int), np.clip(np.round(c[inside]), 0, grid.columns - 1).astype(int)
        near = np.where(empty[rr, cc], np.nan, values[rr, cc].astype(float))
        if way != "NEAREST":
            order = 1 if way == "BILINEAR" else 3
            at = [r[inside], c[inside]]
            filled = np.where(empty, 0, values).astype(float)
            near = np.where(np.isnan(near) | (ndimage.map_coordinates(empty.astype(float), at, order=1, mode="nearest") > 1e-9), near,
                            ndimage.map_coordinates(filled, at, order=order, mode="nearest"))
        got[inside] = near
        out[flat] = got
    from rasterio.features import rasterize
    for i in np.nonzero(~flat)[0]:
        a, b, c, d = shapes[i].bounds
        c0, c1 = max(0, int((a - grid.left) // grid.width)), min(grid.columns, int((c - grid.left) // grid.width) + 1)
        r0, r1 = max(0, int((grid.top - d) // grid.height)), min(grid.rows, int((grid.top - b) // grid.height) + 1)
        if c0 >= c1 or r0 >= r1:
            continue
        from rasterio.transform import from_origin
        cut = from_origin(grid.left + c0 * grid.width, grid.top - r0 * grid.height, grid.width, grid.height)
        line = shapely.get_dimensions(shapes[i]) < 2
        on = rasterize([(shapes[i], 1)], out_shape=(r1 - r0, c1 - c0), transform=cut, all_touched=line, dtype="uint8").astype(bool)
        if not on.any():
            p = shapely.point_on_surface(shapes[i])
            on[min(r1 - r0 - 1, max(0, int((cut.f - p.y) // grid.height))), min(c1 - c0 - 1, max(0, int((p.x - cut.c) // grid.width)))] = True
        held = values[r0:r1, c0:c1][on & ~empty[r0:r1, c0:c1]].astype(float)
        if len(held):
            out[i] = _statistic(held, kind, share)
    return out


# ---- regression

def _explaining(call, names, grids):
    """The explanatory variables: for a multidimensional image every variable's bands with a table of its slices, for
    another image every band, the same for every slice."""
    out = []
    for k, name in enumerate(names):
        said = str(call.about(name).get("name") or f"Raster_{k + 1}")
        cube = cube_of(call, name)
        if cube is None:
            values, empty = grids.bands(name)
            for b in range(len(values)):
                out.append((said if len(values) == 1 else f"{said}_{b + 1}", None, [(values[b], empty[b])]))
            continue
        for v in cube.variables.values():
            for b in range(v.bands):
                out.append((v.name if v.bands == 1 else f"{v.name}_{b + 1}", v.coords, [
                    (v.data[i, b], v.mask[i, b]) if grids.grid.same(cube.grid) else grids.placed(v.data[i, b], v.mask[i, b], cube.grid, False)
                    for i in range(len(v.coords))]))
    return out


def _at_slice(variables, dimension, key):
    """The variables at one value of the dimension: a stack of cells and where any is missing; None when one has none."""
    cells, void = [], False
    for _, coords, slices in variables:
        if coords is None:
            i = 0
        else:
            found = [i for i, c in enumerate(coords) if dimension in c and abs(_mdim._key(c[dimension]) - key) < 1e-6] if key is not None else [0]
            if not found:
                return None
            i = found[0]
        cells.append(slices[i][0].astype(float))
        void = void | slices[i][1]
    return np.stack(cells, -1), void


@task("TrainRandomTreesRegressionModel", "raster")
def train_regression(call):
    """A random forest that predicts a value from images, with how well it does on samples and on places kept aside."""
    import shapely
    from ._hosted_forest import Forest
    names = call.many("inputRasters")
    if not names:
        raise Refused("inputRasters lists at least one image.")
    grids = Grids(call, names[0])
    variables = _explaining(call, names, grids)
    dimension = call.text("rasterDimension")
    keys = [None]
    if dimension:
        keys = sorted({_mdim._key(c[dimension]) for _, coords, _ in variables if coords for c in coords if dimension in c})
        if not keys:
            raise Refused(f"No image has the dimension '{dimension}'.")
    target = "inputTargetData"
    g = grids.grid
    xs, ys, at, when = [], [], [], []
    if call.is_raster(target):
        cube = cube_of(call, target) if dimension else None
        for key in keys:
            explained = _at_slice(variables, dimension, key)
            if explained is None:
                continue
            if cube is None:
                y, gone = grids.band(target)
            else:
                v = cube.variable(call.text("targetValueField")) if call.text("targetValueField") in cube.variables else cube.variable()
                same = [i for i, c in enumerate(v.coords) if abs(_mdim._key(c.get(dimension, np.nan)) - key) < 1e-6]
                if not same:
                    continue
                y, gone = (v.data[same[0], 0], v.mask[same[0], 0]) if grids.grid.same(cube.grid) else grids.placed(
                    v.data[same[0], 0], v.mask[same[0], 0], cube.grid)
            r, c = np.nonzero(~gone & ~explained[1])
            xs.append(explained[0][r, c])
            ys.append(y[r, c].astype(float))
            at.append(np.column_stack([r, c]))
            when.append(np.full(len(r), np.nan if key is None else key))
    else:
        layer, shapes = grids.shapes(target, (0,))
        field = call.text("targetValueField")
        if not field:
            raise Refused("targetValueField names the numeric field to predict.")
        y = layer.numbers(field, "targetValueField")
        c = np.floor((shapely.get_x(shapely.centroid(shapes)) - g.left) / g.width).astype(int)
        r = np.floor((g.top - shapely.get_y(shapely.centroid(shapes))) / g.height).astype(int)
        good = np.isfinite(y) & (c >= 0) & (c < g.columns) & (r >= 0) & (r < g.rows)
        dated = None
        if dimension:
            named = call.text("targetDimensionField")
            if not named:
                raise Refused("With rasterDimension, targetDimensionField says when each point was measured.")
            named = layer.field(named, "targetDimensionField")

            def number(value):
                if value is None:
                    return np.nan
                if dimension == _mdim.TIME:
                    moment = np.datetime64(int(value), "ms").astype("datetime64[s]") if isinstance(value, (int, float)) else _mdim.to_time(str(value)[:19])
                    return _mdim._key(moment)
                return float(value)
            dated = np.array([number(row.get(named)) for row in layer.rows])
        for key in keys:
            explained = _at_slice(variables, dimension, key)
            if explained is None:
                continue
            if key is None:
                here = good
            else:
                # Each point belongs to the slice nearest to it along the dimension (INFERRED).
                nearest = np.array(keys)[np.abs(np.array(keys)[None] - np.nan_to_num(dated, nan=np.inf)[:, None]).argmin(1)]
                here = good & np.isfinite(dated) & (nearest == key)
            rr, cc, yy = r[here], c[here], y[here]
            some = ~explained[1][rr, cc]
            rr, cc, yy = rr[some], cc[some], yy[some]
            if call.choice("averagePointsPerCell", ("KEEP_ALL_POINTS", "AVERAGE_POINTS_PER_CELL"), "KEEP_ALL_POINTS").startswith("AVERAGE") and len(rr):
                place, back = np.unique(rr * g.columns + cc, return_inverse=True)
                yy = np.bincount(back.ravel(), yy) / np.bincount(back.ravel())
                rr, cc = place // g.columns, place % g.columns
            xs.append(explained[0][rr, cc])
            ys.append(yy)
            at.append(np.column_stack([rr, cc]))
            when.append(np.full(len(rr), np.nan if key is None else key))
    if not xs or sum(map(len, ys)) < 20:
        raise Refused("Fewer than 20 targets have a value in every image; a regression needs more.")
    x, y, at, when = np.concatenate(xs), np.concatenate(ys), np.concatenate(at), np.concatenate(when)
    random = np.random.default_rng(1)
    most = call.whole("maxNumberOfSamples", 100_000)
    if most and most > 0 and len(y) > most:
        some = random.choice(len(y), most, replace=False)
        x, y, at, when = x[some], y[some], at[some], when[some]
    aside = call.number("percentSamplesForTesting", 10, 0, 90) / 100
    role = np.zeros(len(y), int)              # 0 training, 1 test, 2 a place the training never saw
    if aside > 0:
        place = np.unique(at[:, 0] // 10 * 100_003 + at[:, 1] // 10)
        away = random.choice(place, max(1, int(len(place) * aside)), replace=False) if len(place) > 10 else []
        role[np.isin(at[:, 0] // 10 * 100_003 + at[:, 1] // 10, away)] = 2
        rest = np.nonzero(role == 0)[0]
        role[random.choice(rest, max(1, int(len(rest) * aside)), replace=False)] = 1
    if (role == 0).sum() < 10:
        raise Refused("Too few targets are left to train on; lower percentSamplesForTesting.")
    forest = Forest.train(x[role == 0], y[role == 0], call.whole("maxNumberOfTrees", 50, 1, 500), call.whole("maxTreeDepth", 30, 1, 60))
    guess = forest.predict(x)
    fits = {}
    for k, word in enumerate(("Training", "Test", "Location")):
        some = role == k
        if some.sum() > 1:
            spread = ((y[some] - y[some].mean()) ** 2).sum()
            fits[word] = {"count": int(some.sum()), "r2": round(float(1 - ((y[some] - guess[some]) ** 2).sum() / spread), 6) if spread > 0 else None,
                          "mae": float(np.abs(y[some] - guess[some]).mean()), "rmse": float(math.sqrt(((y[some] - guess[some]) ** 2).mean()))}
            call.say(f"{word}: {some.sum():,} samples, R² {fits[word]['r2']}, mean absolute error {fits[word]['mae']:.4g}.")
    labels = [v[0] for v in variables]
    call.value("outputRegressionDefinitionFile", {"format": "graticula-regression", "version": 1, "variables": labels, "dimension": dimension,
                                                  "fit": fits, "forest": forest.document()})
    if call.out("outputImportanceTableName"):
        call.table("outputImportanceTable", [{"Variable": v, "Importance": float(i)} for i, v in sorted(zip(forest.importance, labels), reverse=True)])
    if call.out("outputSampleFeaturesName"):
        shapes = shapely.points(g.left + (at[:, 1] + 0.5) * g.width, g.top - (at[:, 0] + 0.5) * g.height)
        grids.lines("outputSampleFeatures", shapes, [
            {"Target": float(a), "Predicted": float(b), "Residual": float(a - b), "Role": ("Training", "Test", "Location")[k],
             **({dimension: _mdim.iso(_mdim.from_days(w)) if dimension == _mdim.TIME else float(w)} if dimension else {})}
            for a, b, k, w in zip(y, guess, role, when)])
    if call.out("outputScatterPlotsName"):
        path = os.path.join(call.directory, "scatter.pdf")
        _scatter(path, [(w, y[role == k], guess[role == k], fits.get(w)) for k, w in enumerate(("Training", "Test", "Location"))])
        call.answer_file("outputScatterPlots", path, "PDF", "Predicted and measured values")


def _scatter(path, parts):
    """Measured against predicted, one plot for each kind of sample, as a PDF written by hand: points, axes and words."""
    parts = [p for p in parts if len(p[1])]
    pages = []
    for word, measured, guess, fit in parts:
        if len(measured) > 5000:
            some = np.random.default_rng(1).choice(len(measured), 5000, replace=False)
            measured, guess = measured[some], guess[some]
        low, high = float(min(measured.min(), guess.min())), float(max(measured.max(), guess.max()))
        size = (high - low) or 1
        text = ["0.6 w 0.5 G", "90 120 432 432 re S", "0.7 G 90 120 m 522 552 l S", "0.12 0.4 0.62 rg"]
        for a, b in zip(measured, guess):
            text.append(f"{90 + (a - low) / size * 432 - 1:.1f} {120 + (b - low) / size * 432 - 1:.1f} 2 2 re f")
        text.append("0 g BT /F 16 Tf 90 600 Td (" + word + " samples) Tj ET")
        if fit:
            text.append(f"BT /F 11 Tf 90 580 Td ({fit['count']} samples, R2 {fit['r2']}, mean absolute error {fit['mae']:.4g}) Tj ET")
        text.append("BT /F 11 Tf 270 88 Td (Measured) Tj ET")
        text.append("BT /F 11 Tf 0 1 -1 0 62 310 Tm (Predicted) Tj ET")
        for k in range(5):
            v = low + size * k / 4
            text.append(f"BT /F 9 Tf {80 + k * 108} 106 Td ({v:.4g}) Tj ET")
            text.append(f"BT /F 9 Tf 0 1 -1 0 84 {112 + k * 108} Tm ({v:.4g}) Tj ET")
        pages.append("\n".join(text).encode("latin-1"))
    pdf(path, pages)


def pdf(path, pages):
    """Writes pages of PDF drawing operators as a file; their font, Helvetica, is /F."""
    objects = [b"<</Type/Catalog/Pages 2 0 R>>",
               ("<</Type/Pages/Count %d/Kids[%s]>>" % (len(pages), " ".join(f"{4 + 2 * i} 0 R" for i in range(len(pages))))).encode(),
               b"<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"]
    for i, page in enumerate(pages):
        objects.append(f"<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 684]/Resources<</Font<</F 3 0 R>>>>/Contents {5 + 2 * i} 0 R>>".encode())
        objects.append(b"<</Length %d>>stream\n" % len(page) + page + b"\nendstream")
    with open(path, "wb") as out:
        out.write(b"%PDF-1.4\n")
        starts = []
        for i, o in enumerate(objects):
            starts.append(out.tell())
            out.write(b"%d 0 obj\n" % (i + 1) + o + b"\nendobj\n")
        end = out.tell()
        out.write(b"xref\n0 %d\n0000000000 65535 f \n" % (len(objects) + 1) + b"".join(b"%010d 00000 n \n" % s for s in starts))
        out.write(b"trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n" % (len(objects) + 1, end))


@task("PredictUsingRegressionModel", "raster")
def predict_regression(call):
    from ._hosted_forest import Forest
    names = call.many("inputRasters")
    model = call.json("inputRegressionDefinition")
    if not isinstance(model, dict) or model.get("format") != "graticula-regression":
        raise Refused("inputRegressionDefinition is the document TrainRandomTreesRegressionModel answered here.")
    if not names:
        raise Refused("inputRasters lists at least one image.")
    grids = Grids(call, names[0])
    variables = _explaining(call, names, grids)
    if len(variables) != len(model["variables"]):
        raise Refused(f"The model was trained on {len(model['variables'])} variables ({', '.join(model['variables'])}); these images give {len(variables)}.")
    known = {v[0]: v for v in variables}
    if set(known) == set(model["variables"]):
        variables = [known[v] for v in model["variables"]]
    forest, dimension = Forest.read(model["forest"]), model.get("dimension")
    keys = sorted({_mdim._key(c[dimension]) for _, coords, _ in variables if coords for c in coords if dimension in c}) if dimension else []

    def cells(key):
        found = _at_slice(variables, dimension, key)
        if found is None:
            return None
        out = np.zeros(found[1].shape, np.float32)
        out[~found[1]] = forest.predict(found[0][~found[1]])
        return out, found[1]
    if not keys:
        return grids.write("outputPredictedRaster", *cells(None))
    done = [(k, c) for k in keys if (c := cells(k)) is not None]
    if not done:
        raise Refused(f"The images share no value along {dimension}.")
    give(call, "outputPredictedRaster", _mdim.Cube(grids.grid, [_mdim.Variable(
        "Predicted", [dimension], [{dimension: _mdim.from_days(k) if dimension == _mdim.TIME else k} for k, _ in done],
        np.stack([c[0] for _, c in done]), np.stack([c[1] for _, c in done]))]))


# ---- several images

@task("MosaicImage", "raster")
def mosaic(call):
    """The target with other images laid into it, on its own grid."""
    names, target = call.many("inputRasters"), "targetRaster"
    if not names:
        raise Refused("inputRasters lists at least one image.")
    grids = Grids(call, target)
    base, empty = grids.bands(target, nearest=True)
    how = call.choice("mosaicOperator", ("FIRST", "LAST", "BLEND", "MEAN", "MINIMUM", "MAXIMUM", "SUM"), "LAST")
    void = call.number("noDataValue")
    if void is not None:
        empty = empty | (base == void)
    whole = np.issubdtype(base.dtype, np.integer)
    out, count, weight = base.astype(np.float64), (~empty).astype(np.float64), None
    if how == "BLEND":
        from scipy import ndimage

        def edge(gone):
            return ndimage.distance_transform_edt(np.pad(~gone, 1))[1:-1, 1:-1]
        weight = np.stack([edge(e) for e in empty])
        out = out * weight
    for name in names:
        values, gone = grids.bands(name, nearest=whole)
        if len(values) != len(base):
            raise Refused(f"One of the images has {len(values)} bands; the target has {len(base)}.")
        if void is not None:
            gone = gone | (values == void)
        values, held, fresh = values.astype(np.float64), ~gone, ~gone & empty
        both = held & ~empty
        if how == "BLEND":
            own = np.stack([edge(e) for e in gone])
            out += np.where(held, values * own, 0)
            weight += np.where(held, own, 0)
        else:
            if how == "LAST":
                out[both] = values[both]
            elif how in ("MEAN", "SUM"):
                out[both] += values[both]
            elif how in ("MINIMUM", "MAXIMUM"):
                out[both] = (np.minimum if how == "MINIMUM" else np.maximum)(out[both], values[both])
            out[fresh] = values[fresh]
            count += held
        empty = empty & gone
    if how == "BLEND":
        out = np.divide(out, weight, out=np.zeros_like(out), where=weight > 0)
    if how == "MEAN":
        out = out / np.maximum(count, 1)
    if whole:
        limits = np.iinfo(base.dtype)
        out = np.clip(np.round(out), limits.min, limits.max)
    grids.write("outputRaster", np.where(empty, 0, out).astype(base.dtype), empty, call.about(target).get("bands"))
    from ._hosted_rasters import classes_of, say_classes
    known = {}
    for n in ([target, *names] if call.choice("mosaicColormapMode", ("FIRST", "LAST", "MATCH", "REJECT"), "FIRST") != "LAST" else [*reversed(names), target]):
        for v, (word, colour) in classes_of(call, n).items():
            known.setdefault(v, (word, colour))
    if known:
        say_classes(call, "outputRaster", [(v, w, c) for v, (w, c) in sorted(known.items())])


def _pictures(call, name):
    """The images of a collection, one by one."""
    import rasterio
    from ._raster import _Grid
    for file, variable, dimensions, own, said in _listed(call, name):
        with rasterio.open(file) as read:
            t, data = read.transform, read.read(masked=True)
            yield _Grid(t.c, t.f, t.a, -t.e, read.height, read.width, read.crs.to_epsg()), data.data, np.ma.getmaskarray(data), said, own


def _again(call, result, pictures):
    """Writes a collection's images, each on its own grid."""
    slices = []
    for n, (grid, values, empty, said, own) in enumerate(pictures):
        part = f"{result}.{n}"
        _On(call, grid).write(part, values, empty)
        if own:
            _tag(call, part, own)
        del call.rasters[part]
        slices.append({"tiff": f"outputs/{part}.tif", "name": said})
    if not slices:
        raise Refused("The collection has no images.")
    call.rasters[result] = {"slices": slices}


@task("ComputeColorCorrection", "raster")
def colour_correction(call):
    """The images of a collection brought to one another's colours: by mean and spread, by histogram, or by dodging —
    each cell moved by the difference between its surroundings and a target surface."""
    from scipy import ndimage
    name = "imageCollection"
    how = call.choice("colorCorrectionMethod", ("DODGING", "HISTOGRAM", "STANDARD_DEVIATION", "GLOBAL_FIT"), "DODGING")
    surface = call.choice("dodgingSurface", ("SINGLE_COLOR", "COLOR_GRID", "FIRST_ORDER", "SECOND_ORDER", "THIRD_ORDER"), "SINGLE_COLOR")
    images = list(_pictures(call, name))
    bands = {len(i[1]) for i in images}
    if len(bands) > 1:
        raise Refused("The images have different numbers of bands.")
    model = list(_pictures(call, "targetImage")) if call.given("targetImage") else images

    def thin(values, empty, most=200_000):
        held = values[~empty].astype(float)
        return held[:: max(1, len(held) // most)]
    goal = [np.concatenate([thin(v[b], e[b]) for _, v, e, *_ in model]) for b in range(bands.pop())]
    fits = []
    if how == "DODGING" and surface != "SINGLE_COLOR":
        order = {"COLOR_GRID": None, "FIRST_ORDER": 1, "SECOND_ORDER": 2, "THIRD_ORDER": 3}[surface]
        xs, ys, zs = [], [], []
        for g, v, e, *_ in model:
            step = max(1, max(g.rows, g.columns) // 60)
            for r in range(0, g.rows, step):
                for c in range(0, g.columns, step):
                    cut = ~e[:, r:r + step, c:c + step].any(0)
                    if cut.any():
                        xs.append(g.left + (c + step / 2) * g.width)
                        ys.append(g.top - (r + step / 2) * g.height)
                        zs.append([v[b, r:r + step, c:c + step][cut].mean() for b in range(len(v))])
        xs, ys, zs = np.array(xs), np.array(ys), np.array(zs)
        middle, reach = (xs.mean(), ys.mean()), max(np.ptp(xs), np.ptp(ys), 1e-9)

        def powers(x, y):
            x, y = (x - middle[0]) / reach, (y - middle[1]) / reach
            return np.stack([x ** i * y ** j for i in range(order + 1) for j in range(order + 1 - i)], -1)
        if order:
            fits = np.linalg.lstsq(powers(xs, ys), zs, rcond=None)[0]
        else:
            from scipy.spatial import cKDTree
            tree = cKDTree(np.column_stack([xs, ys]))

    def target(g, b, shape):
        if surface == "SINGLE_COLOR":
            return goal[b].mean()
        r, c = np.meshgrid(np.linspace(0, g.rows, 24), np.linspace(0, g.columns, 24), indexing="ij")
        x, y = g.left + c * g.width, g.top - r * g.height
        if order:
            rough = powers(x, y) @ fits[:, b]
        else:
            far, near = tree.query(np.column_stack([x.ravel(), y.ravel()]), k=min(16, len(xs)))
            share = 1 / np.maximum(far, reach / 200) ** 2
            rough = ((share * zs[near, b]).sum(1) / share.sum(1)).reshape(24, 24)
        return ndimage.zoom(rough, (shape[0] / 24, shape[1] / 24), order=1, mode="nearest", grid_mode=True)

    def corrected():
        for g, values, empty, said, own in images:
            out = values.astype(np.float64)
            for b in range(len(values)):
                held = ~empty[b]
                if not held.any():
                    continue
                here = out[b][held]
                if how in ("STANDARD_DEVIATION", "GLOBAL_FIT"):
                    out[b][held] = (here - here.mean()) * (goal[b].std() / max(here.std(), 1e-9)) + goal[b].mean()
                elif how == "HISTOGRAM":
                    out[b][held] = np.interp(here, np.quantile(here, np.linspace(0, 1, 257)), np.quantile(goal[b], np.linspace(0, 1, 257)))
                else:
                    wide = max(3, max(values.shape[1:]) // 8)
                    share = ndimage.uniform_filter(held.astype(float), wide, mode="nearest")
                    around = ndimage.uniform_filter(np.where(held, out[b], 0), wide, mode="nearest") / np.maximum(share, 1e-6)
                    out[b][held] += (target(g, b, values.shape[1:]) - around if np.ndim(target(g, b, values.shape[1:])) else goal[b].mean() - around)[held]
            if np.issubdtype(values.dtype, np.integer):
                limits = np.iinfo(values.dtype)
                out = np.clip(np.round(out), limits.min, limits.max)
            yield g, np.where(empty, 0, out).astype(values.dtype), empty, said, own
    _again(call, "result", corrected())


@task("GenerateRasterCollection", "raster")
def generate_collection(call):
    """A raster function run on every image of a collection."""
    from ._mdmore import _call, _function
    name = "collectionBuilderArguments"
    if not call.given(name):
        raise Refused('collectionBuilderArguments names the collection: {"DataSource": {"url": …}, "WhereClause": …}.')
    sent = call.json("rasterFunction")
    if sent in (None, "", {}):
        return _again(call, "outputCollection", _pictures(call, name))
    if isinstance(sent, str):
        sent = {"rasterFunction": sent}
    given = sent.get("rasterFunctionArguments") or sent.get("arguments") or {}
    if any(isinstance(v, dict) for v in given.values()) or isinstance(sent.get("function"), dict) and not sent.get("rasterFunction"):
        raise Refused('rasterFunction is one function with plain arguments, {"rasterFunction": "NDVI", "rasterFunctionArguments": {…}}; a chain '
                      "of functions is saved with GenerateRaster.")
    given = {**given, **(call.json("rasterFunctionArguments") or {})}
    label, function = _run(_function, sent.get("rasterFunction") or sent.get("name"))

    def done():
        for grid, values, empty, said, own in _pictures(call, name):
            raster = _On(call, grid).raster(values if len(values) > 1 else values[0], empty if len(values) > 1 else empty[0])
            found = _run(_call, label, function, raster, given)
            yield found._grid, np.stack(found._arrays), np.stack(found._masks), said, {}
    _again(call, "outputCollection", done())



