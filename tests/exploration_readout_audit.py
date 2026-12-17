"""Reconstruct AF-05 artificial readouts from radians and raw symbol prefixes."""
import argparse
from collections import defaultdict
from hashlib import sha256
from itertools import product
import json
from pathlib import Path

from exploration_drive_audit import MODES, SLOTS, canonical, count, reference, unique_keys

PLAN = "3015526cbf0a1c6f316e3b59e1868d593cf67c58df2810a589abbe613dcce5c9"
PATHS = [f"{kind}.{mode}" for mode in MODES for kind in ("Direct", "Gain")]
CONTROLS = ["Silent", "Clock", "Random", "Continuous"]
AXES = ("Pitch", "Roll", "Yaw", "Thrust")


def expected_row(i, stimulus, raw):
    limited = 1 if raw >= 1 else -1 if raw <= -1 else raw
    return dict(Window=i, Tick=i*6, Stimulus=stimulus, Command=None,
                Raw=dict(Pitch=0, Roll=0, Yaw=raw, Thrust=0),
                Limited=dict(Pitch=0, Roll=0, Yaw=limited, Thrust=0))


def encoded(prefix):
    """Derive yaw from signed symbols, without passing any slots to a readout."""
    x, past = prefix[-1], prefix[:-1]
    i = len(past)
    direction = 0 if x == "H" else x
    changed = x != "H" and (not past or x != past[-1])
    rows = {}
    for mode in MODES:
        stimulus = reference(mode, prefix)["Stimulus"]
        reduction = count(past, x) if mode == "Habituation" and x != "H" else 0
        normal = direction*(4-reduction)/8
        double = (mode == "Background" and i % 4 == 0) or (mode == "Novelty" and changed)
        rows["Direct."+mode] = expected_row(i, stimulus, normal)
        rows["Gain."+mode] = expected_row(i, stimulus, normal*2 if double else normal)
    return rows


def random_step(state):
    state = (state ^ (state*8192)) % 2**32
    state ^= state//131072
    return (state ^ (state*32)) % 2**32


def sample(values):
    # All registered angles are exact multiples of 1/16 radian.
    frames, symbols, runs = [], [], {name: [] for name in PATHS+CONTROLS}
    state = 65001
    for i, v in enumerate(values):
        frame = dict(Window=i, Tick=6*i, Observed=v != "H")
        x = "H"
        if v != "H":
            frame["Bank"] = v
            size = 0 if abs(v) <= .125 else 2 if abs(v) >= .375 else 1
            x = -size if v < 0 else size
        frames.append(frame)
        symbols.append(x)
        rows = encoded(symbols)
        state = random_step(state)
        controls = (0, (.5, .5, -.5, -.5)[i % 4], state % 2 - .5, 0 if x == "H" else float(v+v))
        for name, value in zip(CONTROLS, controls, strict=True):
            rows[name] = expected_row(i, None, value)
        for name, row in rows.items():
            runs[name].append(row)
    return dict(Frames=frames, Symbols=symbols, Runs=runs, Applied=None)


def diff(a, b):
    result = dict(Command=None, Applied=None)
    for layer in ("Stimulus", "Raw", "Limited"):
        if layer == "Stimulus" and (a[0][layer] is None or b[0][layer] is None):
            result[layer] = None
            continue
        result[layer] = {}
        for j, name in enumerate(SLOTS if layer == "Stimulus" else AXES):
            key = j if layer == "Stimulus" else name
            flags = [left[layer][key] != right[layer][key] for left, right in zip(a, b, strict=True)]
            result[layer][name] = dict(FirstWindow=flags.index(True) if any(flags) else None,
                                       DifferentWindows=sum(flags))
    return result


