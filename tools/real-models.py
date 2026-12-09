#!/usr/bin/env python3
"""Converts real 3D models, made by real tools, with the converters a 3D object layer uses — ADR-282 condition 2.

Usage:  python tools/real-models.py [--only fbx,ifc,usd] [--cache DIR] [--json FILE] [--extra FILE ...]

Each model is downloaded from a pinned commit of a public repository, refused unless its SHA-256 is the one below,
converted by the same command line `ModelConverters` runs (assimp, IfcConvert, usd2glb, found on the path, or named by
the ASSIMP, IFCCONVERT and USD2GLB variables, each split into words so that a stand-in may be `python -I script.py`),
and its glb read back: its size, its nodes, the number of triangles and the size of the box it fills, which must be
what the model is. A model that is refused must be refused, with the converter's own reason. Nothing downloaded is
committed: these are other people's models, under the licences named beside them, used here only to be converted and
measured.

On Linux the converter runs as `ModelConverters` runs it, under `sh -c 'ulimit -v 2097152; exec ...'`, the server's
2 GB address-space ceiling, so a model that needs more is refused here as it would be there; its peak resident memory
is read from the kernel's account of that one child (wait4), taken by a small Python that forks it, so that this
script's own memory is not counted as the converter's. On Windows there is no ulimit, and the peak is the
process's peak working set.

--cache DIR keeps each download in DIR/<source>/<name> and uses it again when its hash is still the pinned one.
--extra FILE converts a local file that is not in the table (its format by its extension), measured and expected
nothing: for a model whose licence lets it be looked at but not named in a script others will run.
--json FILE writes every result as one JSON list.

Why the models are fetched rather than committed: the corpus under tests/ holds only what this project wrote. The
files are named by commit and hash, so a run measures the same bytes every time or fails.
"""

import hashlib
import json
import os
import shlex
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import urllib.request

ASSIMP = "https://raw.githubusercontent.com/assimp/assimp/b39ee4b51d2375501f73ca89ae47c393d6c33a31/test/models/FBX/"
BIM = "https://raw.githubusercontent.com/opensourceBIM/IFC-files/cb96c50f511248cf0df7a16fd4bef0c89a3159f0/"
BSI = "https://raw.githubusercontent.com/buildingSMART/Sample-Test-Files/5030f652e85d3e679b392fcb38bfa3328d6d9f79/"
IOS = "https://raw.githubusercontent.com/IfcOpenShell/IfcOpenShell/4ec25f4842ff080159fb12d47297890c425e59cb/"
USDWG = "https://raw.githubusercontent.com/usd-wg/assets/091bb5c6f8eb665ad4cf9d6c10025cecc07eda88/full_assets/"
BSD3, BIMND, BSIBY = "BSD-3-Clause (Assimp's repository)", "CC BY-ND 4.0 (opensourceBIM/IFC-files)", "CC BY 4.0 (buildingSMART International)"

