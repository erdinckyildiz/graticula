"""A registered raster function's process: computes the windows it is sent, one after another — ADR-395 §5.3.

``python -I`` over a directory that holds the function's files, as a tool is run (``runner.py``), and behind the same fence,
which goes up before the function is imported.

It speaks frames: four bytes, big end first, that say how long a JSON object is, the object, and then the arrays the object
counts, as 64-bit floats, their bands interleaved by pixel. In: ``describe``, ``configure``, ``info`` and ``pixels``. Out:
``ok`` with the answer, or ``why``. The shape of a function — ``getParameterInfo``, ``getConfiguration``,
``updateRasterInfo``, ``updatePixels`` — is the one Esri publishes for Python raster functions; what its page leaves open was
measured with a function of our own in ArcGIS Pro 3.7 (ADR-395 §4): the arguments' names come in lower case, every block has
three dimensions, and a cell beyond the image is 0 with a mask of 0.
"""
from __future__ import annotations

import importlib.util
import inspect
import json
import os
import struct
import sys
import traceback

TYPES = {"u1": "u1", "u2": "u2", "u4": "u4", "i1": "i1", "i2": "i2", "i4": "i4", "f4": "f4", "f8": "f8",
         "t1": "u1", "t2": "u1", "t4": "u1"}
KEPT = 8

_in = None
_out = None


class Wrong(Exception):
    """What is wrong with the function or with what it was given, as whoever asked reads it."""


class Srid(int):
    """An EPSG code that also answers what functions ask of a spatial reference."""

    @property
    def factoryCode(self) -> int:
        return int(self)

    PCSCode = GCSCode = factoryCode


def send(message: dict, data=None) -> None:
    head = json.dumps(message, default=str).encode("utf-8")
    _out.write(struct.pack(">I", len(head)))
    _out.write(head)
    if data is not None:
        _out.write(memoryview(data).cast("B"))
    _out.flush()


def _exactly(count: int):
    parts = bytearray()
    while len(parts) < count:
        read = _in.read(count - len(parts))
        if not read:
            raise EOFError
        parts += read
    return parts


def receive() -> dict:
    return json.loads(_exactly(struct.unpack(">I", _exactly(4))[0]))


def _load(directory: str, module: str):
    """The function's class: the one named as its file, or the only one that has ``updatePixels``."""
    sys.path.insert(0, directory)
    spec = importlib.util.spec_from_file_location(module, os.path.join(directory, module + ".py"))
    loaded = importlib.util.module_from_spec(spec)
    sys.modules[module] = loaded
    spec.loader.exec_module(loaded)
    named = getattr(loaded, module, None)
    if inspect.isclass(named) and hasattr(named, "updatePixels"):
        return named
    found = [c for _, c in inspect.getmembers(loaded, inspect.isclass) if c.__module__ == module and hasattr(c, "updatePixels")]
    if len(found) != 1:
        raise Wrong(f"There is no class named {module} with an updatePixels method in {module}.py" + (
            "." if not found else f", and there are {len(found)} others: name one of them {module}."))
    return found[0]


def _where(error: BaseException, directory: str) -> str:
    """An error as its author looks for it: what it says, and the line of their own file."""
    if isinstance(error, Wrong):
        return str(error)
    said = f"{type(error).__name__}: {error}" if str(error) else type(error).__name__
    said = said.replace(directory + os.sep, "").replace(directory, ".")
    if isinstance(error, SyntaxError) and error.filename:
        return f"{said.split(' (')[0]} (line {error.lineno} of {os.path.basename(error.filename)})"
    own = [f for f in traceback.extract_tb(error.__traceback__) if os.path.dirname(os.path.abspath(f.filename)) == directory]
    return f"{said} (line {own[-1].lineno} of {os.path.basename(own[-1].filename)}, in {own[-1].name})" if own else said


