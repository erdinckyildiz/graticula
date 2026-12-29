"""Surfaces, water, sight, sun and distance (ADR-376 §5.5).

Water is routed by a computation of its own rather than by grapy's Fill and Flow Direction. Those answer ArcGIS Pro's
cells exactly or refuse, and refuse what every real elevation model has: cells with no value, and two neighbours equally
low. Here a surface is filled to the lowest level water could leave at — the least-spanning-tree reading of *Priority-Flood*
(Barnes, Lehman and Mulla, 2014) — and every cell drains: to its steepest lower neighbour, or in a flat along the way it was
filled from. The result is hydrologically the same and not cell for cell ArcGIS's.
"""
from __future__ import annotations

import datetime
import math

import numpy as np

from ._hosted import NeedsTravel, Refused, _unit, metres, task
from ._hosted_grid import Grids, area_unit, codes, field_name

# East, south-east, south … as Flow Direction codes them: 1, 2, 4, 8, 16, 32, 64, 128.
STEPS = ((0, 1), (1, 1), (1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1))
WATER = 12_000_000
RASTER = "RasterAnalysis"


def _method(call, name, words, default):
    return call.choice(name, words, default)


# ---- water

class Water:
    """How water runs over a grid: where each cell drains to, and in which order."""

    def __init__(self, grids, z, empty, sinks=None, force=False, kind="D8"):
        self.grids, self.kind = grids, kind
        self.rows, self.columns = z.shape
        self.empty = empty
        if z.size > WATER:
            raise Refused(f"Water is routed over at most {WATER:,} cells; ask for a larger cell size in context.")
        z = np.where(empty, 0.0, z.astype(np.float64))
        parent, self.filled = _flood(z, empty, sinks)
        self.steep(parent, force, sinks)

    def steep(self, parent, force, sinks):
        g, z = self.grids.grid, self.filled
        best, to = np.zeros(z.shape), np.full(z.shape, -1, np.int8)
        slopes = []
        for k, (dr, dk) in enumerate(STEPS):
            there = _shift(np.where(self.empty, np.inf, z), dr, dk, np.inf)
            fall = (z - there) / math.hypot(dr * g.height, dk * g.width)
            slopes.append(np.where(np.isfinite(fall), fall, -np.inf))
            better = slopes[-1] > best
            best, to = np.where(better, slopes[-1], best), np.where(better, k, to)
        here = np.arange(z.size)
        cells = here.reshape(z.shape)
        down = np.full(z.size, -1)
        for k, (dr, dk) in enumerate(STEPS):
            pick = to == k
            down[cells[pick]] = cells[pick] + dr * self.columns + dk
        flat = (to < 0).ravel() & ~self.empty.ravel()
        down[flat] = parent[flat]
        code = np.where(to >= 0, 1 << np.maximum(to, 0).astype(np.int32), 0).ravel()
        way = down[flat] - here[flat]
        known = {dr * self.columns + dk: 1 << k for k, (dr, dk) in enumerate(STEPS)}
        code[flat] = [known.get(int(w), 0) if d >= 0 else 0 for w, d in zip(way, down[flat])]
        if force:
            edge = np.zeros(z.shape, bool)
            edge[[0, -1]] = edge[:, [0, -1]] = True
            down[(edge & ~self.empty).ravel()] = -1
        # What leaves the grid leaves straight across its edge, or its gap.
        out = np.nonzero((down < 0) & ~self.empty.ravel())[0]
        gone = np.where(self.empty, True, False)
        for i in out:
            r, k = divmod(int(i), self.columns)
            for q in (6, 2, 4, 0, 5, 7, 3, 1):
                a, b = r + STEPS[q][0], k + STEPS[q][1]
                if not (0 <= a < self.rows and 0 <= b < self.columns) or gone[a, b]:
                    code[i] = 1 << q
                    break
        if sinks is not None:
            code[(sinks & ~self.empty).ravel() & (down < 0)] = 0
        self.down, self.code, self.slopes = down, code.reshape(z.shape), slopes
        self.order()

    @classmethod
    def coded(cls, grids, code, empty):
        """From a D8 flow direction image."""
        self = cls.__new__(cls)
        self.grids, self.kind, self.empty = grids, "D8", empty
        self.rows, self.columns = code.shape
        cells = np.arange(code.size).reshape(code.shape)
        down = np.full(code.size, -1)
        code = np.where(empty, 0, code).astype(np.int64)
        if not np.isin(code, [0, *(1 << k for k in range(8))]).all():
            bad = code[~np.isin(code, [0, *(1 << k for k in range(8))])][0]
            raise Refused(f"The flow direction raster holds {bad}; a D8 direction is 1, 2, 4, 8, 16, 32, 64 or 128.")
        for k, (dr, dk) in enumerate(STEPS):
            r, c = np.nonzero(code == 1 << k)
            inside = (r + dr >= 0) & (r + dr < self.rows) & (c + dk >= 0) & (c + dk < self.columns)
            r, c = r[inside], c[inside]
            alive = ~empty[r + dr, c + dk]
            down[cells[r[alive], c[alive]]] = cells[r[alive] + dr, c[alive] + dk]
        self.down, self.code = down, code
        self.order()
        return self

    def order(self):
        """How many steps each cell is from where its water leaves."""
        depth, jump = np.where(self.down >= 0, 1, 0), self.down.copy()
        for _ in range(64):
            more = jump >= 0
            if not more.any():
                break
            depth[more] += depth[jump[more]]
            jump[more] = jump[jump[more]]
        else:
            raise Refused("The flow direction raster runs in a circle.")
        self.depth = depth
        self.sorted = np.argsort(-depth, kind="stable")
        steps = depth[self.sorted]
        self.cuts = np.concatenate([[0], np.nonzero(np.diff(steps))[0] + 1, [len(steps)]])

    def accumulate(self, weight=None):
        """What flows into each cell: the number of cells, or the sum of their weights, itself not counted."""
        own = np.where(self.empty.ravel(), 0.0, 1.0 if weight is None else np.nan_to_num(np.asarray(weight, float).ravel()))
        total = np.zeros(own.size)
        for a, b in zip(self.cuts, self.cuts[1:]):
            cells = self.sorted[a:b]
            cells = cells[self.down[cells] >= 0]
            if len(cells):
                np.add.at(total, self.down[cells], total[cells] + own[cells])
        return total.reshape(self.rows, self.columns)

    def shares(self):
        """Each cell's flow parted between neighbours: the receiving cells and their shares, both ``(cells, 8)``."""
        n = self.down.size
        to = np.full((n, 8), -1)
        part = np.zeros((n, 8))
        cells = np.arange(n).reshape(self.rows, self.columns)
        for k, (dr, dk) in enumerate(STEPS):
            to[:, k] = _shift(cells, dr, dk, -1).ravel()
        if self.kind == "MFD":
            # Qin et al. (2007): the exponent rises with the steepest fall, so steep ground converges.
            falls = np.stack([np.maximum(s, 0).ravel() for s in self.slopes], 1)
            power = 8.9 * np.minimum(falls.max(1), 1.0) + 1.1
            width = np.array([0.5, 0.354] * 4)
            with np.errstate(invalid="ignore", divide="ignore"):
                part = falls ** power[:, None] * width * (falls > 0)
                part = np.nan_to_num(part / part.sum(1, keepdims=True))
        else:
            angle, one, two, share = self.facets()
            rows = np.nonzero(one >= 0)[0]
            part[rows, one[rows]] = share[rows]
            part[rows, two[rows]] += 1 - share[rows]
        part[to < 0] = 0
        flat = part.sum(1) <= 0
        for k in range(8):
            hit = flat & (to[:, k] == self.down) & (self.down >= 0)
            part[hit, k] = 1.0
        total = part.sum(1, keepdims=True)
        return to, np.divide(part, total, out=np.zeros_like(part), where=total > 0)

    def facets(self):
        """Tarboton's (1997) D-infinity: the steepest fall over eight triangular facets — its angle counter-clockwise from
        east, the two neighbours it lies between, and the first one's share."""
        g, z = self.grids.grid, np.where(self.empty, np.nan, self.filled)
        best = np.zeros(z.size)
        angle, one, two, share = np.full(z.size, -1.0), np.full(z.size, -1), np.full(z.size, -1), np.zeros(z.size)
        for straight in (0, 2, 4, 6):
            for corner in ((straight + 1) % 8, (straight - 1) % 8):
                dr, dk = STEPS[straight]
                e1 = _shift(z, dr, dk, np.nan)
                e2 = _shift(z, *STEPS[corner], np.nan)
                along, across = (g.width, g.height) if dr == 0 else (g.height, g.width)
                s1, s2 = (z - e1) / along, (e1 - e2) / across
                r, s = np.arctan2(s2, s1), np.hypot(s1, s2)
                limit = math.atan2(across, along)
                low, high = r < 0, r > limit
                s = np.where(low, s1, np.where(high, (z - e2) / math.hypot(along, across), s))
                r = np.where(low, 0.0, np.where(high, limit, r)).ravel()
                s = np.nan_to_num(s, nan=-1.0).ravel()
                better = s > best
                best = np.where(better, s, best)
                base = math.radians((-45 * straight) % 360)
                turn = -1 if corner == (straight + 1) % 8 else 1
                angle = np.where(better, np.degrees((base + turn * r) % (2 * math.pi)), angle)
                one, two = np.where(better, straight, one), np.where(better, corner, two)
                share = np.where(better, 1 - r / limit, share)
        return angle, one, two, share

    def layers(self, to, part):
        """The cells in rounds, each after every cell that gives to it."""
        n = len(to)
        waits = np.bincount(to[(part > 0)], minlength=n)
        ready = np.nonzero((waits == 0) & ~self.empty.ravel())[0]
        while len(ready):
            yield ready
            targets = to[ready][part[ready] > 0]
            np.subtract.at(waits, targets, 1)
            targets = np.unique(targets)
            ready = targets[waits[targets] == 0]

    def accumulate_shared(self, weight=None):
        own = np.where(self.empty.ravel(), 0.0, 1.0 if weight is None else np.nan_to_num(np.asarray(weight, float).ravel()))
        to, part = self.shares()
        total = np.zeros(own.size)
        for cells in self.layers(to, part):
            given = (total[cells] + own[cells])[:, None] * part[cells]
            some = part[cells] > 0
            np.add.at(total, to[cells][some], given[some])
        return total.reshape(self.rows, self.columns)

    def owners(self, marks):
        """For each cell the first marked cell its water meets, itself included; -1 where it meets none."""
        n = self.down.size
        end = np.where(marks.ravel(), np.arange(n), self.down)
        for _ in range(64):
            more = end >= 0
            new = end.copy()
            new[more] = end[end[more]]
            new[more & marks.ravel()] = np.nonzero(more & marks.ravel())[0]
            if (new == end).all():
                break
            end = new
        return np.where((end >= 0) & marks.ravel()[np.maximum(end, 0)], end, -1)


