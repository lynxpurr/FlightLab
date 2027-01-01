"""CT-08. Rebuild the three registered coast controls without evaluating a policy."""
import argparse
import copy
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import pyarrow
import b1
import coast_model
import locked_rewire as locked
from attribution import TARGETS
from full import require, unique
from rewire import sha
from sparse import HERE, directory, probe

PLAN = HERE.parent / "docs/flybrain-coast-graphs-v1.json"
EXPECTED = "27dbd49e265767dffd7e4e47dd66d8fe51401de8137098e833f068572a141f8f"


def read(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique)


def read_plan():
    require(probe.digest(PLAN) == EXPECTED, "changed CT-08 plan")
    spec = read(PLAN)
    for name, digest in spec["Sources"].items():
        require(probe.digest(HERE / name) == digest, f"CT-08 source drift: {name}")
    old, train = locked.read_plan(), coast_model.plan()
    pin = PLAN.parent / "flybrain-coast-model-v1.json"
    require(probe.digest(pin) == spec["CandidatePlan"], "changed coast candidate registration")
    candidate = read(pin)
    require(spec["AttributionPlan"] == locked.EXPECTED and spec["Graph"] == old["Graph"]
            and spec["Rewire"] == old["Rewire"] and spec["KnownTargets"] == TARGETS
            and len(set(TARGETS.values())) == len(TARGETS) == 3
            and spec["PairCount"] == old["Parent"]["PairCount"] == 18
            and spec["MappingSource"] == train["MappingSourceSha256"] == old["Parent"]["Mapping"].upper()
            and spec["PhaseSeed"] == train["PhaseSeed"]
            and spec["TrainingPlan"] == candidate["PlanHash"] == coast_model.PLAN_HASH
            and spec["Candidate"] == candidate["Candidate"] == train["Candidate"]
            and spec["ModelHash"] == candidate["ModelHash"], "inconsistent coast registrations")
    return spec


def parent(spec, candidate, mapping):
    file = candidate / "model.json"
    require(coast_model.digest(file) == spec["ModelHash"] == (candidate / "frozen.sha256").read_text("ascii"),
            "wrong frozen coast model")
    require(coast_model.digest(mapping) == spec["MappingSource"], "wrong B1 mapping")
    model, source = read(file), read(mapping)
    require(model["version"] == spec["Candidate"] and model["plan"] == spec["TrainingPlan"]
            and model["phase_seed"] == spec["PhaseSeed"] and model["sources"] == coast_model.sources()
            and len(model["weights"]) == 9 and np.isfinite(model["weights"]).all(), "coast parent mismatch")
    require(all(source[key] == model["mapping"][key] for key in ("pairs", "ids")), "changed ordered mapping")
    return model


def fingerprint(graph):
    return dict(Nodes=graph.n, Edges=len(graph.dst), Ids=sha(graph.ids), OutDegree=sha(np.diff(graph.row)),
                Targets=sha(graph.dst), Weights=sha(graph.w))


def check_source(spec, graph, mapping):
    require(graph.row.shape == (graph.n + 1,) and graph.row[0] == 0 and graph.row[-1] == len(graph.dst)
            and graph.dst.dtype == np.dtype("<i4") and graph.dst.shape == graph.w.shape
            and np.isfinite(graph.w).all() and fingerprint(graph) == spec["Graph"], "wrong coast graph")
    coast_model.check_mapping(graph, mapping)
    pairs = mapping["pairs"]
    mask = locked.lock_mask(graph, pairs)
    require(int(mask.sum()) == len(pairs) == spec["PairCount"], "wrong lock count")
    slots = []
    for (src, dst), ids in zip(pairs, mapping["ids"]):
        start, stop = graph.row[src:src+2]
        slot = int(start + np.flatnonzero(mask[start:stop]).item())
        weight = float(graph.w[slot])
        require(graph.dst[slot] == dst and weight != 0, "invalid locked edge")
        slots.append(dict(Pair=[src, dst], Ids=ids, Slot=slot, Weight=weight.hex()))
    # The frozen inputs may be shared across passes. Targets alone are copied.
    for array in (graph.row, graph.ids, graph.dst, graph.w):
        array.flags.writeable = False
    return slots


def inputs(spec, candidate):
    versions = dict(Python=sys.version.split()[0], NumPy=np.__version__, PyArrow=pyarrow.__version__)
    require(versions == spec["Dependencies"], "wrong CT-08 dependencies")
    model = parent(spec, candidate, directory("FLIGHTLAB_BRAIN_B1") / "mapping.json")
    identity, graph, _ = b1.base()
    require(identity == model["profile"], "wrong CPU build")
    slots = check_source(spec, graph, model["mapping"])
    header = dict(Plan=EXPECTED, Program=probe.digest(Path(__file__)), Parent=spec["ModelHash"],
                  Mapping=spec["MappingSource"], Dependencies=versions, Slots=slots)
    return graph, model["mapping"]["pairs"], header


