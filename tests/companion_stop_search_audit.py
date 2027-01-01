"""Read-only check of post-release marker substitution against the release report."""
import argparse
from collections import Counter, defaultdict
from itertools import product
from pathlib import Path

from companion_audit import read, require
from companion_release_audit import ARMS, check_normal, check_probe, enabled, normal_groups, probe_groups


def encoding(info, reference, seen, assist, stop_at, due, end):
    values = info["Bearing"]
    require(len(values) == (end + 5) // 6, "sample count")
    active = []
    last = side = None
    for i, value in enumerate(values):
        t = 6 * i
        if t in seen:
            require(-1 <= value <= 1, "visible bearing")
            last, side = i, (value > 0) - (value < 0)
        else:
            target = 0
            if last is not None and i - last <= 600 and (stop_at is None or t < stop_at):
                target = {"LastSide": side, "FixedLeft": -1, "FixedRight": 1}[assist]
                active.append(t)
            require(value == target, "invisible bearing")
    require(info["Assisted"] == active and sum(t >= due for t in active) == info["PostWindows"], "search clock")
    first = next((i * 6 for i, (x, y) in enumerate(zip(values, reference)) if x != y), None)
    require(first == info["FirstDifferentSample"], "first bearing")
    return first


def ending(post, end):
    # The first eligible span can be too short. A later success can also
    # be interrupted and then followed by a second successful span.
    runs = [s for s in post["Spans"]["Joint"] if s["Intervals"] >= 600]
    return Counter(success=1, first_to_end=int(runs[0]["Last"] == end), last_to_end=int(runs[-1]["Last"] == end),
                   one_sided=int((post["VisibleA"] > 0) != (post["VisibleB"] > 0)))


def audit(release, stop_search):
    prior, s = (read(folder / "summary.json") for folder in (release, stop_search))
    require(prior["Format"] == "FLY-004/ma-04-turns-release-v1" and s["SearchLimit"] == 600 and
            s["Format"] == "FLY-004/ma-04-turns-stop-search-v1" and
            all(s[k] == prior[k] for k in ("FrozenCandidate", "FrozenPlan", "SelectedWindows",
                                           "Hz", "WindowSteps", "Engine", "ShortSteps")), "protocol")
    old = {r["Key"]: r for r in read(release / "flights.json") if r["Release"] == "Both"}
    flights = read(stop_search / "flights.json")
    by_key = {item["Run"]["Key"]: item for item in flights}
    require(len(old) == 84 and len(flights) == s["Flights"] == len(by_key) == 336 and
            sum(item["Run"]["Flight"]["Steps"] for item in flights) == s["Steps"], "normal count")
    summaries = {g["Stop"]: g for g in s["Groups"]}
    require(len(summaries) == len(s["Groups"]) == 4, "assignment count")
    refs = {}
    outcomes = defaultdict(Counter)
    for arm in ARMS:
        rows, count = {}, Counter()
        for key, predecessor in old.items():
            base = by_key[key + "-Stop-Off"]
            item = by_key[key + "-Stop-" + arm]
            r, ref = item["Run"], base["Run"]
            require(item["Stop"] == arm and r["Release"] == "Both" and
                    all(ref[k] == predecessor[k] for k in ("Basis", "Flight", "A", "B", "Post")), "release reference")
            seen = check_normal(r, ref, predecessor, arm)
            changes = []
            for seat in "AB":
                due = r[seat]["Due"]
                first = encoding(item[seat], base[seat]["Bearing"], seen[seat], r["Basis"]["Assist"],
                                 due if enabled(arm, seat) else None, due, r["Flight"]["Steps"])
                if first is not None:
                    changes.append(first)
                count[seat] += item[seat]["PostWindows"]
            frame = r["Contrast"]["FirstFrameDifference"]
            if frame is not None:
                require(changes and min(changes) >= min(r[a]["Due"] for a in "AB") and min(changes) < frame,
                        "flight changed before encoding")
            rows[r["Key"]] = r
            if arm == "Both":
                refs[r["Key"]] = (r, seen)
                if r["Post"] and r["Post"]["Score"]["Sustained"]:
                    outcomes[r["Basis"]["Assist"], r["Basis"]["Pilot"]].update(ending(r["Post"], r["Flight"]["Steps"]))
        group = summaries[arm]
        normal_groups(rows, group["Results"], 6)
        require((group["AssistedA"], group["AssistedB"]) == (count["A"], count["B"]), "search totals")
    probes = read(stop_search / "probes.json")
    expected = set(product(refs, ARMS[1:]))
    require(len(probes) == s["Probes"] == 252 and sum(p["Contrast"]["Steps"] for p in probes) == s["ProbeSteps"],
            "probe count")
    for p in probes:
        k = (p["Reference"], p["Contrast"]["Mask"])
        require(k in expected and p["DelayWindows"] == 90, "probe assignment")
        expected.remove(k)
        check_probe(p, *refs[k[0]])
    probe_groups(probes, s["ProbeGroups"], 18)
    for key, result in outcomes.items():
        print(*key, dict(result))
    print("PASS MA-04 stop-search", len(old), "controls,", len(flights), "flights,", len(probes), "probes,",
          s["Steps"] + s["ProbeSteps"], "steps")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("stop_search", type=Path)
    audit(**vars(parser.parse_args()))
