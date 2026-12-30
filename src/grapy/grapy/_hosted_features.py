"""The feature analysis tasks of ADR-376, each from the public description of its method; what a page leaves open is
labelled INFERRED here and listed in the ADR.

The statistics are computed on neighbour lists rather than on a full distance matrix, so the 50,000 features a run is
given fit in memory.
"""
from __future__ import annotations

import datetime
import math
import re

import numpy as np

from ._hosted import MINUTES, METRES, SQUARE_METRES, Layer, Plane, Refused, _unit, metres, task

PAIRS = 60_000_000          # the most neighbour pairs a run may hold
CELLS = 1_000_000           # the most cells of a surface
BINS = 100_000              # the most bins or connecting lines a result may have


# ---- attribute conditions

def _where(layer, clause, what):
    """Which features a where clause picks, decided by SQLite over the attributes in memory."""
    import sqlite3
    base = sqlite3.connect(":memory:")
    fields = [f for f in layer.fields]
    try:
        quoted = ", ".join('"' + f.replace('"', '""') + '"' for f in fields) or '"_none"'
        extra = "" if any(f.lower() == "objectid" for f in fields) else ', "objectid"'
        base.execute(f"CREATE TABLE t ({quoted}{extra})")
        marks = ", ".join("?" * (max(1, len(fields)) + (1 if extra else 0)))
        rows = [[_sql(row.get(f)) for f in fields] or [None] for row in layer.rows]
        base.executemany(f"INSERT INTO t VALUES ({marks})",
                         [r + [_sql(i)] if extra else r for r, i in zip(rows, layer.ids)])
        allowed = {sqlite3.SQLITE_SELECT, sqlite3.SQLITE_READ, sqlite3.SQLITE_FUNCTION}
        base.set_authorizer(lambda action, *_: sqlite3.SQLITE_OK if action in allowed else sqlite3.SQLITE_DENY)
        plain = re.sub(r"\b(?:timestamp|date)\s*(?=')", "", str(clause), flags=re.I)
        picked = {r[0] for r in base.execute(f"SELECT rowid FROM t WHERE ({plain})")}
    except sqlite3.Error as wrong:
        raise Refused(f"{what}: the condition '{clause}' cannot be read: {wrong}.") from None
    finally:
        base.close()
    return np.array([i + 1 in picked for i in range(len(layer))], dtype=bool)


def _sql(value):
    if isinstance(value, bool):
        return int(value)
    if isinstance(value, str) and re.match(r"\d{4}-\d\d-\d\dT\d\d:", value):
        return re.sub(r"(\.\d+)?(Z|[+-]00:00)?$", "", value.replace("T", " ", 1))
    return value if value is None or isinstance(value, (int, float, str)) else str(value)


# ---- neighbours

def _band(xy, distance):
    """Every pair within ``distance`` of each other as a sparse matrix of ones, a feature not its own neighbour."""
    from scipy.sparse import csr_matrix
    from scipy.spatial import cKDTree
    tree = cKDTree(xy)
    if tree.count_neighbors(tree, distance) > PAIRS:
        raise Refused(f"A neighbourhood of {distance:,.0f} metres holds too many of these {len(xy):,} features; give a "
                      "shorter distance.")
    pairs = tree.query_pairs(distance, output_type="ndarray")
    n = len(xy)
    a, b = pairs[:, 0], pairs[:, 1]
    return csr_matrix((np.ones(2 * len(pairs)), (np.concatenate([a, b]), np.concatenate([b, a]))), shape=(n, n))


def _nearest_distance(xy):
    from scipy.spatial import cKDTree
    return cKDTree(xy).query(xy, k=2)[0][:, 1]


def _outlying(nearest):
    """Locational outliers by Tukey's fence on the nearest-neighbour distance. INFERRED: ArcGIS names no rule."""
    q1, q3 = np.quantile(nearest, [0.25, 0.75])
    return nearest > q3 + 1.5 * (q3 - q1)


def _p_two_sided(z):
    from scipy.special import erfc
    return erfc(np.abs(z) / math.sqrt(2))


def _discovered(p, alpha):
    """The p-values Benjamini and Hochberg's (1995) procedure rejects at the rate ``alpha``."""
    known = np.sort(p[np.isfinite(p)])
    if not len(known):
        return np.zeros(len(p), bool)
    passed = np.nonzero(known <= np.arange(1, len(known) + 1) * alpha / len(known))[0]
    return np.zeros(len(p), bool) if not len(passed) else p <= known[passed[-1]]


def _global_z(x, w):
    """Global Moran's I's z-score under randomisation with row-standardised neighbours."""
    n = len(x)
    counts = np.asarray(w.sum(axis=1)).ravel()
    scale = np.divide(1.0, counts, out=np.zeros(n), where=counts > 0)
    d = x - x.mean()
    m2 = float((d * d).sum())
    s0 = float((counts > 0).sum())
    if s0 == 0 or m2 == 0:
        return None
    lag = scale * (w @ d)
    observed = n / s0 * float((d * lag).sum()) / m2
    from scipy.sparse import diags
    r = diags(scale) @ w
    both = r + r.T
    s1 = 0.5 * float(both.multiply(both).sum())
    s2 = float(((np.asarray(r.sum(axis=1)).ravel() + np.asarray(r.sum(axis=0)).ravel()) ** 2).sum())
    b2 = n * float((d ** 4).sum()) / m2 ** 2
    expected = -1 / (n - 1)
    top = n * ((n * n - 3 * n + 3) * s1 - n * s2 + 3 * s0 * s0) - b2 * ((n * n - n) * s1 - 2 * n * s2 + 6 * s0 * s0)
    variance = top / ((n - 1) * (n - 2) * (n - 3) * s0 * s0) - expected ** 2
    return None if variance <= 0 else (observed - expected) / math.sqrt(variance)


def _scale(call, x, xy):
    """The scale of analysis by the steps the Optimized Hot Spot Analysis page documents: the first peak of the global
    statistic over ten growing distances, or the average distance to some of the nearest features."""
    from scipy.spatial import cKDTree
    nearest = _nearest_distance(xy)
    keep = ~_outlying(nearest)
    begin, step = float(nearest[keep].max()), float(nearest[keep].mean())
    n = len(xy)
    tree = cKDTree(xy)
    widest = tree.count_neighbors(tree, begin + 9 * step)
    if step > 0 and widest <= min(PAIRS, 500 * n):
        scores = [_global_z(x, _band(xy, begin + k * step)) for k in range(10)]
        for k in range(1, 9):
            around = scores[k - 1:k + 2]
            if None not in around and around[1] > around[0] and around[1] > around[2]:
                call.say(f"Distance band: {begin + k * step:,.0f} metres, where clustering is most pronounced.")
                return begin + k * step
        k = min(30, max(3, round(0.05 * n)))
    else:
        k = 30
    average = float(tree.query(xy, k=min(k, n - 1) + 1)[0][:, -1].mean())
    standard = math.sqrt(float(((xy - xy.mean(axis=0)) ** 2).sum(axis=1).mean()))
    distance = max(min(average, standard), begin if n < 1000 else 0)
    call.say(f"Distance band: {distance:,.0f} metres, the average distance to {k} neighbours.")
    return distance


# ---- the weighted features hot spots and outliers are found among

