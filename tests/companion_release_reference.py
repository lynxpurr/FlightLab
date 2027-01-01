"""Match the 90-window timing control to the exact archived gzip members by flight key."""
import argparse
from collections import Counter
from contextlib import ExitStack
from pathlib import Path

from companion_audit import read, require
from companion_recovery_audit import PROTOCOL, references
from companion_search_factor_trials import source_cells
from companion_search_factors import CELLS


def key(basis, cell, n):
    original, exchange = source_cells(basis["Pilot"])
    suffix = {original: "-Release-Both-Stop-Both", exchange: "-SearchReadout",
              "TQ": "-SearchReadout-TQ", "DC": "-SearchReadout-DC"}[cell]
    return basis["Key"] + suffix + ("" if n == 90 else f"-Timing-{n}")


def entries(folder, reference):
    stage, durations = ("release-reference", [90]) if reference else ("release-timing", [89, 91])
    summary = read(folder / "summary.json")
    rows = summary["Entries"]
    require(summary["Format"] == f"FLY-004/ma-04-turns-{stage}-v1" and summary["SearchLimit"] == 600 and
            summary["ReferenceWindows"] == 90 and summary["Durations"] == durations and
            all(summary[k] == v for k, v in PROTOCOL.items() if k not in ("SelectedWindows", "Delays")),
            "timing protocol")
    require(summary["Flights"] == len(rows) == 112*len(durations) and
            summary["Steps"] == sum(r["Steps"] for r in rows) and
            summary["Ends"] == Counter(r["End"] for r in rows), "timing totals")
    expected = ((b, c, n) for b in references() for c in CELLS for n in durations)
    for (basis, cell, n), entry, result in zip(expected, rows, summary["Outcomes"], strict=True):
        require(entry["Key"] == result["Key"] == key(basis, cell, n) and
                result["Windows"] == n and result["Cell"] == cell and entry["Bytes"] > 0, "timing key")
        yield basis, cell, n, entry, result


def verify(recovery, search, factors, reference):
    with ExitStack() as stack:
        def samples(folder):
            return stack.enter_context((folder / "samples.jsonl.gz").open("rb"))

        index = {}
        for folder in (recovery, search, factors):
            stream = samples(folder)
            offset = 0
            for entry in read(folder / "summary.json")["Entries"]:
                name = entry["Key"]
                require(name not in index and entry["Bytes"] > 0, "duplicate or empty archive member")
                index[name] = stream, offset, entry
                offset += entry["Bytes"]
            require(stream.seek(0, 2) == offset, "archive length")
        control = samples(reference)
        for _, _, _, entry, _ in entries(reference, True):
            stream, offset, archived = index.pop(entry["Key"])
            stream.seek(offset)
            require(entry == archived and control.read(entry["Bytes"]) == stream.read(archived["Bytes"]),
                    "90-window reference bytes " + entry["Key"])
        require(not control.read(1), "trailing timing control")
    print("PASS 112 archived 90-window references byte for byte")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("recovery", "search", "factors", "reference"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    verify(args.recovery, args.search, args.factors, args.reference)
