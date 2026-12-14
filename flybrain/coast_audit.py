"""Same-input diagnostic after coast state replay. No graph or solver is loaded."""
from collections import Counter
import json
import math
from pathlib import Path
import sys
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from coast import flatten
from coast_model import digest, sensory, PLAN_HASH
from full import require


def encode(values, scales, phase):
    # Scalar counterpart to the vectorized CPU encoder. Never read the worker's pulses here.
    stimulus = []
    for i, value in enumerate(sensory(values)):
        scaled = max(-1., min(1., value / scales[i])) * 8 + phase[i]
        signed = math.floor(scaled)
        phase[i] = scaled - signed
        stimulus.extend((max(signed, 0), max(-signed, 0)))
    return stimulus


def compare(pulses, reply, weights):
    stats = reply["neural"]
    require([n * 20 for n in pulses] == stats["rates"], "stimulus does not match reconstructed observation")
    yaw = sum((pulses[2*i] - pulses[2*i+1]) * weights[i] / 8 for i in range(9))
    different = pulses != stats["counts"]
    return Counter(windows=1, nonzero=int(any(pulses)), unequal=int(different),
                   unequal_nonzero=int(any(pulses) and different), saturated=int(8 in pulses),
                   silent=int(not any(stats["counts"])), clipped=int(abs(stats["raw"][2]) > 1),
                   raw_changed=int(yaw != stats["raw"][2]), applied_changed=int(max(-1., min(1., yaw)) != reply["u"][2]))


def audit(candidate, folder, expected):
    file = folder / "summary.json"
    require(digest(file) == expected, "evaluation changed")
    summary = json.loads(file.read_bytes())
    require(summary["ModelHash"] == digest(candidate / "model.json") and summary["PlanHash"] == PLAN_HASH,
            "model or plan drift")
    model = json.loads((candidate / "model.json").read_bytes())
    groups = {}
    for row in summary["Episodes"]:
        key = row["Id"]
        if key["Policy"] != "Coast-B0":
            continue
        tag = ("regression" if key["Seed"] in range(52001, 52005) else "blind") + "-" + key["Solver"]
        counts = groups.setdefault(tag, Counter())
        phase = np.random.default_rng(model["phase_seed"]).random(9).tolist()
        path = folder / key["Folder"] / "wire.jsonl"
        require(digest(path) == row["WireHash"], "changed transcript")
        steps = 0
        with path.open(encoding="utf8") as stream:
            for line in stream:
                exchange = json.loads(line)
                req = json.loads(exchange["Request"])
                if req["type"] != "step":
                    continue
                require(req["seq"] == steps and req["episode"] == row["Session"], "decision order")
                values = flatten(req["obs"], req["scene"])
                pulses = encode(values, model["mapping"]["scales"], phase)
                counts.update(compare(pulses, json.loads(exchange["Reply"]), model["weights"]))
                steps += 1
        require(steps == (row["Score"]["Termination"]["Tick"] + 5)//6, "missing decision")
        counts["episodes"] += 1
    require(len(groups) == 4 and all(group["episodes"] == 20 for group in groups.values()), "incomplete matrix")
    return groups


if __name__ == "__main__":
    print(json.dumps(audit(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3]), indent=2))
