"""Deep learning on hosted images: training data, training, and the four tasks that run a model (ADR-376 §5.5).

The work is ADR-248's: this module reads what the server wrote and hands the answers back. A model is a deep learning
package item, or the JSON of a definition; training data is an item whose file is a zip of the folder Export Training
Data For Deep Learning writes, since a hosted deployment has no shared folder to name."""
from __future__ import annotations

import json
import os
import re
import zipfile

import numpy as np

from ._hosted import Refused, task
from ._hosted_cubes import _listed, _run, pdf
from ._hosted_grid import Grids


def _tool(function, *a, **k):
    from ._deeplearning import FrameworkMissing
    try:
        return _run(function, *a, **k)
    except FrameworkMissing as failed:
        raise Refused(str(failed)) from failed


def _model(call, name="model"):
    if call.given(name):
        path = call.file(name)
        with open(path, "rb") as read:
            if read.read(2) == b"PK":
                return path
        with open(path, encoding="utf-8-sig") as read:
            return read.read()
    sent = call.text(name)
    if not sent:
        raise Refused(f"{name} is needed: a deep learning package item.")
    return sent


def _arguments(call, name="modelArguments"):
    """The model's arguments: an object, or the list of name and value pairs."""
    if not call.has(name):
        return None
    sent = call.json(name)
    if isinstance(sent, list):
        return {str(p["name"]): p.get("value") for p in sent if isinstance(p, dict) and "name" in p}
    if not isinstance(sent, dict):
        raise Refused(f"{name} is an object of names and values.")
    return sent


def _images(call, name="inputRaster"):
    """``(name, path, grids)`` for the image, or for each item of it when every item is worked on by itself."""
    if call.flag("processAllRasterItems"):
        listed = _listed(call, name)
        return [(said or f"Image {i + 1}", os.path.join(call.directory, os.path.relpath(file, call.directory)) if os.path.isabs(file) else file, None)
                for i, (file, _, _, _, said) in enumerate(listed)]
    grids = Grids(call, name)
    path = grids.temporary()
    values, empty = grids.bands(name)
    grids.raster(values, empty).save(path)
    return [("", path, grids)]


def _layer(call, name):
    from . import _io
    if not call.given(name):
        return None
    path = os.path.join(call.directory, f"_{name}.gpkg")
    if not os.path.exists(path):
        call.layer(name)
        _io.geojson_to_gpkg(call.file(name), path)
    return path


def _found(path):
    """A feature class as shapes in longitude and latitude, and rows."""
    from . import ListFields, da
    from ._hosted import _moved
    from .analysis import _schema
    import pyproj
    skipped = ("objectid", "fid", "shape", "geom", "shape_length", "shape_area")
    names = [f.name for f in ListFields(path) if f.name.lower() not in skipped and f.type not in ("Geometry", "OID")]
    shapes, rows = [], []
    with da.SearchCursor(path, ["SHAPE@", *names]) as cursor:
        for row in cursor:
            shapes.append(getattr(row[0], "_shape", row[0]))
            rows.append(dict(zip(names, row[1:])))
    srid = _schema(path)[2]
    if srid not in (0, 4326) and shapes:
        shapes = list(_moved(np.array(shapes, dtype=object), pyproj.Transformer.from_crs(srid, 4326, always_xy=True)))
    return shapes, rows


@task("ClassifyPixelsUsingDeepLearning", "raster")
def classify_pixels(call):
    """The classes of a pixel model, or the image a translation model makes of the image."""
    from ._deeplearning import read_definition
    from ._dltools import ClassifyPixelsUsingDeepLearning, TranslatePixelsUsingDeepLearning
    from ._hosted_cubes import _again
    from ._raster import _open_bands
    model, sent = _model(call), _arguments(call)
    definition = _tool(read_definition, model, "ClassifyPixelsUsingDeepLearning")
    translates = definition.get("ModelType") == "PixelTranslation"
    images = _images(call)
    done = []
    for said, path, grids in images:
        raster = _tool(TranslatePixelsUsingDeepLearning if translates else ClassifyPixelsUsingDeepLearning, _open_bands(path, "Deep learning"),
                       definition, sent)
        if grids is not None:
            grids.give("outRaster", raster)
        else:
            done.append((raster._grid, np.stack(raster._arrays), np.stack(raster._masks), said, {}))
    if done:
        _again(call, "outRaster", done)
    if not translates:
        _classes(call, "outRaster", definition)