def _shift(array, dr, dk, fill):
    out = np.full(array.shape, fill, dtype=np.result_type(array, type(fill)))
    rows, columns = array.shape
    r0, r1, k0, k1 = max(0, -dr), min(rows, rows - dr), max(0, -dk), min(columns, columns - dk)
    out[r0:r1, k0:k1] = array[r0 + dr:r1 + dr, k0 + dk:k1 + dk]
    return out


def _flood(z, empty, sinks=None):
    """The filled surface, and for each cell the neighbour the flood reached it from (-1 where water leaves).

    The level a cell fills to is the least, over every way out, of the highest cell on the way; the ways of a least spanning
    tree are such ways, so one tree over the cells and the outside gives them all."""
    from scipy.sparse import coo_matrix
    from scipy.sparse.csgraph import breadth_first_order, minimum_spanning_tree
    rows, columns = z.shape
    n, cells = z.size, np.arange(z.size).reshape(z.shape)
    alive = ~empty
    low = z[alive].min() if alive.any() else 0.0
    level = z - low + 1.0
    a, b, w = [], [], []
    for dr, dk in STEPS[:4]:
        r0, r1, k0, k1 = max(0, -dr), min(rows, rows - dr), max(0, -dk), min(columns, columns - dk)
        one, two = (slice(r0, r1), slice(k0, k1)), (slice(r0 + dr, r1 + dr), slice(k0 + dk, k1 + dk))
        both = alive[one] & alive[two]
        a.append(cells[one][both])
        b.append(cells[two][both])
        w.append(np.maximum(level[one], level[two])[both])
    out = np.zeros(z.shape, bool)
    out[[0, -1]] = out[:, [0, -1]] = True
    for dr, dk in STEPS:
        out |= _shift(empty, dr, dk, True)
    if sinks is not None:
        out |= sinks
    out &= alive
    a.append(cells[out])
    b.append(np.full(int(out.sum()), n))
    w.append(level[out])
    tree = minimum_spanning_tree(coo_matrix((np.concatenate(w), (np.concatenate(a), np.concatenate(b))), shape=(n + 1, n + 1)).tocsr())
    _, before = breadth_first_order(tree, n, directed=False)
    parent = np.where((before[:n] < 0) | (before[:n] == n), -1, before[:n]).astype(np.int64)
    high, jump = level.ravel().copy(), parent.copy()
    for _ in range(64):
        more = jump >= 0
        if not more.any():
            break
        high[more] = np.maximum(high[more], high[jump[more]])
        jump[more] = jump[jump[more]]
    # The number a cell keeps is its own, untouched by the shift there and back.
    raised = high.reshape(z.shape) > level
    return parent, np.where(raised, high.reshape(z.shape) - 1.0 + low, z)


def _surface(call, name, metric=False):
    grids = Grids(call, name, metric)
    z, empty = grids.band(name)
    if empty.all():
        raise Refused(f"{name} has no cells with a value in the extent.")
    return grids, z, empty


def _depressions(call, grids):
    if not call.given("inputDepressionsData"):
        return None
    return ~grids.either("inputDepressionsData")[1]


KINDS = ("D8", "MFD", "DINF")


@task("Fill", "raster")
def fill(call):
    grids, z, empty = _surface(call, "inputSurfaceRaster")
    _, filled = _flood(np.where(empty, 0.0, z.astype(float)), empty)
    limit = call.number("zLimit", None, 0)
    if limit is not None:
        # A sink deeper than the limit is left as it is, whole.
        from scipy import ndimage
        deep = filled - z
        sinks, count = ndimage.label((deep > 0) & ~empty, structure=np.ones((3, 3)))
        if count:
            depth = ndimage.maximum(deep, sinks, np.arange(count + 1))
            filled = np.where(depth[sinks] > limit, z, filled)
    grids.write("outputRaster", filled.astype(z.dtype), empty)


@task("FlowDirection", "raster")
def flow_direction(call):
    grids, z, empty = _surface(call, "inputSurfaceRaster")
    kind = call.choice("flowDirectionType", KINDS, "D8")
    water = Water(grids, z, empty, force=call.flag("forceFlow"), kind=kind)
    _directions(grids, water, "outputFlowDirectionRaster")
    if call.out("outputDropName"):
        g = grids.grid
        fall = np.maximum(np.stack(water.slopes).max(0), 0)
        call.say("The drop is the steepest fall on the filled surface, as a percentage.")
        del g
        grids.write("outputDropRaster", np.where(empty, 0, fall * 100).astype(np.float32), empty)


def _directions(grids, water, result):
    if water.kind == "D8":
        return grids.write(result, water.code.astype(np.int32 if water.code.max() > 255 else np.uint8), water.empty)
    if water.kind == "DINF":
        angle, one, _, _ = water.facets()
        flat = (one < 0) & (water.down >= 0)
        turn = {1 << k: (-45.0 * k) % 360 for k in range(8)}
        code = water.code.ravel()
        angle[flat] = [turn.get(int(c), -1.0) for c in code[flat]]
        return grids.write(result, angle.reshape(water.empty.shape).astype(np.float32), water.empty)
    _, part = water.shares()
    bands = np.stack([part[:, k].reshape(water.empty.shape) for k in range(8)]).astype(np.float32)
    grids.write(result, bands, water.empty, ["E", "SE", "S", "SW", "W", "NW", "N", "NE"])


def _given_directions(call, grids, name, kind):
    """Directions from an image: D8 codes, D-infinity angles, or eight bands of shares. Answers what accumulates over them."""
    if kind == "D8":
        code, empty = grids.band(name, nearest=True)
        return Water.coded(grids, code, empty), None
    if kind == "MFD":
        bands, empty = grids.bands(name, nearest=True)
        if len(bands) != 8:
            raise Refused(f"{name} has {len(bands)} bands; an MFD flow direction raster of this server has eight, each a neighbour's share.")
        part = np.stack([np.where(e, 0, b).ravel() for b, e in zip(bands, empty)], 1).astype(float)
        void = empty.all(0)
    else:
        angle, void = grids.band(name, nearest=True)
        turn = np.where(void | (angle < 0), 0, (360.0 - angle) % 360.0) / 45.0
        first = np.floor(turn).astype(int) % 8
        rest = turn - np.floor(turn)
        part = np.zeros((angle.size, 8))
        at = np.arange(angle.size)
        part[at, first.ravel()] = (1 - rest).ravel()
        part[at, (first.ravel() + 1) % 8] += rest.ravel()
        part[(void | (angle < 0)).ravel()] = 0
    cells = np.arange(void.size).reshape(void.shape)
    to = np.stack([_shift(np.where(void, -1, cells), dr, dk, -1).ravel() for dr, dk in STEPS], 1)
    part = np.where(to < 0, 0, part)
    water = Water.__new__(Water)
    water.grids, water.kind, water.empty, (water.rows, water.columns) = grids, kind, void, void.shape
    return water, (to, part)


@task("FlowAccumulation", "raster")
def flow_accumulation(call):
    grids = Grids(call, "inputFlowDirectionRaster")
    kind = call.choice("flowDirectionType", KINDS, "D8")
    water, shared = _given_directions(call, grids, "inputFlowDirectionRaster", kind)
    weight = _weight(call, grids)
    if shared:
        water.shares = lambda: shared
        total = water.accumulate_shared(weight)
    else:
        total = water.accumulate(weight)
    whole = call.choice("dataType", ("FLOAT", "INTEGER", "DOUBLE"), "FLOAT") == "INTEGER"
    grids.write("outputRaster", np.rint(total).astype(np.int32) if whole else total.astype(np.float32), water.empty)


def _weight(call, grids):
    if not call.given("inputWeightRaster"):
        return None
    values, none = grids.band("inputWeightRaster")
    return np.where(none, 0.0, values)