class Function:
    """The function with one set of arguments: its instance and what it answered when it was configured."""

    def __init__(self, made, scalars: dict):
        self.it = made()
        self.scalars = {k.lower(): v for k, v in scalars.items()}
        self.configured = {}
        if hasattr(self.it, "isLicensed"):
            said = self.it.isLicensed(productName="Server", version="12.1", path="", major=12, minor=1.0, build=0, spNumber=0, spBuild=0)
            if isinstance(said, dict) and said.get("okToRun") is False:
                raise Wrong(str(said.get("message") or "The function says it is not licensed to run here."))
        if hasattr(self.it, "getConfiguration"):
            said = self.it.getConfiguration(**self.scalars)
            if said is not None and not isinstance(said, dict):
                raise Wrong("getConfiguration does not return a dictionary.")
            self.configured = said or {}
        self.padding = int(self.configured.get("padding") or 0)
        if not 0 <= self.padding <= 256:
            raise Wrong(f"getConfiguration asks for a padding of {self.padding}; it may be 0 to 256.")

    # One raster as the function is told of it. Each window is told as if it were the whole raster (ADR-395 §5.6 c).
    def _about(self, given: dict, place: dict, take) -> dict:
        import numpy as np

        kind = TYPES[given["pixelType"]]
        size = (place["cellWidth"], place["cellHeight"])
        extent = tuple(place["extent"])
        srid = Srid(place["srid"])
        noes = given["noData"]
        stats = given["statistics"]
        return {
            "bandCount": len(take), "pixelType": given["pixelType"], "cellSize": size, "extent": extent, "nativeExtent": extent,
            "spatialReference": srid, "nativeSpatialReference": srid, "geodataXform": "", "colormap": (), "rasterAttributeTable": (),
            "levelOfDetails": 0, "origin": (extent[0], extent[3]), "resampling": True, "Resampling": True, "bandSelection": False,
            "histogram": (), "histogramX": (),
            "noData": None if any(noes[b] is None or not np.isfinite(noes[b]) for b in take) else np.array([noes[b] for b in take]).astype(kind),
            "statistics": tuple({"minimum": s[0], "maximum": s[1]} for s in (stats[b] for b in take) if s) if all(stats[b] for b in take) else (),
        }

    def info(self, inputs: list[dict], place: dict):
        """What ``updateRasterInfo`` makes of the output, and each raster's bands that are used."""
        takes, told, listed = [], dict(self.scalars), {}
        chosen = self.configured.get("extractBands")
        for given in inputs:
            take = list(range(given["bandCount"]))
            if chosen:
                take = [int(b) for b in chosen]
                if max(take) >= given["bandCount"]:
                    raise Wrong(f"It reads band {max(take) + 1}, and the image it is applied to has {given['bandCount']}.")
            takes.append(take)
            about = self._about(given, place, take)
            if given["many"]:
                listed.setdefault(given["name"], []).append(about)
            else:
                told[given["name"] + "_info"] = about
        told.update({name + "_info": tuple(all_) for name, all_ in listed.items()})
        if not inputs:
            raise Wrong("It takes no raster.")
        first = self._about(inputs[0], place, takes[0])
        if self.configured.get("compositeRasters"):
            whole = dict(first)
            whole["bandCount"] = sum(len(t) for t in takes)
            told["composite_info"] = whole
        output = dict(first)
        if not int(self.configured.get("inheritProperties", 0xFF)) & 2:
            output["noData"] = None
        if int(self.configured.get("invalidateProperties", 0)) & 2:
            output["statistics"] = ()
        told["output_info"] = output
        if hasattr(self.it, "updateRasterInfo"):
            said = self.it.updateRasterInfo(**told)
            if not isinstance(said, dict) or not isinstance(said.get("output_info"), dict):
                raise Wrong("updateRasterInfo does not return its arguments with output_info among them.")
            output = said["output_info"]
        kind = str(output.get("pixelType") or first["pixelType"]).lower()
        if kind not in TYPES:
            raise Wrong(f"updateRasterInfo answers the pixelType '{kind}'; it is one of {', '.join(TYPES)}.")
        output["pixelType"] = kind
        output["bandCount"] = int(output.get("bandCount") or 1)
        if not 1 <= output["bandCount"] <= 64:
            raise Wrong(f"updateRasterInfo answers {output['bandCount']} bands; here a function makes 1 to 64.")
        return output, takes

    def pixels(self, inputs: list[dict], place: dict, windows: list):
        import numpy as np

        output, takes = self.info(inputs, place)
        pad = self.padding
        rows, columns = place["height"], place["width"]
        left, top, right, bottom = place["margins"]
        blocks, listed, whole = {}, {}, []
        dead = np.zeros((rows, columns), dtype=bool)
        for given, take, window in zip(inputs, takes, windows):
            kind = TYPES[given["pixelType"]]
            values = np.zeros((len(take), rows + 2 * pad, columns + 2 * pad), dtype=kind)
            mask = np.zeros(values.shape, dtype="u1")
            for at, band in enumerate(take):
                seen = window[:, :, band]
                none = ~np.isfinite(seen)
                if given["noData"][band] is not None:
                    none |= seen == given["noData"][band]
                fill = given["noData"][band]
                part = np.where(none, fill if fill is not None and np.isfinite(fill) else 0, seen).astype(kind)
                spot = (at, slice(pad - top, pad + rows + bottom), slice(pad - left, pad + columns + right))
                values[spot] = part
                mask[spot] = ~none
                dead |= none[top:top + rows, left:left + columns]
            if self.configured.get("compositeRasters"):
                whole.append((values, mask))
            if given["many"]:
                held = listed.setdefault(given["name"], ([], []))
                held[0].append(values)
                held[1].append(mask)
            else:
                blocks[given["name"] + "_pixels"] = values
                blocks[given["name"] + "_mask"] = mask
        for name, (values, masks) in listed.items():
            blocks[name + "_pixels"], blocks[name + "_mask"] = tuple(values), tuple(masks)
        if whole:
            blocks["composite_pixels"] = np.concatenate([v for v, _ in whole])
            blocks["composite_mask"] = np.concatenate([m for _, m in whole])
        if not self.configured.get("inputMask"):
            blocks = {k: v for k, v in blocks.items() if not k.endswith("_mask")}

        shape = (output["bandCount"], rows, columns)
        props = {"extent": tuple(place["extent"]), "pixelType": TYPES[output["pixelType"]], "spatialReference": Srid(place["srid"]),
                 "cellSize": (place["cellWidth"], place["cellHeight"]), "width": columns, "height": rows,
                 "noData": output.get("noData"), "multidimensionalDefinition": None}
        answer = self.it.updatePixels((0.0, 0.0), shape, props, **blocks)
        if not isinstance(answer, dict) or answer.get("output_pixels") is None:
            raise Wrong("updatePixels does not return its pixel blocks with output_pixels among them.")

        def shaped(block, name):
            block = np.asarray(block)
            if block.shape == shape:
                return block
            if block.ndim == 2 and block.shape == shape[1:] and (shape[0] == 1 or name == "output_mask"):
                return np.broadcast_to(block, shape)
            also = f" The padding of {pad} is cut from the output, as output[:, {pad}:-{pad}, {pad}:-{pad}]." if pad and block.shape[-1:] == (columns + 2 * pad,) else ""
            raise Wrong(f"updatePixels answers {name} of shape {block.shape}, and was asked for {shape}.{also}")

        made = shaped(answer["output_pixels"], "output_pixels")
        if made.dtype.kind not in "biuf":
            raise Wrong(f"updatePixels answers output_pixels of type {made.dtype}, and not numbers.")
        result = made.astype("<f8")
        noes = output.get("noData")
        if noes is not None:
            noes = np.atleast_1d(np.asarray(noes, dtype="f8"))
            for band in range(shape[0]):
                result[band][result[band] == noes[min(band, len(noes) - 1)]] = np.nan
        if answer.get("output_mask") is not None:
            result[shaped(answer["output_mask"], "output_mask") == 0] = np.nan
        else:
            result[:, dead] = np.nan
        result[~np.isfinite(result)] = np.nan
        return output, np.ascontiguousarray(result.transpose(1, 2, 0))


