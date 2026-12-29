"""``import graticula`` in a notebook: this server's layers, images and items, read and published as the person who runs the
notebook — ADR-385 §5.4.

A notebook has no network. ``rest`` hands a request to the server over the line its cells came by, and the server answers it as
it would answer that person's browser; everything else here is written with ``rest``.
"""
from __future__ import annotations

import json
import os
import re
import types

_ask = None
_display = None
_directory = ""
_made = 0


def connect(ask, display, directory: str) -> None:
    global _ask, _display, _directory
    _ask, _display, _directory = ask, display, directory


def rest(path, method=None, file=None, save=None, **parameters):
    """A request of this server's REST directory: ``rest("/rest/services/hosted/trees/FeatureServer/0/query", where="1=1")``.

    Answers the JSON as a dictionary, or, with ``save``, the path of a file holding what came back. ``method`` is ``GET`` unless
    ``file``, the path of one to send, makes it a ``POST``. A refusal is raised in the server's own words.
    """
    values = {k: v if isinstance(v, str) else ("true" if v else "false") if isinstance(v, bool) else json.dumps(v)
              for k, v in parameters.items() if v is not None}
    if save is None:
        values.setdefault("f", "json")
    answer = _ask("rest", path=str(path), method=(method or ("POST" if file else "GET")).upper(), values=values,
                  file=os.path.relpath(file, _directory).replace(os.sep, "/") if file else None)
    came = os.path.join(_directory, answer["file"])
    if save is not None:
        os.replace(came, os.path.join(_directory, save))
        return os.path.join(_directory, save)
    try:
        with open(came, encoding="utf-8") as read:
            return json.load(read)
    except ValueError:
        raise RuntimeError(f"{path} did not answer with JSON; give save= a file name to keep what it answered.") from None
    finally:
        os.remove(came)


def _service(address, face: str) -> str:
    """A service's path from any way of writing it: whole, from ``/rest/services`` on, or from its folder on."""
    text = str(address).split("?")[0].strip().rstrip("/")
    at = text.lower().find("/rest/services/")
    text = text[at:] if at >= 0 else "/rest/services/" + text.lstrip("/")
    if not re.search(r"/(Feature|Map|Image)Server(/|$)", text):
        text += "/" + face
    return text


def _layer_path(address) -> str:
    path = _service(address, "FeatureServer")
    return path if re.search(r"/\d+$", path) else path + "/0"


def _features(address, where) -> tuple[dict, dict]:
    """What the layer says of itself, and its features as GeoJSON in WGS 84, a page at a time."""
    path = _layer_path(address)
    about = rest(path)
    key = about.get("objectIdField") or next((f["name"] for f in about.get("fields", []) if f["type"] == "esriFieldTypeOID"), None)
    page = int(about.get("maxRecordCount") or 1000)
    found: list = []
    while True:
        got = rest(path + "/query", f="geojson", where=where or "1=1", outFields="*", outSR=4326, orderByFields=key,
                   resultOffset=len(found), resultRecordCount=page, returnZ=bool(about.get("hasZ")))
        found += got["features"]
        more = got.get("exceededTransferLimit") or (got.get("properties") or {}).get("exceededTransferLimit")
        if not got["features"] or not (more or len(got["features"]) == page):
            return about, {"type": "FeatureCollection", "features": found}


def _name(kind: str) -> str:
    global _made
    _made += 1
    return f"{kind}_{_made}"


def feature_class(address, where=None):
    """A layer of this server as a feature class for grapy: ``feature_class("hosted/trees", "height > 5")``."""
    from grapy import _io

    _, collection = _features(address, where)
    made = os.path.join(_directory, _name("layer"))
    with open(made + ".geojson", "w", encoding="utf-8") as out:
        json.dump(collection, out)
    _io.geojson_to_gpkg(made + ".geojson", made + ".gpkg")
    os.remove(made + ".geojson")
    return made + ".gpkg"


