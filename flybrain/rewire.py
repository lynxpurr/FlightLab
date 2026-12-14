"""W controls for B1. Keep the entire graph and every source/weight slot, permute targets."""

import copy
import hashlib
import json
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from full import require
from sparse import HERE, probe
from train_b1 import PLAN, PENALTIES, collect, episodes, ridge, save

CONFIG = HERE.parent / "docs" / "flybrain-feedback-v1.json"
EXPECTED = "d72d76c6ae040e77b91992fe46c54e84fc1e7feb5e1df4d82a29313807d97588"


def sha(array):
    return hashlib.sha256(memoryview(array)).hexdigest()


def keys(source, target, n):
    return source.astype(np.int64) * n + target


def conflicts(source, target, n):
    """All loops and all but the first instance of a repeated edge. Row-aligned chunks."""
    bad = []
    left = 0
    while left < len(source):
        stop = min(left + 500000, len(source))
        right = np.searchsorted(source, source[stop - 1], side="right")
        s, d = source[left:right], target[left:right]
        pairs = keys(s, d, n)
        order = np.argsort(pairs)
        duplicate = order[1:][np.diff(pairs[order]) == 0]
        bad.extend([left + duplicate, left + np.flatnonzero(s == d)])
        left = right
    return np.unique(np.concatenate(bad))


def rewire(graph, seed, threshold, pairs):
    source = np.repeat(np.arange(graph.n, dtype=np.int32), np.diff(graph.row))
    target = graph.dst.copy()
    rng = np.random.default_rng(seed)
    rng.shuffle(target)
    repairs = []
    for attempt in range(30):
        bad = conflicts(source, target, graph.n)
        if not len(bad):
            break
        repairs.append(len(bad))
        # Uniform extra slots prevent a single remaining conflict from getting stuck.
        indices = np.union1d(bad, rng.integers(len(target), size=max(128, len(bad))))
        target[indices] = rng.permutation(target[indices])
    else:
        raise ValueError("rewire failed to converge")
    before = np.bincount(graph.dst, minlength=graph.n)
    after = np.bincount(target, minlength=graph.n)
    require(np.array_equal(before, after), "changed in-degree")
    # Measure overlap as sets, not the number of CSR positions whose target changed.
    retained = 0
    for a in range(0, graph.n, 5000):
        span = slice(graph.row[a], graph.row[min(a + 5000, graph.n)])
        original = keys(source[span], graph.dst[span], graph.n)
        changed = keys(source[span], target[span], graph.n)
        retained += len(np.intersect1d(original, changed, assume_unique=True))
    changed = 1 - retained / len(target)
    require(changed >= threshold, "insufficient rewiring")
    target.flags.writeable = False
    g = copy.copy(graph)
    g.dst = target
    require(g.row is graph.row and g.w is graph.w and g.ids is graph.ids, "slot drift")
    audit = dict(
        seed=seed,
        nodes=g.n,
        edges=len(target),
        changed=changed,
        retained=retained,
        preserved_links=sum(int(j in target[g.row[i] : g.row[i + 1]]) for i, j in pairs),
        loops_or_duplicates=0,
        repairs=repairs,
        in_degree=sha(after),
        out_degree=sha(np.diff(g.row)),
        weights=sha(g.w),
        negative=int(np.count_nonzero(g.w < 0)),
        positive=int(np.count_nonzero(g.w > 0)),
        original=sha(graph.dst),
        targets=sha(g.dst),
        ids=sha(g.ids),
    )
    return g, audit


def train(root, destination):
    require(probe.digest(CONFIG) == EXPECTED, "changed W plan")
    config = json.loads(CONFIG.read_bytes())
    model = json.loads((root / "model.json").read_bytes())
    frozen = json.loads((root / "frozen.json").read_bytes())
    for name in ["model.json", "mapping.json", "weights.json"]:
        require(probe.digest(root / name) == frozen[name], "B1 fingerprint")
    require(model["mapping"] == frozen["mapping.json"] and model["version"] == "B1", "B1 model")
    for name in ["b1.py", "train_b1.py"]:
        require(probe.digest(HERE / name) == model["sources"][name], "B1 source drift")
    require(model["plan"] == probe.digest(root / PLAN), "split drift")
    plan = json.loads((root / PLAN).read_bytes())
    mapping = json.loads((root / "mapping.json").read_bytes())
    for name in ["train.jsonl", "validation.jsonl"]:
        require(probe.digest(root / name) == model["teacher"][name], "teacher drift")
    data = [episodes(root, name, plan) for name in ("train", "validation")]
    identity, graph, dll = b1.base()
    require(identity == model["profile"], "CPU drift")
    destination.mkdir(parents=True, exist_ok=False)
    print(destination, flush=True)
    for seed in config["RewireSeeds"]:
        folder = destination / str(seed)
        features = folder / "features"
        features.mkdir(parents=True)
        start = time.perf_counter()
        network, audit = rewire(graph, seed, config["MinEdgeChange"], mapping["pairs"])
        print("W graph", seed, audit["changed"], audit["preserved_links"], flush=True)
        with b1.network(network, dll, mapping["pairs"]) as cpu:
            brain = b1.Brain(cpu, mapping)
            x, y = collect(brain, data[0], features)
            xv, yv = collect(brain, data[1], features)
        trials = []
        for penalty in PENALTIES:
            weights = ridge(x, y, penalty)
            error = np.clip(xv @ weights, -1, 1) - yv
            trials.append(float(np.mean(np.sum(error**2, 0) / np.sum(yv**2, 0))))
        best = PENALTIES[int(np.argmin(trials))]
        weights = ridge(x, y, best)
        require(np.isfinite(weights).all() and np.isfinite(trials).all(), "W fit")
        # An all-zero design matrix is an admissible result. Never reselect sites for W.
        w_hash = save(folder / "weights.json", weights.tolist())
        (folder / "mapping.json").write_bytes((root / "mapping.json").read_bytes())
        metadata = dict(
            version="W",
            parent=frozen["model.json"],
            profile=identity,
            mapping=model["mapping"],
            weights=w_hash,
            sources=model["sources"],
            rewire_source=probe.digest(Path(__file__)),
            plan=EXPECTED,
            teacher=model["teacher"],
            splits=model["split_hashes"],
            audit=audit,
            rank=int(np.linalg.matrix_rank(x)),
            n_train=len(x),
            n_validation=len(xv),
            features={p.name: probe.digest(p) for p in sorted(features.glob("*.json"))},
            penalties=PENALTIES,
            relative_mse=trials,
            selected=best,
            axes=b1.AXES,
            parameters=18,
        )
        m_hash = save(folder / "model.json", metadata)
        np.save(folder / "targets.npy", network.dst, allow_pickle=False)
        save(
            folder / "frozen.json",
            {"model.json": m_hash, "mapping.json": model["mapping"], "weights.json": w_hash},
        )
        seconds = round(time.perf_counter() - start, 3)
        save(folder / "timing.json", {"training_seconds": seconds})
        print(
            "W frozen",
            seed,
            "rank",
            metadata["rank"],
            "loss",
            min(trials),
            "s",
            seconds,
            flush=True,
        )


if __name__ == "__main__":
    train(Path(sys.argv[1]), Path(sys.argv[2]))
