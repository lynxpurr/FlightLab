"""Check the first possible release change on frozen MA-04 inputs, before any new flight."""
from collections import Counter

from companion_audit import read, require
from companion_channels_audit import clip, encode, f32, sign
from companion_quantization_audit import steering
from companion_recovery_audit import PROTOCOL
from companion_release_windows import STEP, groups, main


def alternatives(row, side, weights):
    # The stopped pilot uses only this delivered marker. The turn takes
    # precedence over any underlying search readout while it is active.
    own = row["Own"]
    signal = encode(own, row["Delivered"], "Full")[:5]
    if weights is not None:
        signal = [round(v*8)/8 for v in signal]
    roll, yaw = steering(signal, weights)
    turn = -f32(own["Bank"]) + .12*f32(own["BodyRate"]["Z"])
    return (clip(f32(roll)), clip(f32(yaw))), (clip(f32(turn)), -side)


def probe(run, clocks, early, weights):
    require(early in (89, 90), "adjacent timing")
    due = {s: back + STEP*early for s in "AB" if (back := clocks[s]["Returned"]) is not None}
    tick = min(due.values(), default=None)
    if tick is None or tick >= len(run["Distance"])-1:
        return dict(Early=early, Tick=None, Seats={}, Status="Unavailable")
    seats = {}
    for s in "AB":
        # A later local boundary might already respond to the first seat.
        if due.get(s) != tick:
            continue
        log = run[s]
        i = tick//STEP
        row = log[i]
        first = next(r["Delivered"] for r in log[:i] if r["Delivered"]["Visible"])
        stopped, turning = alternatives(row, sign(first["Azimuth"]), weights)
        recorded = tuple(f32(row["Applied"][k]) for k in ("Roll", "Yaw"))
        require(recorded == (turning if early == 89 else stopped), "recorded 90-window action")
        seats[s] = dict(Visible=row["Delivered"]["Visible"], Early=stopped, Late=turning,
                        RollChanged=stopped[0] != turning[0], YawChanged=stopped[1] != turning[1])
    changed = any(v["Early"] != v["Late"] for v in seats.values())
    return dict(Early=early, Tick=tick, Seats=seats, Status="Changed" if changed else "Same")


def audit(model, *inputs):
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    pairs = []
    for runs, checked in groups(model, *inputs):
        for cell, run in runs.items():
            info = checked[cell]
            fit = weights if info["Pilot"] == "Direct" else None
            for early in (89, 90):
                row = probe(run, info["Clocks"], early, fit)
                pairs.append(dict(Key=info["Key"], Cell=cell, Pilot=info["Pilot"], Layout=info["Layout"], **row))
    require(len(pairs) == 224, "release probe denominator")
    return dict(Format="FLY-004/ma-04-release-probe-v1", **PROTOCOL, Flights=112, Pairs=pairs,
                Rows=sum(len(p["Seats"]) for p in pairs), Statuses=Counter(p["Status"] for p in pairs))


if __name__ == "__main__":
    main(__doc__, audit)
