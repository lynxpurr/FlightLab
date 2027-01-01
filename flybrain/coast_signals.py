"""CT-09 same-input neural collection. No fitting or access to CT-10 layouts."""
from concurrent.futures import ThreadPoolExecutor
import copy
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from coast import flatten
from coast_audit import encode
import coast_graphs as graphs
import coast_model as model
from full import require, unique
from sparse import HERE, directory

PLAN = HERE.parent / "docs/flybrain-coast-signals-v1.json"
EXPECTED = "4B7EF584343A762B0FF258017AD0BE6F4BC5FA2BB3586745B6DE6CFEAB219FA9"


def plan():
    require(model.digest(PLAN) == EXPECTED, "CT-09 protocol changed")
    spec = graphs.read(PLAN)
    for path, digest in spec["Dependencies"].items():
        require(model.digest(HERE.parent / path) == digest, f"changed dependency {path}")
    source = graphs.read_plan()
    train = model.plan()
    require(list(spec["LockedSeeds"].values()) == source["Rewire"]["Seeds"]
            and spec["Parent"] == source["ModelHash"] and spec["PhaseSeed"] == train["PhaseSeed"]
            and spec["Ridge"] == train["Ridge"] and spec["Steps"] == train["NeuralSteps"], "registration drift")
    return spec


def frozen_parent(original, spec):
    candidate = original / "candidate"
    require(model.digest(candidate / "model.json") == spec["Parent"], "unexpected CT-04 candidate")
    return graphs.parent(graphs.read_plan(), candidate, directory("FLIGHTLAB_BRAIN_B1") / "mapping.json")


def evidence(original, spec, diagnostic):
    name, field, file = (("evaluation", "Evaluation", "summary.json") if diagnostic
                         else ("teacher", "Teacher", "teacher.json"))
    folder = original / name
    require(model.digest(folder / file) == spec[field], "changed " + name)
    batch = graphs.read(folder / file)
    require(batch["PlanHash"] == model.PLAN_HASH, "wrong CT-04 plan")
    if diagnostic:
        require(batch["ModelHash"] == spec["Parent"] and batch["Registered"], "unregistered evaluation")
        groups = {"Diagnostic": [r for r in batch["Episodes"] if r["Id"]["Policy"] == "Coast-B0"]}
    else:
        groups = {split: batch[split] for split in ("Train", "Validation")}
    for split, rows in groups.items():
        require([len(rows), sum(length(row) for row in rows)] == spec["Splits"][split], "incomplete " + split)
        for row in rows:
            yield split, folder, row


def length(row):
    return (row["Score"]["Termination"]["Tick"] + 5) // 6


def inputs(folder, row):
    name = row["Id"]["Folder"]
    path = folder / name / "wire.jsonl"
    require(model.digest(path) == row["WireHash"], "wire hash " + name)
    seq = 0
    with path.open(encoding="utf8") as stream:
        for line in stream:
            pair = json.loads(line)
            req = json.loads(pair["Request"])
            if req["type"] != "step":
                continue
            reply = json.loads(pair["Reply"])
            values = flatten(req["obs"], req["scene"])
            require(req["episode"] == reply["episode"] == row["Session"]
                    and req["seq"] == reply["seq"] == seq and req["tick"] == reply["tick"] == 6*seq
                    and values == reply["seen"] and seq < length(row), "wrong input clock " + name)
            yield values, reply
            seq += 1
    require(seq == length(row), "missing observations " + name)


def confirm(stats, pulses, index):
    counts = stats["counts"]
    require(len(counts) == len(pulses) == 18 and all(type(n) is int and 0 <= n <= 23 for n in counts)
            and stats["steps"] == 500 and stats["brain_tick"] == (index + 1)*500
            and stats["rates"] == [n*20 for n in pulses], "stimulus or clock mismatch")


def reproduce(stats, reply, weights):
    raw = model.decode(stats["counts"], weights)
    require(dict(raw=raw, **stats) == reply["neural"]
            and [max(-1., min(1., x)) for x in raw] == reply["u"], "B0 replay mismatch")


