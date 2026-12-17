"""Synthetic AF-05 local bank mapping and independent replay. No flight data."""
import argparse
from array import array
from itertools import product
import math
from pathlib import Path
import struct

from exploration_drive import replay, save
from exploration_drive_audit import MODES, canonical, differences, reference


def single(value):
    if type(value) not in (float, int):
        raise ValueError("expected numeric bank")
    try:
        return struct.unpack("!f", struct.pack("!f", value))[0]
    except (OverflowError, struct.error) as error:
        raise ValueError("bank outside binary32") from error


BANK_LIMIT = single(math.pi)


def observation(frame, i):
    """Validate one delivery against the next expected decision boundary."""
    if (not isinstance(frame, dict) or type(frame.get("Window")) is not int or frame["Window"] != i
            or type(frame.get("Tick")) is not int or frame["Tick"] != i*6):
        raise ValueError("invalid window or tick")
    if frame.get("Observed") is True:
        bank = single(frame.get("Bank"))
        if not math.isfinite(bank) or abs(bank) > BANK_LIMIT:
            raise ValueError("non-finite or out-of-range bank")
        return bank
    if frame.get("Observed") is False and "Bank" not in frame:
        return "H"
    raise ValueError("invalid observation")


def observe(frames, windows):
    """Project one delivered, validated binary32 angle or H. Reject tail loss."""
    if type(windows) is not int or windows <= 0:
        raise ValueError("invalid horizon")
    for i, frame in zip(range(windows), frames, strict=True):
        yield i, observation(frame, i)


def quantize(bank):
    return "H" if bank == "H" else round(2*min(1, max(-1, bank / .5)))


def deliver(frames, windows):
    for i, bank in observe(frames, windows):
        yield dict(Window=i, Symbol=quantize(bank))


def interval(value):
    """Reference for the registered raw values, independent of scale/round."""
    if value == "H":
        return "H"
    angle = array("f", [value])[0]
    if abs(angle) <= .125:
        return 0
    magnitude = 1 if abs(angle) < .375 else 2
    return -magnitude if angle < 0 else magnitude


def checked_case(values):
    frames = [dict(Window=i, Tick=6*i, Observed=False) if v == "H" else
              dict(Window=i, Tick=6*i, Observed=True, Bank=v) for i, v in enumerate(values)]
    expected = [interval(v) for v in values]
    runs = {}
    for mode in MODES:
        actual = list(replay(mode, deliver(frames, len(values))))
        wanted = [reference(mode, expected[:end]) for end in range(1, len(values)+1)]
        if canonical(actual) != canonical(wanted):
            raise ValueError(f"bank replay mismatch {values} {mode}")
        runs[mode] = actual
    return dict(Frames=frames, Symbols=[r["Symbol"] for r in runs["Off"]], Runs=runs)


def boundary_check():
    # Three adjacent binary32 values at each positive tie, then their negatives.
    positive = [1/8-2**-27, 1/8, 1/8+2**-26, 3/8-2**-25, 3/8, 3/8+2**-25,
                .5, array("f", [math.pi])[0]]
    points = ["H", 0] + positive + [-v for v in positive]
    histories = windows = 0
    for values in product(points, repeat=3):
        case = checked_case(values)
        histories += 1
        windows += sum(len(rows) for rows in case["Runs"].values())
    return dict(Inputs=len(points), Histories=histories, ModeWindows=windows)


def delta(a, b):
    changed = [i for i, (x, y) in enumerate(zip(a, b, strict=True)) if x != y]
    return dict(FirstWindow=changed[0] if changed else None, DifferentWindows=len(changed))


def bank_delta(left, right):
    for a, b in zip(left, right, strict=True):
        if (a["Window"], a["Tick"], a["Observed"]) != (b["Window"], b["Tick"], b["Observed"]):
            raise ValueError("misaligned bank observations")
    return delta([r.get("Bank", "H") for r in left], [r.get("Bank", "H") for r in right])


def report():
    base = ["H", 0, 1/8, 1/4, 3/8, 1/2, "H", 1/4]
    within = ["H", 1/16, 0, 3/16, 7/16, 3/4, "H", 5/16]
    across = base.copy()
    across[2] = 3/16
    cases, pairs = [], []
    for sign in (1, -1):
        group = {}
        for variant, angles in (("Base", base), ("Within", within), ("Across", across)):
            values = ["H" if v == "H" else sign*v for v in angles]
            group[variant] = checked_case(values)
            cases.append(dict(Sign=sign, Variant=variant, **group[variant]))
        left = group["Base"]
        for name in ("Within", "Across"):
            right = group[name]
            for mode in MODES:
                pairs.append(dict(Sign=sign, Variant=name, Mode=mode,
                                  Bank=bank_delta(left["Frames"], right["Frames"]),
                                  Symbol=delta(left["Symbols"], right["Symbols"]),
                                  Stimulus=differences(left["Runs"][mode], right["Runs"][mode])))
    windows = sum(len(rows) for case in cases for rows in case["Runs"].values())
    return dict(Format="FLY-003/af-05-bank-v1", Hz=120, WindowSteps=6, ModeWindows=windows,
                Cases=cases, Pairs=pairs, Boundary=boundary_check())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    result = report()
    print("PASS", result["ModeWindows"], len(result["Pairs"]), result["Boundary"], save(result, args.output))
