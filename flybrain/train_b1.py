"""Reproducible teacher-forced fit. No holdout observations or labels enter the learner."""

import inspect
import json
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from full import require
from sparse import HERE, probe

PENALTIES = [0.01, 0.1, 1, 10, 100]
PLAN = "flybrain-train-v1.json"


def save(file, obj):
    with file.open("x", encoding="utf8") as f:
        json.dump(obj, f, allow_nan=False, indent=2)
    return probe.digest(file)


def mixed(cpu, targets, seed, windows):
    error = np.zeros(len(targets), np.int32)
    for i in range(windows):
        counts = np.random.default_rng(seed + i).integers(9, size=len(targets))
        spikes = cpu.advance(b1.drive(counts))
        actual = np.bincount(spikes[:, 0], minlength=cpu.graph.n)[targets]
        error += np.abs(actual - counts).astype(np.int32)
    return error.tolist()


def choose(graph, dll):
    # Rank by fanout for computational cost. No edges are changed or removed.
    edges = np.flatnonzero(graph.w >= 0.056)
    source = np.searchsorted(graph.row, edges, "right") - 1
    degree = np.diff(graph.row)
    choices = []
    for j in np.unique(source):
        candidates = edges[source == j]
        k = graph.dst[candidates[np.argsort(-graph.w[candidates])[0]]]
        choices.append((int(degree[j] + degree[k]), int(j), int(k)))
    used = set(graph.inputs.tolist())
    pool = []
    stimulus = [1, 8, 0, 4, 8, 0, 7, 1, 0, 8, 8, 8, 4, 1, 0]
    for _, j, k in sorted(choices):
        if j in used or k in used or j == k:
            continue
        used.update([j, k])
        with b1.network(graph, dll, [[j, k]]) as cpu:
            for n in stimulus:
                spikes = cpu.advance(b1.drive([n]))
                if cpu.touched > 3500 or np.count_nonzero(spikes[:, 0] == k) != n:
                    break
            else:
                pool.append((cpu.touched, len(pool), [j, k]))
    pairs = [p for _, _, p in sorted(pool)]
    require(len(pairs) >= 18, "not enough independent stimulus sites")
    history = []
    while len(pairs) > 18:
        with b1.network(graph, dll, pairs) as cpu:
            error = mixed(cpu, np.array(pairs)[:, 1], 82000, 30)
        history.append(dict(pairs=pairs, absolute_error=error))
        keep = sorted(np.argsort(error, kind="stable")[: max(18, len(pairs) - 10)])
        pairs = [pairs[i] for i in keep]
    targets = np.array(pairs)[:, 1]
    with b1.network(graph, dll, pairs) as cpu:
        hold = mixed(cpu, targets, 82400, 100)
        cross = []
        for j in range(18):
            cpu.reset()
            counts = [0] * 18
            counts[j] = 4
            a = cpu.advance(np.tile(b1.drive(counts), (20, 1)))
            cross.append(np.bincount(a[:, 0], minlength=graph.n)[targets].tolist())
    matrix = np.array(cross)
    require(
        len(set(np.ravel(pairs))) == 36
        and np.all(matrix.argmax(1) == np.arange(18))
        and np.all(matrix.argmax(0) == np.arange(18))
        and max(hold) <= 80,
        "stimulus separation failed",
    )
    print(
        "Response probes:",
        len(pool),
        "eligible,",
        len(pairs),
        "chosen, independent mixed residual",
        hold,
    )
    return dict(
        pairs=pairs,
        ids=graph.ids[pairs].astype(str).tolist(),
        isolated=stimulus,
        selection=history,
        mixed_seed=82400,
        mixed_error=hold,
        crosstalk=cross,
    )


def episodes(folder, name, plan):
    rows = [json.loads(line) for line in (folder / (name + ".jsonl")).read_text().splitlines()]
    require(
        [(r["Id"], r["Seed"]) for r in rows]
        == [(r["Case"]["Id"], r["Seed"]) for r in plan[name.title()]],
        "unexpected split",
    )
    for r in rows:
        require(r["Score"]["Passed"] and len(r["Windows"]) == 600, "teacher or time base")
    return rows


def collect(brain, rows, folder):
    x, y = [], []
    for episode in rows:
        start = time.perf_counter()
        brain.reset(episode["Seed"])
        outputs = []
        for window in episode["Windows"]:
            stats = brain.step(window["Observation"])
            x.append(stats["counts"])
            y.append(window["Target"])
            outputs.append(stats)
        save(folder / (episode["Id"] + ".json"), outputs)
        print(
            episode["Id"],
            "seconds",
            round(time.perf_counter() - start, 2),
            "touched",
            brain.cpu.touched,
        )
    counts = np.array(x, float)
    labels = np.array(y, float)
    require(np.isfinite(labels).all() and labels.shape == (len(rows) * 600, 4), "invalid labels")
    return (counts[:, ::2] - counts[:, 1::2]) / 8, labels


