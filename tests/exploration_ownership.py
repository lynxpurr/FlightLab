"""AF-05 synthetic command attribution. No flight data or pilot interface."""
import argparse
from hashlib import sha256
from itertools import chain
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from exploration_layers import AXES


def examples(sign=1):
    """The applied suffixes are transcribed separately from the event log."""
    b = sign * .25
    cases = [
        ("Accepted", True, None, 12, "BBBBBB", b),
        ("Rejected", False, None, 12, "AAAAAA", b),
        ("Pending", True, None, 6, "", b),
        ("OneStep", True, None, 7, "B", b),
        ("Immediate", True, (6, b), 12, "MMMMMM", b),
        ("Same", True, (8, b), 12, "BBMMMM", b),
        ("Opposite", True, (8, -b), 12, "BBMMMM", -b),
    ]
    rows = []
    for name, accepted, manual, end, suffix, m in cases:
        events = []
        for window, command, value, ok in ((0, "A", 0, True), (1, "B", b, accepted)):
            fields = dict(Tick=6*window, Window=window, Axis="Yaw", Id=command, Value=value)
            events.append(dict(Kind="Ready", **fields))
            events.append(dict(Kind="Submit", **fields, Accepted=ok))
        if manual:
            events.append(dict(Kind="Takeover", Tick=manual[0], Axis="Yaw", Id="M", Value=manual[1]))
        events.append(dict(Kind="End", Tick=end))
        applied = []
        for step, label in enumerate("AAAAAA"+suffix, 1):
            axes = {k: dict(Source="Fixed", Id=k, Value=0) for k in ("Pitch", "Roll", "Thrust")}
            axes["Yaw"] = dict(Source="Manual" if label == "M" else "External", Id=label,
                               Value={"A": 0, "B": b, "M": m}[label])
            applied.append(dict(Step=step, Axes=axes))
        rows.append(dict(Case=name, Events=events, Applied=applied))
    return rows


def validate_events(events):
    if not isinstance(events, list) or not events or not all(isinstance(e, dict) for e in events):
        raise ValueError("missing event history")
    kinds = [e.get("Kind") for e in events]
    decision = ["Ready", "Submit"] if "Submit" in kinds else ["Ready"]
    if kinds != decision*2 + (["Takeover"] if "Takeover" in kinds else []) + ["End"]:
        raise ValueError("missing, extra or out-of-order event")
    end = events[-1].get("Tick")
    if type(end) is not int or not 6 <= end <= 12 or set(events[-1]) != {"Kind", "Tick"}:
        raise ValueError("invalid cutoff")
    ready, submits = [], []
    manual = None
    for e in events[:-1]:
        t, value = e.get("Tick"), e.get("Value")
        if type(t) is not int or e.get("Axis") != "Yaw" or type(value) not in (int, float):
            raise ValueError("invalid time, axis or value")
        if e["Kind"] == "Takeover":
            if (set(e) != {"Kind", "Tick", "Axis", "Id", "Value"} or e["Id"] != "M"
                    or not 6 <= t <= end or abs(value) != .25):
                raise ValueError("invalid takeover")
            manual = e
        elif e["Kind"] == "Ready":
            w = len(ready)
            if (set(e) != {"Kind", "Tick", "Window", "Axis", "Id", "Value"}
                    or type(e["Window"]) is not int or e["Window"] != w or t != 6*w
                    or e["Id"] != "AB"[w] or abs(value) != w*.25):
                raise ValueError("wrong decision")
            ready.append(e)
        else:
            ok = e.get("Accepted")
            if (type(ok) is not bool or (not submits and not ok)
                    or canonical(e) != canonical(dict(ready[-1], Kind="Submit", Accepted=ok))):
                raise ValueError("wrong submission")
            submits.append(e)
    return end, submits, manual, ready


