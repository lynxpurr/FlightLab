"""FLY-007 §12.4.22. Observer-only joint bounds conditional on a single separation."""
from itertools import product

from intent_design import CELLS, RULES, fields
from intent_joint import summarize
import intent_precision as precision
from intent_precision_audit import probe


SEPARATIONS = (300, 900)
CODES = ("P", "R", "P3", "P9", "Missing")


def _case(rule, cell, mode):
    return f"{rule}_{cell}" if mode is None else f"{rule}_{mode}_{cell}"


def example(rule, codes, *, mode=None):
    rows = {}
    for cell, code in zip(CELLS, codes, strict=True):
        if code not in CODES:
            raise ValueError("unknown hand example")
        row = probe(_case(rule, cell, mode), [400])
        rows[cell] = row
        row.update(Rule=rule, Cue=[1, 0] if cell[0] == "A" else [0, 1])
        if code == "Missing":
            row["Readings"] = None
            continue
        data = row["Readings"]
        data["Separation2"] = list(SEPARATIONS)
        end = data["Distances"][-1]
        if code != "P3":
            end["Pairs"].append([900, 0])
        if code == "P9":
            end["Pairs"].pop(0)
        if code == "R":
            for point in data["Distances"]:
                for pair in point["Pairs"]:
                    pair.reverse()
    return rows


def by_separation(rule, cell, row, *, mode=None):
    goal, domains = precision.parse(row)
    intended = [1, 0] if cell[0] == "A" else [0, 1]
    if row["Case"] != _case(rule, cell, mode) or row["Rule"] != rule or row["Cue"] != intended:
        raise ValueError(f"{cell}: incorrect case, rule or intent")
    if domains is None:
        return None
    if tuple(domains[0]) != SEPARATIONS:
        raise ValueError(f"{cell}: expected the common separation domain")
    choices = {s: set() for s in SEPARATIONS}
    for s, _, history in precision.histories(*domains):
        choices[s].add(history[0] == goal and row["Reason"] == "Normal")
    return choices


def review(rule, rows):
    if rule not in RULES:
        raise ValueError("unexpected scoring rule")
    fields(rows, CELLS, "joint readings")
    by_cell = {c: by_separation(rule, c, rows[c]) for c in CELLS}
    missing = [c for c in CELLS if by_cell[c] is None]
    feasible, vectors = [], set()
    for s in SEPARATIONS:
        # Explicitly missing evidence can supply either bound, never a measured hit.
        options = [(False, True) if by_cell[c] is None else by_cell[c][s] for c in CELLS]
        if all(options):
            feasible.append(s)
            vectors.update(product(*options))
    patterns = ["".join(str(int(bit)) for bit in v) for v in sorted(vectors)]
    counts = None
    if vectors:
        joint = [summarize([v]) for v in vectors]
        counts = {key: sorted({j[key]["Success"] for j in joint}) for key in joint[0]}
    status = "Contradiction" if not vectors else "Incomplete" if missing else "Consistent"
    return dict(Status=status, Missing=missing, Feasible=feasible, Patterns=patterns, Counts=counts)


def _reference(rule, codes):
    # For S=300 and 900 respectively. A dash denotes an impossible endpoint.
    objects = {"P": "TA", "R": "AT", "P3": "T-", "P9": "-A", "Missing": "??"}
    targets = "TTAA" if rule == "ATower" else "AATT"
    patterns, feasible = set(), []
    for index, separation in enumerate((300, 900)):
        choices = [objects[code][index] for code in codes]
        if "-" in choices:
            continue
        feasible.append(separation)
        for bits in product("01", repeat=4):
            if all(obj == "?" or (obj == goal) == (bit == "1")
                   for obj, goal, bit in zip(choices, targets, bits, strict=True)):
                patterns.add("".join(bits))
    if not patterns:
        return feasible, [], None
    hits = {tuple(int(c) for c in p) for p in patterns}
    cue = {a*c + b*d for a, b, c, d in hits}
    side = {a*b + c*d for a, b, c, d in hits}
    four = {a*b*c*d for a, b, c, d in hits}
    return feasible, sorted(patterns), dict(ChangeCue=sorted(cue), ChangeSide=sorted(side), AllFour=sorted(four))


def sweep():
    checks = feasible = 0
    for rule in RULES:
        for codes in product(CODES, repeat=4):
            result = review(rule, example(rule, codes))
            if (result["Feasible"], result["Patterns"], result["Counts"]) != _reference(rule, codes):
                raise ValueError(f"{rule} {codes}: joint result differs from truth table")
            checks += 1
            feasible += bool(result["Feasible"])
    return dict(Checks=checks, Feasible=feasible, Contradiction=checks-feasible)


if __name__ == "__main__":
    print("PASS FLY-007 shared separation and joint bounds", sweep())
