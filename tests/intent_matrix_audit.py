"""Independent expansion of the FLY-007 hand-counted schedule. No scoring imports."""
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive_audit import canonical, unique_keys

PLAN = "a2db1adb4345f5f59d1ef2c6c4a46571c7304f8f56b951607952e762afcc5309"
HERE = Path(__file__).resolve().parent


def fingerprint(records):
    plan = HERE.parent / "docs/flybrain-intent-matrix-plan.md"
    if sha256(plan.read_bytes()).hexdigest() != PLAN:
        raise ValueError("wrong synthetic matrix plan")
    files = ("intent_matrix.py", "intent_matrix_audit.py", "intent_delivery.py", "intent_choice.py",
             "exploration_drive.py", "exploration_drive_audit.py")
    sources = {f: sha256((HERE/f).read_bytes()).hexdigest() for f in files}
    return dict(PlanSHA256=PLAN, InputSHA256=sha256(canonical(records).encode()).hexdigest(),
                VersionSHA256=sha256(canonical(sources).encode()).hexdigest())


def reference_cases():
    # Each row is a block in the hand table, not an algorithm for selecting a permutation.
    blocks = [
        (0, "Normal",  "TTHH", (0, 1, 2, 3)),
        (0, "Shuffle", "TTHH", (2, 1, 0, 3)),
        (0, "Silent",  "TTHH", (None,)*4),
        (0, "Free",    "TH",   (None,)*2),
        (1, "Normal",  "HHNX", (0, 1, 2, 3)),
        (1, "Shuffle", "HHNX", (0, 3, 2, 1)),
        (1, "Silent",  "HHNX", (None,)*4),
        (1, "Free",    "NX",   (None,)*2),
    ]
    labels = ["AL", "AR", "BL", "BR"]
    codes = [[1, 0], [1, 0], [0, 1], [0, 1]]
    history = {"T": "............t", "H": "......h.....T", "N": ".............", "X": "......t.."}
    for rule, targets in (("ATower", ["Tower", "Tower", "Arch", "Arch"]),
                          ("AArch", ["Arch", "Arch", "Tower", "Tower"])):
        for group, mode, letters, donors in blocks:
            prefix = f"{rule}.{group}.{mode}."
            for i, (letter, donor) in enumerate(zip(letters, donors, strict=True)):
                free = mode == "Free"
                cell = ["-L", "-R"][i] if free else labels[i]
                intended = [0, 0] if free else codes[i]
                goal = None if free else targets[i]
                source = None if donor is None else prefix+labels[donor]
                delivered = [0, 0] if donor is None else codes[donor]
                side = (-1, 1, -1, 1)[i]
                task = dict(Case=prefix+cell, Rule=rule, Group=group, Mode=mode, Cell=cell,
                            Cue=intended, TowerSide=side, Source=source)
                log, digests = [], []
                for tick in (0, 6):
                    frame = dict(Version="FLY-007/frame-v1", Tick=tick, Cue=delivered, Self={"Bank": 0},
                                 Tower={"Visible": True, "Side": side}, Arch={"Visible": True, "Side": -side})
                    log.append(dict(Kind="Issue", Tick=tick, Cue=intended))
                    log.append(dict(Kind="Receive", Tick=tick, Source=source, Cue=delivered))
                    log.append(dict(Kind="Sample", Tick=tick, Frame=frame))
                    digests.append(sha256(canonical(frame).encode()).hexdigest())
                steps = [dict(Step=t, Zone={".": None, "h": "Arch", "t": "Tower"}[s.lower()], Arrived=s == "T")
                         for t, s in enumerate(history[letter])]
                reason = "Takeover" if letter == "X" else "Normal"
                outcome = dict(EndStep=len(steps)-1, Reason=reason, Steps=steps)
                first_step, first = min(((s["Step"], s["Zone"]) for s in steps if s["Zone"]), default=(None, None))
                arrival = min((s["Step"] for s in steps if s["Zone"] == goal and s["Arrived"]), default=None)
                result = dict(Target=goal, Reason=reason, Complete=True, First=first, FirstStep=first_step,
                              Success=None if free else first == goal and letter != "X",
                              Arrived=None if free else arrival is not None, ArrivalStep=arrival,
                              Delivered=delivered, Planned=int(not free), Changed=delivered != intended,
                              SampleSHA256=digests)
                yield dict(Task=task, Record=dict(Case=prefix+cell, Log=log, Outcome=outcome), Result=result)


def reference_summary(rule, cases):
    """Use the precomputed totals and named failures, independent of the pair counter."""
    tower = rule == "ATower"
    hits = 4 if tower else 2
    result = dict(Free=dict(Planned=4, Tower=2, Arch=1, Unchosen=1, Missing=0), AgainstNormal={})
    for mode in ("Normal", "Shuffle", "Silent"):
        names = [c["Task"]["Case"] for c in cases if c["Task"]["Rule"] == rule and c["Task"]["Mode"] == mode]
        failures = names[4:] if tower else names[:4]+names[6:]
        counts = dict(Planned=8, Success=hits, Arrived=2, InterruptedAfterArrival=0, Complete=True,
                      FailureCounts=dict(Interrupted=1, WrongFirst=2 if tower else 4, Unchosen=1),
                      Failures=failures, Missing=[], NoCue=dict(Planned=0, Tower=0, Arch=0, Unchosen=0, Missing=0))
        pairs = dict(ByCell=[1, 1, 1, 1] if tower else [1, 1, 0, 0],
                     ChangeCue=dict(Planned=4, Success=2 if tower else 0),
                     ChangeSide=dict(Planned=4, Success=2 if tower else 1),
                     AllFour=dict(Planned=2, Success=int(tower)), Complete=True)
        result[mode] = dict(Counts=counts, Pairs=pairs, ArrivalsByCell=[1, 1, 0, 0] if tower else [0, 0, 1, 1])
        if mode != "Normal":
            changed = [names[i] for i in (0, 2, 5, 7)] if mode == "Shuffle" else names
            result["AgainstNormal"][mode] = dict(
                Planned=8, Changed=changed,
                Success=dict(Both=hits, Neither=8-hits, NormalOnly=0, OtherOnly=0, Missing=0, Delta=0),
                Arrived=dict(Both=2, Neither=6, NormalOnly=0, OtherOnly=0, Missing=0, Delta=0))
    return result


def verify(raw):
    actual = json.loads(raw, object_pairs_hook=unique_keys)
    cases = list(reference_cases())
    expected = dict(Format="FLY-007/matrix-v1", Complete=True, **fingerprint([c["Record"] for c in cases]),
                    Summary={rule: reference_summary(rule, cases) for rule in ("ATower", "AArch")})
    if not isinstance(actual, dict) or set(actual) != set(expected) | {"Cases"}:
        raise ValueError("wrong matrix fields")
    if not isinstance(actual["Cases"], list) or len(actual["Cases"]) != len(cases):
        raise ValueError("incomplete matrix")
    for got, want in zip(actual["Cases"], cases, strict=True):
        if canonical(got) != canonical(want):
            raise ValueError("matrix evidence mismatch at " + want["Task"]["Case"])
    for field in expected:
        if canonical(actual[field]) != canonical(expected[field]):
            raise ValueError("matrix mismatch in " + field)