# (format, name, url at a pinned commit, sha256, made by, licence, expected: None to be refused, else
#  (minimum triangles, (low, high) of the largest side of its box in metres), or ("either", ...) when converting
#  and being refused with a reason are both an answer)
ANY = ("either", 1, (0.0, 1e12))
MODELS = [
    # FBX from three modelling tools: 3ds Max, Blender (three releases) and Maya (two), ASCII and binary.
    ("fbx", "maxPbrMaterial_metalRough.fbx",
     "https://raw.githubusercontent.com/assimp/assimp/f7be3048de830c5b3567c23a04c3746079bfcb67/test/models/FBX/maxPbrMaterial_metalRough.fbx",
     "4b259489329f8dae292faae826f319e26bbd70a9fe91ac95cc6f9691c3b34b2e",
     "Autodesk 3ds Max 2021, FBX SDK 2020.0.1 (ASCII FBX 7.7)", BSD3,
     ("either", 12, (15.0, 30.0))),
    ("fbx", "spider.fbx",
     "https://raw.githubusercontent.com/assimp/assimp/dcfc696e86736a3b869a3efe0e64e09f13609040/test/models/FBX/spider.fbx",
     "37ca4979dec31f5fbf41eaac2594918d56459cad3461e4b35425396142d4fe0a",
     "Blender 2.76 (binary FBX)", BSD3,
     # Either: ADR-282 §4 saw Debian's Assimp 5.2.5 fail on a binary FBX, and Assimp 6.0.6 converts this one (measured
     # 2026-11-20); which the image's packaged Assimp does is what this run is for, and is printed. Converted, it is in
     # metres (ADR-282 §5.5): its UnitScaleFactor is 1, so 19,338 units are 193.4 m, and a converter that ignored the
     # unit scale (19,338) fails here rather than passing.
     ("either", 1000, (150.0, 250.0))),
    ("fbx", "huesitos.fbx", ASSIMP + "huesitos.fbx",
     "1f15e2f0e0b637e97ecd37102330f311d04a95389d3cb009a0309cbd5f4f171d",
     "Blender 2.79 (binary FBX, a skinned character)", BSD3, ("either", 100, (4.0, 7.0))),
    ("fbx", "animation_with_skeleton.fbx", ASSIMP + "animation_with_skeleton.fbx",
     "eb4d07ccc536aff6c7f8c1ecae82c171719b32115d4d4c30ed0be32eb7ab89e3",
     "Blender 2.90.1 (binary FBX, a skeleton and its animation)", BSD3, ("either", 2000, (60.0, 85.0))),
    ("fbx", "cubes_with_names.fbx", ASSIMP + "cubes_with_names.fbx",
     "1070eab19a0af80f31a18d49e47ee522cce86acd08daf2a80c63cfb615ed4006",
     "Autodesk Maya, FBX SDK 2018.1.1 (ASCII FBX 7.5)", BSD3, ("either", 400, (0.25, 0.45))),
    ("fbx", "transparentTest.fbx", ASSIMP + "transparentTest.fbx",
     "db56b36bec8f3b3899d06a68f748d8dc5097665c0c6ae2b631a1ec161b0b88b9",
     "Autodesk Maya, FBX SDK 2017.1 (binary FBX)", BSD3,
     # Assimp 6.0.6 refuses it ("FBX-Tokenize (offset 0x23) block offset is out of range", 2026-12-09): either answer.
     ANY),
    # IFC from four BIM tools: Revit 2010 and 2014, ArchiCAD 20, and SketchUp's IFC Manager; IFC2x3, IFC4 and IFC4x3.
    ("ifc", "hhs-construction.ifc", BIM + "HHS%20Office/construction.ifc",
     "37917ba4dc9ee168fccbd0752a85c7cc927a19541edabb35d436c8511b936c05",
     "Autodesk Revit Architecture 2010 (IFC2x3, an office building)", BIMND,
     (10000, (50.0, 90.0))),
    ("ifc", "hhs-architect.ifc", BIM + "HHS%20Office/architect.ifc",
     "199b33b49859b9e2e420905c33a477a2a5f71011c7db564c5c7077ab14462ff4",
     "Autodesk Revit Architecture 2010 (IFC2x3, the same office's architecture)", BIMND, (400000, (50.0, 90.0))),
    ("ifc", "Schultz_Residence.ifc", BIM + "OpeningDesign.com/Schultz_Residence.ifc",
     "23c5bbd28426fe4e0b490b606d763afd659efa7ca4b0002882288beb8a559b3e",
     "Autodesk Revit 2014, IFC exporter 3.2 (IFC2x3, a house)", BIMND, (250000, (45.0, 80.0))),
    ("ifc", "AC20-FZK-Haus.ifc", IOS + "docs/ifcopenshell-cpp/models/AC20-FZK-Haus.ifc",
     "ea6f04eaf92fac4d7ad0038bc3d2dfea4c094dd3f516ecc33c50bf1835ca108d",
     "Graphisoft ArchiCAD 20 (IFC4, KIT's FZK-Haus)", "IfcOpenShell's repository (LGPL-3.0); the model's own terms are KIT's", (20000, (14.0, 22.0))),
    ("ifc", "bsi-ifc4-Building-Architecture.ifc", BSI + "IFC%204.0.2.1%20%28IFC%204%20ADD2%20TC1%29/Simple-Scene/Building-Architecture.ifc",
     "8790a1e193e82b8e7e7f337ec2633cd40f2120590317a1443503a25b079e2e80",
     "SketchUp 2026, Sketchup-IFC-manager 5.6.0 (IFC4)", BSIBY, (1000, (30.0, 48.0))),
    ("ifc", "bsi-ifc4-Infra-Bridge.ifc", BSI + "IFC%204.0.2.1%20%28IFC%204%20ADD2%20TC1%29/Simple-Scene/Infra-Bridge.ifc",
     "6012bb5e0c33d9923d08fd04e561f0c2d897674a8f3066808494addcadae1276",
     "SketchUp 2026, Sketchup-IFC-manager 5.6.0 (IFC4)", BSIBY, (13000, (45.0, 70.0))),
    ("ifc", "bsi-ifc4x3-Infra-Road.ifc", BSI + "IFC%204.3.2.0%20%28IFC%204.3%20ADD2%29/Simple-Scene/Infra-Road.ifc",
     "a3cb29433d7176bd31ff7535a596b5d7cd4eb7f2fb0eb6eee451612063c1f167",
     "SketchUp 2026, Sketchup-IFC-manager 5.6.0 (IFC4X3_ADD2)", BSIBY, (2500, (55.0, 90.0))),
    # USD in its three forms, zipped, text and binary, from the USD Working Group's assets.
    ("usd", "CarbonFrameBike.usdz", USDWG + "CarbonFrameBike/CarbonFrameBike.usdz",
     "c6ab6be330401744f6d867e0f32c9f4e020aefcea66b06e2c3bf731a46e3f762",
     "A production bicycle for Apple's AR Quick Look, by Robert Schweier and prefrontal cortex", "CC BY-SA 4.0 (usd-wg/assets)",
     (100000, (1.5, 2.5))),
    ("usd", "McUsd.usdz", USDWG + "McUsd/McUsd.usdz",
     "6f3ca1c4f27b135124fda81ccb0662f3616ce390119e42b63173d491fdd8c308",
     "Mineways (a Minecraft scene exported as USD)", "CC BY-NC-SA 4.0 (usd-wg/assets)",
     None),
    ("usd", "UsdCookie.usdz", USDWG + "UsdCookie/UsdCookie.usdz",
     "0549a6b74cc676104cc47e286f347c389b82191a564eeb0ca67731ec5e86fee2",
     "A scanned cookie (usd-wg/assets)", "Apache-2.0 (usd-wg/assets, no asset licence of its own)", (230000, (0.6, 0.9))),
    ("usd", "SoC-ElephantWithMonochord.usdc", USDWG + "ElephantWithMonochord/SoC-ElephantWithMonochord.usdc",
     "c8686c3c707e816e4a259636a6c0fce3f69e8f2611080199c6cbd5a648342368",
     "A.MUSE's Songs of Cultures (binary USD)", "CC BY-SA 4.0 (usd-wg/assets)",
     # A millimetre across: what the stage says (metersPerUnit 0.01 and points of about 0.1), as OpenUSD 0.26 reads it too.
     (2700, (0.0008, 0.003))),
    ("usd", "StandardShaderBall-triangulated.usda", USDWG + "StandardShaderBall/material_surface_geo/triangulated.usda",
     "0f12b10e6baae59f74b8d07f7d5c7a224e9bd8a046a57aa83feafc1c92671dc9",
     "The Standard Shader Ball's surface (text USD)", "CC BY 4.0 (usd-wg/assets)",
     # Its prims are an `over`, which OpenUSD does not draw on its own and tinyusdz converts: kept as converted.
     (46000, (0.07, 0.12))),
    ("usd", "formulaGeo.usda", USDWG + "Vehicles/USD_Mini_Car_Kit/assets/vehicles/formula/geo/formulaGeo.usda",
     "1133ed13c243c4afd8f5f5717f66421a009d55bc0859999c03520accf3558e69",
     "The USD Mini Car Kit's racing car (text USD)", "CC0 (usd-wg/assets)",
     # 12.7 m: the kit is authored in inches (metersPerUnit 0.0254) at a scale of its own, as OpenUSD reads it too.
     (260, (10.0, 15.0))),
]

