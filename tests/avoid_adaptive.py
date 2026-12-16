"""Cross-check two image-only paths against the frozen G/T/Q diagnostics."""
import argparse
from collections import Counter
from decimal import Decimal
from hashlib import sha256
from itertools import product
import json
from math import ceil
from pathlib import Path

from avoid_wait_coverage import Pair, Prefix, coverage

FORMATS = {"G": "bearing-v4", "T": "timing-v5", "Q": "rate-v6"}
DRIVERS = ("Direct", "Neural")
PHASES = [Decimal(i) / 8 for i in range(-4, 4)]


def require(condition, where):
    if not condition:
        raise ValueError(f"adaptive audit mismatch: {where}")


def read(path, digest=None):
    raw = path.read_bytes()
    if digest:
        require(sha256(raw).hexdigest().upper() == digest, path)
    return json.loads(raw, parse_float=Decimal)


def decision(n, span):
    low, high = span["Low"], span["High"]
    require(low <= high, "interval order")
    above = max(low, -high) * 80 > n - 8
    inside = max(high, -low) * 80 <= n - 8
    state = "Above" if above else "BelowOrEqual" if inside else "Uncertain"
    return dict(Window=n, Shift=span, State=state, Suppressed=above)


def key(row):
    return row.get("Flight") or row["Series"]["Flight"], row["OffsetPx"], row["VerticalPx"]


def answers(batch, data, layers):
    pairs = {}
    if batch == "Q":
        require(data["LimitPxPerSecond"] == Decimal(".25"), "Q rate")
        for row in data["Grid"]:
            series = row["Series"]
            if series["Resolution"] != 256:
                continue
            k = key(row)
            require(k not in pairs and len(series["Readings"]) == 10, k)
            pairs[k] = series["Readings"], series["IfWaiting"]
    else:
        for row in data["Rows"]:
            if row["Resolution"] != 256 or row["Rule"] != "Quarter":
                continue
            k = key(row)
            require(row["Driver"] == k[0].split("-")[2] and row["Conflict"] == layers[k[0]], k)
            pair = pairs.setdefault(k, [None, None])
            index = int(row["Extend"])
            require(pair[index] is None, k)
            pair[index] = row["Decision"] if index else [row["Decision"]]
    return pairs


def audit_pair(row, expected):
    k = key(row)
    readings, last = expected
    test, control = row["Adaptive"], row["EqualTime"]
    for side in (test, control):
        require(side["Failure"] is None and side["FailedAt"] is None, k)
        n = last["Window"]
        require(23 <= n <= 32 and len(side["Shifts"]) == n - 22 and len(side["Elapsed"]) == n, k)
        require(min(side["Elapsed"]) >= 0 and side["InitialBytes"] > 0 and side["DeliveryBytes"] >= 0, k)
        series = [decision(i, span) for i, span in enumerate(side["Shifts"], 23)]
        require(series[:len(readings)] == readings[:len(series)], k)
        require(all(r["State"] == "Uncertain" for r in series[:-1]), k)
        require(series[-1] == last == side["Choice"] and (n == 32 or last["State"] != "Uncertain"), k)
        require(side["FirstUncertain"] == (23 if n > 23 else None), k)
    require(test["Shifts"] == control["Shifts"] and test["Masked"] is last["Suppressed"]
            and control["Masked"] is False, k)


def prefix(side):
    choice = side["Choice"]
    return Prefix(len(side["Elapsed"]), side["FirstUncertain"] == 23, choice["Window"], choice["State"],
                  side["Masked"], side["FailedAt"], side["Failure"])


def phase_coverage(rows, flights, layers, pilot, conflict):
    names = [f for f in flights if layers[f] is conflict and f.split("-")[2] == pilot]
    layouts = sorted({f.split("-")[0] for f in names})
    require(len(layouts) == 4, "reference layer")
    for x, y in product(PHASES, repeat=2):
        pairs = []
        for flight in names:
            row = rows[flight, x, y]
            layout, direction = flight.split("-")[:2]
            pairs.append(Pair(layout, direction, prefix(row["Adaptive"]), prefix(row["EqualTime"])))
        yield x, y, coverage(layouts, pairs)


