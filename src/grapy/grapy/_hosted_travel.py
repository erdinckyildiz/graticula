"""Analysis over a road network: facilities, origins and destinations, drive times and routes (ADR-376 §5.6).

Nothing here travels. A task works out what it must know — a matrix, a few routes, the areas or streets within reach — and
asks for it with ``Call.travel``; the server answers from the organisation's routing service. What is computed from the
answers is written here: which facilities to open, and which vehicle visits which stop in which order.

The methods are published ones: vertex substitution for choosing facilities (Teitz and Bart, 1968) after a greedy start,
and cheapest insertion with regret, 2-opt and relocation for the routes (Potvin and Rousseau, 1993; Croes, 1958). ArcGIS
does not publish its own, so a hard problem may be answered with a different, equally valid choice.
"""
from __future__ import annotations

import datetime
import json
import os

import numpy as np

from ._hosted import METRES, MINUTES, Plane, Refused, _unit, metres, task

PAIRS = 250_000
LINES = 10_000


# ---- what is asked of the server

def _mode(sent, parameter):
    """A travel mode: whether it measures minutes, and what travels."""
    if isinstance(sent, dict):
        impedance = str(sent.get("impedanceAttributeName") or sent.get("timeAttributeName") or "TravelTime")
        kind = str(sent.get("type") or "").upper()
        if not kind and "walk" in impedance.lower():
            kind = "WALK"
        if not kind and "truck" in impedance.lower():
            kind = "TRUCK"
        timed = "time" in impedance.lower() or _unit(impedance) in MINUTES
        return {"minutes": timed, "vehicle": kind if kind in ("AUTOMOBILE", "TRUCK", "WALK") else None}
    words = str(sent).lower().replace(" ", "").replace("_", "")
    known = {"drivingtime": (True, "AUTOMOBILE"), "drivingdistance": (False, "AUTOMOBILE"), "truckingtime": (True, "TRUCK"),
             "truckingdistance": (False, "TRUCK"), "walkingtime": (True, "WALK"), "walkingdistance": (False, "WALK"),
             "ruraldrivingtime": (True, "AUTOMOBILE"), "ruraldrivingdistance": (False, "AUTOMOBILE")}
    if words not in known:
        raise Refused(f"{parameter} is StraightLine or a travel mode's JSON object; '{sent}' was sent.")
    return {"minutes": known[words][0], "vehicle": known[words][1]}


def mode_of(call, name, default="StraightLine"):
    """The travel mode a parameter names; None for a straight line."""
    sent = call.json(name)
    sent = default if sent is None else sent
    if isinstance(sent, str) and sent.strip('"').lower().replace(" ", "") == "straightline":
        return None
    mode = _mode(sent, name)
    if call.has("timeOfDay") and mode["minutes"]:
        call.warn("This server's routing service has no traffic by the hour; timeOfDay does not change the travel times.")
    mode.update(_barriers(call))
    return mode


def _barriers(call):
    """The places travel may not pass, in longitude and latitude."""
    import shapely
    points, areas = [], []
    for name in ("pointBarrierLayer", "lineBarrierLayer", "polygonBarrierLayer"):
        layer = call.optional_layer(name)
        if layer is None:
            continue
        for shape in layer.shapes:
            for part in shapely.get_parts(shape):
                if part.geom_type == "Point":
                    points.append([part.x, part.y])
                elif part.geom_type == "LineString":
                    # A line stops the streets it crosses; as an area it is two metres wide.
                    plane = Plane.over(_only(part))
                    thin = plane.back([shapely.buffer(plane.project([part])[0], 1.0, cap_style="flat")])[0]
                    areas += [[list(p) for p in piece.exterior.coords] for piece in shapely.get_parts(thin)]
                else:
                    areas.append([[p[0], p[1]] for p in part.exterior.coords])
    return {"avoid": points, "areas": areas}


class _only:
    """One shape where a layer is expected."""

    def __init__(self, shape):
        self.shapes = np.array([shape], dtype=object)

    def __len__(self):
        return 1


def _ask(call, mode, kind, **more):
    return call.travel({"kind": kind, **{k: mode[k] for k in ("minutes", "vehicle", "avoid", "areas")}, **more})


def _spots(points):
    return [[round(float(x), 7), round(float(y), 7)] for x, y in points]


def matrix(call, mode, first, second):
    """The minutes and metres from each of ``first`` to each of ``second``; infinite where nothing leads there."""
    if len(first) * len(second) > PAIRS:
        raise Refused(f"{len(first):,} by {len(second):,} places are more than the {PAIRS:,} pairs whose travel is measured.")
    answer = _ask(call, mode, "matrix", sources=_spots(first), targets=_spots(second))
    out = []
    for name in ("times", "lengths"):
        table = np.array([[np.inf if v is None else v for v in row] for row in answer[name]], float)
        out.append(table.reshape(len(first), len(second)))
    return out


def routes(call, mode, sequences):
    """The way through each sequence of places: ``{"line", "minutes", "metres"}``, or None."""
    if not sequences:
        return []
    if len(sequences) > LINES:
        raise Refused(f"{len(sequences):,} routes are more than the {LINES:,} drawn at once.")
    return _ask(call, mode, "routes", routes=[_spots(s) for s in sequences])["routes"]


def _line(route, fallback):
    import shapely
    if route and len(route["line"]) > 1:
        return shapely.LineString(route["line"])
    return shapely.LineString(fallback)


