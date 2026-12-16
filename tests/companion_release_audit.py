"""Read-only checks for MA-04 release timing, outcomes and feedback probes."""
import argparse
from collections import Counter, defaultdict
from itertools import product
from pathlib import Path

from companion_audit import read, require, timeline

ARMS = ("Off", "AOnly", "BOnly", "Both")


def enabled(arm, seat):
    return arm in (seat + "Only", "Both")


def returned(seen):
    first = min(seen, default=None)
    return min((t for t in seen if t > first and t - 6 not in seen), default=None)


def boundary(detail, seen, stop, release):
    back = returned(seen)
    due = None if back is None else back + 540
    actual = due if release and due is not None and due < stop else None
    steps = 0 if back is None else (stop if actual is None else actual) - back
    require((detail["Returned"], detail["Due"], detail["Released"], detail["OverrideSteps"]) ==
            (back, due, actual, steps), "release clock")
    for k, offset in (("Before", -6), ("AtDue", 0)):
        sample = detail[k]
        if due is None or due + offset >= stop:
            require(sample is None, "missing horizon")
            continue
        require(sample is not None, "missing boundary sample")
        t = due + offset
        active = actual is None or t < actual
        require((sample["Tick"], sample["Steps"], sample["Visible"], sample["Overridden"]) ==
                (t, min(stop - t, 6), t in seen, active), "control boundary")
        a, b = sample["Pilot"], sample["Applied"]
        require(all(a[i] == b[i] for i in ("Pitch", "Thrust", "Brake")), "longitudinal authority")
        if not active:
            require(a == b, "pilot not restored")
        elif offset == 0:
            require(b["Yaw"] == 0, "hold yaw")


def span_bits(runs, start, stop):
    bits = set()
    prev = start - 2
    for span in runs:
        x, y = span["Start"], span["Last"]
        require(prev + 1 < x <= y <= stop and span["Intervals"] == y - x, "noncanonical span")
        bits.update(range(x, y + 1))
        prev = y
    return bits


def intervals(post, field, label, stop):
    start = post["From"]
    bits = span_bits(post["Spans"][field], start, stop)
    entry = min(bits, default=None)
    exit_at = next((t + 1 for t in sorted(bits) if t < stop and t + 1 not in bits), None)
    require(post[label] == dict(AtStart=start in bits, FirstEnter=entry, FirstExit=exit_at,
                                ToEnd=bool(bits) and exit_at is None), label + " endpoints")
    return bits


def observe(row, seen):
    f, post = row["Flight"], row["Post"]
    stop = f["Steps"]
    reunion = f["Events"]["Reunion"]
    if not reunion or any(row[a]["Due"] is None for a in "AB"):
        require(post is None, "unconfirmed post")
        return
    start = max(reunion["Confirmed"], row["A"]["Due"], row["B"]["Due"])
    if start > stop:
        require(post is None, "post after end")
        return
    full = set(range(start, stop - 5, 6))
    a, b = (seen[s] & full for s in "AB")
    require((post["From"], post["Windows"], post["VisibleA"], post["VisibleB"], post["Mutual"], post["Neither"]) ==
            (start, len(full), len(a), len(b), len(a & b), len(full - a - b)), "post visibility")
    band = intervals(post, "InBand", "Distance", stop)
    heading = intervals(post, "Aligned", "Heading", stop)
    joint = intervals(post, "Joint", "Joint", stop)
    require(joint == band & heading, "joint intersection")
    lengths = Counter()
    for t in sorted(joint):
        if t - 1 not in joint:
            onset = t
        else:
            lengths[onset] += 1
    best = max(lengths, key=lengths.get, default=None)
    first = next((k for k, n in lengths.items() if n >= 600), None)
    require(post["Score"] == dict(Start=first, Confirmed=None if first is None else first + 600,
                                  LongestStart=best, LongestSteps=lengths[best],
                                  Sustained=first is not None and f["End"] == "Complete"), "maintenance")


def contrast(c, base, key, mask, stop, end):
    common = min(stop, base["Flight"]["Steps"])
    require((c["Key"], c["Mode"], c["Mask"], c["CommonFrames"], c["Steps"], c["End"]) ==
            (key, "Opposite", mask, common + 1, stop, end), "common prefix")
    first = min((c[a]["FirstAppliedDifference"] for a in "AB" if c[a]["FirstAppliedDifference"] is not None),
                default=None)
    require(c["FirstFrameDifference"] == first and c["SameFlight"] == (first is None), "first frame")
    if first is None:
        require(stop == base["Flight"]["Steps"] and end == base["Flight"]["End"], "unchanged end")
    else:
        require(first <= common and first > min(base[a]["Due"] for a in "AB"), "early divergence")


