"""Symbolic FLY-007 budget and necessary count checks (§12.4.13), never a pass rule."""
from collections import Counter
from dataclasses import dataclass, replace
from fractions import Fraction
from itertools import product

from exploration_drive_audit import canonical
import intent_design as design
import intent_effect as effect
from intent_schedule import Schedule


@dataclass(frozen=True)
class Costs:
    learned: int = 1
    configurations: int | None = None
    fixed_replays: tuple[int, ...] = ()
    steps: int = 12


def positive(value):
    return type(value) is int and value > 0


def validate(cost):
    if (type(cost.learned) is not int or cost.learned < 0 or not positive(cost.steps)
            or type(cost.fixed_replays) is not tuple or not all(map(positive, cost.fixed_replays))
            or not (cost.learned or cost.fixed_replays)
            or cost.configurations is not None and (not cost.learned or not positive(cost.configurations))):
        raise ValueError("expected positive integer budgets and at least one method")


def account(plan, cost):
    """Count shared demonstrations, searches and evaluation slots separately."""
    validate(cost)
    groups = Counter(design.validate(plan).values())
    train, dev, holdout = (groups[k] for k in design.SPLITS)
    fits = len(plan["Fits"]["ATower"])
    demos = 16 * train if cost.learned else 0
    searches = 2 * fits * cost.learned
    configs = None if searches and cost.configurations is None else searches * (cost.configurations or 0)
    per_group = 56 * (fits * cost.learned + sum(cost.fixed_replays))
    slots = demos + (dev + holdout) * per_group
    row = dict(Demos=demos, Configurations=configs, Dev=dev*per_group, Holdout=holdout*per_group,
               Slots=slots, Steps=slots*cost.steps, Windows=slots*((cost.steps+5)//6))
    check_cost(plan, cost, row)
    return row


def check_cost(plan, cost, row):
    """Independently expand by direction. Fixed replays share no fit index."""
    validate(cost)
    design.validate(plan)
    counts = dict(Demos=0, Configurations=0, Dev=0, Holdout=0, Slots=0, Steps=0, Windows=0)
    fixed, searches = set(), set()
    full, partial = divmod(cost.steps, plan["Window"])
    for item in design.reference(plan):
        split = item["Split"]
        if split == "Train":
            split, copies = "Demos", int(cost.learned > 0)
        else:
            searches.add((item["Rule"], item["Fit"]))
            copies = cost.learned
            identity = tuple(item[k] for k in ("Split", "Rule", "Group", "View", "Mode", "Cell"))
            if identity not in fixed:
                fixed.add(identity)
                copies += sum(cost.fixed_replays)
        counts[split] += copies
        counts["Slots"] += copies
        counts["Steps"] += copies * cost.steps
        counts["Windows"] += copies * (full + int(partial > 0))
    if cost.learned:
        counts["Configurations"] = (None if cost.configurations is None else
                                    sum(cost.configurations * cost.learned for _ in searches))
    if canonical(row) != canonical(counts):
        raise ValueError("costs disagree with direction-by-direction expansion")


def minimum(n, threshold):
    """Smallest integer numerator strictly above the exact fraction, possibly > n."""
    if not positive(n) or type(threshold) is not Fraction or not 0 <= threshold <= 1:
        raise ValueError("expected a positive denominator and an exact fraction from zero to one")
    return n * threshold.numerator // threshold.denominator + 1


def net_cap(n, changed, *, replayed):
    """Only reproduced unchanged pairs are guaranteed to contribute zero."""
    if (not positive(n) or type(changed) is not int or not 0 <= changed <= n
            or replayed is not None and type(replayed) is not bool):
        raise ValueError("invalid pairing or reproduction evidence")
    return changed if replayed else n


def check_empty(plan, result):
    """Check both arms of an empty success table against complete-group arithmetic."""
    split, rule, control = result["Split"], result["Rule"], result["Control"]
    if (result["Metric"] != "Success" or control not in ("Silent", "Shuffle")
            or split not in ("Dev", "Holdout") or rule not in design.RULES):
        raise ValueError("expected a planned success comparison")
    cell = len(plan["Splits"][split]) * len(plan["Fits"][rule])
    pairs = 4 * cell
    changed = cell // 2 if control == "Shuffle" else cell

    def tally(n):
        return dict(Planned=n, Both=0, Neither=0, NormalOnly=0, ControlOnly=0, Missing=n)

    def by_delivery(multiplier):
        return dict(Changed=tally(multiplier*changed), Unchanged=tally(multiplier*(cell-changed)))

    joint = dict(Complete=False, ChangeCue=dict(Success=0, Planned=2*cell),
                 ChangeSide=dict(Success=0, Planned=2*cell), AllFour=dict(Success=0, Planned=cell))
    arm = dict(PlannedPerCell=cell, Hits=dict.fromkeys(design.CELLS, 0),
               Missing=dict.fromkeys(design.CELLS, cell), Joint=joint)
    expected = dict(Arms={"Normal": arm, control: arm}, Pairs=dict(tally(pairs), Changed=4*changed),
                    ByDelivery=by_delivery(4), DeliveryByCell=dict.fromkeys(design.CELLS, by_delivery(1)),
                    Effect=None, Resamples=None)
    for field, value in expected.items():
        if field not in result or canonical(result[field]) != canonical(value):
            raise ValueError(f"{split} {rule} {control}: inconsistent empty {field}")
    return dict(Cell=cell, AllFour=cell, ChangeCue=2*cell, ChangeSide=2*cell,
                Pairs=pairs, Changed=4*changed, CapIfReplayed=net_cap(pairs, 4*changed, replayed=True),
                CellAboveThreeQuarters=minimum(cell, Fraction(3, 4)),
                DoubleAboveThreeQuarters=minimum(2*cell, Fraction(3, 4)),
                NetAboveHalf=minimum(pairs, Fraction(1, 2)), NetAboveThird=minimum(pairs, Fraction(1, 3)))


def review():
    schedule = Schedule(design.read_design())
    two = Costs(learned=2, configurations=4, fixed_replays=(1,))
    costs = [account(schedule.plan, c) for c in (Costs(), two, replace(two, steps=13))]
    comparisons = {}
    for key in product(("Dev", "Holdout"), design.RULES, ("Shuffle", "Silent")):
        table = schedule.template(*key, "Success")
        comparisons[key] = check_empty(schedule.plan, effect.analyze_scheduled(schedule, table))
    return dict(Costs=costs, Comparisons=comparisons)


if __name__ == "__main__":
    review_result = review()
    for cost in review_result["Costs"]:
        print("Budget", cost)
    for key, counts in review_result["Comparisons"].items():
        print(*key, counts)
    print("PASS FLY-007 synthetic budget checks only. No scores or registered thresholds.")
