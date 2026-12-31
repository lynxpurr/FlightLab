"""Paired FLY-007 binary contrasts on symbolic plans. No model, layout or flight data."""
import argparse
from fractions import Fraction
from hashlib import sha256
from itertools import product
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_choice import check_cue, paired_counts
from intent_design import CELLS, RULES, fields, parse, read_design, slots
import intent_schedule


def crossed(grid):
    """Exact variance of a mean under independent resampling of whole rows and columns."""
    if not grid or not grid[0] or any(len(row) != len(grid[0]) for row in grid):
        raise ValueError("expected a nonempty rectangular contrast grid")
    n, m = len(grid), len(grid[0])
    groups = [Fraction(sum(row), m) for row in grid]
    fits = [Fraction(sum(col), n) for col in zip(*grid)]
    mean = sum(groups)/n
    result = dict(Mean=str(mean), ByGroup=list(map(str, groups)), ByFit=list(map(str, fits)), Variance=None)
    if n > 1 and m > 1:
        between_groups = sum((x-mean)**2 for x in groups)/n
        between_fits = sum((x-mean)**2 for x in fits)/m
        residual = sum((x-g-f+mean)**2 for row, g in zip(grid, groups) for x, f in zip(row, fits))/(n*m)
        result["Variance"] = str(between_groups/n + between_fits/m + residual/(n*m))
    return result


def exhaustive(grid):
    """Independent small-grid oracle: every ordered draw, with replacement."""
    n, m = len(grid), len(grid[0])
    if not (2 <= n <= 3 and 2 <= m <= 3):
        raise ValueError("enumeration is only for small test grids")
    count = total = squares = 0
    for rows in product(range(n), repeat=n):
        for cols in product(range(m), repeat=m):
            x = Fraction(sum(grid[i][j] for i in rows for j in cols), n*m)
            count += 1
            total += x
            squares += x*x
    mean = total/count
    return count, mean, squares/count-mean*mean


def selected(plan, split, rule, control):
    return [s for s in slots(plan) if s["Split"] == split and s["Rule"] == rule
            and s["Mode"] in ("Normal", control)]


def example(split="Holdout", rule="ATower", control="Shuffle", metric="Success"):
    """Hand-filled binary arithmetic example from §12.4.4, not a prediction."""
    raw = read_design()
    plan = parse(raw)
    rows = []
    signs = ((1, 1, 1), (1, 0, -1), (-1, -1, -1))
    groups = sorted(g["Id"] for g in plan["Groups"] if g["Original"] in plan["Splits"][split])
    for s in selected(plan, split, rule, control):
        normal = s["Mode"] == "Normal"
        left = s["Cell"][1] == "L"
        a = s["Cell"][0] == "A"
        sign = signs[groups.index(s["Group"])][plan["Fits"][rule].index(s["Fit"])]
        if control == "Silent" and not normal:
            delivered = [0, 0]
        else:
            first = a if normal or not left else not a
            delivered = [int(first), int(not first)]
        rows.append(dict(Slot=s, Delivered=delivered, Hit=left and sign == (1 if normal else -1)))
    return dict(Format="FLY-007/synthetic-scores-v1", DesignSHA256=sha256(raw).hexdigest(),
                Split=split, Rule=rule, Control=control, Metric=metric, Rows=rows)


def pair_scores(plan, batch, deliveries=None):
    split, rule, control = batch["Split"], batch["Rule"], batch["Control"]
    if (split not in ("Dev", "Holdout") or rule not in RULES or control not in ("Shuffle", "Silent")
            or batch["Metric"] not in ("Success", "Arrived") or not isinstance(batch["Rows"], list)):
        raise ValueError("invalid comparison")
    expected = selected(plan, split, rule, control)
    by_slot = {}
    keys = ("Slot", "Hit", "Delivered")
    if deliveries is not None:
        keys += ("Source",)
    for record in batch["Rows"]:
        fields(record, keys, "binary score")
        key = canonical(record["Slot"])
        if key in by_slot or (record["Hit"] is not None and type(record["Hit"]) is not bool):
            raise ValueError("duplicate slot or invalid outcome")
        check_cue(record["Delivered"])
        by_slot[key] = record
    if set(by_slot) != {canonical(s) for s in expected}:
        raise ValueError("missing or unexpected planned slot")

    if deliveries is not None:
        for key, row in by_slot.items():
            intent_schedule.check_delivery(row, deliveries[key])

    pairs = []
    for s in expected:
        if s["Mode"] != "Normal":
            continue
        normal = by_slot[canonical(s)]
        other = by_slot[canonical(dict(s, Mode=control))]
        intended = [1, 0] if s["Cell"][0] == "A" else [0, 1]
        received = other["Delivered"]
        if normal["Delivered"] != intended or (control == "Silent" and received != [0, 0]):
            raise ValueError("incorrect normal or silent delivery")
        if control == "Shuffle" and deliveries is None:
            # The original §12.4.4 hand table swaps only the tower-left cells.
            planned = intended[::-1] if s["Cell"][1] == "L" else intended
            if received != planned:
                raise ValueError("delivery differs from the planned tower-left exchange")
        pairs.append((s, normal["Hit"], other["Hit"], intended != received))
    return pairs, [by_slot[k] for k in sorted(by_slot)]


def arm_summary(pairs, arm, metric):
    # Pair cells inside a single direction. Only the crossed grid combines both directions.
    tables = {}
    for pair in pairs:
        s = pair[0]
        key = s["Group"], s["Fit"], s["View"]
        tables.setdefault(key, {})[s["Cell"]] = pair[arm]
    rows = [[table[c] for c in CELLS] for table in tables.values()]
    hits = {c: sum(table[c] is True for table in tables.values()) for c in CELLS}
    missing = {c: sum(table[c] is None for table in tables.values()) for c in CELLS}
    joint = paired_counts(rows) if metric == "Success" else None
    if joint is not None and joint.pop("ByCell") != list(hits.values()):
        raise ValueError("paired and per-cell counts disagree")
    return dict(PlannedPerCell=len(rows), Hits=hits, Missing=missing, Joint=joint)


