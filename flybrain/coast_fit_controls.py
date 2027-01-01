"""CT-05 matched ridge fits. Read the commitment, never the reserved layouts."""
import json
from pathlib import Path
import sys
import time

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import b1
import coast_model as parent
import coast_reserve
from full import require
import rewire
from sparse import HERE
import train_coast as teacher


def ridge(x, y, xv, yv, penalties):
    trials = []
    for penalty in penalties:
        w = np.linalg.solve(x.T @ x + penalty * np.eye(9), x.T @ y)
        error = np.clip(xv @ w, -1, 1) - yv
        mse = float(np.mean(error**2))
        require(np.isfinite(w).all() and np.isfinite(mse), "invalid coastal control fit")
        trials.append((w.tolist(), dict(penalty=penalty, mse=mse)))
    weights, winner = min(trials, key=lambda t: t[1]["mse"])
    return dict(weights=weights, winner=winner, trials=[t[1] for t in trials],
                rank=int(np.linalg.matrix_rank(x)), train=len(x), validation=len(xv))


def continuous(episodes, scales):
    samples = [(parent.sensory(obs), target) for _, windows in episodes for obs, target in windows]
    signals, labels = zip(*samples)
    return np.clip(np.asarray(signals) / scales, -1, 1), np.asarray(labels)


def sources():
    return {name: parent.digest(HERE / name)
            for name in ["coast_fit_controls.py", "coast_reserve.py", "rewire.py", "train_coast.py", "coast_model.py"]}


def fit(root, out, commitment):
    spec = parent.plan()
    rules = coast_reserve.plan()
    require(len(commitment) == 64 and all(x in "0123456789ABCDEF" for x in commitment), "invalid commitment")
    require(not out.resolve().is_relative_to(HERE.parent), "store control models outside the source directory")
    code = sources()
    require(rules["ParentPlan"] == parent.PLAN_HASH and rules["RewireSha256"] == code["rewire.py"], "plan drift")
    folder = root / "candidate"
    model = json.loads((folder / "model.json").read_bytes())
    sha = parent.digest(folder / "model.json")
    require(sha == (folder / "frozen.sha256").read_text("ascii") and model["sources"] == parent.sources()
            and model["plan"] == parent.PLAN_HASH and model["version"] == spec["Candidate"]
            and model["phase_seed"] == spec["PhaseSeed"], "Coast-B0 drift")
    records = root / "teacher"
    path = records / "teacher.json"
    require(parent.digest(path) == model["teacher"], "teacher drift")
    evidence = json.loads(path.read_bytes())
    require(evidence["Commitment"] == model["commitment"] and evidence["PlanHash"] == parent.PLAN_HASH,
            "teacher split mismatch")
    train, valid = [teacher.read_split(records, spec, evidence, split) for split in ("Train", "Validation")]
    mapping = model["mapping"]
    require(mapping["scales"] == teacher.scales(train), "changed training scales")
    identity, graph, dll = b1.base()
    require(identity == model["profile"], "CPU profile changed")
    parent.check_mapping(graph, mapping)
    out.mkdir(parents=True, exist_ok=False)
    start = time.perf_counter()
    direct = ridge(*continuous(train, mapping["scales"]), *continuous(valid, mapping["scales"]), spec["Ridge"])
    print("D", direct["rank"], direct["winner"], flush=True)
    times = {"D": time.perf_counter()-start}
    rewired = []
    for index, seed in enumerate(rules["RewireSeeds"], 1):
        label = f"W{index}"
        start = time.perf_counter()
        changed, audit = rewire.rewire(graph, seed, rules["MinimumChange"], mapping["pairs"])
        print(label, audit["changed"], "retained links", audit["preserved_links"], flush=True)
        dest = out / label
        dest.mkdir()
        np.save(dest / "targets.npy", changed.dst, allow_pickle=False)
        features = dest / "features"
        features.mkdir()
        with b1.network(changed, dll, mapping["pairs"]) as cpu:
            brain = parent.CoastBrain(cpu, mapping, spec["PhaseSeed"])
            x, y, train_stats = teacher.collect(brain, train, features)
            xv, yv, valid_stats = teacher.collect(brain, valid, features)
        result = ridge(x, y, xv, yv, spec["Ridge"])
        result.update(arm=label, audit=audit, train_stats=train_stats, validation_stats=valid_stats,
                      target_file=parent.digest(dest / "targets.npy"),
                      features={p.name: parent.digest(p) for p in sorted(features.glob("*.jsonl"))})
        rewired.append(result)
        times[label] = time.perf_counter()-start
        print(label, result["rank"], result["winner"], flush=True)
    require(code == sources() and parent.digest(folder / "model.json") == sha, "fit source drift")
    metadata = dict(version=rules["Format"], plan=coast_reserve.EXPECTED, parent=sha, teacher=model["teacher"],
                    commitment=commitment, sources=code, direct=direct, rewired=rewired,
                    phase=np.random.default_rng(spec["PhaseSeed"]).random(9).tolist())
    (out / "seconds.json").write_text(json.dumps(times))
    file = out / "controls.json"
    file.write_bytes(json.dumps(metadata, sort_keys=True, allow_nan=False, indent=2).encode())
    (out / "frozen.sha256").write_bytes(parent.digest(file).encode())
    print("Frozen", parent.digest(file), times)


if __name__ == "__main__":
    fit(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3])