@task("DeriveContinuousFlow", "raster")
def continuous_flow(call):
    grids, z, empty = _surface(call, "inputSurfaceRaster")
    kind = call.choice("flowDirectionType", KINDS, "D8")
    water = Water(grids, z, empty, _depressions(call, grids), call.flag("forceFlow"), kind)
    weight = _weight(call, grids)
    total = water.accumulate(weight) if kind == "D8" else water.accumulate_shared(weight)
    grids.write("outputFlowAccumulationRaster", total.astype(np.float32), empty)
    if call.out("outputFlowDirectionRasterName"):
        _directions(grids, water, "outputFlowDirectionRaster")


class Streams:
    """A stream network over a D8 surface: its cells, and the links between springs, junctions and mouths."""

    def __init__(self, water, on, size):
        self.water = water
        flat, down, size = on.ravel(), water.down, size.ravel()
        self.on, self.size = flat, size
        cells = np.nonzero(flat)[0]
        next_ = np.where(flat & (down >= 0) & flat[np.maximum(down, 0)], down, -1)
        inflow = np.bincount(next_[cells][next_[cells] >= 0], minlength=flat.size)
        up = np.full(flat.size, -1)
        single = cells[(next_[cells] >= 0)]
        single = single[inflow[next_[single]] == 1]
        up[next_[single]] = single
        head = np.where(flat, np.arange(flat.size), -1)
        for _ in range(64):
            more = head >= 0
            step = np.where(more, up[np.maximum(head, 0)], -1)
            if (step < 0).all():
                break
            head = np.where(step >= 0, step, head)
            up = np.where(up >= 0, np.where(up[np.maximum(up, 0)] >= 0, up[np.maximum(up, 0)], up), up)
        heads = np.unique(head[cells])
        self.link = np.zeros(flat.size, np.int32)
        self.link[cells] = np.searchsorted(heads, head[cells]) + 1
        self.next, self.count = next_, len(heads)
        # A link's last cell is the one whose next is another link's, or none.
        last = cells[(next_[cells] < 0) | (self.link[np.maximum(next_[cells], 0)] != self.link[cells])]
        self.into = np.zeros(self.count + 1, np.int32)
        self.into[self.link[last]] = np.where(next_[last] >= 0, self.link[np.maximum(next_[last], 0)], 0)
        self.mouth = np.zeros(self.count + 1, np.int64)
        self.mouth[self.link[last]] = last
        self.sequence = np.argsort(size[self.mouth[1:]], kind="stable") + 1

    def ordered(self, method):
        """A number for each link: 1, its own, or its order."""
        rank = np.ones(self.count + 1, np.int32)
        if method == "CONSTANT":
            return rank
        if method == "UNIQUE":
            return np.arange(self.count + 1, dtype=np.int32)
        above = [[] for _ in range(self.count + 1)]
        for link in range(1, self.count + 1):
            if self.into[link]:
                above[self.into[link]].append(link)
        if method == "HACK":
            for link in self.sequence[::-1]:
                if not self.into[link]:
                    rank[link] = 1
                    continue
                main = max(above[self.into[link]], key=lambda q: self.size[self.mouth[q]])
                rank[link] = rank[self.into[link]] + (main != link)
            return rank
        for link in self.sequence:
            ranks = [int(rank[q]) for q in above[link]]
            if ranks:
                rank[link] = sum(ranks) if method == "SHREVE" else max(ranks) + (ranks.count(max(ranks)) > 1)
        return rank

    def lines(self, simplify):
        """Each link as a line down the stream, into the next link's first cell."""
        import shapely
        g = self.water.grids.grid
        xs, ys = g.centres()
        cells = np.nonzero(self.on)[0]
        order = cells[np.lexsort((-self.water.depth[cells], self.link[cells]))]
        cuts = np.concatenate([[0], np.nonzero(np.diff(self.link[order]))[0] + 1, [len(order)]])
        out = {}
        for a, b in zip(cuts, cuts[1:]):
            run = list(order[a:b])
            after = self.next[run[-1]]
            if after >= 0:
                run.append(after)
            if len(run) < 2:
                continue
            r, k = np.divmod(np.array(run), g.columns)
            line = shapely.LineString(np.column_stack([xs[k], ys[r]]))
            out[int(self.link[run[0]])] = shapely.simplify(line, g.width) if simplify else line
        return out


def _streams(call):
    grids, z, empty = _surface(call, "inputSurfaceRaster")
    water = Water(grids, z, empty, _depressions(call, grids), call.flag("forceFlow"))
    total = water.accumulate(_weight(call, grids))
    cell = grids.grid.width * grids.grid.height
    sent = call.json("accumulationThreshold")
    if sent is None:
        least = total.max() * 0.01
        call.say(f"accumulationThreshold was not sent; a stream starts where 1% of the largest inflow, {least:,.0f} cells, arrives (INFERRED).")
    elif isinstance(sent, dict):
        value = float(sent.get("area", sent.get("value", sent.get("distance", 0))))
        least = value * area_unit(str(sent.get("units") or sent.get("unit") or "SquareMeters").replace("_", "")) / grids.unit ** 2 / cell
    else:
        least = call.number("accumulationThreshold", None, 0) / cell
    on = (total >= max(least, 1e-9)) & ~empty
    if not on.any():
        raise Refused("No cell has as much flowing into it as accumulationThreshold asks for.")
    method = call.choice("streamDesignationMethod", ("CONSTANT", "UNIQUE", "STRAHLER", "SHREVE", "HACK"), "CONSTANT")
    streams = Streams(water, on, total)
    return grids, water, streams, streams.ordered(method), method


@task("DeriveStreamAsRaster", "raster")
def stream_raster(call):
    grids, water, streams, rank, _ = _streams(call)
    grids.write("outputStreamRaster", rank[streams.link].reshape(water.empty.shape), ~streams.on.reshape(water.empty.shape))


@task("DeriveStreamAsLine", "raster")
def stream_lines(call):
    grids, water, streams, rank, method = _streams(call)
    lines = streams.lines(call.flag("simplify", yes=("SIMPLIFY",)))
    rows = [{"grid_code": int(rank[k]), "from_node": k, "to_node": int(streams.into[k]) or None} for k in lines]
    del water, method
    grids.lines("outputStreamFeatures", list(lines.values()), rows)


@task("StreamLink", "raster")
def stream_link(call):
    grids = Grids(call, "inputFlowDirectionRaster")
    water, _ = _given_directions(call, grids, "inputFlowDirectionRaster", "D8")
    streams, none = grids.band("inputStreamRaster", nearest=True)
    on = ~none & (streams != 0) & ~water.empty if (streams[~none] == 0).any() and (streams[~none] != 0).any() else ~none & ~water.empty
    if not on.any():
        raise Refused("inputStreamRaster has no stream cells.")
    found = Streams(water, on, water.accumulate())
    grids.write("outputRaster", found.link.reshape(on.shape), ~on)


@task("Watershed", "raster")
def watershed(call):
    grids = Grids(call, "inputFlowDirectionRaster")
    water, _ = _given_directions(call, grids, "inputFlowDirectionRaster", "D8")
    values, none = grids.either("inPourPointData", field_name(call, "pourPointField"))
    marks = ~none & ~water.empty
    if not marks.any():
        raise Refused("No pour point lies on the flow direction raster.")
    owner = water.owners(marks)
    grids.write("outputRaster", np.where(owner >= 0, np.asarray(values).ravel()[np.maximum(owner, 0)], 0).reshape(none.shape).astype(np.int32),
                (owner < 0).reshape(none.shape))


@task("FlowDistance", "raster")
def flow_distance(call):
    grids, z, empty = _surface(call, "inputSurfaceRaster", metric=True)
    kind = call.choice("flowDirectionType", KINDS, "D8")
    upright = call.choice("distanceType", ("VERTICAL", "HORIZONTAL"), "VERTICAL") == "VERTICAL"
    statistic = call.choice("statisticsType", ("MINIMUM", "WEIGHTED_MEAN", "MAXIMUM"), "MINIMUM")
    streams, none = grids.band("inputStreamRaster", nearest=True)
    on = (~none & (streams != 0) & ~empty).ravel()
    if call.given("inputFlowDirectionRaster"):
        water, shared = _given_directions(call, grids, "inputFlowDirectionRaster", kind)
    else:
        water, shared = Water(grids, z, empty, sinks=on.reshape(empty.shape), kind=kind), None
        shared = water.shares() if kind != "D8" else None
    if shared is None:
        cells = np.arange(empty.size).reshape(empty.shape)
        to = np.stack([_shift(cells, dr, dk, -1).ravel() for dr, dk in STEPS], 1)
        part = ((to == water.down[:, None]) & (to >= 0)).astype(float)
    else:
        to, part = shared
    g = grids.grid
    run = np.array([math.hypot(dr * g.height, dk * g.width) for dr, dk in STEPS])
    height = (z if call.given("inputFlowDirectionRaster") else water.filled).astype(float).ravel()
    far = np.where(on, 0.0, np.nan)
    part = np.where(on[:, None], 0.0, part)
    # Upstream from the streams: a cell is answered once every neighbour it gives to has been.
    for cells in list(water.layers(to, part))[::-1]:
        cells = cells[~on[cells]]
        if not len(cells):
            continue
        some = part[cells] > 0
        there = np.where(some, far[np.maximum(to[cells], 0)], np.nan)
        step = (height[cells][:, None] - height[np.maximum(to[cells], 0)]) if upright else run[None]
        total = there + step
        good = np.isfinite(total)
        if statistic == "WEIGHTED_MEAN":
            share = np.where(good, part[cells], 0)
            value = np.divide(np.where(good, total, 0) * share, 1).sum(1) / np.where(share.sum(1) > 0, share.sum(1), np.nan)
        else:
            value = np.where(good, total, np.inf if statistic == "MINIMUM" else -np.inf)
            value = value.min(1) if statistic == "MINIMUM" else value.max(1)
            value = np.where(np.isfinite(value), value, np.nan)
        far[cells] = value
    far = far.reshape(empty.shape)
    grids.write("outputRaster", np.nan_to_num(far).astype(np.float32), empty | ~np.isfinite(far))


