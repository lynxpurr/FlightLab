"""Compare MA-04 trajectories on each pilot's clock and at common physical ticks."""
import argparse
from itertools import groupby
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import f32
from companion_recovery_audit import (ORIGINAL, PROTOCOL, contrast, difference, references, save, sources)
from companion_recovery_trials import check_prefix, member, verify_run


def events(log, *, windows=PROTOCOL["SelectedWindows"]):
    seen = lost = back = None
    for i, s in enumerate(log):
        require(s["Tick"] == i*6, "local sample clock")
        visible = s["Delivered"]["Visible"]
        if seen is None:
            if visible:
                seen = i*6
        elif lost is None:
            if not visible:
                lost = i*6
        elif visible and back is None:
            back = i*6
    due = back + windows*6 if back is not None else None
    release = due if due is not None and due < len(log)*6 else None
    return dict(Lost=lost, Returned=back, Released=release)


def align(d, t, a, b):
    def sample(xs, i):
        return f32(xs[i]) if i is not None and 0 <= i < len(xs) else None

    da, db = sample(d, a), sample(d, b)
    ta, tb = sample(t, a), sample(t, b)
    own = difference(da, tb)
    x, y = difference(da, ta), difference(db, tb)
    td, dd = difference(ta, tb), difference(da, db)
    for common, drift in ((x, td), (y, dd)):
        if common is not None and drift is not None:
            require(common + drift == own, "event time decomposition")
    return dict(DirectTick=a, TeacherTick=b, TickDelta=difference(a, b),
                DirectDistance=da, TeacherDistance=tb, Own=own, AtDirect=x, AtTeacher=y,
                TeacherDrift=td, DirectDrift=dd,
                SignReversal=None if None in (x, y, own) else min(x, y, own) < 0 < max(x, y, own))


def overlap(d, t, seats):
    # Start only after all four local returns. The first released decision
    # cannot have affected its own sample, so keep that endpoint too.
    events_by_seat = [s[k] for s in seats.values() for k in ("Returned", "Released")]
    if any(p[k] is None for p in events_by_seat for k in ("DirectTick", "TeacherTick")):
        return None
    start = max(s["Returned"][k] for s in seats.values() for k in ("DirectTick", "TeacherTick"))
    stop = min(s["Released"][k] for s in seats.values() for k in ("DirectTick", "TeacherTick"))
    if stop <= start or stop >= min(len(d), len(t)):
        return None
    delta = {i: f32(d[i]) - f32(t[i]) for i in range(start, stop+1)}
    first = next((i for i in delta if delta[i] >= 0), None)
    last = next((i for i in reversed(delta) if delta[i] < 0), None)
    return dict(Start=start, Stop=stop, Minimum=min(delta.values()), Maximum=max(delta.values()),
                FirstNonnegative=first, LastNegative=last, NegativeAgain=first is not None and
                last is not None and last > first)


def compare(d, t):
    first = contrast(t, d, 0)
    check_prefix(t, d, first)
    seats = {}
    for seat in "AB":
        left, right = d[seat], t[seat]
        tick = next((x["Tick"] for x, y in zip(left, right)
                     if any(x["Applied"][k] != y["Applied"][k] for k in ("Roll", "Yaw"))), None)
        # Until either seat steers differently, inputs and vertical controls
        # come from the same physical state, including the decision at the split.
        for x, y in zip(left, right):
            if first["FirstApplied"] is not None and x["Tick"] >= first["FirstApplied"]:
                break
            require(all(x[k] == y[k] for k in ("Tick", "Delivered", "Signal", "Pulses")) and
                    all(x["Applied"][k] == y["Applied"][k] for k in ("Pitch", "Thrust")), "pilot prefix")
        dx, tx = events(left), events(right)
        points = {k: align(d["Distance"], t["Distance"], dx[k], tx[k]) for k in dx}
        seats[seat] = dict(FirstLateral=tick, **points)
    return dict(Direct=d["Key"], Teacher=t["Key"], FirstDifference=first, **seats,
                Overlap=overlap(d["Distance"], t["Distance"], seats))


def controls(model, gaps, recovery, *, include_gaps=False):
    hashes = sources(gaps)
    s = read(recovery / "summary.json")
    require(s["Format"] == "FLY-004/ma-04-turns-recovery-v1" and s["References"] == len(hashes) == 84 and
            all(s[k] == v for k, v in PROTOCOL.items()), "recovery source")
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    read(model / "plan.json", PROTOCOL["FrozenPlan"])
    bases = {}
    for basis in references():
        full = basis["Key"] + "-Release-Both-Stop-Both"
        bases[full] = basis, None
        if include_gaps:
            for delay in PROTOCOL["Delays"]:
                bases[f"{full}-Mask-Both-{delay}-Bearing-Gap-20"] = basis, delay
    with (recovery / "samples.jsonl.gz").open("rb") as stream:
        for (key, digest), entry in zip(hashes.items(), s["Entries"][:84], strict=True):
            require(entry["Key"] == key and entry["Bytes"] > 0, "reference order")
            if key not in bases:
                stream.seek(entry["Bytes"], 1)
                continue
            basis, delay = bases.pop(key)
            pilot = basis["Pilot"]
            row = member(stream.read(entry["Bytes"]), digest)
            # The complete original readout never changes, including after R.
            data = verify_run(row, entry, basis, ORIGINAL[pilot], delay or PROTOCOL["Delays"][0],
                              delay is not None, weights)
            yield basis["Layout"]["Name"], pilot, data
    require(not bases, "missing control")


def audit(model, gaps, recovery):
    pairs = []
    for layout, group in groupby(controls(model, gaps, recovery), key=lambda row: row[0]):
        runs = {}
        for _, pilot, data in group:
            require(pilot not in runs, "duplicate pilot")
            runs[pilot] = data
        require(runs.keys() == ORIGINAL.keys(), "missing pilot")
        pairs.append(dict(Layout=layout, **compare(runs["Direct"], runs["Teacher"])))
    require(len(pairs) == len({p["Layout"] for p in pairs}) == 14, "direction denominator")
    return dict(Format="FLY-004/ma-04-clock-alignment-v1", **PROTOCOL, Flights=28, Pairs=pairs, Rows=28)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery), args.output)
