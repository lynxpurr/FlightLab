"""Read-only MA-04 turn checks. Use after C# simulation and --verify."""
import argparse
from collections import Counter, defaultdict
from itertools import product
from pathlib import Path

from companion_audit import read, require, timeline


def check_seat(row, seat, seen, actions):
    """Include a delivered partial window here, even though it cannot confirm reunion."""
    detail, case = row[seat], row["Case"]
    end = row["Flight"]["Steps"]
    first = min(seen, default=None)
    back = min((t for t in seen if t > first and t - 6 not in seen), default=None)
    lost = min((t + 6 for t in seen if back is not None and t >= back and
                t + 6 < end and t + 6 not in seen), default=None)
    start = back if case["Seats"] in ("Both", seat + "Only") else None
    where = case["Key"] + "/" + seat
    require((detail["FirstBearing"] is None) == (first is None) and
            (detail["ReturnBearing"] is None) == (back is None), where + " bearing")
    require((detail["Reacquired"], detail["LostAgain"], detail["Trigger"], detail["ActiveSteps"]) ==
            (back, lost, start, 0 if start is None else end - start), where + " trigger")
    ticks = range(end if start is None else start, end, 6)
    require(len(actions) == len(ticks), where + " count")
    changed = None
    for tick, action in zip(ticks, actions, strict=True):
        angle = detail["FirstBearing"]
        sign = (angle > 0) - (angle < 0)
        direction = {"FirstSide": sign, "Opposite": -sign, "Level": 0}[case["Mode"]] if tick < start + 540 else 0
        steps = min(6, end - tick)
        require((action["Tick"], action["Steps"], action["Visible"], action["Direction"], action["Yaw"]) ==
                (tick, steps, tick in seen, direction, direction), where + " action")
        require(all(-1 <= action[k] <= 1 for k in ("BeforeRoll", "BeforeYaw", "Roll")), where + " limits")
        axes = action["Roll"], action["Yaw"]
        if changed is None and axes != (action["BeforeRoll"], action["BeforeYaw"]):
            changed = tick + 1
        if steps < 6:
            applied = row["Flight"]["Partial"][seat]["Applied"]
            require(axes == (applied["Roll"], applied["Yaw"]), where + " partial")
    require(changed == detail["FirstActionChange"], where + " application")
    return changed


def check_post(row, spans):
    flight, post = row["Flight"], row["Post"]
    reunion, score = flight["Events"]["Reunion"], flight["AfterReunion"]
    if reunion is None:
        require(post is None and spans is None and score is None, "post without reunion")
        return
    start, stop = reunion["Confirmed"], flight["Steps"]
    require((post["Key"], post["End"], post["From"], post["Frames"]) ==
            (row["Case"]["Key"], flight["End"], start, stop - start + 1), "post horizon")

    def frames(field):
        last = start - 2
        result = set()
        for run in spans[field]:
            a, b = run["Start"], run["Last"]
            require(last + 1 < a <= b <= stop and run["Intervals"] == b - a, field + " range")
            result.update(range(a, b + 1))
            last = b
        require(len(result) == post[field], field + " count")
        return result

    joint = frames("Joint")
    require(joint == frames("InBand") & frames("Aligned"), "joint intersection")
    first = best = None
    longest = streak = 0
    for t in range(start + 1, stop + 1):
        streak = streak + 1 if t - 1 in joint and t in joint else 0
        if streak > longest:
            longest, best = streak, t - streak
        if streak == 600 and first is None:
            first = t - 600
    require(post["LongestSteps"] == longest and score == dict(
        Start=first, Confirmed=None if first is None else first + 600, LongestStart=best,
        LongestSteps=longest, Sustained=first is not None and flight["End"] == "Complete"), "post intervals")


def check_delta(row, base, delta, changed):
    a, b = row["Flight"], base["Flight"]
    x, y = a["Events"]["Scored"], b["Events"]["Scored"]
    different = a["End"] != b["End"]
    require(row["Case"]["Basis"] == base["Case"]["Basis"] and delta == dict(
        Key=row["Case"]["Key"], Reference=base["Case"]["Key"],
        FirstChangedFrame=min((t for t in changed if t is not None), default=None),
        MissedA=base["A"]["Reacquired"] is not None and row["A"]["Reacquired"] is None,
        MissedB=base["B"]["Reacquired"] is not None and row["B"]["Reacquired"] is None,
        LostReunion=y and not x, GainedReunion=x and not y,
        AddedFailure=different and a["End"] != "Complete", RemovedFailure=different and b["End"] != "Complete",
        GapChangeM=a["MinimumM"] - b["MinimumM"], TurnChangeA=row["A"]["TurnDegrees"] - base["A"]["TurnDegrees"],
        TurnChangeB=row["B"]["TurnDegrees"] - base["B"]["TurnDegrees"]), "contrast")


