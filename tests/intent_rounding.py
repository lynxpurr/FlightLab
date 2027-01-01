"""FLY-007 §12.4.21. Invert finite, ties-to-even squared-displacement readings."""
import argparse
from collections import Counter, defaultdict
from fractions import Fraction
from itertools import combinations
import json

from intent_design import fields
import intent_precision as precision
from intent_precision_audit import probe
from intent_separation import compatible


QUANTA = (1, 2, 3, 4, 8)


def possible(quantum, value):
    """All nonnegative integer inputs on this scale. Keep a tie only at an even index."""
    if (type(quantum) is not int or quantum not in QUANTA or type(value) is not int
            or value < 0 or value % quantum):
        raise ValueError("invalid quantum or off-grid reading")
    half = quantum//2
    if quantum % 2 == 0 and (value//quantum) % 2:
        half -= 1
    return list(range(max(0, value-half), value+half+1))


def intersect(reports):
    if type(reports) is not list or not reports:
        raise ValueError("expected at least one readout for a completed step")
    by_scale = {}
    for report in reports:
        fields(report, ("Quantum", "Value"), "quantized reading")
        q = report["Quantum"]
        values = possible(q, report["Value"])
        if q in by_scale:
            raise ValueError("duplicate quantum for this step")
        by_scale[q] = set(values)
    return sorted(set.intersection(*by_scale.values()))


def review(row):
    goal, data = precision.parse(row, decode_reports=intersect)
    result = precision.summarize(goal, row["Reason"], data)
    domains = data[2] if data is not None else None
    cause = None
    if result["Status"] == "Contradiction":
        cause = "Readouts" if result["Total"] == 0 else "Geometry"
    return dict(**result, Cause=cause, Domains=domains)


def _expected(values):
    # Both endpoints (100,400), fixed S=300. Minimum tower distance squared is 100 - L/4.
    legal = [v for v in values if v <= 400]
    return Counter((v >= 300, v >= 384) for v in legal)


def _hand_row(reports):
    row = probe("LastStep", [0])
    for step in row["Readings"]["Segments"]:
        step.pop("Length2")
        step["Reports"] = [dict(Quantum=1, Value=0)]
    row["Readings"]["Segments"][-1]["Reports"] = reports
    return row


def inspect_readings(pairs):
    """Use only the final step of the fixed, synthetic example in §12.4.21."""
    reports = [dict(Quantum=q, Value=v) for q, v in pairs]
    row = _hand_row(reports)
    result = review(row)
    values = result.pop("Domains")[-1]
    point = row["Readings"]["Distances"][-1]["Pairs"][0]
    s, = row["Readings"]["Separation2"]
    feasible = [v for v in values if compatible(point, point, v, s)]
    return dict(Case=row["Case"], Target="Tower", EndStep=row["EndStep"], BothEndpoints=point,
                Separation2=s, Reports=reports, LastStepValues=values, FeasibleValues=feasible, **result)


def sweep():
    # Build the inverse independently by forward rounding. Extend beyond the final
    # tested reading to include the full preimage of the top display bin.
    bins = defaultdict(set)
    for value in range(409+max(QUANTA)):
        for q in QUANTA:
            bins[q, q*round(Fraction(value, q))].add(value)

    base = _hand_row([dict(Quantum=1, Value=0)])
    spans = base["Readings"]["Segments"]

    singles = combined = refinements = 0
    statuses = Counter()
    for value in range(409):
        displayed = {q: q*round(Fraction(value, q)) for q in QUANTA}
        for q, v in displayed.items():
            if set(possible(q, v)) != bins[q, v]:
                raise ValueError(f"wrong inverse for Q={q}, V={v}")
            singles += 1

        seen = {}
        for size in range(1, len(QUANTA)+1):
            for scales in combinations(QUANTA, size):
                reports = [dict(Quantum=q, Value=displayed[q]) for q in scales]
                spans[-1]["Reports"] = reports
                result = review(base)
                expected = set.intersection(*(bins[q, displayed[q]] for q in scales))
                actual = set(result["Domains"][-1])
                hits = Counter()
                for o in result["Outcomes"]:
                    hits[o["Success"], o["Arrived"]] += o["Count"]
                if actual != expected or hits != _expected(expected):
                    raise ValueError(f"joint reading mismatch at {value}, {scales}")
                combined += 1
                statuses[result["Status"]] += 1

                key = frozenset(scales)
                for q in scales:
                    if size == 1:
                        break
                    broader, parent = seen[key-{q}]
                    if not actual <= broader:
                        raise ValueError("adding evidence expanded the domain")
                    if result["Compatible"]:
                        for field in precision.METRICS:
                            if (field not in parent["Uncertain"]
                                    and (field in result["Uncertain"]
                                         or result["Consensus"][field] != parent["Consensus"][field])):
                                raise ValueError(f"refinement changed a settled {field}")
                    refinements += 1
                seen[key] = actual, result
    return dict(Singles=singles, Combined=combined, Refinements=refinements, ByStatus=dict(statuses))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reading", nargs=2, action="append", type=int, metavar=("Q", "V"),
                        help="inspect the synthetic last step, repeat for other scales of the same step")
    args = parser.parse_args()
    if args.reading:
        try:
            print(json.dumps(inspect_readings(args.reading), indent=2))
        except ValueError as error:
            parser.error(str(error))
    else:
        print("PASS FLY-007 synthetic rounding checks", sweep())