def _classes(call, result, definition):
    call.rasters[result]["classes"] = [{"value": 0, "name": "Background", "color": "#000000"}, *(
        {"value": int(c["Value"]), "name": str(c["Name"]), "color": "#%02x%02x%02x" % tuple(int(v) for v in c["Color"][:3])}
        for c in definition.get("Classes", []) if int(c["Value"]) != 0)]


@task("DetectObjectsUsingDeepLearning", "raster")
def detect_objects(call):
    from ._deeplearning import read_definition
    from ._dltools import DetectObjectsUsingDeepLearning
    if call.flag("usePixelSpace"):
        raise Refused("usePixelSpace works on images in their camera's own space; a hosted image is on the map already.")
    definition = _tool(read_definition, _model(call), "DetectObjectsUsingDeepLearning")
    nms = call.flag("runNMS")
    if nms and not call.has("confidenceScoreField"):
        raise Refused("With runNMS, confidenceScoreField is needed.")
    shapes, rows = [], []
    for n, (said, path, _) in enumerate(_images(call)):
        out = os.path.join(call.directory, f"_found{n}.gpkg")
        _tool(DetectObjectsUsingDeepLearning, path, out, definition, _arguments(call), "NMS" if nms else "NO_NMS", call.text("confidenceScoreField"),
              call.text("classValueField"), call.number("maxOverlapRatio", 0, 0, 1))
        more, their = _found(out)
        shapes += more
        rows += [{**r, "ImageName": said} for r in their] if said else their
    if not rows:
        call.warn("The model found nothing in the image.")
    call.features("outObjects", shapes, rows)


@task("ClassifyObjectsUsingDeepLearning", "raster")
def classify_objects(call):
    from ._deeplearning import read_definition
    from ._dltools import ClassifyObjectsUsingDeepLearning
    definition = _tool(read_definition, _model(call), "ClassifyObjectsUsingDeepLearning")
    shapes, rows = [], []
    for n, (said, path, _) in enumerate(_images(call)):
        out = os.path.join(call.directory, f"_labelled{n}.gpkg")
        _tool(ClassifyObjectsUsingDeepLearning, path, out, definition, _layer(call, "inputFeatures"), call.text("classLabelField", "ClassLabel"),
              "PROCESS_AS_MOSAICKED_IMAGE", _arguments(call))
        more, their = _found(out)
        shapes += more
        rows += [{**r, "ImageName": said} for r in their] if said else their
    call.features("outObjects", shapes, rows)


@task("DetectChangeUsingDeepLearning", "raster")
def detect_change(call):
    from ._deeplearning import read_definition
    from ._dltools import DetectChangeUsingDeepLearning
    from ._raster import _open_bands
    definition = _tool(read_definition, _model(call, "modelDefinition"), "DetectChangeUsingDeepLearning")
    grids = Grids(call, "fromRaster")
    paths = []
    for name in ("fromRaster", "toRaster"):
        paths.append(grids.temporary())
        grids.raster(*grids.bands(name)).save(paths[-1])
    out = grids.temporary()
    _tool(DetectChangeUsingDeepLearning, *paths, out, definition, _arguments(call, "arguments"))
    grids.give("outputRaster", _open_bands(out, "Deep learning"))
    _classes(call, "outputRaster", definition)


@task("ComputeAccuracyForObjectDetection", "raster")
def accuracy(call):
    from ._dlchips import ComputeAccuracyForObjectDetection
    from ._hosted_terrain import table_rows
    out = os.path.join(call.directory, "_accuracy.gpkg")
    for name in ("detectedFeatures", "groundTruthFeatures", "maskFeatures"):
        if call.given(name):
            call.layer(name, (2,))
    _tool(ComputeAccuracyForObjectDetection, _layer(call, "detectedFeatures"), _layer(call, "groundTruthFeatures"), out, None,
          call.text("detectedClassValueField"), call.text("groundTruthClassValueField"), call.number("minIoU", 0.5, 0, 1), _layer(call, "maskFeatures"))
    rows = table_rows(out)
    call.table("outAccuracyTable", rows)
    if call.out("outAccuracyReportName"):
        path = os.path.join(call.directory, "accuracy.pdf")
        _report(path, rows)
        call.answer_file("outAccuracyReport", path, "PDF", "Object detection accuracy")