def _parameters(it) -> list[dict]:
    if not hasattr(it, "getParameterInfo"):
        raise Wrong("The class has no getParameterInfo method.")
    said = it.getParameterInfo()
    if not isinstance(said, (list, tuple)):
        raise Wrong("getParameterInfo does not return a list.")
    found, seen = [], set()
    for one in said:
        if not isinstance(one, dict) or not isinstance(one.get("name"), str) or not one["name"].isidentifier():
            raise Wrong("getParameterInfo has a parameter without a name, or with one that Python cannot take as an argument.")
        name, kind = one["name"], str(one.get("dataType") or "").lower()
        if name.lower() in seen:
            raise Wrong(f"getParameterInfo names '{name}' twice.")
        seen.add(name.lower())
        if kind not in ("raster", "rasters", "numeric", "string", "boolean"):
            raise Wrong(f"The parameter '{name}' has the dataType '{one.get('dataType')}'; it is raster, rasters, numeric, string or boolean.")
        value = None if kind.startswith("raster") else one.get("value")
        if value is not None:
            value = bool(value) if kind == "boolean" else float(value) if kind == "numeric" and not isinstance(value, int) else value if kind == "numeric" else str(value)
        found.append({"name": name, "dataType": kind, "value": value, "required": bool(one.get("required", False)),
                      "displayName": str(one.get("displayName") or name), "description": str(one.get("description") or ""),
                      "domain": [str(d) for d in one["domain"]] if kind == "string" and one.get("domain") else None})
    if not any(p["dataType"].startswith("raster") for p in found):
        raise Wrong("getParameterInfo has no parameter of the dataType raster or rasters.")
    return found


