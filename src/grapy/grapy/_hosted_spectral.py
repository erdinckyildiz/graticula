"""Many-banded images and the spectra of materials: the hosted spectral tasks (ADR-376 §5.5).

A spectral library is an ENVI one — a ``.sli`` file of numbers beside a ``.hdr`` that describes it, both in a zip — since
that layout is public and Esri's own ``.esl`` is not. Wavelengths are in nanometres here; an image's come from its bands'
metadata as GDAL carries it."""
from __future__ import annotations

import json
import math
import os
import re
import zipfile

import numpy as np

from ._hosted import Refused, task
from ._hosted_grid import Grids

# What each sensor's bands reach, in nanometres, as their operators publish it (USGS for Landsat, ESA for Sentinel,
# NASA/JPL for ASTER): from–to, or centre and width.
_TM = [(450, 520), (520, 600), (630, 690), (760, 900), (1550, 1750), (2080, 2350)]
_OLI = [(435, 451), (452, 512), (533, 590), (636, 673), (851, 879), (1566, 1651), (2107, 2294)]


def _wide(*pairs):
    return [(c - w / 2, c + w / 2) for c, w in pairs]


SENSORS = {
    "LANDSAT-9": _OLI, "LANDSAT-8": _OLI,
    "LANDSAT-7_NO_THERMAL": [(450, 520), (520, 600), (630, 690), (770, 900), (1550, 1750), (2090, 2350)],
    "LANDSAT-5_NO_THERMAL": _TM, "LANDSAT-4_NO_THERMAL": _TM,
    "SENTINEL-3": _wide((400, 15), (412.5, 10), (442.5, 10), (490, 10), (510, 10), (560, 10), (620, 10), (665, 10), (673.75, 7.5), (681.25, 7.5),
                        (708.75, 10), (753.75, 7.5), (761.25, 2.5), (764.375, 3.75), (767.5, 2.5), (778.75, 15), (865, 20), (885, 10), (900, 10),
                        (940, 20), (1020, 40)),
    "SENTINEL-2A": _wide((442.7, 21), (492.4, 66), (559.8, 36), (664.6, 31), (704.1, 15), (740.5, 15), (782.8, 20), (832.8, 106), (864.7, 21),
                         (945.1, 20), (1373.5, 31), (1613.7, 91), (2202.4, 175)),
    "SENTINEL-2B": _wide((442.2, 21), (492.1, 66), (559.0, 36), (664.9, 31), (703.8, 16), (739.1, 15), (779.7, 20), (832.9, 106), (864.0, 22),
                         (943.2, 21), (1376.9, 30), (1610.4, 94), (2185.7, 185)),
    "ASTER_BANDS_1_TO_9": [(520, 600), (630, 690), (760, 860), (760, 860), (1600, 1700), (2145, 2185), (2185, 2225), (2235, 2285), (2295, 2365),
                           (2360, 2430)],
}


