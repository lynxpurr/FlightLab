"""AT-14. Frozen inputs, independently fitted count readouts and same-input diagnostics."""

from concurrent.futures import ProcessPoolExecutor
import json
import os
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from full import require, unique
from locked_rewire import EXPECTED, read_plan, rewire
from sparse import HERE, directory, probe
from train_b1 import PLAN, PENALTIES, episodes, ridge, save

# Independent anchors from the two matching AT-12 constructions, before any new fit.
TARGETS = {
    "95201": "1a4599841b516035cf1776259c384991a28abe3f90db0673a83dbfe5eedf6d00",
    "95202": "a5b7198b8e6df9b981aa320ccf48dff0ebbc8143edb03106318d96753d2323b8",
    "95203": "54ab6ab3180196bc48ff9200e8d3c16dd5044afe5c5a5c1185f149b2e28451cd",
}
TAGS = ["direct", *TARGETS]
ENGINES = ["Native", "Chrono"]
CONDITIONS = ["frozen-B1", "refit"]


def read(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique)


def parent():
    folder = directory("FLIGHTLAB_BRAIN_B1")
    plan = read_plan()
    meta = read(folder / "model.json")
    for key in ("Model", "Mapping", "Weights"):
        require(probe.digest(folder / (key.lower() + ".json")) == plan["Parent"][key], "B1 " + key)
    for name, digest in meta["sources"].items():
        require(probe.digest(HERE / name) == digest, "B1 source drift")
    require(
        [str(s) for s in plan["Rewire"]["Seeds"]] == list(TARGETS)
        and plan["Readout"]["Penalties"] == PENALTIES and plan["Readout"]["Axes"] == b1.AXES
        and plan["Readout"]["Conditions"] == CONDITIONS and plan["Evaluation"]["Engines"] == ENGINES
        and plan["Evaluation"]["WindowsPerEpisode"] == 600
        and plan["Readout"]["TrainWindows"] == meta["n_train"] == 9600
        and plan["Readout"]["ValidationWindows"] == meta["n_validation"] == 3600,
        "wrong attribution design",
    )
    return folder, meta, read(folder / "mapping.json")


def encode(obs, seed, mapping):
    phase = np.random.default_rng(seed).random(9)
    ratios = (np.asarray(obs)[:, b1.INDICES] - mapping["center"]) / mapping["scales"]
    counts = np.zeros((len(obs), 18), dtype=np.uint8)
    for i, row in enumerate(np.clip(ratios, -1, 1) * 8):
        signed = row + phase
        q = np.floor(signed)
        phase = signed - q
        counts[i, ::2] = np.maximum(q, 0)
        counts[i, 1::2] = np.maximum(-q, 0)
    return counts


def inputs(file, proof):
    folder, meta, mapping = parent()
    require(probe.digest(folder / PLAN) == meta["plan"], "training split")
    for name, digest in meta["teacher"].items():
        require(probe.digest(folder / name) == digest, "teacher drift")
    split = read(folder / PLAN)
    teacher = [r for part in ("train", "validation") for r in episodes(folder, part, split)]
    x = [encode([w["Observation"] for w in r["Windows"]], r["Seed"], mapping) for r in teacher]
    y = np.array([w["Target"] for r in teacher for w in r["Windows"]])
    require(y.shape == (13200, 4) and np.isfinite(y).all(), "invalid teacher")
    source, report = read(file), read(proof)
    require(report["Version"] == "attribution-check-1" and report["Plan"] == EXPECTED
            and report["DirectedPairs"] == mapping["pairs"]
            and {str(g["Seed"]): g["Targets"] for g in report["Graphs"]} == TARGETS,
            "full AT-12/13 report required")
    suite = read(HERE.parent / "docs" / "flybrain-level-v1.json")
    keys = {f"public-{c['id']}-{s}": s for c in suite["cases"] if c["id"] != "trim" for s in suite["seeds"]}
    reference = []
    for check, engine in zip(report["Archive"], ENGINES, strict=True):
        batch = file.parent / source[engine]
        manifest = read(batch / "manifest.json")
        require(check["Engine"] == engine and check["InputsVerified"] == 19200
                and check["Manifest"] == probe.digest(batch / "manifest.json")
                and manifest["Phase"] == engine.lower() and manifest["Status"] == "complete"
                and manifest["Model"] == read_plan()["Parent"]["Model"], "invalid B1 archive")
        for name in ("wire.jsonl", "summary.json"):
            require(probe.digest(batch / name) == manifest["Files"][name], "B1 archive drift")
        ids = {r["Episode"]: r["Key"] for r in read(batch / "summary.json")["Rows"] if r["Key"] in keys}
        require(list(ids.values()) == list(keys), "wrong B1 episode order")
        records = {k: [] for k in keys}
        with (batch / "wire.jsonl").open(encoding="utf8") as stream:
            for line in stream:
                row = json.loads(line, object_pairs_hook=unique)
                req = json.loads(row["Request"], object_pairs_hook=unique)
                if req["type"] != "step" or req["episode"] not in ids:
                    continue
                log = records[ids[req["episode"]]]
                reply = json.loads(row["Reply"], object_pairs_hook=unique)
                require(req["episode"] == reply["episode"] and req["seq"] == reply["seq"] == len(log)
                        and req["tick"] == reply["tick"] == 6 * len(log), "B1 window order")
                log.append((req["obs"], reply["rates"], reply["counts"]))
        for key, log in records.items():
            require(len(log) == 600, "incomplete B1 episode")
            obs, rates, counts = zip(*log)
            pulses = encode(obs, keys[key], mapping)
            require(np.array_equal(pulses * 20, rates), "B1 input drift " + key)
            x.append(pulses)
            reference.extend(counts)
    return np.concatenate(x), y, np.array(reference, dtype=np.uint8), list(keys)


