"""The analysis tasks this server offers itself — ADR-376: the tasks ArcGIS Enterprise's Spatial Analysis and Raster
Analysis services document, computed here, in the same fenced process a user's tool runs in.

A task is a function registered under its documented name. It is handed a ``Call``: the parameters as the caller sent
them, under their documented names, and the layers and images the server wrote into the run's directory. It answers by
writing outputs — features, tables, rasters, files and values — each under its documented result name.

What the server cannot give a fenced process is a road network. A task that needs travel times asks for them with
``Call.travel``; when the answer is not in the directory yet the run ends with the question, the server answers it from
the organisation's routing service, and the run starts again (ADR-376 §5.6).
"""
from __future__ import annotations

import json
import math
import os
import re

TASKS = {}


def task(name, service):
    """Registers a function as the task ``name`` of the ``feature`` or ``raster`` analysis service."""
    def register(function):
        TASKS[(service, name)] = function
        return function
    return register


class Refused(ValueError):
    """What the caller asked cannot be done; the message is theirs to read."""


class NeedsTravel(Exception):
    """The run needs travel times or routes the server has not answered yet."""

    def __init__(self, question):
        super().__init__("travel")
        self.question = question


METRES = {"meter": 1.0, "kilometer": 1000.0, "foot": 0.3048, "feet": 0.3048, "yard": 0.9144, "mile": 1609.344,
          "nauticalmile": 1852.0, "inch": 0.0254, "inche": 0.0254, "centimeter": 0.01, "millimeter": 0.001,
          "decimeter": 0.1, "ussurveyfoot": 1200 / 3937, "ussurveyfeet": 1200 / 3937, "ussurveymile": 5280 * 1200 / 3937}
SQUARE_METRES = {"squaremeter": 1.0, "squarekilometer": 1e6, "hectare": 1e4, "acre": 4046.8564224,
                 "squaremile": 1609.344 ** 2, "squarefoot": 0.3048 ** 2, "squarefeet": 0.3048 ** 2,
                 "squareyard": 0.9144 ** 2, "squareinch": 0.0254 ** 2, "squareinche": 0.0254 ** 2}
MINUTES = {"second": 1 / 60, "minute": 1.0, "hour": 60.0, "day": 1440.0}


def _unit(text):
    word = "".join(c for c in str(text or "").lower() if c.isalpha()).removeprefix("esri")
    word = word.removesuffix("int").removesuffix("us") if word.endswith(("int", "us")) else word
    return word[:-1] if word.endswith("s") else word


def metres(unit, what="the unit"):
    """How many metres one ``unit`` of length is."""
    if _unit(unit) not in METRES:
        raise Refused(f"{what} '{unit}' is not a unit of length: Meters, Kilometers, Feet, Yards, Miles or NauticalMiles.")
    return METRES[_unit(unit)]


class Layer:
    """Features the server wrote, in longitude and latitude: ``shapes``, one dictionary of attributes each in ``rows``,
    and their object ids in ``ids``."""

    def __init__(self, shapes, rows, ids, fields, name=""):
        import numpy as np
        self.shapes = np.array(shapes, dtype=object)
        self.rows, self.ids, self.fields, self.name = rows, ids, fields, name

    def __len__(self):
        return len(self.rows)

    @property
    def dimension(self):
        """0 for points, 1 for lines, 2 for polygons — the largest any feature has; 0 with none."""
        import shapely
        kinds = [int(shapely.get_dimensions(s)) for s in self.shapes if s is not None and not s.is_empty]
        return max(kinds, default=0)

    def field(self, name, what):
        """The field as the layer spells it."""
        for known in self.fields:
            if known.lower() == str(name).lower():
                return known
        raise Refused(f"{what}: the layer has no field '{name}'.")

    def numbers(self, name, what):
        """The field's values as floats, NaN where there is none."""
        import numpy as np
        known = self.field(name, what)
        values = np.full(len(self), np.nan)
        for i, row in enumerate(self.rows):
            v = row.get(known)
            if v is None or v == "":
                continue
            if isinstance(v, bool) or not isinstance(v, (int, float)):
                raise Refused(f"{what}: '{known}' is not a numeric field.")
            values[i] = float(v)
        return values

    def keep(self, mask):
        """The features the mask picks."""
        picked = [i for i, k in enumerate(mask) if k]
        return Layer([self.shapes[i] for i in picked], [self.rows[i] for i in picked], [self.ids[i] for i in picked],
                     self.fields, self.name)

    def valid(self):
        """The features that have a shape."""
        return self.keep([s is not None and not s.is_empty for s in self.shapes])

    def points(self):
        """Each feature's own place as (longitude, latitude): a point itself, or a point on a line or polygon."""
        import numpy as np
        import shapely
        if len(self) == 0:
            return np.zeros((0, 2))
        at = [s if s.geom_type == "Point" else s.centroid if s.geom_type == "MultiPoint" else s.representative_point()
              for s in self.shapes]
        return shapely.get_coordinates(np.array(at, dtype=object))[:, :2]