def nearest_by_travel(call, mode, first, second, most, given, per):
    """``FindNearest`` over the network: rows, columns, ranks, lines, minutes and metres."""
    if mode["minutes"] and given is not None:
        unit = _unit(call.text("searchCutoffUnits", "Minutes"))
        if unit not in MINUTES:
            raise Refused("With a travel mode of time, searchCutoffUnits is Seconds, Minutes, Hours or Days.")
        limit = given * MINUTES[unit]
    else:
        limit = np.inf if given is None else given * per
    a, b = first.points(), second.points()
    minutes, lengths = matrix(call, mode, a, b)
    cost = minutes if mode["minutes"] else lengths
    i, j, rank = [], [], []
    for row in range(len(a)):
        order = [c for c in np.argsort(cost[row], kind="stable")[:most] if np.isfinite(cost[row, c]) and cost[row, c] <= limit]
        i += [row] * len(order)
        j += order
        rank += range(1, len(order) + 1)
    i, j, rank = np.array(i, int), np.array(j, int), np.array(rank, int)
    drawn = routes(call, mode, [[a[p], b[q]] for p, q in zip(i, j)])
    lines = np.array([_line(r, [a[p], b[q]]) for r, p, q in zip(drawn, i, j)], dtype=object)
    if call.flag("includeRouteLayers"):
        _route_layers(call, "routeLayers", [(f"{first.ids[p]} - {second.ids[q]}", r, [a[p], b[q]]) for r, p, q in zip(drawn, i, j)], mode)
    return i, j, rank, lines, minutes[i, j], lengths[i, j]


def _polygons(rings):
    """Rings as one area: an inner ring cuts its outer."""
    import shapely
    faces = [shapely.make_valid(shapely.Polygon(r)) for r in rings if len(r) > 3]
    area = shapely.Polygon()
    for face in sorted(faces, key=lambda f: -f.area):
        area = shapely.symmetric_difference(area, face)
    return area


def travel_areas(call, mode, first, reach, reverse=False):
    """For each distance of ``reach`` (minutes or metres), the area within it of each feature."""
    if len(first) > 1000:
        raise Refused("At most 1,000 places may have their travel areas drawn at once.")
    answer = _ask(call, mode, "areas", origins=_spots(first.points()), breaks=[float(r) for r in reach], reverse=reverse)["areas"]
    return [[_polygons(one[k]) if one else None for one in answer] for k in range(len(reach))]


# ---- drive times

@task("CreateDriveTimeAreas", "feature")
def drive_times(call):
    import shapely
    layer = call.layer("inputLayer", (0,))
    mode = mode_of(call, "travelMode", {"type": "AUTOMOBILE", "impedanceAttributeName": "TravelTime"})
    if mode is None:
        raise Refused("travelMode is a travel mode; for straight distances use CreateBuffers.")
    try:
        breaks = sorted({float(b) for b in call.list("breakValues") or [5, 10, 15]})
    except (TypeError, ValueError):
        raise Refused("breakValues is a list of numbers.") from None
    if not breaks or breaks[0] <= 0:
        raise Refused("breakValues are above zero.")
    unit = call.text("breakUnits", "Minutes" if mode["minutes"] else "Miles")
    table = MINUTES if mode["minutes"] else METRES
    if _unit(unit) not in table:
        raise Refused(f"breakUnits '{unit}' does not measure {'time' if mode['minutes'] else 'distance'}, which this travel mode does.")
    reach = [b * table[_unit(unit)] for b in breaks]
    policy = call.choice("overlapPolicy", ("Overlap", "Dissolve", "Split"), "Overlap")
    towards = call.choice("travelDirection", ("AwayFromFacility", "TowardsFacility"), "AwayFromFacility") == "TowardsFacility"
    areas = travel_areas(call, mode, layer, reach, towards)
    plane = Plane.over(layer)
    discs = [plane.project([a if a is not None else shapely.Polygon() for a in row]) for row in areas]
    if not call.flag("showHoles"):
        discs = [np.array([_filled(a) for a in row], dtype=object) for row in discs]
    names = [str(r.get(layer_name(layer)) or f"Location {i + 1}") for i, r in enumerate(layer.rows)]
    if policy == "Split" and len(layer) > 1:
        discs = _split(call, mode, plane, layer, discs, reach, towards)
    shapes, rows = [], []
    if policy == "Dissolve":
        before = shapely.Polygon()
        for k, b in enumerate(breaks):
            whole = shapely.make_valid(shapely.union_all(discs[k]))
            _ring(shapes, rows, shapely.difference(whole, before), {"FromBreak": breaks[k - 1] if k else 0.0, "ToBreak": b})
            before = shapely.union(before, whole)
    else:
        for i in range(len(layer)):
            before = shapely.Polygon()
            for k, b in enumerate(breaks):
                row = dict(layer.rows[i], FacilityOID=layer.ids[i], Name=names[i], FromBreak=breaks[k - 1] if k else 0.0, ToBreak=b)
                _ring(shapes, rows, shapely.difference(discs[k][i], before), row)
                before = shapely.union(before, discs[k][i])
    if not shapes:
        raise Refused("None of the locations is near a street that can be travelled.")
    missed = sum(1 for i in range(len(layer)) if areas[-1][i] is None)
    if missed:
        call.warn(f"{missed:,} locations are not near a street and have no area.")
    call.features("driveTimeAreasLayer", shapes, rows, plane)
    if call.flag("includeReachableStreets"):
        _streets(call, mode, layer, reach[-1], towards)


