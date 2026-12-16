"""Recheck the 80 fixed waits and print per-window losses. No network or new flights."""
import argparse
from hashlib import sha256
from itertools import product
import json
from pathlib import Path

from avoid_rate_audit import CONFLICT, PROTOCOL, common, read_flight, require


def audit(source, folder):
    data = (source / "summary.json").read_bytes()
    index = json.loads(data)
    runs = {r["Name"]: r for r in index["Runs"]}
    sessions = {r["Session"] for r in runs.values()}
    batch = json.loads((folder / "summary.json").read_bytes())
    require(index["Format"] == PROTOCOL and batch["Format"] == "FLY-003/af-04-wait-cost-dev" and
            batch["SourceHash"] == sha256(data).hexdigest().upper() and len(sessions) == 768 and
            batch["Registration"] == "37F791A5FA9E50B2F19A57219702BDAB8CF88BCF18F0D4EA8DECA1CAD090EC9B",
            "wait-cost sources")
    names = [f"{layout}-{direction}-Direct-Full-Wait"
             for layout, direction in product(sorted(CONFLICT), ("R", "L"))]
    endpoints = {}
    for name in names:
        for suffix in ("", "23"):
            endpoints[name + suffix] = read_flight(source, runs[name + suffix], "Wait" + suffix, "Direct", "Full")
    rows = batch["Rows"]
    require(len(rows) == len(names) * 10, "fixed wait count")
    last = {}
    reversals = 0
    for i, (n, name) in enumerate(product(range(23, 33), names)):
        row = rows[i]
        run = row["Run"]
        require(row["Window"] == n and run["Name"] == name and run["Session"] not in sessions,
                f"fixed wait identity {n} {name}")
        sessions.add(run["Session"])
        flight = read_flight(folder / f"W{n}", run, "Wait", "Direct", "Full", wait_window=n)
        early, late = endpoints[name + "23"], endpoints[name]
        require(flight.pulses[:n] == late.pulses[:n] and flight.actions[:n] == late.actions[:n] and
                flight.positions[:6*n+1] == late.positions[:6*n+1], f"fixed wait prefix {n} {name}")
        if n in (23, 32):
            endpoint = early if n == 23 else late
            require(flight.world == endpoint.world and flight.pulses == endpoint.pulses and
                    flight.actions == endpoint.actions, f"endpoint {n} {name}")
        common(flight, early, row["Vs23"])
        delta = last[name] - flight.gap if name in last else None
        require(row["LossVsPreviousM"] == delta and row["LossVs23M"] == early.gap - flight.gap and
                row["RecoveredStep"] == flight.recovered, f"fixed wait results {n} {name}")
        last[name] = flight.gap
        reversals += int(delta is not None and delta < 0)
        print(n, name, flight.end, flight.gap, row["LossVs23M"], delta, flight.recovered)
    print(f"PASS fixed wait audit: {len(rows)} flights, {len(endpoints)} endpoints, "
          f"{reversals} adjacent gains in {len(rows)-len(names)} comparisons")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="verified v6 archive")
    parser.add_argument("folder", type=Path, help="fixed wait archive")
    args = parser.parse_args()
    audit(args.source, args.folder)
