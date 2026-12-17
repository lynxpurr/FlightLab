"""Independently reconstruct the paired MA-04 recovery trials from raw journals."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from math import isfinite, sqrt
from pathlib import Path
import zlib

from companion_audit import read, require
from companion_channels_audit import check_stream, f32
from companion_quantization_audit import steering
from companion_recovery_audit import (ORIGINAL, PROTOCOL, clock, contrast, difference, groups, heading,
                                      pair, references, save, sources, verify_vertical)

MODES = ("Continuous", "Bearing", "Body", "Both")


def readout(mode):
    require(mode in MODES, "readout mode")

    def apply(signal, pulses, weights):
        q = [(a-b)/8 for a, b in zip(pulses[:10:2], pulses[1:10:2])]
        require(signal[1] == q[1] == 0, "second marker")
        bearing = q[0] if mode in ("Bearing", "Both") else signal[0]
        body = q[2:] if mode in ("Body", "Both") else signal[2:5]
        return steering([bearing, 0, *body], weights)
    return apply


def member(block, digest=None):
    decoder = zlib.decompressobj(31)
    line = decoder.decompress(block)
    require(decoder.eof and not decoder.unused_data and line.endswith(b"\n") and line.count(b"\n") == 1,
            "invalid journal member boundary")
    if digest is not None:
        prefix = b'{"Sample":'
        row, separator, _ = line[len(prefix):].partition(b',"Geometry":')
        require(line.startswith(prefix) and separator and sha256(row).hexdigest().upper() == digest,
                "original journal bytes")
    return json.loads(line)


def verify_geometry(data, frames, layout):
    ds, hs = data["Distance"], data["Heading"]
    require(len(ds) == len(hs) == len(frames) > 0, "geometry length")
    sign = -1 if layout["Mirror"] else 1
    x, angle = sign * layout["Offset"], sign * layout["Heading"]
    require(all(abs(a-b) < .0001 for a, b in zip(frames[0],
                (-x, 600, 0, angle, x, 600, -layout["Stagger"], -angle))), "initial seats")
    for i, row in enumerate(frames):
        require(len(row) == 8 and all(map(isfinite, row)), "seat coordinates")
        ax, ay, az, ah, bx, by, bz, bh = map(f32, row)
        dx, dy, dz = f32(ax-bx), f32(ay-by), f32(az-bz)
        squared = f32(f32(f32(dx*dx) + f32(dy*dy)) + f32(dz*dz))
        if f32(sqrt(squared)) != f32(ds[i]) or heading(ah, bh) != f32(hs[i]):
            raise ValueError(f"MA-04 incorrect geometry at {i}")


def verify_run(row, entry, basis, mode, delay, gap, weights, *, after=None, switch="R"):
    d, frames = row["Sample"], row["Geometry"]
    stop, end = entry["Steps"], entry["End"]
    require(d["Key"] == entry["Key"] and end in ("Complete", "Boundary", "Contact", "Fault") and
            stop == len(frames)-1 and 0 < stop <= 7200 and (end != "Complete" or stop == 7200), "flight horizon")
    verify_geometry(d, frames, basis["Layout"])
    decode = readout(mode)
    require(after is None or after in ORIGINAL, "post-recovery pilot")
    require(switch == "R" or switch in ("Released", "S") and mode == ORIGINAL.get(after),
            "early switch must use the complete target readout")

    def recovered(signal, pulses, original):
        if after is None:
            return decode(signal, pulses, original)
        return decode(signal, pulses, weights if after == "Direct" else None)

    for seat in "AB":
        log = d[seat]
        require(len(log) == (stop+5)//6, "seat length")
        times = clock(log, delay)
        check_stream(log, seat, weights if basis["Pilot"] == "Direct" else None,
                     "Bearing" if gap else "Full", "Both", delay, times["Returned"], 20,
                     recovery=(times[switch], recovered))
        for s in log:
            verify_vertical(s)
            require(s["Own"]["Height"] == frames[s["Tick"]][1 if seat == "A" else 5], "seat height")
    return d | dict(Frames=frames, End=end)


def effects(rows):
    delta = {row["Mode"]: row["DeltaMargin"] for row in rows}
    require(len(rows) == len(delta) == 4 and set(delta) == set(MODES), "matched readout modes")
    c, bearing, body, both = (delta[k] for k in MODES)
    return dict(BearingGivenContinuous=difference(bearing, c), BearingGivenQuantized=difference(both, body),
                BodyGivenContinuous=difference(body, c), BodyGivenQuantized=difference(both, bearing))


def check_prefix(x, y, delta):
    # An applied control is part of the complete frame. Positions and headings
    # can remain unchanged longer, so independently check their common prefix.
    until = delta["FirstApplied"] or delta["CommonFrames"]
    require(x["Frames"][:until] == y["Frames"][:until], "premature state divergence")
    for seat in "AB":
        for a, b in zip(x[seat], y[seat]):
            if a["Tick"] >= until:
                break
            require(a["Original"] == b["Original"] and a["Own"] == b["Own"], "changed observation prefix")


def compact(p, *, swapped=False):
    result = {k: p[k] for k in ("Layout", "Pilot", "Delay", "Mode", "Status", "DeltaMargin")}
    if swapped:
        result["After"] = p["After"]
    else:
        result["VersusOriginal"] = p["VersusOriginal"]
    for side in ("Full", "Gap"):
        d = p[side]
        result[side] = dict(Key=d["Key"], RestoreA=d["A"]["R"], RestoreB=d["B"]["R"],
                            **{k: v for k, v in d["Terminal"].items() if k not in ("End", "Steps", "Peak")})
    for name in (("AgainstFull",) if swapped else ("AgainstFull", "FullVsOriginal", "GapVsOriginal")):
        d = p[name]
        result[name] = dict(A=d["A"], B=d["B"], FirstFrame=d["FirstApplied"])
    return result


def analyze(stream, entries, hashes, weights, visit=None):
    # Revisit one condition at a time. The 84 references physically precede all
    # interventions. Seek using checked member boundaries to bound peak memory.
    offsets = {}
    seen = set()
    offset = 0
    for entry in entries:
        key, size = entry["Key"], entry["Bytes"]
        require(key not in offsets and size > 0, "duplicate or empty flight")
        offsets[key] = offset, entry
        offset += size
    require(stream.seek(0, 2) == offset, "journal size")
    order = list(hashes)
    pairs, contrasts = [], []
    for basis in references():
        pilot = basis["Pilot"]
        original = ORIGINAL[pilot]
        root = basis["Key"] + "-Release-Both-Stop-Both"

        def load(mode, delay, gap):
            key = root + (f"-Mask-Both-{delay}-Bearing-Gap-20" if gap else "")
            if mode != original:
                key += f"-Recovery-{delay}-{mode}"
                order.append(key)
            require(key not in seen and key in offsets and (key in hashes) == (mode == original), "flight " + key)
            seen.add(key)
            pos, entry = offsets[key]
            stream.seek(pos)
            row = member(stream.read(entry["Bytes"]), hashes.get(key))
            return verify_run(row, entry, basis, mode, delay, gap, weights)

        control = load(original, 190, False)
        for delay in PROTOCOL["Delays"]:
            cut = load(original, delay, True)
            block = []
            for mode in sorted(MODES, key=lambda m: m != original):
                x, y = (control, cut) if mode == original else (load(mode, delay, False), load(mode, delay, True))
                p = pair(x, y, [x["End"], y["End"]], basis, delay, mode)
                check_prefix(x, y, p["AgainstFull"])
                for name, old, new in (("FullVsOriginal", control, x), ("GapVsOriginal", cut, y)):
                    earliest = min(clock(old[s], delay)["R"] for s in "AB")
                    delta = contrast(old, new, earliest)
                    check_prefix(old, new, delta)
                    p[name] = delta
                if visit is not None:
                    visit(p, x, y)
                block.append(p)
                p["VersusOriginal"] = difference(p["DeltaMargin"], block[0]["DeltaMargin"])
            pairs.extend(block)
            contrasts.append(dict(Layout=basis["Layout"]["Name"], Pilot=pilot, Delay=delay, **effects(block)))
    require(list(offsets) == order and seen == set(order), "original and alternative journal order")
    return pairs, contrasts


def audit(model, gaps, trials, visit=None):
    hashes = sources(gaps)
    s = read(trials / "summary.json")
    require(s["Format"] == "FLY-004/ma-04-turns-recovery-v1" and s["GapWindows"] == 20 and
            all(s[k] == v for k, v in PROTOCOL.items()) and s["References"] == len(hashes) == 84 and
            s["RecoveryReferences"] == sha256("".join(hashes.values()).encode()).hexdigest().upper(), "protocol")
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    read(model / "plan.json", PROTOCOL["FrozenPlan"])
    entries = s["Entries"]
    require(len(entries) == s["Flights"] == 420 and s["Rows"] == 448 and s["Pairs"] == 224, "matrix")
    with (trials / "samples.jsonl.gz").open("rb") as stream:
        pairs, contrasts = analyze(stream, entries, hashes, weights, visit)
    for p, saved in zip(pairs, read(trials / "pairs.json"), strict=True):
        require(compact(p) == saved, "pair " + p["Gap"]["Key"])
    rows = groups(pairs)
    require(len(rows) == len(s["Groups"]) == 16 and all(g in s["Groups"] for g in rows), "transitions")
    ends = Counter(e["End"] for e in entries)
    steps = sum(e["Steps"] for e in entries)
    require(steps == s["Steps"] and ends == s["Ends"] and len(pairs) == 224 and len(contrasts) == 56, "totals")
    return dict(Format="FLY-004/ma-04-recovery-trials-audit-v1", **PROTOCOL, Flights=len(entries),
                Ends={k: ends[k] for k in ("Complete", "Boundary", "Contact", "Fault")}, Steps=steps,
                Rows=2*len(pairs), Pairs=pairs, Groups=rows, Effects=contrasts)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "trials", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.trials), args.output)
