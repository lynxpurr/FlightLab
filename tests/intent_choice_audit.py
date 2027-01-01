"""Independent reconstruction of the fixed FLY-007 scoring checks."""
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive_audit import canonical, unique_keys


def version_digest():
    files = ("intent_choice.py", "intent_choice_audit.py", "exploration_drive.py", "exploration_drive_audit.py")
    sources = {f: sha256(Path(__file__).with_name(f).read_bytes()).hexdigest() for f in files}
    return sha256(canonical(sources).encode()).hexdigest()


def reference_cell(rule, obs):
    """Decode the target independently, then read the two objects in spatial order."""
    a, b = obs["Cue"]
    result = dict(DriveSHA256=sha256(canonical(obs).encode()).hexdigest(), Target=None, Side=None,
                  Hits=None, Sum=None, Product=None, Command=None, Applied=None, Trajectory=None,
                  First=None, Success=None)
    if not a and not b:
        return result
    left, right = sorted(("Tower", "Arch"), key=lambda k: obs[k]["Side"])
    tower = bool(a) == (rule == "ATower")
    target = "Tower" if tower else "Arch"
    # The sum is positive only when both signs are positive.
    positives = int(tower) + int(left == "Tower")
    add = (-3, -1, 1)[positives]
    product = -1 if positives == 1 else 1
    picks = dict(Left=left, CueOnly=left if a else right, Tower="Tower", Arch="Arch",
                 Sum=left if add > 0 else right, Product=left if product > 0 else right)
    result.update(Target=target, Side="Left" if target == left else "Right", Sum=add, Product=product,
                  Hits={name: pick == target for name, pick in picks.items()})
    return result


def reference_event(row):
    """Find minima over all occupied steps without using the online latch."""
    choices = [(s["Step"], s["Zone"]) for s in row["Steps"] if s["Zone"]]
    arrivals = [s["Step"] for s in row["Steps"] if s["Zone"] == "Tower" and s["Arrived"]]
    step, first = min(choices, default=(None, None))
    return dict(Target="Tower", Reason=row["Reason"], Complete=True, First=first, FirstStep=step,
                Success=first == "Tower" and row["Reason"] == "Normal",
                Arrived=bool(arrivals), ArrivalStep=min(arrivals, default=None))


def verify(raw):
    actual = json.loads(raw, object_pairs_hook=unique_keys)
    # Rebuild the entire input schedule. A new digest cannot legitimize a missing trial.
    cells = []
    for rule in ("ATower", "AArch"):
        for cue in ([1, 0], [0, 1], [0, 0]):
            for side in (-1, 1):
                obs = dict(Version="FLY-007/frame-v1", Tick=0, Cue=cue, Self={"Bank": 0},
                           Tower={"Visible": True, "Side": side}, Arch={"Visible": True, "Side": -side})
                cells.append(dict(Rule=rule, Frame=obs))

    events = []
    # One character per step, including 0. Lowercase = choice, uppercase = arrival.
    for name, history in (("AtCutoff", "............t"), ("WrongFirst", "......a.....T"),
                          ("NoChoice", "............."), ("Interrupted", "......t..")):
        steps = [dict(Step=t, Zone={".": None, "a": "Arch", "t": "Tower"}[symbol.lower()],
                      Arrived=symbol.isupper()) for t, symbol in enumerate(history)]
        events.append(dict(Case=name, Rule="ATower", Cue=[1, 0], DeliveryTick=0, EndStep=len(steps)-1,
                           Reason="Takeover" if len(steps) == 9 else "Normal", Steps=steps))

    inputs = dict(Static=cells, Events=events)
    expected = dict(Format="FLY-007/choice-v1", VersionSHA256=version_digest(),
                    InputSHA256=sha256(canonical(inputs).encode()).hexdigest(), Cutoff=12,
                    Static=[dict(**r, Result=reference_cell(r["Rule"], r["Frame"])) for r in cells],
                    StaticCounts={}, Events=[dict(**r, Result=reference_event(r)) for r in events],
                    EventCounts=dict(Planned=4, Success=1, Arrived=1, InterruptedAfterArrival=0, Complete=True,
                                     FailureCounts=dict(Interrupted=1, WrongFirst=1, Unchosen=1),
                                     Failures=["WrongFirst", "NoChoice", "Interrupted"], Missing=[],
                                     NoCue=dict(Planned=0, Tower=0, Arch=0, Unchosen=0, Missing=0)),
                    Paired=None)
    for rule in ("ATower", "AArch"):
        expected["StaticCounts"][rule] = dict(Planned=4, NoCue=2, Left=2, CueOnly=2, Tower=2, Arch=2,
                                              Sum=3, Product=4)
    if not isinstance(actual, dict) or set(actual) != set(expected):
        raise ValueError("incorrect report fields")
    for key in expected:
        if canonical(actual[key]) != canonical(expected[key]):
            raise ValueError(f"FLY-007 independent check failed: {key}")