# ---- the shape of the ground

@task("SurfaceParameters", "raster")
def surface_parameters(call):
    from . import sa
    grids, z, empty = _surface(call, "inputSurfaceRaster", metric=True)
    kinds = ("SLOPE", "ASPECT", "MEAN_CURVATURE", "PROFILE_CURVATURE", "TANGENTIAL_CURVATURE", "PLAN_CURVATURE", "CONTOUR_CURVATURE",
             "CONTOUR_GEODESIC_TORSION", "GAUSSIAN_CURVATURE", "CASORATI_CURVATURE")
    mask = None
    if call.given("inputAnalysisMask"):
        mask = grids.either("inputAnalysisMask")[1]
        empty = empty | mask
    result = sa.SurfaceParameters(
        grids.raster(z.astype(float), empty), call.choice("parameterType", kinds, "SLOPE"),
        call.choice("localSurfaceType", ("QUADRATIC", "BIQUADRATIC"), "QUADRATIC"), grids.length("neighborhoodDistance"),
        "ADAPTIVE_NEIGHBORHOOD" if call.flag("useAdaptiveNeighborhood", yes=("ADAPTIVE_NEIGHBORHOOD",)) else "FIXED_NEIGHBORHOOD",
        (call.text("zUnit", "METER")).upper(),
        call.choice("outputSlopeMeasurement", ("DEGREE", "PERCENT_RISE"), "DEGREE"),
        "PROJECTED_AZIMUTHS" if call.flag("projectGeodesicAzimuths", yes=("PROJECT_GEODESIC_AZIMUTHS",)) else "GEODESIC_AZIMUTHS",
        "EQUATORIAL_ASPECT" if call.flag("useEquatorialAspect", yes=("EQUATORIAL_ASPECT",)) else "NORTH_POLE_ASPECT")
    grids.give("outputRaster", result)


# Jasiewicz and Stepinski (2013), figure 4: the landform of a cell with so many neighbours lower (down) and higher (across).
_FL, _PK, _RI, _SH, _SP, _SL, _HL, _FS, _VL, _PT = range(1, 11)
LANDFORMS = np.zeros((9, 9), np.int32)
for _r, _row in enumerate(((_FL, _FL, _FL, _FS, _FS, _VL, _VL, _VL, _PT), (_FL, _FL, _FS, _FS, _FS, _VL, _VL, _VL),
                           (_FL, _SH, _SL, _SL, _HL, _HL, _VL), (_SH, _SH, _SL, _SL, _SL, _HL), (_SH, _SH, _SP, _SL, _SL),
                           (_RI, _RI, _SP, _SP), (_RI, _RI, _RI), (_RI, _RI), (_PK,))):
    LANDFORMS[_r, :len(_row)] = _row
FORM_NAMES = {1: "Flat", 2: "Peak", 3: "Ridge", 4: "Shoulder", 5: "Spur", 6: "Slope", 7: "Hollow", 8: "Footslope", 9: "Valley", 10: "Pit"}


@task("GeomorphonLandforms", "raster")
def geomorphons(call):
    grids, z, empty = _surface(call, "inputSurfaceRaster", metric=True)
    g = grids.grid
    unit = call.text("distanceUnits", "CELLS").upper()
    per = 1.0 if unit == "CELLS" else metres(unit, "distanceUnits") / grids.unit / g.width
    far, near = call.number("searchDistance", 10, 0) * per, call.number("skipDistance", 0, 0) * per
    if near >= far:
        raise Refused("skipDistance must be smaller than searchDistance.")
    if far > 2000:
        raise Refused("searchDistance reaches over more than 2,000 cells.")
    height = np.where(empty, np.nan, z.astype(float)) * _z_unit(call) / grids.unit
    flat = call.number("angleThreshold", 1, 0, 90)
    ternary = []
    for dr, dk in STEPS:
        up, low = np.full(z.shape, -np.inf), np.full(z.shape, np.inf)
        step = math.hypot(dr * g.height, dk * g.width)
        for n in range(1, int(far * g.width / step + 1e-9) + 1 or 1):
            if n * step <= near * g.width:
                continue
            rise = (_shift(height, dr * n, dk * n, np.nan) - height) / (n * step)
            up, low = np.fmax(up, rise), np.fmin(low, rise)
        with np.errstate(invalid="ignore"):
            tilt = np.degrees(np.arctan(up) + np.arctan(low))
        tilt = np.where(np.isfinite(up), tilt, 0)
        ternary.append(np.where(tilt > flat, 1, np.where(tilt < -flat, -1, 0)))
    signs = np.stack(ternary)
    forms = LANDFORMS[(signs < 0).sum(0), (signs > 0).sum(0)]
    grids.write("outputLandformsRaster", forms.astype(np.uint8), empty)
    call.say("Landforms: " + ", ".join(f"{k} {n}" for k, n in FORM_NAMES.items()) + ".")
    if call.out("outputGeomorphonsRasterName"):
        digits = signs + 1
        best = None
        for turned in (digits, digits[::-1]):
            for k in range(8):
                code = sum(turned[(i + k) % 8].astype(np.int32) * 3 ** i for i in range(8))
                best = code if best is None else np.minimum(best, code)
        grids.write("outputGeomorphonsRaster", best.astype(np.int32), empty)


def _z_unit(call):
    word = call.text("zUnit", "METER")
    return metres(word.replace("_US", "").replace("_", ""), "zUnit")


# ---- sight

def _observer(call, name, field):
    """A number, or the field that holds one."""
    sent = call.json(name)
    if sent is None and call.has(field):
        return call.text(field)
    if isinstance(sent, dict):
        if sent.get("name"):
            return sent["name"]
        return float(sent.get("distance", sent.get("value"))) * metres(sent.get("units") or sent.get("unit") or "Meters")
    if isinstance(sent, str) and not _numeric(sent):
        parts = sent.split()
        if len(parts) == 2 and _numeric(parts[0]):
            return float(parts[0]) * metres(parts[1])
        return sent
    return None if sent is None else float(sent)


def _numeric(text):
    try:
        float(text)
        return True
    except ValueError:
        return False


def _viewshed(call, kind="FREQUENCY"):
    from . import sa
    grids, z, empty = _surface(call, "inputElevationSurface", metric=True)
    layer = call.layer("inputObserverFeatures")
    if (call.number("verticalError", 0) if not isinstance(call.json("verticalError"), dict) else float(call.json("verticalError").get("distance", 0))):
        raise Refused("verticalError draws a random error at every step in a way ArcGIS does not publish; leave it out.")
    if len(layer) * z.size > 4_000_000_000:
        raise Refused("There are too many observers for so many cells; ask for a larger cell size in context.")
    above, table = grids.temporary(), grids.temporary(".gpkg")
    unit = grids.unit

    def reach(value):
        return value / unit if isinstance(value, float) else value
    far = call.has("outputAboveGroundLevelRasterName") or call.has("aboveGroundLevelOutputName")
    seen = sa.Viewshed2(
        grids.raster(z.astype(float), empty), grids.feature_class("inputObserverFeatures"), above if far else None, kind, 0,
        table if call.out("outputObserverRegionRelationshipTableName") else None, call.number("refractivityCoefficient", 0.13),
        _observer(call, "targetHeight", "targetHeightField") or 0, _observer(call, "observersElevation", "observersElevationField"),
        1 if (h := _observer(call, "observersHeight", "observersHeightField")) is None else h,
        reach(_observer(call, "minimumViewingDistance", "minimumViewingDistanceField")) or 0,
        "3D" if call.flag("viewingDistanceIs3D") or call.flag("viewingDistancesAre3D") else "GROUND",
        reach(_observer(call, "maximumViewingDistance", "maximumViewingDistanceField")),
        "3D" if call.flag("viewingDistanceIs3D") or call.flag("viewingDistancesAre3D") else "GROUND",
        _or(_observer(call, "horizontalStartAngle", ""), 0), _or(_observer(call, "horizontalEndAngle", ""), 360),
        _or(_observer(call, "verticalUpperAngle", ""), 90), _or(_observer(call, "verticalLowerAngle", ""), -90))
    grids.give("outputRaster", seen)
    if far:
        from ._raster import Raster
        grids.give("outputAboveGroundLevelRaster", Raster(above))
    if call.out("outputObserverRegionRelationshipTableName"):
        call.table("outputObserverRegionRelationshipTable", table_rows(table))


def _or(value, default):
    return default if value is None else value


def table_rows(path):
    """The rows of a table a grapy tool wrote."""
    from . import da
    with da.SearchCursor(path, ["*"]) as rows:
        names = [f for f in rows.fields]
        return [{n: v for n, v in zip(names, row) if n.lower() not in ("objectid", "fid", "shape", "geom")} for row in rows]


@task("CreateViewshed", "raster")
def viewshed(call):
    _viewshed(call)


