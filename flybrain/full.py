"""Long-lived CPU worker. stdout is reserved for protocol v1."""

import json
import math
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import adapter
from sparse import CPU, Graph, directory, HERE, SOURCES, probe

LIMIT = 65536


def require(condition, message):
    if not condition:
        raise ValueError(message)


def send(kind, **values):
    line = json.dumps(dict(v=1, type=kind, **values), allow_nan=False).encode() + b"\n"
    require(len(line) <= LIMIT, "line length")
    sys.stdout.buffer.write(line)
    sys.stdout.buffer.flush()


def load():
    root = directory("FLIGHTLAB_BRAIN_HOME")
    current = json.loads((root / "active.json").read_bytes())
    folder = (root / current["build"]).resolve()
    require(folder.parent == root, "build location")
    model = folder / "model.json"
    require(probe.digest(model) == current["model"], "model hash")
    meta = json.loads(model.read_bytes())
    require(
        meta["sources"] == {x: probe.digest(HERE / x) for x in SOURCES}
        and meta["inputs"] == probe.FILES
        and meta["numpy"] == np.__version__
        and meta["python"] == sys.version.split()[0],
        "run prepare again",
    )
    for f in ("sparse.dll", "mapping.json", "validation.json"):
        require(probe.digest(folder / f) == meta[f], f)
    require(meta["mapping.json"] == current["mapping"], "mapping hash")
    mapping = json.loads((folder / "mapping.json").read_bytes())
    graph = Graph(directory("FLIGHTLAB_BRAIN_DATA"))
    return current, mapping, CPU(folder / "sparse.dll", graph)


def unique(pairs):
    obj = dict(pairs)
    require(len(obj) == len(pairs), "duplicate property")
    return obj


def main():
    ready = False
    episodes = set()
    episode = None
    cpu = None
    try:
        while line := sys.stdin.buffer.readline(LIMIT + 1):
            require(len(line) <= LIMIT and line.endswith(b"\n"), "framing")
            msg = json.loads(line.decode("utf8"), object_pairs_hook=unique)
            require(type(msg["v"]) is int and msg["v"] == 1, "version")
            kind = msg["type"]
            if kind == "hello" and not ready:
                strength = msg["strength_hz"]
                require(
                    msg["backend"] == "full"
                    and msg["window_us"] == 50000
                    and type(strength) is int
                    and strength in adapter.STRENGTHS
                    and sys.argv[1:] == [f"full-{strength}", ""],
                    "capabilities",
                )
                identity, mapping, cpu = load()
                ready = True
                send(
                    "ready",
                    backend="full",
                    target="sparse-cpu",
                    model=identity["model"],
                    mapping=identity["mapping"],
                    window_us=50000,
                    dt_us=100,
                    strength_hz=strength,
                    persistent=True,
                )
            elif kind == "reset" and ready:
                episode = msg["episode"]
                require(
                    type(episode) is str
                    and episode.strip()
                    and episode not in episodes
                    and msg["model"] == identity["model"]
                    and msg["mapping"] == identity["mapping"]
                    and type(msg["seed"]) is int
                    and msg["ratio"] == 1,
                    "reset",
                )
                episodes.add(episode)
                cpu.reset()
                rng = np.random.default_rng(msg["seed"])
                seq = 0
                send("reset_ok", episode=episode)
            elif kind == "step" and episode:
                require(
                    msg["episode"] == episode
                    and type(msg["seq"]) is int
                    and msg["seq"] == seq
                    and type(msg["tick"]) is int
                    and msg["tick"] == 6 * seq
                    and cpu.tick == 500 * seq,
                    "clock",
                )
                obs = msg["obs"]
                require(
                    type(obs) is list
                    and len(obs) == 12
                    and all(type(x) in (int, float) and math.isfinite(x) for x in obs)
                    and all(0 <= x <= 1 for x in obs[10:]),
                    "observation",
                )
                result = adapter.step(cpu, mapping, rng, obs, strength)
                send("action", episode=episode, seq=seq, tick=6 * seq, **result)
                seq += 1
            elif kind == "close" and ready:
                cpu.close()
                send("closed")
                return
            else:
                raise ValueError("request order")
        raise EOFError("missing close")
    finally:
        if cpu:
            cpu.close()


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        send("error", code=type(exc).__name__, reason=str(exc)[:512])
        sys.exit(1)