SOURCES = {"assimp/assimp": "assimp", "opensourceBIM/IFC-files": "opensourcebim", "buildingSMART/Sample-Test-Files": "buildingsmart",
           "IfcOpenShell/IfcOpenShell": "ifcopenshell", "usd-wg/assets": "usd-wg"}

# The command lines of src/Graticula.Host/ModelConverters.cs.
COMMANDS = {
    "fbx": lambda i, o: [*shlex.split(os.environ.get("ASSIMP", "assimp")), "export", i, o, "-fglb2", "-gs"],
    "ifc": lambda i, o: [*shlex.split(os.environ.get("IFCCONVERT", "IfcConvert")), "-y", "-q", i, o],
    "usd": lambda i, o: [*shlex.split(os.environ.get("USD2GLB", "usd2glb")), i, o],
}
KINDS = {".fbx": "fbx", ".ifc": "ifc", ".usdz": "usd", ".usda": "usd", ".usdc": "usd"}
LIMIT_SECONDS = 90
ULIMIT_KB = 2097152


def glb_box(path):
    """Triangles, the size of the box a glb fills (node transforms applied) and its nodes (glTF 2.0)."""
    data = open(path, "rb").read()
    magic, _, length = struct.unpack_from("<4sII", data, 0)
    if magic != b"glTF":
        raise ValueError("not a glb")
    off, gltf, binary = 12, None, b""
    while off < length:
        size, kind = struct.unpack_from("<II", data, off)
        chunk = data[off + 8: off + 8 + size]
        if kind == 0x4E4F534A:
            gltf = json.loads(chunk)
        elif kind == 0x004E4942:
            binary = chunk
        off += 8 + size

    def mul(a, b):
        return [sum(a[r + 4 * k] * b[k + 4 * c] for k in range(4)) for c in range(4) for r in range(4)]

    def local(n):
        if "matrix" in n:
            return n["matrix"]
        t, (x, y, z, w), s = n.get("translation", [0, 0, 0]), n.get("rotation", [0, 0, 0, 1]), n.get("scale", [1, 1, 1])
        r = [1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w), 0,
             2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w), 0,
             2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y), 0, 0, 0, 0, 1]
        return mul([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, t[0], t[1], t[2], 1], mul(r, [s[0], 0, 0, 0, 0, s[1], 0, 0, 0, 0, s[2], 0, 0, 0, 0, 1]))

    acc, views = gltf["accessors"], gltf["bufferViews"]
    lo, hi, triangles = [float("inf")] * 3, [float("-inf")] * 3, 0

    def visit(i, parent):
        nonlocal triangles
        n = gltf["nodes"][i]
        m = mul(parent, local(n))
        for p in gltf["meshes"][n["mesh"]]["primitives"] if "mesh" in n else []:
            a = acc[p["attributes"]["POSITION"]]
            v = views[a["bufferView"]]
            stride, base = v.get("byteStride", 12), v.get("byteOffset", 0) + a.get("byteOffset", 0)
            triangles += (acc[p["indices"]]["count"] if "indices" in p else a["count"]) // 3 if p.get("mode", 4) == 4 else 0
            for k in range(a["count"]):
                x, y, z = struct.unpack_from("<fff", binary, base + k * stride)
                w = (m[0] * x + m[4] * y + m[8] * z + m[12], m[1] * x + m[5] * y + m[9] * z + m[13], m[2] * x + m[6] * y + m[10] * z + m[14])
                for j in range(3):
                    lo[j], hi[j] = min(lo[j], w[j]), max(hi[j], w[j])
        for c in n.get("children", []):
            visit(c, m)

    for i in gltf["scenes"][gltf.get("scene", 0)]["nodes"]:
        visit(i, [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1])
    return triangles, [hi[j] - lo[j] for j in range(3)], len(gltf.get("nodes", []))




