"""Pair MA-04 20-window interruptions with their own full and permanent controls."""
import argparse
from collections import Counter, defaultdict
import gzip
from hashlib import sha256
from itertools import product
import json
from math import isfinite
from pathlib import Path

from companion_audit import read, require, timeline
from companion_channels_audit import f32
from companion_gaps_audit import audit as check_gaps
from companion_release_audit import boundary, returned

PROTOCOL = dict(Engine="Native", Hz=120, WindowSteps=6, ShortSteps=7200, SelectedWindows=90,
                TogetherSteps=600, Delays=[190, 390],
                FrozenCandidate="6048CE74FCF806D25F2F8E9356478652D714CB9F2CBE37CEA9561920C3AA8DD8",
                FrozenPlan="098BE802FC4484059D110C78AE5A26ADE1E8E584000EEAD101C4761221D32974")
# Pin the uncompressed bytes, independent of member compression and timestamps.
GAPS_HASH = "09c4cd38d867fa5d29822c4f42d681183adbd23087352f0ff513ac925c3df702"
ORIGINAL = {"Teacher": "Continuous", "Direct": "Both"}


def references():
    layouts = product((275, 465), (-85, 30), (38, 53))
    for i, (offset, stagger, angle) in enumerate(layouts, 1):
        if i == 1:
            continue
        for mirror, pilot in product((False, True), ORIGINAL):
            name = f"H{i:02}" + ("Mirror" if mirror else "")
            layout = dict(Name=name, Offset=offset, Stagger=stagger, Heading=angle, Mirror=mirror)
            yield dict(Layout=layout, View="Dual", Pilot=pilot, Assist="LastSide", Switch="Both",
                       Key=f"{name}-Dual-{pilot}-LastSide-Both")


def keys():
    for basis in references():
        key = basis["Key"] + "-Release-Both-Stop-Both"
        yield key
        for delay in PROTOCOL["Delays"]:
            permanent = f"{key}-Mask-Both-{delay}-Bearing"
            yield permanent
            for length in (1, 20, 100):
                yield f"{permanent}-Gap-{length}"


def journal(stream, expected, digest=None):
    whole = sha256()
    hashes = {}
    for key in expected:
        line = next(stream, b"")
        prefix = b'{"Key":' + json.dumps(key).encode()
        require(line.startswith((prefix + b",", prefix + b"}")) and line.endswith(b"}\n"), "journal " + key)
        whole.update(line)
        hashes[key] = sha256(line[:-1]).hexdigest().upper()
    require(next(stream, None) is None, "extra journal data")
    require(digest is None or whole.hexdigest() == digest, "changed gap journal")
    return hashes


def clock(log, delay):
    require(delay in PROTOCOL["Delays"] and all(s["Tick"] == 6*i for i, s in enumerate(log)), "sample clock")
    r = returned({s["Tick"] for s in log if s["Delivered"]["Visible"]})
    require(r is not None, "missing local return")
    start = r + delay * 6
    return dict(Returned=r, Released=r+540, S=start, R=start+120)


