"""AT-12. Lock the actual CSR slots, including during duplicate repair. No training."""

import copy
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import b1
from full import require, unique
from rewire import keys, sha
from sparse import HERE, probe

PLAN = HERE.parent / "docs" / "flybrain-attribution-v1.json"
EXPECTED = "c888465e5d4b08a52f8af9b80b911f91fe926efa09c1c595fbe2f225ad7a5712"


def read_plan():
    require(probe.digest(PLAN) == EXPECTED, "attribution-v1 fingerprint")
    plan = json.loads(PLAN.read_bytes(), object_pairs_hook=unique)
    for key, digest in plan["Baselines"].items():
        path = PLAN.parent / f"flybrain-{key}-v1.json"
        require(probe.digest(path) == digest, f"changed {key}-v1")
    for seed, phase in plan["Encoder"]["InitialPhase"].items():
        require(np.array_equal(np.random.default_rng(int(seed)).random(9), phase), "phase drift")
    return plan


def lock_mask(graph, pairs):
    indices = np.asarray(pairs)
    require(
        indices.ndim == 2 and indices.shape[1] == 2 and len(indices) > 0
        and indices.dtype.kind in "iu" and indices.min() >= 0 and indices.max() < graph.n
        and len(np.unique(indices)) == indices.size,
        "expected disjoint directed pairs in range",
    )
    locked = np.zeros(len(graph.dst), dtype=bool)
    for src, dst in indices:
        start, stop = graph.row[src : src + 2]
        matches = np.flatnonzero(graph.dst[start:stop] == dst)
        require(len(matches) == 1, "missing or ambiguous direct link")
        locked[start + matches[0]] = True
    require(not locked.all(), "no movable slots")
    return locked


def conflicts(source, target, n, locked):
    """Sort within whole rows. A locked copy always wins, even in a later slot."""
    bad = []
    left = 0
    while left < len(source):
        end = min(left + 500_000, len(source))
        right = np.searchsorted(source, source[end - 1], side="right")
        span = slice(left, right)
        s, d = source[span], target[span]
        edge = keys(s, d, n)
        order = np.argsort(2 * edge - locked[span], kind="stable")
        duplicates = order[1:][np.diff(edge[order]) == 0]
        bad.extend([left + duplicates, left + np.flatnonzero(s == d)])
        left = right
    slots = np.unique(np.concatenate(bad))
    require(not locked[slots].any(), "conflict in locked slots")
    return slots


def audit(original, graph, pairs, policy):
    """Recheck the finished graph independently of the shuffle and repair trace."""
    locked = lock_mask(original, pairs)
    require(
        original.n == graph.n and np.array_equal(original.row, graph.row)
        and np.array_equal(original.ids, graph.ids) and np.array_equal(original.w, graph.w),
        "changed source slots, weights or IDs",
    )
    target = graph.dst
    require(
        target.shape == original.dst.shape and target.dtype == original.dst.dtype
        and target.min() >= 0 and target.max() < graph.n,
        "invalid targets",
    )
    require(np.array_equal(original.dst[locked], target[locked]), "lost locked slot")
    degree = np.bincount(target, minlength=graph.n)
    require(np.array_equal(degree, np.bincount(original.dst, minlength=graph.n)), "changed in-degree")
    # Count edge-set intersection, not moves between slots belonging to the same source.
    retained = 0
    for start in range(0, graph.n, 5000):
        stop = min(start + 5000, graph.n)
        rows = graph.row[start : stop + 1]
        src = np.repeat(np.arange(start, stop), np.diff(rows))
        span = slice(rows[0], rows[-1])
        before = keys(src, original.dst[span], graph.n)
        after = keys(src, target[span], graph.n)
        require(not np.any(src == target[span]), "self-loop")
        require(len(np.unique(after)) == len(after), "duplicate edge")
        retained += len(np.intersect1d(before, after, assume_unique=True))
    moved = len(target) - retained
    free = len(target) - int(locked.sum())
    all_rate, free_rate = moved / len(target), moved / free
    require(
        all_rate >= policy["MinAllEdgeChange"] and free_rate >= policy["MinUnlockedEdgeChange"],
        "insufficient rewiring",
    )
    return dict(
        Edges=len(target), Unlocked=free, Preserved=int(locked.sum()), Retained=retained,
        Changed=all_rate, ChangedUnlocked=free_rate, InDegree=sha(degree),
        OutDegree=sha(np.diff(graph.row)), Weights=sha(graph.w), Ids=sha(graph.ids),
        Original=sha(original.dst), Targets=sha(target),
    )


def rewire(graph, pairs, seed, policy):
    locked = lock_mask(graph, pairs)
    movable = np.flatnonzero(~locked)
    source = np.repeat(np.arange(graph.n, dtype=np.int32), np.diff(graph.row))
    target = graph.dst.copy()
    rng = np.random.default_rng(seed)
    target[movable] = rng.permutation(target[movable])
    repairs = []
    while True:
        bad = conflicts(source, target, graph.n, locked)
        if not len(bad):
            break
        require(len(repairs) < policy["MaxRepairs"], "locked rewire failed to converge")
        repairs.append(len(bad))
        extra = movable[rng.integers(len(movable), size=max(128, len(bad)))]
        slots = np.union1d(bad, extra)
        target[slots] = rng.permutation(target[slots])
    target.flags.writeable = False
    result = copy.copy(graph)
    result.dst = target
    return result, dict(Seed=seed, Repairs=repairs, **audit(graph, result, pairs, policy))


def check_graphs(folder):
    plan = read_plan()
    parent, policy = plan["Parent"], plan["Rewire"]
    for key in ("Model", "Mapping", "Weights"):
        require(probe.digest(folder / (key.lower() + ".json")) == parent[key], "wrong B1 " + key)
    model = json.loads((folder / "model.json").read_bytes(), object_pairs_hook=unique)
    mapping = json.loads((folder / "mapping.json").read_bytes(), object_pairs_hook=unique)
    identity, graph, _ = b1.base()
    require(identity == model["profile"], "wrong B1 build")
    require(np.__version__ == "1.26.4", "unexpected NumPy version for locked-targets-v1")
    require(probe.digest(HERE / "b1.py") == model["sources"]["b1.py"], "B1 source drift")
    require(
        dict(Nodes=graph.n, Edges=len(graph.dst), Ids=sha(graph.ids), OutDegree=sha(np.diff(graph.row)),
             Targets=sha(graph.dst), Weights=sha(graph.w)) == plan["Graph"],
        "wrong source graph",
    )
    pairs = mapping["pairs"]
    require(
        len(pairs) == parent["PairCount"] and graph.ids[pairs].astype(str).tolist() == mapping["ids"],
        "wrong directed pairs",
    )
    seen = set()
    for seed in policy["Seeds"]:
        evidence = None
        for _ in range(policy["RepeatsPerSeed"]):
            result, current = rewire(graph, pairs, seed, policy)
            del result
            require(evidence is None or current == evidence, "non-reproducible rewire")
            evidence = current
        require(evidence["Targets"] not in seen, "duplicate graph")
        seen.add(evidence["Targets"])
        print(json.dumps(evidence, allow_nan=False), flush=True)


if __name__ == "__main__":
    check_graphs(Path(sys.argv[1]))
