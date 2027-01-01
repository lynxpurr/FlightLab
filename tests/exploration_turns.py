"""Post-hoc AF-05 check of fixed-direction commands and observed bank between turn onsets."""
import argparse
from collections import Counter
import json
from pathlib import Path

from exploration_baseline_audit import PLAN, digest, journal, require


def fixed(window, first):
    # Expand the registered time table independently of the recorded bank and random stream.
    phase = window % 100
    if window < 100 or phase >= 40:
        return (0, 0)
    return ((1 if phase < 20 else -1)*first/8, first/4)


def response(decisions, start):
    direction = decisions[start]["Command"]["Yaw"]*4
    require(direction in (-1, 1), "turn direction")
    samples = [d["Bank"]*direction for d in decisions[start:start+101]]
    first_positive = next((i for i, bank in enumerate(samples) if bank > 0), None)
    reversal = None if first_positive is None else next(
        (i for i in range(first_positive+1, len(samples)) if samples[i] < 0), None)
    following = start+100
    next_sign = None if following >= len(decisions) else decisions[following]["Command"]["Yaw"]*4
    require(next_sign in (None, -1, 1), "subsequent direction")

    def value(index):
        return samples[index] if index < len(samples) else None

    return dict(Start=start, Direction=int(direction), Bank20=value(20), Bank40=value(40), Bank100=value(100),
                FirstPositive=first_positive, FirstNegativeAfterPositive=reversal,
                NextDirection=next_sign, Changed=None if next_sign is None else next_sign != direction)


def analyze(record):
    decisions, frames = record["Decisions"], record["Frames"]
    if record["Trial"]["Pilot"] == "Zero":
        return dict(Status="Zero")
    if len(decisions) <= 100:
        return dict(Status="BeforeTurn")
    segments = [response(decisions, w) for w in range(100, len(decisions), 100)]
    first = segments[0]["Direction"]

    def different(axes, window):
        return (axes["Roll"], axes["Yaw"]) != fixed(window, first)

    changed = [w for w, d in enumerate(decisions) if different(d["Command"], w)]
    applied = [t for t, frame in enumerate(frames[1:], 1)
               if different(frame["State"]["Applied"], (t-1)//6)]
    require(bool(changed) == bool(applied) and (not changed or applied[0] == changed[0]*6+1),
            "first fixed command and application")
    return dict(Status="Diverged" if changed else "Matched", FirstDirection=first,
                FirstWindow=changed[0] if changed else None, DifferentWindows=len(changed),
                FirstStep=applied[0] if applied else None, DifferentSteps=len(applied), Segments=segments)


def audit(folder, original):
    prior = json.loads(original.read_bytes())
    raw = (folder / "summary.json").read_bytes()
    require(prior["Format"] == "FLY-003/af-05-baseline-audit-v1" and prior["Plan"] == PLAN and
            prior["SummarySHA256"] == digest(raw), "baseline identity")
    rows = []
    for (record, _, info), expected in zip(journal(folder, json.loads(raw)), prior["Flights"], strict=True):
        require(info == expected, "baseline flight")
        rows.append(dict(Trial=info["Trial"], Windows=info["Windows"], Steps=info["Steps"], **analyze(record)))
    return dict(Format="FLY-003/af-05-turns-v1", Plan=PLAN, SummarySHA256=digest(raw),
                Outcomes=Counter(row["Status"] for row in rows), Flights=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("batch", "baseline", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    report = audit(args.batch, args.baseline)
    data = (json.dumps(report, indent=2, allow_nan=False)+"\n").encode()
    with args.output.open("xb") as stream:
        stream.write(data)
    print("PASS", report["Outcomes"], digest(data))
