"""Preflight synthetic FLY-007 split declarations and count slots. No RNG or layout data."""
import argparse
from collections import Counter
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import re

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys

EXAMPLE = Path(__file__).resolve().parents[1] / "docs/flybrain-intent-design-example.json"
EXAMPLE_SHA256 = "b3ca9dfb0052db03470367abe9c4336c889ec886eff88f5b7c6f369e40c6ba79"
SPLITS = ("Train", "Dev", "Holdout")
RULES = ("ATower", "AArch")
CELLS = ("AL", "AR", "BL", "BR")
MODES = ("Normal", "Shuffle", "Silent", "Free")


def fields(obj, keys, where):
    if not isinstance(obj, dict) or set(obj) != set(keys):
        raise ValueError(f"wrong fields in {where}")


def identifier(value):
    if not isinstance(value, str) or not re.fullmatch(r"[A-Za-z0-9_-]{1,64}", value):
        raise ValueError("invalid symbolic identifier")
    return value


def validate(plan):
    fields(plan, ("Format", "Steps", "Window", "Groups", "Splits", "PreviouslySeen", "Fits", "SlotLimits"), "design")
    if (plan["Format"] != "FLY-007/synthetic-design-v1" or type(plan["Steps"]) is not int or plan["Steps"] < 1
            or type(plan["Window"]) is not int or plan["Window"] != 6):
        raise ValueError("wrong synthetic format or clock")
    fields(plan["Fits"], RULES, "fit seeds")
    fields(plan["Splits"], SPLITS, "partitions")
    fields(plan["SlotLimits"], SPLITS, "slot limits")
    if not isinstance(plan["Groups"], list) or not isinstance(plan["PreviouslySeen"], list):
        raise ValueError("expected group and history lists")
    seen = {identifier(item) for item in plan["PreviouslySeen"]}
    if len(seen) != len(plan["PreviouslySeen"]):
        raise ValueError("duplicate seen identifier")

    seeds = {}

    def reserve(value, role):
        if type(value) is not int or not 0 <= value < 2**32:
            raise ValueError(f"invalid seed for {role}")
        if value in seeds:
            raise ValueError(f"seed collision between {role} and {seeds[value]}")
        seeds[value] = role

    for rule in RULES:
        if not isinstance(plan["Fits"][rule], list) or not plan["Fits"][rule]:
            raise ValueError(f"missing fit seeds for {rule}")
        for seed in plan["Fits"][rule]:
            reserve(seed, rule)
    fits = len(plan["Fits"]["ATower"])
    if len(plan["Fits"]["AArch"]) != fits:
        raise ValueError("unbalanced number of fits")

    assigned = {}
    for split, members in plan["Splits"].items():
        if not isinstance(members, list) or not members:
            raise ValueError(f"missing members of {split}")
        for member in members:
            if identifier(member) in assigned:
                raise ValueError(f"duplicate assignment of {member}")
            assigned[member] = split

    groups, catalog = {}, set()
    for g in plan["Groups"]:
        fields(g, ("Id", "Original", "Mirror", "World", "Environment", "Shuffle"), "group")
        group = identifier(g["Id"])
        a, b = identifier(g["Original"]), identifier(g["Mirror"])
        if group in groups or a == b or catalog.intersection((a, b)):
            raise ValueError(f"duplicate group or member in {group}")
        catalog.update((a, b))
        if a not in assigned or b not in assigned or assigned[a] != assigned[b]:
            raise ValueError(f"{group}: missing member or split mirror pair")
        groups[group] = assigned[a]
        for role in ("World", "Environment", "Shuffle"):
            reserve(g[role], group+"."+role)
    if set(assigned) != catalog:
        raise ValueError("assignment outside group catalog")
    if any(assigned[x] != "Dev" for x in catalog & seen):
        raise ValueError("previously seen group outside development")
    for split, limit in plan["SlotLimits"].items():
        expected = len(plan["Splits"][split])*2*(4 if split == "Train" else fits*14)
        if type(limit) is not int or expected != limit:
            raise ValueError(f"{split}: expected {expected} slots")
    return groups


def parse(raw, expected=None):
    if expected is not None and sha256(raw).hexdigest() != expected:
        raise ValueError("design digest mismatch")
    plan = json.loads(raw, object_pairs_hook=unique_keys)
    validate(plan)
    return plan


def read_design(path=None, expected=None):
    raw = (path or EXAMPLE).read_bytes()
    if path is None and sha256(raw).hexdigest() != EXAMPLE_SHA256:
        raise ValueError("changed built-in synthetic design")
    parse(raw, expected=expected)
    return raw