def describe(log, restore):
    post = log[restore // 6:]
    visible = [s for s in post if s["Delivered"]["Visible"]]
    first = visible[0]["Tick"] if visible else None
    nonzero = next((s["Tick"] for s in visible if s["Signal"][0] != 0), None)
    pulse = next((s["Tick"] for s in visible if s["Pulses"][0] != s["Pulses"][1]), None)
    status = ("Missing" if not post else "Hidden" if first != restore else "Zero" if nonzero != restore
              else "Silent" if pulse != restore else "Pulse")
    return dict(AtR=status, FirstVisible=first, FirstNonzero=nonzero, FirstPulse=pulse)


def verify_vertical(row):
    # Reproduce Combine's single precision operations, including the two sums in lever.
    own, raw = row["Own"], row["Raw"]
    climb = min(7, max(-7, .25 * f32(600 - f32(own["Height"]))))
    pitch = f32(f32(f32(.045) * f32(climb - f32(own["Climb"]))) -
                f32(f32(.06) * f32(own["BodyRate"]["X"])))
    lever = f32(f32(f32(.12810223) + f32(f32(.035) * f32(100 - f32(own["Airspeed"])))) +
                f32(f32(.009) * climb))
    thrust = f32(5 * f32(min(1, max(0, lever)) - f32(own["Throttle"])))
    require((f32(raw["Pitch"]), f32(raw["Thrust"])) == (pitch, thrust), "vertical controls")


def heading(a, b):
    diff = abs(f32(f32(a) - f32(b)))
    return min(diff, f32(360 - diff))


def tail(data, end, start=0):
    ds, hs = data["Distance"], data["Heading"]
    stop = len(ds) - 1
    require(len(ds) == len(hs) and 0 < stop <= 7200 and (end != "Complete" or stop == 7200)
            and all(isfinite(d) and d >= 0 for d in ds) and all(0 <= h <= 180 for h in hs), "endpoints")
    streak = 0
    first = None
    for t in range(start, stop + 1):
        streak = streak + 1 if 60 <= ds[t] <= 250 and hs[t] <= 15 else 0
        if streak == 601 and first is None:
            first = t - 600
    suffix = ds[6600:]
    peak = max(suffix) if len(suffix) == 601 else None
    return dict(End=end, Steps=stop, FirstStart=first, FirstConfirmed=None if first is None else first+600,
                Pass=end == "Complete" and streak >= 601, Endpoints=len(suffix),
                Near=sum(d < 60 for d in suffix), Far=sum(d > 250 for d in suffix),
                Angle=sum(h > 15 for h in hs[6600:]), Peak=None if peak is None else f32(peak),
                PeakTick=None if peak is None else 6600 + suffix.index(peak),
                Margin=None if peak is None else 250 - f32(peak))


def point(left, right, t):
    if t >= min(len(d["Distance"]) for d in (left, right)):
        missing = [side for side, d in zip(("Full", "Gap"), (left, right)) if t >= len(d["Distance"])]
        return dict(Tick=t, Missing=missing, Distance=None, Heading=None)

    def values(field):
        x, y = f32(left[field][t]), f32(right[field][t])
        return dict(Full=x, Gap=y, Delta=y-x)
    return dict(Tick=t, Distance=values("Distance"), Heading=values("Heading"))


def contrast(left, right, start):
    common = min(len(d["Distance"]) for d in (left, right))
    samples = {}
    for seat in "AB":
        x, y = left[seat], right[seat]
        n = min(len(x), len(y), start // 6)
        require(x[:n] == y[:n], "changed sample prefix " + seat)
        samples[seat] = next((a["Tick"] for a, b in zip(x, y) if a["Applied"] != b["Applied"]), None)
    sample = min((t for t in samples.values() if t is not None), default=None)
    applied = None if sample is None else sample + 1
    first = next((t for t in range(common) if any(left[k][t] != right[k][t]
                                                  for k in ("Distance", "Heading"))), None)
    require(applied is None or applied > start, "early action")
    require(first is None or applied is not None and first >= applied, "early geometry divergence")
    return dict(**samples, FirstApplied=applied, FirstGeometry=first, CommonFrames=common)


def difference(a, b):
    return None if a is None or b is None else a - b


def pair(full, gap, ends, basis, delay, mode):
    rows = []
    for d, end in zip((full, gap), ends, strict=True):
        seats = {}
        for seat in "AB":
            info = clock(d[seat], delay)
            seats[seat] = info | describe(d[seat], info["R"])
        score = tail(d, end, max(s["S"] for s in seats.values()))
        rows.append(dict(Key=d["Key"], **seats, Terminal=score))
    x, y = rows
    require(all(x[s][k] == y[s][k] for s in "AB" for k in ("Returned", "Released", "S", "R")), "pair clock")
    delta = contrast(full, gap, min(x[s]["S"] for s in "AB"))
    times = {}
    for seat in "AB":
        r = x[seat]["R"]
        times[seat] = {name: point(full, gap, t) for name, t in
                       (("S", x[seat]["S"]), ("R", r), ("R1", r+1), ("R120", r+120), ("R600", r+600))}
    for t in (6600, 7200, *(row["Terminal"]["PeakTick"] for row in rows)):
        if t is not None:
            times[str(t)] = point(full, gap, t)
    a, b = x["Terminal"], y["Terminal"]
    status = ("Kept" if b["Pass"] else "Lost") if a["Pass"] else ("Gained" if b["Pass"] else "Neither")
    return dict(Layout=basis["Layout"]["Name"], Pilot=basis["Pilot"], Delay=delay, Mode=mode,
                Full=x, Gap=y, AgainstFull=delta, Points=times, Status=status,
                DeltaPeak=difference(b["Peak"], a["Peak"]), DeltaMargin=difference(b["Margin"], a["Margin"]))


def groups(pairs):
    counts = defaultdict(Counter)
    for p in pairs:
        g = counts[p["Pilot"], p["Delay"], p["Mode"]]
        g[p["Status"]] += 1
        g["MissingMargin"] += p["DeltaMargin"] is None
    rows = []
    for (pilot, delay, mode), g in sorted(counts.items()):
        totals = {k: g[k] for k in ("Kept", "Lost", "Gained", "Neither")}
        require(sum(totals.values()) == 14, "direction denominator")
        rows.append(dict(Pilot=pilot, Delay=delay, Mode=mode, MissingMargin=g["MissingMargin"], **totals))
    return rows


def sources(gaps):
    summary = read(gaps / "summary.json")
    require(all(summary[k] == v for k, v in PROTOCOL.items()), "frozen gap protocol")
    refs = read(gaps / "controls.json")
    for ref, basis in zip(refs, references(), strict=True):
        require(ref["Basis"] == basis and ref["Key"] == basis["Key"] + "-Release-Both-Stop-Both", "layout")
        seen = timeline(ref["Flight"])
        for seat in "AB":
            boundary(ref[seat], seen[seat], ref["Flight"]["Steps"], True)
    with gzip.open(gaps / "samples.jsonl.gz", "rb") as stream:
        hashes = journal(stream, keys(), GAPS_HASH)
    return {k: h for k, h in hashes.items() if k.endswith(("-Stop-Both", "-Gap-20"))}


def audit(model, channels, gaps):
    hashes = sources(gaps)
    pairs, ends = [], {}

    def visit(ref, block, gap, full, cut, data):
        if gap["Windows"] != 20:
            return
        delay, basis = block["DelayWindows"], ref["Basis"]
        results = (block["Full"], gap["Run"]["Terminal"])
        for d, result in zip((full, data), results):
            if d["Key"] not in ends:
                for seat in "AB":
                    for sample in d[seat]:
                        verify_vertical(sample)
                ends[d["Key"]] = result["End"]
        p = pair(full, data, [v["End"] for v in results], basis, delay, ORIGINAL[basis["Pilot"]])
        for side, result in zip(("Full", "Gap"), results):
            require(p[side]["Terminal"]["Pass"] == result["MeetsLimit"], "terminal status")
        p["AgainstPermanent"] = contrast(cut, data, min(p["Gap"][s]["R"] for s in "AB"))
        for name, delta in (("AgainstFull", gap["Run"]["AgainstFull"]), ("AgainstPermanent", gap["AgainstPermanent"])):
            require(p[name]["FirstApplied"] == delta["FirstFrame"], "first applied frame")
        pairs.append(p)

    check_gaps(model, channels, gaps, visit=visit)
    rows = groups(pairs)
    require(len(pairs) == 56 and len(ends) == 84 and ends.keys() == hashes.keys() and len(rows) == 4 and
            all(g["Kept"] + g["Lost"] == 10 and g["Gained"] == 0 for g in rows), "gap denominators")
    require({(p["Pilot"], p["Delay"], p["Layout"]) for p in pairs if p["Status"] == "Lost"} ==
            {("Direct", 190, name) for name in ("H04", "H04Mirror", "H05", "H05Mirror")}, "lost directions")
    return dict(Format="FLY-004/ma-04-recovery-audit-v1", **PROTOCOL, GapHash=GAPS_HASH, References=hashes,
                Flights=len(ends), Ends=dict(Counter(ends.values())), Rows=len(pairs)*2, Pairs=pairs, Groups=rows)


def save(result, output):
    raw = (json.dumps(result, indent=2, allow_nan=False) + "\n").encode()
    with output.open("xb") as stream:
        stream.write(raw)
    print("PASS", result["Flights"], "flights,", len(result["Pairs"]), "pairs,", result["Rows"], "rows,",
          sha256(raw).hexdigest(), output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "channels", "gaps", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.channels, args.gaps), args.output)
