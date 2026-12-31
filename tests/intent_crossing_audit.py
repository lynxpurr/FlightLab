"""FLY-007 observer segment probes and independent rational minimum checks (§12.4.16)."""
import argparse
from collections import Counter
from fractions import Fraction
from functools import lru_cache
from hashlib import sha256
from itertools import product
import json
from math import isqrt
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
import intent_crossings as crossing


VALUES = (0, 4, 5, 24, 25, 26, 36, 100, 400, 900)
LENGTHS = (0, 1, 4, 25, 100, 299, 300, 384, 400, 900, 1600)


def _q(a, b, length, u):
    return (1-u)*a + u*b - length*u*(1-u)


@lru_cache(maxsize=2048)
def _profile(a, b, length):
    """Find the minimum on the finite segment before computing any entry times."""
    if (length-a-b)**2 > 4*a*b:
        return None
    vertex = (1-Fraction(b-a, length))/2 if length else 0
    closest = min(1, max(0, vertex))
    minimum = _q(a, b, length, closest)

    def entry(limit):
        if minimum > limit:
            return None
        if a <= limit:
            return "0"
        # Recover the half-width around the unrestricted vertex.
        square = 4*length*(limit-_q(a, b, length, vertex))
        if square.denominator != 1:
            raise ValueError("nonintegral squared width")
        root = isqrt(square.numerator)
        if root*root == square:
            return str(vertex-Fraction(root, 2*length))
        return f"({vertex*2*length}-sqrt({square}))/{2*length}"

    return closest, entry(25), entry(4)


def reference(start, stop, length):
    profiles = [_profile(a, b, length) for a, b in zip(start, stop, strict=True)]
    if None in profiles:
        return "Impossible"
    hits = [(u, name, choice, arrival) for (u, choice, arrival), name in
            zip(profiles, ("Tower", "Arch"), strict=True) if choice is not None]
    if len(hits) == 2:
        # The minimum of max(q1,q2) occurs at a clipped minimum or at
        # their intersection. The difference is linear because L is shared.
        checks = [p[0] for p in profiles]
        left, right = start[0]-start[1], stop[0]-stop[1]
        if left != right and left*right <= 0:
            checks.append(Fraction(left, left-right))
        for u in checks:
            if max(_q(a, b, length, u) for a, b in zip(start, stop, strict=True)) <= 25:
                return "Conflict"
    return [(name, choice, arrival) for _, name, choice, arrival in sorted(hits)]


def _measure(start, stop, length):
    try:
        return crossing.contacts(start, stop, length)
    except crossing.Overlap:
        return "Conflict"
    except crossing.Impossible:
        return "Impossible"


def sweep(measure):
    counts, digest = Counter(), sha256()
    for length in LENGTHS:
        for a, b, c, d in product(VALUES, repeat=4):
            start, stop = (a, b), (c, d)
            expected = reference(start, stop, length)
            result = _measure(start, stop, length) if measure else expected
            if result != expected:
                raise ValueError(f"{start} -> {stop}, L={length}: {result} != {expected}")
            if isinstance(result, str):
                counts[result] += 1
                continue
            label = "Outside" if not result else result[0][0]+("Only" if len(result) == 1 else "First")
            counts[label] += 1
            digest.update((canonical([start, stop, length, result])+"\n").encode())
    return dict(Counts=dict(counts), SHA256=digest.hexdigest())


def _examples():
    same = (100, 400)
    for name, length in (("Still", 0), ("Near", 299), ("Tangent", 300), ("Inner", 384), ("Through", 400)):
        yield name, same, same, length, 12
    yield "TowerFirst", (100, 900), (900, 100), 1600, 12
    yield "ArchFirst", (900, 100), (100, 900), 1600, 12
    yield "Cutoff", same, (25, 325), 25, 12
    yield "Takeover", same, same, 400, 8
    yield "Tie", (100, 100), (100, 100), 300, 12
    yield "Touch", same, (400, 100), 900, 12


def _measured_case(name, start, stop, length, end):
    points = [dict(Step=i, Tower2=a, Arch2=b) for i, (a, b) in enumerate([start]*end+[stop])]
    spans = [dict(Step=i, Length2=length if i == end else 0) for i in range(1, end+1)]
    try:
        return crossing.review(dict(Case=name, Rule="ATower", Cue=[1, 0], DeliveryTick=0,
                                    EndStep=end, Reason="Normal" if end == 12 else "Takeover",
                                    Distances=points, Segments=spans))
    except crossing.Overlap:
        return dict(Rejected="Conflict")


def _expected_case(start, stop, length, end):
    # All earlier steps are stationary outside. Only Cutoff ends inside.
    hits = reference(start, stop, length)
    if hits == "Conflict":
        return dict(Rejected="Conflict")
    reason = "Normal" if end == 12 else "Takeover"
    at_cutoff = stop == (25, 325)
    endpoint = dict(Target="Tower", Reason=reason, Complete=True, First="Tower" if at_cutoff else None,
                    FirstStep=end if at_cutoff else None, Success=at_cutoff, Arrived=False, ArrivalStep=None)
    first = hits[0][0] if hits else None
    arrival = next((t for name, _, t in hits if name == "Tower"), None)
    segment = dict(Target="Tower", Reason=reason, Complete=True, First=first, FirstStep=end if first else None,
                   FirstAt=hits[0][1] if hits else None, Success=first == "Tower" and end == 12,
                   Arrived=arrival is not None, ArrivalStep=end if arrival else None, ArrivalAt=arrival)
    return dict(Endpoint=endpoint, Segment=segment)


def report(*, measure=True):
    cases = {}
    for name, start, stop, length, end in _examples():
        expected = _expected_case(start, stop, length, end)
        actual = _measured_case(name, start, stop, length, end) if measure else expected
        if canonical(actual) != canonical(expected):
            raise ValueError(f"{name}: unexpected crossing evidence")
        cases[name] = dict(Start=list(start), Stop=list(stop), Length2=length, EndStep=end, **actual)
    return dict(Format="FLY-007/segment-probes-v1", Cases=cases, Sweep=sweep(measure))


def verify(raw):
    saved = json.loads(raw, object_pairs_hook=unique_keys)
    if canonical(saved) != canonical(report(measure=False)):
        raise ValueError("incorrect saved segment report")


def write(path):
    digest = save(report(), path)
    verify(path.read_bytes())
    return digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="create a new synthetic report and verify it")
    mode.add_argument("--verify", type=Path, help="read-only check using rational minima")
    args = parser.parse_args()
    if args.verify:
        verify(args.verify.read_bytes())
        print("PASS FLY-007 independent segment review")
    elif args.write:
        print("PASS FLY-007 synthetic segment SHA256", write(args.write))
    else:
        result = report()
        print("PASS FLY-007 synthetic segments", len(result["Cases"]), result["Sweep"])