def ridge(x, y, penalty):
    weights = np.zeros((9, 4))
    for axis, indices in enumerate(b1.AXES):
        active = x[:, indices]
        weights[indices, axis] = np.linalg.solve(
            active.T @ active + penalty * np.eye(len(indices)), active.T @ y[:, axis]
        )
    return weights


def isolation(weights):
    require(list(inspect.signature(b1.decode).parameters) == ["counts", "weights"], "AT-08 signature")
    neutral = np.zeros(18, dtype=int)
    require(not np.any(b1.decode(neutral, weights)), "nonzero bias")
    signal = np.arange(18) % 5
    expected = b1.decode(signal, weights)
    require(np.any(expected), "inactive readout")
    for obs, case, seed in [([0] * 12, "x", 1), ([1] * 12, "y", 2)]:
        sample = dict(obs=obs, case=case, seed=seed, counts=signal.copy())
        require(
            np.array_equal(b1.decode(sample["counts"], weights), expected), "AT-08 feature isolation"
        )


def main(folder):
    sources = {name: probe.digest(HERE / name) for name in ("b1.py", "train_b1.py")}
    plan = json.loads((folder / PLAN).read_bytes())
    require(
        probe.digest(folder / PLAN)
        == "dd65988131e8ae65864b257e13fea3b19f2f3505740fc0e1e8b7d0986841c629",
        "split fingerprint",
    )
    splits = {k: save(folder / (k.lower() + "-plan.json"), v) for k, v in plan.items()}
    train = episodes(folder, "train", plan)
    validation = episodes(folder, "validation", plan)
    identity, graph, dll = b1.base()
    obs = np.asarray([w["Observation"] for t in train for w in t["Windows"]])[:, b1.INDICES]
    center = np.zeros(9)
    center[-1] = obs[0, -1]
    scales = np.abs(obs - center).max(0)
    require(np.all(scales > 0), "unobserved dimension")
    mapping = choose(graph, dll)
    mapping.update(
        indices=b1.INDICES,
        features=b1.NAMES,
        center=center.tolist(),
        scales=scales.tolist(),
        cap_hz=160,
        dt_us=100,
        window_us=50000,
        seed_stream="numpy.default_rng",
        version="B1",
    )
    mapping_hash = save(folder / "mapping.json", mapping)
    features = folder / "features"
    features.mkdir()
    with b1.network(graph, dll, mapping["pairs"]) as cpu:
        brain = b1.Brain(cpu, mapping)
        x, y = collect(brain, train, features)
        xv, yv = collect(brain, validation, features)
    trials = []
    for penalty in PENALTIES:
        weights = ridge(x, y, penalty)
        error = np.clip(xv @ weights, -1, 1) - yv
        trials.append(
            dict(
                penalty=penalty,
                rmse=np.sqrt(np.mean(error**2, 0)).tolist(),
                relative_mse=float(np.mean(np.sum(error**2, 0) / np.sum(yv**2, 0))),
            )
        )
    winner = min(trials, key=lambda t: t["relative_mse"])
    weights = ridge(x, y, winner["penalty"])
    isolation(weights)
    whash = save(folder / "weights.json", weights.tolist())
    require(all(probe.digest(HERE / k) == v for k, v in sources.items()), "source changed during fit")
    metadata = dict(
        version="B1",
        profile=identity,
        weights=whash,
        mapping=mapping_hash,
        sources=sources,
        split_hashes=splits,
        suite=probe.digest(folder / "suite.json"),
        plan=probe.digest(folder / PLAN),
        teacher={f.name: probe.digest(f) for f in folder.glob("*.jsonl")},
        evidence={f.name: probe.digest(f) for f in features.glob("*.json")},
        n_train=len(x),
        n_validation=len(xv),
        selection=trials,
        winner=winner,
        parameters=sum(map(len, b1.AXES)),
        at08=True,
        readout="ridge, group difference Hz / 160, no intercept",
        axes=b1.AXES,
        teacher_source={
            f: probe.digest(HERE.parent / f)
            for f in [
                "tests/TrainPlan.cs",
                "core/LevelBaseline.cs",
                "core/LevelSuite.cs",
                "core/Flight.cs",
                "core/LevelEvaluation.cs",
            ]
        },
    )
    model_hash = save(folder / "model.json", metadata)
    save(
        folder / "frozen.json",
        {"model.json": model_hash, "mapping.json": mapping_hash, "weights.json": whash},
    )
    print("B1 frozen", model_hash, "validation", winner)


if __name__ == "__main__":
    main(Path(sys.argv[1]))
