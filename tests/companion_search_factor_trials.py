"""Rebuild the four MA-04 search cells from original, exchanged and crossed journals."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import require
from companion_channels_audit import f32
from companion_clock_alignment import controls, events
from companion_coefficients_audit import compare_runs
from companion_recovery_audit import PROTOCOL, contrast, difference, references, save, tail
from companion_recovery_trials import check_prefix
from companion_search_factors import CELLS, EFFECTS, effects
from companion_search_readout_audit import journal

DELAYS = (None, *PROTOCOL["Delays"])


def source_cells(pilot):
    require(pilot in ("Teacher", "Direct"), "unknown launch pilot")
    return ("TC", "DQ") if pilot == "Teacher" else ("DQ", "TC")


def matrix(model, gaps, recovery, search, interrupted, trials):
    old = controls(model, gaps, recovery, include_gaps=True)
    full = journal(model, search, "search-readout")
    cut = journal(model, interrupted, "search-gaps")
    crossed = journal(model, trials, "search-factors")
    for basis in references():
        original, exchange = source_cells(basis["Pilot"])
        block = {cell: {} for cell in CELLS}
        for delay in DELAYS:
            layout, pilot, data = next(old)
            key = basis["Key"] + "-Release-Both-Stop-Both"
            if delay is not None:
                key += f"-Mask-Both-{delay}-Bearing-Gap-20"
            require((layout, pilot, data["Key"]) == (basis["Layout"]["Name"], basis["Pilot"], key),
                    "original search order")
            block[original][delay] = data
        for cell in (exchange, "TQ", "DC"):
            for delay in DELAYS:
                stream = (full if delay is None else cut) if cell == exchange else crossed
                b, mix, d, data, _ = next(stream)
                require(b == basis and d == delay and mix == (None if cell == exchange else cell),
                        "search factor order")
                block[cell][delay] = data
        yield basis, block
    for stream in (old, full, cut, crossed):
        require(next(stream, None) is None, "extra factor records")


def describe(data):
    row = dict(Key=data["Key"], Terminal=tail(data, data["End"]))
    for seat in "AB":
        times = events(data[seat])
        points = {k+"Distance": None if t is None else f32(data["Distance"][t]) for k, t in times.items()}
        row[seat] = times | points
    return row


def common_prefix(runs, original):
    # Compare with the same launch pilot, not necessarily the TC cell. Later
    # local events may respond to the other seat's first changed control.
    first = min((t for s in "AB" if (t := events(runs[original][s])["Lost"]) is not None), default=None)
    out = {}
    for cell, run in runs.items():
        if cell == original:
            continue
        if first is None:
            require(all(run[k] == runs[original][k] for k in ("A", "B", "Frames", "End")), "change without loss")
        else:
            require(any(events(run[s])["Lost"] == first for s in "AB"), "missing first loss")
        out[cell] = compare_runs(runs[original], run, first or 0)
    return dict(FirstLoss=first, Differences=out)


def gap_prefix(full, gap, delay):
    clocks = [events(full[s]) for s in "AB"]
    start = min((c["Returned"] + 6*delay for c in clocks if c["Returned"] is not None), default=None)
    if start is None or start >= len(full["Frames"])-1:
        require(all(full[k] == gap[k] for k in ("A", "B", "Frames", "End")), "early gap without return")
    diff = contrast(full, gap, start or 0)
    check_prefix(full, gap, diff)
    return dict(FirstGapTick=start, **diff)


def decompose(full, gap):
    require(full.keys() == gap.keys() == set(CELLS), "factor cells")
    margins = {cell: difference(gap[cell], full[cell]) for cell in CELLS}
    before, after, delta = map(effects, (full, gap, margins))
    for k in EFFECTS:
        require(delta[k] == difference(after[k], before[k]), "paired effect " + k)
    return dict(Gap=after, DeltaMargin=delta), margins


def analyze(basis, block):
    pilot = basis["Pilot"]
    original, _ = source_cells(pilot)
    identity = dict(Layout=basis["Layout"]["Name"], Pilot=pilot)
    full = {k: block[k][None] for k in CELLS}
    baseline = {k: describe(d) for k, d in full.items()}
    margins = {k: d["Terminal"]["Margin"] for k, d in baseline.items()}
    by_seat = {s: {field: effects({k: d[s][field] for k, d in baseline.items()})
                   for field in ("Returned", "ReleasedDistance")} for s in "AB"}
    base = dict(**identity, Cells=baseline, Prefix=common_prefix(full, original),
                Effects=dict(Full=effects(margins), **by_seat))
    pairs = []
    for delay in PROTOCOL["Delays"]:
        gaps = {k: block[k][delay] for k in CELLS}
        cells = {k: describe(d) for k, d in gaps.items()}
        paths, deltas = decompose(margins, {k: v["Terminal"]["Margin"] for k, v in cells.items()})
        for k, row in cells.items():
            row["FullKey"] = baseline[k]["Key"]
            row["AgainstFull"] = gap_prefix(full[k], gaps[k], delay)
            row["DeltaMargin"] = deltas[k]
            a, b = baseline[k]["Terminal"]["Pass"], row["Terminal"]["Pass"]
            row["Status"] = ("Kept" if b else "Lost") if a else ("Gained" if b else "Neither")
        pairs.append(dict(**identity, Delay=delay, Cells=cells, Prefix=common_prefix(gaps, original), Effects=paths))
    return base, pairs


def audit(model, gaps, recovery, search, interrupted, trials):
    full, pairs, seen = [], [], set()
    ends = Counter()
    steps = 0
    for basis, block in matrix(model, gaps, recovery, search, interrupted, trials):
        base, contrasts = analyze(basis, block)
        full.append(base)
        pairs.extend(contrasts)
        for cell, runs in block.items():
            for data in runs.values():
                require(data["Key"] not in seen, "duplicate factor flight")
                seen.add(data["Key"])
                if cell in ("TQ", "DC"):
                    ends[data["End"]] += 1
                    steps += len(data["Frames"])-1
    require(len(full) == 28 and len(pairs) == 56 and len(seen) == 336 and sum(ends.values()) == 168,
            "factor denominators")
    return dict(Format="FLY-004/ma-04-search-factor-trials-audit-v1", **PROTOCOL, GapWindows=20,
                SearchLimit=600, Flights=sum(ends.values()), Steps=steps, References=len(seen)-sum(ends.values()),
                Rows=len(seen), Ends={k: ends[k] for k in ("Complete", "Boundary", "Contact", "Fault")},
                Full=full, Pairs=pairs)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "search", "interrupted", "trials", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.search, args.interrupted, args.trials), args.output)
