"""Compare fixed-input MA-04 lateral readouts before each seat's first return."""
import argparse
from collections import defaultdict
from itertools import groupby
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import f32, sign
from companion_clock_alignment import compare, controls, events
from companion_quantization_audit import mixed, steering
from companion_recovery_audit import ORIGINAL, PROTOCOL, save

PHASES = ("Unseen", "Visible", "Search", "Expired")
AXES = ("Roll", "Yaw")


def stages(log):
    last = side = None
    for i, sample in enumerate(log):
        require(sample["Tick"] == 6*i, "early clock")
        marker = sample["Delivered"]
        if marker["Visible"]:
            if last is not None and last != i-1:
                break
            last, side = i, sign(marker["Azimuth"])
            phase = "Visible"
        elif last is None:
            phase = "Unseen"
        elif i-last <= 600:
            phase = "Search"
        else:
            phase = "Expired"
        if not marker["Visible"]:
            require(sample["Signal"][0] == (side if phase == "Search" else 0), "last bearing fill")
        yield phase, sample


def action(sample, pilot, weights):
    x, pulses = sample["Signal"], sample["Pulses"]
    expected = [0]*18
    for i, v in enumerate(x):
        expected[2*i + int(v < 0)] = round(abs(v)*8)
    require(pulses == expected, "early pulses")
    q = [(a-b)/8 for a, b in zip(pulses[:10:2], pulses[1:10:2])]
    teacher, direct = mixed(sample, None), mixed(sample, weights)
    applied = dict(Teacher=teacher[0], Direct=direct[3])
    require(applied[pilot] == tuple(f32(sample["Applied"][k]) for k in AXES), "early source control")
    raw = dict(Teacher=steering(x, None), Direct=steering(q, weights))

    def l1(a, b):
        return sum(abs(v-w) for v, w in zip(a, b, strict=True))

    metrics = dict(L1=l1(teacher[0], direct[3]))
    for name, modes in (("Teacher", teacher), ("Direct", direct)):
        metrics[name+"Limited"] = any(abs(f32(v)) > 1 for v in raw[name])
        metrics[name+"BearingL1"] = l1(modes[0], modes[1])
        metrics[name+"BodyL1"] = l1(modes[0], modes[2])
    delta = [a-b for a, b in zip(direct[3], teacher[0], strict=True)]
    return dict(Tick=sample["Tick"], Delta=delta, **metrics)


def axis(rows, i):
    positive = negative = longest = run = previous = 0
    first = None
    for row in rows:
        direction = sign(row["Delta"][i])
        if direction and first is None:
            first = row["Tick"]
        positive += direction > 0
        negative += direction < 0
        run = (run+1 if previous == direction else 1) if direction else 0
        longest = max(longest, run)
        previous = direction
    return dict(Positive=positive, Negative=negative, Zero=len(rows)-positive-negative,
                First=first, Longest=longest)


def summarize(rows):
    # Accumulate sums first. Windows, not seat averages, weight the final means.
    out = dict(Windows=len(rows), Changed=sum(any(r["Delta"]) for r in rows))
    for name in ("Teacher", "Direct"):
        out[name+"Limited"] = sum(r[name+"Limited"] for r in rows)
    for field in ("L1", "TeacherBearingL1", "DirectBearingL1", "TeacherBodyL1", "DirectBodyL1"):
        out[field] = sum(r[field] for r in rows)
    out.update({k: axis(rows, i) for i, k in enumerate(AXES)})
    return out


def combine(parts):
    result = {}
    for k in parts[0]:
        if k in AXES:
            values = [p[k] for p in parts]
            result[k] = {s: sum(v[s] for v in values) for s in ("Positive", "Negative", "Zero")}
            result[k]["Longest"] = max(v["Longest"] for v in values)
            result[k]["First"] = min((v["First"] for v in values if v["First"] is not None), default=None)
        else:
            result[k] = sum(p[k] for p in parts)
    return result


def means(row):
    out = {}
    for k, v in row.items():
        if k.endswith("L1"):
            out[k+"Mean"] = v / row["Windows"] if row["Windows"] else None
        else:
            out[k] = v
    return out


def measure(log, pilot, weights):
    clocks = events(log)
    rows = {phase: [] for phase in PHASES}
    for phase, sample in stages(log):
        rows[phase].append(action(sample, pilot, weights))
    stats = {k: summarize(v) for k, v in rows.items()}
    back, release = clocks["Returned"], clocks["Released"]
    n = sum(v["Windows"] for v in stats.values())
    require(n == (len(log) if back is None else back//6), "phase partition")
    remaining = 0 if release is None else len(log) - release//6
    first = min((v[a]["First"] for v in stats.values() for a in AXES if v[a]["First"] is not None),
                default=None)
    return dict(**clocks, BeforeReturn=n, Turn=len(log)-n-remaining, AfterRelease=remaining,
                FirstFixed=first, Phases=stats)


def audit(model, gaps, recovery):
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    groups = defaultdict(list)
    pairs = []
    seats = []
    for layout, group in groupby(controls(model, gaps, recovery), key=lambda row: row[0]):
        runs = {pilot: data for _, pilot, data in group}
        require(runs.keys() == ORIGINAL.keys(), "missing pilot")
        match = compare(runs["Direct"], runs["Teacher"])
        split = match["FirstDifference"]["FirstApplied"]
        rows = []
        for pilot, data in runs.items():
            for seat in "AB":
                row = measure(data[seat], pilot, weights)
                fixed, actual = row["FirstFixed"], match[seat]["FirstLateral"]
                # Only a decision sampled before the first physical divergence
                # is also a matched comparison across the two different flights.
                if split is not None and split <= 6 * row["BeforeReturn"]:
                    require(fixed is None or fixed >= split-1, "premature fixed input difference")
                    require((fixed == split-1) == (actual == split-1), "unmatched initial control")
                for phase, stats in row["Phases"].items():
                    groups[pilot, phase].append(stats)
                row["Phases"] = {k: means(v) for k, v in row["Phases"].items()}
                rows.append(dict(Source=pilot, Seat=seat, FirstActual=actual, **row))
        pairs.append(dict(Layout=layout, Seats=rows))
        seats.extend(rows)
    totals = {k: sum(s[k] for s in seats) for k in ("BeforeReturn", "Turn", "AfterRelease")}
    require(len(pairs) == 14 and len(seats) == 56 and all(s["Turn"] == 90 for s in seats) and
            totals["AfterRelease"] == 33344 and sum(totals.values()) == 67200, "early denominator")
    results = [dict(Source=p, Phase=k, **means(combine(g))) for (p, k), g in sorted(groups.items())]
    return dict(Format="FLY-004/ma-04-early-readout-v1", **PROTOCOL,
                Flights=28, Pairs=pairs, Rows=len(seats), Totals=totals, Groups=results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery), args.output)
