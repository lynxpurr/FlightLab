"""Coast-B0 fixed sensory projections, frozen CPU graph and count-only readout."""
import hashlib
import json
import math
from pathlib import Path
import sys

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import b1
from full import require
from sparse import HERE, probe

PLAN_HASH = "9C227BC1432F23489BC7A9B7F04D669B0F9431E735EDE272E1CB88B24958301C"
SOURCES = ("coast_model.py", "coast.py", "b1.py", "train_coast.py", "coast_worker.py")
FEATURES = ["heading_error", "yaw_rate", "single", "left", "right", "left_with_left",
            "right_with_left", "left_with_right", "right_with_right"]


def digest(path):
    return probe.digest(path).upper()


def plan():
    path = HERE.parent / "docs/flybrain-coast-train-v1.json"
    require(digest(path) == PLAN_HASH, "training plan changed")
    return json.loads(path.read_bytes())


def sources():
    return {name: digest(HERE / name) for name in SOURCES}


def sensory(values):
    """Current relative geometry only. No label, case, seed, action or crossing history."""
    require(len(values) == 38 and all(math.isfinite(x) for x in values), "coast observation")
    first, second = values[12:17], values[17:22]
    features = [values[2], values[7]] + [0.] * 7
    if not first[0]:
        return features

    def bearing(gate):
        return math.atan2(gate[1], max(160., gate[3] - 80.))

    if not second[0]:
        features[2] = bearing(first)
        return features
    features[3:5] = [bearing(first), bearing(second)]
    mid = (first[1] + second[1]) / 2
    band = (second[1] - first[1]) * .1
    speed = 100 - values[1]
    for slot in (22, 30):
        valid, dx, _, ds, dvx, _, dvs, _ = values[slot:slot+8]
        if not valid or ds < 0 or dvs >= 0:
            continue
        vx = dvx - speed * math.sin(values[2])
        x = dx if abs(vx) <= .25 * speed else dx + vx * ds / -dvs
        if x < mid - band:
            features[5:7] = features[3:5]
        if x > mid + band:
            features[7:9] = features[3:5]
    return features


def decode(counts, weights):
    require(len(counts) == 18 and all(type(n) is int and 0 <= n <= 23 for n in counts), "count bounds")
    yaw = sum((counts[2*i] - counts[2*i+1]) / 8 * weights[i] for i in range(9))
    require(math.isfinite(yaw), "nonfinite readout")
    return [0., 0., yaw, 0.]


def check_mapping(graph, mapping):
    pairs = np.asarray(mapping["pairs"])
    scales = np.asarray(mapping["scales"], float)
    require(pairs.shape == (18, 2) and pairs.dtype.kind in "iu" and len(np.unique(pairs)) == 36
            and pairs.min() >= 0 and pairs.max() < graph.n
            and graph.ids[pairs].astype(str).tolist() == mapping["ids"]
            and mapping["features"] == FEATURES and scales.shape == (9,)
            and np.isfinite(scales).all() and (scales > 0).all(), "invalid coast sensory mapping")


class CoastBrain:
    def __init__(self, cpu, mapping, seed):
        self.cpu = cpu
        self.targets = np.asarray(mapping["pairs"])[:, 1]
        self.scales = np.asarray(mapping["scales"])
        self.seed = seed

    def reset(self):
        self.cpu.reset()
        self.phase = np.random.default_rng(self.seed).random(9)

    def step(self, values):
        signal = np.clip(sensory(values) / self.scales, -1, 1) * 8 + self.phase
        whole = np.floor(signal).astype(np.int32)
        self.phase = signal - whole
        pulses = np.maximum(np.column_stack((whole, -whole)).ravel(), 0)
        spikes = self.cpu.advance(b1.drive(pulses))
        hist = np.bincount(spikes[:, 0], minlength=self.cpu.graph.n)
        return dict(counts=hist[self.targets].tolist(), rates=(pulses * 20).tolist(),
                    spike_count=len(spikes), active=int(np.count_nonzero(hist)), touched=self.cpu.touched,
                    steps=500, brain_tick=self.cpu.tick, spikes_sha256=hashlib.sha256(spikes.tobytes()).hexdigest())


def load(folder):
    spec = plan()
    file = folder / "model.json"
    sha = digest(file)
    require(sha == (folder / "frozen.sha256").read_text("ascii"), "coast model fingerprint")
    data = json.loads(file.read_bytes())
    require(data["version"] == spec["Candidate"] and data["plan"] == PLAN_HASH
            and data["sources"] == sources() and data["phase_seed"] == spec["PhaseSeed"]
            and len(data["weights"]) == 9 and all(math.isfinite(x) for x in data["weights"]), "coast model mismatch")
    identity, graph, dll = b1.base()
    require(data["profile"] == identity, "CPU build changed")
    check_mapping(graph, data["mapping"])
    cpu = b1.network(graph, dll, data["mapping"]["pairs"])
    return sha, CoastBrain(cpu, data["mapping"], data["phase_seed"]), data["weights"]