class Library:
    """Spectra: ``values`` a row each, their names, and the bands' centres and widths in nanometres (None when unknown)."""

    def __init__(self, names, values, wavelengths=None, widths=None):
        self.names, self.values = [str(n) for n in names], np.atleast_2d(np.asarray(values, float))
        self.wavelengths = None if wavelengths is None else np.asarray(wavelengths, float)
        self.widths = None if widths is None else np.asarray(widths, float)

    @classmethod
    def read(cls, call, name):
        path = call.file(name)
        with open(path, "rb") as read:
            head = read.read(4)
        if head[:2] == b"PK":
            return cls._zip(path, name)
        with open(path, encoding="utf-8", errors="replace") as read:
            text = read.read(200_000_000)
        try:
            sent = json.loads(text)
        except json.JSONDecodeError:
            raise Refused(f"{name} is not a spectral library this server reads: an ENVI library, its .sli and .hdr files in one zip. "
                          "The layout of Esri's own .esl is not published.") from None
        return cls.of(sent, name)

    @classmethod
    def of(cls, sent, name):
        """A library written as JSON: names, and the numbers of each."""
        if isinstance(sent, dict) and sent.get("spectra"):
            rows = sent["spectra"]
            return cls([r.get("name", i + 1) for i, r in enumerate(rows)], _level([r["values"] for r in rows], name), sent.get("wavelengths"), sent.get("fwhm"))
        # The profile a linear unmixing takes: each material's name and its mean in every band.
        if isinstance(sent, dict) and sent.get("Endmembers"):
            rows = sent["Endmembers"]
            return cls([r.get("Name", i + 1) for i, r in enumerate(rows)], _level([r["SpectralProfile"] for r in rows], name))
        if isinstance(sent, dict):
            low = {str(k).lower(): v for k, v in sent.items()}
            names = low.get("endmembernames") or low.get("classnames") or low.get("names")
            values = low.get("spectralprofiles") or low.get("profiles") or low.get("values")
            if names and values:
                return cls(names, _level(values, name), low.get("wavelengths"))
            if low and all(isinstance(v, list) and v and all(isinstance(x, (int, float)) for x in v) for v in sent.values()):
                return cls(list(sent), _level(list(sent.values()), name))
        raise Refused(f"{name} holds no spectra: it is a name and a list of numbers for each material.")

    @classmethod
    def _zip(cls, path, name):
        with zipfile.ZipFile(path) as z:
            files = [i for i in z.infolist() if not i.is_dir()]
            header = next((i for i in files if i.filename.lower().endswith(".hdr")), None)
            if header is None:
                raise Refused(f"{name}'s zip has no .hdr, so it is not an ENVI spectral library.")
            stem = re.sub(r"\.hdr$", "", header.filename, flags=re.I)
            data = next((i for i in files if i is not header and (i.filename == stem or os.path.splitext(i.filename)[0] == os.path.splitext(stem)[0])), None)
            if data is None:
                raise Refused(f"{name}'s zip has a .hdr but not the .sli it describes.")
            if data.file_size > 200_000_000 or header.file_size > 20_000_000:
                raise Refused(f"{name} is larger than 200 MB.")
            text, raw = z.read(header).decode("utf-8", "replace"), z.read(data)
        found = {k.strip().lower(): v.strip() for k, v in re.findall(r"^\s*([\w ]+?)\s*=\s*(\{[^}]*\}|[^\r\n]*)", text, flags=re.M)}

        def listed(key):
            held = found.get(key)
            return None if held is None else [p.strip() for p in held.strip("{} \r\n").split(",") if p.strip()]
        kinds = {"1": "u1", "2": "i2", "3": "i4", "4": "f4", "5": "f8", "12": "u2", "13": "u4", "14": "i8", "15": "u8"}
        try:
            columns, rows = int(found["samples"]), int(found["lines"])
            kind = np.dtype(kinds[found["data type"]]).newbyteorder(">" if found.get("byte order", "0") == "1" else "<")
            values = np.frombuffer(raw, kind, rows * columns, int(found.get("header offset", 0))).reshape(rows, columns).astype(float)
        except (KeyError, ValueError) as failed:
            raise Refused(f"{name}'s header does not describe its numbers.") from failed
        scale = float(found.get("reflectance scale factor") or 1) or 1
        turn = 1000.0 if (found.get("wavelength units", "").lower() or "micrometers").startswith("micro") else 1.0
        waves, widths = listed("wavelength"), listed("fwhm")
        waves = np.array(waves, float) if waves else None
        if waves is not None and "wavelength units" not in found:
            turn = 1000.0 if waves.max() < 100 else 1.0
        names = listed("spectra names") or [f"Spectrum {i + 1}" for i in range(rows)]
        return cls((names + [f"Spectrum {i + 1}" for i in range(len(names), rows)])[:rows], values / scale, None if waves is None else waves * turn,
                   None if not widths else np.array(widths, float) * turn)

    def write(self, call, result, title):
        """The library as an ENVI one, both files in a zip."""
        path = os.path.join(call.directory, "library.zip")

        def listed(values):
            return "{" + ",\n ".join(str(v) for v in values) + "}"
        names = [re.sub(r"[{},\r\n]+", " ", n).strip() or f"Spectrum {i + 1}" for i, n in enumerate(self.names)]
        text = ["ENVI", "description = {Spectra written by Graticula}", f"samples = {self.values.shape[1]}", f"lines = {len(self.values)}", "bands = 1",
                "header offset = 0", "file type = ENVI Spectral Library", "data type = 4", "interleave = bsq", "byte order = 0",
                f"spectra names = {listed(names)}"]
        if self.wavelengths is not None:
            text += ["wavelength units = Nanometers", f"wavelength = {listed(f'{w:.6g}' for w in self.wavelengths)}"]
        if self.widths is not None:
            text.append(f"fwhm = {listed(f'{w:.6g}' for w in self.widths)}")
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr("spectra.sli", self.values.astype("<f4").tobytes())
            z.writestr("spectra.hdr", "\n".join(text) + "\n")
        call.answer_file(result, path, "Spectral Library", title)


