"""Replay the decisions in a CT-10 batch on CPU after C# state and scene replay."""
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from coast import coast_rule
from coast_audit import encode
import coast_model as model
import coast_pair_report as paired
from coast_signal_report import command
import coast_signals as signals
from full import require


def local(arm, folder, row, fit):
    phase = fit["Phase"].copy()
    scales = fit["Scales"]
    weights = fit["Fits"]["D" if arm == "D" else "B0"]["weights"]
    wire = folder / row["Id"]["Folder"] / "wire.jsonl"
    lines = paired.read(wire, row["WireHash"]).splitlines()
    require(len(lines) == signals.length(row), "local window count")
    for i, line in enumerate(lines):
        msg = json.loads(line)
        require(msg["sequence"] == i and msg["tick"] == 6*i and msg["session"] == row["Session"]
                and msg["arm"] == arm, "local order")
        if arm == "P":
            pulses = encode(msg["values"], scales, phase)
            require(pulses == msg["counts"], "CT-10 direct pulses")
            yaw = command(pulses, weights, direct=True)["Raw"]
        else:
            sensory = model.sensory(msg["values"])
            yaw = 0.
            for value, scale, saved, weight in zip(sensory, scales, msg["signals"], weights, strict=True):
                x = max(-1., min(1., value/scale))
                require(abs(saved-x) < 1e-14, "CT-10 direct signal")
                yaw += x*weight
        require(abs(yaw-msg["yaw"]) < 1e-14 and msg["applied"] == max(-1., min(1., msg["yaw"]))
                and np.float32(max(-1., min(1., yaw))) == np.float32(msg["applied"]), "CT-10 control drift")


def replay(candidate, graphs, fit_file, batch, digest, jobs):
    spec, saved = paired.checked(batch, digest)
    require(spec == signals.plan() and 1 <= jobs <= 8, "CT-10 recompute settings")
    pin = json.loads(paired.read(paired.DOCS / "flybrain-coast-frozen-v1.json", paired.FREEZE))
    fit = json.loads(paired.read(fit_file, pin["Fit"]))
    require(model.digest(candidate / "model.json") == spec["Parent"], "wrong CT-10 candidate")
    original = candidate.parent
    parent = signals.frozen_parent(original, spec)
    networks, dll = signals.load_graphs(original, graphs, spec, parent)
    mapping = parent["mapping"]

    def check(row):
        arm = row["Id"]["Policy"]
        if arm in ("P", "D"):
            local(arm, batch, row, fit)
        elif arm in ("R", "Z"):
            for values, reply in signals.inputs(batch, row):
                expected = coast_rule(values) if arm == "R" else [0]*4
                require(reply["u"] == expected, "changed rule or zero action")
        else:
            label = "B0" if arm == paired.BASE else arm.removesuffix("R")
            weights = fit["Fits"][arm]["weights"] if arm.endswith("R") else parent["weights"]
            phase = fit["Phase"].copy()
            with b1.network(networks[label], dll, mapping["pairs"]) as cpu:
                brain = model.CoastBrain(cpu, mapping, spec["PhaseSeed"])
                brain.reset()
                for i, (values, reply) in enumerate(signals.inputs(batch, row)):
                    stats = brain.step(values)
                    signals.confirm(stats, encode(values, mapping["scales"], phase), i)
                    signals.reproduce(stats, reply, weights)
        return arm, signals.length(row)

    totals = Counter()
    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for i, (arm, windows) in enumerate(pool.map(check, saved["Episodes"]), 1):
            totals[arm] += windows
            if i % 40 == 0:
                print("Verified", i, "episodes", arm, totals[arm], "windows", flush=True)
    require(model.digest(batch / "summary.json") == digest, "changed manifest")
    print("PASS CT-10 CPU", sum(totals.values()), "windows, neural",
          sum(n for k, n in totals.items() if k not in ("R", "Z", "P", "D")))


if __name__ == "__main__":
    replay(*(Path(name).resolve() for name in sys.argv[1:5]), sys.argv[5], int(sys.argv[6]))
