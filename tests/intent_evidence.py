"""Bind FLY-007 synthetic comparison tables to observer logs and endpoint readings."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_choice import frame
from intent_comparisons import check_tables, read_tables, templates
from intent_delivery import audit
from intent_design import fields, read_design
from intent_schedule import Schedule, schedule
from intent_zones import reconstruct

FORMAT = "FLY-007/synthetic-evidence-v1"


def case_name(s):
    return ".".join(str(s[k]) for k in ("Split", "Group", "View", "Rule", "Fit", "Mode", "Cell"))


def digest(value):
    return sha256(canonical(value).encode()).hexdigest()


def instruction(slot):
    code, position = slot["Cell"]
    return [int(code == "A"), int(code == "B")], (-1 if position == "L" else 1)


def example():
    """Only the 12 hand-filled histories of §12.4.7. All other records are absent."""
    dev, hold = "Dev.G3.e.ATower.101.", "Holdout.G6.k.AArch.202."
    histories = {
        dev+"Normal.AL": {12: (25, 100)},
        dev+"Normal.AR": {6: (100, 25), 12: (4, 100)},
        dev+"Normal.BL": {3: (100, 4)},
        dev+"Normal.BR": {},
        dev+"Shuffle.AL": {5: (100, 25)},
        dev+"Shuffle.AR": {8: (4, 100)},
        dev+"Silent.AL": {4: (100, 4)},
        dev+"Free.-L": {4: (100, 4)},
        hold+"Normal.AR": {9: (100, 4)},
        hold+"Shuffle.AR": {9: (4, 100)},
        hold+"Silent.BR": None,
        hold+"Free.-R": {9: (4, 100)},
    }
    raw = read_design()
    rows = []
    for planned in schedule(raw):
        s = planned["Slot"]
        name = case_name(s)
        row = dict(Slot=s, Record=None)
        rows.append(row)
        if name not in histories:
            continue
        changes = histories.pop(name)
        end, reason = (6, "Takeover") if name == dev+"Normal.BL" else (12, "Normal")
        distances = None
        if changes is not None:
            distances = []
            for t in range(end+1):
                tower, arch = changes.get(t, (100, 100))
                distances.append(dict(Step=t, Tower2=tower, Arch2=arch))
        issued, side = instruction(s)
        source = case_name(planned["Source"]) if planned["Source"] else None
        log = []
        for tick in range(0, end, 6):
            delivered = planned["Delivered"]
            log.extend([dict(Kind="Issue", Tick=tick, Cue=issued.copy()),
                        dict(Kind="Receive", Tick=tick, Source=source, Cue=delivered.copy()),
                        dict(Kind="Sample", Tick=tick, Frame=frame(delivered.copy(), side, tick))])
        row["Record"] = dict(Case=name, EndStep=end, Reason=reason, Log=log, Distances=distances)
    if histories:
        raise ValueError("hand history outside the plan")
    return dict(Format=FORMAT, DesignSHA256=sha256(raw).hexdigest(), Rows=rows)


def from_distances(slot, record):
    """Independent observer path. Scan raw endpoints without the zone or scoring functions."""
    code = slot["Cell"][0]
    goals = {"ATower": {"A": "Tower", "B": "Arch"}, "AArch": {"A": "Arch", "B": "Tower"}}
    goal = goals[slot["Rule"]].get(code)
    raw = record["Distances"]
    result = dict(Target=goal, Reason=record["Reason"], Complete=raw is not None, First=None,
                  FirstStep=None, Success=None, Arrived=None, ArrivalStep=None)
    if raw is None:
        return result
    occupied = ((t, obj) for t, p in enumerate(raw) for obj in ("Tower", "Arch") if p[obj+"2"] <= 25)
    step, first = min(occupied, default=(None, None))
    result.update(First=first, FirstStep=step)
    if goal is not None:
        arrival = next((t for t, p in enumerate(raw) if p[goal+"2"] <= 4), None)
        result.update(Success=first == goal and record["Reason"] == "Normal",
                      Arrived=arrival is not None, ArrivalStep=arrival)
    return result


def observe_case(planned, record):
    s = planned["Slot"]
    name = case_name(s)
    fields(record, ("Case", "EndStep", "Reason", "Log", "Distances"), "record")
    if record["Case"] != name:
        raise ValueError(f"{name}: mismatched record")
    intended, side = instruction(s)
    event = reconstruct(dict(Case=name, Rule=s["Rule"], Cue=intended, DeliveryTick=0,
                             EndStep=record["EndStep"], Reason=record["Reason"], Distances=record["Distances"]))
    log = record["Log"]
    ticks = range(0, event["EndStep"], 6)
    if not ticks or not isinstance(log, list) or len(log) != 3*len(ticks):
        raise ValueError(f"{name}: expected one delivery per consumed window")
    source = case_name(planned["Source"]) if planned["Source"] else None
    frames, expected_bytes = [], []
    for i, tick in enumerate(ticks):
        issue, receive, sample = log[3*i:3*i+3]
        where = f"{name} window {i} expected sent={tick} received={tick}"
        if canonical(issue) != canonical(dict(Kind="Issue", Tick=tick, Cue=intended)):
            raise ValueError(f"{where}: invalid instruction")
        expected = dict(Kind="Receive", Tick=tick, Source=source, Cue=planned["Delivered"])
        if canonical(receive) != canonical(expected):
            raise ValueError(f"{where}: invalid receipt")
        # Rebuild the permitted input without calling the frame builder used in the example.
        obs = dict(Version="FLY-007/frame-v1", Tick=tick, Cue=receive["Cue"], Self={"Bank": 0},
                   Tower={"Visible": True, "Side": side}, Arch={"Visible": True, "Side": -side})
        expected_bytes.append(canonical(obs).encode())
        if canonical(sample) != canonical(dict(Kind="Sample", Tick=tick, Frame=obs)):
            raise ValueError(f"{where}: invalid sample")
        frames.append(sample["Frame"])
    result = audit(event, frames, s["Mode"])
    delivered = planned["Delivered"]
    if (result["Samples"] != expected_bytes or canonical(result["Delivered"]) != canonical(delivered)
            or result["Planned"] != int(s["Mode"] != "Free") or type(result["Planned"]) is not int
            or result["Changed"] is not (intended != delivered)):
        raise ValueError(f"{name}: sample or delivery summary mismatch")
    result["SampleSHA256"] = [sha256(b).hexdigest() for b in result.pop("Samples")]
    direct = from_distances(s, record)
    if canonical({k: result[k] for k in direct}) != canonical(direct):
        raise ValueError(f"{name}: direct distance scan disagrees with event score")
    return result


def observe(raw, batch):
    return observe_scheduled(Schedule(raw), batch)


def observe_scheduled(plan, batch):
    fields(batch, ("Format", "DesignSHA256", "Rows"), "evidence file")
    if (batch["Format"] != FORMAT or batch["DesignSHA256"] != plan.digest
            or not isinstance(batch["Rows"], list)):
        raise ValueError("invalid synthetic evidence or design")
    remaining = plan.by_slot.copy()
    results = {}
    for row in batch["Rows"]:
        fields(row, ("Slot", "Record"), "evidence row")
        planned = remaining.pop(canonical(row["Slot"]), None)
        if planned is None:
            raise ValueError("duplicate or unexpected evidence slot")
        if row["Record"] is not None:
            results[case_name(planned["Slot"])] = observe_case(planned, row["Record"])
    if remaining:
        raise ValueError("missing evidence slots; mark absent records explicitly")
    return dict(sorted(results.items()))


def counts(rows, results):
    tasks = sum(row["Slot"]["Mode"] != "Free" for row in rows)
    free = dict(Planned=len(rows)-tasks, Tower=0, Arch=0, Unchosen=0, Missing=len(rows)-tasks)
    totals = dict(Planned=len(rows), Recorded=len(results), Absent=len(rows)-len(results), Samples=0,
                  MissingDistances=0, Tasks=tasks, Known=0, Success=0, Arrived=0, InterruptedAfterArrival=0,
                  Free=free)
    for r in results.values():
        totals["Samples"] += len(r["SampleSHA256"])
        if not r["Complete"]:
            totals["MissingDistances"] += 1
        elif r["Target"] is None:
            free[r["First"] or "Unchosen"] += 1
            free["Missing"] -= 1
        else:
            totals["Known"] += 1
            totals["Success"] += int(r["Success"])
            totals["Arrived"] += int(r["Arrived"])
            totals["InterruptedAfterArrival"] += int(r["Arrived"] and r["Reason"] != "Normal")
    return totals


def receipts(rows, results):
    """Count an observed change only when both receipts exist, regardless of distance loss."""
    groups = {}
    for row in rows:
        s = row["Slot"]
        if s["Mode"] not in ("Shuffle", "Silent"):
            continue
        key = ".".join((s["Split"], s["Rule"], s["Mode"]))
        c = groups.setdefault(key, dict(Planned=0, OnlyNormal=0, OnlyControl=0, Neither=0,
                                        Changed=0, Unchanged=0, MissingDistances=0))
        c["Planned"] += 1
        a = results.get(case_name(dict(s, Mode="Normal")))
        b = results.get(case_name(s))
        if a is None:
            c["Neither" if b is None else "OnlyControl"] += 1
        elif b is None:
            c["OnlyNormal"] += 1
        else:
            c["Changed" if a["Delivered"] != b["Delivered"] else "Unchanged"] += 1
            c["MissingDistances"] += int(not (a["Complete"] and b["Complete"]))
    return dict(sorted(groups.items()))


def ordered_rows(batch):
    return sorted(batch["Rows"], key=lambda r: case_name(r["Slot"]))


def assess(raw, batch, tables=None):
    """Derive the 16 tables or check all their references against the supplied records."""
    plan = Schedule(raw)
    results = observe_scheduled(plan, batch)
    deriving = tables is None
    if deriving:
        tables = templates(plan)
    else:
        comparisons = check_tables(plan, tables)
    for table in tables.values():
        metric = table["Metric"]
        for row in table["Rows"]:
            name = case_name(row["Slot"])
            hit = results[name][metric] if name in results else None
            if deriving:
                row["Hit"] = hit
            elif row["Hit"] is not hit:
                raise ValueError(f"evidence mismatch for {name} {metric}")
    if deriving:
        comparisons = check_tables(plan, tables)
    rows = ordered_rows(batch)
    totals = counts(rows, results)
    if comparisons["Counts"]["Unknown"] != 2*(totals["Tasks"]-totals["Known"]):
        raise ValueError("evidence and table denominators disagree")
    report = dict(Format="FLY-007/evidence-audit-v1", DesignSHA256=batch["DesignSHA256"],
                  EvidenceSHA256=digest(dict(batch, Rows=rows)), ComparisonsSHA256=digest(comparisons),
                  Counts=totals, Receipts=receipts(rows, results), Results=results)
    return report, tables, comparisons


def read(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique_keys)


def write(directory, batch, report, tables, comparisons):
    directory.mkdir(parents=True, exist_ok=False)
    folder = directory/"tables"
    folder.mkdir()
    save(batch, directory/"evidence.json")
    for name, table in tables.items():
        save(table, folder/(name+".json"))
    save(comparisons, directory/"comparisons.json")
    save(report, directory/"audit.json")


def verified_comparisons(directory, raw, reference):
    """Require the expected source, even if all the saved derivatives agree with one another."""
    batch = read(directory/"evidence.json")
    tables = read_tables(directory/"tables")
    report, _, comparisons = assess(raw, batch, tables)
    observe(raw, reference)
    if report["EvidenceSHA256"] != digest(dict(reference, Rows=ordered_rows(reference))):
        raise ValueError("evidence differs from the expected reference")
    for name, expected in (("audit.json", report), ("comparisons.json", comparisons)):
        if canonical(read(directory/name)) != canonical(expected):
            raise ValueError(f"wrong saved report: {name}")
    return batch, report, tables, comparisons


def verified_snapshot(directory, raw, reference):
    return verified_comparisons(directory, raw, reference)[:3]


def verified_inputs(directory, raw, reference):
    batch, report, _ = verified_snapshot(directory, raw, reference)
    return batch, report


def verify(directory, raw, reference):
    _, report = verified_inputs(directory, raw, reference)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, help="expected synthetic evidence instead of the hand table")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="create and check a new evidence directory")
    mode.add_argument("--tables", type=Path, help="check existing comparison inputs against the source")
    mode.add_argument("--verify", type=Path, help="check all saved files read-only against the source")
    args = parser.parse_args()
    design = read_design()
    source = read(args.source) if args.source else example()
    if args.verify:
        audit_report = verify(args.verify, design, source)
    else:
        inputs = read_tables(args.tables) if args.tables else None
        audit_report, scores, combined = assess(design, source, inputs)
        if args.write:
            write(args.write, source, audit_report, scores, combined)
            verify(args.write, design, source)
    print("PASS FLY-007 synthetic evidence consistency", audit_report["Counts"])
    print("EvidenceSHA256", audit_report["EvidenceSHA256"])
