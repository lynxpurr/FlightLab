"""Frozen v783 graph, alternate stimulus sites, and a count-only linear readout."""

import copy
import hashlib
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import full
from sparse import CPU, HERE, directory, probe

# SI units. Opposite channels share one feature scale and opposite readout signs.
INDICES = [0, 1, 2, 3, 5, 6, 7, 8, 10]
NAMES = [
    "height_error",
    "speed_error",
    "heading_error",
    "vertical",
    "bank",
    "omega_x",
    "omega_y",
    "omega_z",
    "lever",
]
AXES = [[0, 1, 3, 5, 8], [2, 4, 6, 7], [2, 4, 6, 7], [0, 1, 3, 5, 8]]
PULSES = np.zeros((9, 500), bool)
for size in range(1, 9):
    PULSES[size, np.arange(size) * 448 // size] = True


def base():
    identity, _, original = full.load()
    graph = original.graph
    original.close()
    dll = directory("FLIGHTLAB_BRAIN_HOME") / identity["build"] / "sparse.dll"
    return identity, graph, dll


def network(graph, dll, pairs):
    # The DLL uses the short refractory period only at the external stimulus sites.
    h = copy.copy(graph)
    h.inputs = np.array([p[0] for p in pairs], np.int32)
    h.inputs.flags.writeable = False
    return CPU(dll, h)


def drive(counts):
    return np.ascontiguousarray(PULSES[counts].T)


def decode(counts, weights):
    # Physical window is 50 ms, 8 pulses correspond to 160 Hz. No affine bias.
    hz = np.asarray(counts, dtype=np.float64).reshape(9, 2) * 20
    difference = (hz[:, 0] - hz[:, 1]) / 160
    return difference @ weights


class Brain:
    def __init__(self, cpu, mapping):
        self.cpu = cpu
        self.center = np.asarray(mapping["center"])
        self.scales = np.asarray(mapping["scales"])
        self.targets = np.array([row[1] for row in mapping["pairs"]])
        self.phase = None

    def reset(self, seed):
        self.cpu.reset()
        self.phase = np.random.default_rng(seed).random(9)

    def step(self, obs):
        ratios = (np.asarray(obs)[INDICES] - self.center) / self.scales
        # Carry the signed fraction between windows. At neutral no stimulus is injected.
        signed = np.clip(ratios, -1, 1) * 8 + self.phase
        whole = np.floor(signed).astype(np.int32)
        self.phase = signed - whole
        pulses = np.maximum(np.column_stack((whole, -whole)).ravel(), 0)
        spikes = self.cpu.advance(drive(pulses))
        hist = np.bincount(spikes[:, 0], minlength=self.cpu.graph.n)
        return dict(
            counts=hist[self.targets].tolist(),
            rates=(pulses * 20).tolist(),
            spike_count=len(spikes),
            active=int(np.count_nonzero(hist)),
            touched=self.cpu.touched,
            steps=500,
            brain_tick=self.cpu.tick,
            spikes_sha256=hashlib.sha256(spikes.tobytes()).hexdigest(),
        )


def load_candidate(folder):
    frozen = json.loads((folder / "frozen.json").read_bytes())
    for name in ["mapping.json", "weights.json", "model.json"]:
        full.require(probe.digest(folder / name) == frozen[name], "candidate fingerprint")
    model = json.loads((folder / "model.json").read_bytes())
    mapping = json.loads((folder / "mapping.json").read_bytes())
    weights = np.asarray(json.loads((folder / "weights.json").read_bytes()), dtype=float)
    identity, graph, dll = base()
    full.require(
        model["profile"] == identity
        and model["mapping"] == frozen["mapping.json"]
        and model["weights"] == frozen["weights.json"]
        and model["version"] == "B1"
        and model["sources"]["b1.py"] == probe.digest(HERE / "b1.py"),
        "candidate or CPU drift",
    )
    pairs = np.asarray(mapping["pairs"])
    full.require(
        pairs.shape == (18, 2)
        and len(np.unique(pairs)) == 36
        and pairs.min() >= 0
        and pairs.max() < graph.n
        and graph.ids[pairs].astype(str).tolist() == mapping["ids"]
        and weights.shape == (9, 4)
        and np.isfinite(weights).all(),
        "candidate dimensions",
    )
    return frozen, Brain(network(graph, dll, pairs), mapping), weights


def main():
    full.require(len(sys.argv) == 3 and sys.argv[1] == "b1", "B1 candidate directory required")
    root = Path(sys.argv[2])
    brain = None
    episodes = set()
    episode = None
    try:
        while line := sys.stdin.buffer.readline(full.LIMIT + 1):
            full.require(len(line) <= full.LIMIT and line.endswith(b"\n"), "framing")
            msg = json.loads(line.decode("utf8"), object_pairs_hook=full.unique)
            full.require(type(msg["v"]) is int and msg["v"] == 1, "version")
            kind = msg["type"]
            if kind == "hello" and brain is None:
                full.require(
                    msg["backend"] == "full"
                    and msg["window_us"] == 50000
                    and msg["strength_hz"] == 160,
                    "hello",
                )
                frozen, brain, weights = load_candidate(root)
                full.send(
                    "ready",
                    backend="full",
                    target="sparse-cpu",
                    model=frozen["model.json"],
                    mapping=frozen["mapping.json"],
                    window_us=50000,
                    dt_us=100,
                    strength_hz=160,
                    persistent=True,
                )
            elif kind == "reset" and brain is not None:
                episode = msg["episode"]
                full.require(
                    type(episode) is str
                    and episode.strip()
                    and episode not in episodes
                    and type(msg["seed"]) is int
                    and msg["ratio"] == 1
                    and msg["model"] == frozen["model.json"]
                    and msg["mapping"] == frozen["mapping.json"],
                    "reset",
                )
                episodes.add(episode)
                brain.reset(msg["seed"])
                seq = 0
                full.send("reset_ok", episode=episode)
            elif kind == "step" and episode:
                obs = msg["obs"]
                full.require(
                    msg["episode"] == episode
                    and type(msg["seq"]) is int
                    and msg["seq"] == seq
                    and type(msg["tick"]) is int
                    and msg["tick"] == 6 * seq
                    and brain.cpu.tick == 500 * seq,
                    "clock",
                )
                full.require(
                    type(obs) is list
                    and len(obs) == 12
                    and all(type(x) in (int, float) for x in obs)
                    and np.isfinite(obs).all()
                    and all(0 <= x <= 1 for x in obs[10:]),
                    "observation",
                )
                stats = brain.step(obs)
                raw = decode(stats["counts"], weights)
                full.send(
                    "action",
                    episode=episode,
                    seq=seq,
                    tick=6 * seq,
                    raw=raw.tolist(),
                    u=np.clip(raw, -1, 1).tolist(),
                    **stats,
                )
                seq += 1
            elif kind == "close" and brain is not None:
                brain.cpu.close()
                full.send("closed")
                return
            else:
                raise ValueError("request order")
        raise EOFError("missing close")
    finally:
        if brain is not None:
            brain.cpu.close()


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        full.send("error", code=type(exc).__name__, reason=str(exc)[:512])
        sys.exit(1)
