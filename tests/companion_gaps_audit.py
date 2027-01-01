"""Cross-check restored MA-04 bearing signals, action onset and terminal geometry."""
import argparse
from collections import Counter, defaultdict
import gzip
from hashlib import sha256
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import compare, geometry, samples


def repeated(journal, references):
    # The channels journal has one full reference followed by nine groups of
    # four flights each. Compare the uncompressed records before using them.
    with gzip.open(journal, "rb") as stream:
        for r in references:
            yield r["Key"], sha256(next(stream)).digest()
            for delay in (90, 190, 390):
                for mask in ("AOnly", "BOnly", "Both"):
                    next(stream)
                    line = next(stream)
                    if mask == "Both" and delay != 90:
                        yield f'{r["Key"]}-Mask-Both-{delay}-Bearing', sha256(line).digest()
                    next(stream)
                    next(stream)
        require(stream.read(1) == b"", "extra channel records")


def restoration(gap, ref, delay, permanent):
    length = gap["Windows"]
    stop = min(gap["Run"]["Terminal"]["EndTick"], permanent["Terminal"]["EndTick"])
    restores = {s: ref[s]["Returned"] + 6 * (delay + length) for s in "AB"}
    boundary = min(restores.values())
    delta = gap["AgainstPermanent"]
    first = permanent["AgainstFull"]["FirstFrame"]
    actual = gap["Run"]["AgainstFull"]["FirstFrame"]
    require(all(gap["Restore" + s] == restores[s] for s in "AB"), "local restoration time")
    require(delta["FirstFrame"] is None or delta["FirstFrame"] > boundary, "changed interrupted prefix")
    for seat in "AB":
        for field in ("Delivered", "Signal", "Pulse", "Readout", "AppliedSample"):
            t = delta[seat][field]
            require(t is None or t >= boundary, "changed before restoration")
    if first is not None and first <= boundary:
        require(actual == first, "missing early response")
    elif restores["A"] == restores["B"] or stop <= boundary:
        require(actual is None, "response without an effective pulse")


