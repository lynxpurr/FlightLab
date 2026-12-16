"""CT-10 locked graph worker. Only model assets and an arm name are supplied."""
import hashlib
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
import coast_model as model
import coast_worker
from full import require, unique
from rewire import sha
from sparse import HERE

FROZEN = "DF67BE080E86FEE8E5C45A054E0AF9B94A0001E7D85FF6DED94EAE12EE3D03BE"


def registered(file, digest):
    require(model.digest(file) == digest, "changed CT-10 input: " + file.name)
    return json.loads(file.read_bytes(), object_pairs_hook=unique)


def load(candidate, directory, fit_file, arm):
    docs = HERE.parent / "docs"
    pin = registered(docs / "flybrain-coast-frozen-v1.json", FROZEN)
    spec = registered(docs / "flybrain-coast-signals-v1.json", pin["Plan"])
    source = registered(docs / "flybrain-coast-graphs-v1.json", spec["Dependencies"]["docs/flybrain-coast-graphs-v1.json"])
    parent = registered(candidate / "model.json", spec["Parent"])
    fit = registered(fit_file, pin["Fit"])
    label = arm.removesuffix("R")
    require(label in spec["LockedSeeds"] and arm in spec["Policies"] and fit["Plan"] == pin["Plan"]
            and fit["Commitment"] == pin["Commitment"] and fit["Parent"] == spec["Parent"]
            and fit["Graphs"] == spec["Graphs"] and fit["LockedSeeds"] == spec["LockedSeeds"]
            and parent["sources"] == model.sources() and parent["phase_seed"] == spec["PhaseSeed"],
            "wrong CT-10 policy")
    seed = spec["LockedSeeds"][label]
    target = np.memmap(directory / f"CT08-{seed}.i32", mode="r", dtype="<i4")
    require(sha(target) == source["KnownTargets"][str(seed)], "wrong CT-10 targets")
    identity, graph, dll = b1.base()
    original = source["Graph"]
    require(identity == parent["profile"] and graph.dst.shape == target.shape
            and sha(graph.dst) == original["Targets"] and sha(graph.ids) == original["Ids"]
            and sha(graph.w) == original["Weights"] and sha(np.diff(graph.row)) == original["OutDegree"],
            "wrong CT-10 source")
    graph.dst = target
    mapping = parent["mapping"]
    model.check_mapping(graph, mapping)
    weights = fit["Fits"][arm]["weights"] if arm.endswith("R") else parent["weights"]
    fingerprint = hashlib.sha256((pin["Fit"] + "/" + arm).encode("ascii")).hexdigest().upper()
    brain = model.CoastBrain(b1.network(graph, dll, mapping["pairs"]), mapping, parent["phase_seed"])
    return fingerprint, brain, weights


if __name__ == "__main__":
    digest, runner, weights = load(Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
    try:
        coast_worker.serve(digest, runner, weights)
    finally:
        runner.cpu.close()
