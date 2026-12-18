"""FLY-007 fixed synthetic delivery matrix, observer side only."""
import argparse
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical
from intent_choice import event_examples, event_summary, frame, paired_counts
from intent_delivery import audit
from intent_matrix_audit import fingerprint, verify

RULES = ("ATower", "AArch")
MODES = ("Normal", "Shuffle", "Silent", "Free")
CELLS = ("AL", "AR", "BL", "BR")


def schedule():
    """Plan before observing any outcome. A source identifies a slot within the same stratum."""
    tasks = []
    for rule in RULES:
        for group in (0, 1):
            for mode in MODES:
                prefix = f"{rule}.{group}.{mode}."
                for cell in (("-L", "-R") if mode == "Free" else CELLS):
                    cue, side = cell
                    source = None
                    if mode in ("Normal", "Shuffle"):
                        swap = mode == "Shuffle" and side == "LR"[group]
                        donor = ("B" if cue == "A" else "A") if swap else cue
                        source = prefix+donor+side
                    tasks.append(dict(Case=prefix+cell, Rule=rule, Group=group, Mode=mode, Cell=cell,
                                      Cue=[int(cue == "A"), int(cue == "B")],
                                      TowerSide=-1 if side == "L" else 1, Source=source))
    return tasks


def examples():
    """Reuse the four independent P1 traces; the delivered cue never selects an outcome."""
    tasks = schedule()
    cues = {t["Case"]: t["Cue"] for t in tasks}
    records = []
    for t in tasks:
        delivered = cues.get(t["Source"], [0, 0])
        log = []
        for tick in (0, 6):
            log.extend([
                dict(Kind="Issue", Tick=tick, Cue=t["Cue"].copy()),
                dict(Kind="Receive", Tick=tick, Source=t["Source"], Cue=delivered.copy()),
                dict(Kind="Sample", Tick=tick, Frame=frame(delivered.copy(), t["TowerSide"], tick)),
            ])
        if t["Mode"] == "Free":
            index = 2*t["Group"] + (t["TowerSide"] == 1)
        else:
            index = ((0, 0, 1, 1), (1, 1, 2, 3))[t["Group"]][CELLS.index(t["Cell"])]
        event = event_examples()[index]
        outcome = {k: event[k] for k in ("EndStep", "Reason", "Steps")}
        records.append(dict(Case=t["Case"], Log=log, Outcome=outcome))
    return records


def check_case(task, record, cues):
    name = task["Case"]
    if (not isinstance(record, dict) or set(record) != {"Case", "Log", "Outcome"}
            or record["Case"] != name):
        raise ValueError(f"{name}: wrong case or fields")
    outcome, log = record["Outcome"], record["Log"]
    if (not isinstance(outcome, dict) or set(outcome) != {"EndStep", "Reason", "Steps"}
            or not isinstance(log, list) or len(log) != 6):
        raise ValueError(f"{name}: incomplete evidence")
    event = dict(Case=name, Cue=task["Cue"], Rule=task["Rule"], DeliveryTick=0, **outcome)
    source = task["Source"]
    delivered = [0, 0] if source is None else cues[source]
    frames = []
    for i in range(2):
        tick = i*6
        issue, receive, sample = log[3*i:3*i+3]
        if canonical(issue) != canonical(dict(Kind="Issue", Tick=tick, Cue=task["Cue"])):
            raise ValueError(f"{name}: wrong instruction at {tick}")
        if canonical(receive) != canonical(dict(Kind="Receive", Tick=tick, Source=source, Cue=delivered)):
            raise ValueError(f"{name}: wrong delivery at {tick}")
        if (not isinstance(sample, dict) or set(sample) != {"Kind", "Tick", "Frame"}
                or sample["Kind"] != "Sample" or type(sample["Tick"]) is not int or sample["Tick"] != tick):
            raise ValueError(f"{name}: wrong sample at {tick}")
        frames.append(sample["Frame"])
    result = audit(event, frames, task["Mode"])
    if result["Delivered"] != delivered or any(f["Tower"]["Side"] != task["TowerSide"] for f in frames):
        raise ValueError(f"{name}: sample does not match the delivery or observation")
    result["SampleSHA256"] = [sha256(raw).hexdigest() for raw in result.pop("Samples")]
    return event, result


def transitions(pairs, key):
    """Positive delta favors normal delivery. Missing evidence cannot count as a tie."""
    counts = dict(Both=0, Neither=0, NormalOnly=0, OtherOnly=0, Missing=0)
    for normal, other in pairs:
        a, b = normal[key], other[key]
        if a is None or b is None:
            counts["Missing"] += 1
        elif a == b:
            counts["Both" if a else "Neither"] += 1
        else:
            counts["NormalOnly" if a else "OtherOnly"] += 1
    counts["Delta"] = None if counts["Missing"] else counts["NormalOnly"]-counts["OtherOnly"]
    return counts


def summarize(trials):
    """Trials keyed by (group, mode, cell), already checked against the full plan."""
    summary = {}
    order = [(g, cell) for g in (0, 1) for cell in CELLS]
    for mode in MODES:
        if mode == "Free":
            rows = [trials[g, mode, c][0] for g in (0, 1) for c in ("-L", "-R")]
            summary[mode] = event_summary(rows)["NoCue"]
            continue
        rows = [trials[g, mode, cell][0] for g, cell in order]
        groups = [[trials[g, mode, c][1]["Success"] for c in CELLS] for g in (0, 1)]
        arrivals = [sum(trials[g, mode, c][1]["Arrived"] is True for g in (0, 1)) for c in CELLS]
        summary[mode] = dict(Counts=event_summary(rows), Pairs=paired_counts(groups), ArrivalsByCell=arrivals)

    summary["AgainstNormal"] = {}
    for mode in ("Shuffle", "Silent"):
        pairs = [(trials[g, "Normal", c][1], trials[g, mode, c][1]) for g, c in order]
        changed = [trials[g, mode, c][0]["Case"] for g, c in order if trials[g, mode, c][1]["Changed"]]
        summary["AgainstNormal"][mode] = dict(
            Planned=len(pairs), Changed=changed, Success=transitions(pairs, "Success"),
            Arrived=transitions(pairs, "Arrived"))
    return summary


def evaluate(records):
    tasks = schedule()
    if not isinstance(records, list) or len(records) != len(tasks):
        raise ValueError("expected all planned cases")
    records = deepcopy(records)
    cues = {t["Case"]: t["Cue"] for t in tasks}
    trials = {rule: {} for rule in RULES}
    cases = []
    for task, record in zip(tasks, records, strict=True):
        event, result = check_case(task, record, cues)
        trials[task["Rule"]][task["Group"], task["Mode"], task["Cell"]] = (event, result)
        cases.append(dict(Task=task, Record=record, Result=result))
    return dict(Format="FLY-007/matrix-v1", **fingerprint(records), Cases=cases,
                Complete=all(c["Result"]["Complete"] for c in cases),
                Summary={rule: summarize(rows) for rule, rows in trials.items()})


def report():
    result = evaluate(examples())
    verify(json.dumps(result))
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true", help="read and independently verify an existing report")
    args = parser.parse_args()
    if args.verify:
        verify(args.output.read_bytes())
        print("PASS FLY-007 matrix verification")
    else:
        print("PASS FLY-007 synthetic matrix", save(report(), args.output))