def _level(rows, name):
    if len({len(r) for r in rows}) != 1:
        raise Refused(f"The spectra of {name} have different numbers of bands.")
    return rows


def waves_of(call, name):
    """An image's wavelengths and band widths in nanometres, or None: from its bands' metadata, or from what the server
    says of it."""
    import rasterio
    said = call.about(name).get("wavelengths")
    if said:
        return np.array(said, float), None
    centres, widths = [], []
    with rasterio.open(call.raster_file(name)) as read:
        for b in range(1, read.count + 1):
            tags = {k.lower(): v for space in (None, "IMAGERY") for k, v in read.tags(b, ns=space).items()}
            unit = str(tags.get("wavelength_units") or tags.get("wavelength units") or "").lower()
            if "central_wavelength_um" in tags:
                centres.append(float(tags["central_wavelength_um"]) * 1000)
                widths.append(float(tags.get("fwhm_um", "nan")) * 1000)
                continue
            try:
                wave, wide = float(str(tags["wavelength"]).split()[0]), float(str(tags.get("fwhm", "nan")).split()[0])
            except (KeyError, ValueError, IndexError):
                return None, None
            turn = 1000 if unit.startswith("micro") or (not unit and wave < 100) else 1
            centres.append(wave * turn)
            widths.append(wide * turn)
    centres, widths = np.array(centres), np.array(widths)
    return centres, widths if np.all(np.isfinite(widths)) else None


def _edges(centres, widths):
    """Each band's reach: its width about its centre, or half way to its neighbours."""
    if widths is not None:
        return [(c - w / 2, c + w / 2) for c, w in zip(centres, widths)]
    order = np.argsort(centres)
    s = centres[order]
    if len(s) == 1:
        return [(s[0] - 5, s[0] + 5)]
    middle = (s[1:] + s[:-1]) / 2
    low, high = np.append(s[0] - (middle[0] - s[0]), middle), np.append(middle, s[-1] + (s[-1] - middle[-1]))
    out = [None] * len(s)
    for k, o in enumerate(order):
        out[o] = (low[k], high[k])
    return out