def features(counts):
    return (counts[:, ::2].astype(float) - counts[:, 1::2]) / 8


def fit(counts, labels):
    train = features(counts[:9600])
    valid = features(counts[9600:13200])
    target = labels[9600:]
    errors = []
    for penalty in PENALTIES:
        w = ridge(train, labels[:9600], penalty)
        diff = np.clip(valid @ w, -1, 1) - target
        errors.append(float(np.mean(np.sum(diff ** 2, axis=0) / np.sum(target ** 2, axis=0))))
    require(np.isfinite(errors).all(), "invalid validation error")
    best = PENALTIES[int(np.argmin(errors))]
    return ridge(train, labels[:9600], best), dict(
        TrainRank=int(np.linalg.matrix_rank(train)), ValidationRank=int(np.linalg.matrix_rank(valid)),
        RelativeMse=errors, Selected=best, Parameters=18, Train=len(train), Validation=len(valid),
    )


def diagnose(stimulus, baseline, counts, keys, weights):
    def first(mask):
        indices = np.flatnonzero(mask)
        if len(indices) == 0:
            return None
        i = int(indices[0])
        return dict(Key=keys[i // 600], Seq=i % 600, Tick=6 * (i % 600))

    def rank(x):
        return int(np.linalg.matrix_rank(x)) if len(x) else 0

    x, ref = features(counts), features(baseline)
    changed = np.any(counts != baseline, axis=1)
    active = np.any(stimulus != 0, axis=1)
    raw = ref @ weights[0]
    result = []
    for condition, w in zip(CONDITIONS, weights, strict=True):
        out = x @ w
        delta = np.abs(raw - out)
        applied = np.abs(np.clip(raw, -1, 1).astype("f").astype(float) - np.clip(out, -1, 1).astype("f"))
        def group(mask):
            def maximum(arr):
                return arr[mask].max(axis=0).tolist() if mask.any() else None
            return dict(
                Windows=int(mask.sum()), CountChanged=int(changed[mask].sum()),
                Rank=rank(x[mask]), ReferenceRank=rank(ref[mask]),
                CountTotal=int(counts[mask].sum()), ReferenceTotal=int(baseline[mask].sum()),
                RawChanged=int(np.any(delta[mask] > 1e-10, axis=1).sum()),
                AppliedChanged=int(np.any(applied[mask] != 0, axis=1).sum()),
                MaxRawDelta=maximum(delta), MaxAppliedDelta=maximum(applied),
            )
        result.append(dict(Condition=condition, FirstCount=first(changed),
                           FirstRaw=first(np.any(delta > 1e-10, axis=1)),
                           FirstApplied=first(np.any(applied != 0, axis=1)),
                           All=group(np.ones(len(x), bool)), Active=group(active), Silent=group(~active)))
    return result


def graph_for(tag, mapping, meta):
    identity, original, dll = b1.base()
    plan = read_plan()
    require(identity == meta["profile"] and original.ids[mapping["pairs"]].astype(str).tolist() == mapping["ids"],
            "B1 build or units")
    graph, audit = rewire(original, mapping["pairs"], int(tag), plan["Rewire"])
    require(audit["Original"] == plan["Graph"]["Targets"] and audit["Targets"] == TARGETS[tag]
            and audit["Preserved"] == 18, "unregistered graph")
    return graph, dll, audit


def respond(tag, stimulus, meta, mapping):
    if tag == "direct":
        return stimulus.copy(), None
    graph, dll, audit = graph_for(tag, mapping, meta)
    targets = np.array(mapping["pairs"])[:, 1]
    counts = np.empty_like(stimulus)
    with b1.network(graph, dll, mapping["pairs"]) as cpu:
        for i, pulses in enumerate(stimulus):
            if i % 600 == 0:
                cpu.reset()
                if i % 6000 == 0:
                    print(tag, i, "/", len(stimulus), flush=True)
            spikes = cpu.advance(b1.drive(pulses))
            hist = np.bincount(spikes[:, 0], minlength=graph.n)[targets]
            require(np.all(hist <= 23), "downstream count")
            counts[i] = hist
    return counts, audit


def evaluate(tag, out, generating):
    folder, meta, mapping = parent()
    source = read(out / "source.json")
    require(tag in TAGS and source["Plan"] == EXPECTED and source["Inputs"] == probe.digest(out / "inputs.npz"),
            "wrong input source")
    dest = out / tag
    with np.load(out / "inputs.npz", allow_pickle=False) as data:
        x, y, ref = data["stimulus"], data["labels"], data["reference"]
    require(x.shape == (51600, 18) and ref.shape == (38400, 18) and y.shape == (13200, 4), "bad dimensions")
    start = time.perf_counter()
    if generating:
        dest.mkdir()
        counts, audit = respond(tag, x, meta, mapping)
        np.save(dest / "counts.npy", counts, allow_pickle=False)
    else:
        counts = np.load(dest / "counts.npy", allow_pickle=False)
        audit = read(dest / "model.json")["Graph"]
    require(counts.shape == x.shape and counts.dtype == np.uint8 and counts.max() <= 23, "bad count evidence")
    if tag == "direct":
        require(audit is None and np.array_equal(counts, x), "direct path drift")
    else:
        require(audit == source["Graphs"][tag] and audit["Targets"] == TARGETS[tag]
                and audit["Preserved"] == 18 and audit["Seed"] == int(tag), "graph audit drift")
    frozen = np.asarray(read(folder / "weights.json"))
    fitted, training = fit(counts, y)
    reports = {}
    for i, engine in enumerate(ENGINES):
        span = slice(13200 + 19200*i, 13200 + 19200*(i+1))
        reports[engine] = diagnose(x[span], ref[i*19200:(i+1)*19200], counts[span], source["Keys"], [frozen, fitted])
    model = dict(
        Version="attribution-fit-1", Plan=EXPECTED, Parent=read_plan()["Parent"]["Model"],
        Source=probe.digest(out / "source.json"), Tag=tag, Graph=audit,
        Counts=probe.digest(dest / "counts.npy"), Training=training, Weights=fitted.tolist(),
        Diagnostics=reports,
    )
    if generating:
        save(dest / "model.json", model)
        save(dest / "timing.json", dict(Seconds=time.perf_counter() - start))
        print(tag, "fit", training["TrainRank"], training["Selected"], flush=True)
    else:
        require(model == read(dest / "model.json"), "fit or diagnostics mismatch " + tag)
    return probe.digest(dest / "model.json")


def prepare(file, proof, out, jobs):
    require(not out.resolve().is_relative_to(HERE.parent), "keep candidates outside the repository")
    require(1 <= jobs <= 3, "expected 1 to 3 workers")
    folder, _, _ = parent()
    require(not out.resolve().is_relative_to(folder), "keep B1 immutable")
    x, y, ref, keys = inputs(file, proof)
    out.mkdir(parents=True, exist_ok=False)
    np.savez(out / "inputs.npz", stimulus=x, labels=y, reference=ref)
    checked = read(proof)
    source = dict(
        Plan=EXPECTED, Proof=probe.digest(proof), Inputs=probe.digest(out / "inputs.npz"),
        Graphs={str(g["Seed"]): g for g in checked["Graphs"]}, Keys=keys,
        Archives={a["Engine"]: a["Manifest"] for a in checked["Archive"]},
        Sources={name: probe.digest(HERE / name) for name in
                 ("attribution.py", "locked_rewire.py", "rewire.py", "b1.py", "train_b1.py")},
    )
    save(out / "source.json", source)
    evaluate("direct", out, True)
    with ProcessPoolExecutor(max_workers=jobs) as pool:
        tasks = [pool.submit(evaluate, tag, out, True) for tag in TARGETS]
        for task in tasks:
            task.result()
    save(out / "frozen.json", {tag: evaluate(tag, out, False) for tag in TAGS})


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("inputs", type=Path)
    parser.add_argument("proof", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--jobs", type=int, default=1)
    args = parser.parse_args()
    prepare(args.inputs, args.proof, args.out, args.jobs)
