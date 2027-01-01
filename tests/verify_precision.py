"""Independently check the two AF-04 reports and rerender every stereo fit."""
import argparse
import base64
from collections import defaultdict
import json
import math
from pathlib import Path
from statistics import mean


def key(row):
    return tuple(row[name] for name in ("Flight", "Window", "OffsetPx", "VerticalPx"))


def index(rows):
    by_key = {key(w): w for w in rows}
    assert len(rows) == len(by_key) == 34816, "missing or duplicate windows"
    return by_key


def group(row):
    return row["Driver"], row["Conflict"], row["Window"]


def check_levels(projected, bounds, precision):
    base = previous = index(bounds["Windows"])
    assert [p["Resolution"] for p in precision["Levels"]] == [128, 256, 512]
    for level in precision["Levels"]:
        current = index(level["Windows"])
        assert current.keys() == projected.keys() == previous.keys()
        if level["Resolution"] == 128:
            assert current == base, "baseline changed"
        assert level["EyeFrames"] == 131072 and level["MissingEyes"] == level["UnsupportedEyes"] == 0
        groups = defaultdict(list)
        for k, row in current.items():
            assert group(projected[k]) == group(row)
            old = previous[k]["Shift"]
            lo, hi = row["Shift"]["Low"], row["Shift"]["High"]
            assert old["Low"] <= lo <= projected[k]["ProjectedPx"] <= hi <= old["High"], k
            state = True if lo > .35 or hi < -.35 else False if max(abs(lo), abs(hi)) <= .35 else None
            assert state is row["Above"] and previous[k]["Above"] in (None, state), k
            groups[group(row)].append((hi - lo, state, base[k]["Above"] is None))
        assert len(level["Groups"]) == len(groups) == 68
        for summary in level["Groups"]:
            values = groups.pop(group(summary))
            assert summary["Samples"] == len(values) == 512 and summary["Unavailable"] == 0
            widths = [v[0] for v in values]
            assert summary["MaxWidthPx"] == max(widths) and summary["MeanWidthPx"] == mean(widths)
            for state, field in [(None, "Undecided"), (True, "Above"), (False, "AtOrBelow")]:
                flags = [was for _, now, was in values if now is state]
                assert summary[field] == len(flags)
                assert summary["FromUndecided"][field if state is not None else "Still"] == sum(flags)
        describe_separation(level["Resolution"], current.values())
        previous = current
    return {k: w["Shift"] for k, w in previous.items() if w["Above"] is None}


def describe_separation(resolution, rows):
    # Describe each delivery independently. No threshold is fitted here.
    conflict, clear = {}, {}
    for row in rows:
        k = row["Driver"], row["Window"]
        lo, hi = row["Shift"]["Low"], row["Shift"]["High"]
        if row["Conflict"]:
            conflict[k] = max(conflict.get(k, 0), abs(lo), abs(hi))
        else:
            lower = 0 if lo <= 0 <= hi else min(abs(lo), abs(hi))
            clear[k] = min(clear.get(k, math.inf), lower)
    assert conflict.keys() == clear.keys()
    for driver, n in sorted(conflict):
        upper, lower = conflict[driver, n], clear[driver, n]
        print(f"1/{resolution} {driver} {n:2} conflict_max={upper:.6f} "
              f"clear_min={lower:.6f} gap={lower - upper:.6f}")


def render(cx, cy, radius):
    pixels = {}
    for y in range(max(0, math.floor(cy - radius - .5)), min(64, math.ceil(cy + radius + .5))):
        for x in range(max(0, math.floor(cx - radius - .5)), min(96, math.ceil(cx + radius + .5))):
            distance = math.hypot(x + .5 - cx, y + .5 - cy)
            level = min(255, round(255 * (radius + .5 - distance)))
            if level > 0:
                pixels[x, y] = level
    xs, ys = zip(*pixels)
    left, top = min(xs), min(ys)
    width, height = max(xs) + 1 - left, max(ys) + 1 - top
    gray = bytes(pixels.get((left + x, top + y), 0) for y in range(height) for x in range(width))
    return dict(X=left, Y=top, Width=width, Height=height, Gray=base64.b64encode(gray).decode("ascii"))


