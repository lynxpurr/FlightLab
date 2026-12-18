"""FLY-007 §12.4.20. Finite alternative readings for the observer, never pilot inputs."""
from collections import Counter
from itertools import product
from math import prod

from intent_choice import score_event
from intent_crossings import contacts
from intent_design import fields, identifier
from intent_separation import compatible


METRICS = ("First", "FirstStep", "Success", "Arrived", "ArrivalStep")


def _domain(values, pairs=False):
    if type(values) is not list or not values:
        raise ValueError("expected a nonempty reading set")
    if pairs:
        if any(type(pair) is not list or len(pair) != 2 for pair in values):
            raise ValueError("expected paired tower and arch readings")
        values = [tuple(pair) for pair in values]
    scalars = (v for pair in values for v in pair) if pairs else values
    if any(type(v) is not int or v < 0 for v in scalars) or len(set(values)) != len(values):
        raise ValueError("duplicate or invalid squared reading")
    return sorted(values)


def _steps(rows, times, key, decode):
    if type(rows) is not list or len(rows) != len(times):
        raise ValueError(f"{key}: missing or extra steps")
    result = []
    for t, point in zip(times, rows, strict=True):
        fields(point, ("Step", key), key)
        if type(point["Step"]) is not int or point["Step"] != t:
            raise ValueError(f"{key}: invalid step at {t}")
        result.append(decode(point[key]))
    return result


def parse(row, *, decode_reports=None):
    fields(row, ("Case", "Rule", "Cue", "EndStep", "Reason", "Readings"), "precision evidence")
    identifier(row["Case"])
    end = row["EndStep"]
    # Use the original intention and validate termination, including for missing readings.
    meta = score_event(dict(Rule=row["Rule"], Cue=row["Cue"], DeliveryTick=0,
                            Reason=row["Reason"], EndStep=end, Steps=None))
    data = row["Readings"]
    if data is None:
        return meta["Target"], None
    fields(data, ("Separation2", "Distances", "Segments"), "observer readings")
    points = _steps(data["Distances"], range(end+1), "Pairs", lambda values: _domain(values, pairs=True))
    key, decode = ("Length2", _domain) if decode_reports is None else ("Reports", decode_reports)
    lengths = _steps(data["Segments"], range(1, end+1), key, decode)
    return meta["Target"], (_domain(data["Separation2"]), points, lengths)


def _advance(history, hits, step):
    first, selected, tower, arch = history
    for name, _, reached in hits:
        if first == "Unchosen":
            first, selected = name, step
        if reached is not None:
            if name == "Tower" and tower is None:
                tower = step
            if name == "Arch" and arch is None:
                arch = step
    return first, selected, tower, arch


def histories(separations, points, lengths):
    """Retain one common S and a single copy of the shared endpoint per path."""
    empty = ("Unchosen", None, None, None)
    states = Counter((s, p, empty) for s, p in product(separations, points[0])
                     if min(p) > 25 and compatible(p, p, 0, s))
    for step, choices in enumerate(lengths, 1):
        following = Counter()
        edges = {}
        for (s, start, history), count in states.items():
            if (s, start) not in edges:
                edges[s, start] = [(stop, contacts(start, stop, length))
                                   for stop, length in product(points[step], choices)
                                   if compatible(start, stop, length, s)]
            for stop, hits in edges[s, start]:
                following[s, stop, _advance(history, hits, step)] += count
        states = following
    return states


def review(row):
    goal, domains = parse(row)
    return summarize(goal, row["Reason"], domains)


def summarize(goal, reason, domains):
    if domains is None:
        return dict(Status="Missing", Total=None, Compatible=None, Excluded=None,
                    Consensus=None, Uncertain=None, Outcomes=[])
    separations, points, lengths = domains
    total = len(separations) * prod(map(len, points)) * prod(map(len, lengths))
    counts = Counter()
    for (_, _, history), count in histories(*domains).items():
        first, step, tower, arch = history
        arrival = {"Tower": tower, "Arch": arch, None: None}[goal]
        success = None if goal is None else first == goal and reason == "Normal"
        arrived = None if goal is None else arrival is not None
        counts[first, step, success, arrived, arrival] += count
    valid = counts.total()
    status = "Contradiction" if not valid else "All" if valid == total else "Partial"
    outcomes = [dict(zip(METRICS, key, strict=True), Count=counts[key]) for key in sorted(counts, key=str)]
    consensus, uncertain = None, None
    if outcomes:
        consensus, uncertain = {}, []
        for field in METRICS:
            values = {o[field] for o in outcomes}
            if len(values) > 1:
                uncertain.append(field)
                consensus[field] = None
            else:
                consensus[field] = values.pop()
    return dict(Status=status, Total=total, Compatible=valid, Excluded=total-valid,
                Consensus=consensus, Uncertain=uncertain, Outcomes=outcomes)
