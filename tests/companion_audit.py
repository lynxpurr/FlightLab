"""Read-only MA-04 cross-check after both C# replays. No model or simulator."""
import argparse
from collections import Counter
from hashlib import sha256
from itertools import groupby
import json
from pathlib import Path


def require(ok, where):
    if not ok:
        raise ValueError(f"MA-04 audit mismatch: {where}")


def read(path, digest=None):
    data = path.read_bytes()
    if digest is not None:
        require(sha256(data).hexdigest().upper() == digest, path)
    return json.loads(data)


def ticks(spans, limit):
    out = set()
    prior = -1
    for span in spans:
        start, stop = span["Start"], span["Until"]
        require(prior < start < stop <= limit and start % 6 == 0 and
                stop - start == 6 * span["Windows"], "noncanonical interval")
        out.update(range(start, stop, 6))
        prior = stop
    return out


def events(a, b, steps, end):
    """Use sets of complete sample ticks, independently of the C# runs."""
    require(end in ("Complete", "Contact", "Boundary"), "technical end")
    full = set(range(0, steps - 5, 6))
    require(a | b <= full, "partial sample")
    mutual = a & b
    first = min(mutual, default=None)

    def milestone(start, length):
        if start is not None:
            return dict(Start=start, LastSample=start + length - 6, Confirmed=start + length)

    def twenty(bits, after):
        for t in sorted(bits):
            if t >= after and all(u in bits for u in range(t, t + 120, 6)):
                return t
        return None

    loss = twenty(full - a - b, first + 6) if first is not None else None
    reunion = after = None
    if loss is not None:
        start = loss + 120
        reunion = twenty(mutual, start)
        x, y, both = (min((t for t in bits if t >= start), default=None) for bits in (a, b, mutual))
        flags = (t in mutual for t in range(start, steps - 5, 6))
        longest = max((sum(group) for flag, group in groupby(flags) if flag), default=0)
        after = dict(RemainingSteps=steps - start, RemainingWindows=(steps - start) // 6, A=x, B=y, Mutual=both,
                     DelayA=None if x is None else x - start, DelayB=None if y is None else y - start,
                     DelayMutual=None if both is None else both - start, LongestMutualWindows=longest)
    return dict(FirstMutual=milestone(first, 6), Separation=milestone(loss, 120), After=after,
                Reunion=milestone(reunion, 120), ReunionDelay=None if reunion is None else reunion - loss,
                Scored=reunion is not None and end == "Complete")


def timeline(flight, blind=False):
    steps, ev = flight["Steps"], flight["Events"]
    require(0 < steps <= 7200 and (flight["End"] != "Complete" or steps == 7200), "flight horizon")
    n, tail = divmod(steps, 6)
    require((n, tail) == (flight["Windows"], flight["TailSteps"]), "window count")
    partial = flight["Partial"]
    require((partial is not None) == bool(tail), "partial window")
    if tail:
        require((partial["Sample"], partial["FirstApplied"]) == (n * 6, n * 6 + 1), "tail onset")
    seen = {}
    for seat in "AB":
        s = ev[seat]
        bits = ticks(s["Visible"], n * 6)
        absent = ticks(s["Absent"], n * 6)
        recalls = ticks(s["Recall"], n * 6)
        require(absent == set(range(0, n * 6, 6)) - bits and recalls <= absent, "visibility partition")
        lost = min((t for t in absent if t - 6 in bits), default=None)
        returned = min((t for t in bits if lost is not None and t > lost), default=None)
        require((s["First"], s["Lost"], s["Returned"], s["FirstRecall"]) ==
                (min(bits, default=None), lost, returned, min(recalls, default=None)), "seat events")
        seen[seat] = bits
    for key, expected in events(seen["A"], seen["B"], steps, flight["End"]).items():
        require(ev[key] == expected, key)
    outcome = flight["End"]
    if outcome == "Complete":
        if blind:
            outcome = "Masked"
        elif ev["FirstMutual"] is None:
            outcome = "NeverMutual"
        elif ev["Separation"] is None:
            outcome = "NeverSeparated"
        else:
            outcome = "Reunited" if ev["Scored"] else "NoReunion"
    require(flight["Outcome"] == outcome, "primary outcome")
    require((ev["Reunion"] is None) == (flight["AfterReunion"] is None), "post-reunion sample")
    if tail:
        for seat in "AB":
            if partial[seat]["Visible"]:
                seen[seat].add(n * 6)
    return seen


