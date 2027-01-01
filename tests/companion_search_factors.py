"""Hold the seat inputs fixed and separate MA-04 search coefficients from body coding."""
import argparse
from collections import defaultdict
from math import fsum
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import clip, f32, sign
from companion_clock_alignment import controls
from companion_early_readout import AXES, stages
from companion_quantization_audit import steering
from companion_recovery_audit import PROTOCOL, difference, save
from companion_search_readout_audit import compare, flights

CELLS = ("TC", "TQ", "DC", "DQ")
LEVELS = ("Lateral", "Raw", "Applied")
EFFECTS = ("Total", "CoefficientsC", "BodyD", "BodyT", "CoefficientsQ", "Interaction")


def effects(values):
    # Subtract in a common orientation, regardless of the pilot at launch.
    require(values.keys() == set(CELLS), "incomplete factor grid")
    tc, tq, dc, dq = (values[k] for k in CELLS)
    total = difference(dq, tc)
    coeff_c, body_d = difference(dc, tc), difference(dq, dc)
    body_t, coeff_q = difference(tq, tc), difference(dq, tq)
    interaction = difference(body_d, body_t)
    if total is not None:
        for x, y in ((coeff_c, body_d), (body_t, coeff_q)):
            if x is not None and y is not None:
                require(abs(x+y-total) <= 1e-14, "factor path sum")
    if interaction is not None:
        require(abs(interaction - (coeff_q-coeff_c)) <= 1e-14, "factor interaction")
    return dict(zip(EFFECTS, (total, coeff_c, body_d, body_t, coeff_q, interaction), strict=True))


def cells(signal, pulses, weights):
    x = signal[:5]
    q = [(a-b)/8 for a, b in zip(pulses[:10:2], pulses[1:10:2])]
    require(x[0] in (-1, 0, 1) and x[0] == q[0] and x[1] == q[1] == 0 and
            all(pulses[2*i:2*i+2] == [max(0, round(8*v)), max(0, round(-8*v))] for i, v in enumerate(x)),
            "search sign or count mismatch")
    return dict(TC=steering(x, None), TQ=steering(q, None),
                DC=steering(x, weights), DQ=steering(q, weights))


def window(row, source, weights):
    require(source in ("TC", "DQ"), "unknown source readout")
    values = cells(row["Signal"], row["Pulses"], weights)
    levels = {}
    for level in LEVELS:
        if level != "Lateral":
            convert = f32 if level == "Raw" else clip
            values = {cell: tuple(map(convert, pair)) for cell, pair in values.items()}
        actual = tuple(row[level][k] for k in AXES)
        if level != "Lateral":
            actual = tuple(map(f32, actual))
        require(values[source] == actual, "search source " + level)
        levels[level] = {axis: effects({k: v[i] for k, v in values.items()}) for i, axis in enumerate(AXES)}
    return levels


def describe(values):
    present = [x for x in values if x is not None]
    previous = longest = run = 0
    for x in values:
        direction = sign(x) if x is not None else 0
        run = (run+1 if direction == previous else 1) if direction else 0
        previous = direction
        longest = max(longest, run)
    return dict(Count=len(present), Positive=sum(x > 0 for x in present), Negative=sum(x < 0 for x in present),
                Zero=present.count(0), Longest=longest, Sum=fsum(present), AbsSum=fsum(map(abs, present)))


def stats(series, signs):
    result = {}
    for level in LEVELS:
        result[level] = {}
        for axis in (*AXES, "Toward"):
            result[level][axis] = {}
            for effect in EFFECTS:
                if axis == "Toward":
                    xs = [s*w[level]["Yaw"][effect] if s else None for w, s in zip(series, signs, strict=True)]
                else:
                    xs = [w[level][axis][effect] for w in series]
                summary = describe(xs)
                if level != "Lateral":
                    prior = "Lateral" if level == "Raw" else "Raw"
                    key = "Yaw" if axis == "Toward" else axis
                    summary["Masked"] = sum(x == 0 and w[prior][key][effect] != 0
                                            for x, w in zip(xs, series, strict=True))
                result[level][axis][effect] = summary
    return result


def combine(tables):
    # Never join same-sign runs across seats. A zero-side window has no Toward value.
    def merge(rows):
        result = {k: (max(r[k] for r in rows) if k == "Longest" else
                      fsum(r[k] for r in rows) if k in ("Sum", "AbsSum") else sum(r[k] for r in rows))
                  for k in rows[0]}
        n = result["Count"]
        require(result["Positive"]+result["Negative"]+result["Zero"] == n, "axis counts")
        for field in ("Sum", "AbsSum"):
            total = result.pop(field)
            result[field.replace("Sum", "Mean")] = total/n if n else None
        return result

    return {level: {axis: {effect: merge([t[level][axis][effect] for t in tables]) for effect in EFFECTS}
                    for axis in (*AXES, "Toward")} for level in LEVELS}


def search_segment(log, source, weights):
    search = [s for phase, s in stages(log) if phase == "Search"]
    require(len(search) <= 600, "search duration")
    signs = [s["Signal"][0] for s in search]
    rows = [window(s, source, weights) for s in search]
    return dict(Windows=len(search), ZeroSide=signs.count(0), First=search[0]["Tick"] if search else None,
                Last=search[-1]["Tick"] if search else None, Stats=stats(rows, signs))


def audit(model, gaps, recovery, search):
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    groups = defaultdict(list)
    pairs = []
    old = controls(model, gaps, recovery)
    for (layout, pilot, original), (basis, _, exchange, counts) in zip(old, flights(model, search), strict=True):
        require((layout, pilot) == (basis["Layout"]["Name"], basis["Pilot"]), "unmatched search archive")
        compare(original, exchange, counts)
        seats = []
        for arm, data in (("Original", original), ("Exchange", exchange)):
            source = "DQ" if (pilot == "Direct") != (arm == "Exchange") else "TC"
            for seat in "AB":
                row = search_segment(data[seat], source, weights)
                if arm == "Exchange":
                    require(row["Windows"] == counts[seat], "exchange window count")
                groups[arm, pilot].append(row)
                seats.append(dict(Arm=arm, Seat=seat, Source=source, **row))
        pairs.append(dict(Layout=layout, Pilot=pilot, Seats=seats))
    totals = []
    for (arm, pilot), rows in sorted(groups.items()):
        require(len(rows) == 28, "search seat denominator")
        totals.append(dict(Arm=arm, Pilot=pilot, Windows=sum(r["Windows"] for r in rows),
                           Empty=sum(r["Windows"] == 0 for r in rows), ZeroSide=sum(r["ZeroSide"] for r in rows),
                           Stats=combine([r["Stats"] for r in rows])))
    for p in pairs:
        for row in p["Seats"]:
            row["Stats"] = combine([row["Stats"]])
    require(len(pairs) == 28 and len(totals) == 4 and
            sum(r["Windows"] for r in totals if r["Arm"] == "Original") == 23588, "search denominator")
    return dict(Format="FLY-004/ma-04-fixed-search-factors-v1", FrozenCandidate=PROTOCOL["FrozenCandidate"],
                FrozenPlan=PROTOCOL["FrozenPlan"], Engine="Native", WindowSteps=6, SearchLimit=600,
                Flights=56, Pairs=pairs, Rows=112, Groups=totals)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "search", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.search), args.output)
