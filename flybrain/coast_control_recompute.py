"""CT-05 CPU replay, including independent reconstruction of the three rewired graphs."""
from concurrent.futures import ProcessPoolExecutor
from collections import Counter
import json
from pathlib import Path
import sys
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import b1
from coast_audit import encode
import coast_model as model
from coast_recompute import recompute
import coast_reserve
import coast_rewired
from full import require
import rewire


def replay_local(folder, source, row, model_data, controls, shift):
    """Independently check the C# controls against Python encoding and B transcripts."""
    name = row["Id"]
    arm = name["Policy"]
    path = folder / name["Folder"] / "wire.jsonl"
    require(model.digest(path) == row["WireHash"], "changed control trace")
    if arm in ("P", "T"):
        replies = []
        with source.open(encoding="utf8") as stream:
            for line in stream:
                reply = json.loads(json.loads(line)["Reply"])
                if reply["type"] == "action":
                    replies.append(reply)
    phase = np.random.default_rng(model_data["phase_seed"]).random(9).tolist()
    require(phase == controls["phase"], "initial phase mismatch")
    scales = model_data["mapping"]["scales"]
    windows = 0
    same_history = True
    with path.open(encoding="utf8") as stream:
        for i, line in enumerate(stream):
            record = json.loads(line)
            require(record["sequence"] == i and record["arm"] == arm, "control order")
            if arm == "P":
                pulses = encode(record["values"], scales, phase)
                require(pulses == record["counts"], "pulse reconstruction")
                # Only compare with B on an identical input history. Equality of trajectories
                # is an experimental outcome, not a condition for a valid P flight.
                same_history = same_history and i < len(replies) and record["values"] == replies[i]["seen"]
                if same_history:
                    require([20*n for n in pulses] == replies[i]["neural"]["rates"], "stimulus mismatch")
            elif arm == "T":
                index = (i + shift) % len(replies)
                require(record["from"] == index and record["counts"] == replies[index]["neural"]["counts"],
                        "shifted source mismatch")
            elif arm == "S":
                require(record["counts"] == [0]*18, "nonzero silence")
            if arm == "D":
                x = [max(-1., min(1., v/s)) for v, s in zip(model.sensory(record["values"]), scales, strict=True)]
                require(all(abs(a-b) < 1e-14 for a, b in zip(record["signals"], x, strict=True)), "direct input")
                yaw = sum(a*b for a, b in zip(x, controls["direct"]["weights"], strict=True))
            else:
                yaw = model.decode(record["counts"], model_data["weights"])[2]
            require(abs(yaw-record["yaw"]) < 1e-14 and record["applied"] == max(-1., min(1., record["yaw"])),
                    "control command mismatch")
            windows += 1
    require(windows == (row["Score"]["Termination"]["Tick"] + 5)//6, "control window count")
    return windows


def replay_group(candidate, fit, arm, rows):
    if arm.startswith("W"):
        _, brain, weights = coast_rewired.load(candidate, fit / arm)
    else:
        _, brain, weights = model.load(candidate)
    try:
        return sum(recompute(brain, weights, folder, row) for folder, row in rows)
    finally:
        brain.cpu.close()


def audit_graphs(candidate, fit, controls, spec):
    metadata = json.loads((candidate / "model.json").read_bytes())
    _, graph, _ = b1.base()
    for row, seed in zip(controls["rewired"], spec["RewireSeeds"], strict=True):
        _, audit = rewire.rewire(graph, seed, spec["MinimumChange"], metadata["mapping"]["pairs"])
        require(audit == row["audit"], "cannot reproduce rewiring")
        features = fit / row["arm"] / "features"
        require({p.name: model.digest(p) for p in features.glob("*.jsonl")} == row["features"],
                "changed fitting features")
        print("Rebuilt", row["arm"], audit["targets"], flush=True)


def run(original, work, checksums):
    parent, regression, fresh, digest = checksums.split(":")
    spec = coast_reserve.plan()
    candidate, fit = original / "candidate", work / "fit"
    files = {original / "evaluation/summary.json": parent, work / "regression/summary.json": regression,
             work / "fresh/summary.json": fresh, fit / "controls.json": digest}
    require(all(model.digest(p) == h for p, h in files.items()), "inputs changed after replay")
    controls = json.loads((fit / "controls.json").read_bytes())
    require(controls["parent"] == model.digest(candidate / "model.json") and
            controls["plan"] == coast_reserve.EXPECTED, "parent mismatch")
    groups = {}
    local = Counter()
    metadata = json.loads((candidate / "model.json").read_bytes())
    for suite in ("regression", "fresh"):
        folder = work / suite
        batch = json.loads((folder / "summary.json").read_bytes())
        require(batch["Fit"] == digest and batch["Parent"] == controls["parent"], "batch mismatch")
        for row in batch["Episodes"]:
            key = row["Id"]
            arm = key["Policy"]
            if arm in ("Coast-B0", "M", "W1", "W2", "W3"):
                groups.setdefault((arm, key["Solver"]), []).append((folder, row))
            elif arm in ("P", "S", "T", "D"):
                source = folder if suite == "fresh" else original / "evaluation"
                wire = source / key["Folder"].replace(f"-{arm}-", "-Coast-B0-") / "wire.jsonl"
                local[arm] += replay_local(folder, wire, row, metadata, controls, spec["ShiftWindows"])
    print("Recomputed control windows", dict(local), flush=True)
    require(len(groups) == 10 and all(len(rows) == (60 if arm == "M" else 20)
                                      for (arm, _), rows in groups.items()), "incomplete CT-05 neural matrix")
    audit_graphs(candidate, fit, controls, spec)
    with ProcessPoolExecutor(max_workers=4) as pool:
        jobs = {key: pool.submit(replay_group, candidate, fit, key[0], rows) for key, rows in groups.items()}
        total = 0
        for key, task in jobs.items():
            count = task.result()
            print(*key, len(groups[key]), "episodes,", count, "windows", flush=True)
            total += count
    require(all(model.digest(p) == h for p, h in files.items()), "changed replay inputs")
    print("Recomputed 280 CT-05 episodes,", total, "neural windows")


if __name__ == "__main__":
    run(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3])
