"""Registered arithmetic readouts on artificial bank observations. No commands."""
import argparse
from dataclasses import dataclass
from hashlib import sha256
from pathlib import Path

from exploration_bank import observe, quantize
from exploration_drive import MODES, State, advance, save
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


@dataclass(frozen=True)
class ReadoutState:
    drives: tuple[State, ...] = tuple(State() for _ in MODES)
    random_state: int = 65001

    @property
    def window(self):
        return self.drives[0].window


def evaluate(state, bank):
    """Compute all twelve rows together. Adoption of the next state commits the window."""
    i, symbol = state.window, quantize(bank)
    rows, after = {}, []
    for mode, before in zip(MODES, state.drives, strict=True):
        if before.window != i:
            raise ValueError("unsynchronized drive")
        stimulus, next_state = advance(mode, before, symbol)
        after.append(next_state)
        for name, read in (("Direct", direct), ("Gain", gain)):
            rows[name+"."+mode] = decision(i, read(stimulus), list(stimulus))

    # Carry the actual xorshift32 state so a restart never replays the generator.
    seed = state.random_state
    seed ^= (seed << 13) & 0xffffffff
    seed ^= seed >> 17
    seed ^= (seed << 5) & 0xffffffff
    rows["Silent"] = decision(i, 0)
    rows["Clock"] = decision(i, .5 if i % 4 < 2 else -.5)
    rows["Random"] = decision(i, .5 if seed & 1 else -.5)
    rows["Continuous"] = decision(i, 0 if bank == "H" else 2*bank)
    return (symbol, rows), ReadoutState(tuple(after), seed)


def stream(inputs, windows):
    state = ReadoutState()
    for _, bank in observe(inputs, windows):
        output, state = evaluate(state, bank)
        yield output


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


def sequences():
    base = ["H", 0, 1/8, 1/4, 3/8, 1/2, "H", 1/4]
    within = ["H", 1/16, 0, 3/16, 7/16, 3/4, "H", 5/16]
    across = base.copy()
    across[2] = 3/16
    return dict(Base=base, Within=within, Across=across)


def generate():
    check_plan()
    cases, fixed, perturbed = [], [], []
    for sign in (1, -1):
        for name, values in sequences().items():
            case = record(sign, name, values)
            cases.append(case)
            runs = case["Runs"]
            for a, b in fixed_pairs():
                fixed.append(dict(Sign=sign, Variant=case["Variant"], Left=a, Right=b,
                                  **window_differences(runs[a], runs[b]), Applied=None))
            if name == "Base":
                baseline = runs
            else:
                for path, rows in runs.items():
                    perturbed.append(dict(Sign=sign, Variant=name, Path=path,
                                          **window_differences(baseline[path], rows), Applied=None))
    return dict(Format="FLY-003/af-05-readout-v1", Plan=PLAN, Cases=cases, Fixed=fixed, Perturbed=perturbed)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print("AF-05 synthetic readouts", save(generate(), args.output))