def tally(pairs):
    counts = dict(Planned=0, Both=0, Neither=0, NormalOnly=0, ControlOnly=0, Missing=0)
    for _, normal, other, _ in pairs:
        counts["Planned"] += 1
        if normal is None or other is None:
            counts["Missing"] += 1
        elif normal == other:
            counts["Both" if normal else "Neither"] += 1
        else:
            counts["NormalOnly" if normal else "ControlOnly"] += 1
    return counts


def delivery_counts(pairs):
    return {"Changed": tally(p for p in pairs if p[3]), "Unchanged": tally(p for p in pairs if not p[3])}


def analyze(raw, batch):
    if isinstance(batch, dict) and batch.get("Format") == intent_schedule.SOURCED:
        return analyze_scheduled(intent_schedule.Schedule(raw), batch)
    return _analyze(parse(raw), sha256(raw).hexdigest(), batch, None)


def analyze_scheduled(schedule, batch):
    return _analyze(schedule.plan, schedule.digest, batch, schedule.by_slot)


def _analyze(plan, design_digest, batch, deliveries):
    fields(batch, ("Format", "DesignSHA256", "Split", "Rule", "Control", "Metric", "Rows"), "score batch")
    sourced = deliveries is not None
    expected = intent_schedule.SOURCED if sourced else "FLY-007/synthetic-scores-v1"
    if batch["Format"] != expected or design_digest != batch["DesignSHA256"]:
        raise ValueError("wrong score format or split declaration")
    pairs, ordered = pair_scores(plan, batch, deliveries)
    groups = sorted({s["Group"] for s, *_ in pairs})
    fits = sorted(plan["Fits"][batch["Rule"]])
    by_delivery = delivery_counts(pairs)
    totals = tally(pairs)
    totals["Changed"] = by_delivery["Changed"]["Planned"]
    arms = {"Normal": arm_summary(pairs, 1, batch["Metric"]),
            batch["Control"]: arm_summary(pairs, 2, batch["Metric"])}
    cells = {(g, f): [] for g in groups for f in fits}
    low = high = 0
    for s, normal, other, _ in pairs:
        # At the lower bound only unknown control outcomes succeed, and vice versa.
        low += int(normal is True)-int(other is not False)
        high += int(normal is not False)-int(other is True)
        delta = None if normal is None or other is None else int(normal)-int(other)
        cells[s["Group"], s["Fit"]].append(delta)
    if any(len(v) != 8 for v in cells.values()):
        raise ValueError("expected the two directions and all four cells")
    net = [[None if None in cells[g, f] else sum(cells[g, f]) for f in fits] for g in groups]
    effect = resamples = None
    if not totals["Missing"]:
        grid = [[Fraction(x, 8) for x in row] for row in net]
        effect = crossed(grid)
        if 2 <= len(groups) <= 3 and 2 <= len(fits) <= 3:
            resamples, mean, variance = exhaustive(grid)
            if (str(mean), str(variance)) != (effect["Mean"], effect["Variance"]):
                raise ValueError("crossed resampling disagrees with enumeration")
    report = dict(
        Format="FLY-007/sourced-effect-v1" if sourced else "FLY-007/paired-effect-v1",
        DesignSHA256=batch["DesignSHA256"],
        ScoresSHA256=sha256(canonical(dict(batch, Rows=ordered)).encode()).hexdigest(),
        Split=batch["Split"], Rule=batch["Rule"], Control=batch["Control"], Metric=batch["Metric"],
        Groups=groups, Fits=fits, Pairs=totals, ByDelivery=by_delivery, Arms=arms,
        Net=net, Effect=effect, Resamples=resamples,
        Bounds=[str(Fraction(x, len(pairs))) for x in (low, high)],
    )
    if sourced:
        report["DeliveryByCell"] = {
            c: delivery_counts([p for p in pairs if p[0]["Cell"] == c]) for c in CELLS
        }
    return report


def verify(raw, batch, saved):
    if canonical(json.loads(saved, object_pairs_hook=unique_keys)) != canonical(analyze(raw, batch)):
        raise ValueError("paired contrast report mismatch")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, nargs="?")
    parser.add_argument("--scores", type=Path, help="read a synthetic score table instead of the example")
    parser.add_argument("--design", type=Path, help="plan matching the supplied score table")
    parser.add_argument("--expect", help="require the previously recorded design SHA-256")
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--verify", action="store_true", help="check a saved report without writing")
    action.add_argument("--write-example", action="store_true", help="export the hand-filled input table")
    action.add_argument("--template", nargs=4, metavar=("SPLIT", "RULE", "CONTROL", "METRIC"),
                        help="export an unscored two-position template from the pinned design")
    args = parser.parse_args()
    if args.write_example or args.template:
        if not args.output or args.scores or args.design or args.expect is not None:
            parser.error("export requires a new output path and no input options")
        table = intent_schedule.template(*args.template) if args.template else example()
        print(save(table, args.output))
    else:
        raw = read_design(args.design, args.expect)
        scores = json.loads(args.scores.read_bytes(), object_pairs_hook=unique_keys) if args.scores else example()
        if args.verify:
            if not args.output:
                parser.error("--verify needs a report path")
            verify(raw, scores, args.output.read_bytes())
            print("PASS FLY-007 paired effect verification")
        else:
            r = analyze(raw, scores)
            print(save(r, args.output) if args.output else json.dumps(r, indent=2))
