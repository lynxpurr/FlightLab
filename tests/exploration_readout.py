"""Registered arithmetic readouts on artificial bank observations. No commands."""
import argparse
from hashlib import sha256
from pathlib import Path

from exploration_bank import observe, quantize
from exploration_baseline_audit import directions
from exploration_drive import Drive, MODES, save
from exploration_layers import window_differences

PLAN = "3015526cbf0a1c6f316e3b59e1868d593cf67c58df2810a589abbe613dcce5c9"
REGISTRATION = Path(__file__).resolve().parents[1] / "docs/flybrain-exploration-readout-plan.md"
CONTROLS = ("Silent", "Clock", "Random", "Continuous")


def direct(stimulus):
    if (not isinstance(stimulus, (list, tuple)) or len(stimulus) != 5 or
            any(type(x) is not int or not 0 <= x <= 8 for x in stimulus) or
            (stimulus[3], stimulus[4]) not in ((0, 0), (1, 0), (0, 8))):
        raise ValueError("invalid stimulus")
    return (stimulus[1]-stimulus[2])/8


def gain(stimulus):
    return direct(stimulus)*(1+stimulus[3]+stimulus[4]/8)


def axes(yaw):
    return dict(Pitch=0, Roll=0, Yaw=yaw, Thrust=0)


def decision(i, yaw, stimulus=None):
    return dict(Window=i, Tick=6*i, Stimulus=stimulus, Raw=axes(yaw),
                Limited=axes(min(1, max(-1, yaw))), Command=None)


def stream(inputs, windows):
    """The two encoded readouts share a delivered stimulus, never the raw angle."""
    drives = {mode: Drive(mode) for mode in MODES}
    random = directions(65001, 1)
    for i, bank in observe(inputs, windows):
        symbol = quantize(bank)
        rows = {}
        for mode, drive in drives.items():
            stimulus = drive.commit(i, symbol)["Stimulus"]
            rows["Direct."+mode] = decision(i, direct(stimulus), stimulus)
            rows["Gain."+mode] = decision(i, gain(stimulus), stimulus)
        rows["Silent"] = decision(i, 0)
        rows["Clock"] = decision(i, .5 if i % 4 < 2 else -.5)
        rows["Random"] = decision(i, next(random)/2)
        rows["Continuous"] = decision(i, 0 if bank == "H" else 2*bank)
        yield symbol, rows


def frames(values):
    return [dict(Window=i, Tick=i*6, Observed=False) if v == "H" else
            dict(Window=i, Tick=i*6, Observed=True, Bank=v) for i, v in enumerate(values)]


def record(sign, name, values):
    inputs = frames(["H" if v == "H" else sign*v for v in values])
    symbols, runs = [], {}
    for symbol, rows in stream(inputs, 8):
        symbols.append(symbol)
        for key, row in rows.items():
            runs.setdefault(key, []).append(row)
    return dict(Sign=sign, Variant=name, Frames=inputs, Symbols=symbols, Runs=runs, Applied=None)


def fixed_pairs():
    for readout in ("Direct.", "Gain."):
        for mode in MODES[1:]:
            yield readout+"Off", readout+mode
    for mode in MODES:
        yield "Direct."+mode, "Gain."+mode
    for control in CONTROLS:
        yield "Direct.Off", control


def check_plan():
    if sha256(REGISTRATION.read_bytes()).hexdigest() != PLAN:
        raise ValueError("readout registration mismatch")


def generate():
    check_plan()
    base = ["H", 0, 1/8, 1/4, 3/8, 1/2, "H", 1/4]
    within = ["H", 1/16, 0, 3/16, 7/16, 3/4, "H", 5/16]
    across = base.copy()
    across[2] = 3/16
    cases, fixed, perturbed = [], [], []
    for sign in (1, -1):
        baseline = record(sign, "Base", base)
        for case in (baseline, record(sign, "Within", within), record(sign, "Across", across)):
            cases.append(case)
            runs = case["Runs"]
            for a, b in fixed_pairs():
                fixed.append(dict(Sign=sign, Variant=case["Variant"], Left=a, Right=b,
                                  **window_differences(runs[a], runs[b]), Applied=None))
            if case is not baseline:
                for name, rows in runs.items():
                    perturbed.append(dict(Sign=sign, Variant=case["Variant"], Path=name,
                                          **window_differences(baseline["Runs"][name], rows), Applied=None))
    return dict(Format="FLY-003/af-05-readout-v1", Plan=PLAN, Cases=cases, Fixed=fixed, Perturbed=perturbed)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print("AF-05 synthetic readouts", save(generate(), args.output))