def check_log(folder, entry, flight):
    """Stream original bytes once. Parse only the two local decisions per opening."""
    path = folder / (entry["Name"] + ".jsonl")
    require(path.parent == folder, "log path")
    expected = timeline(flight, "-Blind-" in entry["Name"])
    digest = sha256()
    count = 0
    recalls = {s: ticks(flight["Events"][s]["Recall"], flight["Windows"] * 6) for s in "AB"}
    with path.open("rb") as stream:
        for line in stream:
            digest.update(line)
            if not line.startswith(b'{"Request":'):
                continue
            row = json.loads(line)
            q = row["Request"]
            i, side = divmod(count, 2)
            seat = "AB"[side]
            require((q["Seat"], q["Window"], q["Tick"], q["Run"], q["Session"]) ==
                    (seat, i, 6 * i, entry["Id"]["Run"], entry["Id"][seat]), path)
            require(q["Sense"]["Other"]["Visible"] == (6 * i in expected[seat]), "archived marker")
            age = row["History"]["Age"] if row["History"] else None
            if i < flight["Windows"]:
                require(bool(age) == (6 * i in recalls[seat]), "recall")
            else:
                partial = flight["Partial"][seat]
                require(age == partial["HistoryAge"] and row["Applied"] == partial["Applied"], "tail controls")
            count += 1
    require(digest.hexdigest().upper() == entry["Hash"] and count == 2 * ((flight["Steps"] + 5) // 6), path)


def archives(report, folders):
    summary = read(report / "summary.json")
    rows = read(report / "flights.json")
    require(summary["Format"] == "FLY-004/ma-04-stages-v1" and len(rows) == 328, "stage format")
    lookup = {}
    counts = Counter()
    for batch, folder, source, size in zip(("dual", "layouts", "holdout", "visibility"), folders,
                                           summary["Sources"], (24, 96, 192, 16), strict=True):
        index = read(folder / "summary.json", source["SummaryHash"])
        require(batch == source["stage"] == index["Stage"], "archive order")
        require(all(source[k] == index[k] for k in ("PlanHash", "ResultsHash")), "source hashes")
        plan = read(folder / "plan.json", source["PlanHash"])
        results = read(folder / "results.json", source["ResultsHash"])
        require(plan["FrozenCandidate"] == summary["FrozenCandidate"] and plan["FrozenPlan"] == summary["FrozenPlan"],
                "frozen identity")
        cases = {r["Case"]: r for r in results if "Case" in r}
        selected = [r for r in rows if r["Batch"] == batch]
        require(len(cases) == size and list(cases) == plan["Plan"]["Cases"] == [r["Name"] for r in selected], batch)
        for entry, row in zip(index["Runs"], selected, strict=True):
            name, f = row["Name"], row["Flight"]
            require((name, row["LogHash"]) == (entry["Name"], entry["Hash"]), name)
            require(all(f[k] == cases[name][k] for k in ("Steps", "End", "ClosestStep", "MinimumM", "FinalM")), name)
            check_log(folder, entry, f)
            if batch == "visibility":
                repeat = ("layouts", name) in lookup
                require(row["RepeatOf"] == ("layouts/" + name if repeat else None), name)
                if repeat:
                    require(lookup["layouts", name] == f, "Shallow repeat")
            else:
                counts[f["Outcome"]] += 1
            lookup[batch, name] = f
    require(counts == summary["Primary"]["Outcomes"] == dict(Masked=104, NeverMutual=16, NoReunion=176, Contact=16),
            "historical denominator")
    extra = [r for r in rows if r["Batch"] == "visibility"]
    require(sum(r["RepeatOf"] is not None for r in extra) == summary["Supplement"]["Repeats"] == 8 and
            sum(r["Flight"]["End"] == "Contact" for r in extra) == summary["Supplement"]["Outcomes"]["Contact"] == 4,
            "supplement")
    for mode in ("Both", "Off"):
        for i in range(1, 9):
            paired = [lookup["holdout", f"H{i:02}{suffix}-Neural-Dual-Pair-{mode}"]["Events"]["Scored"]
                      for suffix in ("", "Mirror")]
            block = summary["Holdout"]["Blocks"][i - 1]
            require(block["Name"] == f"H{i:02}" and block[mode] == all(paired) and not all(paired), "original score")
    return lookup, summary["FrozenCandidate"]


def active(visible, steps, assist):
    last = None
    for sample in range(0, steps, 6):
        if sample in visible:
            last = sample
            continue
        if assist.startswith("Scan"):
            apply = last is None and sample < 480
        else:
            apply = assist != "Off" and last is not None and sample - last <= (120 if assist == "Decay" else 3600)
        if apply:
            yield sample, min(6, steps - sample)


def search(folder, lookup, candidate):
    summary = read(folder / "summary.json")
    rows = read(folder / "flights.json")
    actions = read(folder / "actions.json")
    diffs = read(folder / "contrasts.json")
    require(summary["Format"] == "FLY-004/ma-04-search-dev-v1" and summary["FrozenCandidate"] == candidate, "model")
    index = {r["Case"]["Key"]: r["Flight"] for r in rows}
    require(len(index) == len(rows) == summary["Flights"] == 780, "matrix size")
    require((summary["SweepLeg"], summary["Lifetime"], summary["SearchLimit"], summary["Channel"]) == (20, 20, 600, 0),
            "search limits")
    post = read(folder / "audit.json")["AfterReunion"]
    confirmed = {k: f for k, f in index.items() if f["Events"]["Reunion"] is not None}
    require([r["Key"] for r in post] == list(confirmed), "post-reunion inventory")
    for r in post:
        f = confirmed[r["Key"]]
        start = f["Events"]["Reunion"]["Confirmed"]
        require(r["From"] == start and r["Frames"] == f["Steps"] - start + 1 and r["End"] == f["End"] and
                r["LongestSteps"] == f["AfterReunion"]["LongestSteps"] and
                0 <= r["Joint"] <= min(r["InBand"], r["Aligned"]) <= max(r["InBand"], r["Aligned"]) <= r["Frames"],
                r["Key"] + " post-reunion counts")
    anchors = total = added = 0
    for row, log, delta in zip(rows, actions, diffs, strict=True):
        c, f = row["Case"], row["Flight"]
        layout, view, pilot, aid, switch = c["Layout"]["Name"], c["View"], c["Pilot"], c["Assist"], c["Switch"]
        key = "-".join((layout, view, pilot, aid, switch))
        require(key == c["Key"] == log["Key"] == delta["Key"], key)
        baseline = "-".join((layout, view, pilot, "Off", "Off"))
        require(delta["Control"] == baseline and delta["NewFailure"] ==
                (f["End"] != "Complete" and index[baseline]["End"] != f["End"]), key)
        added += delta["NewFailure"]
        seen = timeline(f, view == "Blind")
        for seat in "AB":
            mode = aid if switch in ("Both", seat + "Only") else "Off"
            changes = log[seat]
            require(list(active(seen[seat], f["Steps"], mode)) ==
                    [(x["Sample"], x["Steps"]) for x in changes], key + "/" + seat)
            require(row[seat]["ActiveWindows"] == len(changes) and
                    row[seat]["ActiveSteps"] == sum(x["Steps"] for x in changes), "active duration")
            for change in changes:
                require(change["BearingBefore"] == 0, "raw azimuth")
                if mode.startswith(("Fixed", "Scan")):
                    sign = -1 if mode.endswith("Left") else 1
                    if mode.startswith("Scan") and 120 <= change["Sample"] < 360:
                        sign *= -1
                    require(change["BearingAfter"] == sign, key + " direction")
            total += len(changes)
        if pilot == "Direct" and aid in ("Off", "Decay"):
            name = f"{layout}-Direct-{view}-Pair-{switch}"
            batch = "holdout" if layout.startswith("H") else "layouts"
            ref = lookup.get((batch, name), lookup.get(("visibility", name)))
            if ref is not None:
                require(f == ref, key + " changed from archive")
                anchors += 1
    require(anchors == 76, "historical controls")
    require(sum(f["Steps"] for f in index.values()) == summary["Steps"], "search steps")
    require(sum(g["AddedFailures"] for g in summary["Groups"]) == added, "added failures")
    print(f"PASS MA-04 independent audit: {len(lookup)} archived, {len(rows)} search, "
          f"{anchors} direct matches, {total} active windows, {added} added failures")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("stages", "search", "dual", "layouts", "holdout", "visibility"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    search(args.search, *archives(args.stages, (args.dual, args.layouts, args.holdout, args.visibility)))