class Plane:
    """A projected reference to measure in: the UTM zone of small data, an equal-area reference of large data — the
    contiguous United States' (EPSG:5070), Europe's (3035) or the world's (8857). INFERRED: ArcGIS does not say which
    its services use."""

    def __init__(self, epsg):
        import pyproj
        self.epsg = int(epsg)
        self._to = pyproj.Transformer.from_crs(4326, self.epsg, always_xy=True)
        self._from = pyproj.Transformer.from_crs(self.epsg, 4326, always_xy=True)

    @classmethod
    def over(cls, *layers):
        """The plane for these layers together."""
        import numpy as np
        import shapely
        boxes = [shapely.total_bounds(layer.shapes) for layer in layers if layer is not None and len(layer)]
        boxes = [b for b in boxes if np.all(np.isfinite(b))]
        if not boxes:
            raise Refused("The input has no shapes to analyse.")
        west, south = min(b[0] for b in boxes), min(b[1] for b in boxes)
        east, north = max(b[2] for b in boxes), max(b[3] for b in boxes)
        return cls(cls.zone(west, south, east, north))

    @staticmethod
    def zone(west, south, east, north):
        middle = (west + east) / 2, (south + north) / 2
        if east - west <= 9 and -80 <= south and north <= 84:
            zone = min(60, max(1, int((middle[0] + 180) // 6) + 1))
            return (32600 if middle[1] >= 0 else 32700) + zone
        if -126 <= west and east <= -65 and 24 <= south and north <= 50:
            return 5070
        if -25 <= west and east <= 45 and 34 <= south and north <= 72:
            return 3035
        return 8857

    def project(self, shapes):
        return _moved(shapes, self._to)

    def back(self, shapes):
        return _moved(shapes, self._from)


def _moved(shapes, transformer):
    import numpy as np
    import shapely
    shapes = np.array(shapes, dtype=object)
    if shapes.size == 0:
        return shapes

    def change(xy):
        x, y = transformer.transform(xy[:, 0], xy[:, 1])
        return np.column_stack([x, y])
    return shapely.transform(shapes, change)


class Call:
    """One run of a task: what was sent, what it reads and what it answers."""

    def __init__(self, directory, name, parameters, inputs, wanted, context=None):
        self.directory, self.name, self._sent = directory, name, _Read(parameters)
        self._inputs, self.wanted, self.context = inputs, set(wanted), context or {}
        self.layers, self.rasters, self.files, self.values, self.counts = {}, {}, {}, {}, {}
        self._read = {}
        self.said = []

    # ---- parameters, as they were sent

    def has(self, name):
        return self._sent.get(name) not in (None, "")

    def text(self, name, default=None):
        value = self._sent.get(name)
        return default if value in (None, "") else str(value) if not isinstance(value, str) else value.strip()

    def choice(self, name, allowed, default=None):
        """One of the documented words, whatever its case or its underscores and spaces."""
        sent = self.text(name)
        if sent is None:
            return default
        plain = sent.strip('"').lower().replace("_", "").replace(" ", "").replace("-", "")
        for word in allowed:
            if word.lower().replace("_", "").replace("-", "") == plain:
                return word
        raise Refused(f"{name} is one of {', '.join(allowed)}; '{sent}' was sent.")

    def flag(self, name, default=False, yes=()):
        sent = self.text(name)
        if sent is None:
            return default
        word = sent.strip('"').lower()
        if word in ("true", "1", "yes", *(y.lower() for y in yes)):
            return True
        return False

    def number(self, name, default=None, least=None, most=None):
        sent = self.text(name)
        if sent is None:
            return default
        try:
            value = float(sent.strip('"'))
        except ValueError:
            raise Refused(f"{name} is a number; '{sent}' was sent.") from None
        if not math.isfinite(value) or (least is not None and value < least) or (most is not None and value > most):
            limits = " and ".join([f"at least {least:g}"] * (least is not None) + [f"at most {most:g}"] * (most is not None))
            raise Refused(f"{name} is {limits or 'a finite number'}; {sent} was sent.")
        return value

    def whole(self, name, default=None, least=None, most=None):
        value = self.number(name, default, least, most)
        if value is not None and value != int(value):
            raise Refused(f"{name} is a whole number; {value:g} was sent.")
        return None if value is None else int(value)

    def json(self, name, default=None):
        sent = self._sent.get(name)
        if sent in (None, ""):
            return default
        if not isinstance(sent, str):
            return sent
        try:
            return json.loads(sent)
        except json.JSONDecodeError:
            return sent

    def list(self, name):
        """A list sent as JSON, or as words between commas or semicolons."""
        value = self.json(name, [])
        if isinstance(value, str):
            value = [v.strip() for v in value.replace(";", ",").split(",") if v.strip()]
        return value if isinstance(value, list) else [value]

    def length(self, name, unit_name=None, default_unit="Meters", default=None, least=0.0):
        """A distance in metres: a number beside its unit parameter, or ``{"distance": …, "units": …}``."""
        sent = self.json(name)
        if sent is None:
            return default
        unit = self.text(unit_name, default_unit) if unit_name else default_unit
        if isinstance(sent, dict):
            unit = sent.get("units") or sent.get("unit") or unit
            sent = sent.get("distance", sent.get("value"))
        elif isinstance(sent, str):
            words = sent.split()
            sent, unit = words[0], " ".join(words[1:]) or unit
        try:
            value = float(sent)
        except (TypeError, ValueError):
            raise Refused(f"{name} is a distance, such as {{\"distance\": 500, \"units\": \"Meters\"}}.") from None
        if not math.isfinite(value) or value < least:
            raise Refused(f"{name} is a distance of {least:g} or more; {value:g} was sent.")
        return value * metres(unit, f"{name}'s unit")

    # ---- what the server wrote

    def _path(self, name):
        if name not in self._inputs:
            raise Refused(f"{name} is needed.")
        return os.path.join(self.directory, self._inputs[name])

    def given(self, name):
        """Whether a layer, an image or a file was sent for the parameter."""
        return name in self._inputs

    def is_raster(self, name):
        return name in self._inputs and self._inputs[name].endswith((".raster.json", ".slices.json", ".tif"))

    def layer(self, name, kinds=(0, 1, 2), empty_ok=False):
        """The features sent for the parameter, those that have a shape."""
        if name not in self._read:
            self._read[name] = _read_features(self._path(name), name).valid()
        layer = self._read[name]
        words = {0: "points", 1: "lines", 2: "polygons"}
        if len(layer) == 0 and not empty_ok:
            raise Refused(f"{name} has no features with a shape.")
        if len(layer) and layer.dimension not in kinds:
            raise Refused(f"{name} holds {words[layer.dimension]}; this tool takes {' or '.join(words[k] for k in kinds)}.")
        return layer

    def optional_layer(self, name, kinds=(0, 1, 2)):
        return self.layer(name, kinds) if name in self._inputs else None

    def many(self, name):
        """The parameters a list was written as, in its order: ``name[0]``, ``name[1]``, …"""
        found = [key for key in self._inputs if key.startswith(name + "[")]
        return sorted(found, key=lambda key: int(key[len(name) + 1:-1]))

    def raster_file(self, name):
        """The image sent for the parameter as a GeoTIFF."""
        from . import _io
        written = self._path(name)
        if written.endswith(".tif"):
            return written
        if written.endswith(".slices.json"):
            with open(written, encoding="utf-8") as read:
                return os.path.join(self.directory, json.load(read)["slices"][0]["file"])
        target = written[: -len(".raster.json")] + ".tif"
        if not os.path.exists(target):
            _io.raster_from_raw(written, target)
        return target

    def file(self, name):
        return self._path(name)

    def about(self, name):
        """What the server says of an image besides its cells: its classes, its bands' names, its wavelengths."""
        if name not in self._inputs:
            return {}
        path = os.path.join(self.directory, "inputs", f"{name}.about.json")
        if not os.path.exists(path):
            return {}
        with open(path, encoding="utf-8") as read:
            return json.load(read)

    # ---- what the task answers

    @property
    def srid(self):
        """The reference feature results are written in."""
        sent = self.context.get("outSR") or self.context.get("outputSpatialReference")
        if isinstance(sent, dict):
            sent = sent.get("latestWkid") or sent.get("wkid")
        try:
            sent = int(sent) if sent else 4326
        except (TypeError, ValueError):
            raise Refused("context's outSR is a WKID, or {\"wkid\": …}.") from None
        return 3857 if sent in (102100, 102113, 900913) else sent

    def out(self, name):
        """Whether the caller asked for this optional result."""
        return name in self.wanted

    def features(self, name, shapes, rows, plane=None):
        """Writes a feature result: shapes in ``plane``, or in longitude and latitude with none. They are kept in the
        reference ``context.outSR`` asks for, or in longitude and latitude."""
        import numpy as np
        import shapely
        from shapely.geometry import mapping
        srid = self.srid
        if plane is None:
            shapes = np.array(shapes, dtype=object)
        if srid != (plane.epsg if plane is not None else 4326):
            import pyproj
            shapes = _moved(shapes, pyproj.Transformer.from_crs(plane.epsg if plane is not None else 4326, srid, always_xy=True))
        os.makedirs(os.path.join(self.directory, "outputs"), exist_ok=True)
        multi = any(s is not None and s.geom_type.startswith("Multi") for s in shapes)
        names = _names([k for row in rows for k in row])
        with open(os.path.join(self.directory, "outputs", f"{name}.geojson"), "w", encoding="utf-8") as out:
            out.write('{"type":"FeatureCollection","features":[')
            for i, (shape, row) in enumerate(zip(shapes, rows)):
                if shape is not None and multi and not shape.geom_type.startswith("Multi"):
                    shape = {"Point": shapely.MultiPoint, "LineString": shapely.MultiLineString,
                             "Polygon": shapely.MultiPolygon}[shape.geom_type]([shape])
                out.write("," if i else "")
                json.dump({"type": "Feature", "properties": {names[k]: _plain(row.get(k)) for k in names},
                           "geometry": mapping(shape) if shape is not None else None}, out)
            out.write("]}")
        self.layers[name] = {"geojson": f"outputs/{name}.geojson", "count": len(rows), "srid": srid}
        self.counts[name] = len(rows)

    def table(self, name, rows):
        """Writes a table result."""
        self.features(name, [None] * len(rows), rows)
        self.layers[name]["table"] = True

    def raster(self, name, raster):
        """Writes a raster result: a grapy Raster or a file."""
        from . import _io
        os.makedirs(os.path.join(self.directory, "outputs"), exist_ok=True)
        if hasattr(raster, "save"):
            path = os.path.join(self.directory, f"_{name}.tif")
            raster.save(path)
            raster = path
        _io.raster_to_geotiff(raster, os.path.join(self.directory, "outputs", f"{name}.tif"))
        self.rasters[name] = {"tiff": f"outputs/{name}.tif"}

    def value(self, name, value):
        self.values[name] = value

    def answer_file(self, name, path, item_type, title):
        """Hands a file back, to be kept as an item of the caller's."""
        os.makedirs(os.path.join(self.directory, "outputs"), exist_ok=True)
        target = f"outputs/{name}{os.path.splitext(path)[1].lower()}"
        os.replace(path, os.path.join(self.directory, target))
        self.files[name] = {"file": target, "type": item_type, "title": title}

    def say(self, message):
        from ._runtime import AddMessage
        self.said.append({"message": message})
        AddMessage(message)

    def warn(self, message):
        from ._runtime import AddWarning
        self.said.append({"message": message})
        AddWarning(message)

    # ---- travel

    def travel(self, question):
        """The server's answer to a question about travel, or the end of this run with the question."""
        import hashlib
        key = hashlib.sha256(json.dumps(question, sort_keys=True).encode()).hexdigest()[:24]
        path = os.path.join(self.directory, "inputs", f"travel-{key}.json")
        if not os.path.exists(path):
            raise NeedsTravel({"key": key, **question})
        with open(path, encoding="utf-8") as read:
            answer = json.load(read)
        if answer.get("error"):
            raise Refused(answer["error"])
        return answer


class _Read(dict):
    """The parameters as they were sent, and which of them the task looked at."""

    def __init__(self, sent):
        super().__init__(sent)
        self.seen = set()

    def get(self, key, default=None):
        self.seen.add(key)
        return super().get(key, default)


def _plain(value):
    import datetime
    import numpy as np
    if isinstance(value, np.generic):
        value = value.item()
    if isinstance(value, float) and not math.isfinite(value):
        return None
    if isinstance(value, (datetime.datetime, datetime.date)):
        return value.isoformat()
    return value


def _names(keys):
    """The result's fields, first seen first, two that differ only by case told apart, and one the server gives every
    row itself renamed."""
    names, taken = {}, {"objectid", "geom", "fid", "globalid", "shape"}
    for key in keys:
        if key in names:
            continue
        name, i = key, 1
        while name.lower() in taken:
            name, i = f"{key}_{i}", i + 1
        taken.add(name.lower())
        names[key] = name
    return names


def _read_features(path, parameter):
    from shapely.geometry import shape
    with open(path, encoding="utf-8") as read:
        document = json.load(read)
    if path.endswith(".esri.json"):
        return _read_esri(document, parameter)
    fields, shapes, rows, ids = {}, [], [], []
    for i, feature in enumerate(document.get("features", [])):
        row = feature.get("properties") or {}
        fields.update(dict.fromkeys(row))
        rows.append(row)
        ids.append(feature.get("id", i + 1))
        shapes.append(shape(feature["geometry"]) if feature.get("geometry") else None)
    return Layer(shapes, rows, ids, list(fields), document.get("name", parameter))


def _read_esri(document, parameter):
    import pyproj
    from ._geometry import AsShape
    from ._reference import SpatialReference
    features = document.get("featureSet") or document
    definition = document.get("layerDefinition") or {}
    reference = features.get("spatialReference") or (definition.get("extent") or {}).get("spatialReference") or {"wkid": 4326}
    wkid = int(reference.get("latestWkid") or reference.get("wkid") or 4326)
    kind = features.get("geometryType") or definition.get("geometryType")
    oid = definition.get("objectIdField") or features.get("objectIdFieldName") or "OBJECTID"
    fields, shapes, rows, ids = {}, [], [], []
    for i, feature in enumerate(features.get("features", [])):
        row = {k: v for k, v in (feature.get("attributes") or {}).items() if k.lower() != oid.lower()}
        fields.update(dict.fromkeys(row))
        rows.append(row)
        ids.append(next((v for k, v in (feature.get("attributes") or {}).items() if k.lower() == oid.lower()), i + 1))
        geometry = feature.get("geometry")
        shapes.append(AsShape({**geometry, "spatialReference": {"wkid": wkid}}, True)._shape if geometry else None)
    del SpatialReference, kind
    if wkid != 4326 and shapes:
        shapes = list(_moved(shapes, pyproj.Transformer.from_crs(wkid, 4326, always_xy=True)))
    return Layer(shapes, rows, ids, list(fields), definition.get("name") or parameter)


def run(directory, service, name, parameters, inputs, wanted, context):
    """Runs a task and answers the runner's result document's parts, or the question it ended with."""
    from . import _hosted_cubes, _hosted_features, _hosted_learning, _hosted_rasters, _hosted_spectral, _hosted_terrain, _hosted_travel  # noqa: F401 — each registers its tasks

    function = TASKS.get((service, name))
    if function is None:
        raise Refused(f"There is no task '{name}' in the {service} analysis service.")
    call = Call(directory, name, parameters, inputs, wanted, context)
    try:
        function(call)
    except NeedsTravel as asked:
        return {"ask": asked.question}
    # A parameter the task never looked at is said rather than passed over.
    idle = [k for k, v in call._sent.items() if v not in (None, "") and k not in call._sent.seen and k not in call._inputs and f"{k}[0]" not in call._inputs
            and not re.match(r"out(put)?_?\w*(name|raster|class|objects|location)$", k, re.I)]
    if idle:
        call.warn(f"{', '.join(idle)}: sent, and of no effect here.")
    # ArcGIS answers what these three said while they ran as a result of its own.
    if service == "feature" and name in ("FindHotSpots", "FindOutliers", "FindSimilarLocations"):
        call.value("processInfo", call.said)
    return {"layers": call.layers, "rasters": call.rasters, "files": call.files, "outputs": call.values}