def resampled(library, edges, gaussian=False):
    """The spectra as a sensor with these bands would see them. A band that no sample of the library falls in is read
    between its neighbours; one beyond the library's reach is refused."""
    if library.wavelengths is None:
        raise Refused("The spectral library has no wavelengths, so its bands cannot be matched.")
    order = np.argsort(library.wavelengths)
    waves, values = library.wavelengths[order], library.values[:, order]
    good = np.isfinite(values).all(0) & (np.abs(values) < 1e30).all(0)
    waves, values = waves[good], values[:, good]
    if len(waves) < 2:
        raise Refused("The spectral library has fewer than two bands with values.")
    out = np.zeros((len(values), len(edges)))
    slack = np.median(np.diff(waves)) * 1.5
    for b, (low, high) in enumerate(edges):
        centre, wide = (low + high) / 2, max(high - low, 1e-6)
        if centre < waves[0] - slack or centre > waves[-1] + slack:
            raise Refused(f"The library reaches from {waves[0]:.0f} to {waves[-1]:.0f} nm; a band of the target lies at {centre:.0f} nm.")
        if gaussian:
            weight = np.exp(-0.5 * ((waves - centre) / (wide / (2 * math.sqrt(2 * math.log(2))))) ** 2)
            weight = np.where(np.abs(waves - centre) <= 1.5 * wide, weight, 0)
        else:
            weight = ((waves >= low) & (waves <= high)).astype(float)
        out[:, b] = values @ weight / weight.sum() if weight.sum() > 1e-9 else [np.interp(centre, waves, v) for v in values]
    return out


def _continuum(values, waves):
    """Spectra over their upper convex hull (Clark and Roush 1984): ``values`` a row each."""
    waves = np.arange(values.shape[1], dtype=float) if waves is None else np.asarray(waves, float)
    order = np.argsort(waves)
    x, y = waves[order], values[:, order]
    n = len(x)
    # The hull at each band is the highest chord that passes over it, so every pair of bands is tried at once.
    hull = y.copy()
    for i in range(n):
        for j in range(i + 2, n):
            t = (x[i + 1:j] - x[i]) / (x[j] - x[i])
            np.maximum(hull[:, i + 1:j], y[:, i:i + 1] * (1 - t) + y[:, j:j + 1] * t, out=hull[:, i + 1:j])
    out = np.empty_like(values)
    out[:, order] = np.divide(y, hull, out=np.zeros_like(y), where=hull > 0)
    return out


def _cube(call, name="inputRaster", least=2):
    """An image as rows of spectra, and which cells they are."""
    grids = Grids(call, name, cells=30_000_000)
    values, empty = grids.bands(name)
    if len(values) < least:
        raise Refused(f"{name} has {len(values)} band; this tool compares bands and needs {least} or more.")
    if values.size > 1_000_000_000:
        raise Refused(f"{name} holds {values.size:,} values; at most 1,000,000,000 are worked on. Ask for a larger cell size in context.")
    void = empty.any(0)
    if void.all():
        raise Refused(f"{name} has no cell with a value in every band.")
    return grids, values[:, ~void].T.astype(np.float32), void


def _put(grids, void, rows, names=None, result="outputRaster"):
    rows = rows[:, None] if rows.ndim == 1 else rows
    out = np.zeros((rows.shape[1], *void.shape), np.float32)
    out[:, ~void] = rows.T
    grids.write(result, out if len(out) > 1 else out[0], void, names)


def _parts(rows, size=200_000):
    return (slice(i, i + size) for i in range(0, len(rows), size))


def _spread(rows):
    """Mean and inverse covariance; a covariance without an inverse is steadied by a little of its own mean variance."""
    middle = rows.mean(0, dtype=np.float64)
    spread = np.cov(rows, rowvar=False, dtype=np.float64)
    spread = np.atleast_2d(spread)
    spread += np.eye(len(spread)) * max(np.trace(spread) / len(spread) * 1e-6, 1e-12)
    return middle, np.linalg.inv(spread)