def check_normal(r, held, old, stop=None):
    f, prev = r["Flight"], held["Flight"]
    seen = timeline(f)
    basis = old["Case"]["Basis"] if stop is None else old["Basis"]
    require(r["Basis"] == basis == held["Basis"] and prev == old["Flight"], "matrix control")
    require((r["GapChangeM"], r["AddedFailure"], r["RemovedFailure"]) ==
            (f["MinimumM"] - prev["MinimumM"], prev["End"] == "Complete" and f["End"] != "Complete",
             prev["End"] != "Complete" and f["End"] == "Complete"), "release cost")
    c = r["Contrast"]
    contrast(c, held, r["Key"], "Off", f["Steps"], f["End"])
    for a in "AB":
        seat, ref = r[a], held[a]
        boundary(seat, seen[a], f["Steps"], enabled(r["Release"], a))
        require(ref["TurnDegrees"] == old[a]["TurnDegrees"] and
                r["TurnChange" + a] == seat["TurnDegrees"] - ref["TurnDegrees"], "turn cost")
        require(c[a]["Returned"] == seat["Returned"] and c[a]["MaskFrom"] is None, "unmasked return")
        # The real matrix has synchronous returns. Test timing separately for each local clock.
        if seat["Due"] is not None and seat["Due"] == min(r[b]["Due"] for b in "AB"):
            require(seat["Before"] == ref["Before"], "changed before handover")
            if seat["AtDue"] is not None:
                x, y = seat["AtDue"], ref["AtDue"]
                changed = stop is not None and enabled(stop, a) and not x["Visible"]
                require(x["Visible"] == y["Visible"] and (changed or x["Pilot"] == y["Pilot"]), "pilot prefix")
                if x["Applied"] != y["Applied"]:
                    require(c[a]["FirstAppliedDifference"] == seat["Due"] + 1, "effect onset")
    observe(r, seen)
    return seen


def check_probe(p, base, seen, delays=(1, 90)):
    c = p["Contrast"]
    delay, mask, stop = p["DelayWindows"], c["Mask"], c["Steps"]
    require(base["Release"] == "Both" and delay in delays and mask in ARMS[1:] and
            p["Pilot"] == base["Basis"]["Pilot"] and p["Assist"] == base["Basis"]["Assist"], "probe pairing")
    require(0 < stop <= 7200 and c["End"] in ("Complete", "Contact", "Boundary") and
            (c["End"] != "Complete" or stop == 7200), "probe horizon")
    contrast(c, base, f'{base["Key"]}-Mask-{mask}-{delay}', mask, stop, c["End"])
    common = set(range(0, c["CommonFrames"] - 1, 6))
    for a in "AB":
        log, info = p[a], c[a]
        bits = set(log["Visible"])
        require(log["Visible"] == sorted(bits) and bits <= set(range(0, stop, 6)), "probe samples")
        back = returned(bits)
        require(back == info["Returned"] == base[a]["Returned"], "probe return")
        cutoff = back + 6 * delay if enabled(mask, a) else None
        require(cutoff == info["MaskFrom"] and (cutoff is None or not any(t >= cutoff for t in bits)), "cutoff")
        for field in ("Marker", "Pulse", "Pilot", "Applied"):
            ticks = log[field]
            diff = set(ticks)
            require(ticks == sorted(diff) and diff <= common, "difference range")
            control = field in ("Pilot", "Applied")
            first = ticks[0] + int(control) if ticks else None
            require(info["First" + field + "Difference"] == first, "first " + field)
            if control:
                require(info["Changed" + field + "Windows"] == len(ticks), "changed " + field)
            if field == "Marker":
                require((bits ^ seen[a]) & common <= diff <= (bits | seen[a]) & common, "marker difference")
                unchanged = {t for t in common if c["FirstFrameDifference"] is None or t < c["FirstFrameDifference"]}
                require(diff & unchanged == {t for t in seen[a] & unchanged if cutoff is not None and t >= cutoff},
                        "mask before divergence")
        require(log["Applied"] == [t for t in log["Pilot"] if t >= base[a]["Due"]], "authority change")