def layer_name(layer):
    return next((f for f in layer.fields if f.lower() == "name"), "")


def _ring(shapes, rows, area, row):
    import shapely
    faces = [p for p in shapely.get_parts(area) if p.geom_type == "Polygon" and p.area > 0]
    if faces:
        shapes.append(shapely.multipolygons(faces) if len(faces) > 1 else faces[0])
        rows.append(row)


def _filled(area):
    import shapely
    faces = [shapely.Polygon(p.exterior) for p in shapely.get_parts(area) if p.geom_type == "Polygon"]
    return shapely.union_all(faces) if faces else shapely.Polygon()


def _split(call, mode, plane, layer, discs, reach, towards):
    """Each place's area cut down to where it is the nearest by travel, by asking for finer steps than were asked: a point
    within a smaller step of one place than of another is the first one's."""
    import shapely
    steps = sorted({round(reach[-1] * k / 12, 6) for k in range(1, 13)} | {float(r) for r in reach})
    fine = travel_areas(call, mode, layer, steps, towards)
    own = [[] for _ in range(len(layer))]
    taken = shapely.Polygon()
    apart = plane.project(layer.shapes)
    cells = _nearest_cells(apart)
    for row in fine:
        now = [_filled(plane.project([a])[0]) if a is not None else shapely.Polygon() for a in row]
        fresh = [shapely.difference(a, taken) for a in now]
        # Two places reaching the same ground in the same step share it by which is nearer.
        for i, a in enumerate(fresh):
            others = shapely.union_all([b for j, b in enumerate(fresh) if j != i])
            shared = shapely.intersection(a, others)
            own[i] += [shapely.difference(a, others), shapely.intersection(shared, cells[i])]
        taken = shapely.union(taken, shapely.union_all(now))
    whole = [shapely.make_valid(shapely.union_all([p for p in parts if not p.is_empty])) if parts else shapely.Polygon() for parts in own]
    return [np.array([shapely.intersection(d, w) for d, w in zip(row, whole)], dtype=object) for row in discs]


def _nearest_cells(points):
    import shapely
    places = shapely.MultiPoint([shapely.get_coordinates(p)[0] for p in points])
    cells = shapely.get_parts(shapely.voronoi_polygons(places, extend_to=places.envelope.buffer(5e5)))
    out = []
    for p in points:
        out.append(next((c for c in cells if c.covers(p)), shapely.Polygon()))
    return out


def _streets(call, mode, layer, limit, towards):
    import shapely
    answer = _ask(call, mode, "streets", origins=_spots(layer.points()), limit=float(limit), reverse=towards)["streets"]
    unit, per = ("Minutes", 1.0) if mode["minutes"] else ("Kilometers", 1000.0)
    shapes, rows = [], []
    for i, pieces in enumerate(answer):
        for piece in pieces or []:
            if len(piece["line"]) < 2:
                continue
            shapes.append(shapely.LineString(piece["line"]))
            rows.append({"FacilityOID": layer.ids[i], "FromPosition": piece.get("fromPosition"), "ToPosition": piece.get("toPosition"),
                         f"FromCumul_{unit}": piece["from"] / per, f"ToCumul_{unit}": piece["to"] / per,
                         "SourceOID": piece.get("source"), "SourceName": piece.get("sourceName")})
    call.features("reachableStreetsLayer", shapes, rows)


# ---- origins to destinations

@task("ConnectOriginsToDestinations", "feature")
def connect(call):
    import pyproj
    import shapely
    first, second = call.layer("originsLayer", (0,)), call.layer("destinationsLayer", (0,))
    mode = mode_of(call, "measurementType")
    a, b = first.points(), second.points()
    names = call.text("originsLayerRouteIDField"), call.text("destinationsLayerRouteIDField")
    if len(first) == 1 or len(second) == 1:
        pairs = [(i, j) for i in range(len(first)) for j in range(len(second))]
        labels = [f"Location {i + 1} - Location {j + 1}" for i, j in pairs]
        lost_first, lost_second = [], []
    else:
        if not all(names):
            raise Refused("With more than one origin and more than one destination, originsLayerRouteIDField and "
                          "destinationsLayerRouteIDField say which belong together.")
        one = _identified(first, names[0], "originsLayerRouteIDField")
        two = _identified(second, names[1], "destinationsLayerRouteIDField")
        pairs = [(one[k], two[k]) for k in one if k in two]
        labels = [str(k) for k in one if k in two]
        lost_first = [(one[k], "No destination has this route's ID") for k in one if k not in two]
        lost_second = [(two[k], "No origin has this route's ID") for k in two if k not in one]
    if len(pairs) > LINES:
        raise Refused(f"{len(pairs):,} connections are more than the {LINES:,} made at once.")
    globe = pyproj.Geod(ellps="WGS84")
    shapes, rows = [], []
    if mode:
        drawn = routes(call, mode, [[a[i], b[j]] for i, j in pairs])
        straight = call.choice("routeShape", ("FollowStreets", "StraightLine"), "FollowStreets") == "StraightLine"
    kept = []
    for at, ((i, j), label) in enumerate(zip(pairs, labels)):
        row = {"RouteName": label}
        if mode:
            if not drawn[at]:
                lost_first.append((i, "No route leads to the destination"))
                lost_second.append((j, "No route leads from the origin"))
                continue
            row["Total_Minutes"] = drawn[at]["minutes"]
            far = drawn[at]["metres"]
            shapes.append(shapely.LineString([a[i], b[j]]) if straight else _line(drawn[at], [a[i], b[j]]))
            kept.append((label, drawn[at], [a[i], b[j]]))
        else:
            far = abs(globe.inv(*a[i], *b[j])[2])
            shapes.append(shapely.LineString([a[i], b[j]]))
        row.update(Total_Miles=far / 1609.344, Total_Kilometers=far / 1000, OriginOID=first.ids[i], DestinationOID=second.ids[j])
        row.update({f"From_{f}": v for f, v in first.rows[i].items()})
        row.update({f"To_{f}": v for f, v in second.rows[j].items()})
        rows.append(row)
    if not rows:
        raise Refused("No origin could be connected to a destination.")
    call.features("routesLayer", shapes, rows)
    for name, layer, lost in (("unassignedOriginsLayer", first, dict(lost_first)), ("unassignedDestinationsLayer", second, dict(lost_second))):
        call.features(name, [layer.shapes[k] for k in lost], [dict(layer.rows[k], Status=why) for k, why in lost.items()])
    if mode and call.flag("includeRouteLayers"):
        _route_layers(call, "routeLayers", kept, mode)


