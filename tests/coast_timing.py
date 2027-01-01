"""Independently reconstruct CT-07 callback counts and wall-clock distributions."""
import argparse
from bisect import bisect_left, bisect_right
from collections import Counter, defaultdict
from hashlib import sha256
from itertools import product
import json
from math import ceil
from pathlib import Path

CELLS = set(product(("Native", "Chrono"), ("R", "Coast-B0")))
SCHEDULES = {"CT-07/baseline-v1": False, "CT-07/after-commit-v1": True}
ROLES = ["Warmup", "Timed", "Timed", "Timed", "Takeover"]


def require(test, location):
    if not test:
        raise ValueError(f"CT-07 mismatch: {location}")


def verified(path, digest):
    raw = path.read_bytes()
    require(sha256(raw).hexdigest().upper() == digest, path)
    return raw


def percentiles(samples):
    ordered = sorted(samples)
    require(ordered, "empty distribution")
    return [len(ordered)] + [round(ordered[ceil(p * len(ordered)) - 1], 4) for p in (.5, .95, .99, 1)]


def reconstruct(row, freq, after_commit=False, interrupted=False):
    """Rebuild one outstanding request, including an unapplied tail at takeover."""
    start = row["Start"]
    finish = row["Key"] if interrupted else row["Finish"]
    calls, frames, windows = row["Calls"], row["Frames"], row["Windows"]
    require(freq > 0 and 0 < row["Launch"] < start < finish <= row["Closed"], "episode clock")
    require(calls and (calls[-1]["End"] <= finish if interrupted else calls[-1]["End"] == finish),
            "last callback")
    require(len(frames) >= 2 and start <= frames[0] and (interrupted or frames[-1] <= finish) and
            all(x < y for x, y in zip(frames, frames[1:])), "frame clock")
    require(len(windows) == (row["Tick"] + 5) // 6, "window count")
    samples = defaultdict(list)
    ms = 1000 / freq
    samples["frame"] = [(y-x)*ms for x, y in zip(frames, frames[1:]) if y <= finish]
    counts = Counter()
    previous, pending, tick = start, False, 0
    for call in calls:
        begin, end = call["Begin"], call["End"]
        require(previous <= begin <= end and call["Tick"] == tick and call["Pending"] is pending, "poll clock")
        frame = bisect_right(frames, begin)
        require(frame == len(frames) or frames[frame] >= end, "frame inside physics poll")
        previous = end
        steps = call["Steps"]
        require(steps in (0, 1) and tick + steps <= row["Tick"], "skipped or excess step")
        if steps:
            if tick % 6 == 0:
                window = windows[tick // 6]
                sent, ready, apply = (window[k] for k in ("Dispatch", "Available", "Apply"))
                require(pending and window["Tick"] == tick and sent <= ready <= apply and
                        begin <= apply <= end, "application")
                samples["to_ready"].append((ready-sent)*ms)
                samples["to_apply"].append((apply-sent)*ms)
                samples["ready_to_apply"].append((apply-ready)*ms)
                pending = False
            require(not pending, "held action")
            tick += 1
            counts["commit"] += 1
            # A normal terminal boundary cannot start another window. An
            # input event between callbacks may cancel an already-sent one.
            dispatch = after_commit and tick % 6 == 0 and (tick < row["Tick"] or interrupted)
        else:
            require(tick % 6 == 0 and (tick < row["Tick"] or interrupted), "stall outside window")
            dispatch = not pending
            require(not dispatch or not after_commit or tick == 0, "late dispatch")
            if pending:
                counts["wait"] += 1
        if dispatch:
            if tick < row["Tick"]:
                sent = windows[tick // 6]["Dispatch"]
            else:
                # Original v1 logs had no precise timestamp for a canceled tail.
                sent = row.get("PendingDispatch", None if after_commit else begin)
            require(sent is not None and begin <= sent <= end, "dispatch outside callback")
            counts["combined" if steps else "dispatch"] += 1
            pending = True
        require(call["InFlight"] is pending, "queue transition")
        samples["poll"].append((end-begin)*ms)
    require((interrupted or not pending) and tick == row["Tick"] > 0 and
            counts["dispatch"] + counts["combined"] == len(windows) + int(pending), "final state")
    if "PendingDispatch" in row:
        require(pending == (row["PendingDispatch"] is not None), "orphaned dispatch")
    return counts, samples, (finish-start)/freq


def takeover(row, freq, after_commit=False):
    key, confirmed = row["Key"], row["Confirmed"]
    require(row["Finish"] == 0 and row["Start"] < key < confirmed <= row["Closed"]
            and row["Tick"] >= 12 and row["Frames"] and key <= row["Frames"][-1] <= confirmed,
            "missing HUD update")
    reconstruct(row, freq, after_commit, interrupted=True)
    return row["Calls"][-1]["InFlight"]


def metadata(path, row, model_hash, freq, after_commit):
    folder = row["Folder"]
    require(Path(folder).name == folder and folder.endswith("-coast-game-" + row["Session"]), "folder")
    root = path.parent / folder
    summary = json.loads(verified(root / "summary.json", row["SummaryHash"]))
    require(summary.get("AfterCommit", False) is after_commit, "schedule tag")
    for field in ("Session", "Solver", "Policy", "ModelHash", "Case", "Seed", "Tick"):
        require(summary[field] == row[field], field)
    require(summary["Format"] == "FLY-002/coast-game-v1" and row["Case"] == "S5" and row["Seed"] == 52001
            and row["ModelHash"] == (None if row["Policy"] == "R" else model_hash), "condition")
    require(row["Retired"] == 0 and min(row[k] for k in ("GameBefore", "GameAfter", "WorkerBefore")) > 0,
            "process cleanup")
    wire_hash = None
    for field, name in (("StateHash", "state.csv"), ("WorldHash", "world.jsonl"), ("WireHash", "wire.jsonl")):
        raw = verified(root / name, summary[field])
        if name == "wire.jsonl" and row["Role"] != "Takeover":
            exchanges = [json.loads(line) for line in raw.splitlines()]
            normalized = [[e[side].replace(row["Session"], "SESSION") for side in ("Request", "Reply")]
                          for e in exchanges]
            wire_hash = sha256(json.dumps(normalized).encode()).hexdigest()
            steps = [e for e in exchanges if json.loads(e["Request"])["type"] == "step"]
            require(len(steps) == len(row["Windows"]), "communication count")
            for msg, window in zip(steps, row["Windows"]):
                for side in ("Request", "Reply"):
                    packet = json.loads(msg[side])
                    require(packet["episode"] == row["Session"] and packet["tick"] == window["Tick"], side)
                elapsed = (window["Available"] - window["Dispatch"]) * 1000 / freq
                require(0 <= msg["ElapsedMs"] <= elapsed + .0001, "communication outside decision")
    require(summary["Windows"] == len(row["Windows"]) and summary["BranchTick"] is None, "summary windows")
    if row["Role"] == "Takeover":
        require(summary["End"] == "Takeover" and summary["Score"] is None, "takeover")
    else:
        require(summary["End"] == "Complete" and row["Key"] is None and row["Confirmed"] is None and
                summary["Score"]["Termination"]["Tick"] == row["Tick"], "incomplete trial")
    return summary, wire_hash


def cell(path, data, model_hash, sessions):
    after_commit = SCHEDULES[data["Format"]]
    rows, freq = data["Rows"], data["Frequency"]
    require([r["Role"] for r in rows] == ROLES, "warmup / measured / takeover order")
    ident = rows[0]["Solver"], rows[0]["Policy"]
    require(ident in CELLS, ident)
    totals = Counter()
    samples = defaultdict(list)
    baseline, last, wall = None, 0, 0
    before_frame = under_ms = slow = 0
    for i, row in enumerate(rows):
        require(row["Index"] == i and row["Launch"] > last and (row["Solver"], row["Policy"]) == ident,
                "mixed run")
        last = row["Closed"]
        require(row["Session"] not in sessions, "repeated session")
        sessions.add(row["Session"])
        summary, wire_hash = metadata(path, row, model_hash, freq, after_commit)
        if row["Role"] == "Takeover":
            pending = takeover(row, freq, after_commit)
            print(*ident, "takeover ms", round((row["Confirmed"]-row["Key"])*1000/freq, 4), "pending", pending)
            continue
        identity = (summary["StateHash"], summary["WorldHash"], summary["Score"], wire_hash)
        if baseline is None:
            baseline = identity
        require(identity == baseline, "trajectory drift")
        counts, values, effective = reconstruct(row, freq, after_commit)
        print(*ident, i, row["Role"], "start/active/close s",
              *(round(x, 5) for x in ((row["Start"]-row["Launch"])/freq, effective,
                                      (row["Closed"]-row["Finish"])/freq)),
              "speed", round(row["Tick"]/120/effective, 5),
              "dispatch-only/combined/wait/step", *(counts[k] for k in ("dispatch", "combined", "wait", "commit")),
              "first window ms", round(values["to_apply"][0], 4),
              "game before/after, worker start MiB", *(round(row[k]/2**20, 1)
                                                        for k in ("GameBefore", "GameAfter", "WorkerBefore")))
        if row["Role"] == "Timed":
            totals.update(counts)
            wall += effective
            # A burst of physics polls can precede the next render callback.
            # A wait poll need not cost an entire 1/120 s interval.
            for call in row["Calls"]:
                if call["Pending"] and call["Steps"] == 0:
                    sent = row["Windows"][call["Tick"] // 6]["Dispatch"]
                    frames = row["Frames"]
                    before_frame += bisect_left(frames, sent) == bisect_left(frames, call["Begin"])
                    under_ms += (call["Begin"] - sent) * 1000 < freq
            slow += sum((w["Available"] - w["Dispatch"]) * 120 > freq for w in row["Windows"])
            for k, v in values.items():
                samples[k].extend(v)
    print(*ident, dict(totals), "wall s", round(wall, 5), "speed", round(totals["commit"]/120/wall, 5))
    print("waits before next frame / under 1 ms, windows to ready > 1/120 s", before_frame, under_ms, slow)
    for key in ("frame", "poll", "to_ready", "to_apply", "ready_to_apply"):
        print(key, "N, p50/p95/p99/max ms", *percentiles(samples[key]))
    return ident, (baseline, totals["commit"]/120/wall)


def audit(paths):
    require(len(paths) == 4, "four conditions required")
    docs = Path(__file__).resolve().parents[1] / "docs"
    pin = json.loads((docs / "flybrain-coast-model-v1.json").read_bytes())
    sessions, cells, periods = set(), {}, []
    settings = schedule = None
    for path in paths:
        raw = path.read_bytes()
        print("timing SHA-256", sha256(raw).hexdigest().upper())
        data = json.loads(raw)
        schedule = schedule or data["Format"]
        require(data["Format"] == schedule and schedule in SCHEDULES and data["Failure"] is None, path)
        render = data["Render"]
        require(render["Hz"] == 120 and render["Display"] != "headless" and render["TimeScale"] == 1, "display")
        if settings is None:
            settings = render, data["Frequency"]
            print("settings", settings)
        require(settings == (render, data["Frequency"]), "changed settings")
        ident, result = cell(path, data, pin["ModelHash"], sessions)
        require(ident not in cells, "duplicate condition")
        cells[ident] = result
        periods.append((data["Rows"][0]["Launch"], data["Rows"][-1]["Closed"]))
    periods.sort()
    require(set(cells) == CELLS and len(sessions) == 20, "matrix")
    require(all(a[1] < b[0] for a, b in zip(periods, periods[1:])), "overlapping runs")
    print("PASS", schedule, "4 warmups, 12 measured episodes, 4 separate takeover probes")
    return schedule, settings, cells


def compare(original, changed):
    old_tag, old_settings, old = original
    new_tag, new_settings, new = changed
    require(not SCHEDULES[old_tag] and SCHEDULES[new_tag] and old_settings == new_settings, "comparison settings")
    require(set(old) == set(new) == CELLS, "comparison matrix")
    for ident in sorted(CELLS):
        prior, a = old[ident]
        current, b = new[ident]
        require(prior == current, ("changed trajectory, score or protocol", ident))
        print(*ident, "speed ratio change %", round((b / a - 1) * 100, 3))
    print("PASS CT-07 matched schedules: exact state, world, score and normalized messages")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", type=Path, nargs=4)
    parser.add_argument("--baseline", type=Path, nargs=4, help="four original scheduling logs for comparison")
    args = parser.parse_args()
    measured = audit(args.logs)
    if args.baseline:
        compare(audit(args.baseline), measured)