def check_input_history(k, images, projected):
    """Cross-check the keyed phase against all available stereo moments."""
    flight, window, x, y = k
    assert len(images) == window and 16 <= window <= 32, k

    def centre(eye):
        gray = base64.b64decode(eye["Gray"], validate=True)
        width = eye["Width"]
        assert width > 0 and len(gray) == width * eye["Height"] and sum(gray) > 0, k
        return eye["X"] + .5 + sum(i % width * g for i, g in enumerate(gray)) / sum(gray)

    centres = []
    for i, image in enumerate(images):
        assert image["Tick"] == i * 6, k
        centres.append((centre(image["Left"]) + centre(image["Right"])) / 2)
        if i >= 15:
            expected = projected[flight, i + 1, x, y]["MomentPx"]
            shift = (sum(centres[-8:]) - sum(centres[:8])) / 8
            assert abs(shift - expected) < 1e-10, ("stereo moment", k, i + 1)


def replay(images, fit, interval):
    ratio = fit["HalfDisparityPerRadius"]
    assert ratio in (1/32, 1/16, 1/8, 1/4, 1/2) and len(fit["Frames"]) == len(images)
    centres = []
    for i, (image, frame) in enumerate(zip(images, fit["Frames"])):
        assert image["Tick"] == 6 * i
        x, r = frame["X"], frame["Radius"]
        assert r > 0
        pair = (x + ratio * r, x - ratio * r)
        for eye, cx in zip(("Left", "Right"), pair):
            assert image[eye] == render(cx, fit["Y"], r), (i, eye)
        centres.append(mean(pair))
    shift = mean(centres[-8:]) - mean(centres[:8])
    assert abs(shift - fit["ShiftPx"]) < 1e-10 and interval["Low"] <= shift <= interval["High"]
    assert (abs(shift) > .35) is fit["Above"]
    return shift


def verify(vertical_dir, precision_dir):
    def read(path):
        return json.loads(path.read_bytes())

    vertical = read(vertical_dir / "vertical.json")
    bounds = read(vertical_dir / "bounds.json")
    precision = read(precision_dir / "precision.json")
    ambiguity = read(precision_dir / "ambiguity.json")
    for doc in (bounds, precision, ambiguity):
        assert doc["SummaryHash"] == vertical["SummaryHash"] and doc["Format"] == vertical["Format"]
        assert doc["DriftLimit"] == vertical["DriftLimit"] == .35
    assert bounds["Resolution"] == 128 and ambiguity["Resolution"] == 512
    projected = index(vertical["Windows"])
    pending = check_levels(projected, bounds, precision)
    matched = crossings = eyes = 0
    for check in ambiguity["Checks"]:
        k = key(check["Key"])
        interval = pending.pop(k)
        images, result = check["Inputs"], check["Result"]
        check_input_history(k, images, projected)
        low, high = result["Low"], result["High"]
        if low is None:
            assert high is None and result["Crosses"] is False
            continue
        assert low["Y"] == high["Y"] and low["HalfDisparityPerRadius"] == high["HalfDisparityPerRadius"]
        a, b = replay(images, low, interval), replay(images, high, interval)
        assert a <= b and ((abs(a) > .35) != (abs(b) > .35)) is result["Crosses"], k
        matched += 1
        crossings += result["Crosses"]
        eyes += 4 * len(images)
    assert not pending and matched == ambiguity["Reproduced"] and crossings == ambiguity["Crosses"]
    assert ambiguity["Unresolved"] == len(ambiguity["Checks"]) - crossings
    print(f"PASS {precision['Format']} 3 x 34816 windows, {eyes} rerendered eyes, {crossings} crossings")


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Run without -O to enable checks")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("vertical_dir", type=Path)
    parser.add_argument("precision_dir", type=Path)
    args = parser.parse_args()
    verify(args.vertical_dir, args.precision_dir)
