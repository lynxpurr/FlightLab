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


def reconstruct(row, freq):
    """Infer state transitions from the step counter and the outstanding task."""
    start, finish = row["Start"], row["Finish"]
    calls, frames, windows = row["Calls"], row["Frames"], row["Windows"]
    require(freq > 0 and 0 < row["Launch"] < start < finish <= row["Closed"], "episode clock")
    require(len(frames) >= 2 and start <= frames[0] <= frames[-1] <= finish and
            all(x < y for x, y in zip(frames, frames[1:])), "frame clock")
    require(calls and calls[-1]["End"] == finish, "last callback")
    require(len(windows) == (row["Tick"] + 5) // 6, "window count")
    samples = defaultdict(list)
    ms = 1000 / freq
    samples["frame"] = [(y-x)*ms for x, y in zip(frames, frames[1:])]
    counts = Counter()
    previous, pending, tick = start, False, 0
    for call in calls:
        begin, end = call["Begin"], call["End"]
        require(previous <= begin <= end and call["Tick"] == tick and call["Pending"] is pending, "poll clock")
        frame = bisect_right(frames, begin)
        require(frame == len(frames) or frames[frame] >= end, "frame inside physics poll")
        previous = end
        steps = call["Steps"]
        require(steps in (0, 1) and tick < row["Tick"], "skipped or excess step")
        if tick % 6 == 0:
            window = windows[tick // 6]
            sent, ready, apply = (window[k] for k in ("Dispatch", "Available", "Apply"))
            require(window["Tick"] == tick and sent <= ready <= apply, "window clock")
            if not pending:
                require(steps == 0 and begin <= sent <= end, "dispatch")
                category, pending = "dispatch", True
            elif not steps:
                category = "wait"
            else:
                require(begin <= apply <= end, "application")
                samples["to_ready"].append((ready-sent)*ms)
                samples["to_apply"].append((apply-sent)*ms)
                samples["ready_to_apply"].append((apply-ready)*ms)
                category, pending = "commit", False
        else:
            require(steps == 1 and not pending, "held action")
            category = "commit"
        require(call["InFlight"] is pending, "queue transition")
        counts[category] += 1
        samples["poll"].append((end-begin)*ms)
        tick += steps
    require(not pending and counts["dispatch"] == len(windows) and tick == row["Tick"] > 0, "final state")
    return counts, samples, (finish-start)/freq


def takeover(row, freq):
    # The hotkey can arrive either during a held action or with a new
    # request outstanding. A canceled request has no application timestamp.
    key, confirmed = row["Key"], row["Confirmed"]
    calls, frames = row["Calls"], row["Frames"]
    require(row["Finish"] == 0 and row["Start"] < key < confirmed <= row["Closed"]
            and row["Tick"] >= 12 and calls and frames, "takeover clock")
    require(key <= frames[-1] <= confirmed and all(x < y for x, y in zip(frames, frames[1:])),
            "missing HUD update")
    end = len(calls)
    while end and calls[end-1]["Steps"] == 0:
        end -= 1
    require(end and calls[-1]["End"] <= key, "post-takeover poll")
    finish = calls[end-1]["End"]
    reconstruct(dict(row, Calls=calls[:end], Frames=[t for t in frames if t <= finish], Finish=finish), freq)
    previous = finish
    for i, call in enumerate(calls[end:]):
        require(call["Tick"] == row["Tick"] and row["Tick"] % 6 == 0 and
                call["Pending"] is (i > 0) and call["InFlight"] is True and
                previous <= call["Begin"] <= call["End"] <= key, "canceled request")
        previous = call["End"]
    return end < len(calls)


def metadata(path, row, model_hash, freq):
    folder = row["Folder"]
    require(Path(folder).name == folder and folder.endswith("-coast-game-" + row["Session"]), "folder")
    root = path.parent / folder
    summary = json.loads(verified(root / "summary.json", row["SummaryHash"]))
    for field in ("Session", "Solver", "Policy", "ModelHash", "Case", "Seed", "Tick"):
        require(summary[field] == row[field], field)
    require(summary["Format"] == "FLY-002/coast-game-v1" and row["Case"] == "S5" and row["Seed"] == 52001
            and row["ModelHash"] == (None if row["Policy"] == "R" else model_hash), "condition")
    require(row["Retired"] == 0 and min(row[k] for k in ("GameBefore", "GameAfter", "WorkerBefore")) > 0,
            "process cleanup")
    for field, name in (("StateHash", "state.csv"), ("WorldHash", "world.jsonl"), ("WireHash", "wire.jsonl")):
        raw = verified(root / name, summary[field])
        if name == "wire.jsonl" and row["Role"] != "Takeover":
            exchanges = [json.loads(line) for line in raw.splitlines()]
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
    return summary


def cell(path, data, model_hash, sessions):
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
        summary = metadata(path, row, model_hash, freq)
        if row["Role"] == "Takeover":
            pending = takeover(row, freq)
            print(*ident, "takeover ms", round((row["Confirmed"]-row["Key"])*1000/freq, 4), "pending", pending)
            continue
        identity = (summary["StateHash"], summary["WorldHash"], summary["Score"])
        if baseline is None:
            baseline = identity
        require(identity == baseline, "trajectory drift")
        counts, values, effective = reconstruct(row, freq)
        print(*ident, i, row["Role"], "start/active/close s",
              *(round(x, 5) for x in ((row["Start"]-row["Launch"])/freq, effective,
                                      (row["Closed"]-row["Finish"])/freq)),
              "speed", round(row["Tick"]/120/effective, 5),
              "dispatch/wait/step", *(counts[k] for k in ("dispatch", "wait", "commit")),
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
    return ident


def audit(paths):
    require(len(paths) == 4, "four conditions required")
    docs = Path(__file__).resolve().parents[1] / "docs"
    pin = json.loads((docs / "flybrain-coast-model-v1.json").read_bytes())
    sessions, cells, periods = set(), set(), []
    settings = None
    for path in paths:
        raw = path.read_bytes()
        print("timing SHA-256", sha256(raw).hexdigest().upper())
        data = json.loads(raw)
        require(data["Format"] == "CT-07/baseline-v1" and data["Failure"] is None, path)
        render = data["Render"]
        require(render["Hz"] == 120 and render["Display"] != "headless" and render["TimeScale"] == 1, "display")
        if settings is None:
            settings = render, data["Frequency"]
            print("settings", settings)
        require(settings == (render, data["Frequency"]), "changed settings")
        cells.add(cell(path, data, pin["ModelHash"], sessions))
        periods.append((data["Rows"][0]["Launch"], data["Rows"][-1]["Closed"]))
    periods.sort()
    require(cells == CELLS and len(sessions) == 20, "matrix")
    require(all(a[1] < b[0] for a, b in zip(periods, periods[1:])), "overlapping runs")
    print("PASS CT-07 original schedule: 4 warmups, 12 measured episodes, 4 separate takeover probes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", type=Path, nargs=4)
    audit(parser.parse_args().logs)