def replay(events, until=None):
    """Consume in order. A change at tick t cannot affect step t."""
    steps = []
    axes = {k: dict(Source="Fixed", Id=k, Value=0) for k in AXES if k != "Yaw"}
    if until is not None:
        if type(until) is not int or not 0 <= until <= 12:
            raise ValueError("invalid prefix")
        events = chain(events, (dict(Kind="End", Tick=until),))
    for event in events:
        stop = event["Tick"] if until is None else min(until, event["Tick"])
        if len(steps) < stop and "Yaw" not in axes:
            raise ValueError("no accepted initial command")
        while len(steps) < stop:
            steps.append(dict(Step=len(steps)+1, Axes=axes.copy()))
        if event["Kind"] == "End" or len(steps) == until:
            break
        if event["Kind"] == "Submit" and event["Accepted"]:
            axes["Yaw"] = dict(Source="External", Id=event["Id"], Value=event["Value"])
        elif event["Kind"] == "Takeover":
            axes["Yaw"] = dict(Source="Manual", Id=event["Id"], Value=event["Value"])
    return steps


def interval_check(steps, end, submits, manual, ready):
    """Partition (0, end] at acceptance and takeover, independently of replay."""
    last = end if manual is None else manual["Tick"]
    # With no submission layer, check consistency with either possible history.
    # Never assign a submission result or an attributed count from those steps.
    outcomes = [submits[1]["Accepted"]] if submits else [True, False]
    for accepted in outcomes:
        split = 6 if accepted else last
        spans = [(0, split, "External", "A", 0), (split, last, "External", "B", ready[1]["Value"])]
        if manual:
            spans.append((last, end, "Manual", "M", manual["Value"]))
        expected = []
        for start, stop, source, label, value in spans:
            for t in range(start+1, stop+1):
                axes = {k: dict(Source="Fixed", Id=k, Value=0) for k in ("Pitch", "Roll", "Thrust")}
                axes["Yaw"] = dict(Source=source, Id=label, Value=value)
                expected.append(dict(Step=t, Axes=axes))
        if canonical(expected) == canonical(steps):
            return last-split if submits else None
    raise ValueError("applied record disagrees with command intervals")


def check(row):
    if not isinstance(row, dict) or "Applied" not in row:
        raise ValueError("missing applied field")
    end, submits, manual, ready = validate_events(row.get("Events"))
    steps = row["Applied"]
    accepted = {e["Id"]: e["Accepted"] for e in submits} if submits else None
    count = None
    if steps is not None:
        if not isinstance(steps, list) or len(steps) != end:
            raise ValueError("wrong number of applied steps")
        if submits and canonical(replay(row["Events"])) != canonical(steps):
            raise ValueError("applied record disagrees with replay")
        count = interval_check(steps, end, submits, manual, ready)
        if submits and count != sum(s["Axes"]["Yaw"]["Id"] == "B" for s in steps):
            raise ValueError("wrong B duration")
    return dict(EndStep=end, Accepted=accepted, BSteps=count)


def differences(left, right, fields):
    result = {}
    for axis in AXES:
        changed = [a["Step"] for a, b in zip(left, right)
                   if any(a["Axes"][axis][k] != b["Axes"][axis][k] for k in fields)]
        result[axis] = dict(FirstStep=changed[0] if changed else None, DifferentSteps=len(changed))
    return result


def compare(reference, row):
    baseline, result = check(reference), check(row)
    result.update(ComparedSteps=None, Ownership=None, Values=None)
    left, right = reference["Applied"], row["Applied"]
    if left is not None and right is not None:
        result["ComparedSteps"] = min(len(left), len(right))
        result["Values"] = differences(left, right, ("Value",))
        if baseline["Accepted"] and result["Accepted"]:
            result["Ownership"] = differences(left, right, ("Source", "Id"))
    return result


def report():
    rows = examples()
    return dict(Format="FLY-003/af-05-ownership-v1", InputSHA256=sha256(canonical(rows).encode()).hexdigest(),
                Reference=rows[0]["Case"], Cases=[dict(**r, Result=compare(rows[0], r)) for r in rows])


def verify(raw):
    if canonical(json.loads(raw, object_pairs_hook=unique_keys)) != canonical(report()):
        raise ValueError("ownership report mismatch")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true", help="check an existing report without writing")
    args = parser.parse_args()
    if args.verify:
        verify(args.output.read_bytes())
        print("PASS AF-05 ownership verification")
    else:
        print("PASS AF-05 ownership", save(report(), args.output))
