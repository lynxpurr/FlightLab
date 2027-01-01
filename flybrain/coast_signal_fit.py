"""CT-09 matched readouts. Only CT-04 teacher features enter the regressions."""
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import coast_fit_controls as controls
import coast_signals as signals
import coast_model as model
from coast_audit import encode
from coast_graphs import read, encode as canonical
from full import require, unique
from sparse import HERE
import train_coast as teacher


def index_for(spec, folder, commitment):
    head = signals.header(spec, commitment)
    index = read(folder / "index.json")
    records = index.pop("Records")
    require(index == read(folder / "inputs.json") == head and not (folder / "failure.json").exists(),
            "CT-09 collection identity")
    require(set(records) == {"B0", *spec["LockedSeeds"]}, "unexpected feature graph")
    for rows in records.values():
        require([r["Split"] for r in rows] ==
                [s for s in ("Train", "Validation", "Diagnostic") for _ in range(spec["Splits"][s][0])]
                and len({r["Folder"] for r in rows}) == len(rows), "incomplete feature index")
    return records


def features(collection, label, entry, split, row):
    name = row["Id"]["Folder"]
    file = collection / label / (name + ".jsonl")
    require(entry == dict(Split=split, Folder=name, Windows=signals.length(row), Wire=row["WireHash"],
                          Features=model.digest(file)), "feature identity " + name)
    stats = [json.loads(line, object_pairs_hook=unique) for line in file.read_bytes().splitlines()]
    require(len(stats) == entry["Windows"], "truncated features")
    return stats


def design(counts):
    # Convert to signed values before opposing channels are subtracted.
    c = np.asarray(counts, dtype=np.int64)
    require(c.ndim == 2 and c.shape[1] == 18 and c.min() >= 0 and c.max() <= 23, "invalid readout counts")
    return (c[:, ::2] - c[:, 1::2]) / 8


def fit_grid(train, valid, penalties):
    x, y = train
    xv, yv = valid
    result = controls.ridge(x, y, xv, yv, penalties)
    # Retain every trial, including a zero-rank solution and ties.
    trials = [controls.ridge(x, y, xv, yv, [p]) for p in penalties]
    require([t["winner"] for t in trials] == result["trials"], "ridge reproduction")
    return dict(**result, candidates=[t["weights"] for t in trials])


def match_b0(result, parent):
    def original(t):
        return dict(penalty=t["penalty"], yaw_mse=t["mse"])
    require(result["weights"] == parent["weights"] and original(result["winner"]) == parent["winner"]
            and [original(t) for t in result["trials"]] == parent["trials"], "CT-04 fit changed")


def read_training(original, parent):
    spec = model.plan()
    batch = read(original / "teacher/teacher.json")
    require(batch["Commitment"] == parent["commitment"], "changed original commitment")
    train, valid = [teacher.read_split(original / "teacher", spec, batch, s) for s in ("Train", "Validation")]
    scales = teacher.scales(train)
    require(scales == parent["mapping"]["scales"], "training scales changed")
    return train, valid


def matched(original, direct_file, commitment, collection):
    spec = signals.plan()
    parent = signals.frozen_parent(original, spec)
    rows = list(signals.evidence(original, spec, False))
    records = index_for(spec, collection, commitment)
    require(model.digest(direct_file) == spec["DirectFit"], "wrong CT-05 fit")
    reference = read(direct_file)
    require(reference["parent"] == spec["Parent"] and reference["teacher"] == parent["teacher"] == spec["Teacher"],
            "training parent changed")
    train, valid = read_training(original, parent)
    scales = parent["mapping"]["scales"]
    phase = np.random.default_rng(spec["PhaseSeed"]).random(9).tolist()
    require(phase == reference["phase"], "changed quantization phase")
    td, vd = [controls.continuous(group, scales) for group in (train, valid)]
    direct = fit_grid(td, vd, spec["Ridge"])
    require({k: v for k, v in direct.items() if k != "candidates"} == reference["direct"], "CT-05 D drift")
    fits = {"D": direct}
    manifest = {}
    for label in ("B0", *spec["LockedSeeds"]):
        counts = {"Train": [], "Validation": []}
        selected = records[label][:len(rows)]
        manifest[label] = selected
        for (split, _, row), (name, episode), entry in zip(rows, train + valid, selected, strict=True):
            require(name == row["Id"]["Folder"], "teacher ordering")
            if label == "B0":
                require(entry["Features"] == parent["evidence"][name + ".jsonl"], "B0 original features")
            residual = phase.copy()
            data = features(collection, label, entry, split, row)
            for i, ((values, _), stats) in enumerate(zip(episode, data, strict=True)):
                signals.confirm(stats, encode(values, scales, residual), i)
                counts[split].append(stats["counts"])
        result = fit_grid((design(counts["Train"]), td[1]), (design(counts["Validation"]), vd[1]), spec["Ridge"])
        if label == "B0":
            match_b0(result, parent)
        result["silent"] = {s: sum(not any(c) for c in values) for s, values in counts.items()}
        fits[label if label == "B0" else label+"R"] = result
    return dict(**signals.header(spec, commitment), Fitter=model.digest(Path(__file__)), Training=manifest,
                DirectFit=spec["DirectFit"], Fits=fits, Phase=phase, Scales=scales, LockedSeeds=spec["LockedSeeds"])


def freeze(original, direct, commitment, collection, out, verify):
    require(not any(out.is_relative_to(p) for p in (HERE.parent, original, direct.parent, collection)),
            "separate external fit directory required")
    if not verify:
        out.mkdir(exist_ok=False)
    fit = out / "fit.json"
    seal = out / "frozen.sha256"
    result = matched(original, direct, commitment, collection)
    if not verify:
        signals.write_json(fit, result)
        with seal.open("x", encoding="ascii") as file:
            file.write(model.digest(fit))
    require(fit.read_bytes() == canonical(result).encode() and model.digest(fit) == seal.read_text("ascii"),
            "changed CT-09 fit or inconsistent reconstruction")
    for label, row in result["Fits"].items():
        print(label, "rank", row["rank"], row["winner"], row.get("silent", "continuous"))
    print("PASS CT-09", "refit verification" if verify else "freeze", model.digest(fit))
    return result


if __name__ == "__main__":
    action, original, direct, commitment, collection, out = sys.argv[1:]
    require(action in ("fit", "verify-fit"), "unknown fit operation")
    freeze(Path(original).resolve(), Path(direct).resolve(), commitment, Path(collection).resolve(),
           Path(out).resolve(), action == "verify-fit")
