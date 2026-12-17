"""Compare two AF-05 observer tracks at their budget and last common physical tick."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_grid import number, score

MATCH = ("Initial", "Environment", "RandomStream", "Grid", "Hz", "BudgetSteps")
ENDS = ("Complete", "Contact", "Boundary", "Takeover", "Fault", "Exit", "Missing")
METRICS = ("Steps", "Seconds", "OutsideSeconds", "DistanceMeters", "Covered", "Coverage",
           "NewCells", "NewPerKm", "Crossings", "Revisits", "RevisitFraction")


def validate(track):
    for name in ("Pilot", "Environment", "RandomStream"):
        if not isinstance(track.get(name), str) or not track[name].strip():
            raise ValueError("invalid " + name)
    for name in ("BudgetSteps", "Hz"):
        if type(track.get(name)) is not int or track[name] <= 0:
            raise ValueError("invalid " + name)
    initial = track.get("Initial")
    if not isinstance(initial, dict) or not {"X", "Z"} <= initial.keys():
        raise ValueError("invalid Initial")
    start = tuple(number(initial[k]) for k in ("X", "Z"))
    end, frames = track["End"], track["Frames"]
    if end not in ENDS or not isinstance(frames, list):
        raise ValueError("invalid termination or frames")
    if end == "Missing":
        if frames:
            raise ValueError("missing evidence cannot have frames")
        return
    steps = len(frames)-1
    if steps < 0 or steps > track["BudgetSteps"] or (end == "Complete" and steps != track["BudgetSteps"]):
        raise ValueError("invalid flight horizon")
    if tuple(map(number, frames[0][1:])) != start:
        raise ValueError("incorrect initial position")


def differences(left, right):
    if left is None or right is None:
        return None
    return {k: right[k]-left[k] if right[k] is not None and left[k] is not None else None for k in METRICS}


def compare(left, right):
    for track in (left, right):
        validate(track)
    for name in MATCH:
        # Do not accept boolean/numeric aliases or a different initial state with the same position.
        if json.dumps(left[name], sort_keys=True, allow_nan=False) != json.dumps(right[name], sort_keys=True, allow_nan=False):
            raise ValueError("mismatched " + name)
    a, b = (score(t) if t["End"] != "Missing" else None for t in (left, right))
    common = None
    if a is not None and b is not None:
        tick = min(a["Steps"], b["Steps"])

        def prefix(track, result):
            if tick == result["Steps"]:
                return result
            return score(dict(track, End="Prefix", Frames=track["Frames"][:tick+1]))

        x, y = prefix(left, a), prefix(right, b)
        common = dict(Tick=tick, Left=x, Right=y, Delta=differences(x, y))

    # Early stops keep the actual last score at the budget. Never append synthetic frames.
    return dict(Format="FLY-003/af-05-pair-v1", Conditions={k: left[k] for k in MATCH},
                LeftPilot=left["Pilot"], RightPilot=right["Pilot"], LeftEnd=left["End"], RightEnd=right["End"],
                Budget=dict(Left=a, Right=b, Delta=differences(a, b)), Common=common)


def save(left, right, output):
    a, b = left.read_bytes(), right.read_bytes()
    report = compare(json.loads(a), json.loads(b))
    report["SourceSHA256"] = dict(Left=sha256(a).hexdigest(), Right=sha256(b).hexdigest())
    raw = (json.dumps(report, indent=2, allow_nan=False)+"\n").encode()
    with output.open("xb") as stream:
        stream.write(raw)
    print("PASS", report["LeftEnd"], report["RightEnd"], sha256(raw).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("left", "right", "output"):
        parser.add_argument(key, type=Path)
    args = parser.parse_args()
    save(args.left, args.right, args.output)