@task("GeodesicViewshed", "raster")
def geodesic_viewshed(call):
    _viewshed(call, call.choice("analysisType", ("FREQUENCY", "OBSERVERS"), "FREQUENCY"))


# ---- sun

def _instant(call, name):
    sent = call.json(name)
    if sent is None:
        raise Refused(f"{name} is required.")
    if isinstance(sent, (int, float)):
        return datetime.datetime.fromtimestamp(sent / 1000, datetime.timezone.utc).replace(tzinfo=None)
    text = str(sent).strip().rstrip("Z")
    # The page's own example ends "…:00:000": a colon before the milliseconds.
    if text.count(":") == 3:
        text = text[:text.rindex(":")]
    try:
        return datetime.datetime.fromisoformat(text).replace(tzinfo=None)
    except ValueError:
        raise Refused(f"{name} is milliseconds since 1970 or an ISO 8601 date and time; '{sent}' was sent.") from None


def _sun(call, grids, raster, mask=None, slope=None, aspect=None, outs=(None, None, None)):
    from . import sa
    every = call.flag("useTimeInterval", yes=("INTERVAL",))
    return sa.RasterSolarRadiation(
        raster, _instant(call, "startDateTime"), _instant(call, "endDateTime"), mask, slope, aspect, *outs,
        time_zone=call.text("timeZone", "UTC"), adjust_DST="ADJUSTED_FOR_DST" if call.flag("adjustDST") else "NOT_ADJUSTED_FOR_DST",
        use_time_interval="INTERVAL" if every else "NO_INTERVAL", interval_unit=call.choice("intervalUnit", ("MINUTE", "HOUR", "DAY", "WEEK"), "DAY"),
        interval=call.number("interval"), neighborhood_distance=grids.length("neighborhoodDistance"),
        use_adaptive_neighborhood="ADAPTIVE_NEIGHBORHOOD" if call.flag("useAdaptiveNeighborhood") else "FIXED_NEIGHBORHOOD",
        diffuse_model_type=call.choice("diffuseModelType", ("UNIFORM_SKY", "STANDARD_OVERCAST_SKY"), "UNIFORM_SKY"),
        diffuse_proportion=call.number("diffuseProportion", 0.3), transmittivity=call.number("transmittivity", 0.5),
        analysis_target_device="CPU_ONLY", sunmap_grid_level=call.whole("sunmapGridLevel")), every


@task("RasterSolarRadiation", "raster")
def raster_solar(call):
    from ._raster import Raster
    grids, z, empty = _surface(call, "inputSurfaceRaster", metric=True)
    if z.size > 4_000_000:
        raise Refused("Solar radiation is computed over at most 4,000,000 cells; ask for a larger cell size or a smaller extent in context.")
    names = ("outputDirectRadiationRasterName", "outputDiffuseRadiationRasterName", "outputDurationRasterName")
    outs = [grids.temporary(".nc" if call.flag("useTimeInterval") else ".tif") if call.out(n) else None for n in names]
    # What is off the surface neither shades nor counts.
    raster = grids.raster(z.astype(float), empty)
    mask = None
    if call.given("inputAnalysisMaskRasterOrFeatures"):
        outside = grids.either("inputAnalysisMaskRasterOrFeatures")[1]
        mask = grids.raster(np.ones(z.shape, np.uint8), outside)
    answer, every = _sun(call, grids, raster, mask, grids.read("inputSlopeRaster"), grids.read("inputAspectRaster"), outs)
    for name, result in [("outputSolarRadiationRaster", answer), *((n[:-4], o) for n, o in zip(names, outs) if o)]:
        if every:
            _slices(call, grids, name, result)
        else:
            grids.give(name, result if hasattr(result, "save") else Raster(result))


def _slices(call, grids, name, value):
    """A multidimensional raster over time as the bands of one image, each named by its time."""
    from . import _mdim
    cube = _mdim.cube_of(value, "RasterSolarRadiation")
    variable = cube.variables[0] if isinstance(cube.variables, list) else next(iter(cube.variables.values()))
    names = [_mdim.iso(c["StdTime"]) for c in variable.coords]
    grids.write(name, variable.data[:, 0], variable.mask[:, 0], names)
    del call


@task("FeatureSolarRadiation", "raster")
def feature_solar(call):
    """The energy that falls on each feature: the surface's cells under it, tilted, turned and raised as the features say."""
    grids, z, empty = _surface(call, "inputSurfaceRaster", metric=True)
    if z.size > 4_000_000:
        raise Refused("Solar radiation is computed over at most 4,000,000 cells; ask for a larger cell size or a smaller extent in context.")
    layer, shapes = grids.shapes("inputFeatures", (0, 2))
    key = layer.field(field_name(call, "uniqueIdField") or "", "uniqueIdField")
    which, none = grids.burnt(shapes, np.arange(1, len(layer) + 1))
    which = which.astype(int)

    def of(name):
        sent = call.json(name)
        if sent is None:
            return None
        if isinstance(sent, dict) and sent.get("name"):
            return layer.numbers(sent["name"], name)
        return np.full(len(layer), float(sent["value"] if isinstance(sent, dict) else sent))
    offset, area, slope, aspect = of("featureOffset"), of("featureArea"), of("featureSlope"), of("featureAspect")
    height = z.astype(float)
    if offset is not None:
        height = np.where(none, height, height + np.nan_to_num(offset[which - 1]))
    tilt, turn = None, None
    if slope is not None or aspect is not None:
        from . import _surfaceparams
        s, a = _surfaceparams.slope_aspect(np.where(empty, 0.0, z.astype(float)), empty, grids.grid.width)
        s, a = np.nan_to_num(s), np.nan_to_num(a)
        if slope is not None:
            s = np.where(none, s, np.nan_to_num(slope[which - 1]))
        if aspect is not None:
            a = np.where(none, a, np.nan_to_num(aspect[which - 1]))
        tilt, turn = grids.raster(s), grids.raster(a)
    mask = grids.raster(np.ones(z.shape, np.uint8), none | empty)
    outs = [grids.temporary() for _ in range(3)] if not call.flag("useTimeInterval") else (None, None, None)
    answer, every = _sun(call, grids, grids.raster(height, empty), mask, tilt, turn, outs)
    from ._raster import Raster
    if every:
        from . import _mdim
        cube = _mdim.cube_of(answer, "FeatureSolarRadiation")
        variable = cube.variables[0] if isinstance(cube.variables, list) else next(iter(cube.variables.values()))
        parts = [(_mdim.iso(c["StdTime"]), variable.data[i, 0], None, None, None) for i, c in enumerate(variable.coords)]
    else:
        parts = [(None, answer._array, *(Raster(o)._array for o in outs))]
    cell = grids.grid.width * grids.grid.height * grids.unit ** 2
    rows = []
    for when, total, direct, diffuse, hours in parts:
        for i in range(len(layer)):
            here = (which == i + 1) & ~none & ~empty
            if not here.any():
                continue
            size = float(area[i]) if area is not None and np.isfinite(area[i]) else float(here.sum() * cell)
            row = {key: layer.rows[i].get(key), "Area": size, "Mean_kWh_m2": float(total[here].mean()),
                   "Total_kWh": float(total[here].mean()) * size}
            if when:
                row["Date_Time"] = when
            else:
                row.update(Direct_kWh_m2=float(direct[here].mean()), Diffuse_kWh_m2=float(diffuse[here].mean()), Duration_Hours=float(hours[here].mean()))
            rows.append(row)
    if not rows:
        raise Refused("No feature lies on the surface.")
    call.table("outputTable", rows)


# ---- distance

FACTORS = ("vertical", "horizontal")


def _distance_grid(call, sources, extra=()):
    """The grid a distance task works on: the first image sent, or one over the features."""
    images = [n for n in ("inputCostRaster", "inputSurfaceRaster", "inputVerticalRaster", "inputHorizontalRaster", sources,
                          "inputBarrierRasterOrFeatures", *extra) if call.is_raster(n)]
    if images:
        grids = Grids(call, images[0], metric=True)
    else:
        grids = Grids(call, None, metric=True, about=[call.layer(sources), *(call.optional_layer(n) for n in extra if call.given(n))])
    g = grids.grid
    if not math.isclose(g.width, g.height, rel_tol=1e-6):
        call.context = {**(call.context or {}), "cellSize": min(g.width, g.height)}
        grids = Grids(call, images[0] if images else None, metric=True, about=[] if images else [call.layer(sources)])
    return grids


def _table_factor(call, name):
    """A factor's words; a TABLE's file is one the server wrote beside the run."""
    sent = call.text(name)
    if sent and sent.split()[0].upper() == "TABLE":
        if not call.given(name):
            raise Refused(f"{name}: a TABLE factor names a CSV item.")
        return f"TABLE {call.file(name)}"
    return sent


def _trait(call, name, layer):
    """A source's own number, or the field that holds it."""
    sent = call.json(name)
    if sent is None:
        return None
    if isinstance(sent, dict):
        sent = sent.get("name", sent.get("value", sent.get("distance")))
    if isinstance(sent, str) and not _numeric(sent):
        if layer is None:
            raise Refused(f"{name}: a field is read from source features; the source is an image.")
        return layer.field(sent, name)
    return float(sent)