def after_gap(data, gap, pilot):
    # Visibility may disappear while an encoder intervention is active.
    # Restoration is permission to use new observations, never a replay.
    visible, effective = [], []
    for seat in "AB":
        restore = gap["Restore" + seat]
        for s in data[seat][restore // 6:]:
            if not s["Delivered"]["Visible"]:
                continue
            visible.append(s["Tick"])
            if (s["Signal"][0] != 0 if pilot == "Teacher" else s["Pulses"][0] != s["Pulses"][1]):
                effective.append(s["Tick"] + 1)
    require(gap["AgainstPermanent"]["FirstFrame"] == min(effective, default=None), "restored bearing effect")
    if not visible:
        return "absent"
    return "immediate" if min(visible) == min(gap["RestoreA"], gap["RestoreB"]) else "later"


def terminal_loss(data):
    distances = data["Distance"][6600:7201]
    headings = data["Heading"][6600:7201]
    if len(distances) != 601:
        return "early end"
    return tuple(k for k, failed in (("near", min(distances) < 60), ("far", max(distances) > 250),
                                     ("heading", max(headings) > 15)) if failed)


def distance_margin(data):
    # Describe the existing upper distance limit, including the first endpoint.
    # Do not classify a contact or truncated suffix as a successful flight.
    tail = data["Distance"][6600:7201]
    if len(tail) != 601:
        return None
    outside = [t for t, value in enumerate(tail, 6600) if value > 250]
    return 250 - max(tail), len(outside), min(outside, default=None)


def audit(model, channels, gaps, margins=False, visit=None):
    base, s = (read(folder / "summary.json") for folder in (channels, gaps))
    refs = read(gaps / "controls.json")
    require(base["Format"] == "FLY-004/ma-04-turns-channels-v1" and s["Format"] == "FLY-004/ma-04-turns-gaps-v1"
            and s["Lengths"] == [1, 20, 100] and s["Delays"] == [190, 390] and
            all(s[k] == base[k] for k in ("Engine", "Hz", "WindowSteps", "ShortSteps", "SelectedWindows",
                                          "TogetherSteps", "FrozenCandidate", "FrozenPlan")), "gap protocol")
    weights = read(model / "candidate.json", s["FrozenCandidate"])["CountReadout"]
    read(model / "plan.json", s["FrozenPlan"])
    require((channels / "controls.json").read_bytes() == (gaps / "controls.json").read_bytes(), "gap controls")
    repeats = dict(repeated(channels / "samples.jsonl.gz", refs))
    permanent = {(b["Reference"], b["DelayWindows"]): b["Runs"][0] for b in read(channels / "channels.json")
                 if b["Seats"] == "Both" and b["DelayWindows"] in s["Delays"]}
    blocks = read(gaps / "gaps.json")
    require(len(refs) == s["Controls"] == 28 and len(permanent) == len(blocks) == s["Permanent"] == 56 and
            len(repeats) == 84 and s["Interruptions"] == 168 and s["Flights"] == 252, "gap matrix")
    groups, ends, steps = defaultdict(Counter), Counter(), 0
    losses, unchanged = Counter(), Counter()
    with gzip.open(gaps / "samples.jsonl.gz", "rb") as stream:
        def old(key):
            line = next(stream)
            require(sha256(line).digest() == repeats.pop(key), "repeated samples " + key)
            return iter([line])
        for i, ref in enumerate(refs):
            k = ref["Key"]
            pilot = ref["Basis"]["Pilot"]
            full = samples(old(k), k, ref, weights, blocks[2*i]["Full"], delay=190)
            steps += ref["Flight"]["Steps"]
            ends[ref["Flight"]["End"]] += 1
            for delay, block in zip(s["Delays"], blocks[2*i:2*i+2]):
                control = block["Permanent"]
                require((block["Reference"], block["Pilot"], block["DelayWindows"]) == (k, pilot, delay)
                        and control == permanent.pop((k, delay)), "permanent pair")
                geometry(full, block["Full"], max(ref[a]["Returned"] for a in "AB") + delay * 6)
                cut = samples(old(control["Key"]), control["Key"], ref, weights, control["Terminal"],
                              "Bearing", "Both", delay)
                compare(full, cut, "Full", "Bearing", control["AgainstFull"])
                steps += control["Terminal"]["EndTick"]
                ends[control["Terminal"]["End"]] += 1
                require([g["Windows"] for g in block["Interruptions"]] == s["Lengths"], "lengths")
                for gap in block["Interruptions"]:
                    run, length = gap["Run"], gap["Windows"]
                    outcome = run["Terminal"]
                    require(run["Arm"] == "Bearing" and run["Key"] == f'{control["Key"]}-Gap-{length}', "gap key")
                    data = samples(stream, run["Key"], ref, weights, outcome, "Bearing", "Both", delay, length)
                    compare(full, data, "Full", "Bearing", run["AgainstFull"])
                    compare(cut, data, "Bearing", "Bearing", gap["AgainstPermanent"])
                    restoration(gap, ref, delay, control)
                    if visit is not None:
                        visit(ref, block, gap, full, cut, data)
                    steps += outcome["EndTick"]
                    ends[outcome["End"]] += 1
                    g = groups[pilot, delay, length]
                    g["Flights"] += 1
                    g["Changed"] += run["AgainstFull"]["FirstFrame"] is not None
                    status = ("Kept" if outcome["MeetsLimit"] else "Lost") if block["Full"]["MeetsLimit"] else (
                        "Gained" if outcome["MeetsLimit"] else "Neither")
                    g[status] += 1
                    recovery = after_gap(data, gap, pilot)
                    if margins and block["Full"]["MeetsLimit"]:
                        print(ref["Basis"]["Layout"]["Name"], pilot, delay, length, status,
                              distance_margin(full), distance_margin(data))
                    if status == "Lost":
                        losses[length, recovery, terminal_loss(data)] += 1
                    if run["AgainstFull"]["FirstFrame"] is None:
                        unchanged[pilot, length] += 1
        require(not repeats and not permanent and stream.read(1) == b"", "unmatched records")
    require(steps == s["Steps"] and ends == s["Ends"] and sum(ends.values()) == 252, "gap totals")
    require(len(groups) == len(s["Groups"]) == 12, "gap groups")
    for row in s["Groups"]:
        key = row["Key"]
        counts = groups.pop((key["Pilot"], key["DelayWindows"], key["Windows"]))
        require(row["Flights"] == 14 and all(row[k] == counts[k] for k in
                ("Flights", "Changed", "Kept", "Lost", "Gained", "Neither")), "gap transitions")
    print("Lost by interruption length, visibility on restoration, terminal violations", dict(losses))
    print("Unchanged versus full by pilot and length", dict(unchanged))
    print("PASS 84 identical references, 168 interruptions,", steps, "steps,", dict(ends))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "channels", "gaps"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--margins", action="store_true",
                        help="For each qualifying reference print layout, pilot, delay and length in windows, "
                             "transition and both (250 m minus peak distance, endpoints above 250 m, first such tick)")
    audit(**vars(parser.parse_args()))
