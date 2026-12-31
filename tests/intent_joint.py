"""FLY-007 §12.4.19. Joint success, certain failure and unresolved four-cell evidence."""
import argparse
from itertools import product
from pathlib import Path

from exploration_drive_audit import canonical
from intent_choice import paired_counts
from intent_design import CELLS, RULES, read_design
import intent_evidence as evidence


GROUPS = dict(ChangeCue=((0, 2), (1, 3)), ChangeSide=((0, 1), (2, 3)), AllFour=((0, 1, 2, 3),))


def summarize(rows):
    """Rows are ordered AL, AR, BL, BR within one view and fit."""
    if not rows or any(len(row) != 4 or any(x is not None and type(x) is not bool for x in row)
                       for row in rows):
        raise ValueError("expected four planned successes, failures or missing values")
    result = {}
    for label, groups in GROUPS.items():
        counts = dict(Planned=len(rows)*len(groups), Success=0, Failed=0, Unknown=0)
        for row in rows:
            for indices in groups:
                values = [row[i] for i in indices]
                status = "Failed" if False in values else "Unknown" if None in values else "Success"
                counts[status] += 1
        result[label] = counts
    return result


def exhaustive():
    """Bound each partial result using all complete assignments and the original counter."""
    complete = {v: paired_counts([v[:4], v[4:]]) for v in product((True, False), repeat=8)}
    observed = completed = 0
    for cells in product((True, False, None), repeat=8):
        observed += 1
        report = summarize([cells[:4], cells[4:]])
        options = [(True, False) if x is None else (x,) for x in cells]
        outcomes = [complete[row] for row in product(*options)]
        completed += len(outcomes)
        for label, counts in report.items():
            hits = [r[label]["Success"] for r in outcomes]
            total = outcomes[0][label]["Planned"]
            if counts != dict(Planned=total, Success=min(hits), Failed=total-max(hits),
                              Unknown=max(hits)-min(hits)):
                raise ValueError(f"{cells}: incorrect bounds on {label}")
    return dict(Observed=observed, Completed=completed)


def compare(batch, tables):
    """Match all success table references to a verified snapshot before grouping once."""
    raw, groups = {}, {}
    for item in batch["Rows"]:
        slot, record = item["Slot"], item["Record"]
        if slot["Mode"] == "Free":
            continue
        hit = evidence.from_distances(slot, record)["Success"] if record is not None else None
        key = canonical(slot)
        if key in raw:
            raise ValueError("duplicate task in evidence")
        raw[key] = slot, hit
        arm = ".".join(slot[k] for k in ("Split", "Rule", "Mode"))
        unit = slot["Group"], slot["View"], slot["Fit"]
        cells = groups.setdefault(arm, {}).setdefault(unit, {})
        cells[slot["Cell"]] = hit

    for split, rule, control in product(("Dev", "Holdout"), RULES, ("Shuffle", "Silent")):
        name = f"{split}.{rule}.{control}.Success"
        expected = {k: hit for k, (s, hit) in raw.items() if s["Split"] == split and s["Rule"] == rule
                    and s["Mode"] in ("Normal", control)}
        for row in tables[name]["Rows"]:
            key = canonical(row["Slot"])
            if key not in expected or row["Hit"] is not expected.pop(key):
                raise ValueError(f"{name}: incorrect or repeated reference to {key}")
        if expected:
            raise ValueError(f"{name}: missing planned slots")

    if len(groups) != 12 or len(raw) != 720:
        raise ValueError("wrong number of task slots or conditions")
    report = {}
    for arm, units in sorted(groups.items()):
        size = 12 if arm.startswith("Dev.") else 18
        if len(units) != size or any(set(cells) != set(CELLS) for cells in units.values()):
            raise ValueError(f"{arm}: incomplete planned group")
        report[arm] = summarize([[cells[c] for c in CELLS] for cells in units.values()])
    return report


def review(directory):
    batch, _, tables = evidence.verified_snapshot(directory, read_design(), evidence.example())
    return compare(batch, tables)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved synchronous evidence directory")
    args = parser.parse_args()
    result = review(args.directory)
    for arm, counts in result.items():
        print(arm, counts)
    print("PASS FLY-007 synthetic joint checks", exhaustive())