def sustained(row):
    return bool((row["Flight"]["AfterReunion"] or {}).get("Sustained"))


def visibility(row, spans, seen):
    """Count local sample ticks in the first 600 successful intervals [start, confirmed)."""
    score = row["Flight"]["AfterReunion"]
    samples = {t for t in range(0, row["Flight"]["Steps"], 6) if score["Start"] <= t < score["Confirmed"]}
    require(len(samples) == 100, "maintenance horizon")
    run = next(s for s in spans["Joint"] if s["Start"] == score["Start"])
    return Counter(success=1, to_end=int(run["Last"] == row["Flight"]["Steps"]),
                   mutual=len(samples & seen["A"] & seen["B"]),
                   one=len(samples & (seen["A"] ^ seen["B"])), neither=len(samples - seen["A"] - seen["B"]))


def check_groups(groups, rows, deltas):
    grouped = defaultdict(list)
    fields = ("Block", "View", "Pilot", "Assist", "Mode", "Seats")
    for row in rows.values():
        case = row["Case"]
        basis = case["Basis"]
        layout = basis["Layout"]["Name"].removesuffix("Mirror")
        block = layout if layout in ("H01", "Shallow") else "H02-H08"
        grouped[block, basis["View"], basis["Pilot"], basis["Assist"], case["Mode"], case["Seats"]].append(row)
    require(len(groups) == len(grouped) == 220, "group count")
    for group in groups:
        members = grouped.pop(tuple(group["Key"][k] for k in fields))
        flights = [r["Flight"] for r in members]
        changes = [deltas[r["Case"]["Key"]] for r in members]
        post = [r["Post"] for r in members if r["Post"] is not None]
        pairs = defaultdict(dict)
        for r in members:
            layout = r["Case"]["Basis"]["Layout"]
            pairs[layout["Name"].removesuffix("Mirror")][layout["Mirror"]] = r
        expected = []
        for label, sides in pairs.items():
            expected.append(dict(Layout=label, Original=sides[False]["Case"]["Key"], Mirror=sides[True]["Case"]["Key"],
                                 BothReunited=all(r["Flight"]["Events"]["Scored"] for r in sides.values()),
                                 BothSustained=all(sustained(r) for r in sides.values())))
        require(group == dict(
            Key=group["Key"], Flights=len(flights), Outcomes=Counter(f["Outcome"] for f in flights),
            Reunited=sum(f["Events"]["Scored"] for f in flights), Sustained=sum(f["Together"]["Sustained"] for f in flights),
            PostSamples=len(post), ConfirmedThenStopped=sum(p["End"] != "Complete" for p in post),
            PostSustained=sum(map(sustained, members)) if post else None,
            InBandFrames=sum(p["InBand"] for p in post), AlignedFrames=sum(p["Aligned"] for p in post),
            JointFrames=sum(p["Joint"] for p in post), MinimumM=min(f["MinimumM"] for f in flights),
            MissedReturns=sum(c["MissedA"] or c["MissedB"] for c in changes),
            LostReunions=sum(c["LostReunion"] for c in changes), GainedReunions=sum(c["GainedReunion"] for c in changes),
            AddedFailures=sum(c["AddedFailure"] for c in changes), RemovedFailures=sum(c["RemovedFailure"] for c in changes),
            Pairs=expected, BothDirections=sum(p["BothSustained"] for p in expected)), str(group["Key"]))


def index(items, count):
    rows = {r["Case"]["Key"]: r for r in items}
    require(len(items) == len(rows) == count, "unique flights")
    return rows