def normal_groups(rows, groups, count):
    normal = defaultdict(list)
    for r in rows.values():
        normal[r["Basis"]["Pilot"], r["Basis"]["Assist"], r["Release"]].append(r)
    require(len(normal) == len(groups) == count, "release groups")
    for g in groups:
        key = g["Key"]
        members = normal.pop((key["Pilot"], key["Assist"], key["Release"]))
        flights = [m["Flight"] for m in members]
        post = [m["Post"] for m in members if m["Post"] is not None]
        pairs = []
        for n in range(2, 9):
            label = f"H{n:02}"
            x, y = (next(m for m in members if m["Basis"]["Layout"]["Name"] == label + suffix)
                    for suffix in ("", "Mirror"))
            pairs.append(dict(Layout=label, Original=x["Key"], Mirror=y["Key"],
                              Sustained=all(m["Post"] is not None and m["Post"]["Score"]["Sustained"] for m in (x, y))))
        require(g == dict(Key=key, Flights=14, Ends=Counter(f["End"] for f in flights),
                          Reunited=sum(f["Events"]["Scored"] for f in flights),
                          Whole=sum(f["Together"]["Sustained"] for f in flights),
                          AfterReunion=sum(bool(f["AfterReunion"] and f["AfterReunion"]["Sustained"]) for f in flights),
                          Observed=len(post), Sustained=sum(p["Score"]["Sustained"] for p in post),
                          BothDirections=sum(pair["Sustained"] for pair in pairs), Pairs=pairs,
                          Windows=sum(p["Windows"] for p in post), Mutual=sum(p["Mutual"] for p in post),
                          Neither=sum(p["Neither"] for p in post), MinimumM=min(f["MinimumM"] for f in flights),
                          Added=sum(m["AddedFailure"] for m in members), Removed=sum(m["RemovedFailure"] for m in members)),
                "group totals")


def probe_groups(probes, groups, count):
    masked = defaultdict(list)
    for p in probes:
        masked[p["Pilot"], p["Assist"], p["DelayWindows"], p["Contrast"]["Mask"]].append(p)
    require(len(masked) == len(groups) == count, "probe groups")
    for g in groups:
        k = g["Key"]
        entries = masked.pop((k["Pilot"], k["Assist"], k["DelayWindows"], k["Mask"]))
        counts = {f: [len(p["A"][f]) + len(p["B"][f]) for p in entries] for f in ("Marker", "Pilot", "Applied")}
        require(g == dict(Key=k, Flights=14, Identical=counts["Applied"].count(0),
                          Ends=Counter(p["Contrast"]["End"] for p in entries),
                          MarkerChanged=sum(map(bool, counts["Marker"])), PilotChanged=sum(map(bool, counts["Pilot"])),
                          AppliedChanged=sum(map(bool, counts["Applied"])), PilotWindows=sum(counts["Pilot"]),
                          AppliedWindows=sum(counts["Applied"])), "probe totals")


def audit(matrix, release):
    old, s = (read(p / "summary.json") for p in (matrix, release))
    require(s["Format"] == "FLY-004/ma-04-turns-release-v1" and old["Format"] == "FLY-004/ma-04-turns-matrix-v1"
            and all(s[k] == old[k] for k in ("FrozenCandidate", "FrozenPlan", "SelectedWindows", "Hz", "WindowSteps",
                                             "ShortSteps", "Engine")), "release protocol")
    controls = {r["Case"]["Basis"]["Key"]: r for r in read(matrix / "flights.json")
                if r["Case"]["Basis"]["Layout"]["Name"].startswith("H") and
                r["Case"]["Basis"]["Assist"] in ("LastSide", "FixedLeft", "FixedRight") and
                r["Case"]["Mode"] == "Opposite" and r["Case"]["Seats"] == "Both"}
    flights, probes = (read(release / f"{file}.json") for file in ("flights", "probes"))
    rows = {r["Key"]: r for r in flights}
    require(len(controls) == 84 and len(flights) == len(rows) == s["Flights"] == 336 and
            sum(r["Flight"]["Steps"] for r in flights) == s["Steps"], "flight count")
    seen = {}
    for k, arm in product(controls, ARMS):
        key = f"{k}-Release-{arm}"
        require(rows[key]["Release"] == arm, "release assignment")
        seen[key] = check_normal(rows[key], rows[k + "-Release-Off"], controls[k])
    expected = {(k + "-Release-Both", t, m) for k, t, m in product(controls, (1, 90), ARMS[1:])}
    require(len(probes) == s["Probes"] == 504 and sum(p["Contrast"]["Steps"] for p in probes) == s["ProbeSteps"],
            "probe count")
    for p in probes:
        ref = p["Reference"]
        k = (ref, p["DelayWindows"], p["Contrast"]["Mask"])
        require(k in expected, "duplicate probe")
        expected.remove(k)
        check_probe(p, rows[ref], seen[ref])
    normal_groups(rows, s["Groups"], 24)
    probe_groups(probes, s["ProbeGroups"], 36)
    print("PASS MA-04 release", len(controls), "controls,", len(rows), "flights,", len(probes), "probes,",
          s["Steps"] + s["ProbeSteps"], "steps")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("matrix", type=Path)
    parser.add_argument("release", type=Path)
    audit(**vars(parser.parse_args()))
