"""Describe contiguous terminal violations and compare both peak ticks in each MA-04 pair."""
import argparse
from collections import Counter
from itertools import groupby
from pathlib import Path

from companion_audit import require
from companion_channels_audit import f32
from companion_recovery_audit import save
from companion_recovery_trials import audit as trials_audit


def ranges(ticks):
    runs = []
    for _, group in groupby(enumerate(ticks), key=lambda v: v[1] - v[0]):
        steps = [t for _, t in group]
        runs.append([steps[0], steps[-1]])
    return dict(Runs=runs, Endpoints=len(ticks), Intervals=sum(b-a for a, b in runs))


def profile(data):
    ds, hs = data["Distance"], data["Heading"]
    require(len(ds) == len(hs) <= 7201, "tail length")
    complete = len(ds) == 7201
    ticks = range(6600, len(ds))
    near = ranges([t for t in ticks if ds[t] < 60])
    far = ranges([t for t in ticks if ds[t] > 250])
    angle = ranges([t for t in ticks if hs[t] > 15])
    joint = ranges([t for t in ticks if 60 <= ds[t] <= 250 and hs[t] <= 15])
    runs = far["Runs"]
    onset = shape = None
    if runs:
        onset = runs[0][0]
        while onset > 0 and ds[onset-1] > 250:
            onset -= 1
    if complete:
        if not runs:
            shape = "None"
        elif len(runs) > 1:
            shape = "Split"
        else:
            a, b = runs[0]
            shape = ("Entire" if b == 7200 else "Opening") if a == 6600 else (
                "Closing" if b == 7200 else "Interior")
    return dict(Key=data.get("Key"), End=data["End"], Endpoints=len(ticks),
                Pass=data["End"] == "Complete" and joint["Intervals"] == 600,
                Near=near, Far=far, Angle=angle, Joint=joint,
                FarStart=onset, FarShape=shape, FarAtEnd=ds[-1] > 250 if complete else None)


def bracket(full, gap, delta_margin):
    x, y = full["Distance"], gap["Distance"]
    if len(x) != 7201 or len(y) != 7201:
        require(delta_margin is None, "margin on missing endpoint")
        return None
    ticks = range(6600, 7201)
    a, b = (max(ticks, key=distances.__getitem__) for distances in (x, y))
    left, right = (f32(y[t]) - f32(x[t]) for t in (a, b))
    delta = f32(y[b]) - f32(x[a])
    require(left <= delta <= right and delta_margin == -delta, "peak difference")
    return dict(FullTick=a, GapTick=b, AtFull=left, PeakDifference=delta, AtGap=right,
                Opposite=left < 0 < right)


def audit(model, gaps, trials):
    rows = []

    def inspect(p, full, gap):
        row = {k: p[k] for k in ("Layout", "Pilot", "Delay", "Mode", "Status")}
        for label, d in (("Full", full), ("Gap", gap)):
            item = profile(d)
            score = p[label]["Terminal"]
            require(item["Pass"] == score["Pass"] and item["Endpoints"] == score["Endpoints"] and
                    all(item[k]["Endpoints"] == score[k] for k in ("Near", "Far", "Angle")), "tail counts")
            row[label] = item
        row["Peaks"] = bracket(full, gap, p["DeltaMargin"])
        if row["Peaks"] is not None:
            require(all(row["Peaks"][k+"Tick"] == p[k]["Terminal"]["PeakTick"] for k in ("Full", "Gap")),
                    "earliest peak")
        rows.append(row)

    source = trials_audit(model, gaps, trials, visit=inspect)
    peaks = [r["Peaks"] for r in rows if r["Peaks"] is not None]
    distinct = {r[k]["Key"] for r in rows for k in ("Full", "Gap")}
    require(len(rows) == 224 and len(distinct) == source["Flights"] == 420, "tail denominator")
    return dict(Format="FLY-004/ma-04-recovery-tail-v1", Flights=len(distinct), Rows=2*len(rows),
                MissingPeaks=len(rows)-len(peaks), DifferentTicks=sum(p["FullTick"] != p["GapTick"] for p in peaks),
                OppositeSigns=sum(p["Opposite"] for p in peaks),
                LossShapes=dict(Counter(r["Gap"]["FarShape"] for r in rows if r["Status"] == "Lost")),
                Pairs=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "trials", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.trials), args.output)
