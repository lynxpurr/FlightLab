"""Replay MA-04 local encoding and controls from the observer journal. No simulator."""
import argparse
from collections import Counter, defaultdict
import gzip
from itertools import product
import json
from math import isfinite
from pathlib import Path
from struct import Struct

from companion_audit import read, require, timeline
from companion_delayed_audit import terminal
from companion_release_audit import ARMS, enabled, returned, span_bits

ANGLES = ("Bearing", "Elevation", "Angles")
HIDDEN = dict(Visible=False, Azimuth=0, Elevation=0, Range=0)
FLOAT = Struct("<f")


def f32(x):
    return FLOAT.unpack(FLOAT.pack(x))[0]


def clip(x):
    return max(-1, min(1, x))


def sign(x):
    return (x > 0) - (x < 0)


def encode(own, marker, arm, search=None):
    rate = own["BodyRate"]
    az = 0 if arm in ("Bearing", "Angles") else clip(f32(marker["Azimuth"]))
    el = 0 if arm in ("Elevation", "Angles") else clip(2 * f32(marker["Elevation"]))
    return [az if search is None else search, 0, clip(2 * f32(own["Bank"])),
            clip(f32(rate["Y"]) / .2), clip(f32(rate["Z"]) / .6), int(marker["Visible"]), 0, el, 0]


def decode(sample, signal, weights, turn=None, readout=None):
    require(sample["Signal"] == signal, "encoded channels")
    counts = [0] * 18
    for i, value in enumerate(signal):
        counts[2 * i + int(value < 0)] = round(abs(value) * 8)
    require(sample["Pulses"] == counts, "paired pulses")
    if turn is not None:
        own = sample["Own"]
        roll, yaw = -f32(own["Bank"]) + .12 * f32(own["BodyRate"]["Z"]), turn
    elif readout is not None:
        roll, yaw = readout(signal, counts, weights)
    elif weights is None:
        roll = .46 * signal[0] - .35 * signal[2] + .11 * signal[4]
        yaw = .58 * signal[0] + .07 * signal[3]
    else:
        features = [(counts[k] - counts[k + 1]) / 8 for k in range(0, 10, 2)]
        roll = yaw = 0.
        for i, v in enumerate(features):
            roll += weights["Roll"][i] * v
            yaw += weights["Yaw"][i] * v
    require(sample["Lateral"] == dict(Roll=roll, Yaw=yaw), "lateral readout")
    raw, actual = sample["Raw"], sample["Applied"]
    require(f32(raw["Roll"]) == f32(roll) and f32(raw["Yaw"]) == f32(yaw) and not raw["Brake"] and
            actual == {k: clip(v) if k != "Brake" else False for k, v in raw.items()}, "limited controls")


def delivery(original, arm):
    require(original["Range"] == 0 and (original == HIDDEN or original["Visible"] is True and
            abs(original["Azimuth"]) <= 1.048 and abs(original["Elevation"]) <= .524), "original marker")
    return HIDDEN if arm == "Withdrawn" else original


def fixed_rows(rows, weights):
    # Adjacent single-precision values around +1/16, reflected for the negative boundary.
    angles = [1/16 - 2**-28, 1/16, 1/16 + 2**-27, .1875, f32(1.04)]
    markers = [(False, 0, 0), (True, 0, 0)] + [(True, s*a, a/2) for s in (-1, 1) for a in angles]
    expected = set(product(("Teacher", "Direct"), ANGLES + ("Withdrawn",), markers))
    for row in rows:
        pilot, arm = row["Pilot"], row["Arm"]
        a, b = row["Original"], row["Actual"]
        q = a["Request"]
        own, marker = q["Sense"]["Own"], q["Sense"]["Other"]
        key = pilot, arm, (marker["Visible"], f32(marker["Azimuth"]), f32(marker["Elevation"]))
        require(key in expected, "fixed grid")
        expected.remove(key)
        other = delivery(marker, arm)
        require(q["Window"] == 92 and q["Tick"] == 552 and q["Seat"] == "A" and
                b["Request"] == q | {"Sense": q["Sense"] | {"Other": other}} and
                a["History"] is b["History"] is None, "fixed request")
        for d, sensor, choice in ((a, marker, "Full"), (b, other, arm)):
            decode(d, encode(own, sensor, choice), weights if pilot == "Direct" else None)
        for label, name in zip(("Signal", "Pulses", "Readout", "Applied"), ("Signal", "Pulses", "Lateral", "Applied")):
            require(row[label + "Changed"] == (a[name] != b[name]), label)
        require(all(a["Raw"][k] == b["Raw"][k] for k in ("Pitch", "Thrust")), "fixed longitudinal")
    require(not expected, "missing fixed probes")


