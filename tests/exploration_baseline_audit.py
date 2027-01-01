"""Reconstruct AF-05 decisions, terminations and paired coverage from the Native batch."""
import argparse
from collections import Counter
from hashlib import sha256
from itertools import combinations, product
import json
from math import atan2, isfinite
from pathlib import Path

from exploration_pairs import compare

PLAN = "931DEA3230A81621E999AA8F83AA6454562081CC3AD726E29F788F1C9FE39F78"
PILOTS = ("Zero", "Random", "Local")
GRID = dict(Origin=[-10000, -10000], CellMeters=160, Mask=["1"*125]*125)
BUDGET = 14400


def require(ok, message):
    if not ok:
        raise ValueError("AF-05 mismatch: " + message)


def digest(raw):
    return sha256(raw).hexdigest().upper()


def cases():
    for heading, seed, sign in product((-15, 15), (65001, 65002), (-1, 1)):
        yield dict(Heading=heading, Seed=seed, Sign=sign)


def directions(seed, sign):
    while True:
        seed = (seed ^ (seed << 13)) & 0xffffffff
        seed ^= seed >> 17
        seed = (seed ^ (seed << 5)) & 0xffffffff
        yield sign if seed & 1 else -sign


def command(direction, phase):
    active = direction if phase < 40 else 0
    return dict(Pitch=0, Roll=active*(.125 if phase < 20 else -.125), Yaw=active*.25, Thrust=0, Brake=False)


def termination(frame):
    state = frame["State"]
    pos = state["Position"]
    if frame["Touch"] or pos["Y"] <= 1.6:
        return "Contact"
    if frame["Fault"]:
        return "Fault"
    if max(abs(pos["X"]), abs(pos["Z"])) > 10000:
        return "Boundary"
    return "Complete" if state["Tick"] == BUDGET else None


def bank_from(q):
    x, y, z, w = (q[k] for k in "XYZW")
    require(abs(x*x+y*y+z*z+w*w-1) < .0001, "quaternion")
    return atan2(-2*(x*y+z*w), 1-2*(x*x+z*z))


def reconstruct(run, entry):
    trial, frames, decisions = run["Trial"], run["Frames"], run["Decisions"]
    steps = entry["Steps"]
    require(trial == entry["Trial"] and 0 < steps <= BUDGET and len(frames) == steps+1 and
            len(decisions) == (steps+5)//6 and entry["End"] in ("Complete", "Contact", "Fault", "Boundary"),
            "flight identity or length")
    pilot, sign = trial["Pilot"], trial["Sign"]
    stream = directions(trial["Seed"], sign)
    initial = frames[0]["State"]
    require(initial["Position"] == dict(X=0, Y=600, Z=0) and
            abs(initial["Velocity"]["X"]-trial["Heading"]/15*25.881905) < .0001 and
            abs(initial["Velocity"]["Z"]+96.59258) < .0001 and initial["Velocity"]["Y"] == 0, "start")
    points, turns = [], []
    direction = 0
    held = command(0, 0)
    for tick, frame in enumerate(frames):
        state = frame["State"]
        expected_end = entry["End"] if tick == steps else None
        require(state["Tick"] == tick and state["End"] == termination(frame) == expected_end, "clock or end")
        require(state["Applied"] == held, f"held controls at {tick}")
        pos = state["Position"]
        require(all(isfinite(pos[k]) for k in "XYZ"), "nonfinite position")
        points.append([tick, pos["X"], pos["Z"]])
        if tick == steps or tick % 6:
            continue
        window = tick//6
        decision = decisions[window]
        bank = bank_from(state["Attitude"])
        require(decision["Window"] == window and decision["Tick"] == tick and
                abs(bank-decision["Bank"]) <= 1e-6, "decision clock or local bank")
        phase = window % 100
        if window >= 100 and phase == 0 and pilot != "Zero":
            if pilot == "Random":
                direction = next(stream)
            else:
                direction = sign if bank == 0 else (-1 if bank > 0 else 1)
            turns.append(dict(Tick=tick, Sign=direction))
        held = command(direction, phase)
        require(decision["Command"] == held, f"command at {tick}")
    track = dict(Pilot=pilot, Environment="Native-Empty", RandomStream=f"{trial['Seed']}/{sign}",
                 Initial=dict(X=0, Z=0, Heading=trial["Heading"], State=initial), BudgetSteps=BUDGET,
                 Grid=GRID, Hz=120, End=entry["End"], Frames=points)
    info = dict(Trial=trial, Steps=steps, End=entry["End"], Windows=len(decisions), Turns=turns,
                FirstTurn=turns[0]["Tick"] if turns else None,
                Positive=sum(t["Sign"] == 1 for t in turns), Negative=sum(t["Sign"] == -1 for t in turns))
    return track, info


