"""Separate MA-04 release separation, closing, alignment and subsequent loss of spacing."""
from collections import Counter

from companion_audit import require
from companion_channels_audit import f32
from companion_recovery_audit import PROTOCOL
from companion_release_windows import groups, main

END = PROTOCOL["ShortSteps"]
HOLD = PROTOCOL["TogetherSteps"]
FINAL = END - HOLD
EDGES = (("TC", "TQ"), ("DC", "DQ"), ("TC", "DC"), ("TQ", "DQ"))


def periods(ds, hs, start, *, alignment):
    """Consecutive qualifying physical endpoints, including causes of each exit."""
    spans = []
    first = None
    for tick in range(start, len(ds)):
        outside = ds[tick] < 60 or ds[tick] > 250
        if not outside and (not alignment or hs[tick] <= 15):
            if first is None:
                first = tick
        elif first is not None:
            reasons = [name for name, failed in (("Near", ds[tick] < 60), ("Far", ds[tick] > 250),
                                                   ("Angle", hs[tick] > 15)) if failed]
            spans.append(dict(Start=first, Last=tick-1, Endpoints=tick-first, Exit=reasons))
            first = None
    if first is not None:
        spans.append(dict(Start=first, Last=len(ds)-1, Endpoints=len(ds)-first, Exit=[]))
    held = next((s["Start"] for s in spans if s["Endpoints"] >= HOLD+1), None)
    longest = max(spans, key=lambda s: s["Endpoints"], default=None)
    return dict(Spans=spans, First=spans[0]["Start"] if spans else None, FirstHeld=held,
                Confirmed=None if held is None else held+HOLD, Longest=longest,
                Suffix=spans[-1] if spans and not spans[-1]["Exit"] else None)


def analyze(run, info):
    joint = info["Joint"]
    if joint is None:
        return dict(**info, Status="NoRelease", DistanceOnly=None, Aligned=None)
    start = joint["Counts"]["Start"]
    ds, hs = run["Distance"], run["Heading"]
    require(0 <= start < len(ds) == len(hs), "release horizon")
    distance = periods(ds, hs, start, alignment=False)
    aligned = periods(ds, hs, start, alignment=True)
    terminal = info["Terminal"]
    if run["End"] != "Complete":
        status = "Stopped"
    elif start > FINAL:
        status = "LateRelease"
    else:
        suffix = aligned["Suffix"]
        passed = suffix is not None and suffix["Start"] <= FINAL
        require(len(ds) == END+1 and passed == terminal["Pass"], "release terminal score")
        if passed:
            status = "Pass"
        elif distance["First"] is None:
            status = "NeverClose"
        elif aligned["First"] is None:
            status = "NeverAligned"
        elif aligned["FirstHeld"] is None:
            status = "TooShort"
        else:
            status = "LostAfterHold"
    return dict(**info, Status=status, DistanceOnly=distance, Aligned=aligned)


def components(run, info, tick):
    ds = run["Distance"]
    d = min(ds[tick:FINAL+1])
    peak = max(ds[FINAL:])
    terminal = info["Terminal"]
    require(f32(peak) == terminal["Peak"] and terminal["Margin"] == 250-f32(peak), "release peak")
    distance, minimum, maximum = map(f32, (ds[tick], d, peak))
    return dict(D=distance, C=distance-minimum, S=maximum-minimum, P=maximum, Margin=250-maximum,
                Minimum=minimum, MinimumTick=ds.index(d, tick, FINAL+1), PeakTick=FINAL+ds[FINAL:].index(peak))


def compare(runs, rows, left, right):
    x, y = rows[left], rows[right]
    require((x["Pilot"], x["Layout"]) == (y["Pilot"], y["Layout"]), "release pairing")
    pair = dict(Layout=x["Layout"], Pilot=x["Pilot"], Left=left, Right=right,
                LeftKey=x["Key"], RightKey=y["Key"])
    if any(r["Status"] in ("NoRelease", "Stopped", "LateRelease") for r in (x, y)):
        return dict(**pair, Status="Incomplete", Tick=None, Delta=None)
    tick = max(r["Joint"]["Counts"]["Start"] for r in (x, y))
    a, b = (components(runs[c], rows[c], tick) for c in (left, right))
    delta = {k: b[k]-a[k] for k in ("D", "C", "S", "P", "Margin")}
    require(delta["P"] == delta["D"]-delta["C"]+delta["S"] == -delta["Margin"], "peak decomposition")
    passed = x["Status"] == "Pass", y["Status"] == "Pass"
    status = {(True, True): "Kept", (True, False): "Lost", (False, True): "Gained", (False, False): "Neither"}
    return dict(**pair, Tick=tick, Status=status[passed], Before=a, After=b, Delta=delta)


def breakdown(rows, field):
    totals = {}
    for row in rows:
        group = field(row)
        totals.setdefault(group, Counter())[row["Status"]] += 1
    return totals


def audit(*inputs):
    full, pairs = [], []
    for runs, checked in groups(*inputs):
        rows = {k: analyze(run, checked[k]) for k, run in runs.items()}
        full.extend(rows.values())
        pairs.extend(compare(runs, rows, a, b) for a, b in EDGES)
    require(len(full) == len(pairs) == 112, "release distance denominator")
    return dict(Format="FLY-004/ma-04-release-distance-v1", **PROTOCOL, Flights=len(full),
                Rows=len(full)+len(pairs), Full=full, Pairs=pairs,
                Outcomes=Counter(r["Status"] for r in full), Changes=Counter(p["Status"] for p in pairs),
                ByLayout=breakdown(full, lambda r: r["Layout"]),
                ByVisibility=breakdown(full, lambda r: r["Joint"]["Category"] if r["Joint"] else "NoRelease"))


if __name__ == "__main__":
    main(__doc__, audit)