def check_repeats(source, pilot, duration, rows):
    primary = set()
    expected = set()
    for k, control in source.items():
        c = control["Case"]
        guard = c["Layout"]["Name"].removesuffix("Mirror") in ("H01", "Shallow")
        if c["Switch"] not in ("Both", "Off") or (not guard and c["Assist"] not in ("LastSide", "FixedLeft", "FixedRight")):
            continue
        base = rows[k + "-Off-Off"]
        require(base["Case"]["Basis"] == c and base["Flight"] == control["Flight"] and
                all(base[a]["TurnDegrees"] == control[a]["TurnDegrees"] for a in "AB"), k + " search")
        expected.add(k + "-Off-Off")
        arms = [("Opposite", "Both")] if guard else product(("Level", "FirstSide", "Opposite"), ("AOnly", "BOnly", "Both"))
        expected.update(f"{k}-{mode}-{seats}" for mode, seats in arms)
        if not guard and c["Assist"] == "LastSide":
            primary.add(k)
    require(expected == rows.keys() and len(primary) == 28, "matrix arms")
    short = index(pilot["Rows"], 112)
    require(pilot["TurnWindows"] == 100 and all(short[k + "-Off-Off"] == rows[k + "-Off-Off"] for k in primary),
            "pilot controls")
    for k, suffix in product(primary, ("-Off-Off", "-Level-Both", "-FirstSide-Both", "-Opposite-Both")):
        item = short[k + suffix]
        require(item["Case"] == rows[k + suffix]["Case"], "pilot arm")
        timeline(item["Flight"])
    for trial, windows in zip(duration["Trials"], range(80, 121, 10), strict=True):
        batch = index(trial["Rows"], 28)
        require(trial["Windows"] == windows, "duration")
        for k in primary:
            key = k + "-Opposite-Both"
            require(batch[key]["Case"] == rows[key]["Case"], "duration arm")
            timeline(batch[key]["Flight"])
            if windows in (90, 100):
                require(batch[key] == (rows if windows == 90 else short)[key], "repeated trial")
        print(windows, "windows:", {p: sum(sustained(r) for r in batch.values() if r["Case"]["Basis"]["Pilot"] == p)
                                    for p in ("Teacher", "Direct")})


def audit(search, pilot, duration, matrix):
    source = read(search / "summary.json")
    short = read(pilot / "pilot.json")
    sweep = read(duration / "duration.json")
    summary = read(matrix / "summary.json")
    for file, stage in [(short, "pilot"), (sweep, "duration"), (summary, "matrix")]:
        require(file["Format"] == "FLY-004/ma-04-turns-" + stage + "-v1" and
                all(file[k] == source[k] for k in ("FrozenPlan", "FrozenCandidate")), stage)
    require((summary["Engine"], summary["Hz"], summary["WindowSteps"], summary["ShortSteps"],
             summary["SelectedWindows"], summary["Flights"]) == ("Native", 120, 6, 7200, 90, 1160), "protocol")
    rows = index(read(matrix / "flights.json"), 1160)
    check_repeats(index(read(search / "flights.json"), 780), short, sweep, rows)
    spans, deltas = (read(matrix / f"{k}.json") for k in ("spans", "contrasts"))
    require(rows.keys() == spans.keys() == deltas.keys(), "flight keys")
    results = defaultdict(Counter)
    repeated = defaultdict(Counter)
    totals = Counter()
    for (key, r), log in zip(rows.items(), read(matrix / "actions.json"), strict=True):
        case, flight = r["Case"], r["Flight"]
        basis = case["Basis"]
        require(log["Key"] == key, "action order")
        seen = timeline(flight, basis["View"] == "Blind")
        changed = [check_seat(r, a, seen[a], log[a]) for a in "AB"]
        check_post(r, spans[key])
        check_delta(r, rows[basis["Key"] + "-Off-Off"], deltas[key], changed)
        totals.update(flights=1, steps=flight["Steps"], windows=flight["Windows"], actions=len(log["A"]) + len(log["B"]),
                      partial_actions=sum(a["Steps"] < 6 for s in "AB" for a in log[s]),
                      controls=int(case["Mode"] == "Off"), added=int(deltas[key]["AddedFailure"]),
                      removed=int(deltas[key]["RemovedFailure"]))
        if (basis["Assist"] == "LastSide" and basis["Layout"]["Name"].startswith("H") and
                (case["Mode"], case["Seats"]) in (("Off", "Off"), ("Opposite", "Both"))):
            start = r["Post"]["From"]
            mutual = {t for t in seen["A"] & seen["B"] if start <= t <= flight["Steps"] - 6}
            runs = sum(t - 6 not in mutual for t in mutual)
            repeated[basis["Pilot"], case["Mode"]].update(
                flights=1, repeat_mutual=int(runs > 1), repeat_band=int(len(spans[key]["InBand"]) > 1))
        if sustained(r):
            results[basis["Assist"], basis["Pilot"], case["Mode"], case["Seats"]].update(visibility(r, spans[key], seen))
    require(totals["steps"] == summary["Steps"] and totals["controls"] == 244, "totals")
    check_groups(summary["Groups"], rows, deltas)
    for key, result in repeated.items():
        print("LastSide", *key, dict(result))
    for key, result in results.items():
        print(*key, dict(result))
    print("PASS MA-04 turns", dict(totals))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("search", "pilot", "duration", "matrix"):
        parser.add_argument(name, type=Path)
    audit(**vars(parser.parse_args()))