class Distance:
    """The distance tasks' shared inputs, on one grid."""

    def __init__(self, call, source="inputSourceRasterOrFeatures"):
        self.call = call
        self.grids = grids = _distance_grid(call, source)
        self.layer = None if call.is_raster(source) else call.layer(source)
        # Features are read as a class when a field of theirs is asked for or another image sets the grid; else as cells.
        self.sources = grids.raster(*grids.either(source)) if self.layer is None else grids.feature_class(source)
        barrier = "inputBarrierRasterOrFeatures"
        self.barrier = grids.raster(*grids.either(barrier)) if call.given(barrier) else None
        self.surface, self.cost = grids.read("inputSurfaceRaster"), grids.read("inputCostRaster")
        self.upright, self.across = grids.read("inputVerticalRaster"), grids.read("inputHorizontalRaster")
        if self.layer is not None and all(r is None for r in (self.barrier, self.surface, self.cost, self.upright, self.across)):
            self._alone(source)

    def _alone(self, source):
        """With features and no image there is no grid to follow; the cells are the source then."""
        values, empty = self.grids.burn(source)
        self.cells = values.astype(int), empty
        self.sources = self.grids.raster(np.where(empty, 0, values).astype(np.int32), empty)

    def trait(self, name):
        sent = _trait(self.call, name, self.layer)
        if isinstance(sent, str) and hasattr(self, "cells"):
            self.sources = self.grids.feature_class("inputSourceRasterOrFeatures")
            self.barrier = self.grids.raster(np.zeros(self.cells[1].shape, np.uint8), np.ones(self.cells[1].shape, bool))
        return sent

    def arguments(self, maximum="sourceMaximumAccumulation", start="sourceInitialAccumulation", direction="sourceDirection"):
        call, unit = self.call, self.grids.unit
        limit = self.trait(maximum)
        if limit is None and call.has(maximum):
            limit = call.length(maximum) / unit
        if isinstance(call.json(maximum), dict) and (call.json(maximum).get("units") or call.json(maximum).get("unit")):
            limit = call.length(maximum) / unit
        return dict(
            in_barrier_data=self.barrier, in_surface_raster=self.surface, in_cost_raster=self.cost, in_vertical_raster=self.upright,
            vertical_factor=_table_factor(call, "verticalFactor") if self.upright is not None else None, in_horizontal_raster=self.across,
            horizontal_factor=_table_factor(call, "horizontalFactor") if self.across is not None else None,
            source_initial_accumulation=self.trait(start), source_maximum_accumulation=limit,
            source_cost_multiplier=self.trait("sourceCostMultiplier"),
            source_direction=call.choice(direction, ("FROM_SOURCE", "TO_SOURCE")) if call.has(direction) else None,
            distance_method=call.choice("distanceMethod", ("PLANAR", "GEODESIC"), "PLANAR"))

    def numbers(self, field):
        """The number an allocation gives each source: the field's, the image's own, or the feature's own id."""
        import copy
        if self.layer is None:
            return self.sources, None
        values, names = codes(self.layer, field, "the source field") if field else (np.array([_id(i, k) for k, i in enumerate(self.layer.ids)], float), {})
        if names:
            self.call.say("Text sources were numbered: " + ", ".join(f"{k} {n}" for k, n in list(names.items())[:50]) + ".")
        if hasattr(self, "cells"):
            which, empty = self.cells
            cells = np.where(empty, 0, np.nan_to_num(values[np.maximum(which, 1) - 1]))
            return self.grids.raster(cells.astype(np.int32), empty), None
        layer = copy.copy(self.layer)
        layer.rows = [dict(r, _source_code=int(v) if np.isfinite(v) else None) for r, v in zip(layer.rows, values)]
        _, shapes = self.grids.shapes("inputSourceRasterOrFeatures")
        return self.grids.written(shapes, layer.rows), "_source_code"


def _id(value, k):
    try:
        return int(value)
    except (TypeError, ValueError):
        return k + 1


def _more(call, grids, names):
    """Where each optional result is written first: a path when it was asked for."""
    return {argument: grids.temporary() if call.out(parameter) else None for argument, parameter in names.items()}


def _hand(call, grids, paths, names):
    from ._raster import Raster
    for argument, parameter in names.items():
        if paths[argument]:
            grids.give(parameter.removesuffix("Name"), Raster(paths[argument]))


@task("DistanceAccumulation", "raster")
def distance_accumulation(call):
    from . import sa
    at = Distance(call)
    arguments = at.arguments()
    names = {"out_back_direction_raster": "outputBackDirectionRasterName", "out_source_direction_raster": "outputSourceDirectionRasterName",
             "out_source_location_raster": "outputSourceLocationRasterName"}
    paths = _more(call, at.grids, names)
    at.grids.give("outputDistanceAccumulationRaster", sa.DistanceAccumulation(at.sources, **arguments, **paths))
    _hand(call, at.grids, paths, names)


@task("DistanceAllocation", "raster")
def distance_allocation(call):
    from . import sa
    at = Distance(call)
    arguments = at.arguments()
    sources, field = at.numbers(field_name(call, "sourceField"))
    names = {"out_distance_accumulation_raster": "outputDistanceAccumulationRasterName", "out_back_direction_raster": "outputBackDirectionRasterName",
             "out_source_direction_raster": "outputSourceDirectionRasterName", "out_source_location_raster": "outputSourceLocationRasterName"}
    paths = _more(call, at.grids, names)
    at.grids.give("outputDistanceAllocationRaster", sa.DistanceAllocation(sources, **arguments, **paths, source_field=field))
    _hand(call, at.grids, paths, names)


@task("CalculateDistance", "raster")
def calculate_distance(call):
    """Straight distances: the older task, by the same computation as DistanceAccumulation."""
    from . import sa
    from ._raster import Raster
    call._inputs = {("inputSourceRasterOrFeatures" if k == "inputSource" else k): v for k, v in call._inputs.items()}
    at = Distance(call)
    arguments = at.arguments(maximum="maximumDistance")
    grids = at.grids
    back, way = grids.temporary(), grids.temporary()
    grids.give("outputDistanceRaster", sa.DistanceAccumulation(at.sources, **arguments, out_back_direction_raster=back, out_source_direction_raster=way))
    if call.out("outputDirectionName"):
        grids.give("outputDirectionRaster", Raster(way))
    if call.out("outputBackDirectionName"):
        grids.give("outputBackDirectionRaster", Raster(back))
    if call.out("outputAllocationName"):
        sources, field = at.numbers(field_name(call, "allocationField"))
        grids.give("outputAllocationRaster", sa.DistanceAllocation(sources, **arguments, source_field=field))


@task("CalculateTravelCost", "raster")
def travel_cost(call):
    """The older cost task: Path Distance over the network of cell centres, whose back link other tasks read."""
    from . import sa
    from ._raster import Raster
    at = Distance(call)
    grids = at.grids
    limit = call.length("maximumDistance")
    limit = limit / grids.unit if limit is not None else None
    traits = dict(source_cost_multiplier=at.trait("sourceCostMultiplier"), source_start_cost=at.trait("sourceStartCost"),
                  source_resistance_rate=at.trait("sourceResistanceRate"), source_capacity=at.trait("sourceCapacity"),
                  source_direction=call.choice("sourceTravelDirection", ("FROM_SOURCE", "TO_SOURCE")) if call.has("sourceTravelDirection") else None)
    path = [at.cost, at.surface, at.across, _table_factor(call, "horizontalFactor") if at.across is not None else None, at.upright,
            _table_factor(call, "verticalFactor") if at.upright is not None else None, limit]
    link = grids.temporary()
    grids.give("outputDistanceRaster", sa.PathDistance(at.sources, *path, link, **traits))
    if call.out("outputBacklinkName") or call.out("outputBlacklinkName"):
        grids.give("outputBacklinkRaster", Raster(link))
    if call.out("outputAllocationName"):
        sources, field = at.numbers(field_name(call, "allocationField"))
        grids.give("outputAllocationRaster", sa.PathAllocation(sources, *path, None, field, **traits))


def _paths(call, distance, back, network=False):
    """Destinations, and the two images that lead back to a source, on one grid."""
    name = "inputDestinationRasterOrFeatures" if call.given("inputDestinationRasterOrFeatures") else "inputDestinationRasterorFeatures"
    grids = Grids(call, back)
    where, away = grids.band(distance)
    way, lost = grids.band(back, nearest=True)
    field = field_name(call, "destinationField")
    if call.is_raster(name):
        ends, none = grids.band(name, nearest=True)
        ends = np.asarray(ends).astype(np.int64)
    else:
        layer = call.layer(name)
        numbers, names = codes(layer, field, "destinationField") if field else (np.array([_id(i, k) for k, i in enumerate(layer.ids)], float), {})
        if names:
            call.say("Text destinations were numbered: " + ", ".join(f"{k} {n}" for k, n in list(names.items())[:50]) + ".")
        ends, none = grids.burn(name, numbers)
        ends = ends.astype(np.int64)
    kind = call.choice("pathType", ("EACH_ZONE", "BEST_SINGLE", "EACH_CELL"), "EACH_ZONE")
    # A direction of whole numbers is a back link or a D8 direction, which is followed from cell to cell.
    del network
    return grids, grids.raster(ends.astype(np.int32), none), grids.raster(where, away), grids.raster(way, lost), kind


@task("OptimalPathAsLine", "raster")
def optimal_line(call):
    from . import sa
    grids, ends, distance, back, kind = _paths(call, "inputDistanceAccumulationRaster", "inputBackDirectionRaster")
    path = grids.temporary(".gpkg")
    sa.OptimalPathAsLine(ends, distance, back, path, None, kind,
                         "NETWORK_PATHS" if call.flag("createNetworkPaths", yes=("NETWORK_PATHS",)) else "DESTINATIONS_TO_SOURCES")
    _given_lines(grids, "outputOptimalPathAsLine", path)