def _identified(layer, field, what):
    known, found = layer.field(field, what), {}
    for i, row in enumerate(layer.rows):
        value = row.get(known)
        if value in (None, ""):
            continue
        if value in found:
            raise Refused(f"{what}: '{value}' is on more than one point; each route's ID belongs to one.")
        found[value] = i
    return found


# ---- facilities

@task("ChooseBestFacilities", "feature")
def choose_facilities(call):
    import shapely
    goal = call.choice("goal", ("Allocate", "MinimizeImpedance", "MaximizeCoverage", "MaximizeCapacitatedCoverage", "PercentCoverage"), "Allocate")
    demand = call.layer("demandLocationsLayer", (0,))
    required, candidate = call.optional_layer("requiredFacilitiesLayer", (0,)), call.optional_layer("candidateFacilitiesLayer", (0,))
    if goal == "Allocate" and required is None:
        raise Refused("requiredFacilitiesLayer is required when goal is Allocate.")
    if goal != "Allocate" and candidate is None:
        raise Refused(f"candidateFacilitiesLayer is required when goal is {goal}.")
    if goal == "Allocate":
        candidate = None
    mode = mode_of(call, "travelMode", {"type": "AUTOMOBILE", "impedanceAttributeName": "TravelTime"})
    timed = mode is not None and mode["minutes"]
    unit = call.text("maxTravelRangeUnits", "Minutes" if timed else "Miles")
    table = MINUTES if timed else METRES
    if _unit(unit) not in table:
        raise Refused(f"maxTravelRangeUnits '{unit}' does not measure {'time' if timed else 'distance'}, which this travel mode does.")
    per = table[_unit(unit)]

    weight = (np.nan_to_num(demand.numbers(call.text("demandField"), "demandField")) if call.text("demandField")
              else np.full(len(demand), call.number("demand", 1.0, 0)))
    reach = (demand.numbers(call.text("maxTravelRangeField"), "maxTravelRangeField") if call.text("maxTravelRangeField")
             else np.full(len(demand), call.number("maxTravelRange", 2147483647.0, 0)))
    reach = np.where(np.isfinite(reach), reach, 2147483647.0) * per

    parts = [p for p in (required, candidate) if p is not None]
    places = np.vstack([p.points() for p in parts])
    must = len(required) if required is not None else 0
    capacity = np.concatenate([_capacity(call, p, "requiredFacilities" if p is required else "candidateFacilities") for p in parts])
    towards = call.choice("travelDirection", ("FacilityToDemand", "DemandToFacility"), "FacilityToDemand") == "DemandToFacility"
    if mode is None:
        import pyproj
        globe, spots = pyproj.Geod(ellps="WGS84"), demand.points()
        far = np.array([globe.inv(np.full(len(spots), p[0]), np.full(len(spots), p[1]), spots[:, 0], spots[:, 1])[2] for p in places])
        minutes = np.full_like(far, np.nan)
    elif towards:
        minutes, far = (t.T for t in matrix(call, mode, demand.points(), places))
    else:
        minutes, far = matrix(call, mode, places, demand.points())
    cost = np.where((minutes if timed else far) <= reach[None], minutes if timed else far, np.inf)

    count = call.whole("candidateCount", 1, 1)
    if must + (count if candidate is not None else 0) > 100:
        raise Refused("The required facilities and candidateCount together are at most 100.")
    share = call.number("percentDemandCoverage", 100.0, 0, 100)
    # Capacities hold for the two goals that allocate by them (the task's own words: maximize coverage *with capacity*).
    limited = goal in ("MaximizeCapacitatedCoverage", "Allocate")
    chosen, given = _choose(goal, cost, weight, capacity if limited else np.full(len(places), np.inf), must, count, share)

    shapes, rows, lines, line_rows, sums = [], [], [], [], {}
    spots = demand.points()
    total = f"Total_{'Minutes' if timed else 'Kilometers' if per != 1609.344 else 'Miles'}"
    size = 1.0 if timed else 1000.0 if per != 1609.344 else 1609.344
    for d in range(len(demand)):
        f = given[d]
        row = dict(demand.rows[d], DemandOID=demand.ids[d], Demand=float(weight[d]))
        row.update(FacilityOID=_facility(f, parts, must)[0] if f >= 0 else None, FacilityType=_facility(f, parts, must)[1] if f >= 0 else None,
                   Allocated="Yes" if f >= 0 else "No")
        row[total] = float(cost[f, d] / size) if f >= 0 else None
        shapes.append(demand.shapes[d])
        rows.append(row)
        if f >= 0:
            ends = [spots[d], places[f]] if towards else [places[f], spots[d]]
            lines.append(shapely.LineString(ends))
            line_rows.append({"DemandOID": demand.ids[d], "FacilityOID": row["FacilityOID"], "FacilityType": row["FacilityType"],
                              "Demand": float(weight[d]), total: row[total]})
            one = sums.setdefault(f, [0, 0.0, 0.0])
            one[0] += 1
            one[1] += float(weight[d])
            one[2] += float(weight[d] * cost[f, d] / size)
    call.features("allocatedDemandLocationsLayer", shapes, rows)
    call.features("allocationLinesLayer", lines, line_rows)
    shapes, rows = [], []
    for f in sorted(chosen):
        oid, kind = _facility(f, parts, must)
        layer, at = (parts[0], f) if f < len(parts[0]) else (parts[1], f - len(parts[0]))
        held = sums.get(f, [0, 0.0, 0.0])
        shapes.append(layer.shapes[at])
        rows.append(dict(layer.rows[at], FacilityOID=oid, FacilityType=kind, DemandCount=held[0], DemandWeight=held[1],
                         Capacity=float(capacity[f]) if np.isfinite(capacity[f]) else None, **{f"TotalWeighted_{total[6:]}": held[2]}))
    call.features("assignedFacilitiesLayer", shapes, rows)
    reached = float(weight[given >= 0].sum())
    whole = float(weight.sum())
    call.say(f"{len(chosen)} facilities serve {int((given >= 0).sum()):,} of {len(demand):,} demand locations, "
             f"{reached / whole * 100 if whole else 0:.1f}% of the demand.")
    if goal == "PercentCoverage" and whole and reached / whole * 100 < share - 1e-9:
        call.warn(f"All the candidates together reach {reached / whole * 100:.1f}% of the demand, less than the {share:g}% asked for.")