def active_arm(arm, t, due, windows):
    if due is None or t < due or windows is not None and t >= due + windows * 6:
        return "Full"
    return arm


def check_stream(samples, seat, weights, arm, seats, delay, back, windows=None, *, recovery=None):
    # A returned sample is local and must have been delivered after a real gap.
    seen = {s["Tick"] for s in samples if s["Delivered"]["Visible"]}
    require(returned(seen) == back and back is not None, "local return")
    release = back + 540
    due = back + delay * 6 if enabled(seats, seat) else None
    first_side = last = side = None
    for i, s in enumerate(samples):
        t = i * 6
        choice = active_arm(arm, t, due, windows)
        m = delivery(s["Original"], choice)
        require(s["Tick"] == t and s["Delivered"] == m, f"{seat} delivery at {t}")
        search = turn = None
        if m["Visible"]:
            last, side = t, sign(m["Azimuth"])
            if first_side is None:
                first_side = side
        elif t < release and last is not None and t - last <= 3600:
            search = side
        if back <= t < release:
            turn = -first_side
        try:
            readout = recovery[1] if recovery is not None and t >= recovery[0] else None
            decode(s, encode(s["Own"], m, choice, search), weights, turn, readout)
        except ValueError as exc:
            raise ValueError(f"{seat} sample {t}: {exc}") from exc
    return seen


def geometry(data, result, start):
    stop, end = result["EndTick"], result["End"]
    distances, headings = data["Distance"], data["Heading"]
    require(0 < stop <= 7200 and end in ("Complete", "Contact", "Boundary") and
            (end != "Complete" or stop == 7200) and len(distances) == len(headings) == stop + 1, "horizon")
    joint = terminal(result, start, stop, end)
    require(all(isfinite(d) and d >= 0 for d in distances) and all(0 <= h <= 180 for h in headings), "geometry")
    band = {t for t in range(start, stop + 1) if 60 <= distances[t] <= 250}
    aligned = {t for t in range(start, stop + 1) if headings[t] <= 15}
    if start <= stop:
        require(band == span_bits(result["Spans"]["InBand"], start, stop) and
                aligned == span_bits(result["Spans"]["Aligned"], start, stop), "endpoint spans")
    require(joint == band & aligned and result["MeetsLimit"] ==
            (end == "Complete" and set(range(6600, 7201)) <= joint), "601 endpoints")


def seat_delta(x, y):
    labels = {"Delivered": "Delivered", "Signal": "Signal", "Pulse": "Pulses", "Readout": "Lateral",
              "Raw": "Raw", "AppliedSample": "Applied"}
    out = dict.fromkeys(labels)
    changes = 0
    for a, b in zip(x, y):
        changes += a["Applied"] != b["Applied"]
        for name, field in labels.items():
            if out[name] is None and a[field] != b[field]:
                out[name] = a["Tick"]
    t = out["AppliedSample"]
    return dict(**out, FirstApplied=None if t is None else t + 1, ChangedWindows=changes)