def _answer(message: dict, made, prepared: dict):
    do = message["do"]
    if do == "describe":
        it = made()
        return {"parameters": _parameters(it), "name": str(getattr(it, "name", "") or ""), "description": str(getattr(it, "description", "") or "")}, None

    key = json.dumps(message["args"], sort_keys=True)
    held = prepared.pop(key, None) or Function(made, message["args"])
    prepared[key] = held
    while len(prepared) > KEPT:
        prepared.pop(next(iter(prepared)))

    if do == "configure":
        return {"padding": held.padding}, None

    if do == "info":
        output, _ = held.info(message["inputs"], message["place"])
    else:
        import numpy as np

        place = message["place"]
        left, top, right, bottom = place["margins"]
        shape = (place["height"] + top + bottom, place["width"] + left + right)
        windows = [np.frombuffer(message["data"][i], dtype="<f8").reshape((*shape, g["bandCount"])) for i, g in enumerate(message["inputs"])]
        output, result = held.pixels(message["inputs"], place, windows)
        return {"bands": output["bandCount"]}, result

    stats = output.get("statistics") or ()
    if isinstance(stats, dict):
        stats = (stats,)

    def number(of, name):
        try:
            value = float(of[name])
            return value if value == value and abs(value) != float("inf") else None
        except (KeyError, TypeError, ValueError, IndexError):
            return None

    return {"bands": output["bandCount"], "pixelType": output["pixelType"],
            "statistics": [[number(stats[b], "minimum"), number(stats[b], "maximum")] if b < len(stats) else None for b in range(output["bandCount"])]}, None


def main(directory: str) -> int:
    global _in, _out
    directory = os.path.abspath(directory)
    with open(os.path.join(directory, "run.json"), encoding="utf-8") as read:
        run = json.load(read)
    limits = run.get("limits", {})

    # The line to the server is a copy of standard output and standard input; what the function prints leads nowhere.
    _out = os.fdopen(os.dup(1), "wb")
    _in = os.fdopen(os.dup(0), "rb")
    if sys.platform == "win32":
        import msvcrt

        msvcrt.setmode(_in.fileno(), os.O_BINARY)
        msvcrt.setmode(_out.fileno(), os.O_BINARY)
    nowhere = os.open(os.devnull, os.O_RDWR)
    os.dup2(nowhere, 1)
    os.dup2(nowhere, 0)
    sys.stdout = open(os.devnull, "w", encoding="utf-8")

    import numpy  # noqa: F401  Imported before the fence, as a tool's runner does.

    if os.environ.get("GRAPY_UNFENCED") != "1":
        try:
            from grapy import fence

            fence.up(directory, int(limits.get("memory", 2 << 30)), int(limits.get("cpu", 600)),
                     int(limits.get("file", 1 << 30)), int(limits.get("processes", 1024)))
        except (ImportError, RuntimeError) as refused:
            send({"why": f"The function was not started: {refused}."})
            return 3

    os.chdir(directory)
    made, failed = None, None
    try:
        made = _load(directory, run["module"])
    except (Exception, SystemExit) as error:
        failed = _where(error, directory)

    prepared: dict = {}
    while True:
        try:
            message = receive()
            message["data"] = [_exactly(n) for n in message.get("sizes", [])]
        except EOFError:
            return 0
        if made is None:
            send({"why": failed})
            continue
        try:
            answer, data = _answer(message, made, prepared)
        except (Exception, SystemExit) as error:
            send({"why": _where(error, directory)})
            continue
        if data is None:
            send({"ok": answer})
        else:
            send({"ok": answer, "size": data.nbytes}, data)