def slots(plan):
    """One demo per cell and rule. Fits share demos and retain identity across evaluations."""
    splits = validate(plan)
    for g in sorted(plan["Groups"], key=lambda x: x["Id"]):
        split = splits[g["Id"]]
        for view, rule in product((g["Original"], g["Mirror"]), RULES):
            for fit in ([None] if split == "Train" else sorted(plan["Fits"][rule])):
                for mode in (("Demo",) if split == "Train" else MODES):
                    for cell in (("-L", "-R") if mode == "Free" else CELLS):
                        yield dict(Split=split, Group=g["Id"], View=view, Rule=rule, Fit=fit, Mode=mode, Cell=cell)


def reference(plan):
    """Expand from partition members using literal mode/cell blocks, independently of slots()."""
    owner = {g[k]: g["Id"] for g in plan["Groups"] for k in ("Original", "Mirror")}
    four = ["AL", "AR", "BL", "BR"]
    demos = [("Demo", c) for c in four]
    tests = list(product(("Normal", "Shuffle", "Silent"), four)) + [("Free", "-L"), ("Free", "-R")]
    for split, views in plan["Splits"].items():
        for rule, fits in plan["Fits"].items():
            block = [(None, demos)] if split == "Train" else [(fit, tests) for fit in fits]
            for fit, cells in block:
                for view, (mode, cell) in product(views, cells):
                    yield dict(Split=split, Group=owner[view], View=view, Rule=rule, Fit=fit, Mode=mode, Cell=cell)


def audit_slots(plan, rows):
    validate(plan)
    remaining = {canonical(row) for row in reference(plan)}
    for row in rows:
        key = canonical(row)
        if key not in remaining:
            raise ValueError(f"unexpected or repeated slot: {key}")
        remaining.remove(key)
    if remaining:
        raise ValueError(f"missing {len(remaining)} slots")


def inventory(raw, plan, rows):
    modes = {split: Counter() for split in SPLITS}
    keys = []
    for row in rows:
        modes[row["Split"]][row["Mode"]] += 1
        keys.append(canonical(row))
    totals = {k: sum(v.values()) for k, v in modes.items()}
    steps, window = plan["Steps"], plan["Window"]
    return dict(Format="FLY-007/design-audit-v1", DesignSHA256=sha256(raw).hexdigest(),
                SlotsSHA256=sha256("\n".join(sorted(keys)).encode()).hexdigest(),
                Groups={k: len(plan["Splits"][k])//2 for k in SPLITS},
                Slots=totals, ByMode={k: dict(v) for k, v in modes.items()},
                TotalSteps=len(keys)*steps, TotalWindows=len(keys)*((steps+window-1)//window))


def report(raw):
    plan = parse(raw)
    rows = list(slots(plan))
    audit_slots(plan, rows)
    return inventory(raw, plan, rows)


def verify(raw, saved):
    plan = parse(raw)
    keys = sorted(canonical(row) for row in reference(plan))
    groups = Counter(validate(plan).values())
    modes = {"Train": {"Demo": groups["Train"]*16}}
    for split in ("Dev", "Holdout"):
        blocks = groups[split]*2*sum(map(len, plan["Fits"].values()))
        modes[split] = dict(Normal=4*blocks, Shuffle=4*blocks, Silent=4*blocks, Free=2*blocks)
    total = sum(plan["SlotLimits"].values())
    expected = dict(Format="FLY-007/design-audit-v1", DesignSHA256=sha256(raw).hexdigest(),
                    SlotsSHA256=sha256("\n".join(keys).encode()).hexdigest(), Groups=dict(groups),
                    Slots=plan["SlotLimits"], ByMode=modes, TotalSteps=total*plan["Steps"],
                    TotalWindows=total*len(range(0, plan["Steps"], 6)))
    if canonical(json.loads(saved, object_pairs_hook=unique_keys)) != canonical(expected):
        raise ValueError("split or budget report mismatch")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, nargs="?")
    parser.add_argument("--design", type=Path, help="use a different synthetic declaration")
    parser.add_argument("--expect", help="require this SHA-256 for the supplied declaration")
    parser.add_argument("--verify", action="store_true", help="recompute an existing report read-only")
    args = parser.parse_args()
    raw = read_design(args.design, args.expect)
    if args.verify:
        if args.output is None:
            parser.error("--verify needs a report path")
        verify(raw, args.output.read_bytes())
        print("PASS FLY-007 synthetic design verification")
    else:
        result = report(raw)
        print(json.dumps(result, indent=2) if args.output is None else save(result, args.output))