def cache_path(folder, seed):
    return folder / f"CT08-{seed}.i32"


def cached_audit(spec, original, pairs, seed, folder):
    # The registered digest covers the raw array, not a self-reported cache identity.
    path = cache_path(folder, seed)
    require(path.stat().st_size == original.dst.nbytes, "wrong target array size")
    graph = copy.copy(original)
    graph.dst = np.memmap(path, mode="r", dtype="<i4")
    require(sha(graph.dst) == spec["KnownTargets"][str(seed)], "wrong cached target")
    return locked.audit(original, graph, pairs, spec["Rewire"])


def encode(data):
    return json.dumps(data, allow_nan=False, sort_keys=True, separators=(",", ":")) + "\n"


def check_passes(spec, graph, pairs, folder, rows):
    policy = spec["Rewire"]
    expected = [(seed, i) for seed in policy["Seeds"] for i in range(1, policy["RepeatsPerSeed"]+1)]
    require([(row["Seed"], row["Pass"]) for row in rows] == expected, "missing or reordered builds")
    results = []
    for seed in policy["Seeds"]:
        first, second = [r for r in rows if r["Seed"] == seed]
        require(encode(first) == encode(dict(second, Pass=1)), "different repeated build or repair trace")
        repairs = first["Repairs"]
        require(isinstance(repairs, list) and len(repairs) <= policy["MaxRepairs"]
                and all(type(n) is int and 0 < n <= len(graph.dst) for n in repairs), "invalid repair trace")
        evidence = cached_audit(spec, graph, pairs, seed, folder)
        require(encode(first) == encode(dict(Pass=1, Seed=seed, Repairs=repairs, **evidence)),
                "changed structural evidence")
        results.append(dict(Seed=seed, Repairs=repairs, **evidence))
    require(len({r["Targets"] for r in results}) == len(policy["Seeds"]), "repeated target")
    return results


def build(spec, graph, pairs, folder, journal):
    policy = spec["Rewire"]
    rows = []
    for seed in policy["Seeds"]:
        for i in range(1, policy["RepeatsPerSeed"]+1):
            result, evidence = locked.rewire(graph, pairs, seed, policy)
            row = dict(Pass=i, **evidence)
            journal.write(encode(row))
            journal.flush()
            require(row["Seed"] == seed and row["Targets"] == spec["KnownTargets"][str(seed)]
                    and row["Preserved"] == spec["PairCount"], "unregistered graph")
            if i == 1:
                with cache_path(folder, seed).open("xb") as out:
                    result.dst.tofile(out)
            else:
                require(encode(row) == encode(dict(rows[-1], Pass=i)), "non-reproducible rewire")
            del result
            rows.append(row)
            print(seed, i, row["Targets"], row["Repairs"], flush=True)
    return check_passes(spec, graph, pairs, folder, rows)


def run(candidate, folder, verify):
    spec = read_plan()
    require(not folder.is_relative_to(HERE.parent) and not folder.is_relative_to(candidate),
            "use a separate external CT-08 folder")
    log, summary, seal = folder / "builds.jsonl", folder / "summary.json", folder / "frozen.sha256"
    if verify:
        require(probe.digest(summary) == seal.read_text("ascii"), "changed CT-08 summary")
        graph, pairs, header = inputs(spec, candidate)
        rows = [json.loads(line, object_pairs_hook=unique) for line in log.read_bytes().splitlines()]
        results = check_passes(spec, graph, pairs, folder, rows)
        expected = dict(**header, Journal=probe.digest(log), Graphs=results)
        require(encode(expected).encode() == summary.read_bytes(), "changed CT-08 evidence")
    else:
        folder.mkdir(exist_ok=False)
        with log.open("x", encoding="ascii", newline="\n") as journal:
            try:
                graph, pairs, header = inputs(spec, candidate)
                results = build(spec, graph, pairs, folder, journal)
                require(fingerprint(graph) == spec["Graph"], "original graph changed during build")
                require(read_plan() == spec and probe.digest(Path(__file__)) == header["Program"], "source drift")
            except Exception as error:
                journal.write(encode(dict(Failure=type(error).__name__, Reason=str(error))))
                raise
        with summary.open("x", encoding="ascii", newline="\n") as output:
            output.write(encode(dict(**header, Journal=probe.digest(log), Graphs=results)))
        with seal.open("x", encoding="ascii") as output:
            output.write(probe.digest(summary))
    print("PASS CT-08", "verification" if verify else "build", probe.digest(summary))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true")
    args = parser.parse_args()
    run(args.candidate.resolve(), args.output.resolve(), args.verify)
