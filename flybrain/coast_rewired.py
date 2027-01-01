"""Serve a CT-05 W arm with the frozen Coast-B0 wire format and its own identity."""
import hashlib
import json
import math
from pathlib import Path
import sys
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import b1
import coast_fit_controls as fit
import coast_model as model
import coast_reserve
import coast_worker
from full import require
import rewire


def load(candidate, arm):
    spec = coast_reserve.plan()
    require(arm.name in ("W1", "W2", "W3"), "unknown graph")
    index = int(arm.name[1])-1
    file = arm.parent / "controls.json"
    sha = model.digest(file)
    require(sha == (arm.parent / "frozen.sha256").read_text("ascii"), "changed control manifest")
    controls = json.loads(file.read_bytes())
    require(controls["plan"] == coast_reserve.EXPECTED and controls["sources"] == fit.sources()
            and controls["parent"] == model.digest(candidate / "model.json"), "control source or parent mismatch")
    metadata = json.loads((candidate / "model.json").read_bytes())
    row = controls["rewired"][index]
    audit = row["audit"]
    require(row["arm"] == arm.name and audit["seed"] == spec["RewireSeeds"][index]
            and len(row["weights"]) == 9 and all(math.isfinite(v) for v in row["weights"]), "arm mismatch")
    target = arm / "targets.npy"
    require(model.digest(target) == row["target_file"], "changed target cache")
    targets = np.load(target, allow_pickle=False)
    identity, graph, dll = b1.base()
    require(identity == metadata["profile"] and metadata["sources"] == model.sources()
            and graph.dst.dtype == targets.dtype and targets.shape == graph.dst.shape
            and targets.flags.c_contiguous and rewire.sha(targets) == audit["targets"]
            and rewire.sha(graph.dst) == audit["original"] and rewire.sha(graph.w) == audit["weights"]
            and rewire.sha(graph.ids) == audit["ids"], "graph drift")
    graph.dst = targets
    graph.dst.flags.writeable = False
    mapping = metadata["mapping"]
    model.check_mapping(graph, mapping)
    brain = model.CoastBrain(b1.network(graph, dll, mapping["pairs"]), mapping, metadata["phase_seed"])
    fingerprint = hashlib.sha256((sha + "/" + arm.name).encode("ascii")).hexdigest().upper()
    return fingerprint, brain, row["weights"]


if __name__ == "__main__":
    sha, brain, weights = load(Path(sys.argv[1]), Path(sys.argv[2]))
    try:
        coast_worker.serve(sha, brain, weights)
    finally:
        brain.cpu.close()