# Linux keeps, as a process's peak memory, the peak of the address space it was forked from: a converter forked from
# this script inherits the script's own (a 66 MB model read whole), and its ru_maxrss says that and not its own (the
# arm64 run of 2026-12-09 read 162 MB for every file after the cookie). So the converter is forked by a small Python of
# its own, which waits for it and reports its account on the last line of stderr.
MEASURER = (
    "import os, sys\n"
    "pid = os.fork()\n"
    "if pid == 0:\n"
    "    os.execvp(sys.argv[1], sys.argv[1:])\n"
    "_, status, usage = os.wait4(pid, 0)\n"
    "sys.stderr.write('\\n@peak-kb %d\\n' % usage.ru_maxrss)\n"
    "sys.exit(os.waitstatus_to_exitcode(status))\n")


def run_converter(command):
    """Runs one conversion as the server does: its exit code, what it said, milliseconds, and peak memory in MB."""
    posix = os.name == "posix"
    if posix:
        command = [sys.executable, "-I", "-c", MEASURER,
                   "sh", "-c", f'ulimit -v {ULIMIT_KB}; exec "$0" "$@"', *command]
    start = time.perf_counter()
    process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, start_new_session=posix)
    peak = None
    try:
        out, err = process.communicate(timeout=LIMIT_SECONDS)
        if posix:
            head, marker, tail = err.rpartition(b"\n@peak-kb ")
            if marker:
                err, peak = head, int(tail.split()[0]) / 1024  # kilobytes on Linux
        else:
            peak = windows_peak(process)
    except subprocess.TimeoutExpired:
        if posix:
            os.killpg(process.pid, 9)  # the measurer and the converter under it
        else:
            process.kill()
        out, err = process.communicate()
        process.returncode = -9
    took = (time.perf_counter() - start) * 1000
    text = (out or b"").decode(errors="replace") + "\n" + (err or b"").decode(errors="replace")
    return process.returncode, text, took, peak