def _report(path, rows):
    """The table as pages of a PDF, with a bar for each class's F1 score."""
    names = list(rows[0])
    at = [40, 190, 245, 300, 355, 405, 455, 505]
    pages, each = [], 34
    for first in range(0, len(rows), each):
        text = ["BT /F 16 Tf 40 640 Td (Object detection accuracy) Tj ET"]
        for x, name in zip(at, names):
            text.append(f"BT /F 8 Tf {x} 612 Td ({_word(name)[:30]}) Tj ET")
        text.append("0.5 w 0.6 G 40 606 m 572 606 l S")
        for k, row in enumerate(rows[first:first + each]):
            y = 592 - 16 * k
            f1 = float(row.get("F1_Score") or 0)
            text.append(f"0.8 0.88 0.95 rg 300 {y - 3} {max(f1, 0) * 50:.1f} 11 re f 0 g")
            for x, name in zip(at, names):
                v = row[name]
                shown = f"{v:.3f}" if isinstance(v, float) else _word(str(v))[:28]
                text.append(f"BT /F 9 Tf {x} {y} Td ({shown}) Tj ET")
        pages.append("\n".join(text).encode("latin-1", "replace"))
    pdf(path, pages)


def _word(text):
    return re.sub(r"([()\\])", r"\\\1", text)


# ---- training

def _pair(call, name, default):
    sent = call.json(name)
    if sent is None:
        return default, default
    if isinstance(sent, (int, float)):
        return int(sent), int(sent)
    try:
        return int(sent["x"]), int(sent["y"])
    except (KeyError, TypeError, ValueError):
        raise Refused(f'{name} is {{"x": 256, "y": 256}}.') from None


@task("ExportTrainingDataforDeepLearning", "raster")
def export_training(call):
    from ._dlchips import ExportTrainingDataForDeepLearning
    if str(call.text("referenceSystem", "MAP_SPACE")).upper() not in ("MAP_SPACE", "PIXEL_SPACE"):
        raise Refused("referenceSystem is MAP_SPACE or PIXEL_SPACE.")
    folder = os.path.join(call.directory, "training")
    os.makedirs(folder)
    tile, stride = _pair(call, "tileSize", 256), _pair(call, "strideSize", 128)
    name = "inputClassData"
    images = _images(call)
    for n, (said, path, _) in enumerate(images):
        own = os.path.join(folder, re.sub(r"[^\w.-]+", "_", said) or f"image{n}") if len(images) > 1 else folder
        _tool(ExportTrainingDataForDeepLearning, path, own, call.raster_file(name) if call.is_raster(name) else _layer(call, name),
              call.text("chipFormat", "TIFF"), *tile, *stride, "ONLY_TILES_WITH_FEATURES", call.text("metadataFormat", "PASCAL_VOC_rectangles"), 0,
              call.text("classValueField"), call.number("bufferRadius", 0, 0) or None, _layer(call, "inputMaskPolygons"),
              call.number("rotationAngle", 0, 0, 360), str(call.text("referenceSystem", "MAP_SPACE")).upper(), "PROCESS_AS_MOSAICKED_IMAGE",
              "BLACKEN_AROUND_FEATURE" if call.flag("blackenAroundFeature") else "NO_BLACKEN",
              "FIXED_SIZE" if call.flag("fixChipSize", True) else "BOUNDING_BOX",
              call.raster_file("additionalInputRaster") if call.given("additionalInputRaster") else None,
              (call.raster_file("inputInstanceData") if call.is_raster("inputInstanceData") else _layer(call, "inputInstanceData")),
              call.text("instanceClassValueField"), call.number("minPolygonOverlapRatio", 0, 0, 1))
    chips = sum(1 for r, _, fs in os.walk(folder) if os.path.basename(r).lower().startswith("images") or os.path.basename(os.path.dirname(r)) == "images"
                for f in fs if not f.lower().endswith((".tfw", ".pgw", ".jgw", ".xml", ".txt")))
    call.say(f"{chips} image chips were cut.")
    path = os.path.join(call.directory, "training.zip")
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as z:
        for root, _, files in os.walk(folder):
            for f in files:
                z.write(os.path.join(root, f), os.path.relpath(os.path.join(root, f), folder))
    call.answer_file("outLocation", path, "Image Collection", "Training data for deep learning")


