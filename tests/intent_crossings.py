"""FLY-007 §12.4.16. Observer-only straight segments, in dimensionless test units."""
from dataclasses import dataclass
from fractions import Fraction
from math import isqrt

from intent_choice import score_event
from intent_design import fields
from intent_zones import reconstruct


class Impossible(ValueError):
    """The two endpoint ranges cannot come from the stated displacement."""


class Overlap(ValueError):
    """Both closed choice intervals contain a common point."""


@dataclass(frozen=True)
class Interval:
    """Closed contact interval before clipping, in units of 1 / (2 * length2)."""
    center: int
    radius2: int

    def entry(self, length2):
        if self.center <= 0 or self.center**2 <= self.radius2:
            return "0"
        radius = isqrt(self.radius2)
        if radius**2 == self.radius2:
            return str(Fraction(self.center-radius, 2*length2))
        return f"({self.center}-sqrt({self.radius2}))/{2*length2}"

    def overlaps(self, other):
        # Both intervals already meet [0,1]. Compare the center gap to the sum
        # of the radii by squaring only after checking the sign.
        gap = (self.center-other.center)**2 - self.radius2 - other.radius2
        return gap <= 0 or gap**2 <= 4*self.radius2*other.radius2


def _interval(a, b, length2, threshold):
    # q(u) = a - n*u + length2*u*u. A vertex outside the finite step
    # cannot establish contact if the nearer endpoint is outside as well.
    n = a + length2 - b
    if n*n > 4*length2*a:
        raise Impossible("impossible endpoint distances for this displacement")
    if (n <= 0 and a > threshold) or (n >= 2*length2 and b > threshold):
        return None
    radius2 = n*n - 4*length2*(a-threshold)
    return Interval(n, radius2) if radius2 >= 0 else None


def contacts(start, stop, length2):
    """Return (object, choice time, arrival time) in exact within-step order."""
    if (len(start) != 2 or len(stop) != 2
            or any(type(x) is not int or x < 0 for x in (*start, *stop, length2))):
        raise ValueError("expected two squared distances per endpoint and one squared displacement")
    hits = []
    for name, a, b in zip(("Tower", "Arch"), start, stop, strict=True):
        choice = _interval(a, b, length2, 25)
        if choice is not None:
            arrival = _interval(a, b, length2, 4)
            hits.append((choice, name, arrival))
    if len(hits) == 2 and hits[0][0].overlaps(hits[1][0]):
        raise Overlap("overlapping closed choice intervals")
    # For disjoint intervals meeting this step, the centers order the entries.
    hits.sort(key=lambda item: item[0].center)
    return [(name, span.entry(length2), arrival.entry(length2) if arrival else None)
            for span, name, arrival in hits]


def _observe(points, segments):
    """Use only validated endpoint distances and the observer's displacement evidence."""
    if points is None or type(segments) is not list or len(segments) != len(points)-1:
        raise ValueError("missing endpoints, incomplete segments or continuation after termination")
    first, arrivals = None, {}
    for step, segment in enumerate(segments, 1):
        fields(segment, ("Step", "Length2"), "observer segment")
        if type(segment["Step"]) is not int or segment["Step"] != step:
            raise ValueError(f"wrong segment at step {step}")
        a, b = [(p["Tower2"], p["Arch2"]) for p in points[step-1:step+1]]
        try:
            hits = contacts(a, b, segment["Length2"])
        except ValueError as error:
            raise type(error)(f"step {step}: {error}") from error
        for name, entered, reached in hits:
            if first is None:
                first = name, step, entered
            if reached is not None:
                arrivals.setdefault(name, (step, reached))
    return first, arrivals


def review(row):
    """Keep the existing endpoint score and the conditional segment result separate."""
    fields(row, ("Case", "Rule", "Cue", "DeliveryTick", "EndStep", "Reason", "Distances", "Segments"),
           "crossing evidence")
    base = row.copy()
    segments = base.pop("Segments")
    event = reconstruct(base)
    original = score_event(event)
    result = dict(score_event(dict(event, Steps=None)), FirstAt=None, ArrivalAt=None)
    if segments is not None:
        first, arrivals = _observe(base["Distances"], segments)
        result["Complete"] = True
        if first is not None:
            result["First"], result["FirstStep"], result["FirstAt"] = first
        goal = result["Target"]
        if goal is not None:
            result.update(Success=result["First"] == goal and result["Reason"] == "Normal",
                          Arrived=goal in arrivals)
            if result["Arrived"]:
                result["ArrivalStep"], result["ArrivalAt"] = arrivals[goal]
    return dict(Endpoint=original, Segment=result)