def audit(batch, archive, old, new):
    source = read(archive / "summary.json")
    layers = {r["Name"]: r["Conflict"] for r in read(archive / "routes.json", source["RoutesHash"])["Runs"]}
    digest = sha256((archive / "summary.json").read_bytes()).hexdigest().upper()
    data, report = read(old), read(new)
    for artifact in (data, report):
        require(artifact["Format"] == source["Format"] == "FLY-003/af-04-" + FORMATS[batch]
                and artifact["SummaryHash"] == digest, batch)
    require(report["Resolution"] == 256 and report["Frequency"] > 0, batch)
    mode = "Wait" if batch == "Q" else "Drift"
    flights = [f"{batch}{i:02}-{h}-{pilot}-Full-{mode}"
               for i, h, pilot in product(range(1, 9), "RL", DRIVERS)]
    expected = set(product(flights, PHASES, PHASES))
    pairs = answers(batch, data, layers)
    rows = {key(r): r for r in report["Rows"]}
    require(set(pairs) == expected == set(rows) and len(report["Rows"]) == 2048, batch)
    for (flight, x, y), row in rows.items():
        require(row["Driver"] == flight.split("-")[2] and row["Conflict"] is layers[flight], flight)
        audit_pair(row, pairs[flight, x, y])
        other = rows[flight.replace("-Direct-", "-Neural-"), x, y]
        require(row["Adaptive"]["Shifts"] == other["Adaptive"]["Shifts"], flight)
        if x == y == 0:
            require(row["Adaptive"]["Choice"]["Window"] == {"Q07": 29, "Q08": 31}.get(flight[:3], 23), flight)
    for pilot, conflict in product(DRIVERS, (True, False)):
        group = [r["Adaptive"] for r in rows.values() if r["Driver"] == pilot and r["Conflict"] is conflict]
        delays = Counter(s["Choice"]["Window"] for s in group)
        counts = (len(group) - delays[23], sum(not decision(23, s["Shifts"][0])["Suppressed"] for s in group),
                  sum(not s["Masked"] for s in group), sum(s["Choice"]["State"] == "Uncertain" for s in group))
        target = (0, 512, 512, 0) if conflict else {"G": (0, 0, 0, 0), "T": (4, 4, 0, 0),
                                                   "Q": (256, 256, 2, 2)}[batch]
        require(len(group) == 512 and counts == target, (batch, pilot, conflict, counts))
        phases = list(phase_coverage(rows, flights, layers, pilot, conflict))
        origin, = [r for x, y, r in phases if x == y == 0]
        require(all(r["reached"] == r["valid"] == 8 and not r["early"] for _, _, r in phases), "prefix")
        print(batch, pilot, "conflict" if conflict else "clear", counts, dict(sorted(delays.items())),
              "origin", origin, "phase labels", dict(Counter(r["label"] for _, _, r in phases)))
    return report


def costs(reports):
    for path, late in product(("Adaptive", "EqualTime"), (False, True)):
        windows, sizes, totals = [], set(), []
        for report in reports:
            scale = 1e6 / report["Frequency"]
            for row in report["Rows"]:
                side = row[path]
                if late and side["Choice"]["Window"] != 32:
                    continue
                sizes.add((side["InitialBytes"], side["DeliveryBytes"]))
                windows.extend(t * scale for t in side["Elapsed"])
                totals.append(sum(side["Elapsed"]) * scale)
        if windows:
            windows.sort()
            print(path, "W32" if late else "all", len(totals), len(windows), "us mean/p95/max",
                  *(round(v, 3) for v in (sum(windows)/len(windows), windows[ceil(.95*len(windows))-1],
                                        windows[-1])), "mean sum us", round(sum(totals)/len(totals), 3),
                  "init/delivery bytes", sorted(sizes))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for batch in FORMATS:
        parser.add_argument("--" + batch, type=Path, nargs=3, required=True, metavar=("ARCHIVE", "OLD", "NEW"))
    args = parser.parse_args()
    results = [audit(batch, *getattr(args, batch)) for batch in FORMATS]
    costs(results)
    print("PASS adaptive: 6144 paired histories across G/T/Q")