def layer(address, where=None):
    """A layer of this server as a table: a GeoDataFrame, or a DataFrame when it has no shapes.

    The address is the layer's, whole or from its folder on: ``hosted/trees`` is the first layer of that service.
    """
    import pandas

    about, collection = _features(address, where)
    fields = [f for f in about.get("fields", []) if f["type"] != "esriFieldTypeGeometry"]
    names = [f["name"] for f in fields]
    rows = pandas.DataFrame([f.get("properties") or {} for f in collection["features"]], columns=names)
    for field in fields:
        if field["type"] == "esriFieldTypeDate" and pandas.api.types.is_numeric_dtype(rows[field["name"]]):
            rows[field["name"]] = pandas.to_datetime(rows[field["name"]], unit="ms", utc=True)
    if not about.get("geometryType"):
        return rows
    import geopandas
    from shapely.geometry import shape

    return geopandas.GeoDataFrame(rows, crs=4326, geometry=[
        shape(f["geometry"]) if f.get("geometry") else None for f in collection["features"]])


def raster(address, cells=4_000_000):
    """An image service of this server as a GeoTIFF: the path to give ``grapy.Raster`` or ``rasterio.open``. An image of more
    than ``cells`` cells is read coarser."""
    path = _service(address, "ImageServer")
    about = rest(path)
    box = about.get("fullExtent") or about["extent"]
    reference = box["spatialReference"].get("latestWkid") or box["spatialReference"]["wkid"]
    wide = max(1, round((box["xmax"] - box["xmin"]) / about["pixelSizeX"]))
    high = max(1, round((box["ymax"] - box["ymin"]) / about["pixelSizeY"]))
    coarser = max(1.0, (wide * high / cells) ** 0.5, wide / int(about.get("maxImageWidth") or 4096), high / int(about.get("maxImageHeight") or 4096))
    return rest(path + "/exportImage", save=_name("image") + ".tif", f="image", format="tiff", bboxSR=reference, imageSR=reference,
                bbox=f'{box["xmin"]},{box["ymin"]},{box["xmax"]},{box["ymax"]}', size=f"{max(1, round(wide / coarser))},{max(1, round(high / coarser))}",
                interpolation="RSP_NearestNeighbor")


def item(id):
    """A file kept as an item — a CSV, a spreadsheet, a shapefile — by its item id: the path to open."""
    about = rest(f"/sharing/rest/content/items/{id}")
    name = re.sub(r"[^\w.-]", "_", os.path.basename(str(about.get("name") or id))).lstrip(".") or str(id)
    return rest(f"/sharing/rest/content/items/{id}/data", save=name)


def layers(text=""):
    """The feature and image services you may read whose words hold ``text``: a table of title, type, address and owner."""
    import pandas

    asked = f'({text}) AND ' if text else ""
    found: list = []
    start = 1
    while start > 0 and len(found) < 1000:
        got = rest("/sharing/rest/search", q=asked + '(type:"Feature Service" OR type:"Image Service")', start=start, num=100)
        found += got.get("results", [])
        start = got.get("nextStart", -1)
    return pandas.DataFrame([{"title": r["title"], "type": r["type"], "owner": r["owner"],
                              "address": re.sub(r"^.*?/rest/services/", "", r.get("url") or "")} for r in found],
                            columns=["title", "type", "owner", "address"])