def windows_peak(process):
    """The peak working set of a finished child on Windows, in MB, read from its still-open handle."""
    import ctypes
    from ctypes import wintypes

    class Counters(ctypes.Structure):
        _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD), ("PeakWorkingSetSize", ctypes.c_size_t),
                    ("WorkingSetSize", ctypes.c_size_t), ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPagedPoolUsage", ctypes.c_size_t), ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaNonPagedPoolUsage", ctypes.c_size_t), ("PagefileUsage", ctypes.c_size_t),
                    ("PeakPagefileUsage", ctypes.c_size_t)]
    c = Counters()
    c.cb = ctypes.sizeof(c)
    psapi = ctypes.WinDLL("psapi")
    psapi.GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(Counters), wintypes.DWORD]
    if psapi.GetProcessMemoryInfo(wintypes.HANDLE(int(process._handle)), ctypes.byref(c), c.cb):  # noqa: SLF001
        return c.PeakWorkingSetSize / (1 << 20)
    return None


def fetch(url, sha, path):
    """The pinned file at path, downloaded unless a copy with its hash is already there; False when the hash differs."""
    if not (os.path.exists(path) and hashlib.sha256(open(path, "rb").read()).hexdigest() == sha):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with urllib.request.urlopen(url, timeout=120) as answer, open(path, "wb") as out:
            shutil.copyfileobj(answer, out)
    return hashlib.sha256(open(path, "rb").read()).hexdigest() == sha