def _facility(at, parts, must):
    if at < len(parts[0]):
        return parts[0].ids[at], "Required" if must else "Candidate"
    return parts[1].ids[at - len(parts[0])], "Candidate"


def _capacity(call, layer, name):
    field = call.text(name + "CapacityField")
    if field:
        return np.nan_to_num(layer.numbers(field, name + "CapacityField"), nan=0.0)
    value = call.number(name + "Capacity", None, 0)
    return np.full(len(layer), np.inf if value is None or value >= 2147483647 else value)


def _allocate(chosen, cost, weight, capacity):
    """Which chosen facility serves each demand: its nearest with room, those with the most to lose going first."""
    chosen = np.array(sorted(chosen), int)
    if not len(chosen):
        return np.full(cost.shape[1], -1)
    part = cost[chosen]
    if np.all(~np.isfinite(capacity[chosen])):
        best = part.argmin(0)
        return np.where(np.isfinite(part.min(0)), chosen[best], -1)
    order = np.argsort(part, axis=0, kind="stable")
    ranked = np.take_along_axis(part, order, 0)
    second = ranked[1] if len(chosen) > 1 else np.full(cost.shape[1], np.inf)
    with np.errstate(invalid="ignore"):
        regret = np.where(np.isfinite(ranked[0]), np.nan_to_num(second - ranked[0], nan=0.0, posinf=1e30), -1)
    room, given = capacity[chosen].astype(float).copy(), np.full(cost.shape[1], -1)
    for d in np.lexsort((ranked[0], -regret)):
        for f in order[:, d]:
            if not np.isfinite(part[f, d]):
                break
            if weight[d] <= room[f] + 1e-9:
                room[f] -= weight[d]
                given[d] = chosen[f]
                break
    return given


def _choose(goal, cost, weight, capacity, must, count, share):
    """The facilities to use and what each demand is given."""
    fixed = list(range(must))
    others = list(range(must, len(cost)))
    if goal == "Allocate" or not others:
        return fixed, _allocate(fixed, cost, weight, capacity)

    def score(chosen):
        """Better is smaller: demand left out first — for every goal, since a place out of reach serves nobody — then travel."""
        given = _allocate(chosen, cost, weight, capacity)
        on = given >= 0
        travel = float((weight[on] * cost[given[on], np.nonzero(on)[0]]).sum())
        return round(float(weight[~on].sum()), 6), travel

    target = float(weight.sum()) * share / 100
    percent = goal == "PercentCoverage"
    limit = min(len(others), 100 - must) if percent else min(count, len(others))
    chosen, now = list(fixed), score(fixed)
    whole = float(weight.sum())
    while len(chosen) - must < limit:
        if percent and whole - now[0] >= target - 1e-6:
            break
        best = min(((score(chosen + [c]), c) for c in others if c not in chosen), default=None)
        if best is None or (percent and best[0][0] >= now[0]):
            break
        chosen.append(best[1])
        now = best[0]
    # Substitution: swap one chosen for one that is not while that improves the answer.
    for _ in range(50):
        best = None
        if (len(chosen) - must) * (len(others) - len(chosen) + must) * cost.shape[1] > 60_000_000:
            break
        for out in chosen[must:]:
            rest = [c for c in chosen if c != out]
            for new in others:
                if new not in chosen:
                    s = score(rest + [new])
                    if s[0] < now[0] - 1e-6 or (s[0] <= now[0] and s[1] < now[1] - 1e-6):
                        if best is None or s < best[0]:
                            best = (s, rest + [new])
        if best is None:
            break
        now, chosen = best[0], fixed + best[1][must:]
    if percent:
        for out in sorted(chosen[must:], key=lambda c: score([x for x in chosen if x != c])):
            rest = [c for c in chosen if c != out]
            if whole - score(rest)[0] >= target - 1e-6:
                chosen = rest
    return chosen, _allocate(chosen, cost, weight, capacity)


