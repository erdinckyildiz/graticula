"""Random forests on numpy (Breiman 2001), for the hosted tasks that train one (ADR-376 §5.5): trees grown on bootstrap
samples, a random share of the variables tried at each split, values binned into at most 256 quantiles so that a split
is found from histograms. A forest is plain lists, so a definition document can carry it."""
from __future__ import annotations

import math

import numpy as np

BINS = 256


class Forest:
    """``classes`` is the number of classes, 0 for a regression."""

    def __init__(self, trees, classes, importance):
        self.trees, self.classes, self.importance = trees, classes, importance

    @classmethod
    def train(cls, x, y, trees=50, depth=30, classes=0, leaf=None, seed=1):
        random = np.random.default_rng(seed)
        x = np.asarray(x, np.float64)
        n, wide = x.shape
        edges = [np.unique(np.quantile(x[:, k], np.linspace(0, 1, BINS + 1)[1:-1])) for k in range(wide)]
        binned = np.column_stack([np.searchsorted(e, x[:, k], side="left") for k, e in enumerate(edges)]).astype(np.int64)
        tried = max(1, round(math.sqrt(wide)) if classes else math.ceil(wide / 3))
        leaf = leaf or (1 if classes else 5)
        gain, made = np.zeros(wide), []
        for _ in range(trees):
            made.append(_grow(binned, y, random.integers(0, n, n), edges, classes, depth, leaf, tried, random, gain))
        return cls(made, classes, gain / gain.sum() if gain.sum() > 0 else gain)

    def votes(self, x):
        """Each row's mean over the trees: the classes' shares, or the value."""
        x = np.asarray(x, np.float64)
        total = np.zeros((len(x), self.classes) if self.classes else len(x))
        for tree in self.trees:
            split, limit, left, right = (np.asarray(tree[k]) for k in ("variable", "limit", "left", "right"))
            value = np.asarray(tree["value"], float)
            at = np.zeros(len(x), np.int64)
            going = np.arange(len(x))
            while len(going):
                here = at[going]
                inner = split[here] >= 0
                going, here = going[inner], here[inner]
                if not len(going):
                    break
                at[going] = np.where(x[going, split[here]] <= limit[here], left[here], right[here])
            total += value[at]
        return total / len(self.trees)

    def predict(self, x, part=1_000_000):
        x = np.asarray(x)
        found = [self.votes(x[i:i + part]) for i in range(0, len(x), part)] or [np.zeros((0, self.classes) if self.classes else 0)]
        return np.concatenate([f.argmax(1) if self.classes else f for f in found])

    def document(self):
        return {"classes": self.classes, "importance": [float(v) for v in self.importance], "trees": self.trees}

    @classmethod
    def read(cls, document):
        return cls(document["trees"], int(document["classes"]), np.array(document["importance"], float))


def _grow(binned, y, sample, edges, classes, depth, leaf, tried, random, gain):
    wide = binned.shape[1]
    out = {"variable": [], "limit": [], "left": [], "right": [], "value": []}

    def node(rows):
        values = y[rows]
        out["variable"].append(-1)
        out["limit"].append(0.0)
        out["left"].append(-1)
        out["right"].append(-1)
        out["value"].append([round(float(v), 5) for v in np.bincount(values, minlength=classes) / len(rows)] if classes
                            else float(values.mean()))
        return len(out["variable"]) - 1

    todo = [(node(sample), sample, 0)]
    while todo:
        at, rows, level = todo.pop()
        if level >= depth or len(rows) < 2 * leaf:
            continue
        values = y[rows]
        if (values == values[0]).all():
            continue
        best = None
        for k in random.permutation(wide)[:tried] if tried < wide else range(wide):
            size = len(edges[k]) + 1
            if size < 2:
                continue
            where = binned[rows, k]
            if classes:
                held = np.bincount(where * classes + values, minlength=size * classes).reshape(size, classes).astype(float)
                low = held.cumsum(0)[:-1]
                whole = low[-1] + held[-1]
                high = whole - low
                a, b = low.sum(1), high.sum(1)
                good = (a >= leaf) & (b >= leaf)
                if not good.any():
                    continue
                score = (low ** 2).sum(1) / np.maximum(a, 1) + (high ** 2).sum(1) / np.maximum(b, 1) - (whole ** 2).sum() / len(rows)
            else:
                count = np.bincount(where, minlength=size).astype(float)
                total = np.bincount(where, values, size)
                a, low = count.cumsum()[:-1], total.cumsum()[:-1]
                b, high = len(rows) - a, total.sum() - low
                good = (a >= leaf) & (b >= leaf)
                if not good.any():
                    continue
                score = low ** 2 / np.maximum(a, 1) + high ** 2 / np.maximum(b, 1) - total.sum() ** 2 / len(rows)
            score = np.where(good, score, -np.inf)
            top = int(score.argmax())
            if score[top] > 1e-12 and (best is None or score[top] > best[0]):
                best = float(score[top]), int(k), top
        if best is None:
            continue
        won, k, top = best
        gain[k] += won
        goes = binned[rows, k] <= top
        out["variable"][at], out["limit"][at] = k, float(edges[k][top])
        a, b = rows[goes], rows[~goes]
        out["left"][at], out["right"][at] = node(a), node(b)
        todo += [(out["left"][at], a, level + 1), (out["right"][at], b, level + 1)]
    return out
