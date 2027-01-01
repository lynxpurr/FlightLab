"""FLY-007 §12.4.17. Split the same hand segment, then truncate at completed steps."""
import argparse
from fractions import Fraction
from itertools import product
from pathlib import Path

from exploration_drive_audit import canonical
import intent_crossings as crossing
from intent_design import read_design
import intent_evidence as evidence


# Distances at start, midpoint and end, then whole-step displacement squared.
CASES = {
    "Tangent": ((100, 400), (25, 325), (100, 400), 300),
    "Through": ((100, 400), (0, 300), (100, 400), 400),
    "TowerFirst": ((100, 900), (100, 100), (900, 100), 1600),
    "ArchFirst": ((900, 100), (100, 100), (100, 900), 1600),
}
# Independent times on the original segment. Never inferred from the scored endpoints.
TIMES = {
    "Tangent": ("Tower", "1/2", {}),
    "Through": ("Tower", "1/4", {"Tower": "2/5"}),
    "TowerFirst": ("Tower", "1/8", {"Tower": "1/5", "Arch": "7/10"}),
    "ArchFirst": ("Arch", "1/8", {"Arch": "1/5", "Tower": "7/10"}),
}


def record(name, split, end):
    start, middle, stop, length = CASES[name]
    points, segments = [], []
    for step in range(end+1):
        moving = step == 7 or (split and step == 6)
        pair = stop if step >= 7 else middle if moving else start
        points.append(dict(Step=step, Tower2=pair[0], Arch2=pair[1]))
        if step:
            displacement = (length//4 if split else length) if moving else 0
            segments.append(dict(Step=step, Length2=displacement))
    return dict(Case=name, Rule="ATower", Cue=[1, 0], DeliveryTick=0, EndStep=end,
                Reason="Normal" if end == 12 else "Takeover", Distances=points, Segments=segments)


def _time(step, at, split):
    """Require the first containing step, then convert local progress to whole progress."""
    if step is None and at is None:
        return None
    if type(step) is not int or step not in ((6, 7) if split else (7,)) or type(at) is not str:
        raise ValueError("unexpected step or missing progress")
    u = Fraction(at)
    if not 0 < u <= 1 or str(u) != at:
        raise ValueError("invalid or repeated boundary time")
    return str((step-6+u)/2 if split else u)


def _check_row(row, split, goal):
    result = crossing.review(row)["Segment"]
    observed = dict(result)
    for key in ("First", "Arrival"):
        observed[key+"At"] = _time(observed.pop(key+"Step"), observed[key+"At"], split)

    name, end = row["Case"], row["EndStep"]
    first, choice, arrivals = TIMES[name]
    arrival = arrivals.get(goal)
    if end == 5:
        first = choice = arrival = None
    elif end == 6 and goal != first:
        arrival = None
    expected = dict(Target=goal, Reason=row["Reason"], Complete=True, First=first, FirstAt=choice,
                    ArrivalAt=arrival, Success=None if goal is None else first == goal and end == 12,
                    Arrived=None if goal is None else arrival is not None)
    if canonical(observed) != canonical(expected):
        raise ValueError(f"{name}, split={split}, end={end}, goal={goal}: {observed} != {expected}")
    return result


def check():
    totals = dict(Checks=0, Planned=0, Free=0, Success=0, Arrived=0, InterruptedAfterArrival=0)
    versions = ((False, 12), (True, 12), (True, 5), (True, 6), (True, 7))
    for name, (split, end) in product(CASES, versions):
        base = record(name, split, end)
        for rule, goals in (("ATower", ("Tower", "Arch", None)), ("AArch", ("Arch", "Tower", None))):
            for cue, goal in zip(([1, 0], [0, 1], [0, 0]), goals, strict=True):
                result = _check_row(dict(base, Rule=rule, Cue=cue), split, goal)
                totals["Checks"] += 1
                totals["Free" if goal is None else "Planned"] += 1
                totals["Success"] += result["Success"] is True
                totals["Arrived"] += result["Arrived"] is True
                totals["InterruptedAfterArrival"] += end < 12 and result["Arrived"] is True
    if totals != dict(Checks=120, Planned=80, Free=40, Success=16, Arrived=36, InterruptedAfterArrival=16):
        raise ValueError("split-step totals disagree with the hand examples")
    return totals


def compare(batch, audit):
    """Compare only the validated synchronous snapshot. Never fill in a segment."""
    counts = dict(Records=0, EndpointComplete=0, Tasks=0, Known=0, FreeRecorded=0,
                  SegmentComplete=0, Success=0, Arrived=0)
    for item in batch["Rows"]:
        slot, old = item["Slot"], item["Record"]
        counts["Tasks"] += slot["Mode"] != "Free"
        if old is None:
            continue
        name = evidence.case_name(slot)
        intended, _ = evidence.instruction(slot)
        result = crossing.review(dict(Case=name, Rule=slot["Rule"], Cue=intended, DeliveryTick=0,
                                      EndStep=old["EndStep"], Reason=old["Reason"],
                                      Distances=old["Distances"], Segments=None))
        direct = evidence.from_distances(slot, old)
        saved = {key: audit["Results"][name][key] for key in direct}
        if canonical(result["Endpoint"]) != canonical(direct) or canonical(direct) != canonical(saved):
            raise ValueError(f"{name}: endpoint result changed")
        missing = dict(Target=direct["Target"], Reason=old["Reason"], Complete=False,
                       First=None, FirstStep=None, FirstAt=None, Success=None, Arrived=None,
                       ArrivalStep=None, ArrivalAt=None)
        if canonical(result["Segment"]) != canonical(missing):
            raise ValueError(f"{name}: inferred a segment result without a displacement")
        counts["Records"] += 1
        counts["EndpointComplete"] += direct["Complete"]
        counts["Known"] += direct["Complete"] and direct["Target"] is not None
        counts["FreeRecorded"] += direct["Target"] is None
        counts["SegmentComplete"] += result["Segment"]["Complete"]
        counts["Success"] += direct["Success"] is True
        counts["Arrived"] += direct["Arrived"] is True
    if counts != dict(Records=12, EndpointComplete=11, Tasks=720, Known=9,
                      FreeRecorded=2, SegmentComplete=0, Success=3, Arrived=4):
        raise ValueError("unexpected synchronous evidence counts")
    return counts


def check_saved(directory):
    return compare(*evidence.verified_inputs(directory, read_design(), evidence.example()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved synchronous evidence directory")
    args = parser.parse_args()
    print("PASS FLY-007 synthetic split steps", check(), check_saved(args.directory))