# ---- vehicles

@task("PlanRoutes", "feature")
def plan_routes(call):
    stops, starts = call.layer("stopsLayer", (0,)), call.layer("startLayer", (0,))
    mode = mode_of(call, "travelMode", {"type": "AUTOMOBILE", "impedanceAttributeName": "TravelTime"})
    if mode is None or not mode["minutes"]:
        raise Refused("PlanRoutes needs a travel mode that measures time.")
    vehicles = call.whole("routeCount", None, 1, 100)
    most = call.whole("maxStopsPerRoute", None, 1, 200)
    begin = call.number("routeStartTime")
    if vehicles is None or most is None or begin is None:
        raise Refused("routeCount, maxStopsPerRoute and routeStartTime are required.")
    if len(stops) > 400:
        raise Refused("PlanRoutes plans at most 400 stops at once.")
    service, longest = call.number("stopServiceTime", 0.0, 0), call.number("maxRouteTime", 525600.0, 0, 525600)
    back = call.flag("returnToStart", True)
    ends = starts if back else call.optional_layer("endLayer", (0,))
    if ends is None:
        raise Refused("endLayer is required when returnToStart is false.")
    names, first = _depots(call, starts, "startLayer", vehicles)
    if back:
        last = first
    else:
        ended, last = _depots(call, ends, "endLayer", vehicles)
        if len(starts) > 1 and len(ends) > 1:
            if set(ended) != set(names):
                raise Refused("startLayerRouteIDField and endLayerRouteIDField must name the same routes.")
            last = [last[ended.index(n)] for n in names]
        elif len(ends) > 1:
            names = ended

    n = len(stops)
    where = np.vstack([stops.points(), starts.points(), ends.points()])
    first, last = [n + i for i in first], [n + len(starts) + i for i in last]
    minutes, far = matrix(call, mode, where, where)
    # A stop no vehicle can reach and leave is not a stop to plan.
    lost = {}
    for s in range(n):
        if not any(np.isfinite(minutes[f, s]) and np.isfinite(minutes[s, e]) for f, e in zip(first, last)):
            lost[s] = "Not located", ""
    able = n - len(lost)
    tours, left = _plan(minutes, [s for s in range(n) if s not in lost], first, last, most, service, longest)
    for s in left:
        alone = min(minutes[f, s] + minutes[s, e] + service for f, e in zip(first, last))
        lost[s] = "Not Reached", "MaxRouteTime" if alone > longest else\
            "MaxStopsPerRoute" if vehicles * most < able else "MaxRouteTime"

    used = [v for v in range(vehicles) if tours[v]]
    chains = [[first[v], *tours[v], last[v]] for v in used]
    drawn = routes(call, mode, [[where[p] for p in chain] for chain in chains])
    shapes, rows, stop_shapes, stop_rows = [], [], [], []
    import shapely
    for v, chain, route in zip(used, chains, drawn):
        travel = float(sum(minutes[p, q] for p, q in zip(chain, chain[1:])))
        length = float(sum(far[p, q] for p, q in zip(chain, chain[1:])))
        serving = service * (len(chain) - 2)
        shapes.append(_line(route, [where[p] for p in chain]))
        row = {"RouteName": names[v], "StopCount": len(chain) - 2, "TotalTime": travel + serving, "TotalServiceTime": serving,
               "TotalTravelTime": travel, "TotalMiles": length / 1609.344, "TotalKilometers": length / 1000}
        finish = begin + (travel + serving) * 60000
        row.update(StartTime=_clock(begin), EndTime=_clock(finish), StartTimeUTC=_clock(begin), EndTimeUTC=_clock(finish))
        rows.append(row)
        clock = begin
        for k, p in enumerate(chain):
            leg = float(minutes[chain[k - 1], p]) if k else 0.0
            way = float(far[chain[k - 1], p]) if k else 0.0
            here = service if 0 < k < len(chain) - 1 else 0.0
            clock += leg * 60000
            source = stops.rows[p] if p < n else {}
            stop_shapes.append(shapely.Point(where[p]))
            stop_rows.append(dict(source, RouteName=names[v], Sequence=k + 1, ServiceTime=here, FromPrevTravelTime=leg,
                                  FromPrevDistance=way / 1609.344, FromPrevDistanceKilometers=way / 1000, ArriveTime=_clock(clock),
                                  DepartTime=_clock(clock + here * 60000), ArriveTimeUTC=_clock(clock),
                                  DepartTimeUTC=_clock(clock + here * 60000),
                                  StopType="Route start" if k == 0 else "Route end" if k == len(chain) - 1 else "Stop"))
            clock += here * 60000
    if not used:
        raise Refused("No stop could be visited within maxRouteTime and maxStopsPerRoute.")
    call.features("routesLayer", shapes, rows)
    call.features("assignedStopsLayer", stop_shapes, stop_rows)
    call.features("unassignedStopsLayer", [stops.shapes[s] for s in lost],
                  [dict(stops.rows[s], Status=status, ViolatedConstraint=why) for s, (status, why) in lost.items()])
    call.say(f"{len(used)} routes visit {n - len(lost):,} of {n:,} stops.")
    if call.flag("includeRouteLayers"):
        _route_layers(call, "routeLayers", [(names[v], r, [where[p] for p in c]) for v, c, r in zip(used, chains, drawn)], mode)