def collect_episode(graph, dll, parent, label, episode, out):
    split, folder, row = episode
    name = row["Id"]["Folder"]
    file = out / label / (name + ".jsonl")
    mapping, seed = parent["mapping"], parent["phase_seed"]
    phase = np.random.default_rng(seed).random(9).tolist()
    with b1.network(graph, dll, mapping["pairs"]) as cpu, file.open("x", encoding="ascii", newline="\n") as log:
        brain = model.CoastBrain(cpu, mapping, seed)
        brain.reset()
        for index, (values, reply) in enumerate(inputs(folder, row)):
            stats = brain.step(values)
            confirm(stats, encode(values, mapping["scales"], phase), index)
            if label == "B0" and split == "Diagnostic":
                reproduce(stats, reply, parent["weights"])
            log.write(json.dumps(stats, allow_nan=False) + "\n")
    digest = model.digest(file)
    if label == "B0" and split != "Diagnostic":
        require(digest == parent["evidence"][file.name], "B0 teacher features " + name)
    return dict(Split=split, Folder=name, Windows=length(row), Wire=row["WireHash"], Features=digest)


def load_graphs(original, folder, spec, parent):
    require(model.digest(folder / "summary.json") == spec["Graphs"], "unregistered CT-08 evidence")
    graphs.run(original / "candidate", folder, True)
    identity, graph, dll = b1.base()
    require(identity == parent["profile"], "CPU profile mismatch")
    graph_spec = graphs.read_plan()
    graphs.check_source(graph_spec, graph, parent["mapping"])
    networks = {"B0": graph}
    for label, seed in spec["LockedSeeds"].items():
        target = np.memmap(graphs.cache_path(folder, seed), mode="r", dtype="<i4")
        require(target.shape == graph.dst.shape and graphs.sha(target) == graph_spec["KnownTargets"][str(seed)],
                "wrong target array " + label)
        networks[label] = copy.copy(graph)
        networks[label].dst = target
    return networks, dll


def header(spec, commitment):
    require(len(commitment) == 64 and all(x in "0123456789ABCDEF" for x in commitment), "bad CT-10 commitment")
    return dict(Plan=EXPECTED, Program=model.digest(Path(__file__)), Commitment=commitment,
                Parent=spec["Parent"], Graphs=spec["Graphs"], Teacher=spec["Teacher"], Evaluation=spec["Evaluation"])


def write_json(path, data):
    with path.open("x", encoding="ascii", newline="\n") as output:
        output.write(graphs.encode(data))


def collect(original, graph_dir, commitment, out, jobs):
    spec = plan()
    head = header(spec, commitment)
    require(1 <= jobs <= 8 and not any(out.is_relative_to(p) for p in (HERE.parent, graph_dir, original)),
            "use a new external CT-09 destination and 1 to 8 workers")
    parent = frozen_parent(original, spec)
    networks, dll = load_graphs(original, graph_dir, spec, parent)
    episodes = [*evidence(original, spec, False), *evidence(original, spec, True)]
    require(len({row["Session"] for _, _, row in episodes}) == len(episodes), "duplicate session")
    out.mkdir(exist_ok=False)
    write_json(out / "inputs.json", head)
    results = {}
    try:
        with ThreadPoolExecutor(max_workers=jobs) as pool:
            # Each task owns an independent CPU and phase. Only immutable inputs
            # and CSR buffers are shared. Finish the original graph first.
            for label, graph in networks.items():
                (out / label).mkdir()
                rows = results[label] = []
                tasks = [pool.submit(collect_episode, graph, dll, parent, label, episode, out)
                         for episode in episodes]
                try:
                    for task in tasks:
                        rows.append(task.result())
                        if len(rows) % 16 == 0 or len(rows) == len(tasks):
                            print(label, len(rows), "/", len(tasks), sum(x["Windows"] for x in rows), flush=True)
                except Exception:
                    for task in tasks:
                        task.cancel()
                    raise
        require(header(plan(), commitment) == head and frozen_parent(original, spec) == parent,
                "CT-09 source drift")
        write_json(out / "index.json", dict(**head, Records=results))
        print("PASS CT-09 collection", model.digest(out / "index.json"))
    except Exception as error:
        write_json(out / "failure.json", dict(Failure=type(error).__name__, Reason=str(error)))
        raise


if __name__ == "__main__":
    collect(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), sys.argv[3],
            Path(sys.argv[4]).resolve(), int(sys.argv[5]))
