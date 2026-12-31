"""Match first-search exchanges with and without 20-window bearing gaps."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import require
from companion_clock_alignment import controls
from companion_coefficients_audit import margin_changes
from companion_recovery_audit import ORIGINAL, PROTOCOL, groups, pair, save
from companion_recovery_trials import check_prefix
from companion_search_readout_audit import compare, flights


def changes(original, exchange):
    require(all(original[k] == exchange[k] for k in ("Pilot", "Layout", "Delay", "Mode")),
            "different gap conditions")
    return margin_changes(original, exchange)


def matched(full, gap, basis, delay):
    p = pair(full, gap, [full["End"], gap["End"]], basis, delay, ORIGINAL[basis["Pilot"]])
    check_prefix(full, gap, p["AgainstFull"])
    return p


def audit(model, gaps, recovery, search, interrupted):
    archived = controls(model, gaps, recovery, include_gaps=True)
    cuts = flights(model, interrupted, gaps=True)
    pairs = []
    ends = Counter()
    steps = 0
    for basis, _, full, counts in flights(model, search):
        def reference(delay=None):
            layout, pilot, data = next(archived)
            key = basis["Key"] + "-Release-Both-Stop-Both"
            if delay is not None:
                key += f"-Mask-Both-{delay}-Bearing-Gap-20"
            require((layout, pilot, data["Key"]) == (basis["Layout"]["Name"], basis["Pilot"], key),
                    "wrong gap reference")
            return data

        original = reference()
        full_change = compare(original, full, counts)
        for delay in PROTOCOL["Delays"]:
            old_cut = reference(delay)
            condition, offset, cut, switched = next(cuts)
            require((condition, offset, switched) == (basis, delay, counts), "search gap order or changed search")
            old = matched(original, old_cut, basis, delay)
            new = matched(full, cut, basis, delay)
            # Clock comparisons are within each full/gap pair. The exchange
            # can move the return and therefore both gap deadlines.
            cut_change = compare(old_cut, cut, switched)
            delta = changes(old, new)
            require(delta["Full"] == full_change["MarginChange"] and delta["Gap"] == cut_change["MarginChange"],
                    "margin change at wrong delay")
            pairs.append(dict(Original=old, Exchange=new, Change=delta,
                              FullVsOriginal=full_change["AgainstOriginal"], GapVsOriginal=cut_change["AgainstOriginal"]))
            ends[cut["End"]] += 1
            steps += len(cut["Frames"])-1
    require(next(archived, None) is None and next(cuts, None) is None and len(pairs) == 56, "search gap denominator")
    totals = {k: groups([p[k] for p in pairs]) for k in ("Original", "Exchange")}
    return dict(Format="FLY-004/ma-04-search-gaps-audit-v1", **PROTOCOL, GapWindows=20,
                References=84+28, Flights=len(pairs), Steps=steps, Rows=4*len(pairs), Pairs=pairs, Groups=totals,
                Ends={k: ends[k] for k in ("Complete", "Boundary", "Contact", "Fault")})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "search", "interrupted", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.search, args.interrupted), args.output)