def _clock(milliseconds):
    return datetime.datetime.fromtimestamp(milliseconds / 1000, datetime.timezone.utc)


def _depots(call, layer, name, vehicles):
    """The routes' names and where each starts or ends."""
    if len(layer) == 1:
        return [f"Route{v + 1}" for v in range(vehicles)], [0] * vehicles
    if len(layer) != vehicles:
        raise Refused(f"{name} has {len(layer)} points; it has one, or one for each of the {vehicles} routes of routeCount.")
    field = call.text(name + "RouteIDField")
    if not field:
        raise Refused(f"{name}RouteIDField is required when {name} has more than one point.")
    found = _identified(layer, field, name + "RouteIDField")
    if len(found) != vehicles:
        raise Refused(f"{name}RouteIDField: every point needs a route's ID.")
    return [str(k) for k in found], list(found.values())


def _plan(minutes, stops, first, last, most, service, longest):
    """A tour for each vehicle, and the stops no tour could take."""
    tours = [[] for _ in first]

    def length(v, tour):
        chain = [first[v], *tour, last[v]]
        return sum(minutes[p, q] for p, q in zip(chain, chain[1:])) + service * len(tour)

    def cheapest(v, s):
        """The least time ``s`` adds to tour ``v`` and where; None when it does not fit."""
        tour = tours[v]
        if len(tour) >= most:
            return None
        chain = np.array([first[v], *tour, last[v]])
        added = minutes[chain[:-1], s] + minutes[s, chain[1:]] - minutes[chain[:-1], chain[1:]]
        if not tour:
            added = minutes[chain[:-1], s] + minutes[s, chain[1:]]
        at = int(np.argmin(added))
        if not np.isfinite(added[at]) or time[v] + added[at] + service > longest + 1e-9:
            return None
        return float(added[at]) + service, at

    left, time = list(stops), [0.0] * len(first)
    table = {(v, s): cheapest(v, s) for v in range(len(first)) for s in left}
    while left:
        # The stop with the most to lose if its best route is taken by another goes first.
        best = None
        for s in left:
            offers = sorted((table[v, s][0], v) for v in range(len(first)) if table[v, s])
            if not offers:
                continue
            regret = (offers[1][0] - offers[0][0]) if len(offers) > 1 else 1e9
            if best is None or (regret, -offers[0][0]) > best[0]:
                best = (regret, -offers[0][0]), s, offers[0][1]
        if best is None:
            break
        _, s, v = best
        tours[v].insert(table[v, s][1], s)
        time[v] = length(v, tours[v])
        left.remove(s)
        for o in left:
            table[v, o] = cheapest(v, o)

    def improve(v):
        """2-opt within one tour."""
        moved = True
        while moved:
            moved, now = False, length(v, tours[v])
            for i in range(len(tours[v]) - 1):
                for j in range(i + 1, len(tours[v])):
                    turned = tours[v][:i] + tours[v][i:j + 1][::-1] + tours[v][j + 1:]
                    new = length(v, turned)
                    if new < now - 1e-9:
                        tours[v], now, moved = turned, new, True
        time[v] = length(v, tours[v]) if tours[v] else 0.0

    for v in range(len(first)):
        improve(v)
    for _ in range(20):
        moved = False
        for v in range(len(first)):
            for s in list(tours[v]):
                rest = [x for x in tours[v] if x != s]
                saved = time[v] - (length(v, rest) if rest else 0.0)
                offers = [(o[0], w, o[1]) for w in range(len(first)) if w != v and (o := cheapest(w, s))]
                if offers and min(offers)[0] < saved - 1e-6:
                    _, w, at = min(offers)
                    tours[v] = rest
                    tours[w].insert(at, s)
                    improve(v)
                    improve(w)
                    moved = True
        for s in list(left):
            offers = [(o[0], w, o[1]) for w in range(len(first)) if (o := cheapest(w, s))]
            if offers:
                _, w, at = min(offers)
                tours[w].insert(at, s)
                time[w] = length(w, tours[w])
                left.remove(s)
                moved = True
        if not moved:
            break
    return tours, left


# ---- route layers

def _route_layers(call, name, found, mode):
    """Each route as a layer item of its own: its line and its stops, a feature collection (ArcGIS's Route Layer item)."""
    items = []
    for label, route, ends in found[:100]:
        if route is None:
            continue
        line = {"RouteName": label, "Total_Minutes": route["minutes"], "Total_Kilometers": route["metres"] / 1000}
        items.append((label, [("DirectionLines", "esriGeometryPolyline", [({"paths": [route["line"]]}, line)]),
                              ("Stops", "esriGeometryPoint", [({"x": float(p[0]), "y": float(p[1])}, {"Name": f"Stop {i + 1}", "Sequence": i + 1})
                                                              for i, p in enumerate(ends)])]))
    if len(found) > 100:
        call.warn("Only the first 100 routes became route layers.")
    _items(call, name, items)


