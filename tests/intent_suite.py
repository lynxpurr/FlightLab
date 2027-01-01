"""Run the four FLY-007 synthetic checks and reconcile their shared evidence."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive_audit import canonical, unique_keys
import intent_choice as choice
import intent_choice_audit
import intent_matrix as matrix
import intent_matrix_audit
import intent_timing as timing
import intent_zones as zones

NAMES = ("choice", "matrix", "timing", "zones")


def encode(value):
    # Match the individual entry points, including the source bytes bound by the timing report.
    return (json.dumps(value, allow_nan=False, indent=2)+"\n").encode()


def build():
    source = encode(matrix.report())
    return dict(choice=encode(choice.report()), matrix=source, timing=encode(timing.report(source)),
                zones=encode(zones.report()))


def outcomes(base, distances):
    """Identify the four distinct raw traces, without any assumption about the current task."""
    if distances["ChoiceVersionSHA256"] != base["VersionSHA256"]:
        raise ValueError("different choice scorer versions")
    traces = {}
    for raw, prior in zip(distances["Examples"], base["Events"], strict=True):
        event = zones.reconstruct(raw["Input"])
        result = choice.score_event(event)
        if (canonical(event) != canonical(raw["Event"]) or canonical(result) != canonical(raw["Result"])
                or canonical(dict(event, Result=result)) != canonical(prior)):
            raise ValueError("distance and event evidence disagree")
        key = canonical({k: event[k] for k in ("EndStep", "Reason", "Steps")})
        if key in traces:
            raise ValueError("ambiguous event history")
        traces[key] = event
    return traces


def cross_check(data):
    base, distances = data["choice"], data["zones"]
    traces = outcomes(base, distances)
    targets, observations, digests = {}, {}, {}
    for row in base["Static"]:
        obs = row["Frame"].copy()
        cue = tuple(obs.pop("Cue"))
        side = obs["Tower"]["Side"]
        key = (row["Rule"], cue, side)
        digest = row["Result"]["DriveSHA256"]
        if (key in targets or canonical(observations.setdefault(side, obs)) != canonical(obs)
                or digests.setdefault((cue, side), digest) != digest):
            raise ValueError("duplicate cell or inconsistent driver evidence")
        targets[key] = row["Result"]["Target"]
    receiver = timing.Receiver()
    samples = 0
    for case in data["matrix"]["Cases"]:
        task, record, result = case["Task"], case["Record"], case["Result"]
        name = task["Case"]
        trace = traces.get(canonical(record["Outcome"]))
        if trace is None:
            raise ValueError(f"{name}: no matching observer trace")
        # Score from the original instruction and reconstructed endpoints.
        rule, side = task["Rule"], task["TowerSide"]
        target = targets[rule, tuple(task["Cue"]), side]
        score = choice.score_event(dict(trace, Case=name, Rule=rule, Cue=task["Cue"]))
        if score["Target"] != target or canonical(score) != canonical({k: result[k] for k in score}):
            raise ValueError(f"{name}: score mismatch across reports")

        # Replay the actual delivery using P1 observations, never the scoring target.
        epoch = receiver.reset()
        log = record["Log"]
        for window in (0, 1):
            issue, receipt, sample = log[3*window:3*window+3]
            cue = receipt["Cue"]
            observation = dict(observations[side], Tick=sample["Tick"])
            receiver.issue(epoch, window, issue["Tick"])
            receiver.receive(epoch, window, receipt["Tick"], cue)
            raw = receiver.sample(epoch, observation)
            digest = sha256(raw).hexdigest()
            if (raw != canonical(sample["Frame"]).encode() or digest != result["SampleSHA256"][window]
                    or (window == 0 and digest != digests[tuple(cue), side])):
                raise ValueError(f"{name}: different driver bytes in window {window}")
            samples += 1
    return dict(Static=len(targets), Traces=len(traces), Cases=len(data["matrix"]["Cases"]), Samples=samples,
                Timing=data["timing"]["Totals"]["Checks"], ZoneScores=distances["Histories"]*len(distances["Targets"]))


def check(raw):
    if set(raw) != set(NAMES):
        raise ValueError("expected the complete four-report suite")
    intent_choice_audit.verify(raw["choice"])
    intent_matrix_audit.verify(raw["matrix"])
    timing.verify(raw["matrix"], raw["timing"])
    zones.verify(raw["zones"])
    return cross_check({k: json.loads(v, object_pairs_hook=unique_keys) for k, v in raw.items()})


def read(directory):
    return {name: (directory/(name+".json")).read_bytes() for name in NAMES}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="save all four checked reports in a new directory")
    mode.add_argument("--verify", type=Path, help="read and reconcile a previously saved directory")
    args = parser.parse_args()
    raw = read(args.verify) if args.verify else build()
    counts = check(raw)
    if args.write:
        args.write.mkdir(parents=True, exist_ok=False)
        for name, contents in raw.items():
            with (args.write/(name+".json")).open("xb") as f:
                f.write(contents)
        if read(args.write) != raw:
            raise ValueError("saved reports differ from verified bytes")
    print("PASS FLY-007 synthetic suite", counts)
