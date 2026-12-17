"""Post-hoc MA-04 release visibility and effective interruption checks on all search cells."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import require
from companion_channels_audit import clip, f32
from companion_clock_alignment import events
from companion_recovery_audit import PROTOCOL, save
from companion_search_factor_trials import describe, gap_prefix, matrix


def release(log):
    tick = events(log)["Released"]
    if tick is None:
        return dict(Tick=None, Before=None, At=None, Windows=None, Visible=None, First=None, Last=None)
    i = tick//6
    seen = [s["Tick"] for s in log[i:] if s["Delivered"]["Visible"]]
    return dict(Tick=tick, Before=log[i-1]["Delivered"]["Visible"], At=log[i]["Delivered"]["Visible"],
                Windows=len(log)-i, Visible=len(seen), First=seen[0] if seen else None, Last=seen[-1] if seen else None)


def joint(data, a, b):
    if a["Tick"] is None or b["Tick"] is None:
        return None
    start = max(a["Tick"], b["Tick"])
    i = start//6
    counts = Counter(int(x["Delivered"]["Visible"]) + int(y["Delivered"]["Visible"])
                     for x, y in zip(data["A"][i:], data["B"][i:], strict=True))
    return dict(Start=start, Distance=f32(data["Distance"][start]), Both=counts[2], One=counts[1], Neither=counts[0])


def exposure(log, delay, *, masked=True):
    require(delay in PROTOCOL["Delays"], "interruption clock")
    back = events(log)["Returned"]
    if back is None:
        return dict(Start=None, Windows=None, Visible=None, Nonzero=None)
    i = back//6 + delay
    block = log[i:i+20]
    visible = [s["Delivered"] for s in block if s["Delivered"]["Visible"]]
    if masked:
        require(all(s["Signal"][0] == 0 for s in block), "unmasked bearing")
    return dict(Start=i*6, Windows=len(block), Visible=len(visible),
                Nonzero=sum(clip(f32(m["Azimuth"])) != 0 for m in visible))


def baseline(log, delay):
    info = exposure(log, delay, masked=False)
    if info["Start"] is None:
        return None
    i = info["Start"]//6
    block = log[i:i+20]
    return dict(Windows=len(block), Nonzero=sum(s["Signal"][0] != 0 for s in block),
                PeakAbs=max((abs(s["Signal"][0]) for s in block), default=None),
                PulseWindows=sum(s["Pulses"][0] != s["Pulses"][1] for s in block))


def contrast(full, cut, delay):
    a, b = (exposure(cut[s], delay) for s in "AB")
    diff = gap_prefix(full, cut, delay)
    if a["Windows"] != 20 or b["Windows"] != 20:
        status = "Incomplete"
    elif a["Nonzero"] + b["Nonzero"] == 0:
        # A nominal interruption cannot perturb physics if there is nothing to remove.
        require(all(full[k] == cut[k] for k in ("A", "B", "Frames", "Distance", "Heading", "End")),
                "trajectory changed without bearing exposure")
        status = "NoBearing"
    else:
        status = "ControlChanged" if diff["FirstApplied"] is not None else "ControlUnchanged"
    same_pulses = all([s["Pulses"] for s in full[seat]] == [s["Pulses"] for s in cut[seat]] for seat in "AB")
    same_geometry = all(full[k] == cut[k] for k in ("Frames", "Distance", "Heading", "End"))
    return dict(Key=cut["Key"], Delay=delay, A=a, B=b, Status=status, AgainstFull=diff,
                Baseline={s: baseline(full[s], delay) for s in "AB"},
                SamePulses=same_pulses, SameGeometry=same_geometry)


def audit(model, gaps, recovery, search, interrupted, trials):
    rows, pairs = [], []
    statuses = Counter()
    for basis, block in matrix(model, gaps, recovery, search, interrupted, trials):
        for cell, runs in block.items():
            full = runs[None]
            a, b = (release(full[s]) for s in "AB")
            identity = dict(Layout=basis["Layout"]["Name"], Pilot=basis["Pilot"], Cell=cell)
            rows.append(dict(**identity, Key=full["Key"], A=a, B=b, Joint=joint(full, a, b),
                             Terminal=describe(full)["Terminal"]))
            for delay in PROTOCOL["Delays"]:
                gap = contrast(full, runs[delay], delay)
                statuses[gap["Status"]] += 1
                pairs.append(dict(**identity, FullKey=full["Key"], **gap))
    require(len(rows) == len({r["Key"] for r in rows}) == 112 and sum(statuses.values()) == 224,
            "release visibility denominator")
    return dict(Format="FLY-004/ma-04-search-visibility-v1", **PROTOCOL, GapWindows=20, Flights=336,
                Rows=len(rows)+len(pairs), Pairs=pairs, Full=rows, Statuses=dict(statuses))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "search", "interrupted", "trials", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.search, args.interrupted, args.trials), args.output)