def _given_lines(grids, result, path):
    from . import da
    from . import ListFields
    names = [f.name for f in ListFields(path) if f.type not in ("OID", "Geometry") and f.name.lower() not in ("shape_length", "shape_area")]
    shapes, rows = [], []
    with da.SearchCursor(path, [*names, "SHAPE@"]) as found:
        for row in found:
            if row[-1] is None:
                continue
            shapes.append(row[-1]._shape)
            rows.append(dict(zip(names, row)))
    if not rows:
        raise Refused("No path leads from a destination to a source.")
    grids.lines(result, np.array(shapes, dtype=object), rows)


@task("OptimalPathAsRaster", "raster")
def optimal_raster(call):
    from . import sa
    grids, ends, distance, back, kind = _paths(call, "inputDistanceAccumulationRaster", "inputBackDirectionRaster")
    grids.give("outputOptimalPathAsRaster", sa.OptimalPathAsRaster(ends, distance, back, None, kind))


@task("CostPathAsPolyline", "raster")
def cost_path_line(call):
    from . import sa
    grids, ends, distance, back, kind = _paths(call, "inputCostDistanceRaster", "inputCostBacklinkRaster")
    path = grids.temporary(".gpkg")
    kind = kind if call.has("pathType") else "BEST_SINGLE"
    sa.CostPathAsPolyline(ends, distance, _linked(back), path, kind)
    _given_lines(grids, "outputPolylineFeatures", path)


def _linked(back):
    from ._raster import Raster
    return Raster._of(np.where(back._mask, 0, back._array).astype(np.int32), back._mask, back._grid)


@task("DetermineTravelCostPathsToDestinations", "raster")
def cost_paths(call):
    from . import sa
    grids, ends, distance, back, kind = _paths(call, "inputCostDistanceRaster", "inputCostBacklinkRaster")
    grids.give("outputRaster", sa.CostPath(ends, distance, _linked(back), kind if call.has("pathType") else "EACH_CELL"))


@task("DetermineTravelCostPathAsPolyline", "raster")
def cost_path_whole(call):
    """A path from the sources to the destinations straight from a cost surface."""
    from . import sa
    at = Distance(call)
    grids = at.grids
    link = grids.temporary()
    from ._raster import Raster
    distance = sa.CostDistance(at.sources, at.cost, None, link)
    name = "inputDestinationRasterOrFeatures"
    if call.is_raster(name):
        ends, none = grids.band(name, nearest=True)
    else:
        layer, field = call.layer(name), field_name(call, "destinationField")
        numbers = codes(layer, field, "destinationField")[0] if field else np.array([_id(i, k) for k, i in enumerate(layer.ids)], float)
        ends, none = grids.burn(name, numbers)
    path = grids.temporary(".gpkg")
    sa.CostPathAsPolyline(grids.raster(np.asarray(ends).astype(np.int32), none), distance, Raster(link), path,
                          call.choice("pathType", ("BEST_SINGLE", "EACH_ZONE", "EACH_CELL"), "BEST_SINGLE"))
    _given_lines(grids, "outputPolylineFeatures", path)


# ---- joining regions

def _regions(call):
    """Connects regions at the least cost: a tree of the cheapest connections, and every connection between neighbours."""
    import shapely
    from . import sa
    from ._pathdist import _lattice_trace
    from ._raster import Raster
    call._inputs = {("inputSourceRasterOrFeatures" if k == "inputRegionsRasterOrFeatures" else k): v for k, v in call._inputs.items()}
    at = Distance(call)
    grids, g = at.grids, at.grids.grid
    values, none = grids.either("inputSourceRasterOrFeatures")
    regions = np.unique(values[~none])
    if len(regions) < 2:
        raise Refused("There are fewer than two regions to connect.")
    back, far = grids.temporary(), grids.temporary()
    sources = grids.raster(np.asarray(values).astype(np.int32), none)
    owner = sa.DistanceAllocation(sources, at.barrier, None, at.cost, out_distance_accumulation_raster=far, out_back_direction_raster=back,
                                  distance_method=call.choice("distanceMethod", ("PLANAR", "GEODESIC"), "PLANAR"))
    far, back = Raster(far), Raster(back)
    d, lost, own = np.where(far._mask, np.inf, far._array.astype(float)), far._mask | owner._mask, owner._array
    price = np.ones(d.shape) if at.cost is None else np.where(at.cost._mask, np.inf, np.maximum(at.cost._array.astype(float), 1e-6))
    cells = np.arange(d.size).reshape(d.shape)
    found = {}
    for dr, dk in STEPS[:4]:
        there = _shift(cells, dr, dk, -1)
        step = math.hypot(dr * g.height, dk * g.width)
        r, k = np.nonzero((there >= 0) & ~lost)
        q = there[r, k]
        good = ~lost.ravel()[q] & (own.ravel()[q] != own[r, k])
        p, q = cells[r, k][good], q[good]
        total = d.ravel()[p] + d.ravel()[q] + (price.ravel()[p] + price.ravel()[q]) / 2 * step
        a, b = own.ravel()[p], own.ravel()[q]
        turn = a > b
        p, q, a, b = np.where(turn, q, p), np.where(turn, p, q), np.where(turn, b, a), np.where(turn, a, b)
        for i in np.lexsort((total, b, a)):
            pair = int(a[i]), int(b[i])
            if pair not in found or total[i] < found[pair][0]:
                found[pair] = float(total[i]), int(p[i]), int(q[i])
    if not found:
        raise Refused("No way leads from one region to another.")

    def trace(cell):
        points, _ = _lattice_trace(back._array, back._mask, divmod(cell, g.columns), 4 * (g.rows + g.columns) * max(g.rows, g.columns))
        return [(g.left + (k + 0.5) * g.width, g.top - (r + 0.5) * g.height) for r, k in points]
    lines = {}
    for pair, (total, p, q) in found.items():
        lines[pair] = shapely.LineString(trace(p)[::-1] + trace(q))
    chosen, group = [], {int(r): int(r) for r in regions}

    def root(r):
        while group[r] != r:
            r = group[r]
        return r
    for pair in sorted(found, key=lambda x: found[x][0]):
        a, b = root(pair[0]), root(pair[1])
        if a != b:
            group[a] = b
            chosen.append(pair)
    apart = len({root(int(r)) for r in regions})
    if apart > 1:
        call.warn(f"The regions stay in {apart} parts: no way leads between them.")
    inside = []
    if call.choice("connectionsWithinRegions", ("GENERATE_CONNECTIONS", "NO_CONNECTIONS"), "GENERATE_CONNECTIONS") == "GENERATE_CONNECTIONS":
        inside = _within(grids, at, values, none, chosen, lines, price)
    rows = [{"PATHID": n + 1, "PATHCOST": found[p][0], "REGION1": p[0], "REGION2": p[1]} for n, p in enumerate(chosen)]
    shapes = [lines[p] for p in chosen]
    for region, line, total in inside:
        rows.append({"PATHID": len(rows) + 1, "PATHCOST": total, "REGION1": region, "REGION2": region})
        shapes.append(line)
    around = [(lines[p], {"PATHID": n + 1, "PATHCOST": found[p][0], "REGION1": p[0], "REGION2": p[1]})
              for n, p in enumerate(sorted(found, key=lambda x: found[x][0]))]
    return grids, shapes, rows, around


def _within(grids, at, values, none, chosen, lines, price):
    """Inside a region several paths reach, the cheapest ways that join their ends."""
    import shapely
    from . import sa
    from ._pathdist import _lattice_trace
    from ._raster import Raster
    g, ends = grids.grid, {}
    for a, b in chosen:
        line = shapely.get_coordinates(lines[(a, b)])
        ends.setdefault(a, []).append(tuple(line[0]))
        ends.setdefault(b, []).append(tuple(line[-1]))
    out = []
    for region, points in ends.items():
        spots = {g.cell_of(*p): p for p in points if g.cell_of(*p)}
        if len(spots) < 2:
            continue
        joined = [next(iter(spots))]
        wall = np.asarray(values) != region
        wall |= none
        while len(joined) < len(spots):
            start = np.zeros(none.shape, np.uint8)
            for r, k in joined:
                start[r, k] = 1
            back = grids.temporary()
            far = sa.DistanceAccumulation(grids.raster(start, start == 0), grids.raster(np.ones(none.shape, np.uint8), ~wall), None, at.cost,
                                          out_back_direction_raster=back)
            back = Raster(back)
            rest = [(float(far._array[c]) if not far._mask[c] else np.inf, c) for c in spots if c not in joined]
            total, cell = min(rest)
            if np.isfinite(total):
                path, _ = _lattice_trace(back._array, back._mask, cell, 4 * (g.rows + g.columns) * max(g.rows, g.columns))
                if len(path) > 1:
                    out.append((region, shapely.LineString([(g.left + (k + 0.5) * g.width, g.top - (r + 0.5) * g.height) for r, k in path]), total))
            joined.append(cell)
    del price
    return out


@task("OptimalRegionConnections", "raster")
def region_connections(call):
    grids, shapes, rows, around = _regions(call)
    grids.lines("outputOptimalLines", np.array(shapes, dtype=object), rows)
    if call.out("outputNeighborConnectionsName"):
        grids.lines("outputNeighborConnections", np.array([s for s, _ in around], dtype=object), [r for _, r in around])


