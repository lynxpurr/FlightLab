"""Reconstruct local and shared MA-04 release windows from complete, unmasked journals."""
import argparse
from collections import Counter
from itertools import groupby
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import f32
from companion_clock_alignment import events
from companion_recovery_audit import PROTOCOL, save, tail
from companion_search_factor_trials import matrix, source_cells
from companion_search_factors import CELLS
from companion_search_readout_audit import schedule

STEP = PROTOCOL["WindowSteps"]
RADIUS = 20


def full_group(basis, block):
    original, exchange = source_cells(basis["Pilot"])
    suffix = {original: "-Release-Both-Stop-Both", exchange: "-SearchReadout",
              "TQ": "-SearchReadout-TQ", "DC": "-SearchReadout-DC"}
    require(set(block) == set(CELLS), "release cells")
    full = {}
    for cell in CELLS:
        run = block[cell].get(None)
        require(run is not None and run["Key"] == basis["Key"] + suffix[cell], "unmasked release key")
        full[cell] = run
    return full


def groups(model, gaps, recovery, search, interrupted, trials, visibility):
    # The old report is checked by key only after deriving the clocks from the journals.
    prior = read(visibility)
    require(prior["Format"] == "FLY-004/ma-04-search-visibility-v1" and
            all(prior[k] == v for k, v in PROTOCOL.items()), "visibility protocol")
    index = {r["Key"]: r for r in prior["Full"]}
    require(len(index) == len(prior["Full"]) == 112, "visibility keys")
    for basis, block in matrix(model, gaps, recovery, search, interrupted, trials):
        runs = full_group(basis, block)
        checked = {}
        for cell, run in runs.items():
            identity = dict(Layout=basis["Layout"]["Name"], Pilot=basis["Pilot"], Cell=cell, Key=run["Key"])
            old = index.pop(run["Key"], None)
            require(old is not None and all(old[k] == v for k, v in identity.items()), "visibility identity")
            clocks = {s: events(run[s]) for s in "AB"}
            stats = {s: visibility_stats(run[s], clocks[s]["Released"]) for s in "AB"}
            common = shared(run, clocks)
            terminal = tail(run, run["End"])
            require(old == dict(**identity, **stats, Joint=common["Counts"] if common else None,
                                Terminal=terminal), "visibility cross-check")
            checked[cell] = dict(**identity, Clocks=clocks, Joint=common, Terminal=terminal)
        yield runs, checked
    require(not index, "missing release flights")


def visibility_stats(log, tick):
    if tick is None:
        return dict(Tick=None, Before=None, At=None, Windows=None, Visible=None, First=None, Last=None)
    i = tick // STEP
    seen = [r["Tick"] for r in log[i:] if r["Delivered"]["Visible"]]
    return dict(Tick=tick, Before=log[i-1]["Delivered"]["Visible"], At=log[i]["Delivered"]["Visible"],
                Windows=len(log)-i, Visible=len(seen), First=seen[0] if seen else None, Last=seen[-1] if seen else None)


def intervals(states, origin, left, right):
    """Inclusive runs. An open edge continues outside the slice or the recording ends there."""
    spans = []
    for state, indices in groupby(range(left, right+1), key=states.__getitem__):
        first = last = next(indices)
        for last in indices:
            pass
        spans.append(dict(State=state, Start=first*STEP, Last=last*STEP, Windows=last-first+1,
                          From=first-origin, To=last-origin,
                          OpenLeft=first == 0 or states[first-1] == state,
                          OpenRight=last+1 == len(states) or states[last+1] == state))
    return spans


def slice_at(states, origin):
    left, right = max(origin-RADIUS, 0), min(origin+RADIUS, len(states)-1)
    return dict(Windows=right-left+1, MissingBefore=left-origin+RADIUS, MissingAfter=origin+RADIUS-right,
                Intervals=intervals(states, origin, left, right))


def shared(run, clocks):
    a, b = (clocks[s]["Released"] for s in "AB")
    if a is None or b is None:
        return None
    start = max(a, b)
    i = start // STEP
    states = [int(x["Delivered"]["Visible"])+int(y["Delivered"]["Visible"])
              for x, y in zip(run["A"], run["B"], strict=True)]
    totals = Counter(states[i:])
    counts = dict(Start=start, Distance=f32(run["Distance"][start]),
                  Both=totals[2], One=totals[1], Neither=totals[0])
    if totals[1] == len(states)-i:
        kind = "AlwaysOne"
    elif totals[0] == len(states)-i:
        kind = "Never"
    elif totals[0]:
        kind = "Recovered" if states[-1] else "Unresolved"
    else:
        kind = "AlwaysVisible"
    return dict(Counts=counts, Category=kind, Slice=slice_at(states, i),
                After=intervals(states, i, i, len(states)-1))


def local(log, clock):
    tick = clock["Released"]
    if tick is None:
        return None
    origin = tick // STEP
    states = [s["Delivered"]["Visible"] for s in log]
    trace = []
    for i, (row, (search, turn, _)) in enumerate(zip(log, schedule(log), strict=True)):
        if abs(i-origin) > RADIUS:
            continue
        marker, signal, pulses = row["Delivered"], row["Signal"], row["Pulses"]
        az = marker["Azimuth"] if states[i] else None
        el = marker["Elevation"] if states[i] else None
        trace.append(dict(Tick=row["Tick"], Offset=i-origin, Visible=states[i], Azimuth=az, Elevation=el,
                          Search=search, Turn=turn, BearingSignal=signal[0], ElevationSignal=signal[7],
                          BearingClipped=az is not None and abs(f32(az)) > 1,
                          ElevationClipped=el is not None and abs(2*f32(el)) > 1,
                          BearingPulses=pulses[0]-pulses[1], ElevationPulses=pulses[14]-pulses[15],
                          Roll=row["Applied"]["Roll"], Yaw=row["Applied"]["Yaw"]))
    return dict(**slice_at(states, origin), Trace=trace, After=intervals(states, origin, origin, len(states)-1))


def audit(*inputs):
    rows, counts = [], Counter()
    local_total = shared_total = after_total = 0
    for runs, checked in groups(*inputs):
        for cell, run in runs.items():
            row = checked[cell]
            seats = {s: local(run[s], row["Clocks"][s]) for s in "AB"}
            rows.append(dict(**row, **seats))
            local_total += sum(len(seat["Trace"]) for seat in seats.values() if seat)
            joint = row["Joint"]
            counts[joint["Category"] if joint else "NoRelease"] += 1
            if joint:
                shared_total += joint["Slice"]["Windows"]
                after_total += sum(x["Windows"] for x in joint["After"])
    return dict(Format="FLY-004/ma-04-release-windows-v1", **PROTOCOL, Radius=RADIUS, Flights=len(rows),
                Rows=local_total+shared_total, LocalWindows=local_total, JointWindows=shared_total,
                JointAfter=after_total, Categories=dict(counts), Full=rows, Pairs=[])


def main(description, run):
    parser = argparse.ArgumentParser(description=description)
    names = ("model", "gaps", "recovery", "search", "interrupted", "trials", "visibility")
    for name in (*names, "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(run(*(getattr(args, k) for k in names)), args.output)


if __name__ == "__main__":
    main(__doc__, audit)