def journal(folder, summary):
    plan = Path(__file__).resolve().parents[1]/"docs"/"flybrain-exploration-baseline-plan.md"
    require(digest(plan.read_bytes()) == PLAN, "registration")
    entries = summary["Entries"]
    require(summary == dict(Format="FLY-003/af-05-baseline-v1", Plan=PLAN, Engine="Native", Hz=120,
                            WindowSteps=6, BudgetSteps=BUDGET, HalfWidth=10000, Grid=GRID, Flights=24,
                            Steps=sum(e["Steps"] for e in entries), Entries=entries), "protocol")
    names = {f"run-{i:02d}.json" for i in range(24)}
    require({p.name for p in folder.iterdir()} == names | {"summary.json"}, "inventory")
    expected = (dict(**case, Pilot=p) for case in cases() for p in PILOTS)
    repeats = {}
    for i, (trial, entry) in enumerate(zip(expected, entries, strict=True)):
        require(entry["Trial"] == trial and entry["File"] == f"run-{i:02d}.json", "order")
        raw = (folder / entry["File"]).read_bytes()
        require(digest(raw) == entry["SHA256"], "flight hash")
        run = json.loads(raw)
        track, info = reconstruct(run, entry)
        if trial["Pilot"] != "Random":
            key = (trial["Pilot"], trial["Heading"], trial["Sign"] if trial["Pilot"] == "Local" else None)
            content = digest(json.dumps([run["Frames"], run["Decisions"]], allow_nan=False).encode())
            require(repeats.setdefault(key, content) == content, "repeated deterministic trial")
        yield run, track, info


def audit(folder):
    raw = (folder / "summary.json").read_bytes()
    summary = json.loads(raw)
    records = journal(folder, summary)
    flights, pairs = [], []
    for case in cases():
        tracks = {}
        for pilot in PILOTS:
            _, track, info = next(records)
            tracks[pilot] = track
            flights.append(info)
        for a, b in combinations(PILOTS, 2):
            pair = compare(tracks[a], tracks[b])
            budget = pair["Budget"]["Delta"]["Covered"]
            common = pair["Common"]["Delta"]["Covered"]
            usable = "Fault" not in (pair["LeftEnd"], pair["RightEnd"])
            pairs.append(dict(Case=case, Usable=usable, Reversal=budget*common < 0 if usable else None, **pair))
    require(next(records, None) is None and len(flights) == len(pairs) == 24, "denominators")
    return dict(Format="FLY-003/af-05-baseline-audit-v1", Plan=PLAN, SummarySHA256=digest(raw),
                Steps=summary["Steps"], Ends=Counter(r["End"] for r in flights), Flights=flights, Pairs=pairs)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("batch", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    report = audit(args.batch)
    data = (json.dumps(report, indent=2, allow_nan=False)+"\n").encode()
    with args.output.open("xb") as stream:
        stream.write(data)
    print("PASS", len(report["Flights"]), "flights,", len(report["Pairs"]), "pairs,", digest(data))