def _items(call, name, items):
    os.makedirs(os.path.join(call.directory, "outputs"), exist_ok=True)
    sent = call.json("outputName") or {}
    about = sent.get("itemProperties", sent) if isinstance(sent, dict) else {}
    lead = about.get("title")
    for i, (label, layers) in enumerate(items):
        document = {"layers": [_collection(title, kind, features) for title, kind, features in layers]}
        file = f"outputs/{name}_{i}.json"
        with open(os.path.join(call.directory, file), "w", encoding="utf-8") as out:
            json.dump(document, out)
        call.files[f"{name}[{i}]"] = {"file": file, "type": "Feature Collection", "title": f"{lead}: {label}" if lead else label,
                                      "keywords": ["Route Layer"], "routeName": label, "snippet": about.get("snippet"),
                                      "tags": [t.strip() for t in str(about.get("tags") or "").split(",") if t.strip()] + [label]}


def _collection(title, kind, features):
    fields = {"OBJECTID": "esriFieldTypeOID"}
    for _, row in features:
        for key, value in row.items():
            if value is not None:
                fields.setdefault(key, "esriFieldTypeString" if isinstance(value, str) else "esriFieldTypeInteger" if isinstance(value, int)
                                  else "esriFieldTypeDouble")
    symbol = ({"type": "esriSLS", "style": "esriSLSSolid", "color": [0, 92, 230, 255], "width": 4} if kind.endswith("line")
              else {"type": "esriSMS", "style": "esriSMSCircle", "color": [255, 255, 255, 255], "size": 9,
                    "outline": {"color": [0, 92, 230, 255], "width": 2, "type": "esriSLS", "style": "esriSLSSolid"}})
    return {"layerDefinition": {"name": title, "geometryType": kind, "objectIdField": "OBJECTID", "type": "Feature Layer",
                                "fields": [{"name": k, "type": t, "alias": k} for k, t in fields.items()],
                                "drawingInfo": {"renderer": {"type": "simple", "symbol": symbol}}},
            "featureSet": {"geometryType": kind, "spatialReference": {"wkid": 4326},
                           "features": [{"geometry": g, "attributes": {"OBJECTID": i + 1, **{k: v for k, v in row.items() if k in fields}}}
                                        for i, (g, row) in enumerate(features)]}}


@task("CreateRouteLayers", "feature")
def create_route_layers(call):
    """Route layers from route data: a zipped file geodatabase with a class of direction lines and one of stops, each row
    naming its route."""
    import zipfile
    import pyogrio
    import shapely
    path, folder = call.file("routeData"), os.path.join(call.directory, "_route_data")
    if not zipfile.is_zipfile(path):
        raise Refused("routeData's item is not a zipped file geodatabase.")
    with zipfile.ZipFile(path) as pack:
        members = pack.infolist()
        if sum(m.file_size for m in members) > 2 << 30 or len(members) > 10_000:
            raise Refused("routeData's geodatabase is too large.")
        root = os.path.realpath(folder)
        for m in members:
            if not os.path.realpath(os.path.join(folder, m.filename)).startswith(root + os.sep):
                raise Refused("routeData's archive holds a path outside itself.")
        pack.extractall(folder)
    base = next((os.path.join(at, d) for at, dirs, _ in os.walk(folder) for d in dirs if d.lower().endswith(".gdb")), None)
    if base is None:
        raise Refused("routeData's item holds no file geodatabase.")
    classes = [str(row[0]) for row in pyogrio.list_layers(base)]
    found = {}
    for title, kind in (("DirectionLines", "esriGeometryPolyline"), ("Routes", "esriGeometryPolyline"), ("DirectionPoints", "esriGeometryPoint"),
                        ("Stops", "esriGeometryPoint")):
        known = next((c for c in classes if c.lower() == title.lower()), None)
        if known is None:
            continue
        info, _, wkb, columns = pyogrio.raw.read(base, layer=known)
        names = [str(f) for f in info["fields"]]
        key = next((names.index(f) for f in names if f.lower() == "routename"), None)
        if key is None and title == "Routes":
            key = next((names.index(f) for f in names if f.lower() == "name"), None)
        shapes = shapely.from_wkb(wkb)
        if info["crs"]:
            import pyproj
            from ._hosted import _moved
            shapes = _moved(shapes, pyproj.Transformer.from_crs(info["crs"], 4326, always_xy=True))
        for at, shape in enumerate(shapes):
            if shape is None or shape.is_empty:
                continue
            route = str(columns[key][at]) if key is not None else "Route"
            row = {n: _value(columns[c][at]) for c, n in enumerate(names)}
            geometry = ({"x": shape.centroid.x, "y": shape.centroid.y} if kind.endswith("Point")
                        else {"paths": [[[p[0], p[1]] for p in part.coords] for part in shapely.get_parts(shape)]})
            found.setdefault(route, {}).setdefault((title, kind), []).append((geometry, row))
    made = [(route, [(title, kind, features) for (title, kind), features in layers.items()]) for route, layers in found.items()
            if any(kind.endswith("line") for _, kind in layers)]
    if not made:
        raise Refused("routeData has no DirectionLines or Routes class whose rows name their route.")
    _items(call, "routeLayers", made)
    call.say(f"{len(made)} route layers were created.")


def _value(value):
    if value is None or (isinstance(value, (float, np.floating)) and not np.isfinite(value)):
        return None
    if isinstance(value, np.datetime64):
        return None if np.isnat(value) else str(value)
    return value.item() if isinstance(value, np.generic) else value
