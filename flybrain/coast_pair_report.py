"""CT-10 paired outcomes and action audit after the independent C# state replay."""
from collections import Counter
from itertools import product
import json
import math
from pathlib import Path
import statistics
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from coast_control_report import BASE, read, require, sha, state_hash

HERE = Path(__file__).resolve().parent
DOCS = HERE.parent / "docs"
FREEZE = "DF67BE080E86FEE8E5C45A054E0AF9B94A0001E7D85FF6DED94EAE12EE3D03BE"
OUTCOMES = ("Both", "B0Only", "OtherOnly", "Neither")


def checked(batch, digest):
    pin = json.loads(read(DOCS / "flybrain-coast-frozen-v1.json", FREEZE))
    spec = json.loads(read(DOCS / "flybrain-coast-signals-v1.json", pin["Plan"]))
    saved = json.loads(read(batch / "summary.json", digest))
    require(saved["Format"] == "FLY-002/coast-paired-v1" and saved["Plan"] == pin["Plan"]
            and saved["Freeze"] == FREEZE and saved["Commitment"] == pin["Commitment"]
            and saved["Worker"] == sha((HERE / "coast_locked.py").read_bytes()), "unregistered CT-10 batch")
    order = list(product(spec["Policies"], spec["Engines"], spec["Cases"],
                         range(spec["Fresh"]["Seed"], spec["Fresh"]["Seed"]+spec["Variants"])))
    rows = saved["Episodes"]
    require(len(order) == len(rows) == len(saved["Seconds"]) == spec["Episodes"]
            and len({r["Session"] for r in rows}) == len(order), "incomplete or repeated session")
    for (arm, engine, case, seed), row in zip(order, rows):
        require(row["Id"] == dict(Policy=arm, Solver=engine, Case=case, Seed=seed,
                                  Folder=f"{engine}-{arm}-{case}-{seed}"), "changed CT-10 order")
    return spec, saved


def f32(values):
    return struct.unpack("<4f", struct.pack("<4f", *values))


