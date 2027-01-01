"""Matched D control. Fit from the same two teacher files without simulating a brain."""

import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from full import require
from sparse import HERE, probe
from train_b1 import PLAN, PENALTIES, episodes, ridge, save


def fit(folder, output):
    model = json.loads((folder / "model.json").read_bytes())
    mapping = json.loads((folder / "mapping.json").read_bytes())
    plan = json.loads((folder / PLAN).read_bytes())
    require(model["plan"] == probe.digest(folder / PLAN), "wrong split")
    require(model["mapping"] == probe.digest(folder / "mapping.json"), "wrong normalization")
    require(model["axes"] == b1.AXES, "wrong readout axes")
    for name in ["b1.py", "train_b1.py"]:
        require(model["sources"][name] == probe.digest(HERE / name), "training drift")

    def samples(name):
        path = folder / (name + ".jsonl")
        require(model["teacher"][path.name] == probe.digest(path), "teacher mismatch")
        rows = [w for ep in episodes(folder, name, plan) for w in ep["Windows"]]
        obs = np.array([r["Observation"] for r in rows])[:, b1.INDICES]
        x = np.clip((obs - mapping["center"]) / mapping["scales"], -1, 1)
        return x, np.array([r["Target"] for r in rows])

    x, y = samples("train")
    xv, yv = samples("validation")
    scores = []
    for penalty in PENALTIES:
        error = np.clip(xv @ ridge(x, y, penalty), -1, 1) - yv
        scores.append(float(np.mean(np.sum(error**2, 0) / np.sum(yv**2, 0))))
    chosen = PENALTIES[int(np.argmin(scores))]
    save(
        output,
        dict(
            model=probe.digest(folder / "model.json"),
            source=probe.digest(Path(__file__)),
            penalties=PENALTIES,
            relative_mse=scores,
            chosen=chosen,
            parameters=sum(map(len, b1.AXES)),
            weights=ridge(x, y, chosen).tolist(),
        ),
    )


if __name__ == "__main__":
    fit(Path(sys.argv[1]), Path(sys.argv[2]))
