"""Offline sampling of verified AF-05 readouts. No submission or control path."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from exploration_readout_audit import verify


def compare(left, right, delay, end):
    """Inspect only the visible prefix. Samples begin one step after a window plus delay."""
    if (type(delay) is not int or delay not in (0, 6) or type(end) is not int
            or not 0 <= end <= 6*len(left) or len(left) != len(right) or not left):
        raise ValueError("invalid sampling range")
    changed = {}
    for i in range(min(end//6+1, len(left))):
        a, b = left[i], right[i]
        for row in (a, b):
            if (type(row["Window"]) is not int or row["Window"] != i or
                    type(row["Tick"]) is not int or row["Tick"] != 6*i):
                raise ValueError("incorrect decision time")
        if a["Limited"]["Yaw"] != b["Limited"]["Yaw"]:
            changed[i] = 0

    first = None
    compared = 0
    for step in range(1, end+1):
        if step <= delay:
            continue
        compared += 1
        index = (step-delay-1)//6
        if index in changed:
            changed[index] += 1
            if first is None:
                first = step
    counts = list(changed.values())
    return dict(FirstWindow=next(iter(changed), None), DifferentWindows=len(changed),
                ComparedSteps=compared, FirstStep=first, DifferentSteps=sum(counts),
                Waiting=counts.count(0), Partial=sum(0 < c < 6 for c in counts), Complete=counts.count(6))


def intervals(windows, delay, end):
    """Independently intersect each changed window with the recorded step interval."""
    starts = [6*i+delay for i in windows if 6*i <= end]
    lengths = [max(0, min(end, t+6)-t) for t in starts]
    return dict(FirstWindow=windows[0] if starts else None, DifferentWindows=len(starts),
                ComparedSteps=max(end-delay, 0), FirstStep=starts[0]+1 if any(lengths) else None,
                DifferentSteps=sum(lengths), Waiting=sum(t >= end for t in starts),
                Partial=sum(t < end < t+6 for t in starts), Complete=sum(t+6 <= end for t in starts))


def group(source, kind, delay):
    runs = {(c["Sign"], c["Variant"]): c["Runs"] for c in source["Cases"]}
    cuts = [dict(EndStep=t, ChangedPairs=0, SampledPairs=0, WaitingPairs=0,
                 Waiting=0, Partial=0, Complete=0, DifferentSteps=0) for t in range(49)]
    pairs = []
    for pair in source[kind]:
        sign, variant = pair["Sign"], pair["Variant"]
        identity = dict(Sign=sign, Variant=variant)
        current = runs[sign, variant]
        if kind == "Fixed":
            identity.update(Left=pair["Left"], Right=pair["Right"])
            left, right = current[pair["Left"]], current[pair["Right"]]
        else:
            identity.update(Path=pair["Path"])
            left, right = runs[sign, "Base"][pair["Path"]], current[pair["Path"]]

        # The independently verified source fixes all three non-yaw axes at zero.
        windows = [i for i, (a, b) in enumerate(zip(left, right, strict=True)) if a["Limited"] != b["Limited"]]
        results = []
        for t, cut in enumerate(cuts):
            row = compare(left, right, delay, t)
            if row != intervals(windows, delay, t):
                raise ValueError(f"sampling mismatch at cutoff {t}, delay {delay}, {identity}")
            changed, sampled = row["DifferentWindows"] > 0, row["DifferentSteps"] > 0
            cut["ChangedPairs"] += changed
            cut["SampledPairs"] += sampled
            cut["WaitingPairs"] += changed and not sampled
            for field in ("Waiting", "Partial", "Complete", "DifferentSteps"):
                cut[field] += row[field]
            results.append(row)
        pairs.append(dict(**identity, Windows=windows, End=results[-1],
                          CutsSHA256=sha256(canonical(results).encode()).hexdigest()))
    return dict(Delay=delay, Pairs=pairs, Cuts=cuts)


def report(raw):
    verify(raw)
    source = json.loads(raw, object_pairs_hook=unique_keys)
    groups = {k: [group(source, k, d) for d in (0, 6)] for k in ("Fixed", "Perturbed")}
    checks = sum(len(g["Pairs"])*len(g["Cuts"]) for sets in groups.values() for g in sets)
    if checks != 12936:
        raise ValueError("incomplete sampling schedule")
    return dict(Format="FLY-003/af-05-sampling-v1", Plan=source["Plan"], SourceSHA256=sha256(raw).hexdigest(),
                Checks=checks, Command=None, Applied=None, **groups)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("traces", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    result = report(args.traces.read_bytes())
    print("PASS AF-05 synthetic sampling", result["Checks"], save(result, args.output))
