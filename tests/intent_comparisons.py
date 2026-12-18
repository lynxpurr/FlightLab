"""Reconcile all 16 synthetic FLY-007 comparisons against their shared planned slots."""
import argparse
from collections import Counter
from hashlib import sha256
from itertools import product
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_design import RULES, fields, parse, read_design, reference
from intent_effect import analyze
from intent_schedule import SOURCED, template

METRICS = ("Success", "Arrived")
OPTIONS = ("Split", "Rule", "Control", "Metric")
COMBINATIONS = {".".join(values): values for values in
                product(("Dev", "Holdout"), RULES, ("Shuffle", "Silent"), METRICS)}


def templates():
    return {name: template(*selection) for name, selection in COMBINATIONS.items()}


def reconcile(raw, tables):
    fields(tables, COMBINATIONS, "comparison set")
    # Count references independently of the tables and the order of their rows.
    slots = {canonical(s): s["Mode"] for s in reference(parse(raw))
             if s["Mode"] in ("Normal", "Shuffle", "Silent")}
    expected = {(key, metric): 2 if mode == "Normal" else 1
                for key, mode in slots.items() for metric in METRICS}
    comparisons, values, seen = {}, {}, Counter()
    for name, selection in COMBINATIONS.items():
        table = tables[name]
        if (not isinstance(table, dict) or table.get("Format") != SOURCED
                or tuple(table.get(k) for k in OPTIONS) != selection):
            raise ValueError(f"wrong comparison in {name}")
        comparisons[name] = analyze(raw, table)
        for row in table["Rows"]:
            key = canonical(row["Slot"]), table["Metric"]
            if key in values and values[key] is not row["Hit"]:
                raise ValueError(f"conflicting shared normal outcome in {name}: {key[0]}")
            seen[key] += 1
            values[key] = row["Hit"]
    if seen != expected:
        raise ValueError("slot references differ from the comparison plan")
    counts = dict(Tables=len(tables), Rows=seen.total(), Slots=len(slots), Metrics=len(values),
                  ReusedNormal=seen.total()-len(values), Unknown=sum(v is None for v in values.values()))
    return dict(Format="FLY-007/comparisons-v1", DesignSHA256=sha256(raw).hexdigest(),
                Counts=counts, Comparisons=comparisons)


def verify(raw, tables, saved):
    result = reconcile(raw, tables)
    if canonical(json.loads(saved, object_pairs_hook=unique_keys)) != canonical(result):
        raise ValueError("combined comparison report mismatch")
    return result


def read_tables(directory):
    files = [p for p in directory.iterdir() if p.suffix.lower() == ".json"]
    if {p.name for p in files} != {name+".json" for name in COMBINATIONS}:
        raise ValueError("expected exactly the 16 named JSON tables")
    return {p.stem: json.loads(p.read_bytes(), object_pairs_hook=unique_keys) for p in files}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, nargs="?", help="combined report outside the input directory")
    parser.add_argument("--tables", type=Path, help="read 16 saved tables instead of the empty templates")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write-templates", type=Path, help="export the empty tables to a new directory")
    mode.add_argument("--verify", action="store_true", help="recompute a saved report read-only")
    args = parser.parse_args()
    if args.write_templates and (args.output or args.tables):
        parser.error("--write-templates only takes a new directory")
    if args.verify and not args.output:
        parser.error("--verify needs a report path")
    if args.tables and args.output and args.output.resolve().parent == args.tables.resolve():
        parser.error("keep the report outside the table directory")

    design = read_design()
    inputs = read_tables(args.tables) if args.tables else templates()
    if args.verify:
        report = verify(design, inputs, args.output.read_bytes())
    else:
        report = reconcile(design, inputs)
        if args.write_templates:
            args.write_templates.mkdir(parents=True, exist_ok=False)
            for name, table in inputs.items():
                save(table, args.write_templates/(name+".json"))
            if canonical(read_tables(args.write_templates)) != canonical(inputs):
                raise ValueError("saved tables differ from checked templates")
        if args.output:
            print(save(report, args.output))
    print("PASS FLY-007 comparison consistency", report["Counts"])
