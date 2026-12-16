"""Recount terminal geometry after local, fixed-delay withdrawal of peer markers."""
import argparse
from collections import Counter, defaultdict
from itertools import product
from pathlib import Path

from companion_audit import read, require, timeline
from companion_release_audit import ARMS, check_probe, probe_groups, span_bits


def terminal(geometry, start, stop, end):
    require((geometry["From"], geometry["EndTick"], geometry["End"]) == (start, stop, end), "diagnostic horizon")
    spans = geometry["Spans"]
    require((spans is None) == (start > stop), "missing geometry")
    if spans is None:
        joint = set()
    else:
        band, aligned, joint = (span_bits(spans[k], start, stop) for k in ("InBand", "Aligned", "Joint"))
        require(joint == band & aligned, "terminal intersection")
    tick = stop
    while tick in joint and tick - 1 in joint:
        tick -= 1
    require(geometry["TerminalSteps"] == stop - tick and geometry["MeetsLimit"] ==
            (end == "Complete" and set(range(stop - 600, stop + 1)) <= joint), "terminal coverage")
    return joint


def audit(stop_search, delayed):
    old, s = (read(p / "summary.json") for p in (stop_search, delayed))
    require(s["Format"] == "FLY-004/ma-04-turns-delayed-v1" and s["Offsets"] == [0, 100, 300] and
            s["TogetherSteps"] == 600 and old["Format"] == "FLY-004/ma-04-turns-stop-search-v1" and
            all(old[k] == s[k] for k in ("FrozenCandidate", "FrozenPlan", "Engine", "Hz", "WindowSteps",
                                         "SelectedWindows", "ShortSteps")), "delayed protocol")
    refs = {r["Run"]["Key"]: r["Run"] for r in read(stop_search / "flights.json")
            if r["Stop"] == "Both" and r["Run"]["Basis"]["Assist"] == "LastSide"}
    anchors = {(p["Reference"], p["Contrast"]["Mask"]): p for p in read(stop_search / "probes.json")
               if p["Reference"] in refs}
    controls = read(delayed / "controls.json")
    trials = read(delayed / "trials.json")
    require(len(refs) == len(controls) == s["Controls"] == 28 and len(anchors) == 84 and
            len(trials) == s["Probes"] == 252, "delayed counts")
    seen = {}
    for r in controls:
        k = r["Key"]
        require(k not in seen and r == {field: refs[k][field] for field in ("Key", "Basis", "Flight", "A", "B")},
                "repeated reference")
        seen[k] = timeline(r["Flight"])
    delays = (90, 190, 390)
    expected = set(product(refs, ARMS[1:], delays))
    counts = defaultdict(Counter)
    for trial in trials:
        p = trial["Probe"]
        c, k, delay = p["Contrast"], p["Reference"], p["DelayWindows"]
        key = k, c["Mask"], delay
        require(key in expected, "delayed assignment")
        expected.remove(key)
        base = refs[k]
        check_probe(p, base, seen[k], delays)
        if delay == 90:
            require(p == anchors[k, c["Mask"]], "repeated immediate probe")
        start = max(base[a]["Returned"] for a in "AB") + delay * 6
        full, cut = trial["Full"], trial["Withdrawn"]
        f = base["Flight"]
        joint = terminal(full, start, f["Steps"], f["End"])
        actual = terminal(cut, start, c["Steps"], c["End"])
        post = base["Post"]
        require(joint == {t for t in span_bits(post["Spans"]["Joint"], post["From"], f["Steps"]) if t >= start},
                "reference interval drift")
        changed = c["FirstFrameDifference"]
        if changed is None:
            require(cut == full, "unchanged geometry")
        else:
            require(changed > min(c[a]["MaskFrom"] for a in "AB" if c[a]["MaskFrom"] is not None) and
                    not any(t < changed for t in actual ^ joint), "premature divergence")
        bucket = ("Kept" if cut["MeetsLimit"] else "Lost") if full["MeetsLimit"] else (
            "Gained" if cut["MeetsLimit"] else "Neither")
        counts[p["Pilot"], delay, c["Mask"]][bucket] += 1
    require(s["Steps"] == sum(r["Flight"]["Steps"] for r in controls) +
            sum(t["Withdrawn"]["EndTick"] for t in trials), "delayed steps")
    probe_groups([t["Probe"] for t in trials], s["ProbeGroups"], 18)
    require(len(s["Transitions"]) == len(counts) == 18, "transition count")
    for group in s["Transitions"]:
        key = group["Key"]
        sub = counts.pop((key["Pilot"], key["DelayWindows"], key["Mask"]))
        require(group["Flights"] == sum(sub.values()) == 14 and
                all(group[k] == sub[k] for k in ("Kept", "Lost", "Gained", "Neither")), "terminal transitions")
    print("PASS delayed withdrawal", s["Controls"], "controls,", s["Probes"], "probes,", s["Steps"], "steps")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stop_search", type=Path)
    parser.add_argument("delayed", type=Path)
    audit(**vars(parser.parse_args()))
