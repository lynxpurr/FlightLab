"""Independent, read-only AF-04 v6 cross-check. Run after C# replay and recompute."""
import argparse
from base64 import b64decode
from dataclasses import dataclass
from functools import lru_cache
from hashlib import sha256
from itertools import product
import json
from math import ceil, floor, hypot, isclose, sqrt
from pathlib import Path
from struct import pack, unpack

PROTOCOL = "FLY-003/af-04-rate-v6"
REGISTRATION = "959FF4B9B98E704034664C7A42406EFF65A02EB08D5FE968D6CAD2ABA85A164B"
MODES = ("Original", "Wide", "Return", "Wait", "Drift", "Wait23", "Early", "Rate")
BASE = {"Wide": "Original", "Return": "Wide", "Wait": "Return", "Drift": "Wait",
        "Wait23": "Return", "Early": "Wait23", "Rate": "Wait23"}
CONTRASTS = {"Drift": ("Return",), "Early": ("Return", "Drift"), "Rate": ("Return", "Drift", "Early")}
DRIVERS = ("Direct", "Neural")
VIEWS = ("Blind", "Image", "Full")
LAYOUTS = tuple(f"Q{i:02}" for i in range(1, 9))
CONFLICT = {"Q01", "Q02", "Q05", "Q06"}


def require(test, where):
    if not test:
        raise ValueError(f"v6 audit mismatch: {where}")


def verified(path, expected):
    data = path.read_bytes()
    require(sha256(data).hexdigest().upper() == expected, path)
    return data


@lru_cache(maxsize=4096)
def bounds(width, height, gray, resolution=256):
    """Intersect allowed edge-radius ranges on boxes, without horizontal pruning."""
    pixels = []
    for y, x in product(range(-1, height + 1), range(-1, width + 1)):
        level = gray[y * width + x] if 0 <= y < height and 0 <= x < width else 0
        pixels.append((level, x + .5, y + .5))
    pixels.sort(reverse=True)
    if not pixels[0][0]:
        return None
    boxes = [(0, width, 0, height)]
    low, high = width, 0
    while boxes:
        l, r, t, b = boxes.pop()
        small, large = .5, float("inf")
        for level, x, y in pixels:
            if level:
                near = hypot(max(0, l - x, x - r), max(0, t - y, y - b))
                small = max(small, near + (level - .5) / 255)
            if level != 255:
                far = hypot(max(abs(l - x), abs(r - x)), max(abs(t - y), abs(b - y)))
                large = min(large, far + (level + .5) / 255)
            if small > large + 1e-10:
                break
        else:
            if max(r - l, b - t) <= 1 / resolution:
                low, high = min(low, l), max(high, r)
            else:
                u, v = (l + r) / 2, (t + b) / 2
                boxes.extend((a, c, d, e) for a, c in ((l, u), (u, r)) for d, e in ((t, v), (v, b)))
    return None if high < low else (low, high)


def infer(frames, full, window=23, resolution=256):
    """Use only the delivered prefix. Defaults reproduce registered Rate."""
    require(23 <= window <= 32 and resolution in (128, 256, 512, 1024, 2048), "window or resolution")
    unavailable = dict(Window=window, Shift=None, State="Unavailable", Suppressed=False)
    if not full:
        return unavailable
    sums = [0.0, 0.0]
    for i in range(window):
        require(frames[i]["Tick"] == i * 6, "exposure clock")
        for side in ("Left", "Right"):
            eye = frames[i][side]
            if not eye:
                return unavailable
            x, y, w, h = (eye[k] for k in ("X", "Y", "Width", "Height"))
            if not (1 <= w <= 3 and 1 <= h <= 3 and 0 < x < 96 - w and 0 < y < 64 - h):
                return unavailable
            gray = b64decode(eye["Gray"], validate=True)
            require(len(gray) == w * h, "crop length")
            edges = bounds(w, h, gray, resolution)
            if edges is None:
                return unavailable
            for j in range(2):
                if i < 8:
                    sums[j] -= x + edges[1 - j]
                elif i >= window - 8:
                    sums[j] += x + edges[j]
    low, high = (s / 16 for s in sums)
    limit = (window - 8) / 80
    above = max(low, -high) > limit
    state = "Above" if above else "Uncertain" if max(-low, high) > limit else "BelowOrEqual"
    return dict(Window=window, Shift=dict(Low=low, High=high), State=state, Suppressed=above)


