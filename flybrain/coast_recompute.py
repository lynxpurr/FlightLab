"""After state replay, independently regenerate every neural window on the original CPU."""
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from coast import flatten
import coast_model as model
from full import require


def recompute(brain, weights, folder, row):
    name = row["Id"]["Folder"]
    path = folder / name / "wire.jsonl"
    require(model.digest(path) == row["WireHash"], "changed neural transcript")
    brain.reset()
    count = 0
    with path.open(encoding="utf8") as stream:
        for line in stream:
            exchange = json.loads(line)
            req = json.loads(exchange["Request"])
            if req["type"] != "step":
                continue
            reply = json.loads(exchange["Reply"])
            where = f"{name} seq={count}"
            require(req["seq"] == count and req["episode"] == row["Session"], f"sequence mismatch {where}")
            values = flatten(req["obs"], req["scene"])
            stats = brain.step(values)
            raw = model.decode(stats["counts"], weights)
            require(dict(raw=raw, **stats) == reply["neural"], f"neural mismatch {where}")
            require(reply["u"] == [max(-1., min(1., x)) for x in raw], f"action mismatch {where}")
            count += 1
    require(count == (row["Score"]["Termination"]["Tick"] + 5)//6, f"incomplete {name}")
    return count


def main(candidate, folder, expected):
    file = folder / "summary.json"
    require(model.digest(file) == expected, "changed evaluation summary")
    summary = json.loads(file.read_bytes())
    sha, brain, weights = model.load(candidate)
    try:
        require(summary["ModelHash"] == sha and summary["PlanHash"] == model.PLAN_HASH,
                "candidate or experiment mismatch")
        rows = [r for r in summary["Episodes"] if r["Id"]["Policy"] == "Coast-B0"]
        require(len(rows) == 80 and len({r["Session"] for r in rows}) == 80, "incomplete neural matrix")
        total = 0
        for index, row in enumerate(rows, 1):
            total += recompute(brain, weights, folder, row)
            if index % 10 == 0:
                print(f"Recomputed {index}/{len(rows)} neural episodes, {total} windows", flush=True)
        require(model.digest(file) == expected, "changed evaluation summary")
    finally:
        brain.cpu.close()


if __name__ == "__main__":
    main(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3])