def _cells(kind, size, x0, y0, x1, y1):
    """Square or flat-topped hexagonal cells covering a box: their centres and a function that draws them."""
    import shapely
    if kind == "Fishnet":
        columns, rows = int((x1 - x0) // size) + 1, int((y1 - y0) // size) + 1
        _enough(columns * rows)
        cx, cy = np.meshgrid(x0 + (np.arange(columns) + 0.5) * size, y0 + (np.arange(rows) + 0.5) * size)
        centres = np.column_stack([cx.ravel(), cy.ravel()])
        half = size / 2
        return centres, lambda c: shapely.box(c[:, 0] - half, c[:, 1] - half, c[:, 0] + half, c[:, 1] + half)
    side = size / math.sqrt(3)
    columns, rows = int(math.ceil((x1 - x0) / (1.5 * side))) + 2, int(math.ceil((y1 - y0) / size)) + 2
    _enough(columns * rows)
    q, r = np.meshgrid(np.arange(columns), np.arange(rows))
    centres = np.column_stack([(x0 + q * 1.5 * side).ravel(), (y0 + (r - 0.5 * (q % 2)) * size + size / 2).ravel()])
    return centres, lambda c: _hexagons(c, side, 0.0)


def _enough(count):
    if count > BINS * 20:
        raise Refused(f"The cell size makes {count:,} cells; give a larger one.")


def _hexagons(centres, side, turn):
    import shapely
    angles = np.radians(np.arange(6) * 60.0 + turn)
    ring = np.column_stack([np.cos(angles), np.sin(angles)]) * side
    return shapely.polygons(centres[:, None, :] + np.concatenate([ring, ring[:1]])[None])


def _weighted(call, divide):
    """What is analysed: the layer with its field, or its points counted into cells or polygons."""
    import shapely
    from scipy.spatial import cKDTree
    layer = call.layer("analysisLayer", (0, 2))
    areas = call.optional_layer("aggregationPolygonLayer", (2,))
    bounds = call.optional_layer("boundingPolygonLayer", (2,))
    plane = Plane.over(layer, areas)
    name = call.text("analysisField")
    if name:
        x = layer.numbers(name, "analysisField")
        known = layer.field(name, "analysisField")
        label = known
        if call.text(divide) and call.text(divide).lower() != "none":
            by = layer.numbers(call.text(divide), divide)
            label = f"{known}_per_{layer.field(call.text(divide), divide)}"
            x = np.divide(x, by, out=np.full(len(x), np.nan), where=by != 0)
        good = np.isfinite(x)
        if (~good).any():
            call.warn(f"{int((~good).sum()):,} features have no value to analyse and were left out.")
        layer = layer.keep(good)
        shapes = plane.project(layer.shapes)
        rows = [dict(row, **{label: float(v)}) if label != known else dict(row) for row, v in zip(layer.rows, x[good])]
        x = x[good]
    else:
        if layer.dimension != 0:
            raise Refused("Give analysisField: without one the layer's points are counted, and this layer holds polygons.")
        points = plane.project(shapely.points(layer.points()))
        label = "Join_Count"
        if areas is not None:
            shapes = plane.project(areas.shapes)
            found = shapely.STRtree(points).query(shapes, predicate="intersects")
            x = np.bincount(found[0], minlength=len(shapes)).astype(float)
            rows = [dict(row, Join_Count=int(v)) for row, v in zip(areas.rows, x)]
        else:
            xy = shapely.get_coordinates(points)
            kind = call.choice("shapeType", ("Fishnet", "Hexagon"), "Fishnet")
            size = call.length("cellSize", "cellSizeUnits", least=1e-6) or _cell_size(call, xy)
            inside = None
            x0, y0 = xy.min(axis=0)
            x1, y1 = xy.max(axis=0)
            if bounds is not None:
                inside = shapely.union_all(plane.project(bounds.shapes))
                x0, y0, x1, y1 = inside.bounds
                held = shapely.contains(inside, points) | shapely.intersects(inside, points)
                if not held.any():
                    raise Refused("No point lies inside boundingPolygonLayer.")
                if not held.all():
                    call.warn(f"{int((~held).sum()):,} points lie outside boundingPolygonLayer and were left out.")
                xy = xy[held]
            centres, draw = _cells(kind, size, x0, y0, x1, y1)
            at = cKDTree(centres).query(xy)[1]
            x = np.bincount(at, minlength=len(centres)).astype(float)
            kept = x > 0
            if inside is not None:
                shapely.prepare(inside)
                kept |= shapely.contains(inside, shapely.points(centres))
            shapes, x = draw(centres[kept]), x[kept]
            rows = [{"Join_Count": int(v)} for v in x]
    if len(x) < 30:
        raise Refused(f"There are {len(x)} features to compare; this analysis needs at least 30.")
    if x.min() == x.max():
        raise Refused("Every feature has the same value, so there is nothing to compare.")
    return plane, shapes, rows, x, label


def _cell_size(call, xy):
    """The documented default: twice the larger of the average and the median nearest-neighbour distance."""
    unique = np.unique(xy, axis=0)
    if len(unique) < 4:
        raise Refused("Too few different places to choose a cell size from; give cellSize.")
    nearest = _nearest_distance(unique)
    nearest = nearest[~_outlying(nearest)]
    extent = float((xy.max(axis=0) - xy.min(axis=0)).max())
    size = max(2 * max(float(nearest.mean()), float(np.median(nearest))), extent / 200)
    call.say(f"Cell size: {size:,.0f} metres.")
    return size


def _centres(shapes):
    import shapely
    return shapely.get_coordinates(shapely.centroid(shapes))


@task("FindHotSpots", "feature")
def find_hot_spots(call):
    """Getis and Ord's Gi* with a fixed distance band and the false discovery rate correction."""
    plane, shapes, rows, x, label = _weighted(call, "divideByField")
    xy = _centres(shapes)
    band = call.length("distanceBand", "distanceBandUnits", least=1e-6) or _scale(call, x, xy)
    w = _band(xy, band)
    n = len(x)
    counts = np.asarray(w.sum(axis=1)).ravel() + 1
    mean, s = x.mean(), x.std()
    # A feature whose neighbourhood is everything has no spread to compare with.
    spread = np.sqrt(np.maximum((n * counts - counts ** 2) / (n - 1), 0))
    z = np.divide(w @ x + x - mean * counts, s * spread, out=np.zeros(n), where=spread > 0)
    p = _p_two_sided(z)
    bins = np.zeros(n, int)
    for level, alpha in ((1, 0.10), (2, 0.05), (3, 0.01)):
        bins[_discovered(p, alpha)] = level
    bins = np.where(z < 0, -bins, bins)
    call.say(f"{int((bins > 0).sum()):,} hot and {int((bins < 0).sum()):,} cold of {n:,} features.")
    call.features("hotSpotsResultLayer", shapes, [
        dict(row, GiZScore=float(a), GiPValue=float(b), NNeighbors=int(c), Gi_Bin=int(d),
             Gi_Text=_CONFIDENCE[int(d)]) for row, a, b, c, d in zip(rows, z, p, counts, bins)], plane)
    del label


_CONFIDENCE = {3: "Hot Spot with 99% Confidence", 2: "Hot Spot with 95% Confidence", 1: "Hot Spot with 90% Confidence",
               0: "Not Significant", -1: "Cold Spot with 90% Confidence", -2: "Cold Spot with 95% Confidence",
               -3: "Cold Spot with 99% Confidence"}


@task("FindOutliers", "feature")
def find_outliers(call):
    """Anselin's local Moran's I with conditional permutations and the false discovery rate correction."""
    plane, shapes, rows, x, label = _weighted(call, "dividedByField")
    xy = _centres(shapes)
    permutations = {"Speed": 199, "Balance": 499, "Precision": 999}[
        call.choice("permutations", ("Speed", "Balance", "Precision"), "Balance")]
    band = call.length("distanceBand", "distanceBandUnits", least=1e-6) or _scale(call, x, xy)
    band = max(band, float(_nearest_distance(xy).max()) * (1 + 1e-9)) if not call.has("distanceBand") else band
    w = _band(xy, band)
    n = len(x)
    k = np.diff(w.indptr)
    d = x - x.mean()
    s2 = float((d * d).sum()) / (n - 1)
    lag = np.divide(w @ d, k, out=np.zeros(n), where=k > 0)
    index = d / s2 * lag
    expected = np.where(k > 0, -1 / (n - 1), 0)
    b2 = (n - 1) * float((d ** 4).sum()) / float((d * d).sum()) ** 2
    squares = np.divide(1.0, k, out=np.zeros(n), where=k > 0)
    variance = ((n - b2) * squares / (n - 1) + (2 * b2 - n) * (np.where(k > 0, 1.0, 0) - squares) / ((n - 1) * (n - 2))
                - expected ** 2)
    z = np.divide(index - expected, np.sqrt(np.maximum(variance, 0)), out=np.full(n, np.nan), where=variance > 1e-15)
    p = np.full(n, np.nan)
    most = int(k.max())
    if most:
        # One table of random draws from the other features serves every feature: its first k draws are the
        # neighbours (Anselin 1995's conditional permutation, as commonly computed).
        random = np.random.default_rng(1)
        most_kept = min(most, n - 1)
        draws = np.argsort(random.random((permutations, n - 1)), axis=1)[:, :most_kept] if n <= 4000 else np.stack(
            [random.choice(n - 1, most_kept, replace=False) for _ in range(permutations)])
        for i in np.nonzero(k)[0]:
            chosen = draws[:, :k[i]]
            other = d[chosen + (chosen >= i)].mean(axis=1) * d[i] / s2
            larger = int((other >= index[i]).sum())
            p[i] = (min(larger, permutations - larger) + 1) / (permutations + 1)
    found = _discovered(p, 0.05)
    kinds = np.where(d >= 0, np.where(lag >= 0, "HH", "HL"), np.where(lag >= 0, "LH", "LL"))
    text = {"HH": "High-High Cluster", "HL": "High-Low Outlier", "LH": "Low-High Outlier", "LL": "Low-Low Cluster"}
    out = []
    for i, row in enumerate(rows):
        kind = kinds[i] if found[i] else "NN" if k[i] == 0 else "NS"
        out.append(dict(row, LMiIndex=float(index[i]), LMiZScore=float(z[i]), LMiPValue=float(p[i]), COType=kind,
                        NNeighbors=int(k[i]), CO_Text=text.get(kind, "Not Significant")))
    call.say(f"{int((found & np.isin(kinds, ['HL', 'LH'])).sum()):,} outliers and "
             f"{int((found & np.isin(kinds, ['HH', 'LL'])).sum()):,} features in clusters, of {n:,}.")
    call.features("outlierResultLayer", shapes, out, plane)
    del label


# ---- point clusters

SPANS = {"second": 1.0, "minute": 60.0, "hour": 3600.0, "day": 86400.0, "week": 604800.0, "month": 2629800.0,
         "year": 31557600.0}


def _when(value):
    """A date as seconds, from the text or the milliseconds a layer holds it as; NaN where there is none."""
    if value in (None, ""):
        return math.nan
    if isinstance(value, (int, float)):
        return float(value) / 1000
    try:
        at = datetime.datetime.fromisoformat(str(value).replace("Z", "+00:00"))
    except ValueError:
        raise Refused(f"timeField holds '{value}', which is not a date.") from None
    return (at if at.tzinfo else at.replace(tzinfo=datetime.timezone.utc)).timestamp()


@task("FindPointClusters", "feature")
def find_point_clusters(call):
    """DBSCAN (Ester et al. 1996), HDBSCAN (Campello et al. 2013) or OPTICS (Ankerst et al. 1999)."""
    import shapely
    layer = call.layer("analysisLayer", (0,))
    least = call.whole("minFeaturesCluster", least=2)
    if least is None:
        raise Refused("minFeaturesCluster is required: the fewest features that make a cluster.")
    plane = Plane.over(layer)
    shapes = plane.project(layer.shapes)
    xy = shapely.get_coordinates(plane.project(shapely.points(layer.points())))
    n = len(xy)
    if least > n:
        raise Refused(f"minFeaturesCluster is {least}, and the layer has {n} points.")
    distance = call.length("searchDistance", "searchDistanceUnit", "Miles", least=1e-9)
    method = call.choice("method", ("DBSCAN", "HDBSCAN", "OPTICS"), "DBSCAN" if distance else "HDBSCAN")
    times, span = None, None
    if call.text("timeField"):
        if method == "HDBSCAN":
            raise Refused("timeField works with DBSCAN and OPTICS.")
        name = layer.field(call.text("timeField"), "timeField")
        times = np.array([_when(row.get(name)) for row in layer.rows])
        unit = _unit(call.text("searchTimeUnit", "Days"))
        amount = call.number("searchTimeInterval", least=0)
        if amount is None or unit not in SPANS:
            raise Refused("With timeField give searchTimeInterval and searchTimeUnit: Seconds, Minutes, Hours, Days, "
                          "Weeks, Months or Years.")
        span = amount * SPANS[unit]
        if not np.isfinite(times).all():
            raise Refused(f"Some features have no {name}; filter them out.")
    more = [{} for _ in range(n)]
    if method == "DBSCAN":
        if not distance:
            raise Refused("DBSCAN needs searchDistance.")
        labels = _dbscan(xy, distance, least, times, span)
    elif method == "HDBSCAN":
        labels, chance, outlying, exemplar = _hdbscan(xy, least)
        more = [{"PROB": float(a), "OUTLIER": float(b), "EXEMPLAR": int(c)} for a, b, c in zip(chance, outlying, exemplar)]
    else:
        order, reach = _optics(xy, distance or math.inf, least, times, span)
        labels = _reachability_clusters(order, reach, least, call.number("sensitivity", 50.0, 0, 100))
        place = np.empty(n, int)
        place[order] = np.arange(n)
        more = [{"REACHORDER": int(place[i]), "REACHDIST": float(reach[i])} for i in range(n)]
    colours = _colours(xy, labels)
    count = int(labels.max()) if n else 0
    call.say(f"{max(count, 0):,} clusters; {int((labels < 1).sum()):,} of {n:,} points are noise.")
    call.features("pointClustersResultLayer", shapes, [
        dict(row, CLUSTER_ID=int(c), COLOR_ID=int(k), **m) for row, c, k, m in zip(layer.rows, labels, colours, more)], plane)


def _dbscan(xy, distance, least, times=None, span=None):
    """Cluster numbers from 1, -1 for noise: the core points' connected parts, and the points one of them reaches."""
    from scipy.sparse.csgraph import connected_components
    w = _band(xy, distance)
    if times is not None:
        pairs = w.tocoo()
        near = np.abs(times[pairs.row] - times[pairs.col]) <= span
        from scipy.sparse import csr_matrix
        w = csr_matrix((pairs.data[near], (pairs.row[near], pairs.col[near])), shape=w.shape)
    n = len(xy)
    core = np.diff(w.indptr) + 1 >= least
    labels = np.full(n, -1)
    if not core.any():
        return labels
    inside = np.nonzero(core)[0]
    parts = connected_components(w[inside][:, inside], directed=False)[1]
    labels[inside] = parts
    for i in np.nonzero(~core)[0]:
        beside = w.indices[w.indptr[i]:w.indptr[i + 1]]
        beside = beside[core[beside]]
        if len(beside):
            labels[i] = labels[beside].min()
    # Numbered in the order the features come.
    first = {}
    for value in labels:
        if value >= 0 and value not in first:
            first[value] = len(first) + 1
    return np.array([first.get(v, -1) for v in labels])


def _hdbscan(xy, least):
    """Campello, Moulavi and Sander's hierarchy on mutual reachability, its clusters picked by excess of mass."""
    from scipy.spatial import cKDTree
    n = len(xy)
    core = cKDTree(xy).query(xy, k=least)[0][:, -1]
    # Prim's spanning tree, one row of distances at a time.
    joined, best, parent = np.zeros(n, bool), np.full(n, np.inf), np.zeros(n, int)
    edges = np.empty((n - 1, 3))
    at = 0
    for step in range(n - 1):
        joined[at] = True
        d = np.maximum(np.maximum(np.hypot(xy[:, 0] - xy[at, 0], xy[:, 1] - xy[at, 1]), core[at]), core)
        closer = (d < best) & ~joined
        best[closer], parent[closer] = d[closer], at
        at = int(np.argmin(np.where(joined, np.inf, best)))
        edges[step] = parent[at], at, best[at]
    edges = edges[np.argsort(edges[:, 2], kind="stable")]
    # The single linkage tree: node n + i joins two nodes at edges[i]'s distance.
    root, label = np.arange(2 * n - 1), np.arange(n)
    del label
    size = np.concatenate([np.ones(n, int), np.zeros(n - 1, int)])
    children = np.zeros((n - 1, 2), int)

    def find(a):
        while root[a] != a:
            root[a] = root[root[a]]
            a = root[a]
        return a
    for i, (a, b, _) in enumerate(edges):
        a, b = find(int(a)), find(int(b))
        children[i] = a, b
        root[a] = root[b] = n + i
        size[n + i] = size[a] + size[b]
    strength = np.divide(1.0, edges[:, 2], out=np.full(n - 1, np.inf), where=edges[:, 2] > 0)
    biggest = 1 / edges[edges[:, 2] > 0, 2].min() if (edges[:, 2] > 0).any() else 1.0
    strength = np.minimum(strength, biggest * 10)

    def leaves(node):
        stack, found = [node], []
        while stack:
            at = stack.pop()
            if at < n:
                found.append(at)
            else:
                stack.extend(children[at - n])
        return found
    # The condensed tree: a cluster lives until it parts into two of at least ``least`` points.
    birth, up, falls = [0.0], [-1], [[]]     # per cluster: its birth, its parent, and (point, strength) that left it
    splits = [[]]                             # per cluster: its two children
    stack = [(2 * n - 2, 0)]
    while stack:
        node, cluster = stack.pop()
        if node < n:
            falls[cluster].append((node, birth[cluster]))
            continue
        while True:
            a, b = children[node - n]
            s = strength[node - n]
            if size[a] >= least and size[b] >= least:
                for child in (a, b):
                    birth.append(s)
                    up.append(cluster)
                    falls.append([])
                    splits.append([])
                    splits[cluster].append(len(birth) - 1)
                    stack.append((child, len(birth) - 1))
                falls[cluster].append((None, s, int(size[a] + size[b])))
                break
            small, large = (a, b) if size[a] < size[b] else (b, a)
            falls[cluster].extend((p, s) for p in leaves(small))
            if size[large] < least:
                falls[cluster].extend((p, s) for p in leaves(large))
                break
            node = large
    count = len(birth)
    stability = np.zeros(count)
    for c in range(count):
        for fall in falls[c]:
            stability[c] += (fall[1] - birth[c]) * (fall[2] if len(fall) == 3 else 1)
    picked = np.zeros(count, bool)
    worth = stability.copy()
    for c in range(count - 1, -1, -1):
        if splits[c]:
            below = sum(worth[k] for k in splits[c])
            if c == 0 or below > stability[c]:
                worth[c] = below
                continue
        elif c == 0:
            continue
        picked[c] = True
        inner = list(splits[c])
        while inner:
            k = inner.pop()
            picked[k] = False
            inner.extend(splits[k])
    if count == 1:       # one group and nothing that parts it: it is the cluster
        picked[0] = True
    labels, chance, outlying, exemplar = np.full(n, -1), np.zeros(n), np.zeros(n), np.zeros(n, int)
    number = 0
    deepest = np.zeros(count)
    for c in range(count - 1, -1, -1):
        deepest[c] = max([f[1] for f in falls[c]] + [deepest[k] for k in splits[c]], default=0)
    for c in range(count):
        for fall in falls[c]:
            if len(fall) == 2 and deepest[c] > 0:
                outlying[fall[0]] = 1 - fall[1] / deepest[c]
        if not picked[c]:
            continue
        number += 1
        members, below = [], [c]
        while below:
            k = below.pop()
            members.extend(f for f in falls[k] if len(f) == 2)
            below.extend(splits[k])
        top = max(s for _, s in members)
        for p, s in members:
            if count == 1 and s <= 0:
                continue
            labels[p] = number
            chance[p] = min(1.0, s / top) if top > 0 else 1.0
            exemplar[p] = int(s >= top)
    return labels, chance, outlying, exemplar


def _optics(xy, distance, least, times=None, span=None):
    """The order and the reachability distance of every point."""
    n = len(xy)
    reach, done, order = np.full(n, np.inf), np.zeros(n, bool), []
    for start in range(n):
        if done[start]:
            continue
        at = start
        while True:
            done[at] = True
            order.append(at)
            d = np.hypot(xy[:, 0] - xy[at, 0], xy[:, 1] - xy[at, 1])
            if times is not None:
                d = np.where(np.abs(times - times[at]) <= span, d, np.inf)
            core = np.partition(d, least - 1)[least - 1]
            if core <= distance and np.isfinite(core):
                closer = ~done & (d <= distance)
                reach[closer] = np.minimum(reach[closer], np.maximum(d[closer], core))
            waiting = np.where(done, np.inf, reach)
            at = int(np.argmin(waiting))
            if not np.isfinite(waiting[at]):
                break
    return np.array(order), reach


def _reachability_clusters(order, reach, least, sensitivity):
    """Clusters from the reachability plot, parted at its peaks (Sander et al. 2003): a peak parts two valleys when both
    lie well below it. INFERRED: how far below follows ``sensitivity`` — the page says only that a higher one gives
    more compact clusters."""
    n = len(order)
    heights = reach[order].copy()
    ratio = 0.5 + sensitivity / 200
    labels = np.full(n, -1)
    number = 0

    def average(low, high):
        inside = heights[low + 1:high]
        inside = inside[np.isfinite(inside)]
        return float(inside.mean()) if len(inside) else 0.0
    stack = [(0, n)]
    kept = []
    while stack:
        low, high = stack.pop()
        if high - low < least:
            continue
        inner = heights[low + 1:high]
        parted = False
        for peak in np.argsort(-inner, kind="stable")[: min(len(inner), 200)]:
            at = low + 1 + int(peak)
            height = heights[at]
            if not height > 0:
                break
            left, right = at - low >= least, high - at >= least
            if not np.isfinite(height) or (left and right and average(low, at) < ratio * height
                                           and average(at, high) < ratio * height):
                stack.extend([(at, high), (low, at)])
                parted = True
                break
            # A few points beyond a high step are left behind rather than kept in the cluster.
            if left != right:
                a, b = (low, at) if left else (at, high)
                if average(a, b) < ratio * height * 0.75:
                    stack.append((a, b))
                    parted = True
                    break
        if not parted:
            kept.append((low, high))
    for low, high in sorted(kept):
        number += 1
        labels[order[low:high]] = number
    return labels


def _colours(xy, labels):
    """A colour from 1 to 8 for each cluster, one its nearest clusters do not have; -1 for noise."""
    count = int(labels.max()) if len(labels) else 0
    colours = np.full(len(labels), -1)
    if count < 1:
        return colours
    centres = np.array([xy[labels == c].mean(axis=0) for c in range(1, count + 1)])
    chosen = np.zeros(count, int)
    from scipy.spatial import cKDTree
    beside = cKDTree(centres).query(centres, k=min(8, count))[1].reshape(count, -1)
    for c in range(count):
        used = {chosen[k] for k in beside[c] if k != c}
        chosen[c] = next(v for v in range(1, 9) if v not in used)
    inside = labels > 0
    colours[inside] = chosen[labels[inside] - 1]
    return colours


# ---- similar locations and composite indices

@task("FindSimilarLocations", "feature")
def find_similar_locations(call):
    """Candidates ranked by the sum of squared differences of standardised attributes from the references' average."""
    references = call.layer("inputLayer")
    candidates = call.layer("searchLayer")
    if call.text("inputQuery"):
        picked = _where(references, call.text("inputQuery"), "inputQuery")
        same = set(np.array(references.ids, dtype=object)[picked])
        # "The reference locations specified by this query will not be analyzed as candidates."
        candidates = candidates.keep([i not in same for i in candidates.ids])
        references = references.keep(picked)
    if not len(references) or not len(candidates):
        raise Refused("There is no reference location or no candidate to compare.")
    pairs = []
    for pair in call.list("criteriaFields"):
        if not isinstance(pair, dict) or not pair.get("referenceField") or not pair.get("candidateField"):
            raise Refused('criteriaFields is a list of {"referenceField": …, "candidateField": …}.')
        pairs.append((pair["referenceField"].strip(), pair["candidateField"].strip()))
    pairs = pairs or [(f, f) for f in call.list("analysisFields")]
    if not pairs:
        raise Refused("Give analysisFields or criteriaFields: the attributes to compare.")
    target = np.column_stack([references.numbers(a, "inputLayer") for a, _ in pairs])
    values = np.column_stack([candidates.numbers(b, "searchLayer") for _, b in pairs])
    whole = np.isfinite(values).all(axis=1)
    known = np.isfinite(target).all(axis=1)
    if not known.any() or not whole.any():
        raise Refused("No feature has a value in every field to compare.")
    if not whole.all() or not known.all():
        call.warn(f"{int((~whole).sum() + (~known).sum()):,} features have an empty value and were left out.")
    references, candidates, target, values = references.keep(known), candidates.keep(whole), target[known], values[whole]
    every = np.vstack([target, values])
    spread = every.std(axis=0)
    spread[spread == 0] = 1
    index = (((values - target.mean(axis=0)) / spread) ** 2).sum(axis=1)
    order = np.lexsort((np.arange(len(index)), index))
    most = call.whole("numberOfResults", 0, 0) or len(order)
    order = order[:most]
    rows = [{**{b: row.get(references.field(a, "inputLayer")) for a, b in pairs}, "MATCH_ID": i, "CAND_ID": None,
             "SIMRANK": 0, "SIMINDEX": 0.0} for row, i in zip(references.rows, references.ids)]
    rows += [dict(candidates.rows[k], MATCH_ID=None, CAND_ID=candidates.ids[k], SIMRANK=r, SIMINDEX=float(index[k]))
             for r, k in enumerate(order, 1)]
    shapes = list(references.shapes) + [candidates.shapes[k] for k in order]
    if references.dimension != candidates.dimension:
        import shapely
        shapes = shapely.centroid(np.array(shapes, dtype=object))
    call.features("similarResultLayer", shapes, rows)


@task("CalculateCompositeIndex", "feature")
def calculate_composite_index(call):
    """Variables scaled, weighted and combined into one index, by the methods the page names."""
    layer = call.layer("inputLayer") if not call.has("_table") else None
    variables = call.list("inputVariables")
    if len(variables) < 2 or not all(isinstance(v, dict) and v.get("field") for v in variables):
        raise Refused('inputVariables is a list of two or more {"field": …, "reverseVariable": …, "weight": …}.')
    method = call.choice("indexMethod", ("meanScaled", "meanPercentile", "meanRaw", "geomeanScaled", "geomeanPercentile",
                                         "geomeanRaw", "sumFlagsPercentile"), "meanScaled")
    names = [layer.field(v["field"], "inputVariables") for v in variables]
    x = np.column_stack([layer.numbers(name, "inputVariables") for name in names])
    whole = np.isfinite(x).all(axis=1)
    if not whole.any():
        raise Refused("No record has a value in every variable.")
    if not whole.all():
        call.warn(f"{int((~whole).sum()):,} records have a missing value and were left out.")
    layer, x = layer.keep(whole), x[whole]
    weights = np.array([float(v.get("weight", 1) or 1) for v in variables])
    if (weights <= 0).any():
        raise Refused("A variable's weight is greater than zero.")
    for k, v in enumerate(variables):
        if str(v.get("reverseVariable", "false")).lower() == "true":
            x[:, k] = x[:, k].max() + x[:, k].min() - x[:, k]
    if method.endswith("Scaled"):
        low, high = x.min(axis=0), x.max(axis=0)
        scaled = np.divide(x - low, high - low, out=np.zeros_like(x), where=high > low)
    elif method.endswith("Percentile"):
        scaled = np.column_stack([_ranked(x[:, k]) for k in range(x.shape[1])])
    else:
        scaled = x
    if method == "sumFlagsPercentile":
        scaled = (scaled >= 0.9).astype(float)
        raw = (scaled * weights).sum(axis=1)
    elif method.startswith("geomean"):
        if (scaled < 0).any():
            raise Refused("A geometric mean needs variables without negative values.")
        with np.errstate(divide="ignore"):
            raw = np.exp((np.log(scaled) * weights).sum(axis=1) / weights.sum())
    else:
        raw = (scaled * weights).sum(axis=1) / weights.sum()
    index = raw.max() + raw.min() - raw if call.flag("outputIndexReverse") else raw
    limits = call.json("outputIndexMinMax")
    if isinstance(limits, str):
        import json
        try:
            limits = json.loads(limits.replace("'", '"'))
        except json.JSONDecodeError:
            raise Refused('outputIndexMinMax is {"min": 0, "max": 100}.') from None
    limits = limits[0] if isinstance(limits, list) and limits else limits
    if isinstance(limits, dict) and limits.get("min") is not None and limits.get("max") is not None:
        low, high = float(limits["min"]), float(limits["max"])
        spread = index.max() - index.min()
        index = low + (index - index.min()) / spread * (high - low) if spread > 0 else np.full(len(index), low)
    percentile = _ranked(index) * 100
    rank = np.searchsorted(np.sort(index), index) + 1
    spread = index.std()
    even = np.minimum(((index - index.min()) / (index.max() - index.min()) * 5).astype(int), 4) + 1 if spread > 0 else \
        np.ones(len(index), int)
    fifth = np.minimum((percentile / 20).astype(int), 4) + 1
    away = (index - index.mean()) / spread if spread > 0 else np.zeros(len(index))
    standard = np.clip(np.floor(away + 0.5), -3, 3).astype(int)
    rows = []
    for i, row in enumerate(layer.rows):
        rows.append(dict(row, **{f"{name}_PREPROCESSED": float(scaled[i, k]) for k, name in enumerate(names)},
                         INDEX_RAW=float(raw[i]), INDEX_VALUE=float(index[i]), INDEX_RANK=int(rank[i]),
                         INDEX_PCTL=float(percentile[i]), INDEX_QUANTILE=int(fifth[i]), INDEX_EQINTERVAL=int(even[i]),
                         INDEX_STDDEV=int(standard[i])))
    call.features("indexResultLayer", layer.shapes, rows)


def _ranked(x):
    """Each value's rank between 0 and 1, equal values sharing theirs."""
    from scipy.stats import rankdata
    return (rankdata(x) - 1) / max(len(x) - 1, 1)


# ---- surfaces drawn as classed areas

def _classes(values, kind, count, manual=None):
    """The upper limits of the classes of a surface's values."""
    low, high = float(values.min()), float(values.max())
    if manual is not None:
        return np.array(sorted(float(v) for v in manual))
    if low == high:
        return np.array([high])
    if kind == "EqualInterval":
        return np.linspace(low, high, count + 1)[1:]
    if kind == "EqualArea":
        return np.unique(np.quantile(values, np.arange(1, count + 1) / count))
    if kind == "GeometricInterval":
        # Widths in a geometric series whose ratio spreads the values over the classes most evenly.
        best, chosen = None, None
        for ratio in np.concatenate([np.geomspace(0.25, 1, 25), np.geomspace(1.05, 6, 40)]):
            widths = ratio ** np.arange(count)
            breaks = low + np.cumsum(widths) / widths.sum() * (high - low)
            held = np.histogram(values, np.concatenate([[low], breaks]))[0]
            score = float((held.astype(float) ** 2).sum())
            if best is None or score < best:
                best, chosen = score, breaks
        return chosen
    if kind == "StandardDeviation":
        mean, spread = float(values.mean()), float(values.std())
        step = spread if count >= 6 else spread * 2
        breaks = mean + (np.arange(-(count // 2), count - count // 2) + 0.5) * step
        return np.append(breaks[(breaks > low) & (breaks < high)][: count - 1], high)
    return _natural(values, count)


def _natural(values, count):
    """Fisher and Jenks's optimal classes, on a 1,000-bin histogram of the values."""
    held, edges = np.histogram(values, 1000)
    centres = (edges[:-1] + edges[1:]) / 2
    used = held > 0
    held, centres, tops = held[used].astype(float), centres[used], edges[1:][used]
    n = len(held)
    if n <= count:
        return tops
    w, wx = np.concatenate([[0], np.cumsum(held)]), np.concatenate([[0], np.cumsum(held * centres)])
    wxx = np.concatenate([[0], np.cumsum(held * centres ** 2)])

    def cost(a, b):       # classes from a (an array) up to b
        total = w[b] - w[a]
        return wxx[b] - wxx[a] - (wx[b] - wx[a]) ** 2 / np.maximum(total, 1e-12)
    best = np.array([cost(np.array([0]), b)[0] if b else 0.0 for b in range(n + 1)])
    back = np.zeros((count + 1, n + 1), int)
    for k in range(2, count + 1):
        new = np.full(n + 1, np.inf)
        for b in range(k, n + 1):
            a = np.arange(k - 1, b)
            total = best[a] + cost(a, b)
            at = int(np.argmin(total))
            new[b], back[k, b] = total[at], a[at]
        best = new
    ends, b = [], n
    for k in range(count, 0, -1):
        ends.append(tops[b - 1])
        b = back[k, b]
    return np.array(ends[::-1])


def _areas(classed, transform, plane, clip, cell):
    """The classes of a grid as smoothed areas that meet: ``(class, shape)`` pairs."""
    import shapely
    from rasterio.features import shapes as traced
    from shapely.geometry import shape
    pieces, kinds = [], []
    for geometry, value in traced(classed.astype(np.int32), mask=classed >= 0, transform=transform):
        pieces.append(shape(geometry))
        kinds.append(int(value))
    if not pieces:
        return []
    pieces, kinds = np.array(pieces, dtype=object), np.array(kinds)
    try:
        pieces = shapely.coverage_simplify(pieces, cell * 1.5, simplify_boundary=True)
    except shapely.errors.GEOSException:
        pass
    out = []
    for value in np.unique(kinds):
        whole = shapely.union_all(pieces[kinds == value])
        if clip is not None:
            whole = shapely.intersection(whole, clip)
        whole = _of_dimension(whole, 2)
        if whole is not None:
            out.append((int(value), whole))
    del plane
    return out


def _of_dimension(shape, dimension):
    """The parts of a shape that have the dimension, as one shape; None with none."""
    import shapely
    if shape is None or shape.is_empty:
        return None
    parts = [p for p in shapely.get_parts(shapely.get_parts([shape])) if shapely.get_dimensions(p) == dimension]
    if not parts:
        return None
    if len(parts) == 1:
        return parts[0]
    return {0: shapely.MultiPoint, 1: shapely.MultiLineString, 2: shapely.MultiPolygon}[dimension](parts)


def _grid(call, plane, box, cell, margin=0.0):
    """The cells of a surface over a box: the context's extent when one is given, never more than ``CELLS``."""
    import shapely
    from rasterio.transform import from_origin
    x0, y0, x1, y1 = box[0] - margin, box[1] - margin, box[2] + margin, box[3] + margin
    extent = context_box(call)
    if extent is not None:
        x0, y0, x1, y1 = shapely.total_bounds(plane.project([shapely.segmentize(extent, 0.1)]))
    width, height = max(x1 - x0, 1e-6), max(y1 - y0, 1e-6)
    if cell is None:
        cell = max(min(width, height) / 1000, math.sqrt(width * height / CELLS))
    if width / cell * height / cell > CELLS * 4:
        raise Refused("The cell size makes too many cells for this extent; give a larger one.")
    columns, rows = max(int(math.ceil(width / cell)), 1), max(int(math.ceil(height / cell)), 1)
    return x0, y0 + rows * cell, cell, rows, columns, from_origin(x0, y0 + rows * cell, cell, cell)


def context_box(call):
    """The context's extent in longitude and latitude, or None."""
    import pyproj
    import shapely
    extent = call.context.get("extent")
    if not isinstance(extent, dict) or extent.get("xmin") in (None, "NaN"):
        return None
    reference = extent.get("spatialReference") or {}
    wkid = int(reference.get("latestWkid") or reference.get("wkid") or 4326)
    box = [float(extent[k]) for k in ("xmin", "ymin", "xmax", "ymax")]
    if wkid not in (4326, 4269):
        box = pyproj.Transformer.from_crs(wkid, 4326, always_xy=True).transform_bounds(*box)
    return shapely.box(*box)


@task("CalculateDensity", "feature")
def calculate_density(call):
    """Silverman's (1986) quartic kernel over points or lines, drawn as classed areas."""
    import shapely
    layer = call.layer("inputLayer", (0, 1))
    bounds = call.optional_layer("boundingPolygonLayer", (2,))
    plane = Plane.over(layer)
    shapes = plane.project(layer.shapes)
    weight = np.ones(len(layer))
    if call.text("field"):
        weight = np.nan_to_num(layer.numbers(call.text("field"), "field"))
        if (weight < 0).any():
            raise Refused("field holds negative values; a density needs counts of zero or more.")
        if weight.sum() == 0:
            raise Refused("field is zero everywhere, so there is no density.")
    lines = layer.dimension == 1
    xy, mass = weighted_points(shapes, weight, lines)
    radius = call.length("radius", "radiusUnits", least=1e-6) or _silverman(xy, mass, len(layer) if lines else weight.sum())
    call.say(f"Search radius: {radius:,.0f} metres.")
    size = call.length("cellSize", "cellSizeUnits", least=1e-6)
    box = (*xy.min(axis=0), *xy.max(axis=0))
    left, top, cell, rows, columns, transform = _grid(call, plane, box, size, radius)
    if radius < cell:
        raise Refused("radius is smaller than a cell; give a larger radius or a smaller cellSize.")
    density = kernel_density(xy, mass, radius, cell, left, top, rows, columns)
    unit = call.choice("areaUnits", ("SquareMiles", "SquareKilometers"), "SquareKilometers")
    density *= SQUARE_METRES[_unit(unit)] / (METRES["mile" if unit == "SquareMiles" else "kilometer"] if lines else 1)
    seen = density > density.max() * 1e-9
    kind = call.choice("classificationType", ("EqualInterval", "GeometricInterval", "NaturalBreaks", "EqualArea",
                                              "StandardDeviation"), "EqualInterval")
    limits = _classes(density[seen], kind, call.whole("numClasses", 10, 1, 32))
    clip = shapely.union_all(plane.project(bounds.shapes)) if bounds is not None else None
    _surface(call, "resultLayer", np.where(seen, density, np.nan), limits, transform, plane, clip, cell,
             f"Value_Min_per_{unit[:-1]}", f"Value_Max_per_{unit[:-1]}", unit, low=0.0)


def weighted_points(shapes, weight, lines):
    """The points a density is spread from, and what each weighs: a line's weight along its length."""
    import shapely
    if lines:
        # A line spreads its weight along its length: pieces no longer than a small step, each at its middle.
        total = float(shapely.length(shapes).sum())
        box = shapely.total_bounds(shapes)
        step = max(min(box[2] - box[0], box[3] - box[1]) / 1000, total / 3_000_000, 1e-3)
        cut = shapely.segmentize(shapes, step)
        xy, which = shapely.get_coordinates(cut, return_index=True)
        parts, owner = shapely.get_parts(cut, return_index=True)
        xy, which = shapely.get_coordinates(parts, return_index=True)
        same = which[1:] == which[:-1]
        middle = ((xy[1:] + xy[:-1]) / 2)[same]
        length = np.hypot(*(xy[1:] - xy[:-1]).T)[same]
        mass = length * weight[owner[which[1:][same]]]
        xy = middle
    else:
        parts, owner = shapely.get_parts(shapes, return_index=True)
        xy, mass = shapely.get_coordinates(parts), weight[owner]
    return xy, mass


def kernel_density(xy, mass, radius, cell, left, top, rows, columns):
    """The quartic kernel of every weighted point summed at each cell, per square unit."""
    from scipy.signal import fftconvolve
    # Each piece is shared among the four cells around it, and the kernel is laid over all of them at once.
    reach = int(math.ceil(radius / cell))
    pad = reach + 1
    grid = np.zeros((rows + 2 * pad, columns + 2 * pad))
    c, r = (xy[:, 0] - left) / cell - 0.5 + pad, (top - xy[:, 1]) / cell - 0.5 + pad
    c0, r0 = np.floor(c).astype(int), np.floor(r).astype(int)
    for dr in (0, 1):
        for dc in (0, 1):
            share = (1 - np.abs(r - r0 - dr)) * (1 - np.abs(c - c0 - dc)) * mass
            inside = (r0 + dr >= 0) & (r0 + dr < grid.shape[0]) & (c0 + dc >= 0) & (c0 + dc < grid.shape[1])
            np.add.at(grid, ((r0 + dr)[inside], (c0 + dc)[inside]), share[inside])
    offsets = np.arange(-reach, reach + 1) * cell
    d2 = offsets[:, None] ** 2 + offsets[None] ** 2
    kernel = np.where(d2 < radius ** 2, 3 / (math.pi * radius ** 2) * (1 - d2 / radius ** 2) ** 2, 0)
    kernel /= kernel.sum() * cell * cell       # the volume under it is exactly one
    return fftconvolve(grid, kernel, mode="same")[pad:-pad, pad:-pad]


def _silverman(xy, mass, count):
    """The documented default radius: 0.9 · min(SD, median distance · √(1/ln 2)) · n^(−0.2)."""
    total = mass.sum()
    d = np.hypot(*(xy - (xy * mass[:, None]).sum(axis=0) / total).T)
    order = np.argsort(d)
    median = d[order][min(np.searchsorted(np.cumsum(mass[order]), total / 2), len(d) - 1)]
    spread = [v for v in (math.sqrt(float((mass * d * d).sum() / total)), float(median) * math.sqrt(1 / math.log(2))) if v > 0]
    if not spread:
        raise Refused("Every feature is in one place; give radius.")
    return 0.9 * min(spread) * max(count, 1) ** -0.2


def _surface(call, name, values, limits, transform, plane, clip, cell, low_name, high_name, unit, low=None):
    """Writes a surface as one area per class."""
    held = np.isfinite(values)
    if not held.any():
        raise Refused("There is no value inside the area.")
    classed = np.full(values.shape, -1)
    classed[held] = np.searchsorted(limits, values[held] * (1 - 1e-12) if limits[-1] > 0 else values[held])
    classed[classed >= len(limits)] = -1 if call.has("classBreaks") else len(limits) - 1
    found = _areas(classed, transform, plane, clip, cell)
    bottom = float(np.nanmin(values)) if low is None else low
    per = SQUARE_METRES[_unit(unit)]
    call.features(name, [s for _, s in found], [
        {"Classes": k, low_name: float(limits[k - 1]) if k else min(bottom, float(limits[0])), high_name: float(limits[k]),
         "AnalysisArea": s.area / per} for k, s in found], plane)


@task("InterpolatePoints", "feature")
def interpolate_points(call):
    """Ordinary kriging in moving neighbourhoods, drawn as classed areas. INFERRED: the page names empirical Bayesian
    kriging, whose simulated semivariograms are not published in full; ``interpolateOption`` sets the neighbourhood."""
    import shapely
    layer = call.layer("inputLayer", (0,))
    values = layer.numbers(call.text("field") or _need("field"), "field")
    good = np.isfinite(values)
    layer, values = layer.keep(good), values[good]
    at_points = call.optional_layer("predictAtPointLayer", (0,))
    bounds = call.optional_layer("boundingPolygonLayer", (2,))
    plane = Plane.over(layer)
    xy = shapely.get_coordinates(plane.project(shapely.points(layer.points())))
    xy, where = np.unique(xy, axis=0, return_inverse=True)
    where = where.ravel()
    held = np.bincount(where, values) / np.bincount(where)
    if len(xy) < 10:
        raise Refused(f"There are {len(xy)} places with a value; interpolation needs at least 10.")
    option = call.whole("interpolateOption", 5, 1, 9)
    neighbours = min(len(xy), {1: 8, 5: 15}.get(option, 8 + 2 * option))
    model = Kriging(xy, held)
    unit = "SquareMiles" if _unit(call.text("_areaUnits")) == "squaremile" else "SquareKilometers"
    clip = shapely.union_all(plane.project(bounds.shapes)) if bounds is not None else None
    box = (*xy.min(axis=0), *xy.max(axis=0))
    if clip is not None:
        box = clip.bounds
    width, height = box[2] - box[0], box[3] - box[1]
    cell = max(math.sqrt(max(width * height, 1e-6) / {1: 40_000, 5: 120_000}.get(option, 250_000)), max(width, height) / 2000)
    left, top, cell, rows, columns, transform = _grid(call, plane, box, cell)
    gx, gy = np.meshgrid(left + (np.arange(columns) + 0.5) * cell, top - (np.arange(rows) + 0.5) * cell)
    places = np.column_stack([gx.ravel(), gy.ravel()])
    inside = np.ones(len(places), bool)
    if clip is not None:
        shapely.prepare(clip)
        inside = shapely.intersects(clip, shapely.box(places[:, 0] - cell / 2, places[:, 1] - cell / 2,
                                                      places[:, 0] + cell / 2, places[:, 1] + cell / 2))
    surface, error = np.full(len(places), np.nan), np.full(len(places), np.nan)
    surface[inside], error[inside] = model.predict(places[inside], neighbours)
    surface, error = surface.reshape(rows, columns), error.reshape(rows, columns)
    kind = call.choice("classificationType", ("EqualArea", "EqualInterval", "GeometricInterval", "NaturalBreaks",
                                              "StandardDeviation", "Manual"), "GeometricInterval")
    manual = None
    if kind == "Manual":
        manual = call.list("classBreaks")
        if not 2 <= len(manual) <= 32:
            raise Refused("With Manual, classBreaks lists from 2 to 32 values.")
    count = call.whole("numClasses", 10, 1, 32)
    _surface(call, "resultLayer", surface, _classes(surface[np.isfinite(surface)], kind, count, manual), transform, plane,
             clip, cell, "Value_Min", "Value_Max", unit)
    if call.flag("outputPredictionError"):
        manual_free = "GeometricInterval" if kind == "Manual" else kind
        known = error[np.isfinite(error)]
        call._sent.pop("classBreaks", None)
        _surface(call, "predictionError", error, _classes(known, manual_free, count), transform, plane, clip, cell,
                 "Value_Min", "Value_Max", unit)
    if at_points is not None:
        places = shapely.get_coordinates(plane.project(shapely.points(at_points.points())))
        ok = np.ones(len(places), bool) if clip is None else shapely.intersects(clip, shapely.points(places))
        guess, wide = np.full(len(places), np.nan), np.full(len(places), np.nan)
        if ok.any():
            guess[ok], wide[ok] = model.predict(places[ok], neighbours)
        call.features("predictedPointLayer", at_points.shapes, [
            dict(row, Included="Yes" if k else "No", Predicted=float(a), StdError=float(b))
            for row, k, a, b in zip(at_points.rows, ok, guess, wide)])
    shown = model.leave_one_out(neighbours)
    call.say(f"Cross-validation: the root mean square error is {shown:,.4g}.")


def _need(name):
    raise Refused(f"{name} is required.")


class Kriging:
    """Ordinary kriging with a semivariogram fitted to the data: spherical or exponential, whichever fits better
    (weighted least squares, Cressie 1985)."""

    def __init__(self, xy, z):
        from scipy.optimize import least_squares
        from scipy.spatial import cKDTree
        self.xy, self.z, self.tree = xy, z, cKDTree(xy)
        random = np.random.default_rng(1)
        some = np.arange(len(xy)) if len(xy) <= 2000 else random.choice(len(xy), 2000, replace=False)
        a, b = np.triu_indices(len(some), 1)
        d = np.hypot(*(xy[some[a]] - xy[some[b]]).T)
        g = 0.5 * (z[some[a]] - z[some[b]]) ** 2
        far = float(np.quantile(d, 0.5))
        near = d <= far
        lag = np.minimum((d[near] / far * 15).astype(int), 14)
        held = np.bincount(lag, minlength=15)
        used = held > 0
        h = np.bincount(lag, d[near], 15)[used] / held[used]
        gamma = np.bincount(lag, g[near], 15)[used] / held[used]
        sill = max(float(z.var()), 1e-12)
        best = None
        for shape in ("spherical", "exponential"):
            def miss(p, shape=shape):
                model = self._gamma(h, shape, *np.abs(p))
                return np.sqrt(held[used]) * (gamma - model) / np.maximum(model, sill * 1e-6)
            fit = least_squares(miss, [sill * 0.1, sill * 0.9, far * 0.7], x_scale=[sill, sill, far])
            if best is None or fit.cost < best[0]:
                best = fit.cost, shape, np.abs(fit.x)
        self.shape, (self.nugget, self.partial, self.range) = best[1], best[2]
        self.range = max(self.range, far * 1e-3)
        if self.nugget + self.partial <= 0:
            self.partial = sill

    @staticmethod
    def _gamma(h, shape, nugget, partial, reach):
        t = h / max(reach, 1e-12)
        rise = np.where(t < 1, 1.5 * t - 0.5 * t ** 3, 1.0) if shape == "spherical" else 1 - np.exp(-3 * t)
        return nugget + partial * rise

    def _solve(self, places, near):
        k = near.shape[1]
        points = self.xy[near]
        apart = np.hypot(points[:, :, None, 0] - points[:, None, :, 0], points[:, :, None, 1] - points[:, None, :, 1])
        a = np.ones((len(places), k + 1, k + 1))
        a[:, :k, :k] = np.where(apart > 0, self._gamma(apart, self.shape, self.nugget, self.partial, self.range), 0)
        a[:, k, k] = 0
        to = np.hypot(points[:, :, 0] - places[:, None, 0], points[:, :, 1] - places[:, None, 1])
        b = np.ones((len(places), k + 1))
        b[:, :k] = np.where(to > 0, self._gamma(to, self.shape, self.nugget, self.partial, self.range), 0)
        w = np.linalg.solve(a + np.eye(k + 1) * 1e-10 * (self.nugget + self.partial), b[..., None])[..., 0]
        return (w[:, :k] * self.z[near]).sum(axis=1), np.sqrt(np.maximum((w * b).sum(axis=1), 0))

    def predict(self, places, neighbours, skip_first=False):
        out, error = np.empty(len(places)), np.empty(len(places))
        for start in range(0, len(places), 20_000):
            part = places[start:start + 20_000]
            near = self.tree.query(part, k=neighbours + skip_first)[1].reshape(len(part), -1)
            near = near[:, 1:] if skip_first else near
            out[start:start + len(part)], error[start:start + len(part)] = self._solve(part, near)
        return out, error

    def leave_one_out(self, neighbours):
        some = np.arange(len(self.xy))[:5000]
        guess = self.predict(self.xy[some], min(neighbours, len(self.xy) - 1), skip_first=True)[0]
        return math.sqrt(float(((guess - self.z[some]) ** 2).mean()))


# ---- centres and dispersion

@task("SummarizeCenterAndDispersion", "feature")
def summarize_center_and_dispersion(call):
    import shapely
    from .stats import _ellipse
    layer = call.layer("analysisLayer")
    asked = call.list("summarizeType") or ["CentralFeature"]
    known = {"centralfeature": "CentralFeature", "meancenter": "MeanCenter", "mediancenter": "MedianCenter",
             "ellipse": "Ellipse"}
    kinds = []
    for word in asked:
        plain = str(word).strip('"').replace(" ", "").lower()
        if plain not in known:
            raise Refused(f"summarizeType is CentralFeature, MeanCenter, MedianCenter or Ellipse; '{word}' was sent.")
        kinds.append(known[plain])
    weight = np.ones(len(layer))
    if call.text("weightField"):
        weight = np.nan_to_num(layer.numbers(call.text("weightField"), "weightField"))
        if (weight < 0).any() or weight.sum() == 0:
            raise Refused("weightField needs values of zero or more, and some above zero.")
    group = layer.field(call.text("groupField"), "groupField") if call.text("groupField") else None
    plane = Plane.over(layer)
    shapes = plane.project(layer.shapes)
    xy = shapely.get_coordinates(shapely.centroid(shapes))
    groups = {}
    for i, row in enumerate(layer.rows):
        groups.setdefault(row.get(group) if group else None, []).append(i)
    size = call.text("ellipseSize", "1")
    found = re.search(r"[123]", size)
    if not found:
        raise Refused("ellipseSize is 1, 2 or 3 standard deviations.")
    size = int(found[0])
    results = {k: ([], []) for k in kinds}
    for key, members in groups.items():
        members = np.array(members)
        members = members[weight[members] > 0]
        if not len(members):
            continue
        p, w = xy[members], weight[members]
        own = {group: key} if group else {}
        mean = (p * w[:, None]).sum(axis=0) / w.sum()
        if "CentralFeature" in kinds:
            total = np.concatenate([np.hypot(p[s:s + 500, None, 0] - p[None, :, 0], p[s:s + 500, None, 1] - p[None, :, 1]) @ w
                                    for s in range(0, len(p), 500)])
            at = members[int(np.argmin(total))]
            results["CentralFeature"][0].append(shapes[at])
            results["CentralFeature"][1].append(dict(layer.rows[at]))
        if "MeanCenter" in kinds:
            results["MeanCenter"][0].append(shapely.Point(mean))
            results["MeanCenter"][1].append(dict(own, Count=len(members)))
        if "MedianCenter" in kinds:
            results["MedianCenter"][0].append(shapely.Point(_median_centre(p, w)))
            results["MedianCenter"][1].append(dict(own, Count=len(members)))
        if "Ellipse" in kinds:
            d = p - mean
            sxx, syy, sxy = float((w * d[:, 0] ** 2).sum()), float((w * d[:, 1] ** 2).sum()), float((w * d[:, 0] * d[:, 1]).sum())
            root = math.sqrt((sxx - syy) ** 2 + 4 * sxy * sxy)
            axis = [size * math.sqrt(2) * math.sqrt(max((sxx + syy + s * root) / (2 * w.sum()), 0)) for s in (1, -1)]
            turn = (90 - math.degrees(0.5 * math.atan2(2 * sxy, sxx - syy))) % 180
            if axis[1] <= 0:
                call.warn("A group of fewer than three places, or of places in a line, has no ellipse.")
                continue
            results["Ellipse"][0].append(_ellipse(mean[0], mean[1], axis[1], axis[0], turn))
            results["Ellipse"][1].append(dict(own, XStdDist=axis[1], YStdDist=axis[0], Rotation=turn, Count=len(members)))
    for kind, name in (("CentralFeature", "centralFeatureResultLayer"), ("MeanCenter", "meanCenterResultLayer"),
                       ("MedianCenter", "medianCenterResultLayer"), ("Ellipse", "ellipseResultLayer")):
        if kind in results:
            if not results[kind][1]:
                raise Refused(f"There is no {kind} to draw from these features.")
            call.features(name, *results[kind], plane)


def _median_centre(p, w):
    """The point with the least total weighted distance (Weiszfeld's iteration, with Vardi and Zhang's 2000 step)."""
    at = (p * w[:, None]).sum(axis=0) / w.sum()
    for _ in range(500):
        d = np.hypot(*(p - at).T)
        off = d > 1e-9
        if not off.any():
            return at
        pull = w[off] / d[off]
        new = (p[off] * pull[:, None]).sum(axis=0) / pull.sum()
        here = w[~off].sum()
        if here:
            r = np.hypot(*((p[off] - at) * pull[:, None]).sum(axis=0))
            if r <= here:
                return at
            new = (1 - here / r) * new + here / r * at
        if np.hypot(*(new - at)) < 1e-4:
            return new
        at = new
    return at


# ---- tessellations

@task("GenerateTessellations", "feature")
def generate_tessellations(call):
    import shapely
    kind = call.choice("binType", ("Square", "Hexagon", "TransverseHexagon", "Diamond", "Triangle", "H3_Hexagon", "H3"), "Square")
    kind = "H3_Hexagon" if kind == "H3" else kind
    layer = call.optional_layer("extentLayer")
    area = shapely.box(*shapely.total_bounds(layer.shapes)) if layer is not None else context_box(call)
    if area is None:
        raise Refused("Give extentLayer, or an extent in context.")
    if kind == "H3_Hexagon":
        shapes, rows, plane = _h3(call, area)
    else:
        plane = Plane(Plane.zone(*area.bounds))
        x0, y0, x1, y1 = shapely.total_bounds(plane.project([shapely.segmentize(area, 0.05)]))
        shapes, rows = _bins(call, kind, x0, y0, x1, y1)
    if layer is not None and call.flag("intersectStudyArea"):
        study = layer.shapes if plane is None else plane.project(layer.shapes)
        hit = np.unique(shapely.STRtree(shapes).query(study, predicate="intersects")[1])
        shapes, rows = shapes[hit], [rows[i] for i in hit]
    if len(rows) > BINS:
        raise Refused(f"This makes {len(rows):,} bins, more than the {BINS:,} a result may have; give a larger size.")
    call.features("tessellationLayer", shapes, rows, plane)


def _bins(call, kind, x0, y0, x1, y1):
    """The bins over a box. A length is the distance between opposite sides (a triangle's or a diamond's side)."""
    import shapely
    size = call.number("binSize", least=0)
    if not size:
        raise Refused("binSize is required: the size of a bin.")
    unit = _unit(call.text("binSizeUnit", "SquareKilometers"))
    root = math.sqrt(3)
    if unit in SQUARE_METRES:
        area = size * SQUARE_METRES[unit]
        across = {"Square": math.sqrt(area), "Hexagon": math.sqrt(2 * area / root), "TransverseHexagon": math.sqrt(2 * area / root),
                  "Triangle": math.sqrt(4 * area / root), "Diamond": math.sqrt(area)}[kind]
    elif unit in METRES:
        across = size * METRES[unit]
    else:
        raise Refused(f"binSizeUnit '{call.text('binSizeUnit')}' is not a unit of length or area.")
    if (x1 - x0) / across * (y1 - y0) / across > BINS * 4:
        raise Refused("binSize makes too many bins for this extent; give a larger one.")
    if kind == "Square":
        columns, rows = int(math.ceil((x1 - x0) / across)) or 1, int(math.ceil((y1 - y0) / across)) or 1
        c, r = (v.ravel() for v in np.meshgrid(np.arange(columns), np.arange(rows)))
        shapes = shapely.box(x0 + c * across, y0 + r * across, x0 + (c + 1) * across, y0 + (r + 1) * across)
    elif kind in ("Hexagon", "TransverseHexagon"):
        side = across / root
        turned = kind == "TransverseHexagon"
        w, h = (y1 - y0, x1 - x0) if turned else (x1 - x0, y1 - y0)
        columns, rows = int(math.ceil(w / (1.5 * side))) + 1, int(math.ceil(h / across)) + 1
        c, r = (v.ravel() for v in np.meshgrid(np.arange(columns), np.arange(rows)))
        a, b = c * 1.5 * side, (r + 0.5 * (c % 2)) * across
        centres = np.column_stack([x0 + b, y0 + a] if turned else [x0 + a, y0 + b])
        shapes = _hexagons(centres, side, 30.0 if turned else 0.0)
        if turned:
            c, r = r, c
    elif kind == "Diamond":
        half = across / math.sqrt(2)
        columns, rows = int(math.ceil((x1 - x0) / (2 * half))) + 1, int(math.ceil((y1 - y0) / half)) + 1
        c, r = (v.ravel() for v in np.meshgrid(np.arange(columns), np.arange(rows)))
        cx, cy = x0 + (2 * c + (r % 2)) * half, y0 + r * half
        ring = np.array([(half, 0), (0, half), (-half, 0), (0, -half), (half, 0)])
        shapes = shapely.polygons(np.column_stack([cx, cy])[:, None] + ring[None])
    else:
        height = across * root / 2
        columns, rows = int(math.ceil((x1 - x0) / (across / 2))) + 1, int(math.ceil((y1 - y0) / height)) or 1
        c, r = (v.ravel() for v in np.meshgrid(np.arange(columns), np.arange(rows)))
        left, base = x0 + (c - 1) * across / 2, y0 + r * height
        up = (c + r) % 2 == 0
        a = np.column_stack([left, np.where(up, base, base + height)])
        b = np.column_stack([left + across, np.where(up, base, base + height)])
        d = np.column_stack([left + across / 2, np.where(up, base + height, base)])
        shapes = shapely.polygons(np.stack([a, b, d, a], axis=1))
    box = shapely.box(x0, y0, x1, y1)
    kept = np.array(shapely.intersects(shapes, box)) & (shapely.area(shapely.intersection(shapes, box)) > 0)
    return np.asarray(shapes)[kept], [{"GRID_ID": f"{_letters(int(a))}-{int(b) + 1}"} for a, b in zip(c[kept], r[kept])]


def _letters(k):
    word = ""
    k += 1
    while k:
        k, rest = divmod(k - 1, 26)
        word = chr(65 + rest) + word
    return word


def _h3(call, area):
    import shapely
    try:
        import h3
    except ImportError:
        raise Refused("This server's Python has no h3 library, which draws H3 hexagons.") from None
    level = call.whole("binResolution", call.whole("h3Resolution", 7, 0, 15), 0, 15)
    lon0, lat0, lon1, lat1 = area.bounds
    if shapely.area(area) * 111 ** 2 * math.cos(math.radians((lat0 + lat1) / 2)) / h3.average_hexagon_area(level) > BINS * 2:
        raise Refused(f"H3 resolution {level} makes too many hexagons for this extent; give a lower one.")
    ring = [(lat0, lon0), (lat0, lon1), (lat1, lon1), (lat1, lon0)]
    found = set(h3.polygon_to_cells(h3.LatLngPoly(ring), level))
    found |= {h3.latlng_to_cell(a, b, level) for a, b in ring}
    for cell in list(found):
        found.update(h3.grid_disk(cell, 1))
    cells = sorted(found)
    shapes = np.array([shapely.Polygon([(b, a) for a, b in h3.cell_to_boundary(c)]) for c in cells], dtype=object)
    kept = shapely.intersects(shapes, area) & (shapely.bounds(shapes)[:, 2] - shapely.bounds(shapes)[:, 0] < 180)
    return shapes[kept], [{"GRID_ID": c} for c, k in zip(cells, kept) if k], None


# ---- the 80-20 analysis

@task("EightyTwentyAnalysis", "feature")
def eighty_twenty_analysis(call):
    """Locations by how many of the incidents happen there, with the cumulative share of both."""
    import shapely
    layer = call.layer("inputLayer", (0,))
    method = call.choice("aggregationMethod", ("PointCluster", "ClosestFeature"), "PointCluster")
    others = call.optional_layer("inComparisonFeatures", (1, 2))
    plane = Plane.over(layer, others)
    points = plane.project(shapely.points(layer.points()))
    out_fields = [f.get("name") if isinstance(f, dict) else str(f) for f in call.list("outFields")]
    extra = {}
    if method == "PointCluster":
        from scipy.sparse.csgraph import connected_components
        xy = shapely.get_coordinates(points)
        distance = call.length("clusterTolerance") or 1e-3
        label = connected_components(_band(xy, distance), directed=False)[1]
        count = np.bincount(label)
        shapes = shapely.points(np.column_stack([np.bincount(label, xy[:, k]) / count for k in (0, 1)]))
        first = np.unique(label, return_index=True)[1]
        source = [layer.rows[i] for i in first]
        carried = [layer.field(f, "outFields") for f in out_fields]
        total = len(layer)
    else:
        if others is None:
            raise Refused("ClosestFeature needs inComparisonFeatures: the lines or areas the points are counted to.")
        shapes = plane.project(others.shapes)
        pairs = call.list("matchFields")
        count = np.zeros(len(others), int)
        if pairs:
            try:
                keys = [(layer.field(p["Point Fields"], "matchFields"), others.field(p["Comparison Fields"], "matchFields"))
                        for p in pairs]
            except (KeyError, TypeError):
                raise Refused('matchFields is a list of {"Point Fields": …, "Comparison Fields": …}.') from None
            here, there = {}, {}
            for i, row in enumerate(layer.rows):
                here.setdefault(tuple(str(row.get(a)) for a, _ in keys), []).append(i)
            for i, row in enumerate(others.rows):
                there.setdefault(tuple(str(row.get(b)) for _, b in keys), []).append(i)
            sets = [(np.array(here[k]), np.array(there[k])) for k in here if k in there]
        else:
            sets = [(np.arange(len(layer)), np.arange(len(others)))]
        total = 0
        for a, b in sets:
            tree = shapely.STRtree(shapes[b])
            which = tree.query_nearest(points[a], all_matches=False)
            count += np.bincount(b[which[1]], minlength=len(others))
            total += len(a)
        if not total:
            raise Refused("No point matches a comparison feature on matchFields.")
        source, carried = others.rows, [others.field(f, "outFields") for f in out_fields]
        if others.dimension == 1:
            measure = shapely.length(shapes)
            extra = {"INC_MI": METRES["mile"], "INC_KM": 1000.0}
        else:
            measure = shapely.area(shapes)
            extra = {"INC_SQMI": SQUARE_METRES["squaremile"], "INC_SQKM": 1e6}
        # A place where nothing happened is no part of the shares.
        some = count > 0
        shapes, source, measure, count = shapes[some], [r for r, k in zip(source, some) if k], measure[some], count[some]
    order = np.argsort(-count, kind="stable")
    share = np.cumsum(count[order]) / total * 100
    rows = []
    for r, i in enumerate(order):
        row = {f: source[i].get(f) for f in carried}
        row.update(ICOUNT=int(count[i]), PERC=float(count[i]) / total * 100, CUMU_PERC=float(share[r]),
                   CUMU_LPERC=(r + 1) / len(order) * 100)
        row.update({k: float(count[i] / (measure[i] / per)) if measure[i] > 0 else None for k, per in extra.items()})
        rows.append(row)
    at = int(np.searchsorted(share, 80 - 1e-9))
    call.say(f"{min(at + 1, len(order)):,} of {len(order):,} locations ({(at + 1) / len(order) * 100:.0f}%) hold 80% of the "
             f"{total:,} incidents.")
    call.features("outputLayer", np.asarray(shapes)[order], rows, plane)


# ---- nearness

def _travel(call, name):
    """The travel mode a measurement parameter names, or None for a straight line."""
    from ._hosted_travel import mode_of
    return mode_of(call, name)


def _lengths(lines):
    """Lines' lengths on the ellipsoid, in metres."""
    import pyproj
    globe = pyproj.Geod(ellps="WGS84")
    return np.array([abs(globe.geometry_length(s)) for s in lines])


def nearest_pairs(plane, first, second, most, cutoff):
    """For each of ``first``, its nearest ``most`` of ``second`` within ``cutoff`` metres: rows, columns and ranks."""
    import shapely
    a, b = plane.project(first.shapes), plane.project(second.shapes)
    if cutoff is not None:
        # The plane bends distances a little; what is just beyond it is measured on the ellipsoid afterwards.
        i, j = shapely.STRtree(b).query(a, predicate="dwithin", distance=cutoff * 1.02)
        if len(i) > PAIRS // 4:
            raise Refused("searchCutoff takes in too many pairs of features; give a shorter one.")
        d = shapely.distance(a[i], b[j])
    else:
        if len(a) * len(b) > PAIRS * 2:
            raise Refused(f"{len(a):,} by {len(b):,} features are too many to compare; give searchCutoff.")
        keep = min(most, len(b))
        i, j, d = [], [], []
        for start in range(0, len(a), max(1, 2_000_000 // len(b))):
            part = a[start:start + max(1, 2_000_000 // len(b))]
            table = shapely.distance(part[:, None], b[None])
            near = np.argsort(table, axis=1, kind="stable")[:, :keep]
            i.append(np.repeat(np.arange(start, start + len(part)), keep))
            j.append(near.ravel())
            d.append(np.take_along_axis(table, near, 1).ravel())
        i, j, d = np.concatenate(i), np.concatenate(j), np.concatenate(d)
    order = np.lexsort((j, d, i))
    i, j = i[order], j[order]
    starts = np.concatenate([[0], np.nonzero(np.diff(i))[0] + 1]) if len(i) else np.zeros(0, int)
    rank = np.arange(len(i)) - np.repeat(starts, np.diff(np.append(starts, len(i)))) if len(i) else np.zeros(0, int)
    kept = rank < most
    return i[kept], j[kept], rank[kept] + 1


@task("FindNearest", "feature")
def find_nearest(call):
    import shapely
    first, second = call.layer("analysisLayer"), call.layer("nearLayer")
    most = call.whole("maxCount", 100, 1)
    mode = _travel(call, "measurementType")
    unit = call.text("searchCutoffUnits")
    unit = "Kilometers" if unit in (None, "null") or (mode and unit and _unit(unit) in MINUTES) else unit
    per = metres(unit, "searchCutoffUnits")
    unit = {"mile": "Miles", "kilometer": "Kilometers", "meter": "Meters", "foot": "Feet", "feet": "Feet", "yard": "Yards",
            "nauticalmile": "NauticalMiles"}.get(_unit(unit), unit)
    given = call.number("searchCutoff", None, 0)
    if mode:
        from ._hosted_travel import nearest_by_travel
        i, j, rank, lines, minutes, far = nearest_by_travel(call, mode, first, second, most, given, per)
    else:
        plane = Plane.over(first, second)
        i, j, rank = nearest_pairs(plane, first, second, most, given * per if given is not None else None)
        a, b = plane.project(first.shapes), plane.project(second.shapes)
        lines = plane.back(shapely.shortest_line(a[i], b[j])) if len(i) else np.zeros(0, object)
        far, minutes = _lengths(lines), None
        if given is not None:
            near = far <= given * per * (1 + 1e-9)
            i, j, rank, lines, far = i[near], j[near], rank[near], lines[near], far[near]
    if not len(i):
        raise Refused("Nothing was found within searchCutoff.")
    if len(i) > BINS:
        raise Refused(f"This finds {len(i):,} pairs, more than the {BINS:,} a result may have; give a smaller maxCount or "
                      "searchCutoff.")
    rows = []
    for k in range(len(i)):
        row = {"From_ID": first.ids[i[k]], "To_ID": second.ids[j[k]], "NearRank": int(rank[k])}
        if minutes is not None:
            row["Total_Minutes"] = float(minutes[k])
        row[f"Total_{unit}"] = float(far[k]) / per
        row.update({f"From_{f}": v for f, v in first.rows[i[k]].items()})
        row.update({f"To_{f}": v for f, v in second.rows[j[k]].items()})
        rows.append(row)
    found = np.unique(j)
    call.features("nearestLayer", second.shapes[found], [dict(second.rows[k]) for k in found])
    call.features("connectingLinesLayer", lines, rows)
    missed = len(first) - len(np.unique(i))
    if missed:
        call.warn(f"{missed:,} features have nothing within searchCutoff.")


STATISTICS = {"sum": "sum", "mean": "mean", "min": "min", "max": "max", "stddev": "stddev"}


@task("SummarizeNearby", "feature")
def summarize_nearby(call):
    """What lies within a distance or a travel time of each feature, counted and summarised."""
    import shapely
    first, second = call.layer("sumNearbyLayer"), call.layer("summaryLayer")
    mode = _travel(call, "nearType")
    sent = call.json("distances")
    sent = str(sent).replace(",", " ").split() if isinstance(sent, (str, int, float)) else sent
    try:
        distances = sorted({float(d) for d in sent or []})
    except (TypeError, ValueError):
        raise Refused("distances is a number, or several.") from None
    if not distances or distances[0] <= 0:
        raise Refused("distances is required: one or more distances above zero.")
    unit = call.text("units", "Minutes" if mode and mode["minutes"] else "Meters")
    if mode and mode["minutes"]:
        if _unit(unit) not in MINUTES:
            raise Refused("With a travel mode of time, units is Seconds, Minutes or Hours.")
        reach = [d * MINUTES[_unit(unit)] for d in distances]
    else:
        reach = [d * metres(unit, "units") for d in distances]
    plane = Plane.over(first, second)
    own = plane.project(first.shapes)
    if mode:
        from ._hosted_travel import travel_areas
        areas = [plane.project(a) for a in travel_areas(call, mode, first, reach)]
    else:
        areas = [shapely.buffer(own, r, quad_segs=32) for r in reach]
    count = call.flag("sumShape", True)
    fields = []
    for entry in call.list("summaryFields"):
        words = str(entry).split()
        if len(words) < 2 or words[-1].lower() not in STATISTICS:
            raise Refused(f"summaryFields is \"field Sum|Mean|Min|Max|Stddev\"; '{entry}' was sent.")
        name = second.field(" ".join(words[:-1]), "summaryFields")
        fields.append((name, STATISTICS[words[-1].lower()], second.numbers(name, "summaryFields")))
    if not count and not fields:
        raise Refused("summaryFields is required when sumShape is false: there would be nothing to summarise.")
    group = second.field(call.text("groupByField"), "groupByField") if call.text("groupByField") else None
    dimension = second.dimension
    shape_unit = call.text("shapeUnits", {1: "Kilometers", 2: "SquareKilometers"}.get(dimension))
    table = METRES if dimension == 1 else SQUARE_METRES
    if dimension and _unit(shape_unit) not in table:
        raise Refused(f"shapeUnits '{shape_unit}' does not measure {'lines' if dimension == 1 else 'polygons'}.")
    other = plane.project(second.shapes)
    tree = shapely.STRtree(other)
    shapes, rows, groups = [], [], []
    for distance, area in zip(distances, areas):
        keep = [k for k, s in enumerate(area) if s is not None and not s.is_empty]
        hits = tree.query(np.asarray(area)[keep], predicate="intersects")
        by = {}
        for a, b in zip(*hits):
            by.setdefault(keep[a], []).append(b)
        for k in keep:
            inside = np.array(by.get(k, []), int)
            size = np.ones(len(inside))
            if dimension and len(inside):
                pieces = shapely.intersection(other[inside], area[k])
                size = (shapely.length(pieces) if dimension == 1 else shapely.area(pieces)) / table[_unit(shape_unit)]
                whole = (shapely.length(other[inside]) if dimension == 1 else shapely.area(other[inside])) / table[_unit(shape_unit)]
                part = np.divide(size, whole, out=np.zeros(len(size)), where=whole > 0)
            else:
                part = np.ones(len(inside))
            row = dict(first.rows[k], BUFF_DIST=distance, JOIN_ID=len(rows) + 1)
            row.update(_summary(second, inside, size, part, fields, count, dimension, shape_unit))
            if group:
                parted = {}
                for at, b in enumerate(inside):
                    parted.setdefault(second.rows[b].get(group), []).append(at)
                weights = {v: (float(size[m].sum()) if dimension else len(m)) for v, m in parted.items()}
                total = sum(weights.values())
                if call.flag("minorityMajority"):
                    ranked = sorted(weights, key=lambda v: (-weights[v], str(v)))
                    row[f"Majority_{group}"] = ranked[0] if ranked else None
                    row[f"Minority_{group}"] = ranked[-1] if ranked else None
                for v, m in sorted(parted.items(), key=lambda p: str(p[0])):
                    line = {"JOIN_ID": row["JOIN_ID"], group: v}
                    line.update(_summary(second, inside[m], size[m], part[m], fields, count, dimension, shape_unit))
                    if call.flag("percentShape"):
                        line["Percent_Shape"] = weights[v] / total * 100 if total else None
                    groups.append(line)
            shapes.append(area[k] if call.flag("returnBoundaries", True) else own[k])
            rows.append(row)
    call.features("resultLayer", shapes, rows, plane)
    if group:
        call.table("groupBySummary", groups)


def _summary(layer, inside, size, part, fields, count, dimension, unit):
    """The count, the total measure and the statistics of the features inside, a part of a line or an area counting in
    proportion to it."""
    out = {}
    if count:
        out["Point_Count" if dimension == 0 else "Polyline_Count" if dimension == 1 else "Polygon_Count"] = len(inside)
        if dimension:
            out[f"SUM_{'Length' if dimension == 1 else 'Area'}_{unit}"] = float(size.sum())
    for name, statistic, values in fields:
        v = values[inside]
        good = np.isfinite(v)
        v, w = v[good], part[good]
        answer = None
        if len(v):
            if statistic == "sum":
                answer = float((v * w).sum())
            elif statistic == "min":
                answer = float(v.min())
            elif statistic == "max":
                answer = float(v.max())
            elif w.sum() > 0:
                mean = float((v * w).sum() / w.sum())
                answer = mean if statistic == "mean" else math.sqrt(float((w * (v - mean) ** 2).sum() / w.sum()))
        out[f"{statistic.upper()}_{name}"] = answer
    del layer
    return out


# ---- locations that meet conditions

def _expressions(call, layers, plane, clipping):
    """Evaluates the documented expressions; answers what is left of each feature of the first layer."""
    import shapely
    flat = [plane.project(layer.shapes) for layer in layers]
    sent = call.json("expressions")
    sent = [sent] if isinstance(sent, dict) else sent
    if not isinstance(sent, list) or not sent:
        raise Refused('expressions is a list such as [{"operator": "and", "layer": 0, "where": "STATUS = \'VACANT\'"}].')

    def number(entry, key):
        value = entry.get(key, 0 if key == "layer" else None)
        if not isinstance(value, int) or not 0 <= value < len(layers):
            raise Refused(f"An expression's {key} is a layer's place in inputLayers, from 0 to {len(layers) - 1}.")
        return value

    def everything(k):
        return dict(enumerate(flat[k]))

    def one(entry, state):
        if not isinstance(entry, dict):
            raise Refused("An expression is an object, or a list of them for a group.")
        k = number(entry, "layer")
        if entry.get("where"):
            picked = _where(layers[k], entry["where"], "expressions")
            return k, {i: flat[k][i] for i in np.nonzero(picked)[0]}
        relation = str(entry.get("spatialRel") or "")
        s = number(entry, "selectingLayer")
        chosen = state.get(s, everything(s))
        others = np.array(list(chosen.values()), dtype=object)
        negated = relation.lower().startswith("not")
        plain = relation[3:].lower() if negated else relation.lower()
        if plain not in ("intersects", "withindistance", "contains", "within", "nearest") or (negated and plain == "nearest"):
            raise Refused(f"spatialRel '{relation}' is not one of intersects, withinDistance, contains, within, their "
                          "opposites, or nearest.")
        found, area = {}, None
        mine = flat[k]
        if len(others):
            tree = shapely.STRtree(others)
            if plain == "withindistance":
                try:
                    distance = float(entry["distance"]) * metres(entry.get("units", "Meters"), "units")
                except (KeyError, TypeError, ValueError):
                    raise Refused("withinDistance needs distance and units.") from None
                hits = np.unique(tree.query(mine, predicate="dwithin", distance=distance)[0])
                area = shapely.union_all(shapely.buffer(others, distance)) if clipping and not negated else None
            elif plain == "nearest":
                hits = np.unique(shapely.STRtree(mine).query_nearest(others)[1])
            else:
                hits = np.unique(tree.query(mine, predicate={"intersects": "intersects", "contains": "covers",
                                                             "within": "covered_by"}[plain])[0])
                area = shapely.union_all(others) if clipping and plain == "intersects" and not negated else None
            found = {int(i): mine[i] for i in hits}
        if negated:
            return k, {i: s for i, s in enumerate(mine) if i not in found}
        if area is not None:
            shapely.prepare(area)
            cut = {i: shapely.intersection(s, area) for i, s in found.items()}
            found = {i: s for i, s in cut.items() if not s.is_empty}
        return k, found

    def join(state, k, found, operator):
        if k not in state:
            state[k] = found
        elif operator == "or":
            both = dict(state[k])
            for i, s in found.items():
                both[i] = shapely.union(both[i], s) if i in both and clipping else s
            state[k] = both
        else:
            state[k] = {i: (shapely.intersection(s, found[i]) if clipping else s) for i, s in state[k].items() if i in found}
            state[k] = {i: s for i, s in state[k].items() if not s.is_empty}

    def operator(entry):
        word = str((entry[0] if isinstance(entry, list) and entry else entry).get("operator") or "and").lower()
        if word not in ("and", "or"):
            raise Refused(f"An expression's operator is and or or; '{word}' was sent.")
        return word

    def evaluate(entries, given):
        """A list of expressions: the layers that only select are narrowed first, by their own conditions."""
        state = {}
        first = [e for e in entries if isinstance(e, dict) and e.get("where") and number(e, "layer") != 0]
        rest = [e for e in entries if not any(e is f for f in first)]
        for entry in first + rest:
            seen = {**given, **{k: v for k, v in state.items() if k != 0}}
            if isinstance(entry, list):
                inner = evaluate(entry, seen)
                if 0 in inner:
                    join(state, 0, inner[0], operator(entry))
            else:
                k, found = one(entry, seen)
                join(state, k, found, operator(entry))
        return state
    return evaluate(sent, {}).get(0, everything(0))


def _locations(call, clipping):
    layers = [call.layer(name, empty_ok=True) for name in call.many("inputLayers")]
    if not layers or not len(layers[0]):
        raise Refused("inputLayers is a list of layers, the first of them with features.")
    plane = Plane.over(*layers)
    found = _expressions(call, layers, plane, clipping)
    dimension = layers[0].dimension
    kept = []
    for i in sorted(found):
        shape = _of_dimension(found[i], dimension) if clipping else found[i]
        if shape is not None:
            kept.append((shape, layers[0].rows[i]))
    if not kept:
        call.warn("No location meets the conditions.")
    call.say(f"{len(kept):,} of {len(layers[0]):,} features meet the conditions.")
    call.features("resultLayer", [s for s, _ in kept], [dict(r) for _, r in kept], plane)


@task("FindExistingLocations", "feature")
def find_existing_locations(call):
    _locations(call, call.flag("clipFeatures"))


@task("DeriveNewLocations", "feature")
def derive_new_locations(call):
    _locations(call, True)


# ---- data to take away

@task("ExtractData", "feature")
def extract_data(call):
    """The layers cut out and written into one zip file: CSV, shapefiles, KML or a file geodatabase."""
    import os
    import zipfile
    import shapely
    kind = call.choice("dataFormat", ("CSV", "SHAPEFILE", "KML", "FILEGEODATABASE"), "CSV")
    inputs = [call.layer(name, empty_ok=True) for name in call.many("inputLayers")]
    if not inputs:
        raise Refused("inputLayers is a list of the layers to extract.")
    area = None
    given = call.optional_layer("extent", (2,))
    if given is not None:
        area = shapely.union_all(given.shapes)
    box = context_box(call)
    if box is not None:
        area = box if area is None else shapely.intersection(area, box)
    clip = call.flag("clip")
    folder = os.path.join(call.directory, "extracted")
    os.makedirs(folder, exist_ok=True)
    used, total = set(), 0
    for layer in inputs:
        shapes, rows = layer.shapes, layer.rows
        if area is not None and len(layer):
            hit = np.nonzero(shapely.intersects(shapes, area))[0]
            shapes, rows = shapes[hit], [rows[i] for i in hit]
            if clip:
                dimension = layer.dimension
                cut = [_of_dimension(shapely.intersection(s, area), dimension) for s in shapes]
                rows = [r for r, s in zip(rows, cut) if s is not None]
                shapes = np.array([s for s in cut if s is not None], dtype=object)
        name = base = re.sub(r"\W+", "_", layer.name).strip("_")[:50] or "layer"
        k = 1
        while name.lower() in used:
            k += 1
            name = f"{base}_{k}"
        used.add(name.lower())
        total += len(rows)
        if kind == "CSV":
            _write_csv(os.path.join(folder, name + ".csv"), shapes, rows, layer)
        elif kind == "KML":
            _write_kml(os.path.join(folder, name + ".kml"), name, shapes, rows, layer)
        else:
            _write_ogr(folder, kind, name, shapes, rows, layer)
    call.say(f"{total:,} features of {len(inputs)} layers were extracted.")
    path = os.path.join(call.directory, "extracted.zip")
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as pack:
        for root, _, files in os.walk(folder):
            for file in files:
                whole = os.path.join(root, file)
                pack.write(whole, os.path.relpath(whole, folder))
    title = call.text("outputName") or "Extracted data"
    call.answer_file("contentID", path, {"CSV": "CSV Collection", "SHAPEFILE": "Shapefile", "KML": "KML Collection",
                                         "FILEGEODATABASE": "File Geodatabase"}[kind], title)


def _write_csv(path, shapes, rows, layer):
    import csv
    points = layer.dimension == 0
    with open(path, "w", encoding="utf-8-sig", newline="") as out:
        write = csv.writer(out)
        write.writerow([*layer.fields, *(["x", "y"] if points else [])])
        for shape, row in zip(shapes, rows):
            at = []
            if points:
                at = [shape.centroid.x, shape.centroid.y]
            write.writerow([*(_unformula(row.get(f)) for f in layer.fields), *at])


def _unformula(value):
    """Text a spreadsheet would run as a formula is written as text."""
    return "'" + value if isinstance(value, str) and value[:1] in ("=", "+", "-", "@", "\t", "\r") and \
        not re.fullmatch(r"[+-]?[\d.,]+", value) else value


def _write_kml(path, name, shapes, rows, layer):
    from xml.sax.saxutils import escape, quoteattr

    def ring(points):
        return "<LinearRing><coordinates>" + " ".join(f"{x:.8f},{y:.8f}" for x, y, *_ in points) + "</coordinates></LinearRing>"

    def draw(s):
        if s.geom_type == "Point":
            return f"<Point><coordinates>{s.x:.8f},{s.y:.8f}</coordinates></Point>"
        if s.geom_type == "LineString":
            return "<LineString><coordinates>" + " ".join(f"{x:.8f},{y:.8f}" for x, y, *_ in s.coords) + "</coordinates></LineString>"
        if s.geom_type == "Polygon":
            return "<Polygon><outerBoundaryIs>" + ring(s.exterior.coords) + "</outerBoundaryIs>" + "".join(
                "<innerBoundaryIs>" + ring(r.coords) + "</innerBoundaryIs>" for r in s.interiors) + "</Polygon>"
        return "<MultiGeometry>" + "".join(draw(p) for p in s.geoms) + "</MultiGeometry>"
    label = next((f for f in layer.fields if f.lower() == "name"), layer.fields[0] if layer.fields else None)
    with open(path, "w", encoding="utf-8") as out:
        out.write('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2"><Document>'
                  f"<name>{escape(name)}</name>")
        for shape, row in zip(shapes, rows):
            data = "".join(f"<Data name={quoteattr(str(f))}><value>{escape(_legal(row.get(f)))}</value></Data>"
                           for f in layer.fields if row.get(f) is not None)
            title = escape(_legal(row.get(label))) if label and row.get(label) is not None else ""
            out.write(f"<Placemark><name>{title}</name><ExtendedData>{data}</ExtendedData>{draw(shape)}</Placemark>")
        out.write("</Document></kml>")


def _legal(value):
    """Text with the characters XML has no place for taken out."""
    return re.sub(r"[\x00-\x08\x0b\x0c\x0e-\x1f]", "", str(value))


def _write_ogr(folder, kind, name, shapes, rows, layer):
    import os
    import pyogrio.raw
    import shapely
    if not len(rows):
        return
    columns, names = [], []
    for field in layer.fields:
        values = [r.get(field) for r in rows]
        some = [v for v in values if v is not None]
        if some and all(isinstance(v, int) and not isinstance(v, bool) for v in some) and len(some) == len(values):
            columns.append(np.array(values, dtype=np.int32 if max(map(abs, some)) < 2 ** 31 else np.int64))
        elif some and all(isinstance(v, (int, float)) and not isinstance(v, bool) for v in some):
            columns.append(np.array([np.nan if v is None else v for v in values], dtype=float))
        else:
            columns.append(np.array([None if v is None else str(v) for v in values], dtype=object))
        names.append(field)
    kinds = {0: "MultiPoint", 1: "MultiLineString", 2: "MultiPolygon"}
    build = {0: shapely.multipoints, 1: shapely.multilinestrings, 2: shapely.multipolygons}[layer.dimension]
    multi = np.array([build(shapely.get_parts(s)) if not s.geom_type.startswith("Multi") else s for s in shapes], dtype=object)
    path = os.path.join(folder, "data.gdb" if kind == "FILEGEODATABASE" else name + ".shp")
    pyogrio.raw.write(path, shapely.to_wkb(multi), columns, names, layer=name if kind == "FILEGEODATABASE" else None,
                      driver="OpenFileGDB" if kind == "FILEGEODATABASE" else "ESRI Shapefile",
                      geometry_type=kinds[layer.dimension], crs="EPSG:4326", append=os.path.exists(path), encoding="UTF-8")


__all__ = ["Layer", "Kriging", "nearest_pairs", "context_box"]