def measure(kind, name, path, made, licence, expected, work):
    """Converts one model and says whether the answer is the one expected; the record, and ok."""
    glb = os.path.join(work, name + ".glb")
    if os.path.exists(glb):
        os.remove(glb)
    code, text, took, peak = run_converter(COMMANDS[kind](path, glb))
    said = [l.strip() for l in text.splitlines() if l.strip()]
    reason = next((l for l in said if l.startswith("The ")), said[-1] if said else f"exit {code}")
    record = {"format": kind, "name": name, "made": made, "licence": licence, "bytes": os.path.getsize(path),
              "ms": round(took), "peak_mb": None if peak is None else round(peak, 1)}
    peak_text = "" if peak is None else f", peak {peak:,.0f} MB"
    if code != 0 or not os.path.exists(glb):
        record.update(result="refused", exit=code, reason=reason[:300])
        ok = expected is None or expected[0] == "either"
        print(f"{'ok  ' if ok else 'FAIL'} {name} ({made}; {licence}): refused in {took:.0f} ms{peak_text}, exit {code}: {reason[:300]}")
        return record, ok
    if expected is None:
        record.update(result="converted, expected refused")
        print(f"FAIL {name}: converted, but it was expected to be refused")
        return record, False
    expected = expected[1:] if expected[0] == "either" else expected
    try:
        triangles, size, nodes = glb_box(glb)
    except (ValueError, KeyError, struct.error) as e:
        record.update(result="unreadable glb", reason=str(e))
        print(f"FAIL {name}: the glb could not be read back: {e}")
        return record, False
    low, high = expected[1]
    ok = triangles >= expected[0] and low <= max(size) <= high
    record.update(result="converted", glb_bytes=os.path.getsize(glb), nodes=nodes, triangles=triangles,
                  box=[float(f"{s:.4g}") for s in size])
    print(f"{'ok  ' if ok else 'FAIL'} {name} ({made}; {licence}): {os.path.getsize(path):,} bytes -> "
          f"{os.path.getsize(glb):,} bytes glb in {took:.0f} ms{peak_text}, {nodes:,} nodes, {triangles:,} triangles, "
          f"box {size[0]:.4g} x {size[1]:.4g} x {size[2]:.4g}")
    return record, ok


def argument(flag):
    return sys.argv[sys.argv.index(flag) + 1] if flag in sys.argv else None


def main():
    only = set(argument("--only").split(",")) if argument("--only") else {"fbx", "ifc", "usd"}
    cache = argument("--cache")
    extra = [a for i, a in enumerate(sys.argv) if i > 0 and sys.argv[i - 1] == "--extra"]
    failed, records = 0, []
    work = tempfile.mkdtemp(prefix="real-models-")
    try:
        for kind, name, url, sha, made, licence, expected in MODELS:
            if kind not in only:
                continue
            source = SOURCES[next(s for s in SOURCES if f"/{s}/" in url)]
            path = os.path.join(cache, source, name) if cache else os.path.join(work, name)
            if not fetch(url, sha, path):
                print(f"FAIL {name}: not the pinned file")
                failed += 1
                continue
            record, ok = measure(kind, name, path, made, licence, expected, work)
            records.append({"source": source, **record})
            failed += 0 if ok else 1
        for path in extra:
            kind = KINDS.get(os.path.splitext(path)[1].lower())
            if kind is None or kind not in only:
                continue
            record, _ = measure(kind, os.path.basename(path), path, "a local file", "see where it came from", ANY, work)
            records.append({"source": os.path.basename(os.path.dirname(os.path.abspath(path))), **record})
    finally:
        shutil.rmtree(work, ignore_errors=True)
    if argument("--json"):
        with open(argument("--json"), "w", encoding="utf-8") as out:
            json.dump(records, out, indent=1)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
