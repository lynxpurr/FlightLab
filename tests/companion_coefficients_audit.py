"""Match MA-04 coefficient switches to verified same-mode recovery journals."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import read, require
from companion_recovery_audit import (PROTOCOL, contrast, difference, groups, pair, references, save)
from companion_recovery_trials import (MODES, audit as recovery_audit, check_prefix, compact,
                                       member, verify_run)

OTHER = {"Teacher": "Direct", "Direct": "Teacher"}
BASES = {(b["Layout"]["Name"], b["Pilot"]): b for b in references()}


def conditions(p):
    key = p["Layout"], p["Pilot"]
    require(key in BASES and p["Mode"] in MODES and p["Delay"] in PROTOCOL["Delays"], "coefficient condition")
    return BASES[key], OTHER[p["Pilot"]]


def match_entry(key, basis, after, delay, mode, arm):
    require(after == OTHER[basis["Pilot"]] and
            key == f'{basis["Key"]}-Coefficients-{after}-{delay}-{mode}-{arm}', "coefficient journal order")


def compare_runs(old, new, restore):
    diff = contrast(old, new, restore)
    check_prefix(old, new, diff)
    # At the first local switch the sample is still from a common physical state.
    # A later switch on the peer may already see the effects of the first one.
    for seat in "AB":
        i = restore // 6
        require((i < len(old[seat])) == (i < len(new[seat])), "lost recovery sample")
        if i < len(old[seat]):
            a, b = old[seat][i], new[seat][i]
            require(all(a[k] == b[k] for k in ("Tick", "Original", "Delivered", "Own", "Signal", "Pulses")),
                    "modified recovery input")
    return diff


def margin_changes(left, right):
    def change(label):
        a, b = left[label]["Terminal"], right[label]["Terminal"]
        status = ("Kept" if b["Pass"] else "Lost") if a["Pass"] else ("Gained" if b["Pass"] else "Neither")
        return difference(b["Margin"], a["Margin"]), status

    full, full_status = change("Full")
    gap, gap_status = change("Gap")
    delta = difference(right["DeltaMargin"], left["DeltaMargin"])
    require(delta == difference(gap, full), "inconsistent change in paired margins")
    return dict(Full=full, Gap=gap, DeltaMargin=delta, FullStatus=full_status, GapStatus=gap_status)


def compare_scores(original, switched):
    require(all(original[k] == switched[k] for k in ("Layout", "Delay", "Mode", "Pilot")), "unmatched exchange")
    return margin_changes(original, switched)


def history_effects(original, switched):
    # Hold post-recovery coefficients fixed. Subtract the teacher history
    # from the direct history, regardless of which one switched coefficients.
    by_history = {}
    for p in [*original, *switched]:
        conditions(p)
        key = p["Layout"], p["Delay"], p["Mode"], p.get("After", p["Pilot"])
        group = by_history.setdefault(key, {})
        require(p["Pilot"] not in group, "duplicate coefficient cell")
        group[p["Pilot"]] = p
    result = []
    for (layout, delay, mode, after), group in sorted(by_history.items()):
        require(group.keys() == OTHER.keys(), "missing history")
        result.append(dict(Layout=layout, Delay=delay, Mode=mode, After=after,
                           **margin_changes(group["Teacher"], group["Direct"])))
    return result


def audit(model, gaps, recovery, coefficients, *, visit_match=None):
    summary = read(coefficients / "summary.json")
    entries = summary["Entries"]
    saved = read(coefficients / "pairs.json")
    require(summary["Format"] == "FLY-004/ma-04-turns-coefficients-v1" and
            all(summary[k] == v for k, v in PROTOCOL.items()) and summary["GapWindows"] == 20 and
            len(entries) == summary["Flights"] == 448 and len(saved) == summary["Pairs"] == 224,
            "coefficient protocol")
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    pairs = []
    with (coefficients / "samples.jsonl.gz").open("rb") as stream:
        def visit(old, control, cut):
            basis, after = conditions(old)
            delay, mode = old["Delay"], old["Mode"]

            def load(arm, index):
                entry = entries[2*len(pairs)+index]
                match_entry(entry["Key"], basis, after, delay, mode, arm)
                require(entry["Bytes"] > 0, "empty coefficient member")
                row = member(stream.read(entry["Bytes"]))
                return verify_run(row, entry, basis, mode, delay, arm == "Gap", weights, after=after)

            full, gap = load("Full", 0), load("Gap", 1)
            p = pair(full, gap, [full["End"], gap["End"]], basis, delay, mode)
            p["After"] = after
            require(compact(p, swapped=True) == saved[len(pairs)], "coefficient pair " + gap["Key"])
            check_prefix(full, gap, p["AgainstFull"])
            for side, source, run in (("Full", control, full), ("Gap", cut, gap)):
                require(all(p[side][s]["R"] == old[side][s]["R"] for s in "AB"), "changed local clock")
                first = min(old[side][s]["R"] for s in "AB")
                p[side + "VsOriginal"] = compare_runs(source, run, first)
                p[side]["Reference"] = dict(Key=source["Key"], Terminal=old[side]["Terminal"])
            p["OriginalStatus"] = old["Status"]
            p["OriginalDeltaMargin"] = old["DeltaMargin"]
            p["Change"] = compare_scores(old, p)
            if visit_match is not None:
                visit_match(old, control, cut, p, full, gap)
            pairs.append(p)

        # Revalidate every old flight while the matching original pair is in memory.
        source = recovery_audit(model, gaps, recovery, visit=visit)
        require(stream.read(1) == b"", "extra coefficient samples")
    history = history_effects(source["Pairs"], pairs)
    totals = groups(pairs)
    ends = Counter(e["End"] for e in entries)
    steps = sum(e["Steps"] for e in entries)
    require(len(history) == len(pairs) == 224 and len(totals) == 16 and
            summary["Steps"] == steps and summary["Ends"] == ends, "coefficient totals")
    return dict(Format="FLY-004/ma-04-coefficients-audit-v1", **PROTOCOL, References=source["Flights"],
                Flights=len(entries), Steps=steps, Rows=len(pairs)*2,
                Ends={k: ends[k] for k in ("Complete", "Boundary", "Contact", "Fault")},
                Groups=totals, Pairs=pairs, HistoryEffects=history)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "coefficients", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.coefficients), args.output)
