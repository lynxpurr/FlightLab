"""AF-02: a frozen CPU network. The only sensory input is 18 pulse counts."""
import hashlib
import json
from pathlib import Path
import sys
import uuid

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import b1
from full import LIMIT, require, unique
from sparse import directory, probe


def receive():
    line = sys.stdin.buffer.readline(LIMIT + 1)
    require(len(line) <= LIMIT and line.endswith(b"\n"), "AF-02 framing")
    return json.loads(line, object_pairs_hook=unique)


def send(**fields):
    print(json.dumps(fields, separators=(",", ":"), allow_nan=False), flush=True)


def serve(cpu, targets):
    sessions = set()
    current = None
    seq = 0
    while True:
        msg = receive()
        require(type(msg) is dict, "AF-02 frame")
        if msg.keys() == {"Close"} and msg["Close"] is True:
            send(Closed=True)
            return
        if msg.keys() == {"Reset"}:
            current = msg["Reset"]
            require(type(current) is str and uuid.UUID(current).hex == current and current not in sessions, "AF-02 session")
            sessions.add(current)
            cpu.reset()
            seq = 0
            send(Session=current)
            continue
        require(current and msg.keys() == {"Session", "Window", "Pulses"}
                and msg["Session"] == current and type(msg["Window"]) is int
                and msg["Window"] == seq, "AF-02 clock")
        p = msg["Pulses"]
        require(type(p) is list and len(p) == 18 and all(type(n) is int and 0 <= n <= 8 for n in p)
                and not any(a and b for a, b in zip(p[::2], p[1::2])), "AF-02 input")
        spikes = cpu.advance(b1.drive(np.asarray(p)))
        hist = np.bincount(spikes[:, 0], minlength=cpu.graph.n)
        send(Session=current, Window=seq, Tick=cpu.tick, Counts=hist[targets].tolist(),
             Spikes=len(spikes), Digest=hashlib.sha256(spikes.tobytes()).hexdigest())
        seq += 1


def main():
    path = directory("FLIGHTLAB_BRAIN_B1") / "mapping.json"
    digest = probe.digest(path)
    require(digest == "3a4dfccf505124d3ed3b6f5bba21ad08dc22354bc0cdf8b3ff5ce7b49e503019",
            "expected the frozen B1 sites")
    mapping = json.loads(path.read_bytes())
    identity, graph, dll = b1.base()
    pairs = np.asarray(mapping["pairs"])
    require(pairs.shape == (18, 2) and graph.ids[pairs].astype(str).tolist() == mapping["ids"], "AF-02 sites")
    cpu = b1.network(graph, dll, pairs)
    try:
        send(Format="af02-pulses-v1", Model=identity["model"], Sites=digest)
        serve(cpu, pairs[:, 1])
    finally:
        cpu.close()


if __name__ == "__main__":
    main()