def _unpacked(call, name):
    """The folders of training data in the zip the parameter names."""
    from ._dlchips import MANIFEST
    if not call.given(name):
        raise Refused(f"{name} is the item Export Training Data For Deep Learning kept.")
    folder = os.path.join(call.directory, "training")
    with zipfile.ZipFile(call.file(name)) as z:
        root = os.path.realpath(folder)
        if any(not os.path.realpath(os.path.join(folder, m)).startswith(root) for m in z.namelist()):
            raise Refused(f"{name}'s zip holds a path outside itself.")
        z.extractall(folder)
    found = sorted(r for r, _, fs in os.walk(folder) if MANIFEST in fs)
    if not found:
        raise Refused(f"{name} is not training data Export Training Data For Deep Learning wrote.")
    return found


@task("TrainDeepLearningModel", "raster")
def train_model(call):
    from ._dltools import TrainDeepLearningModel
    folders = _unpacked(call, "in_folder")
    kind = call.text("model_type")
    if not kind:
        raise Refused("model_type is needed.")
    out = os.path.join(call.directory, "model")
    _tool(TrainDeepLearningModel, folders, out, call.whole("max_epochs", 20, 1, 1000), kind, call.whole("batch_size", 2, 1),
          _arguments(call, "arguments"), call.number("learning_rate", None, 0) or None, call.text("backbone_model"),
          _model(call, "pretrained_model") if call.given("pretrained_model") else None, call.number("validation_percent", 10, 0, 90),
          "STOP_TRAINING" if call.flag("stop_training", True) else "CONTINUE_TRAINING",
          "FREEZE_MODEL" if call.flag("freeze_Model", True) else "UNFREEZE_MODEL")
    package = next(os.path.join(r, f) for r, _, fs in os.walk(out) for f in fs if f.endswith(".dlpk"))
    call.answer_file("out_item", package, "Deep Learning Package", kind.upper())


@task("QueryDeepLearningModelInfo", "raster")
def model_info(call):
    """What a model is and the arguments it takes."""
    from . import _dltools as t
    from ._deeplearning import read_definition
    definition = _tool(read_definition, _model(call), "QueryDeepLearningModelInfo")
    kind = definition.get("ModelType")
    allowed = {"ObjectDetection": ("padding", "batch_size", "threshold", "nms_overlap", "exclude_pad_detections"),
               "ImageClassification": t._PIXEL_ARGUMENTS, "ChangeDetection": ("padding", "batch_size"),
               "ObjectClassification": t._CLASSIFY_OBJECT_ARGUMENTS, "PixelTranslation": ("padding", "batch_size", "direction")}.get(kind, ())
    usual = {"padding": 0, "batch_size": 4, "threshold": 0.5 if kind == "ObjectDetection" else 0, "nms_overlap": 0.1, "exclude_pad_detections": True,
             "predict_background": True, "test_time_augmentation": False, "score_threshold": 0, "direction": "AtoB"}
    held = definition.grapy.get("arguments") or {}
    call.value("outModelInfo", {"modelInfo": json.dumps({
        "Framework": definition.get("Framework"), "ModelType": kind, "ModelName": definition.get("ModelName"),
        "Architecture": definition.grapy.get("architecture"), "Backbone": definition.grapy.get("backbone"),
        "ImageHeight": definition.get("ImageHeight"), "ImageWidth": definition.get("ImageWidth"), "ExtractBands": definition.get("ExtractBands"),
        "Classes": definition.get("Classes"),
        "ParameterInfo": [{"name": n, "dataType": "string" if isinstance(usual[n], (str, bool)) else "numeric", "value": str(held.get(n, usual[n])),
                           "required": "0", "displayName": n.replace("_", " ").capitalize()} for n in allowed]})})