@task("DetermineOptimumTravelCostNetwork", "raster")
def cost_network(call):
    grids, shapes, rows, around = _regions(call)
    grids.lines("outputOptimumNetwork", np.array(shapes, dtype=object), rows)
    if call.out("outputNeighborNetworkName"):
        grids.lines("outputNeighborNetwork", np.array([s for s, _ in around], dtype=object), [r for _, r in around])


# ---- the feature service's three terrain tasks

def _elevation(call, name="elevationLayer", reach=None):
    """The elevation given, or the organisation's where the points are and ``reach`` metres around them."""
    if not call.given(name):
        import shapely
        raise NeedsTravel({"kind": "elevation", "reach": reach,
                           "box": [float(v) for v in shapely.total_bounds(call.layer("inputLayer").shapes)]})
    grids = Grids(call, name, metric=True)
    z, empty = grids.band(name)
    return grids, z, empty


def _on(grids, layer, shapes, empty):
    """The cell each point is in; those off the elevation are left out, and said."""
    import shapely
    g, found = grids.grid, []
    for i, s in enumerate(shapes):
        cell = g.cell_of(*shapely.get_coordinates(s)[0][:2])
        if cell is not None and not empty[cell]:
            found.append((i, cell))
    if not found:
        raise Refused("None of the points lies on the elevation surface.")
    if len(found) < len(layer):
        grids.call.warn(f"{len(layer) - len(found)} points lie off the elevation surface and were left out.")
    return found


def _resolution(grids):
    return f"{grids.grid.width * grids.unit:.4g}m"


def _smooth(shape, grids):
    import shapely
    return shapely.make_valid(shapely.simplify(shape, grids.grid.width))


@task("CreateViewshed", "feature")
def viewshed_areas(call):
    import shapely
    from . import sa
    far = call.length("maximumDistance", "maxDistanceUnits", "Meters")
    grids, z, empty = _elevation(call, reach=far)
    layer, shapes = grids.shapes("inputLayer", (0,))
    kept = _on(grids, layer, shapes, empty)
    g = grids.grid
    if far is None:
        far = min(50_000.0, max(g.rows * g.height, g.columns * g.width) * grids.unit)
    if far > 50_000:
        raise Refused("maximumDistance is at most 50 kilometers.")
    if len(kept) * z.size > 4_000_000_000:
        raise Refused("There are too many observers for so many cells; give a shorter maximumDistance.")
    seen = sa.Viewshed2(grids.raster(z.astype(float), empty), grids.written([shapes[i] for i, _ in kept], [{} for _ in kept]), None, "FREQUENCY", 0, None, 0.13,
                        call.length("targetHeight", "targetHeightUnits", "Meters", 0.0), None, call.length("observerHeight", "observerHeightUnits", "Meters", 1.75),
                        0, "GROUND", far / grids.unit)
    if seen._mask.all():
        raise Refused("Nothing is seen from the points.")
    by = {}
    for shape, value in grids.polygons(seen._array.astype(np.int32), seen._mask):
        by.setdefault(int(value), []).append(shape)
    areas, rows = [], []
    for value, parts in sorted(by.items()):
        whole = shapely.union_all(parts)
        areas.append(_smooth(whole, grids) if call.flag("generalize", True) else whole)
        rows.append({"Frequency": value, "DEMResolution": _resolution(grids), "Description": f"Seen from {value} of {len(kept)} points",
                     "AreaSqKm": whole.area * grids.unit ** 2 / 1e6})
    grids.lines("viewshedLayer", np.array(areas, dtype=object), rows)


@task("CreateWatersheds", "feature")
def watershed_areas(call):
    import shapely
    grids, z, empty = _elevation(call)
    layer, shapes = grids.shapes("inputLayer", (0,))
    kept = _on(grids, layer, shapes, empty)
    water = Water(grids, z, empty)
    total = water.accumulate()
    g = grids.grid
    reach = call.length("searchDistance", "searchUnits", "Meters")
    reach = g.width * 10 if reach is None else reach / grids.unit
    cells, spots, rows = {}, [], []
    xs, ys = g.centres()
    for i, (r, k) in kept:
        n = int(reach / min(g.width, g.height))
        if n:
            r0, k0 = max(0, r - n), max(0, k - n)
            part = total[r0:r + n + 1, k0:k + n + 1]
            rr, kk = np.indices(part.shape)
            near = np.hypot((rr + r0 - r) * g.height, (kk + k0 - k) * g.width) <= reach
            best = np.unravel_index(np.argmax(np.where(near & ~empty[r0:r + n + 1, k0:k + n + 1], part, -1)), part.shape)
            r, k = r0 + int(best[0]), k0 + int(best[1])
        cells.setdefault((r, k), []).append(i)
        spots.append(shapely.Point(xs[k], ys[r]))
        rows.append(dict(layer.rows[i], PourPtID=layer.ids[i], DataResolution=_resolution(grids)))
    call.features("snapPourPtsLayer", _back(grids, spots), rows)
    areas, rows = [], []
    # Each point's whole upstream: a point above another is inside the other's watershed too, so every one is traced alone.
    first = water.owners(_marked(cells, empty.shape))
    order = sorted(cells, key=lambda c: total[c])
    inside = {c: first == c[0] * g.columns + c[1] for c in order}
    for c in order:
        after = water.down[c[0] * g.columns + c[1]]
        if after >= 0 and first[after] >= 0:
            owner = divmod(int(first[after]), g.columns)
            inside[owner] = inside[owner] | inside[c]
    for c in cells:
        mask = inside[c].reshape(empty.shape)
        whole = shapely.union_all([s for s, _ in grids.polygons(mask.astype(np.int32), ~mask, 8)])
        for i in cells[c]:
            areas.append(_smooth(whole, grids) if call.flag("generalize", True) else whole)
            rows.append(dict(layer.rows[i], PourPtID=layer.ids[i], Description="The organisation's elevation surface", DataResolution=_resolution(grids),
                             AnalysisArea=whole.area * grids.unit ** 2 / 1e6))
    edge = np.zeros(empty.shape, bool)
    edge[[0, -1]] = edge[:, [0, -1]] = True
    if any((inside[c].reshape(empty.shape) & edge).any() for c in cells):
        call.warn("A watershed reaches the edge of the elevation that was read, so what lies beyond it is missing.")
    grids.lines("watershedLayer", np.array(areas, dtype=object), rows)


def _marked(cells, shape):
    marks = np.zeros(shape, bool)
    for c in cells:
        marks[c] = True
    return marks


def _back(grids, shapes):
    import pyproj
    from ._hosted import _moved
    return _moved(shapes, pyproj.Transformer.from_crs(grids.grid.srid, 4326, always_xy=True))


@task("TraceDownstream", "feature")
def trace_downstream(call):
    import shapely
    from shapely.ops import substring
    grids, z, empty = _elevation(call)
    layer, shapes = grids.shapes("inputLayer", (0,))
    kept = _on(grids, layer, shapes, empty)
    water, g = Water(grids, z, empty), grids.grid
    xs, ys = g.centres()
    longest, split = call.length("maxDistance", "maxDistanceUnits", "Kilometers"), call.length("splitDistance", "splitUnits", "Kilometers")
    unit = call.text("splitUnits") or call.text("maxDistanceUnits") or "Kilometers"
    per = metres(unit) / grids.unit
    bounds = None
    if call.given("boundingPolygonLayer"):
        bounds = shapely.make_valid(shapely.union_all(grids.shapes("boundingPolygonLayer", (2,))[1]))
    lines, rows = [], []
    for i, (r, k) in kept:
        cell, path = r * g.columns + k, []
        while cell >= 0:
            path.append(cell)
            cell = water.down[cell]
        if len(path) < 2:
            continue
        rr, kk = np.divmod(np.array(path), g.columns)
        line = shapely.LineString(np.column_stack([xs[kk], ys[rr]]))
        if call.flag("generalize", True):
            line = shapely.simplify(line, g.width)
        if bounds is not None:
            # From the start to where it first leaves the area.
            parts = [p for p in shapely.get_parts(shapely.intersection(line, bounds)) if p.geom_type == "LineString"]
            merged = shapely.get_parts(shapely.line_merge(shapely.union_all(parts))) if parts else []
            start = shapely.Point(shapely.get_coordinates(line)[0])
            line = next((p for p in merged if p.distance(start) < g.width), None)
            if line is None:
                continue
        elif longest is not None and line.length > longest / grids.unit:
            line = substring(line, 0, longest / grids.unit)
        whole = line.length
        step = split / grids.unit if split else whole
        if whole / max(step, 1e-9) > 10_000:
            raise Refused("splitDistance cuts a trace into more than 10,000 pieces.")
        for n in range(max(1, math.ceil(whole / step - 1e-9))):
            a, b = n * step, min(whole, (n + 1) * step)
            lines.append(substring(line, a, b))
            row = dict(layer.rows[i], PourPtID=layer.ids[i], Description="The organisation's elevation surface", DataResolution=_resolution(grids),
                       AnalysisLength=(b - a) / per)
            if split:
                row.update(FromDistance=a / per, ToDistance=b / per, TotalDistance=whole / per)
            rows.append(row)
    if not rows:
        raise Refused("No point has ground below it to run to.")
    grids.lines("traceLayer", np.array(lines, dtype=object), rows)


__all__ = ["Water", "Streams", "Distance", "table_rows", "STEPS"]
