"""Pair only state-replayed coastal flights. Keep raw traces and the report outside Git."""
from collections import Counter, defaultdict
import csv
import hashlib
from itertools import zip_longest
import json
from pathlib import Path
import statistics
import struct
import sys
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import coast_reserve

BASE = "Coast-B0"
BATCHES = ("fresh", "previous", "public")
SOLVERS = ("Native", "Chrono")
SCENES = ("S1", "S2", "S3", "S4", "S5")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


def read(file, expected):
    raw = file.read_bytes()
    require(sha(raw) == expected, f"file changed after verification: {file.name}")
    return raw


def state_hash(raw, policy):
    # Normalize only the policy column, not positions, solver state, actions or errors.
    lines = raw.splitlines()
    require(lines[0].split(b",")[27:28] == [b"group"], "unexpected state schema")
    tag = b"," + policy.encode("ascii") + b","
    require(all(line.count(tag) == 1 for line in lines[1:]), "unexpected policy in state")
    return sha(raw.replace(tag, b",arm,"))


def decision_metrics(path, row):
    arm = row["Id"]["Policy"]
    actions = []
    clipped = silent = unequal = 0
    for raw in read(path, row["WireHash"]).splitlines():
        data = json.loads(raw)
        if arm in ("P", "S", "T", "D"):
            require(data["sequence"] == len(actions) and data["arm"] == arm, "local decision order")
            actions.append((0., 0., data["applied"], 0.))
            clipped += abs(data["yaw"]) > 1
            continue
        request = json.loads(data["Request"])
        reply = json.loads(data["Reply"])
        if request["type"] != "step":
            continue
        require(request["seq"] == len(actions) == reply["seq"], "external decision order")
        if arm == "M":
            require(request["scene"]["near"] == [[0]*8, [0]*8] and not any(reply["seen"][22:]), "unmasked body")
        require(len(reply["u"]) == 4, "action width")
        actions.append(tuple(reply["u"]))
        if arm != "R":
            stats = reply["neural"]
            silent += not any(stats["counts"])
            clipped += abs(stats["raw"][2]) > 1
            unequal += [20*n for n in stats["counts"]] != stats["rates"]
    require(len(actions) == (row["Score"]["Termination"]["Tick"] + 5)//6, "window count")
    variation = sum(abs(a[2]-b[2]) for a, b in zip(actions, actions[1:]))
    return actions, dict(windows=len(actions), clipped=clipped, silent=silent, unequal=unequal, variation=variation)


def trial(batch, directory, row):
    name = row["Id"]
    path = directory / name["Folder"]
    state = state_hash(read(path / "state.csv", row["StateHash"]), name["Policy"])
    actions, info = decision_metrics(path / "wire.jsonl", row)
    score = row["Score"]
    first, gap = score["FirstViolation"], score["Closest"]
    return (dict(batch=batch, engine=name["Solver"], case=name["Case"], seed=name["Seed"], arm=name["Policy"],
                 passed=score["Passed"], gates=score["Gates"], gap=gap["Metres"] if gap else None,
                 closest_tick=score["ClosestTick"], contact=score["ContactTick"] is not None,
                 first=first["Reason"] if first else "", first_tick=first["Tick"] if first else None,
                 first_object=score["FirstObject"], terminal=score["Termination"]["Reason"],
                 tick=score["Termination"]["Tick"], recovery_ticks=score["RecoveryTicks"], **info),
            state, row["WorldHash"], actions)


def action_comparison(baseline, actions):
    # CoastProtocol and CoastCounterfactual submit float Controls. Preserve both precisions.
    first = None
    count = 0
    maximum = 0.
    for i, (u, v) in enumerate(zip_longest(baseline, actions)):
        if u == v:
            continue
        if u is None or v is None:
            if first is None:
                first = i
            break
        count += 1
        maximum = max(maximum, *(abs(x-y) for x, y in zip(u, v, strict=True)))
        if first is None and struct.pack("<4f", *u) != struct.pack("<4f", *v):
            first = i
    return dict(first_action_window=first, same_actions=first is None,
                overlapping_windows=min(len(actions), len(baseline)),
                differing_double_windows=count, max_double_delta=maximum)


def compare(reference, other):
    b, state, world, baseline = reference
    arm, states, worlds, actions = other
    keys = ("batch", "engine", "case", "seed")
    require(b["arm"] == BASE and all(b[k] == arm[k] for k in keys), "mismatched pair")
    delta = arm["gap"] - b["gap"] if b["gap"] is not None and arm["gap"] is not None else None
    return dict(**{k: b[k] for k in keys}, arm=arm["arm"], b_pass=b["passed"], other_pass=arm["passed"],
                outcome=("both" if arm["passed"] else "b_only") if b["passed"] else
                        ("other_only" if arm["passed"] else "neither"),
                b_gates=b["gates"], gates=arm["gates"], gate_change=arm["gates"] != b["gates"],
                first=arm["first"], first_tick=arm["first_tick"], terminal=arm["terminal"], contact=arm["contact"],
                b_gap=b["gap"], gap=arm["gap"], gap_delta=delta,
                same_states=state == states, same_world=world == worlds, **action_comparison(baseline, actions))


def summarize(rows, pairs):
    result = []
    for key in dict.fromkeys((r["batch"], r["engine"], r["arm"]) for r in rows):
        group = [r for r in rows if (r["batch"], r["engine"], r["arm"]) == key]
        matched = [p for p in pairs if (p["batch"], p["engine"], p["arm"]) == key]
        require(len(group) == 20 and len(matched) == (0 if key[2] == BASE else 20), "invalid group size")
        per = {}
        for case in SCENES:
            subset = [r for r in group if r["case"] == case]
            require(len(subset) == 4, "incomplete scene")
            gaps = [r["gap"] for r in subset if r["gap"] is not None]
            per[case] = dict(passed=sum(r["passed"] for r in subset), contacts=sum(r["contact"] for r in subset),
                             min_gap=min(gaps, default=None), gates=Counter(r["gates"] for r in subset),
                             first=Counter(r["first"] for r in subset if r["first"]))
        passed = sum(r["passed"] for r in group)
        contacts = sum(r["contact"] for r in group)
        result.append(dict(batch=key[0], engine=key[1], arm=key[2], passed=passed, contacts=contacts, cases=per,
                           meets=passed >= 17 and contacts == 0 and min(i["passed"] for i in per.values()) >= 3,
                           paired=Counter(p["outcome"] for p in matched),
                           exact=sum(p["same_states"] and p["same_world"] and p["same_actions"] for p in matched),
                           mean_variation=statistics.mean(r["variation"] for r in group),
                           **{field: sum(r[field] for r in group) for field in ("windows", "clipped", "silent", "unequal")}))
    return result


def pair_matrix(items):
    cells = defaultdict(dict)
    for item in items:
        row = item[0]
        cell = cells[tuple(row[k] for k in ("batch", "engine", "case", "seed"))]
        require(row["arm"] not in cell, "duplicate control")
        cell[row["arm"]] = item
    spec = coast_reserve.plan()
    pairs = []
    require(len(cells) == 120, "missing layout")
    for key, cell in cells.items():
        expected = spec["FreshArms"] if key[0] == "fresh" else [BASE, *spec["RegressionArms"]]
        require(set(cell) == set(expected), "missing comparison")
        for name in expected:
            if name != BASE:
                pairs.append(compare(cell[BASE], cell[name]))
    require(len(pairs) == 520, "incomplete pair matrix")
    return pairs


def report(original, work, checksums):
    parent, previous, fresh, fit = checksums.split(":")
    dirs = (original / "evaluation", work / "regression", work / "fresh")
    batches = [json.loads(read(d / "summary.json", h)) for d, h in zip(dirs, (parent, previous, fresh))]
    controls = json.loads(read(work / "fit/controls.json", fit))
    require(controls["plan"] == coast_reserve.EXPECTED and controls["parent"] == batches[0]["ModelHash"]
            and all(b["Fit"] == fit and b["Parent"] == controls["parent"] for b in batches[1:]), "fit drift")
    items = []
    for index, (directory, batch) in enumerate(zip(dirs, batches)):
        for row in batch["Episodes"]:
            if index == 0 and row["Id"]["Policy"] != BASE:
                continue
            seed = row["Id"]["Seed"]
            label = "fresh" if index == 2 else "public" if 52001 <= seed <= 52004 else "previous"
            items.append(trial(label, directory, row))
    pairs = pair_matrix(items)
    rows = [t[0] for t in items]
    groups = summarize(rows, pairs)
    require(len(groups) == 32 and len(rows) == 640, "incomplete results")
    summary = dict(format="coast-controls-v1", sources=checksums, groups=groups)
    out = work / "reports" / uuid.uuid4().hex
    out.mkdir(parents=True)
    for file, data in (("episodes", rows), ("pairs", pairs)):
        with (out / (file + ".csv")).open("x", encoding="utf-8-sig", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=list(data[0]))
            writer.writeheader()
            writer.writerows(data)
    (out / "summary.json").write_text(json.dumps(summary, indent=2, allow_nan=False), "utf-8")
    template = Path(__file__).with_name("coast_controls.html").read_text("utf-8")
    payload = json.dumps(dict(groups=groups, pairs=pairs), allow_nan=False).replace("<", "\\u003c")
    (out / "index.html").write_text(template.replace("/*DATA*/", payload), "utf-8")
    print("CT-05 report", out)


if __name__ == "__main__":
    report(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3])
