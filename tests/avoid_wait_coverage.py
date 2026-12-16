"""Development coverage for a single batch, driver, reference layer and phase."""
from collections import Counter
from dataclasses import dataclass
from itertools import product
from math import isfinite


def require(valid, message):
    if not valid:
        raise ValueError(f"invalid wait comparison: {message}")


@dataclass(frozen=True)
class Prefix:
    delivered: int
    uncertain23: bool
    decision: int | None
    state: str | None
    masked: bool
    failed_at: int | None = None
    failure: str | None = None
    end: str = "Prefix"  # The observed history ends at the decision.

    @property
    def delayed(self):
        return self.uncertain23 and self.delivered >= 24

    def validate(self, control):
        require(self.end in ("Prefix", "Complete", "Contact", "Boundary"), "technical termination")
        require(self.delivered >= 0, "negative window")
        if self.failure is not None:
            require(self.failure in ("MissingEye", "Unbounded", "View") and self.failed_at is not None
                    and 1 <= self.failed_at <= min(self.delivered, 32), "failure clock")
        else:
            require(self.failed_at is None, "unexplained failure")
        if self.decision is None:
            require(self.end != "Prefix" and self.delivered < 32 and self.masked and self.state is None
                    and (self.failed_at is None or self.delivered < 23), "missing decision")
            require(self.uncertain23 == (self.delivered >= 23), "early termination")
            return
        n = self.decision
        require(23 <= n <= min(self.delivered, 32) and self.uncertain23 == (n > 23), "decision clock")
        require(self.end != "Prefix" or n == self.delivered, "post-decision prefix")
        require(self.state in ("BelowOrEqual", "Above", "Unavailable", "Uncertain"), "decision")
        require((self.state == "Unavailable") == (self.failure is not None), "fallback")
        if self.failed_at is not None:
            require(n == max(23, self.failed_at), "delayed fallback")
        require(self.state != "Uncertain" or n == 32, "premature deadline")
        require(self.masked == (not control and self.state == "Above"), "wrong mask")


@dataclass(frozen=True)
class Pair:
    layout: str
    direction: str
    test: Prefix
    control: Prefix
    same_source: bool = True
    same_prefix: bool = True
    first_pulse: int | None = None
    first_action: int | None = None
    first_position: int | None = None

    def validate(self):
        t, c = self.test, self.control
        t.validate(False)
        c.validate(True)
        require(self.same_source and self.same_prefix, "source or prefix")
        require((t.uncertain23, t.decision, t.state, t.failure, t.failed_at) ==
                (c.uncertain23, c.decision, c.state, c.failure, c.failed_at), "different decisions")
        if t.decision is None:
            require(t == c and self.first_pulse is self.first_action is self.first_position is None,
                    "unequal short prefixes")
        else:
            tick = 6 * t.decision
            require(self.first_pulse is None or self.first_pulse >= tick, "premature pulses")
            require(self.first_action is None or self.first_action > tick, "premature action")
            require(self.first_position is None or
                    (self.first_action is not None and self.first_position >= self.first_action), "premature position")


def coverage(layouts, rows):
    """Reject a broken matrix before counting. Never infer the denominator from survivors."""
    keys = set(product(layouts, "RL"))
    require(keys and len(keys) == len(rows) == 2 * len(layouts)
            and {(p.layout, p.direction) for p in rows} == keys, "missing or duplicate direction")
    for pair in rows:
        pair.validate()
    paths = [p.test for p in rows]
    triggers = Counter(p.layout for p in rows if p.test.delayed)
    both, single = (sum(count == k for count in triggers.values()) for k in (2, 1))
    label = ("Multiple" if both > 1 else "OneLayout" if both else "OneWay" if single
             else "Interrupted" if any(p.uncertain23 for p in paths) else "NoTrigger")
    return dict(layouts=len(layouts), directions=len(rows), reached=sum(p.delivered >= 23 for p in paths),
                valid=sum(p.delivered >= 23 and (p.failed_at is None or p.failed_at > 23) for p in paths),
                uncertain=sum(p.uncertain23 for p in paths), delayed=sum(triggers.values()),
                both=both, single=single, label=label, early=sum(p.decision is None for p in paths),
                missing=sum(p.failure == "MissingEye" for p in paths),
                unsupported=sum(p.failure == "Unbounded" for p in paths),
                excluded=sum(p.failure == "View" for p in paths),
                deadline=sum(p.state == "Uncertain" for p in paths),
                opened=sum(not p.masked for p in paths),
                suppressed=sum(p.masked and p.decision is not None for p in paths))


# Synthetic outcome checks only. Fixed histories have no counterfactual actions or gaps.
@dataclass(frozen=True)
class Outcome:
    end: str
    passed: bool  # recovered in conflict, straight in clear, only if complete
    minimum_m: float
    steps: tuple  # (cross-track metres, applied roll, applied yaw) at 120 Hz

    def cost(self, n):
        prefix = self.steps[:n]
        return max(abs(x) for x, _, _ in prefix), sum(abs(r) + abs(y) for _, r, y in prefix) / 120


def contrasts(layouts, pairs, outcomes):
    coverage(layouts, pairs)
    require(set(outcomes) == {(p.layout, p.direction) for p in pairs}, "outcome matrix")
    for pair in pairs:
        group = outcomes[pair.layout, pair.direction]
        require(set(group) == {"Adaptive", "EqualTime", "Wait23", "Rate"}, "missing control")
        for trial in group.values():
            require(trial.steps and isfinite(trial.minimum_m) and trial.end in ("Complete", "Contact", "Boundary")
                    and (not trial.passed or trial.end == "Complete"), "invalid outcome")
        for side, prefix in (("Adaptive", pair.test), ("EqualTime", pair.control)):
            trial = group[side]
            require(prefix.end == trial.end and (len(trial.steps) - 1) // 6 == prefix.delivered,
                    "flight / delivery mismatch")
        a, b = group["Adaptive"], group["EqualTime"]
        stop = pair.test.decision
        through = stop * 6 if stop is not None else None
        require(a.steps[:through] == b.steps[:through], "unequal steps before decision")
        if pair.test.masked == pair.control.masked:
            require(a == b, "divergence without a different mask")
    results = {}
    for name, left, right in (("wait", "EqualTime", "Wait23"), ("mask", "Adaptive", "EqualTime"),
                              ("overall", "Adaptive", "Rate")):
        rows, delayed = {}, []
        for pair in pairs:
            key = pair.layout, pair.direction
            group = outcomes[key]
            a, b = group[left], group[right]
            n = min(len(a.steps), len(b.steps))
            ac, bc = a.cost(n), b.cost(n)
            delta = a.minimum_m - b.minimum_m
            rows[key] = dict(common=n, clearance=delta, peak=ac[0]-bc[0], effort=ac[1]-bc[1],
                             end=(a.end, b.end), passed=(a.passed, b.passed),
                             completed=a.end == b.end == "Complete",
                             new_failure=a.end != "Complete" and a.end != b.end)
            if pair.test.delayed:
                delayed.append(-delta)
        def lost(complete):
            def qualifies(layout, side):
                trials = [outcomes[layout, h][side] for h in "RL"]
                return all((t.end == "Complete" if complete else t.passed) for t in trials)
            return sum(qualifies(l, right) and not qualifies(l, left) for l in layouts)
        results[name] = dict(rows=rows, lost=lost(False), lost_complete=lost(True),
                             delayed_loss_m=delayed or None)
    return results
