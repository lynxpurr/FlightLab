"""Fit the single registered Coast-B0 candidate on replay-checked teacher sessions."""
import json
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import b1
from coast import flatten
import coast_model as model
from full import require
from sparse import directory, HERE


def read_split(folder, spec, evidence, split):
    expected = [(case, layout["Seed"] + index) for case in spec["FitCases"]
                for layout in spec[split] for index in range(2)]
    rows = evidence[split]
    require([(e["Id"]["Case"], e["Id"]["Seed"]) for e in rows] == expected, "split changed")
    result = []
    for item, (case, seed) in zip(rows, expected):
        name = f"Native-R-{case}-{seed}"
        path = folder / name / "wire.jsonl"
        require(item["Id"]["Folder"] == name and item["Score"]["Passed"]
                and model.digest(path) == item["WireHash"], "teacher evidence")
        windows = []
        for line in path.read_bytes().splitlines():
            row = json.loads(line)
            req = json.loads(row["Request"])
            if req["type"] != "step":
                continue
            reply = json.loads(row["Reply"])
            obs = flatten(req["obs"], req["scene"])
            pitch, roll, yaw, thrust = reply["u"]
            require(req["seq"] == reply["seq"] == len(windows) and req["tick"] == reply["tick"] == 6*len(windows)
                    and req["episode"] == reply["episode"] == item["Session"] and reply["seen"] == obs
                    and pitch == roll == thrust == 0 and -1 <= yaw <= 1, "teacher action")
            windows.append((obs, yaw))
        require(len(windows) == (item["Score"]["Termination"]["Tick"] + 5)//6, "missing window")
        result.append((name, windows))
    return result


def scales(rows):
    signals = np.asarray([model.sensory(obs) for _, episode in rows for obs, _ in episode])
    maximum = np.abs(signals).max(axis=0)
    require(np.isfinite(maximum).all() and (maximum > 0).all(), "unsupported training feature")
    return maximum.tolist()


def collect(brain, rows, features):
    counts, labels, rates = [], [], []
    for name, episode in rows:
        brain.reset()
        with (features / f"{name}.jsonl").open("x", encoding="utf8", newline="\n") as log:
            for i, (obs, yaw) in enumerate(episode):
                stats = brain.step(obs)
                require(stats["brain_tick"] == (i+1)*500, "neural clock")
                log.write(json.dumps(stats, allow_nan=False) + "\n")
                counts.append(stats["counts"])
                rates.append(stats["rates"])
                labels.append(yaw)
        print(name, len(episode), "windows", flush=True)
    c = np.asarray(counts)
    r = np.asarray(rates)
    require(c.shape == r.shape == (len(labels), 18) and c.min() >= 0 and c.max() <= 23, "invalid counts")
    x = (c[:, ::2] - c[:, 1::2]) / 8
    metrics = dict(windows=len(labels), silent=int(np.sum(~c.any(axis=1))),
                   saturated=int(np.sum((r == 160).any(axis=1))), unequal=int(np.sum((c*20 != r).any(axis=1))))
    return x, np.asarray(labels), metrics


def fit(x, y, xv, yv, penalties):
    trials = []
    for penalty in penalties:
        w = np.linalg.solve(x.T @ x + penalty * np.eye(9), x.T @ y)
        mse = float(np.mean((np.clip(xv @ w, -1, 1) - yv)**2))
        require(np.isfinite(w).all() and np.isfinite(mse), "invalid ridge result")
        trials.append((w.tolist(), dict(penalty=penalty, yaw_mse=mse)))
    weights, winner = min(trials, key=lambda trial: trial[1]["yaw_mse"])
    require(any(weights) and model.decode([0]*18, weights) == [0]*4, "inactive or biased readout")
    return weights, winner, [t[1] for t in trials]


def train(folder, candidate, expected):
    spec = model.plan()
    sources = model.sources()
    require(not candidate.resolve().is_relative_to(HERE.parent), "keep candidate outside the checkout")
    manifest = folder / "teacher.json"
    require(model.digest(manifest) == expected, "teacher changed after replay")
    evidence = json.loads(manifest.read_bytes())
    require(evidence["PlanHash"] == model.PLAN_HASH, "plan mismatch")
    train_rows = read_split(folder, spec, evidence, "Train")
    validation = read_split(folder, spec, evidence, "Validation")
    source = directory("FLIGHTLAB_BRAIN_B1") / "mapping.json"
    require(model.digest(source) == spec["MappingSourceSha256"], "unexpected stimulus selection")
    chosen = json.loads(source.read_bytes())
    mapping = dict(pairs=chosen["pairs"], ids=chosen["ids"], features=model.FEATURES, scales=scales(train_rows))
    identity, graph, dll = b1.base()
    model.check_mapping(graph, mapping)
    candidate.mkdir(parents=True, exist_ok=False)
    features = candidate / "features"
    features.mkdir()
    with b1.network(graph, dll, mapping["pairs"]) as cpu:
        brain = model.CoastBrain(cpu, mapping, spec["PhaseSeed"])
        x, y, training = collect(brain, train_rows, features)
        xv, yv, valid = collect(brain, validation, features)
    weights, winner, trials = fit(x, y, xv, yv, spec["Ridge"])
    require(sources == model.sources() and model.digest(manifest) == expected, "source drift during fit")
    metadata = dict(version=spec["Candidate"], profile=identity, plan=model.PLAN_HASH, teacher=expected,
                    commitment=evidence["Commitment"], phase_seed=spec["PhaseSeed"], mapping=mapping, weights=weights,
                    train=training, validation=valid, winner=winner, trials=trials, sources=sources,
                    evidence={f.name: model.digest(f) for f in sorted(features.glob("*.jsonl"))})
    path = candidate / "model.json"
    path.write_bytes(json.dumps(metadata, sort_keys=True, allow_nan=False, indent=2).encode())
    (candidate / "frozen.sha256").write_bytes(model.digest(path).encode())
    print("Frozen", model.digest(path), training, valid, winner)


if __name__ == "__main__":
    train(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3])