def verify(raw):
    registration = Path(__file__).resolve().parents[1] / "docs/flybrain-exploration-readout-plan.md"
    if sha256(registration.read_bytes()).hexdigest() != PLAN:
        raise ValueError("readout plan mismatch")
    actual = json.loads(raw, object_pairs_hook=unique_keys)
    cases, fixed, perturbed = [], [], []
    # Separate the list of planned pairs from the producer's path generator.
    pairs = [(kind+".Off", kind+"."+mode) for kind in ("Direct", "Gain")
             for mode in ("Background", "Novelty", "Habituation")]
    pairs.extend(zip(PATHS[::2], PATHS[1::2]))
    pairs.extend(("Direct.Off", name) for name in CONTROLS)
    for sign in (1, -1):
        for variant, units in (("Base", [0, 2, 4, 6, 8, 4]),
                               ("Within", [1, 0, 3, 7, 12, 5]),
                               ("Across", [0, 3, 4, 6, 8, 4])):
            values = [sign*n/16 if n else 0 for n in units]
            case = sample(["H", *values[:5], "H", values[5]])
            cases.append(dict(Sign=sign, Variant=variant, **case))
            runs = case["Runs"]
            for a, b in pairs:
                fixed.append(dict(Sign=sign, Variant=variant, Left=a, Right=b, **diff(runs[a], runs[b])))
            if variant == "Base":
                base = runs
            else:
                for name in PATHS+CONTROLS:
                    perturbed.append(dict(Sign=sign, Variant=variant, Path=name, **diff(base[name], runs[name])))
    wanted = dict(Format="FLY-003/af-05-readout-v1", Plan=PLAN, Cases=cases, Fixed=fixed, Perturbed=perturbed)
    if canonical(actual) != canonical(wanted):
        raise ValueError("readout report differs from registered inputs or reconstruction")
    return dict(Cases=len(cases), Windows=sum(len(v) for c in cases for v in c["Runs"].values()),
                Fixed=len(fixed), Perturbed=len(perturbed))


def sweep(subject, histories=None):
    if histories is None:
        histories = product(("H", -2, -1, 0, 1, 2), repeat=5)
    groups = {name: {k: defaultdict(set) for k in ("Raw", "Limited")} for name in PATHS}
    different = {name: dict(Raw=0, Limited=0) for name in PATHS}
    masked = dict.fromkeys(PATHS, 0)
    total = windows = 0
    for symbols in histories:
        total += 1
        # Use an exact interior representative for each quantized symbol.
        frames = [dict(Window=i, Tick=6*i, Observed=False) if x == "H" else
                  dict(Window=i, Tick=6*i, Observed=True, Bank=x/4) for i, x in enumerate(symbols)]
        for i, (x, (delivered, rows)) in enumerate(zip(symbols, subject(frames, len(symbols)), strict=True)):
            expected = encoded(symbols[:i+1])
            actual = {name: rows.get(name) for name in PATHS}
            if canonical((delivered, actual)) != canonical((x, expected)):
                raise ValueError(f"readout mismatch at {symbols}, window {i}")
            windows += 1
            for name, row in actual.items():
                off = actual[name.split(".")[0]+".Off"]
                for key in ("Raw", "Limited"):
                    value = row[key]["Yaw"]
                    groups[name][key][i, x].add(value)
                    different[name][key] += value != off[key]["Yaw"]
                masked[name] += row["Raw"]["Yaw"] != off["Raw"]["Yaw"] and row["Limited"] == off["Limited"]
    paths = {}
    for name in PATHS:
        stats = dict(Windows=windows, Groups=len(groups[name]["Raw"]), Masked=masked[name])
        for key, buckets in groups[name].items():
            sizes = [len(s) for s in buckets.values()]
            stats[key] = dict(Sensitive=sum(n > 1 for n in sizes), MaxDistinct=max(sizes),
                              Different=different[name][key])
        paths[name] = stats
    return dict(Histories=total, Windows=windows*len(PATHS), Paths=paths)


if __name__ == "__main__":
    from exploration_drive import save
    from exploration_readout import stream

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("traces", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    raw = args.traces.read_bytes()
    result = dict(Format="FLY-003/af-05-readout-audit-v1", Plan=PLAN, SourceSHA256=sha256(raw).hexdigest(),
                  Samples=verify(raw), Exhaustive=sweep(stream))
    print("PASS", result["Samples"], result["Exhaustive"]["Windows"], save(result, args.output))
