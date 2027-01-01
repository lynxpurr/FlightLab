"""Recompute adjacent MA-04 turn durations and compare each with the archived 90-window run."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import f32
from companion_clock_alignment import events
from companion_recovery_audit import PROTOCOL, contrast, difference, save, tail
from companion_recovery_trials import check_prefix, member, verify_geometry
from companion_release_distance import analyze, breakdown
from companion_release_probe import probe
from companion_release_reference import entries, verify
from companion_release_windows import STEP, shared
from companion_search_factor_trials import source_cells
from companion_search_readout_audit import verify_seat


def flights(folder, reference, weights):
    with (folder / "samples.jsonl.gz").open("rb") as stream:
        for basis, cell, n, entry, result in entries(folder, reference):
            record = member(stream.read(entry["Bytes"]))
            data, frames = record["Sample"], record["Geometry"]
            pilot, end = basis["Pilot"], entry["End"]
            require(data["Key"] == entry["Key"] and len(frames) == entry["Steps"]+1 and
                    end in ("Complete", "Boundary", "Contact", "Fault"), "timing record")
            verify_geometry(data, frames, basis["Layout"])
            clocks = {}
            for seat in "AB":
                verify_seat(data[seat], frames, seat, pilot, weights, mix=cell if cell in ("DC", "TQ") else None,
                            windows=n, exchange=cell != source_cells(pilot)[0])
                clocks[seat] = events(data[seat], windows=n)
            terminal = tail(data, end)
            require(result == dict(Key=data["Key"], Cell=cell, Windows=n, ReturnA=clocks["A"]["Returned"],
                                   ReturnB=clocks["B"]["Returned"], MeetsLimit=terminal["Pass"]), "timing outcome")
            info = dict(Layout=basis["Layout"]["Name"], Pilot=pilot, Cell=cell, Key=data["Key"],
                        Clocks=clocks, Joint=shared(data, clocks), Terminal=terminal)
            run = dict(**data, Frames=frames, End=end)
            yield run, analyze(run, info), n
        require(not stream.read(1), "trailing timing record")


def boundary(base, other, clocks, n, weights):
    require(n in (89, 91), "timing arm")
    fixed = probe(base, clocks, min(n, 90), weights)
    tick = fixed["Tick"]
    if tick is None:
        require(all(base[k] == other[k] for k in ("A", "B", "Frames", "Distance", "Heading", "End")),
                "change before possible release")
        return None
    diff = contrast(base, other, tick)
    check_prefix(base, other, diff)
    i = tick//STEP
    for seat in "AB":
        require(i < len(other[seat]), "missing timing sample")
        a, b = base[seat][i], other[seat][i]
        require(all(a[k] == b[k] for k in ("Tick", "Original", "Delivered", "Own")), "timing observation")
        if seat not in fixed["Seats"]:
            require(a == b, "premature peer change")
            continue
        expected = fixed["Seats"][seat]["Early" if n == 89 else "Late"]
        require(tuple(f32(b["Applied"][k]) for k in ("Roll", "Yaw")) == expected, "first timing command")
    return dict(Tick=tick, **diff)


def compare(base, original, run, row, n, weights):
    require(all(original[k] == row[k] for k in ("Layout", "Pilot", "Cell")), "timing pairing")
    fit = weights if row["Pilot"] == "Direct" else None
    first = boundary(base, run, original["Clocks"], n, fit)
    x, y = original["Joint"], row["Joint"]
    a, b = original["Terminal"], row["Terminal"]
    status = ("Kept" if b["Pass"] else "Lost") if a["Pass"] else ("Gained" if b["Pass"] else "Neither")
    common = None
    if x is None or y is None or a["End"] != "Complete" or b["End"] != "Complete":
        status = "Incomplete"
    if x is not None and y is not None:
        tick = max(x["Counts"]["Start"], y["Counts"]["Start"])
        if tick < min(a["Steps"], b["Steps"]):
            def point(d):
                return dict(Distance=f32(d["Distance"][tick]),
                            Visible={s: d[s][tick//STEP]["Delivered"]["Visible"] for s in "AB"})
            common = dict(Tick=tick, Reference=point(base), Trial=point(run))
        else:
            status = "Incomplete"
    return dict(Windows=n, Layout=row["Layout"], Pilot=row["Pilot"], Cell=row["Cell"],
                ReferenceKey=original["Key"], Key=row["Key"], Status=status, First=first, Common=common,
                ReferenceVisibility=x["Category"] if x else "NoRelease",
                Visibility=y["Category"] if y else "NoRelease", DeltaMargin=difference(b["Margin"], a["Margin"]))


def summarize(pairs):
    return dict(Changes=Counter(p["Status"] for p in pairs),
                ByReference=breakdown(pairs, lambda p: p["ReferenceVisibility"]),
                Visibility=Counter(p["ReferenceVisibility"]+"->"+p["Visibility"] for p in pairs),
                BothAlwaysOne=Counter(p["Status"] for p in pairs
                                      if p["ReferenceVisibility"] == p["Visibility"] == "AlwaysOne"))


def audit(model, recovery, search, factors, reference, trials, distance):
    verify(recovery, search, factors, reference)
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    read(model / "plan.json", PROTOCOL["FrozenPlan"])
    prior = read(distance)
    by_key = {r["Key"]: r for r in prior["Full"]}
    require(prior["Format"] == "FLY-004/ma-04-release-distance-v1" and
            len(by_key) == len(prior["Full"]) == 112, "distance references")
    rows, pairs = [], []
    new = flights(trials, False, weights)
    for base, original, _ in flights(reference, True, weights):
        require(by_key.pop(original["Key"], None) == original, "90-window statistics")
        rows.append(dict(Windows=90, **original))
        for duration in (89, 91):
            run, result, n = next(new)
            require(n == duration, "adjacent duration order")
            pairs.append(compare(base, original, run, result, n, weights))
            rows.append(dict(Windows=n, **result))
    require(next(new, None) is None and not by_key and len(rows) == len({r["Key"] for r in rows}) == 336
            and len(pairs) == 224, "timing denominator")
    return dict(Format="FLY-004/ma-04-release-timing-audit-v1", Flights=224, References=112,
                Rows=len(rows), Full=rows, Pairs=pairs, ReferenceWindows=90, FrozenCandidate=PROTOCOL["FrozenCandidate"],
                Summary={n: summarize([p for p in pairs if p["Windows"] == n]) for n in (89, 91)})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    names = ("model", "recovery", "search", "factors", "reference", "trials", "distance")
    for name in (*names, "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(*(getattr(args, k) for k in names)), args.output)
