"""FLY-007 §12.4.24. Read-only joint net bounds for the verified synchronous snapshot."""
import argparse
from collections import Counter
from fractions import Fraction
from itertools import product
import json
from pathlib import Path

from intent_comparisons import METRICS
from intent_design import RULES, fields, read_design
import intent_evidence as evidence


CONTROLS = ("Shuffle", "Silent")


def normal_range(wins, x, y):
    """Which normal totals N support both N - Shuffle = x and N - Silent = y?"""
    if type(x) is not int or type(y) is not int:
        raise ValueError("net wins must be integers")
    n, h, s = wins["Normal"], wins["Shuffle"], wins["Silent"]
    low = max(n[0], h[0]+x, s[0]+y)
    high = min(n[1], h[1]+x, s[1]+y)
    return [low, high] if low <= high else None


def _verify(wins, bounds):
    # Each triple of totals contributes one distinct normal total to its net pair.
    domains = [range(wins[m][0], wins[m][1]+1) for m in ("Normal", *CONTROLS)]
    counts = Counter((n-h, n-s) for n, h, s in product(*domains))
    total = 0
    for x, y in product(*(range(bounds[m][0], bounds[m][1]+1) for m in CONTROLS)):
        possible = normal_range(wins, x, y)
        size = 0 if possible is None else possible[1]-possible[0]+1
        if counts.pop((x, y), 0) != size:
            raise ValueError(f"normal total count disagrees with enumeration at {x}, {y}")
        total += size > 0
    if counts:
        raise ValueError("a feasible pair lies outside the reported bounds")
    return total


def summarize(arms):
    """Aggregate verified slots only. Each unobserved score here has its own binary domain."""
    fields(arms, ("Normal", *CONTROLS), "outcome groups")
    wins = {}
    planned = len(arms["Normal"])
    unknown = 0
    for mode, values in arms.items():
        if (not planned or len(values) != planned
                or any(v is not None and type(v) is not bool for v in values)):
            raise ValueError("expected equal plans with binary or unknown outcomes")
        hits, absent = values.count(True), values.count(None)
        wins[mode] = [hits, hits+absent]
        unknown += absent
    low, high = wins["Normal"]
    bounds = {m: [low-wins[m][1], high-wins[m][0]] for m in CONTROLS}
    feasible = _verify(wins, bounds)
    x, y = bounds["Shuffle"], bounds["Silent"]
    area = (x[1]-x[0]+1)*(y[1]-y[0]+1)
    return dict(Planned=planned, Known=3*planned-unknown, Unknown=unknown, Wins=wins,
                Bounds=bounds, Feasible=feasible, Excluded=area-feasible)


def check_projection(group, control, old):
    count = group["Planned"]
    bounds = [str(Fraction(value, count)) for value in group["Bounds"][control]]
    if old["Control"] != control or old["Pairs"]["Planned"] != count or old["Bounds"] != bounds:
        raise ValueError(f"{control}: net projection disagrees with original comparison")


def review(directory):
    batch, audit, _, comparisons = evidence.verified_comparisons(directory, read_design(), evidence.example())
    result = {}
    for split, rule, metric in product(("Dev", "Holdout"), RULES, METRICS):
        arms = {m: [] for m in ("Normal", *CONTROLS)}
        # Visit each planned slot once per metric, not once per comparison table.
        for row in batch["Rows"]:
            slot = row["Slot"]
            if slot["Split"] != split or slot["Rule"] != rule or slot["Mode"] == "Free":
                continue
            record = row["Record"]
            hit = evidence.from_distances(slot, record)[metric] if record is not None else None
            arms[slot["Mode"]].append(hit)
        group = summarize(arms)
        for control in CONTROLS:
            old = comparisons["Comparisons"][f"{split}.{rule}.{control}.{metric}"]
            check_projection(group, control, old)
        result[f"{split}.{rule}.{metric}"] = group
    if sum(g["Known"] for g in result.values()) != len(METRICS)*audit["Counts"]["Known"]:
        raise ValueError("incorrect number of known outcomes")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved synchronous evidence directory")
    parser.add_argument("--net", type=int, nargs=2, metavar=("X", "Y"),
                        help="normal minus shuffle and normal minus silent, in wins")
    args = parser.parse_args()
    groups = review(args.directory)
    if args.net is not None:
        for group in groups.values():
            group["Query"] = dict(Net=args.net, Normal=normal_range(group["Wins"], *args.net))
    print(json.dumps(groups, indent=2))
