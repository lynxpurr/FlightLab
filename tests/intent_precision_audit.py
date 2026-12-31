"""FLY-007 §12.4.20. Independent checks of finite observer evidence."""
import argparse
from collections import Counter
from hashlib import sha256
from itertools import combinations, product
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_crossing_audit import reference
import intent_precision as precision
from intent_separation import projected


def probe(name, lengths, end=12):
    points = [dict(Step=t, Pairs=[[100, 400]]) for t in range(end+1)]
    spans = [dict(Step=t, Length2=lengths if t == end else [0]) for t in range(1, end+1)]
    return dict(Case=name, Rule="ATower", Cue=[1, 0], EndStep=end,
                Reason="Normal" if end == 12 else "Takeover",
                Readings=dict(Separation2=[300], Distances=points, Segments=spans))


def examples():
    for name, lengths in (("Outside", [298, 299]), ("Choice", [299, 300]), ("Inside", [300, 301]),
                          ("Arrival", [383, 384]), ("Reached", [384, 385]), ("Filtered", [399, 400, 401]),
                          ("Conflict", [401, 402])):
        yield probe(name, lengths)
    yield dict(probe("Missing", [0]), Readings=None)
    yield probe("Takeover", [383, 384], 8)
    yield dict(probe("Free", [299, 300]), Cue=[0, 0])
    yield dict(probe("Other", [299, 300]), Rule="AArch")
    row = probe("Joint", [0], 2)
    for point in row["Readings"]["Distances"]:
        point["Pairs"].append([400, 100])
    for step in row["Readings"]["Segments"]:
        step["Length2"] = [0, 300, 400]
    row["Readings"]["Separation2"] = [299, 300, 900]
    yield row


def _summary(total, counts):
    rows = []
    for key in sorted(counts, key=str):
        obj, first, success, arrived, arrival = key
        rows.append(dict(First=obj, FirstStep=first, Success=success, Arrived=arrived,
                         ArrivalStep=arrival, Count=counts[key]))
    valid = sum(counts.values())
    known = uncertain = None
    if rows:
        known, uncertain = {}, []
        for field in ("First", "FirstStep", "Success", "Arrived", "ArrivalStep"):
            value = rows[0][field]
            if not all(o[field] == value for o in rows):
                uncertain.append(field)
                value = None
            known[field] = value
    status = "Contradiction" if not rows else "Partial" if valid < total else "All"
    return dict(Status=status, Total=total, Compatible=valid, Excluded=total-valid,
                Consensus=known, Uncertain=uncertain, Outcomes=rows)


def enumerate_small(row):
    """Trusted fixtures only. Project and scan a whole assignment at a time."""
    data = row["Readings"]
    if data is None:
        return dict(Status="Missing", Total=None, Compatible=None, Excluded=None,
                    Consensus=None, Uncertain=None, Outcomes=[])
    goal = {"ATower": ("Tower", "Arch"), "AArch": ("Arch", "Tower")}[row["Rule"]]
    target = goal[row["Cue"].index(1)] if any(row["Cue"]) else None
    endpoints = [p["Pairs"] for p in data["Distances"]]
    spans = [p["Length2"] for p in data["Segments"]]
    total, counts = 0, Counter()
    for s, points, lengths in product(data["Separation2"], product(*endpoints), product(*spans)):
        total += 1
        if min(points[0]) <= 25 or not projected(points[0], points[0], 0, s):
            continue
        intervals = list(zip(points[:-1], points[1:], lengths, strict=True))
        if not all(projected(a, b, length, s) for a, b, length in intervals):
            continue
        hits = [(step, name, when) for step, args in enumerate(intervals, 1)
                for name, _, when in reference(*args)]
        first, obj = hits[0][:2] if hits else (None, "Unchosen")
        arrival = next((t for t, name, at in hits if name == target and at is not None), None)
        ok = None if not target else row["Reason"] == "Normal" and obj == target
        counts[obj, first, ok, None if not target else arrival is not None, arrival] += 1
    return _summary(total, counts)


def twelve():
    # Before first choice there is one option. Two choices select without
    # reaching, two reach immediately. After arrival any of five are legal.
    counts = Counter({("Unchosen", None, False, False, None): 1})
    for i in range(1, 13):
        counts["Tower", i, True, False, None] = 2 * 3**(12-i)
        counts["Tower", i, True, True, i] = 2 * 5**(12-i)
        for j in range(i+1, 13):
            counts["Tower", i, True, True, j] = 4 * 3**(j-i-1) * 5**(12-j)
    return _summary(6**12, counts)


def _checked(row, measure):
    wanted = enumerate_small(row)
    if measure:
        actual = precision.review(row)
        if canonical(actual) != canonical(wanted):
            raise ValueError(f"{row['Case']}: finite reading result differs for {row['Readings']}")
        return actual
    return wanted


def _subsets(center):
    values = (center-1, center, center+1)
    return [list(part) for n in (1, 2, 3) for part in combinations(values, n)]


def sweep(measure):
    digest = sha256()
    counts = Counter()
    assignments = 0
    for middle in (300, 384, 400):
        for ss, ends, lengths in product(_subsets(300), _subsets(100), _subsets(middle)):
            row = probe("Grid", lengths)
            row["Readings"]["Separation2"] = ss
            row["Readings"]["Distances"][-1]["Pairs"] = [[x, 400] for x in ends]
            result = _checked(row, measure)
            counts[result["Status"]] += 1
            assignments += result["Total"]
            digest.update((canonical([ss, ends, lengths, result])+"\n").encode())
    return dict(Sets=counts.total(), Assignments=assignments, ByStatus=dict(counts), SHA256=digest.hexdigest())


def report(*, measure=True):
    cases = {r["Case"]: dict(Input=r, Result=_checked(r, measure)) for r in examples()}
    long = probe("Twelve", [0])
    for step in long["Readings"]["Segments"]:
        step["Length2"] = [299, 300, 383, 384, 400, 401]
    distribution = precision.review(long) if measure else twelve()
    if canonical(distribution) != canonical(twelve()):
        raise ValueError("incorrect 12-step distribution")
    return dict(Format="FLY-007/precision-v1", Cases=cases, Twelve=distribution, Sweep=sweep(measure))


def verify(raw):
    saved = json.loads(raw, object_pairs_hook=unique_keys)
    if canonical(saved) != canonical(report(measure=False)):
        raise ValueError("incorrect saved precision evidence")


def write(path):
    digest = save(report(), path)
    verify(path.read_bytes())
    return digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="create and check a new report")
    mode.add_argument("--verify", type=Path, help="read-only enumeration and closed-form verification")
    args = parser.parse_args()
    if args.verify:
        verify(args.verify.read_bytes())
        print("PASS FLY-007 independent precision verification")
    elif args.write:
        print("PASS FLY-007 precision SHA256", write(args.write))
    else:
        result = report()
        print("PASS FLY-007 synthetic precision", len(result["Cases"]), result["Sweep"])