def publish(data, name):
    """Publishes a table, with shapes or without, a feature class or a GeoTIFF as a layer or an image service of yours: its address."""
    name = str(name)
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,39}", name):
        raise ValueError("A name is letters, digits, _ and -, up to 40, starting with a letter or a digit.")
    from grapy import _io

    written = os.path.join(_directory, _name("out"))
    if hasattr(data, "to_crs"):
        shapes = data.to_crs(4326) if data.crs is not None else data
        with open(written + ".geojson", "w", encoding="utf-8") as out:
            out.write(shapes.to_json(default=str, drop_id=True))
    elif hasattr(data, "to_json") and hasattr(data, "columns"):
        rows = json.loads(data.to_json(orient="records", date_format="iso"))
        with open(written + ".geojson", "w", encoding="utf-8") as out:
            json.dump({"type": "FeatureCollection", "features": [{"type": "Feature", "geometry": None, "properties": row} for row in rows]}, out)
    elif hasattr(data, "catalogPath") or str(data).lower().endswith((".tif", ".tiff")):
        path = getattr(data, "catalogPath", None) or str(data)
        if getattr(data, "isTemporary", False):
            path = written + "_memory.tif"
            data.save(path)
        _io.raster_to_geotiff(path, written + ".tif")
        made = rest("/admin/coverages/upload", file=written + ".tif", name=name)
        os.remove(written + ".tif")
        return f"hosted/{made.get('name') or name}/ImageServer"
    elif ".gpkg" in str(data).lower():
        _io.gpkg_to_geojson(str(data), written + ".geojson")
    else:
        raise TypeError("publish takes a table, a feature class of grapy's or a GeoTIFF.")

    owner = rest("/sharing/rest/community/self")["username"]
    mine = f"/sharing/rest/content/users/{owner}"
    # The file is an item only until it is published: what stays is the layer.
    added = rest(mine + "/addItem", file=written + ".geojson", type="GeoJson", title=name)["id"]
    os.remove(written + ".geojson")
    try:
        made = rest(mine + "/publish", method="POST", itemId=added, filetype="geojson", publishParameters={"name": name})["services"][0]
        if made.get("success") is False or "serviceurl" not in made:
            raise RuntimeError((made.get("error") or {}).get("message") or f"{name} was not published.")
    finally:
        rest(f"{mine}/items/{added}/delete", method="POST", permanentDelete=True)
    return re.sub(r"^.*?/rest/services/", "", made["serviceurl"])


class map:  # noqa: A001 — the name a notebook's reader expects
    """A map under the cell: ``graticula.map("hosted/trees", "hosted/roads")``; each a layer's address, a GeoDataFrame,
    GeoJSON or a feature class of grapy's."""

    def __init__(self, *layers, height=420):
        self.layers = []
        self.height = int(height)
        for one in layers:
            self.add(one)

    def add(self, layer):
        # Refused here and not when it is drawn: an object that fails to draw itself is shown as its name and nothing else.
        self.layers.append(self._drawn(layer))
        return self

    @staticmethod
    def _drawn(one):
        if hasattr(one, "to_crs"):
            shapes = one.to_crs(4326) if one.crs is not None else one
            return {"geojson": json.loads(shapes.to_json(default=str))}
        if isinstance(one, dict):
            kind = one.get("type")
            if kind == "FeatureCollection" and isinstance(one.get("features"), list):
                whole = one
            elif kind == "Feature":
                whole = {"type": "FeatureCollection", "features": [one]}
            elif kind in ("Point", "MultiPoint", "LineString", "MultiLineString", "Polygon", "MultiPolygon", "GeometryCollection"):
                whole = {"type": "FeatureCollection", "features": [{"type": "Feature", "properties": {}, "geometry": one}]}
            else:
                raise ValueError("A dictionary on a map is GeoJSON: a FeatureCollection, a Feature or a geometry.")
            return {"geojson": json.loads(json.dumps(whole, default=str))}
        if ".gpkg" in str(one).lower():
            from grapy import _io

            written = os.path.join(_directory, _name("map") + ".geojson")
            try:
                _io.gpkg_to_geojson(str(one), written)
                with open(written, encoding="utf-8") as read:
                    return {"geojson": json.load(read)}
            finally:
                if os.path.exists(written):
                    os.remove(written)
        if not isinstance(one, str):
            raise TypeError("A map takes a layer's address, a GeoDataFrame, GeoJSON or a feature class of grapy's.")
        return {"address": _service(one, "ImageServer") if "ImageServer" in one else _layer_path(one)}

    def _repr_mimebundle_(self):
        drawn = self.layers
        return {"application/vnd.graticula.map+json": {"layers": drawn, "height": self.height},
                "text/plain": f"<map of {len(drawn)} layer{'' if len(drawn) == 1 else 's'}>"}


def module():
    made = types.ModuleType("graticula", __doc__)
    for name in ("rest", "layer", "feature_class", "raster", "item", "layers", "publish", "map"):
        setattr(made, name, globals()[name])
    made.display = _display
    return made