def compare(x, y, left, right, delta):
    a, b = (seat_delta(x[s], y[s]) for s in "AB")
    first = min((v["FirstApplied"] for v in (a, b) if v["FirstApplied"] is not None), default=None)
    common = min(len(x["Distance"]), len(y["Distance"]))
    require(delta == dict(Left=left, Right=right, A=a, B=b, CommonFrames=common, FirstFrame=first), "channel deltas")
    if (left, right) in (("Full", "Elevation"), ("Bearing", "Angles"), ("Angles", "Withdrawn")):
        require(first is None and a["Readout"] is b["Readout"] is None, "unexpected control divergence")
    prefix = common if first is None else first
    require(first is not None or len(x["Distance"]) == len(y["Distance"]), "different horizon")
    for field in ("Distance", "Heading"):
        require(x[field][:prefix] == y[field][:prefix], "early geometry difference")
    for seat in "AB":
        for u, v in zip(x[seat], y[seat]):
            if u["Tick"] >= prefix:
                break
            require(u["Own"] == v["Own"] and u["Original"] == v["Original"] and
                    all(u["Raw"][k] == v["Raw"][k] for k in ("Pitch", "Thrust")), "original prefix")


def bearing_onset(full, ref, seats, delay, delta):
    # Use only the common trajectory up to the first different action. Before
    # then the unmodified reference has exactly the same local observations.
    first = delta["FirstFrame"]
    start = []
    for seat in "AB":
        if not enabled(seats, seat):
            continue
        due = ref[seat]["Returned"] + 6 * delay
        for s in full[seat][due // 6:]:
            if first is not None and s["Tick"] >= first:
                break
            if not s["Delivered"]["Visible"]:
                continue
            start.append(s["Tick"])
            effective = (s["Signal"][0] != 0 if ref["Basis"]["Pilot"] == "Teacher"
                         else s["Pulses"][0] != s["Pulses"][1])
            require(effective == (first == s["Tick"] + 1 and delta[seat]["AppliedSample"] == s["Tick"]),
                    "bearing onset")
    if not start:
        require(first is None, "no visible bearing")
        return "absent"
    if first is None:
        return "no effective bearing"
    require((first - min(start) - 1) % 6 == 0, "missing response")
    return (first - min(start) - 1) // 6


def samples(journal, key, ref, weights, result, arm="Full", seats="Off", delay=0, windows=None):
    data = json.loads(next(journal))
    require(data["Key"] == key, "journal order")
    direct = weights if ref["Basis"]["Pilot"] == "Direct" else None
    stop = result["EndTick"]
    try:
        for seat in "AB":
            require(len(data[seat]) == (stop + 5) // 6, "sample count")
            seen = check_stream(data[seat], seat, direct, arm, seats, delay, ref[seat]["Returned"], windows)
            if arm == "Full":
                require(seen == timeline(ref["Flight"])[seat], "reference observations")
        start = max(ref[s]["Returned"] for s in "AB") + delay * 6
        geometry(data, result, start)
    except ValueError as exc:
        raise ValueError(f"{key}: {exc}") from exc
    return data


def audit(model, fixed, delayed, channels):
    old, s = (read(folder / "summary.json") for folder in (delayed, channels))
    f = read(fixed / "fixed.json")
    require(f["Format"] == "FLY-004/ma-04-turns-fixed-v1" and
            old["Format"] == "FLY-004/ma-04-turns-delayed-v1" and
            s["Format"] == "FLY-004/ma-04-turns-channels-v1", "experiment formats")
    for field, value in dict(Engine="Native", Hz=120, WindowSteps=6, ShortSteps=7200, SelectedWindows=90,
                             TogetherSteps=600, Offsets=[0, 100, 300]).items():
        require(old[field] == s[field] == value, field)
    for field in ("FrozenCandidate", "FrozenPlan"):
        require(old[field] == s[field] == f[field], field)
    weights = read(model / "candidate.json", s["FrozenCandidate"])["CountReadout"]
    read(model / "plan.json", s["FrozenPlan"])
    fixed_rows(f["Rows"], weights)
    for name in ("controls.json", "trials.json"):
        require((delayed / name).read_bytes() == (channels / name).read_bytes(), "delayed " + name)
    controls = read(channels / "controls.json")
    trials = read(channels / "trials.json")
    blocks = read(channels / "channels.json")
    require(len(controls) == s["Controls"] == 28 and len(trials) == len(blocks) == s["Withdrawn"] == 252 and
            s["Channels"] == 756 and s["Flights"] == 1036, "flight counts")
    require({(r["Basis"]["Layout"]["Name"], r["Basis"]["Pilot"]) for r in controls} ==
            set(product((f"H0{i}{suffix}" for i in range(2, 9) for suffix in ("", "Mirror")), ("Teacher", "Direct"))),
            "original and mirrored conditions")
    print("PASS 96 fixed inputs and 280 byte-identical delayed flights", flush=True)
    groups, delays = defaultdict(Counter), defaultdict(Counter)
    ends, steps = Counter(), 0
    with gzip.open(channels / "samples.jsonl.gz", "rb") as journal:
        i = 0
        for ref in controls:
            k = ref["Key"]
            pilot = ref["Basis"]["Pilot"]
            full = samples(journal, k, ref, weights, trials[i]["Full"], delay=90)
            steps += ref["Flight"]["Steps"]
            ends[ref["Flight"]["End"]] += 1
            for delay, seats in product((90, 190, 390), ARMS[1:]):
                block, t = blocks[i], trials[i]
                i += 1
                p = t["Probe"]
                key = p["Contrast"]["Key"]
                require((block["Reference"], block["Pilot"], block["Seats"], block["DelayWindows"]) ==
                        (k, pilot, seats, delay) == (p["Reference"], p["Pilot"], p["Contrast"]["Mask"], p["DelayWindows"]),
                        "assignment")
                start = max(ref[a]["Returned"] for a in "AB") + delay * 6
                geometry(full, t["Full"], start)
                cut = samples(journal, key, ref, weights, t["Withdrawn"], "Withdrawn", seats, delay)
                steps += t["Withdrawn"]["EndTick"]
                ends[t["Withdrawn"]["End"]] += 1
                for seat in "AB":
                    seen = [x["Tick"] for x in cut[seat] if x["Delivered"]["Visible"]]
                    require(p[seat]["Visible"] == seen, "old delivery log")
                    for field, name in (("Delivered", "Marker"), ("Pulses", "Pulse"), ("Applied", "Applied")):
                        diffs = [a["Tick"] for a, b in zip(full[seat], cut[seat]) if a[field] != b[field]]
                        require(p[seat][name] == diffs, "old " + name)
                data = {}
                require([r["Arm"] for r in block["Runs"]] == list(ANGLES), "channel arms")
                for run in block["Runs"]:
                    arm, outcome, delta = run["Arm"], run["Terminal"], run["AgainstFull"]
                    require(run["Key"] == key + "-" + arm, "channel key")
                    data[arm] = samples(journal, run["Key"], ref, weights, outcome, arm, seats, delay)
                    compare(full, data[arm], "Full", arm, delta)
                    if arm == "Bearing":
                        delays[pilot][bearing_onset(full, ref, seats, delay, delta)] += 1
                    steps += outcome["EndTick"]
                    ends[outcome["End"]] += 1
                    g = groups[pilot, delay, seats, arm]
                    g["Flights"] += 1
                    g["Terminal"] += outcome["MeetsLimit"]
                    g["Changed"] += delta["FirstFrame"] is not None
                    for field in ("Signal", "Pulse"):
                        g[field] += any(delta[a][field] is not None for a in "AB")
                compare(data["Bearing"], data["Angles"], "Bearing", "Angles", block["BearingVsAngles"])
                compare(data["Angles"], cut, "Angles", "Withdrawn", block["AnglesVsWithdrawal"])
            if i % 36 == 0:
                print("Checked", i, "matched blocks", flush=True)
        require(journal.read(1) == b"", "extra samples")
    require(steps == s["Steps"] and ends == s["Ends"] and sum(ends.values()) == 1036, "flight totals")
    require(len(groups) == len(s["Groups"]) == 54, "group count")
    for group in s["Groups"]:
        key = group["Key"]
        g = groups.pop(tuple(key[k] for k in ("Pilot", "DelayWindows", "Seats", "Arm")))
        require(g["Flights"] == 14 and group == dict(Key=key, **g), "group totals")
    for pilot, counts in delays.items():
        print(pilot, "bearing response lag in windows", dict(counts))
    print("PASS MA-04 channels", steps, "steps,", dict(ends), "54 groups, 252 matched blocks")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "fixed", "delayed", "channels"):
        parser.add_argument(name, type=Path)
    audit(**vars(parser.parse_args()))
