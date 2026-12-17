"""Fixed-input MA-04 readout comparisons on the unmodified post-release controls only."""
import argparse
from collections import Counter, defaultdict
import gzip
from hashlib import sha256
import json
from pathlib import Path

from companion_audit import read, require, timeline
from companion_channels_audit import check_stream, clip, f32
from companion_gaps_audit import repeated
from companion_release_audit import boundary


def steering(x, weights):
    if weights is None:
        return .46*x[0] - .35*x[2] + .11*x[4], .58*x[0] + .07*x[3]
    roll = yaw = 0.
    for i, v in enumerate(x):
        roll += weights["Roll"][i] * v
        yaw += weights["Yaw"][i] * v
    return roll, yaw


def mixed(sample, weights):
    x, p = sample["Signal"][:5], sample["Pulses"]
    q = [(p[i] - p[i + 1]) / 8 for i in range(0, 10, 2)]
    require(x[1] == q[1] == 0, "nonempty second slot")
    raw = [steering(v, weights) for v in (x, q[:1] + x[1:], x[:1] + q[1:], q)]
    for base, bearing, body, both in zip(*raw):
        require(abs((bearing - base) + (body - base) - (both - base)) <= 1e-14, "readout decomposition")
    return [tuple(clip(f32(v)) for v in axes) for axes in raw]


def measure(group, sample, pilot, weights):
    teacher = mixed(sample, None)
    direct = mixed(sample, weights)
    current = teacher[0] if pilot == "Teacher" else direct[3]
    require(current == tuple(f32(sample["Applied"][k]) for k in ("Roll", "Yaw")), "source action")
    group["Windows"] += 1
    group["AtBearingLimit"] += abs(sample["Signal"][0]) == 1
    group["NonzeroBearingZeroPulses"] += (sample["Signal"][0] != 0 and
                                          sample["Pulses"][0] == sample["Pulses"][1])

    def add(key, a, b):
        group[key + "Changed"] += a != b
        group[key + "MeanL1"] += abs(a[0] - b[0]) + abs(a[1] - b[1])

    for name, actions in (("Teacher", teacher), ("Direct", direct)):
        for mode, result in zip(("Bearing", "Body", "Both"), actions[1:]):
            add(name + mode, actions[0], result)
    add("WeightsContinuous", teacher[0], direct[0])
    add("WeightsQuantized", teacher[3], direct[3])


def audit(model, channels, gaps):
    base, summary = (read(d / "summary.json") for d in (channels, gaps))
    require(summary["Format"] == "FLY-004/ma-04-turns-gaps-v1" and
            base["Format"] == "FLY-004/ma-04-turns-channels-v1" and
            all(summary[k] == base[k] for k in ("FrozenCandidate", "FrozenPlan")), "quantization sources")
    weights = read(model / "candidate.json", summary["FrozenCandidate"])["CountReadout"]
    read(model / "plan.json", summary["FrozenPlan"])
    refs = read(gaps / "controls.json")
    require(len(refs) == len({r["Key"] for r in refs}) == 28 and
            (gaps / "controls.json").read_bytes() == (channels / "controls.json").read_bytes(), "controls")
    hashes = dict(repeated(channels / "samples.jsonl.gz", refs))
    groups = defaultdict(Counter)
    expected = Counter()
    with gzip.open(gaps / "samples.jsonl.gz", "rb") as stream:
        for ref in refs:
            pilot = ref["Basis"]["Pilot"]
            line = next(stream)
            require(sha256(line).digest() == hashes[ref["Key"]], "channel original")
            data = json.loads(line)
            require(data["Key"] == ref["Key"] and ref["Flight"]["End"] == "Complete", "full reference")
            seen = timeline(ref["Flight"])
            for seat in "AB":
                log = data[seat]
                detail = ref[seat]
                boundary(detail, seen[seat], ref["Flight"]["Steps"], True)
                require(len(log) == 1200 and check_stream(log, seat, weights if pilot == "Direct" else None,
                        "Full", "Off", 0, detail["Returned"]) == seen[seat], "control history")
                begin = detail["Released"] // 6
                expected[pilot] += len(log) - begin
                for sample in log[begin:]:
                    measure(groups[pilot, sample["Delivered"]["Visible"]], sample, pilot, weights)
            for _ in range(8):  # two start times, each with one permanent and three finite gaps
                next(stream)
        require(stream.read(1) == b"", "extra gap records")
    rows = []
    for (pilot, visible), group in sorted(groups.items()):
        expected[pilot] -= group["Windows"]
        for key in group:
            if key.endswith("MeanL1"):
                group[key] /= group["Windows"]
        rows.append(dict(Source=pilot, Visible=visible, **group))
    require(len(rows) == 4 and not any(expected.values()), "window partition")
    return dict(Format="FLY-004/ma-04-fixed-quantization-v1", References=len(refs), Groups=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "channels", "gaps"):
        parser.add_argument(name, type=Path)
    print(json.dumps(audit(**vars(parser.parse_args())), indent=2, allow_nan=False))