def single(x):
    # System.Text.Json writes shortest round-trippable single-precision coordinates.
    return unpack("<f", pack("<f", x))[0]


def recovery(inside, nearest):
    # Count backwards from each possible final applied step. The first step
    # inside the run must follow both the minimum gap and a complete window boundary.
    streak = 0
    for i in range(nearest + 1, len(inside)):
        streak = streak + 1 if inside[i] else 0
        if i % 6 == 0 and streak >= 120:
            return i
    return None


@dataclass
class Flight:
    name: str
    end: str
    gap: float
    world: bytes
    positions: list
    actions: list
    pulses: list
    costs: list
    speed: float
    recovered: int | None
    decision: dict | None


def check_fixed_wait(name, bearings, pulses, release):
    require(23 <= release <= 32 and len(bearings) == len(pulses), f"fixed wait length {name}")
    for i, (sample, pulse) in enumerate(zip(bearings, pulses)):
        waiting = i < release
        require(sample["Tick"] == 6 * i and sample["Waiting"] is waiting and
                sample["Suppressed"] is waiting and (not waiting or pulse[:4] == [0] * 4),
                f"fixed wait clock {name} W{release} tick {6 * i}")


def read_flight(folder, run, mode, driver, view, *, wait_window=32):
    name = run["Name"]
    data = verified(folder / (name + ".jsonl"), run["Hash"])
    world = sha256()
    positions, actions, pulses, costs, inside = [], [], [], [], []
    frames, bearings = [], []
    effort = peak = 0
    gap = float("inf")
    nearest = None
    speed = None
    differences = 0
    for line in data.splitlines():
        row = json.loads(line)
        if "Request" in row:
            n = len(actions)
            request = row["Request"]
            require(request["Tick"] == 6 * n == len(positions) - 1 and request["Window"] == n and
                    request["Session"] == run["Session"] and row["Captured"]["Tick"] == 6 * n and
                    (row["Delivered"]["Tick"] == 6 * (n - 1) if n else row["Delivered"] is None), name)
            actions.append(row["Applied"])
            pulses.append(row["Pulses"])
            frames.append(row["Captured"])
            brain = row["Brain"]
            require((brain is not None) == (driver == "Neural"), name)
            differences += int(brain is not None and brain["Counts"] != pulses[-1])
        elif "Aircraft" in row:
            world.update(line)
            plane = row["Aircraft"]
            step = len(positions)
            require(step == plane["Tick"] and (not step or plane["Applied"] == actions[(step - 1) // 6]), name)
            p = plane["Position"]
            positions.append((p["X"], p["Y"], p["Z"]))
            v = plane["Velocity"]
            x, z = single(v["X"]), single(v["Z"])
            if not step:
                require(positions[0] == (0, 600, 0), name)
                vx, vz = x, z
                length = hypot(x, z)
            else:
                if row["Gap"]["Metres"] < gap:
                    gap, nearest = row["Gap"]["Metres"], step
                a = plane["Applied"]
                effort += abs(single(a["Roll"])) + abs(single(a["Yaw"]))
            speed = abs((vx * z - vz * x) / length)
            offset = abs((vx * single(p["Z"]) - vz * single(p["X"])) / length)
            peak = max(peak, offset)
            costs.append((peak, effort / 120))
            inside.append(offset <= 10 and speed <= 1)
        elif "Waiting" in row:
            bearings.append(row)
        else:
            require("Compass" in row, name)
    end = plane["End"]
    require(len(positions) - 1 == run["Steps"] <= 2880 and
            len(actions) == run["Windows"] == (run["Steps"] + 5) // 6 and
            end == run["End"] and end in ("Complete", "Contact", "Boundary") and
            (end != "Complete" or run["Steps"] == 2880) and differences == run["CountDifferences"] and
            (gap, nearest) == (run["MinimumM"], run["ClosestStep"]), name)
    decision = None
    if mode in ("Wait", "Wait23"):
        check_fixed_wait(name, bearings, pulses, 23 if mode == "Wait23" else wait_window)
    elif mode == "Rate":
        require(len(bearings) == len(actions), name)
        if len(actions) > 23:
            decision = infer(frames, view == "Full")
        for i, sample in enumerate(bearings):
            require(sample["Tick"] == 6 * i and sample["Waiting"] == (i < 23) and
                    sample.get("Rate") == (decision if i >= 23 else None) and
                    sample["Suppressed"] == (i < 23 or decision["Suppressed"]) and
                    (not sample["Suppressed"] or pulses[i][:4] == [0] * 4), name)
    recovered = recovery(inside, nearest) if end == "Complete" else None
    return Flight(name, end, gap, world.digest(), positions, actions, pulses, costs, speed, recovered, decision)


def comparison(a, b):
    def first(x, y, scale, delay):
        return next((i * scale + delay for i, (u, v) in enumerate(zip(x, y)) if u != v), None)

    return dict(Test=a.name, Control=b.name, LastCommonStep=min(len(a.positions), len(b.positions)) - 1,
                FirstPulse=first(a.pulses, b.pulses, 6, 0), FirstAction=first(a.actions, b.actions, 6, 1),
                FirstPosition=first(a.positions, b.positions, 1, 0), MinimumChangeM=a.gap - b.gap,
                SameWorld=a.world == b.world)


def cost(actual, expected, where):
    for value, key in zip(actual, ("PeakM", "Effort")):
        require(isclose(value, expected[key], abs_tol=1e-9, rel_tol=1e-12), where)


def common(a, b, saved):
    through = min(len(a.costs), len(b.costs)) - 1
    require(saved["Control"] == b.name and saved["Step"] == through, a.name)
    cost(a.costs[through], saved["Current"], a.name)
    cost(b.costs[through], saved["Baseline"], b.name)


def result(flight, reference, row):
    conflict = reference.end == "Contact"
    complete = flight.end == "Complete"
    peak, effort = flight.costs[-1]
    change = flight.gap - reference.gap
    excess = None
    if complete and not conflict:
        excess = effort > 0 and (peak > 14 or flight.speed > 1 or change < -5)
    cost((peak, effort), row["Actual"], flight.name)
    require(row["Name"] == flight.name and row["Conflict"] == conflict and
            row["ReferenceM"] == reference.gap and row["MinimumChangeM"] == change and
            row["RecoveredStep"] == flight.recovered and row["ExcessTurn"] == excess and
            (isclose(flight.speed, row["FinalSpeedMps"], abs_tol=1e-9) if complete
             else row["FinalSpeedMps"] is None), flight.name)
    passed = complete and (flight.recovered is not None if conflict else not excess)
    return dict(End=flight.end, MinimumM=flight.gap, Pass=passed)


def score(directions):
    """Use sets of passing layouts, independent of the collector's pair counters."""
    require(len(directions) == 16 and {(r["Layout"], r["Heading"], r["Conflict"]) for r in directions} ==
            {(l, h, l in CONFLICT) for l, h in product(LAYOUTS, (15, -15))}, "direction matrix")
    comparisons = []
    for conflict in (True, False):
        layer = [r for r in directions if r["Conflict"] == conflict]
        layouts = {r["Layout"] for r in layer}

        def both(mode, passing):
            return layouts - {r["Layout"] for r in layer if not passing(r[mode])}

        def complete(t):
            return t["End"] == "Complete"

        for mode in ("Drift", "Early", "Return", "Wait23"):
            a, b = (both(m, lambda t: t["Pass"]) for m in (mode, "Rate"))
            ca, cb = (both(m, complete) for m in (mode, "Rate"))
            failures = sum(not complete(r["Rate"]) and r["Rate"]["End"] != r[mode]["End"] for r in layer)
            benefit = a <= b if conflict or mode == "Drift" else len(b) - len(a) >= (1 if mode == "Early" else 2)
            meets = benefit and len(b) >= 3 and ca <= cb and not failures
            comparisons.append(dict(Conflict=conflict, Control=mode, ControlComplete=len(ca), RateComplete=len(cb),
                                    ControlPass=len(a), RatePass=len(b), Gained=len(b - a), Lost=len(a - b),
                                    LostCompletions=len(ca - cb), AddedFailures=failures, MeetsTarget=meets))
    hazards = [r for r in directions if r["Conflict"]]
    improved = CONFLICT - {r["Layout"] for r in hazards if r["Rate"]["End"] != "Complete" or
                           r["Drift"]["End"] != "Complete" or r["Rate"]["MinimumM"] - r["Drift"]["MinimumM"] < 2}

    def loss(mode, tolerance=0):
        return sum(r["Rate"]["MinimumM"] - r[mode]["MinimumM"] < -tolerance for r in hazards)

    clearance = len(improved) >= 3 and not (loss("Drift") or loss("Early") or loss("Wait23") or loss("Return", 12))
    decided = [r for r in directions if r["Decision"]]
    states = [r["Decision"]["State"] for r in decided]
    return dict(Pairs=comparisons, ImprovedGroups=len(improved), DriftLosses=loss("Drift"),
                EarlyLosses=loss("Early"), Wait23Losses=loss("Wait23"), ReturnLossesOver12M=loss("Return", 12),
                ConflictSuppressed=sum(r["Conflict"] and r["Decision"]["Suppressed"] for r in decided),
                ClearOpened=sum(not r["Conflict"] and not r["Decision"]["Suppressed"] for r in decided),
                ClearExcessTurns=sum(r["ExcessTurn"] is True for r in directions),
                Uncertain=states.count("Uncertain"), Unavailable=states.count("Unavailable"), NoDecision=16 - len(decided),
                ClearancePass=clearance, MeetsTarget=clearance and all(c["MeetsTarget"] for c in comparisons))


def registered_case(layout, sign, mode, driver, view):
    block, offset = divmod(LAYOUTS.index(layout), 4)
    forward = (565, 665)[block]
    right = (-12, 12, -19, 19)[offset] - .35 * forward
    geometry = dict(Name=layout, Right=round(right, 2), Forward=forward, Drift=35, Speed=0, Radius=8)
    case = dict(Layout=geometry, Heading=15 if sign == "R" else -15, Driver=driver, View=view)
    if mode != "Original":
        case["Variant"] = "Wide"
    if mode not in ("Original", "Wide"):
        case["Assisted"] = True
    if mode in ("Wait", "Wait23", "Drift", "Early", "Rate"):
        case["Bearing"] = mode
    return case


def verify_series(row):
    values = row["Readings"]
    require(len(values) == 10, "series length")
    available = True
    for n, reading in enumerate(values, 23):
        shift = reading["Shift"]
        if shift is None:
            available = False
            state = "Unavailable"
        else:
            low, high = shift["Low"], shift["High"]
            require(available and low <= high, "invalid interval or recovered missing eye")
            if low * 80 > n - 8 or high * 80 < 8 - n:
                state = "Above"
            elif low * 80 >= 8 - n and high * 80 <= n - 8:
                state = "BelowOrEqual"
            else:
                state = "Uncertain"
        require(reading["Window"] == n and reading["State"] == state and
                reading["Suppressed"] == (state == "Above"), "grid comparison")
    choice = next((r for r in values if r["State"] != "Uncertain"), values[-1])
    require(choice == row["IfWaiting"], "grid first decision")


def redraw(frame, side):
    """Check exact 8-bit crops before testing a reflection of the measurements."""
    cx, cy, radius = frame[side + "X"], frame["Y"], frame["Radius"]
    pixels = {}
    for y in range(max(0, floor(cy - radius - 1)), min(64, ceil(cy + radius + 1))):
        for x in range(max(0, floor(cx - radius - 1)), min(96, ceil(cx + radius + 1))):
            u, v = x + .5 - cx, y + .5 - cy
            value = round(255 * min(1, max(0, radius + .5 - sqrt(u * u + v * v))))
            if value:
                pixels[x, y] = value
    crop = frame["Image"][side]
    if not pixels:
        require(crop is None, "empty raster")
        return pixels
    xs, ys = zip(*pixels)
    x, y = min(xs), min(ys)
    w, h = max(xs) - x + 1, max(ys) - y + 1
    gray = bytes(pixels.get((x + i, y + j), 0) for j in range(h) for i in range(w))
    require(crop is not None and (crop["X"], crop["Y"], crop["Width"], crop["Height"]) ==
            (x, y, w, h) and b64decode(crop["Gray"], validate=True) == gray, "re-rendered crop")
    return pixels


def refine_deadline(images, choice):
    """Post-hoc numerical check only. Never replace the recorded fallback."""
    require(choice["Window"] == 32 and choice["State"] == "Uncertain" and
            infer(images, True, 32, 512) == choice, "deadline control")
    coarse = choice["Shift"]
    fine = []
    for level in (1024, 2048):
        reading = infer(images, True, 32, level)
        span = reading["Shift"]
        require(span is not None and coarse["Low"] <= span["Low"] <= span["High"] <= coarse["High"],
                "deadline refinement")
        fine.append((level, reading["State"], span["Low"], span["High"]))
        coarse = span
    return fine


def check_mirrors(path, source, grid):
    evidence = json.loads(path.with_name("rate-crops.json").read_bytes())
    require(evidence["Format"] == PROTOCOL and evidence["SummaryHash"] == source and
            evidence["GridHash"] == sha256(path.read_bytes()).hexdigest().upper(), "raster source")
    rasters = {(r["Flight"], r["OffsetPx"], r["VerticalPx"]): r["Frames"] for r in evidence["Rasters"]}
    require(len(rasters) == len(evidence["Rasters"]) and
            set(rasters) == {(name, x, y) for (name, _), x, y in grid}, "raster keys")
    changed = differences = flips = 0
    for (name, x, y), frames in rasters.items():
        if "-R-" not in name:
            continue
        mirror = name.replace("-R-", "-L-")
        other = rasters[mirror, x, y]
        require(len(frames) == len(other) == 32, "raster length")
        first = None
        for i, (a, b) in enumerate(zip(frames, other)):
            require(a["Image"]["Tick"] == b["Image"]["Tick"] == 6 * i, "raster clock")
            for eye, opposite in (("Left", "Right"), ("Right", "Left")):
                original = redraw(a, eye)
                reflected = {(95-u, v): k for (u, v), k in redraw(b, opposite).items()}
                if original != reflected:
                    if first is None:
                        first = i
                    for pixel in sorted(original.keys() | reflected.keys()):
                        values = original.get(pixel, 0), reflected.get(pixel, 0)
                        if values[0] != values[1]:
                            print("Mirror byte difference", name, x, y, 6*i, eye, pixel, values)
                            changed += 1
        for level in (128, 256, 512):
            series = grid[(name, level), x, y], grid[(mirror, level), x, y]
            for n, (a, b) in enumerate(zip(series[0]["Readings"], series[1]["Readings"]), 23):
                left, right = a["Shift"], b["Shift"]
                exact = (left is None and right is None or left is not None and right is not None and
                         left["Low"] == -right["High"] and left["High"] == -right["Low"])
                if first is None or first >= n:
                    require(exact and a["State"] == b["State"], "identical reflected crops")
                else:
                    # At a quantizer boundary, mirrored floating-point coordinates
                    # may yield distinct bytes. Invert both actual rasters separately.
                    for history, saved in ((frames, a), (other, b)):
                        images = [f["Image"] for f in history]
                        require(infer(images, True, n, level) == saved, "independent mirror inversion")
                    differences += int(not exact)
                    flips += int(a["State"] != b["State"])
            if level == 512:
                for flight, history, saved in ((name, frames, series[0]), (mirror, other, series[1])):
                    choice = saved["IfWaiting"]
                    if choice["State"] == "Uncertain":
                        fine = refine_deadline([f["Image"] for f in history], choice)
                        print("Post-hoc refinement", flight, x, y, fine)
    print(f"Mirror audit: {changed} unequal bytes, {differences} unequal interval pairs, {flips} state changes")


def verify_refinements(grid):
    # Compare every delivered window, including readings after the first decision.
    for ((name, level), x, y), row in grid.items():
        if level == 128:
            continue
        coarse = grid[(name, level // 2), x, y]["Readings"]
        for outer, inner in zip(coarse, row["Readings"], strict=True):
            a, b = outer["Shift"], inner["Shift"]
            nested = (a is None and b is None or a is not None and b is not None and
                      a["Low"] <= b["Low"] <= b["High"] <= a["High"])
            require(nested, f"grid refinement {name} ({x}, {y}) 1/{level} window {inner['Window']}")


def check_grid(path, source, controls):
    report = json.loads(path.read_bytes())
    require(report["Format"] == PROTOCOL and report["SummaryHash"] == source and
            report["LimitPxPerSecond"] == .25, "grid source")
    baseline = {(r["Flight"], r["Resolution"]): r for r in controls}
    phases = {i / 8 for i in range(-4, 4)}
    grid = {}
    for entry in report["Grid"]:
        row = entry["Series"]
        key = row["Flight"], row["Resolution"]
        x, y = entry["OffsetPx"], entry["VerticalPx"]
        require(key in baseline and x in phases and y in phases and
                (key, x, y) not in grid, "grid key")
        verify_series(row)
        if x == y == 0:
            require(row == baseline[key], "grid origin")
        grid[key, x, y] = row
    require(len(grid) == len(baseline) * 64, "incomplete grid")
    verify_refinements(grid)
    check_mirrors(path, source, grid)
    print(f"PASS v6 phase grid: {len(grid)} histories, {10 * len(grid)} decisions")
    print("Driver  Layout Resolution  N  Uncertain23  Delayed  DeadlineUncertain  Suppressed  Missing")
    for driver, layout, level in product(DRIVERS, LAYOUTS, (128, 256, 512)):
        rows = [r for ((name, res), _, _), r in grid.items()
                if name.startswith(layout + "-") and driver in name and level == res]
        decisions = [r["IfWaiting"] for r in rows]
        print(driver, layout, level, len(rows),
              sum(r["Readings"][0]["State"] == "Uncertain" for r in rows),
              sum(d["Window"] > 23 for d in decisions), sum(d["State"] == "Uncertain" for d in decisions),
              sum(d["Suppressed"] for d in decisions), sum(d["State"] == "Unavailable" for d in decisions))


def check_windows(folder, index, path, grid_path):
    report = json.loads(path.read_bytes())
    require(report["Format"] == PROTOCOL and report["LimitPxPerSecond"] == .25 and
            report["SummaryHash"] == sha256((folder / "summary.json").read_bytes()).hexdigest().upper(),
            "window source")
    runs = {r["Name"]: r for r in index["Runs"]}
    expected = []
    for layout, sign, driver in product(LAYOUTS, ("R", "L"), DRIVERS):
        name = f"{layout}-{sign}-{driver}-Full-Wait"
        records = verified(folder / (name + ".jsonl"), runs[name]["Hash"])
        frames = []
        for line in records.splitlines():
            row = json.loads(line)
            if "Request" in row:
                frames.append(row["Captured"])
                if len(frames) == 32:
                    break
        require(len(frames) == 32, name)
        for resolution in (128, 256, 512):
            series = [infer(frames, True, n, resolution) for n in range(23, 33)]
            choice = next((r for r in series if r["State"] != "Uncertain"), series[-1])
            expected.append(dict(Flight=name, Resolution=resolution, Readings=series, IfWaiting=choice))
    require(report["Rows"] == expected, "waiting windows")
    print(f"PASS v6 waiting controls: {len(expected)} histories, {10 * len(expected)} readings")
    if grid_path:
        check_grid(grid_path, report["SummaryHash"], expected)


def audit(folder, windows=None, grid_path=None):
    index = json.loads((folder / "summary.json").read_bytes())
    plan = json.loads(verified(folder / "plan.json", index["PlanHash"]))
    routes = json.loads(verified(folder / "routes.json", index["RoutesHash"]))
    pairs = json.loads(verified(folder / "pairs.json", index["PairsHash"]))
    require(index["Format"] == plan["Format"] == PROTOCOL and index["Neural"] and
            plan["Encoding"].endswith(REGISTRATION) and plan["Solver"] == "Native" and
            plan["Candidate"] == "6048CE74FCF806D25F2F8E9356478652D714CB9F2CBE37CEA9561920C3AA8DD8" and
            plan["SourcePlan"] == "098BE802FC4484059D110C78AE5A26ADE1E8E584000EEAD101C4761221D32974" and
            plan["Camera"] == dict(Width=96, Height=64, Focal=48, BaselineM=2, Period=6, Delay=6, Search=5, HalfPatch=3) and
            (plan["Hz"], plan["WindowSteps"], plan["Steps"], plan["AircraftRadius"]) == (120, 6, 2880, 6), "plan")
    require(len(index["Runs"]) == len(routes["Runs"]) == len(plan["Cases"]) == 768 and
            len({r["Session"] for r in index["Runs"]}) == 768, "inventory")
    comparisons = []
    directions = []
    extras = {k: iter(routes[k]) for k in ("DriftVsReturn", "EarlyContrasts", "RateContrasts")}
    i = common_count = 0
    for layout, sign in product(LAYOUTS, ("R", "L")):
        block = {}
        main = dict(Layout=layout, Heading=15 if sign == "R" else -15, Conflict=layout in CONFLICT)
        for mode, driver, view in product(MODES, DRIVERS, VIEWS):
            run, row, case = index["Runs"][i], routes["Runs"][i], plan["Cases"][i]
            name = f"{layout}-{sign}-{driver}-{view}" + ("" if mode == "Original" else "-" + mode)
            require(run["Name"] == name and case == registered_case(layout, sign, mode, driver, view), name)
            i += 1
            f = read_flight(folder, run, mode, driver, view)
            block[mode, driver, view] = f
            ref = block["Original", "Direct", "Blind"]
            require(ref.end == ("Contact" if main["Conflict"] else "Complete"), ref.name)
            trial = result(f, ref, row)
            if view == "Blind":
                require(f.world == ref.world, name)
            else:
                comparisons.append(comparison(f, block[mode, driver, "Blind"]))
                if view == "Full":
                    comparisons.append(comparison(f, block[mode, driver, "Image"]))
            if mode in BASE:
                base = block[BASE[mode], driver, view]
                pair = comparison(f, base)
                comparisons.append(pair)
                common(f, base, row["Comparison"])
                common_count += 1
                if mode in CONTRASTS:
                    tick = 192 if mode == "Drift" else 138
                    require((pair["FirstPulse"] is None or pair["FirstPulse"] >= tick) and
                            (pair["FirstAction"] is None or pair["FirstAction"] > tick) and
                            (view == "Full" or (pair["SameWorld"] and pair["FirstPulse"] is None and
                                                pair["FirstAction"] is None)), name)
                    key = "DriftVsReturn" if mode == "Drift" else mode + "Contrasts"
                    for other in CONTRASTS[mode]:
                        control = block[other, driver, view]
                        comparisons.append(comparison(f, control))
                        extra = next(extras[key], None)
                        require(extra is not None, name)
                        common(f, control, extra)
                        common_count += 1
            if driver == "Neural":
                comparisons.append(comparison(f, block[mode, "Direct", view]))
                if view == "Full" and mode in ("Rate", "Early", "Wait23", "Drift", "Return"):
                    main[mode] = trial
                    if mode == "Rate":
                        main.update(Decision=f.decision, ExcessTurn=row["ExcessTurn"])
        directions.append(main)
    require(all(next(v, None) is None for v in extras.values()), "extra costs")
    require(comparisons == pairs, "pulse, action, position or trajectory pairs")
    require(directions == routes["Directions"], "direction details")
    require(score(directions) == routes["Scores"] == index["Rate"], "score")
    if windows:
        check_windows(folder, index, windows, grid_path)
    print(f"PASS v6 audit: {i} flights, {len(pairs)} pairs, {common_count} common costs, 16 directions, 8 contrasts")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--windows", type=Path, help="also verify rate-windows.json")
    parser.add_argument("--grid", type=Path, help="with --windows, check rate-grid.json and print layout totals")
    args = parser.parse_args()
    if args.grid and not args.windows:
        parser.error("--grid requires --windows")
    audit(args.folder, args.windows, args.grid)
