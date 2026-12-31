"""Synthetic FLY-007 endpoint distances. Strictly observer-side, no geometry in frames."""
import argparse
from hashlib import sha256
from itertools import product
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_choice import D, event_examples, score_event
from intent_choice_audit import reference_event, version_digest

VALUES = (0, 3, 4, 5, 24, 25, 26, 100)


def classify(tower2, arch2):
    if any(type(d) is not int or d < 0 for d in (tower2, arch2)):
        raise ValueError("expected nonnegative integer squared distances")
    if tower2 <= 25 and arch2 <= 25:
        raise ValueError("overlapping choice zones")
    if tower2 <= 25:
        return "Tower", tower2 <= 4
    if arch2 <= 25:
        return "Arch", arch2 <= 4
    return None, False


def reconstruct(row):
    """Translate endpoints without inspecting the scoring convention or a target label."""
    if (not isinstance(row, dict) or set(row) !=
            {"Case", "Rule", "Cue", "DeliveryTick", "EndStep", "Reason", "Distances"}):
        raise ValueError("wrong distance record fields")
    event = row.copy()
    readings = event.pop("Distances")
    event["Steps"] = None
    end = row["EndStep"]
    if type(end) is not int or not 0 <= end <= D:
        raise ValueError("invalid endpoint for distance evidence")
    if readings is not None:
        if not isinstance(readings, list) or len(readings) != end+1:
            raise ValueError("truncated or extended distance history")
        steps = []
        for t, p in enumerate(readings):
            if (not isinstance(p, dict) or set(p) != {"Step", "Tower2", "Arch2"}
                    or type(p["Step"]) is not int or p["Step"] != t):
                raise ValueError(f"wrong distance record at {t}")
            zone, arrived = classify(p["Tower2"], p["Arch2"])
            if t == 0 and zone is not None:
                raise ValueError("start must be outside both zones")
            steps.append(dict(Step=t, Zone=zone, Arrived=arrived))
        event["Steps"] = steps
    return event


def examples():
    rows = []
    for case, end, changes in (
        ("AtCutoff", 12, {12: (25, 100)}),
        ("WrongFirst", 12, {6: (100, 25), 12: (4, 100)}),
        ("NoChoice", 12, {12: (26, 100)}),
        ("Interrupted", 8, {6: (24, 100)}),
    ):
        distances = []
        for t in range(end+1):
            a, b = changes.get(t, (100, 100))
            distances.append(dict(Step=t, Tower2=a, Arch2=b))
        rows.append(dict(Case=case, Rule="ATower", Cue=[1, 0], DeliveryTick=0, EndStep=end,
                         Reason="Normal" if end == 12 else "Takeover", Distances=distances))
    return rows


def reference(history, target):
    """Use disjoint hand sets and the earliest matching index, not the zone classifier."""
    inside = {0, 3, 4, 5, 24, 25}
    reached = {0, 3, 4}
    choices = [(t, i) for t, pair in enumerate(history, 10) for i in (0, 1) if pair[i] in inside]
    step, first = min(choices, default=(None, None))
    arrival = min((t for t, pair in enumerate(history, 10) if pair[target] in reached), default=None)
    return (None if first is None else ("Tower", "Arch")[first], step, first == target,
            arrival is not None, arrival)


def sweep(measure):
    # Get the input domain from hand labels, independently of the classifier under test.
    valid = [(a, b) for a, b in product(VALUES, repeat=2) if a in (26, 100) or b in (26, 100)]
    counts = {name: dict(Success=0, Arrived=0, Unchosen=0, WrongThenArrived=0,
                         FirstCorrectByStep=[0]*3, ArrivalByStep=[0]*3) for name in ("Tower", "Arch")}
    digest = sha256()
    for history in product(valid, repeat=3):
        if measure:
            points = [dict(Step=t, Tower2=100, Arch2=100) for t in range(10)]
            points.extend(dict(Step=t, Tower2=a, Arch2=b) for t, (a, b) in enumerate(history, 10))
            event = reconstruct(dict(Case="Probe", Rule="ATower", Cue=[1, 0], DeliveryTick=0, EndStep=12,
                                     Reason="Normal", Distances=points))
        for i, name in enumerate(("Tower", "Arch")):
            expected = reference(history, i)
            row = expected
            if measure:
                s = score_event(dict(event, Cue=[1-i, i]))
                row = (s["First"], s["FirstStep"], s["Success"], s["Arrived"], s["ArrivalStep"])
                if row != expected or s["Target"] != name:
                    raise ValueError(f"observer mismatch for {history}, target {name}")
            first, step, success, arrived, arrival = row
            c = counts[name]
            c["Success"] += success
            c["Arrived"] += arrived
            c["Unchosen"] += first is None
            c["WrongThenArrived"] += not success and arrived
            if success:
                c["FirstCorrectByStep"][step-10] += 1
            if arrived:
                c["ArrivalByStep"][arrival-10] += 1
            digest.update((canonical([history, name, row])+"\n").encode())
    return dict(Histories=len(valid)**3, Targets=counts, ResultsSHA256=digest.hexdigest())


def build(measure):
    cases = []
    for raw, expected in zip(examples(), event_examples(), strict=True):
        event = reconstruct(raw) if measure else expected
        result = score_event(event) if measure else reference_event(expected)
        if canonical(event) != canonical(expected) or canonical(result) != canonical(reference_event(expected)):
            raise ValueError(f"wrong reconstructed event for {raw['Case']}")
        cases.append(dict(Input=raw, Event=event, Result=result))
    return dict(Format="FLY-007/zones-v1", ScriptSHA256=sha256(Path(__file__).read_bytes()).hexdigest(),
                ChoiceVersionSHA256=version_digest(), Examples=cases, **sweep(measure))


def report():
    return build(True)


def verify(raw):
    actual = json.loads(raw, object_pairs_hook=unique_keys)
    if canonical(actual) != canonical(build(False)):
        raise ValueError("zone report mismatch")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true", help="check against hand sets and the original events")
    args = parser.parse_args()
    if args.verify:
        verify(args.output.read_bytes())
        print("PASS FLY-007 zone verification")
    else:
        print("PASS FLY-007 synthetic zones", save(report(), args.output))
