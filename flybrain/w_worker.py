"""Dedicated W process. Only the destination array and retrained readout differ from B1."""

import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
import full
import rewire
from sparse import HERE, probe


def load_candidate(root):
    def read(name):
        return json.loads((root / name).read_bytes(), object_pairs_hook=full.unique)

    m = read("model.json")
    mapping = read("mapping.json")
    frozen = read("frozen.json")
    for name in ("model.json", "mapping.json", "weights.json"):
        full.require(probe.digest(root / name) == frozen[name], "W file identity")
    identity, graph, dll = b1.base()
    pairs = np.array(mapping["pairs"])
    weights = np.asarray(read("weights.json"))
    full.require(
        m["profile"] == identity
        and m["version"] == "W"
        and m["plan"] == probe.digest(rewire.CONFIG) == rewire.EXPECTED
        and m["rewire_source"] == probe.digest(Path(rewire.__file__))
        and m["sources"]["b1.py"] == probe.digest(HERE / "b1.py")
        and m["weights"] == frozen["weights.json"]
        and m["mapping"] == frozen["mapping.json"]
        and weights.shape == (9, 4)
        and np.isfinite(weights).all()
        and pairs.shape == (18, 2)
        and len(np.unique(pairs)) == 36
        and graph.ids[pairs].astype(str).tolist() == mapping["ids"],
        "W identity or units",
    )
    audit = m["audit"]
    config = json.loads(rewire.CONFIG.read_bytes())
    full.require(audit["seed"] in config["RewireSeeds"], "unexpected W seed")
    # Reconstruct from the seed and verify every statistic including the destination digest.
    graph, actual = rewire.rewire(graph, audit["seed"], config["MinEdgeChange"], pairs)
    full.require(audit == actual, "W graph changed")
    return frozen, b1.Brain(b1.network(graph, dll, pairs), mapping), weights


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
                raw = b1.decode(stats["counts"], weights)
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