@task("DetectImageAnomalies", "raster")
def anomalies(call):
    """How unlike the rest of the image each cell is, from 0 to 1. RXD is Reed and Yu's (1990) distance from the
    background, given as the share of a normal background nearer than it; UTD is Ashton and Schaum's (1998) uniform
    target; KMEANS the distance from the nearest cluster, by the cluster's own spread."""
    grids, rows, void = _cube(call)
    how = call.choice("method", ("RXD", "UTD", "KMEANS"), "RXD")
    if how == "KMEANS":
        from scipy.cluster.vq import kmeans2
        count = call.whole("numClusters", None, 2, 100)
        if count is None:
            raise Refused("With KMEANS, numClusters is needed.")
        some = rows[:: max(1, len(rows) // 50_000)].astype(np.float64)
        size = some.std(0)
        size[size == 0] = 1
        centres = kmeans2(some / size, count, seed=1, minit="++")[0]
        centres = centres[np.isfinite(centres).all(1)]
        score, own = np.empty(len(rows)), np.empty(len(rows), int)
        for p in _parts(rows):
            x = rows[p] / size
            far = np.maximum((x ** 2).sum(1)[:, None] - 2 * x @ centres.T + (centres ** 2).sum(1), 0)
            own[p] = far.argmin(1)
            score[p] = np.sqrt(far.min(1))
        usual = np.sqrt(np.bincount(own, score ** 2, len(centres)) / np.maximum(np.bincount(own, minlength=len(centres)), 1))
        score = score / np.maximum(usual[own], 1e-12)
        return _put(grids, void, _between(score))
    held = np.ones(len(rows), bool)
    if call.given("backgroundRegion"):
        held = ~grids.burn("backgroundRegion")[1][~void]
        if held.sum() <= rows.shape[1] + 1:
            raise Refused("backgroundRegion covers fewer cells than the image has bands, too few to say what is usual.")
    middle, inverse = _spread(rows[held])
    score = np.empty(len(rows))
    if how == "RXD":
        from scipy.stats import chi2
        for p in _parts(rows):
            d = rows[p] - middle
            score[p] = chi2.cdf(np.einsum("ij,jk,ik->i", d, inverse, d), rows.shape[1])
        return _put(grids, void, score)
    toward = inverse @ (1 - middle)
    for p in _parts(rows):
        score[p] = (rows[p] - middle) @ toward
    _put(grids, void, _between(np.abs(score - np.median(score))))


def _between(score):
    """Scores from 0 to 1: the least at 0, and 1 from the value only one cell in a thousand passes."""
    low, high = score.min(), np.quantile(score, 0.999)
    return np.clip((score - low) / (high - low), 0, 1) if high > low else np.zeros(len(score))


def _matched(call, library, name="inputRaster", bands=0):
    """The library's spectra in the image's own bands."""
    centres, widths = waves_of(call, name)
    if centres is not None and library.wavelengths is not None:
        if len(centres) == library.values.shape[1] and np.allclose(centres, library.wavelengths, atol=0.5):
            return library.values, centres
        return resampled(library, _edges(centres, widths)), centres
    if library.values.shape[1] != bands:
        raise Refused(f"The spectra have {library.values.shape[1]} bands and the image {bands}, and " +
                      ("the image" if centres is None else "the library") + " has no wavelengths to match them by.")
    if centres is None:
        call.say("The image has no wavelengths, so its bands are taken in the order of the library's.")
    return library.values, centres


def _spectra(call, name):
    if call.given(name):
        return Library.read(call, name)
    sent = call.json(name)
    if sent is None:
        raise Refused(f"{name} is needed.")
    return Library.of(sent, name)


@task("DetectTargetUsingSpectra", "raster")
def targets(call):
    """How like each material every cell is, from 0 to 1, a band for each: the spectral angle (Kruse et al. 1993), the
    spectral information divergence (Chang 2000) and the two together (Du et al. 2004), the normalised similarity score
    (Nidamanuri and Zbell 2011), the adaptive cosine estimator (Kraut and Scharf 1999), constrained energy minimisation
    (Harsanyi 1993) and the matched filter (Boardman and Kruse 1994). INFERRED: how each is brought to 0–1, since the
    page says only that it is."""
    library = _spectra(call, "inputSpectra")
    grids, rows, void = _cube(call)
    signatures, waves = _matched(call, library, bands=rows.shape[1])
    how = call.choice("method", ("SAM", "SID", "SIDSAM", "NS3", "ACE", "CEM", "MF"), "SAM")
    if call.flag("removeContinuum"):
        if rows.shape[1] > 400:
            raise Refused("removeContinuum works on at most 400 bands.")
        signatures = _continuum(signatures, waves)
        for p in _parts(rows, 50_000):
            rows[p] = _continuum(rows[p].astype(np.float64), waves)
    if len(signatures) > 200:
        raise Refused(f"The library has {len(signatures)} spectra; at most 200 are looked for at once.")
    out = np.empty((len(rows), len(signatures)), np.float32)
    if how in ("ACE", "MF"):
        middle, inverse = _spread(rows)
    if how == "CEM":
        whole = np.zeros((rows.shape[1],) * 2)
        for p in _parts(rows):
            x = rows[p].astype(np.float64)
            whole += x.T @ x
        whole /= len(rows)
        inverse = np.linalg.inv(whole + np.eye(len(whole)) * np.trace(whole) / len(whole) * 1e-6)
    size = np.linalg.norm(signatures, axis=1)
    if (size == 0).any():
        raise Refused("One of the spectra is nothing but zeros.")
    for p in _parts(rows):
        x = rows[p].astype(np.float64)
        if how in ("SAM", "SIDSAM", "NS3"):
            cosine = np.clip(x @ signatures.T / np.maximum(np.linalg.norm(x, axis=1)[:, None] * size, 1e-300), -1, 1)
            angle = np.arccos(cosine)
        if how in ("SID", "SIDSAM"):
            a = np.maximum(x, 1e-12)
            a /= a.sum(1, keepdims=True)
            b = np.maximum(signatures, 1e-12)
            b = b / b.sum(1, keepdims=True)
            la, lb = np.log(a), np.log(b)
            apart = np.maximum((a * la).sum(1)[:, None] - a @ lb.T + (b * lb).sum(1) - la @ b.T, 0)
        if how == "SAM":
            out[p] = 1 - angle / (math.pi / 2)
        elif how == "SID":
            out[p] = np.exp(-apart)
        elif how == "SIDSAM":
            out[p] = np.exp(-apart * np.tan(np.minimum(angle, math.pi / 2 - 1e-6)))
        elif how == "NS3":
            far = np.sqrt(np.maximum((x ** 2).sum(1)[:, None] - 2 * x @ signatures.T + size ** 2, 0) / x.shape[1])
            out[p] = 1 - np.sqrt((far / max(float(signatures.max()), 1e-12)) ** 2 + (1 - cosine) ** 2)
        elif how == "CEM":
            out[p] = x @ inverse @ signatures.T / np.einsum("ij,jk,ik->i", signatures, inverse, signatures)
        else:
            s, d = signatures - middle, x - middle
            top, own = d @ inverse @ s.T, np.einsum("ij,jk,ik->i", s, inverse, s)
            out[p] = top / own if how == "MF" else np.where(top > 0, top ** 2, 0) / np.maximum(own * np.einsum("ij,jk,ik->i", d, inverse, d)[:, None], 1e-300)
    _put(grids, void, np.clip(out, 0, 1), library.names, "outputScoreRaster")


@task("ReduceSpectralBands", "raster")
def reduce_bands(call):
    """The bands of an image as fewer components: principal components, or the minimum noise fraction (Green et al. 1988),
    whose noise is read from the differences between neighbouring cells."""
    from scipy.linalg import eigh
    from ._raster import _Grid
    grids, rows, void = _cube(call)
    count = rows.shape[1]
    kept = call.whole("numberOfComponents", min(count, 20), 1, count)
    how = call.choice("method", ("MNF", "PCA"), "MNF")
    middle = rows.mean(0, dtype=np.float64)
    spread = np.cov(rows, rowvar=False, dtype=np.float64)
    if how == "PCA":
        values, vectors = np.linalg.eigh(spread)
    else:
        values_, empty = grids.bands("inputRaster")
        both = ~empty.any(0)
        both = both[:, 1:] & both[:, :-1]
        if both.sum() < count * 2:
            raise Refused("Too few cells lie beside one another to measure the noise; use PCA.")
        apart = (values_[:, :, 1:].astype(np.float32) - values_[:, :, :-1])[:, both].T
        noise = np.cov(apart, rowvar=False, dtype=np.float64) / 2
        noise += np.eye(count) * max(np.trace(noise) / count * 1e-6, 1e-12)
        values, vectors = eigh(spread, noise)
    order = np.argsort(values)[::-1]
    values, vectors = values[order], vectors[:, order]
    vectors = vectors * np.where(vectors[np.abs(vectors).argmax(0), np.arange(count)] < 0, -1, 1)
    out = np.empty((len(rows), kept), np.float32)
    for p in _parts(rows):
        out[p] = (rows[p] - middle) @ vectors[:, :kept]
    _put(grids, void, out, [f"{how}_{k + 1}" for k in range(kept)])
    if how == "MNF" and call.out("outMNFTransformName"):
        # As the page describes it: a row for each band, a column for each component, and one more — the band's mean.
        from ._hosted_cubes import _On
        g = _Grid(grids.grid.left, grids.grid.top, grids.grid.width, grids.grid.height, count, kept + 1, grids.grid.srid)
        _On(call, g).write("outMNFTransform", np.column_stack([vectors[:, :kept], middle]).astype(np.float32))
    if how == "PCA":
        if call.out("outPCALoadingsName"):
            size = np.sqrt(np.maximum(np.diag(spread), 1e-300))
            call.table("outPCALoadings", [{"Band": b + 1, **{f"PC_{k + 1}": float(vectors[b, k] * math.sqrt(max(values[k], 0)) / size[b]) for k in range(kept)}}
                                          for b in range(count)])
        if call.out("outPCAEigenvaluesName"):
            whole = max(float(values.sum()), 1e-300)
            call.table("outPCAEigenvalues", [{"PC": k + 1, "Eigenvalue": float(v), "Percentage": float(100 * v / whole),
                                              "CumVarPctg": float(100 * values[:k + 1].sum() / whole)} for k, v in enumerate(values[:kept])])


@task("ExtractSpectraFromImage", "raster")
def extract(call):
    """The mean spectrum of each material's places."""
    from ._hosted_cubes import _under
    name = "inputLocationFeature"
    grids = Grids(call, "inputRaster", cells=30_000_000)
    values, empty = grids.bands("inputRaster")
    layer, shapes = grids.shapes(name)
    field = layer.field(call.text("materialNameField") or "", "materialNameField")
    void = np.broadcast_to(empty.any(0), empty.shape)
    found = np.column_stack([_under(shapes, grids.grid, v, e, "NEAREST", "MEAN", 90) for v, e in zip(values, void)])
    held = np.isfinite(found).all(1)
    if not held.any():
        raise Refused("None of the places has a value in every band of the image.")
    names = [str(r.get(field)) if r.get(field) is not None else "" for r in layer.rows]
    centres, widths = waves_of(call, "inputRaster")
    if call.flag("aggregateSpectra", True):
        kinds = sorted({n for n, h in zip(names, held) if h})
        rows = [found[[i for i, n in enumerate(names) if n == k and held[i]]].mean(0) for k in kinds]
    else:
        kinds, rows = [], []
        for i in np.nonzero(held)[0]:
            kinds.append(f"{names[i]} {layer.ids[i]}")
            rows.append(found[i])
    if not held.all():
        call.warn(f"{int((~held).sum())} of {len(held)} places have no value in the image and were left out.")
    if centres is None:
        call.say("The image has no wavelengths, so the library has none: it can be matched with images of the same bands only.")
    Library(kinds, rows, centres, widths).write(call, "outputSpectra", "Spectra from an image")


@task("ResampleLibrarySpectra", "raster")
def resample_library(call):
    library = _spectra(call, "inputLibrarySpectra" if call.given("inputLibrarySpectra") or call.has("inputLibrarySpectra") else "inputSpectra")
    sensor = call.choice("targetSensor", (*SENSORS, "CUSTOM_TARGET_IMAGE_OR_SPECTRA"))
    if sensor is None:
        raise Refused(f"targetSensor is one of {', '.join(SENSORS)} or CUSTOM_TARGET_IMAGE_OR_SPECTRA.")
    if sensor in SENSORS:
        edges = SENSORS[sensor]
    else:
        name = "customTargetImageOrSpectra"
        if not call.given(name):
            raise Refused(f"With CUSTOM_TARGET_IMAGE_OR_SPECTRA, {name} is needed.")
        if call.is_raster(name):
            centres, widths = waves_of(call, name)
        else:
            other = Library.read(call, name)
            centres, widths = other.wavelengths, other.widths
        if centres is None:
            raise Refused(f"{name} has no wavelengths.")
        edges = _edges(centres, widths)
    how = call.choice("resamplingMethod", ("BAND_AVERAGING", "GAUSSIAN_CONVOLUTION"), "BAND_AVERAGING")
    out = resampled(library, edges, how == "GAUSSIAN_CONVOLUTION")
    Library(library.names, out, [(a + b) / 2 for a, b in edges], [b - a for a, b in edges]).write(
        call, "outputLibrarySpectra", f"Spectra for {sensor if sensor in SENSORS else 'a chosen image'}")


@task("LinearSpectralUnmixing", "raster")
def unmix(call):
    """The share of each material in every cell by least squares, the shares held above zero and to a sum of one when
    asked (Heinz and Chang 2001: a material whose share falls below zero is left out and the rest are solved again)."""
    library = _spectra(call, "inputSpectralProfile")
    grids, rows, void = _cube(call)
    ends, waves = _matched(call, library, bands=rows.shape[1])
    if call.flag("removeContinuum"):
        ends = _continuum(ends, waves)
        for p in _parts(rows, 50_000):
            rows[p] = _continuum(rows[p].astype(np.float64), waves)
    options = {str(o).upper() for o in call.list("valueOption")}
    if options - {"SUM_TO_ONE", "NON_NEGATIVE", ""}:
        raise Refused("valueOption lists SUM_TO_ONE and NON_NEGATIVE.")
    several = len(ends)
    if several > rows.shape[1] + ("SUM_TO_ONE" in options):
        raise Refused(f"There are {several} materials and {rows.shape[1]} bands; there can be no more materials than bands.")
    if several > 60:
        raise Refused("At most 60 materials are told apart.")
    out = np.zeros((len(rows), several), np.float32)
    live = np.ones((len(rows), several), bool)
    todo = np.arange(len(rows))
    for _ in range(several):
        key = np.packbits(live[todo], axis=1)
        _, back = np.unique(key, axis=0, return_inverse=True)
        again = []
        for k in range(back.max() + 1):
            who = todo[back.ravel() == k]
            some = live[who[0]]
            a = ends[some].T
            gram = np.linalg.pinv(a.T @ a)
            share = rows[who].astype(np.float64) @ a @ gram
            if "SUM_TO_ONE" in options:
                ones = gram.sum(0)
                share = share + (1 - share.sum(1))[:, None] * ones / ones.sum()
            full = np.zeros((len(who), several))
            full[:, some] = share
            out[who] = full
            if "NON_NEGATIVE" in options:
                bad = full.min(1) < -1e-9
                live[who[bad], full[bad].argmin(1)] = False
                again.append(who[bad & live[who].any(1)])
        todo = np.concatenate(again) if again else np.array([], int)
        if not len(todo):
            break
    if "NON_NEGATIVE" in options:
        out = np.maximum(out, 0)
    _put(grids, void, out, library.names, "result")
