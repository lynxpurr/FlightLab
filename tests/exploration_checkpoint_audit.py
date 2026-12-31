"""Verify persisted AF-05 checkpoints and compare complete vs lossy synthetic restarts."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_checkpoint import Session
from exploration_drive import State, advance, save
from exploration_drive_audit import SLOTS, canonical
from exploration_readout import PLAN, direct, frames, gain
from exploration_readout_audit import sample, verify


def require(ok, item):
    if not ok:
        raise ValueError(f"checkpoint mismatch: {item}")


def expected(case, i):
    return case["Symbols"][i], {name: rows[i] for name, rows in case["Runs"].items()}


def check_cuts(folder, raw):
    # Independently reconstruct the entire uninterrupted report before using it as evidence.
    verify(raw)
    cases = json.loads(raw)["Cases"]
    by_label = {("positive-" if c["Sign"] == 1 else "negative-")+c["Variant"]: c for c in cases}
    names = {f"{label}-{k}.json" for label in by_label for k in range(9)}
    require({p.name for p in folder.iterdir()} == names, "checkpoint inventory")
    files = {}
    windows = 0
    for label, case in by_label.items():
        inputs = case["Frames"]
        cuts = []
        for k in range(len(inputs)+1):
            name = f"{label}-{k}.json"
            path = folder/name
            require(path.is_file() and path.resolve().parent == folder.resolve(), name)
            saved = path.read_bytes()
            files[name] = sha256(saved).hexdigest()
            cuts.append(saved)

        for k, saved in enumerate(cuts):
            run = Session.restore(saved, inputs[:k])
            require(run.checkpoint() == saved, (label, k, "round trip"))
            run.resume()
            for i in range(k, len(inputs)):
                output = run.commit(inputs[i])
                require(canonical(output) == canonical(expected(case, i)), (label, k, i, "output"))
                require(run.checkpoint() == cuts[i+1], (label, k, i, "next checkpoint"))
                windows += len(output[1])
    return dict(Checkpoints=len(files), Distinct=len(set(files.values())), ReadoutWindows=windows, Files=files)


def sweep():
    """Every edge starts from the parent's serialized state, including after earlier restarts."""
    levels = [0]*6
    windows = 0

    def visit(values, inputs, saved):
        nonlocal windows
        k = len(values)
        levels[k] += 1
        if k == 5:
            require(Session.restore(saved, inputs).checkpoint() == saved, (values, "end"))
            return
        for v in ("H", -.5, -.25, 0, .25, .5):
            run = Session.restore(saved, inputs)
            child = values+[v]
            reference = sample(child)
            frame = reference["Frames"][k]
            run.resume()
            output = run.commit(frame)
            require(canonical(output) == canonical(expected(reference, k)), child)
            windows += len(output[1])
            visit(child, inputs+[frame], run.checkpoint())

    visit([], [], Session().checkpoint())
    return dict(ByDepth=levels, Prefixes=sum(levels), Edges=sum(levels[1:]), ReadoutWindows=windows)


def committed(run, inputs):
    """Observe real session states on both sides of each held-out synthetic input."""
    rows = []
    for frame in inputs:
        before = json.loads(run.checkpoint())["Drives"]["Habituation"]
        _, outputs = run.commit(frame)
        after = json.loads(run.checkpoint())["Drives"]["Habituation"]
        direct_row, gain_row = outputs["Direct.Habituation"], outputs["Gain.Habituation"]
        rows.append(dict(Before=before, After=after, Stimulus=direct_row["Stimulus"],
                         DirectRaw=direct_row["Raw"]["Yaw"], DirectLimited=direct_row["Limited"]["Yaw"],
                         GainRaw=gain_row["Raw"]["Yaw"], GainLimited=gain_row["Limited"]["Yaw"]))
    return rows


def lossy(k, sign, history, probe):
    # Diagnostic only. Never create a valid checkpoint for fabricated histories.
    state = State()
    for x in history:
        _, state = advance("Habituation", state, x)
    state = State(k, sign, state.counts)
    rows = []
    for x in probe:
        before = state.snapshot()
        stimulus, state = advance("Habituation", state, x)
        a, b = direct(stimulus), gain(stimulus)
        # Habituation never amplifies an input, so neither readout clips.
        require(abs(a) <= 1 and abs(b) <= 1, "habituation range")
        rows.append(dict(Before=before, After=state.snapshot(), Stimulus=list(stimulus),
                         DirectRaw=a, DirectLimited=a, GainRaw=b, GainLimited=b))
    return rows


def compare(left, right, k):
    def summary(field, slot=None):
        def value(row):
            return row[field] if slot is None else row[field][slot]
        changed = [i for i, (a, b) in enumerate(zip(left, right, strict=True), k) if value(a) != value(b)]
        return dict(FirstWindow=changed[0] if changed else None, DifferentWindows=len(changed))

    fields = ("Before", "After", "DirectRaw", "DirectLimited", "GainRaw", "GainLimited")
    result = {name: summary(name) for name in fields}
    result["Slots"] = {name: summary("Stimulus", i) for i, name in enumerate(SLOTS)}
    result["FirstLimited"] = [rows[0]["DirectLimited"] for rows in (left, right)]
    result["LastLimited"] = [rows[-1]["DirectLimited"] for rows in (left, right)]
    return result


def witnesses():
    pairs = []
    for sign in (1, -1):
        probe = [sign]*3+["H"]*3+[sign]
        for n in (1, 4, 32, 256):
            shared = ["H", sign]*n
            for name, start in (("HH", ["H", "H"]), ("Repeated", [sign, sign])):
                prefix = start+shared
                k = len(prefix)
                inputs = frames(["H" if x == "H" else x/4 for x in prefix+probe])
                run = Session()
                for frame in inputs[:k]:
                    run.commit(frame)
                restored = Session.restore(run.checkpoint(), inputs[:k])
                restored.resume()
                left = committed(run, inputs[k:])
                full = committed(restored, inputs[k:])
                require(canonical(left) == canonical(full), (sign, n, name))
                for variant, rows in (("Restore", full), ("Suffix", lossy(k, sign, shared, probe)),
                                      ("Clear", lossy(k, sign, [], probe))):
                    pairs.append(dict(Sign=sign, Start=name, SharedPast=len(shared), Window=k, Variant=variant,
                                      **compare(left, rows, k)))
    return pairs


def audit(folder, raw):
    return dict(Format="FLY-003/af-05-checkpoint-audit-v1", Plan=PLAN, TraceSHA256=sha256(raw).hexdigest(),
                Disk=check_cuts(folder, raw), Tree=sweep(), Pairs=witnesses())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("folder", "traces", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    result = audit(args.folder, args.traces.read_bytes())
    print("PASS", result["Disk"]["ReadoutWindows"], result["Tree"], len(result["Pairs"]), save(result, args.output))
