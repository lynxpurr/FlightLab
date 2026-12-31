"""AF-05 observer-only horizontal grid scoring for committed physical endpoints."""
import argparse
from fractions import Fraction
from hashlib import sha256
import json
from math import ceil, floor, fsum, hypot, isfinite
from pathlib import Path


def number(value):
    if type(value) not in (int, float) or not isfinite(value):
        raise ValueError("expected finite coordinates")
    # Use the decimal representation of each input number throughout intersection tests.
    return Fraction(str(value))


def cuts(a, b, limit):
    if a == b:
        return
    lo, hi = sorted((a, b))
    for edge in range(max(0, floor(lo)+1), min(limit+1, ceil(hi))):
        yield (edge-a)/(b-a)


def segments(start, end, width, height):
    """Split at distinct interior intersections. Midpoints exclude corner-only visits."""
    x, z = start
    dx, dz = end[0]-x, end[1]-z
    times = sorted({Fraction(0), Fraction(1), *cuts(x, end[0], width), *cuts(z, end[1], height)})
    for left, right in zip(times, times[1:]):
        t = (left+right)/2
        yield (floor(x+t*dx), floor(z+t*dz)), right-left


def score(track):
    grid = track["Grid"]
    mask = grid["Mask"]
    if (not isinstance(mask, list) or not mask or not all(isinstance(row, str) for row in mask) or
            any(len(row) != len(mask[0]) or set(row)-set("01") for row in mask)):
        raise ValueError("invalid rectangular grid mask")
    width, height = len(mask[0]), len(mask)
    total = sum(row.count("1") for row in mask)
    size = number(grid["CellMeters"])
    if size <= 0 or not total:
        raise ValueError("empty reachable area or nonpositive cell size")
    ox, oz = map(number, grid["Origin"])
    hz, frames, end = track["Hz"], track["Frames"], track["End"]
    if type(hz) is not int or hz <= 0 or not frames or not isinstance(end, str) or not end:
        raise ValueError("invalid track metadata")

    def inside(cell):
        return 0 <= cell[0] < width and 0 <= cell[1] < height

    def frame(i):
        tick, x, z = frames[i]
        if type(tick) is not int or tick != i:
            raise ValueError("missing or duplicate physical tick")
        point = ((number(x)-ox)/size, (number(z)-oz)/size)
        if not inside(point) and not (i and i == len(frames)-1 and end == "Boundary"):
            raise ValueError("unexpected out-of-grid endpoint")
        return point

    previous = frame(0)
    initial = tuple(map(floor, previous))
    visits = [[initial, Fraction(0)]]
    visited = {initial}
    lengths = []
    outside = Fraction(0)
    for i in range(1, len(frames)):
        current = frame(i)
        lengths.append(hypot((current[0]-previous[0])*size, (current[1]-previous[1])*size))
        for cell, duration in segments(previous, current, width, height):
            if not inside(cell):
                outside += duration
                continue
            if cell != visits[-1][0]:
                visits.append([cell, Fraction(0)])
                visited.add(cell)
            visits[-1][1] += duration
        previous = current

    elapsed = len(frames)-1
    if sum(duration for _, duration in visits) + outside != elapsed:
        raise ValueError("inconsistent dwell time")
    reached = sum(mask[z][x] == "1" for x, z in visited)
    new = reached - int(mask[initial[1]][initial[0]] == "1")
    distance = fsum(lengths)
    crossings = len(visits)-1
    revisits = len(visits)-len(visited)
    return dict(Format="FLY-003/af-05-grid-v1", Grid=grid, Hz=hz, Steps=elapsed, End=end,
                Seconds=elapsed/hz, OutsideSeconds=float(outside/hz), DistanceMeters=distance,
                Reachable=total, Covered=reached, Coverage=reached/total, NewCells=new,
                NewPerKm=1000*new/distance if distance else None, Crossings=crossings, Revisits=revisits,
                RevisitFraction=revisits/crossings if crossings else None,
                Visits=[dict(X=x, Z=z, Reachable=mask[z][x] == "1", Seconds=float(t/hz))
                        for (x, z), t in visits])


def save(source, output):
    data = source.read_bytes()
    report = dict(SourceSHA256=sha256(data).hexdigest(), **score(json.loads(data)))
    raw = (json.dumps(report, indent=2, allow_nan=False)+"\n").encode()
    with output.open("xb") as file:
        file.write(raw)
    print("PASS", report["Steps"], "steps,", report["Covered"], "cells,", sha256(raw).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("track", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    save(args.track, args.output)
