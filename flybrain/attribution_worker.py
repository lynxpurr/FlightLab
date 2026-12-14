"""Verify AT-14 archives or evaluate a locked network. No observation, readout or scenario data on the pipe."""

import hashlib
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import attribution as study
import b1
from full import require, unique
from sparse import HERE, probe


def verify(folder, file, proof):
    source = study.read(folder / "source.json")
    checked = study.read(proof)
    require(source["Proof"] == probe.digest(proof)
            and source["Graphs"] == {str(g["Seed"]): g for g in checked["Graphs"]}
            and source["Archives"] == {a["Engine"]: a["Manifest"] for a in checked["Archive"]},
            "changed AT-12/13 evidence")
    for name in ("attribution.py", "locked_rewire.py", "rewire.py", "b1.py", "train_b1.py"):
        require(source["Sources"][name] == probe.digest(HERE / name), "source drift " + name)
    x, y, ref, keys = study.inputs(file, proof)
    with np.load(folder / "inputs.npz", allow_pickle=False) as data:
        require(source["Keys"] == keys and np.array_equal(data["stimulus"], x)
                and np.array_equal(data["labels"], y) and np.array_equal(data["reference"], ref),
                "changed training or comparison inputs")
    actual = {tag: study.evaluate(tag, folder, False) for tag in study.TAGS}
    require(actual == study.read(folder / "frozen.json"), "incomplete or changed fits")
    print("Verified training inputs, readouts and paired AT-14 diagnostics")


def serve(folder, tag):
    require(tag in study.TARGETS, "unregistered seed")
    _, meta, mapping = study.parent()
    model = folder / tag / "model.json"
    identity = probe.digest(model)
    require(study.read(folder / "frozen.json")[tag] == identity, "unfrozen candidate")
    graph, dll, audit = study.graph_for(tag, mapping, meta)
    require(audit == study.read(model)["Graph"], "graph reconstruction mismatch")
    indices = np.array(mapping["pairs"])[:, 1]
    with b1.network(graph, dll, mapping["pairs"]) as cpu:
        print(json.dumps(["locked-counts-v1", identity, audit["Targets"]]), flush=True)
        seq = None
        while line := sys.stdin.buffer.readline(1025):
            require(len(line) <= 1024 and line.endswith(b"\n"), "framing")
            request = json.loads(line, object_pairs_hook=unique)
            if request == "close":
                print('"closed"', flush=True)
                return
            if request == "reset":
                cpu.reset()
                seq = 0
                print('"ready"', flush=True)
                continue
            k, pulses = request
            require(type(k) is int and k == seq and cpu.tick == k * 500, "network clock")
            require(type(pulses) is list and len(pulses) == 18
                    and all(type(v) is int and 0 <= v <= 8 for v in pulses)
                    and not any(a * b for a, b in zip(pulses[::2], pulses[1::2])), "invalid stimulus")
            spikes = cpu.advance(b1.drive(pulses))
            counts = np.bincount(spikes[:, 0], minlength=graph.n)[indices]
            print(json.dumps(dict(Seq=k, Tick=cpu.tick, Counts=counts.tolist(), Spikes=len(spikes),
                                  Hash=hashlib.sha256(spikes.tobytes()).hexdigest())), flush=True)
            seq += 1
        raise EOFError("missing close")


if __name__ == "__main__":
    if sys.argv[1] == "verify":
        verify(*map(Path, sys.argv[2:]))
    elif sys.argv[1] == "serve":
        serve(Path(sys.argv[2]), sys.argv[3])
    else:
        raise ValueError("unknown operation")
