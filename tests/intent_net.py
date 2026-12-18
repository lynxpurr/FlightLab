"""FLY-007 §12.4.23. Two net win counts with one shared set of normal outcomes."""
from itertools import product

from intent_design import CELLS, RULES, fields
import intent_joint_precision as joint


MODES = ("Normal", "Shuffle", "Silent")
SCOPES = ("Independent", "WithinMode", "Shared")


def example(rule, normal, shuffle, silent):
    return {mode: joint.example(rule, codes, mode=mode)
            for mode, codes in zip(MODES, (normal, shuffle, silent), strict=True)}


def _totals(arm, separations):
    # A singleton fixes S throughout this arm. A larger domain is local to each cell.
    totals = {0}
    for cell in arm:
        possible = set().union(*(cell[s] for s in separations))
        totals = {n+hit for n in totals for hit in possible}
    return totals


def _net_pairs(arms, scope):
    singletons = [(s,) for s in joint.SEPARATIONS]
    if scope == "Independent":
        choices = [(joint.SEPARATIONS,)*3]
    elif scope == "WithinMode":
        choices = product(singletons, repeat=3)
    else:
        choices = [(domain,)*3 for domain in singletons]
    pairs = set()
    for domains in choices:
        counts = [_totals(arm, domain) for arm, domain in zip(arms, domains, strict=True)]
        pairs.update((normal-shuffle, normal-silent) for normal, shuffle, silent in product(*counts))
    return pairs


def _read_arms(rule, rows):
    if rule not in RULES:
        raise ValueError("unexpected scoring rule")
    fields(rows, MODES, "net comparisons")
    arms, missing = [], []
    for mode in MODES:
        fields(rows[mode], CELLS, mode)
        arm = []
        for cell in CELLS:
            hits = joint.by_separation(rule, cell, rows[mode][cell], mode=mode)
            if hits is None:
                missing.append(f"{mode}.{cell}")
                hits = {s: (False, True) for s in joint.SEPARATIONS}
            arm.append(hits)
        arms.append(arm)
    return arms, missing


def review(rule, rows, *, scope):
    if scope not in SCOPES:
        raise ValueError("expected an explicit separation scope")
    arms, missing = _read_arms(rule, rows)
    pairs = _net_pairs(arms, scope)
    status = "Contradiction" if not pairs else "Incomplete" if missing else "Consistent"
    return dict(Status=status, Scope=scope, Planned=len(CELLS), Missing=missing, Nets=sorted(pairs))


def _patterns(rule, codes):
    """Hand table indexed by S=300,900. Keep the supporting S of each four-bit vector."""
    objects = {"P": "TA", "R": "AT", "P3": "T-", "P9": "-A", "Missing": "??"}
    goals = "TTAA" if rule == "ATower" else "AATT"
    for bits in product((0, 1), repeat=4):
        common = {300, 900}
        for code, goal, hit in zip(codes, goals, bits, strict=True):
            support = {s for s, obj in zip((300, 900), objects[code], strict=True)
                       if obj == "?" or (obj != "-" and (obj == goal) == hit)}
            if not support:
                break
            common &= support
        else:
            yield bits, common


def _reference(rule, codes):
    # Enumerate successful/failed cells, subtract each pair before summing.
    ref = {scope: set() for scope in SCOPES}
    for normal, shuffle, silent in product(*(_patterns(rule, row) for row in codes)):
        (a, sa), (b, sb), (c, sc) = normal, shuffle, silent
        pair = (sum(x-y for x, y in zip(a, b)), sum(x-z for x, z in zip(a, c)))
        ref["Independent"].add(pair)
        if sa and sb and sc:
            ref["WithinMode"].add(pair)
        if sa & sb & sc:
            ref["Shared"].add(pair)
    return ref


def sweep():
    checks = contradictions = 0
    for rule, index in product(RULES, range(4)):
        for changes in product(joint.CODES, repeat=3):
            codes = [list(row) for row in ("PPRR", "RRPP", "PPPP")]
            for row, code in zip(codes, changes, strict=True):
                row[index] = code
            arms, _ = _read_arms(rule, example(rule, *codes))
            ref = _reference(rule, codes)
            previous = None
            for scope in SCOPES:
                pairs = _net_pairs(arms, scope)
                if pairs != ref[scope] or (previous is not None and not pairs <= previous):
                    raise ValueError(f"{rule} {codes} {scope}: inconsistent paired net results")
                checks += 1
                contradictions += not pairs
                previous = pairs
    return dict(Checks=checks, Feasible=checks-contradictions, Contradiction=contradictions)


if __name__ == "__main__":
    print("PASS FLY-007 paired net counts", sweep())