def actions(folder, row, states):
    arm = row["Id"]["Policy"]
    result = []
    for raw in read(folder / "wire.jsonl", row["WireHash"]).splitlines():
        msg = json.loads(raw)
        if arm in ("P", "D"):
            require(msg["arm"] == arm and msg["sequence"] == len(result)
                    and msg["session"] == row["Session"] and msg["tick"] == len(result)*6, "local clock")
            command = (0., 0., msg["applied"], 0.)
        else:
            req, reply = json.loads(msg["Request"]), json.loads(msg["Reply"])
            if req["type"] != "step":
                continue
            require(req["seq"] == len(result) == reply["seq"] and req["tick"] == reply["tick"] == len(result)*6
                    and req["episode"] == reply["episode"] == row["Session"], "protocol clock")
            command = tuple(reply["u"])
        require(len(command) == 4 and all(math.isfinite(v) and abs(v) <= 1 for v in command), "invalid command")
        result.append(command)
    lines = states.splitlines()
    ticks = row["Score"]["Termination"]["Tick"]
    require(len(lines) == ticks + 2 and len(result) == (ticks+5)//6 and ticks > 0, "action coverage")
    require(lines[0].split(b",")[19:23] == [b"pitch", b"roll", b"yaw", b"thrust"], "state columns")
    actual = [f32(command) for command in result]
    for tick, line in enumerate(lines[2:], 1):
        fields = line.split(b",", 23)
        require(int(fields[0]) == tick and f32(tuple(map(float, fields[19:23]))) == actual[(tick-1)//6],
                "actual command or application tick mismatch")
    return result, actual


def episode(batch, row, seconds):
    ident, score = row["Id"], row["Score"]
    folder = batch / ident["Folder"]
    require(seconds > 0 and math.isfinite(seconds), "invalid capture duration")
    states = read(folder / "state.csv", row["StateHash"])
    state = state_hash(states, ident["Policy"])
    read(folder / "world.jsonl", row["WorldHash"])
    commands, actual = actions(folder, row, states)
    tick = score["Termination"]["Tick"]
    item = dict(**ident, **score, SimSeconds=tick/120, CaptureSeconds=seconds, Windows=len(commands),
                Variation=sum(abs(u[2]-v[2]) for u, v in zip(actual, actual[1:])),
                Gap=score["Closest"]["Metres"] if score["Closest"] else None,
                NormalizedState=state, World=row["WorldHash"])
    return item, commands, actual


def compare(original, other):
    a, u, applied = original
    b, v, controls = other
    require(a["Policy"] == BASE and b["Policy"] != BASE and
            all(a[k] == b[k] for k in ("Solver", "Case", "Seed")), "different paired layouts")
    n = min(len(u), len(v))
    changed = [i for i in range(n) if applied[i] != controls[i]]
    first = changed[0] if changed else None
    gap = None if a["Gap"] is None or b["Gap"] is None else b["Gap"]-a["Gap"]
    outcome = ("Both" if b["Passed"] else "B0Only") if a["Passed"] else (
        "OtherOnly" if b["Passed"] else "Neither")
    return dict(Solver=b["Solver"], Case=b["Case"], Seed=b["Seed"], Policy=b["Policy"],
                Reference=a["Folder"], Other=b["Folder"], Outcome=outcome,
                SameGates=a["Gates"] == b["Gates"], GapDelta=gap, VariationDelta=b["Variation"]-a["Variation"],
                DurationDelta=b["SimSeconds"]-a["SimSeconds"], SameState=a["NormalizedState"] == b["NormalizedState"],
                SameWorld=a["World"] == b["World"], Overlap=n, DoubleDifferent=sum(x != y for x, y in zip(u, v)),
                AppliedDifferent=len(changed), FirstSequence=first, FirstApply=None if first is None else 6*first+1,
                SameActions=not changed and len(applied) == len(controls),
                LengthMismatch=len(applied) != len(controls))


def paired_stats(rows):
    counts = Counter(r["Outcome"] for r in rows)
    require(sum(counts[k] for k in OUTCOMES) == len(rows), "invalid outcome")
    gaps = [r["GapDelta"] for r in rows if r["GapDelta"] is not None]
    return dict(Pairs=len(rows), Outcomes={k: counts[k] for k in OUTCOMES},
                NetWins=counts["B0Only"]-counts["OtherOnly"], SameGates=sum(r["SameGates"] for r in rows),
                SameActions=sum(r["SameActions"] for r in rows), Exact=sum(
                    r["SameActions"] and r["SameState"] and r["SameWorld"] for r in rows),
                GapPairs=len(gaps), MinGapDelta=min(gaps, default=None), MaxGapDelta=max(gaps, default=None),
                MeanGapDelta=statistics.mean(gaps) if gaps else None,
                MeanVariationDelta=statistics.mean(r["VariationDelta"] for r in rows),
                MeanDurationDelta=statistics.mean(r["DurationDelta"] for r in rows))


def summarize(spec, episodes, pairs):
    groups = []
    for solver, arm in product(spec["Engines"], spec["Policies"]):
        rows = [r for r in episodes if r["Solver"] == solver and r["Policy"] == arm]
        paired = [r for r in pairs if r["Solver"] == solver and r["Policy"] == arm]
        require(len(rows) == 20 and len(paired) == (0 if arm == BASE else 20), "incomplete CT-10 group")
        per_case = {}
        for case in spec["Cases"]:
            subset = [r for r in rows if r["Case"] == case]
            require(len(subset) == 4, "incomplete case")
            per_case[case] = sum(r["Passed"] for r in subset)
        passed = sum(per_case.values())
        contacts = sum(r["ContactTick"] is not None for r in rows)
        meets = (passed >= spec["MinPass"] and min(per_case.values()) >= spec["MinPerCase"]
                 and contacts <= spec["MaxContact"])
        require(arm != "R" or meets, "teacher failed")
        groups.append(dict(Solver=solver, Policy=arm, Passed=passed, Contacts=contacts, Meets=meets, Cases=per_case,
                           Gates=Counter(r["Gates"] for r in rows),
                           First=Counter(r["FirstViolation"]["Reason"] for r in rows if r["FirstViolation"]),
                           MinGap=min((r["Gap"] for r in rows if r["Gap"] is not None), default=None),
                           MeanVariation=statistics.mean(r["Variation"] for r in rows),
                           SimSeconds=sum(r["SimSeconds"] for r in rows),
                           CaptureSeconds=sum(r["CaptureSeconds"] for r in rows),
                           Windows=sum(r["Windows"] for r in rows),
                           All=paired_stats(paired) if paired else None,
                           Traffic=paired_stats([p for p in paired if p["Case"] in ("S3", "S4", "S5")])
                           if paired else None))
    return groups


def tables(batch, spec, saved):
    episodes, pairs, originals = [], [], {}
    for row, seconds in zip(saved["Episodes"], saved["Seconds"], strict=True):
        if row["Id"]["Policy"] != BASE:
            continue
        result = episode(batch, row, seconds)
        item = result[0]
        originals[item["Solver"], item["Case"], item["Seed"]] = result
    for row, seconds in zip(saved["Episodes"], saved["Seconds"], strict=True):
        ident = row["Id"]
        ref = originals[ident["Solver"], ident["Case"], ident["Seed"]]
        if ident["Policy"] == BASE:
            episodes.append(ref[0])
        else:
            item = episode(batch, row, seconds)
            episodes.append(item[0])
            pairs.append(compare(ref, item))
    require(len(originals) == 40 and len(episodes) == 440 and len(pairs) == 400, "pair count")
    return episodes, pairs, summarize(spec, episodes, pairs)


def report(batch, out, digest, verify):
    require(not out.is_relative_to(HERE.parent) and not out.is_relative_to(batch), "separate external report")
    spec, saved = checked(batch, digest)
    episodes, pairs, groups = tables(batch, spec, saved)
    template = HERE / "coast_paired.html"
    manifest = dict(Source=digest, Plan=saved["Plan"], Program=sha(Path(__file__).read_bytes()),
                    Template=sha(template.read_bytes()), Files={})
    if not verify:
        out.mkdir(exist_ok=False)
    def emit(name, raw):
        path = out / name
        if verify:
            require(path.read_bytes() == raw, "changed CT-10 report " + name)
        else:
            with path.open("xb") as file:
                file.write(raw)
        if name != "manifest.json":
            manifest["Files"][name] = sha(raw)
    def encode(data):
        return json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False)
    for name, data in (("episodes", episodes), ("pairs", pairs), ("groups", groups)):
        emit(name + ".json", (encode(data)+"\n").encode("ascii"))
    payload = encode(dict(groups=groups, episodes=episodes, pairs=pairs, digest=digest)).replace("<", "\\u003c")
    emit("index.html", template.read_text(encoding="utf8").replace("__PAIRED_DATA__", payload).encode("utf8"))
    emit("manifest.json", (encode(manifest)+"\n").encode("ascii"))
    print("PASS CT-10", "report verification" if verify else "report", len(episodes), "episodes", len(pairs),
          "pairs", sha((out / "manifest.json").read_bytes()))


if __name__ == "__main__":
    action, batch, out, digest = sys.argv[1:]
    require(action in ("report", "verify-report"), "unknown CT-10 report operation")
    report(Path(batch).resolve(), Path(out).resolve(), digest, action == "verify-report")
