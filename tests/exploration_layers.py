"""Compare AF-05 synthetic layer traces. No stimulus-to-command mapping."""
import argparse
import math
from pathlib import Path

from exploration_drive import check_symbol, save
from exploration_drive_audit import MODES, SLOTS, canonical, reference

AXES = ("Pitch", "Roll", "Yaw", "Thrust")
LAYERS = ("Raw", "Limited", "Command")


def check_axes(values, bounded=True):
    if not isinstance(values, dict) or set(values) != set(AXES):
        raise ValueError("expected four axes")
    for x in values.values():
        if type(x) not in (int, float) or (type(x) is float and not math.isfinite(x)) or (bounded and abs(x) > 1):
            raise ValueError("invalid control value")


def verify(trace):
    if not isinstance(trace, dict) or not {"Mode", "Decisions", "EndStep", "Applied"} <= trace.keys():
        raise ValueError("missing trace fields")
    rows, end, steps = trace["Decisions"], trace["EndStep"], trace["Applied"]
    if not isinstance(rows, list) or not rows or (steps is not None and not isinstance(steps, list)):
        raise ValueError("invalid trace rows")
    if trace["Mode"] not in MODES or type(end) is not int or not 0 <= end-6*(len(rows)-1) <= 6:
        raise ValueError("invalid mode or horizon")
    prefix = []
    for i, row in enumerate(rows):
        if (not isinstance(row, dict) or type(row.get("Window")) is not int or row["Window"] != i or
                type(row.get("Tick")) is not int or row["Tick"] != i*6):
            raise ValueError("invalid decision clock")
        check_symbol(row.get("Symbol"))
        prefix.append(row["Symbol"])
        for key in ("Stimulus", *LAYERS):
            if key not in row or (row[key] is None) != (rows[0][key] is None):
                raise ValueError("partial layer " + key)
        if row["Stimulus"] is not None:
            if canonical(row["Stimulus"]) != canonical(reference(trace["Mode"], prefix)["Stimulus"]):
                raise ValueError("stimulus mismatch")
        for key in LAYERS:
            if row[key] is not None:
                check_axes(row[key], bounded=key != "Raw")
        raw, limited, command = (row[key] for key in LAYERS)
        if limited is not None and command is not None and command != limited:
            raise ValueError("incorrect submitted command")
        # A missing intermediate layer remains unmeasured even when both endpoints are known.
        output = limited if limited is not None else command
        if raw is not None and output is not None and any(output[k] != max(-1, min(1, raw[k])) for k in AXES):
            raise ValueError("incorrect limit")

    if steps is not None:
        if len(steps) != end:
            raise ValueError("missing or extra applied steps")
        for t, sample in enumerate(steps, 1):
            if not isinstance(sample, dict) or type(sample.get("Step")) is not int or sample["Step"] != t:
                raise ValueError("invalid step clock")
            check_axes(sample.get("Axes"))
            command = rows[(t-1)//6]["Command"]
            if command is not None and sample["Axes"] != command:
                raise ValueError("held command mismatch")
    return prefix, end


def window_differences(a, b):
    """Count per-channel differences after the caller has established pairing."""
    result = {}
    for layer in ("Stimulus", *LAYERS):
        if a[0][layer] is None or b[0][layer] is None:
            result[layer] = None
            continue
        result[layer] = {}
        for index, name in enumerate(SLOTS if layer == "Stimulus" else AXES):
            key = index if layer == "Stimulus" else name
            changed = [x["Window"] for x, y in zip(a, b, strict=True) if x[layer][key] != y[layer][key]]
            result[layer][name] = dict(FirstWindow=changed[0] if changed else None, DifferentWindows=len(changed))
    return result


def compare(left, right):
    if verify(left) != verify(right):
        raise ValueError("mismatched inputs or endpoints")
    result = dict(LastWindowSteps=left["EndStep"]-left["Decisions"][-1]["Tick"])
    result.update(window_differences(left["Decisions"], right["Decisions"]))
    result["Applied"] = None
    if left["Applied"] and right["Applied"]:
        result["Applied"] = {}
        for axis in AXES:
            changed = [x["Step"] for x, y in zip(left["Applied"], right["Applied"], strict=True)
                       if x["Axes"][axis] != y["Axes"][axis]]
            result["Applied"][axis] = dict(FirstStep=changed[0] if changed else None, DifferentSteps=len(changed))
    return result


def example(mode, raw, limited, command, tail):
    def axes(yaw):
        return dict(Pitch=0, Roll=0, Yaw=yaw, Thrust=0)

    rows = [
        dict(Window=0, Tick=0, Symbol="H", Stimulus=[0]*5, Raw=axes(0), Limited=axes(0), Command=axes(0)),
        dict(Window=1, Tick=6, Symbol=1, Stimulus=[8, 4, 0, 0, 8 if mode == "Novelty" else 0],
             Raw=axes(raw), Limited=axes(limited), Command=axes(command)),
    ]
    steps = [dict(Step=t, Axes=axes(yaw)) for t, yaw in enumerate([0]*6+tail, 1)]
    return dict(Mode=mode, EndStep=6+len(tail), Decisions=rows, Applied=steps)


def examples():
    return dict(
        StimulusOnly=(example("Off", .25, .25, .25, [.25]*6), example("Novelty", .25, .25, .25, [.25]*6)),
        Clipped=(example("Off", 1.5, 1, 1, [1]*6), example("Novelty", 2, 1, 1, [1]*6)),
        Pending=(example("Off", -.25, -.25, -.25, []), example("Novelty", .25, .25, .25, [])),
        Truncated=(example("Off", -.25, -.25, -.25, [-.25]), example("Novelty", .25, .25, .25, [.25])),
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    pairs = {name: compare(a, b) for name, (a, b) in examples().items()}
    print("PASS", len(pairs), save(dict(Format="FLY-003/af-05-synthetic-layers-v1", Pairs=pairs), args.output))
