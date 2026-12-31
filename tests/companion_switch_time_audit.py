"""Rebuild MA-04 early switches and decompose the same margin gap along both paths."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import read, require
from companion_coefficients_audit import OTHER, audit as coefficient_audit, compare_runs, conditions
from companion_recovery_audit import ORIGINAL, PROTOCOL, difference, groups, pair, save
from companion_recovery_trials import check_prefix, compact, member, verify_run

CLOCK = {"Release": "Released", "GapStart": "S", "Restore": "R"}
INTERVALS = ("BeforeRelease", "ReleaseToGap", "DuringGap", "AfterRestore")


def decompose(d, t):
    # Values are indexed by switch time, always subtract teacher from direct.
    # The sequence of substitutions is reversed on the teacher-start path.
    total = difference(d["Original"], t["Original"])
    x = [t["Original"], *(d[k] for k in CLOCK), d["Original"]]
    y = [d["Original"], *(t[k] for k in CLOCK), t["Original"]]

    def changes(values, sign):
        terms = [difference(b, a) if sign > 0 else difference(a, b) for a, b in zip(values, values[1:])]
        if None not in terms:
            require(sum(terms) == total, "path sum")
        return dict(zip(INTERVALS, terms, strict=True))

    return dict(DirectMinusTeacher=total, Direct=changes(x, 1), Teacher=changes(y, -1))


def paths(rows):
    cells = {}
    for row in rows:
        pilots = cells.setdefault((row["Layout"], row["Delay"]), {})
        pilot = row["Pilot"]
        require(pilot in OTHER and pilot not in pilots, "duplicate timing cell")
        pilots[pilot] = row["Stages"]

    result = []
    for (layout, delay), pilots in sorted(cells.items()):
        require(pilots.keys() == OTHER.keys(), "missing timing direction")
        out = dict(Layout=layout, Delay=delay)
        for field in ("Full", "Gap", "DeltaMargin"):
            def values(pilot):
                return {k: p[field]["Terminal"]["Margin"] if field != "DeltaMargin" else p[field]
                        for k, p in pilots[pilot].items()}
            out[field] = decompose(values("Direct"), values("Teacher"))
        for method in OTHER:
            for key in INTERVALS:
                require(out["DeltaMargin"][method][key] == difference(out["Gap"][method][key],
                        out["Full"][method][key]), "inconsistent paired path")
        result.append(out)
    return result


def compare_stages(block):
    stages = {}
    for name, (p, full, gap) in block.items():
        stages[name] = {k: p[k] for k in ("Mode", "Status", "Full", "Gap", "DeltaMargin")}
    for name, later in zip(CLOCK, ("GapStart", "Restore", "Original"), strict=True):
        p, *runs = block[name]
        q, *others = block[later]
        require(all(p[k] == q[k] for k in ("Pilot", "Layout", "Delay")), "unmatched timing pair")
        for side, a, b in zip(("Full", "Gap"), runs, others, strict=True):
            require(all(p[side][s]["Returned"] == q[side][s]["Returned"] for s in "AB"), "switch clock")
            tick = min(p[side][s][CLOCK[name]] for s in "AB")
            stages[name][side + "VsLater"] = compare_runs(a, b, tick)
    return stages


def audit(model, gaps, recovery, coefficients, trials):
    summary = read(trials / "summary.json")
    entries = summary["Entries"]
    saved = read(trials / "pairs.json")
    require(summary["Format"] == "FLY-004/ma-04-turns-switch-time-v1" and
            all(summary[k] == v for k, v in PROTOCOL.items()) and summary["GapWindows"] == 20 and
            len(entries) == summary["Flights"] == 196 and len(saved) == summary["Pairs"] == 112,
            "switch-time protocol")
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    pairs, rows = [], []
    original = released = None
    index = 0

    with (trials / "samples.jsonl.gz").open("rb") as stream:
        def match(old, control, cut, restored, full, gap):
            nonlocal index, original, released
            basis, after = conditions(old)
            pilot, delay = old["Pilot"], old["Delay"]
            mode = ORIGINAL[after]
            if old["Mode"] == ORIGINAL[pilot]:
                require(original is None, "unmatched original")
                original = old, control, cut
            if old["Mode"] != mode:
                return
            require(original is not None and restored["After"] == after, "missing original or target")
            key = f'{basis["Key"]}-Switch-{after}'

            def load(name, arm):
                nonlocal index
                entry = entries[index]
                index += 1
                suffix = arm if (name, arm) == ("Release", "Full") else f"{delay}-{arm}"
                require(entry["Key"] == f"{key}-{name}-{suffix}" and entry["Bytes"] > 0, "timing journal order")
                data = member(stream.read(entry["Bytes"]))
                return verify_run(data, entry, basis, mode, delay, arm == "Gap", weights,
                                  after=after, switch=CLOCK[name])

            block = {}
            if delay == PROTOCOL["Delays"][0]:
                released = load("Release", "Full")
            require(released["Key"] == key + "-Release-Full", "wrong shared control")
            for name in ("Release", "GapStart"):
                x = released if name == "Release" else load(name, "Full")
                y = load(name, "Gap")
                p = pair(x, y, [x["End"], y["End"]], basis, delay, mode)
                p.update(After=after, Switch=name)
                require(saved[len(pairs)] == dict(Switch=name, Pair=compact(p, swapped=True)),
                        "timing pair " + y["Key"])
                check_prefix(x, y, p["AgainstFull"])
                block[name] = p, x, y
                pairs.append(p)
            block["Restore"] = restored, full, gap
            block["Original"] = original
            rows.append(dict(Layout=old["Layout"], Pilot=pilot, Delay=delay, Stages=compare_stages(block)))
            original = None

        # Consume all three raw journals in the same condition order, retaining
        # only the current condition's raw traces and the shared release control.
        source = coefficient_audit(model, gaps, recovery, coefficients, visit_match=match)
        require(original is None and index == len(entries) and stream.read(1) == b"", "extra timing samples")
    effects = paths(rows)
    ends = Counter(e["End"] for e in entries)
    steps = sum(e["Steps"] for e in entries)
    totals = {name: groups([p for p in pairs if p["Switch"] == name]) for name in ("Release", "GapStart")}
    require(len(effects) == 28 and len(rows) == 56 and len(pairs) == 112 and
            all(len(g) == 4 for g in totals.values()) and summary["Steps"] == steps and
            summary["Ends"] == ends, "timing totals")
    return dict(Format="FLY-004/ma-04-switch-time-audit-v1", **PROTOCOL,
                References=source["References"] + source["Flights"], Flights=len(entries), Steps=steps,
                Rows=2*len(pairs), Ends={k: ends[k] for k in ("Complete", "Boundary", "Contact", "Fault")},
                Groups=totals, Pairs=pairs, Comparisons=rows, Paths=effects)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "coefficients", "trials", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.coefficients, args.trials), args.output)
