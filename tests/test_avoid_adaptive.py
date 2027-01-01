"""Synthetic coverage and comparison checks, without a scored trial."""
from copy import deepcopy
from dataclasses import replace
from decimal import Decimal
from itertools import product
import unittest

from avoid_adaptive import audit_pair, decision
from avoid_wait_coverage import Outcome, Pair, Prefix, contrasts, coverage


LAYOUTS = ("A", "B", "C")
OPEN = Prefix(33, False, 23, "BelowOrEqual", False, end="Complete")
BLOCK = Prefix(33, True, 29, "Above", True, end="Complete")


def matrix(count=0):
    rows = []
    for i, (layout, direction) in enumerate(product(LAYOUTS, "RL")):
        test = BLOCK if i < count else OPEN
        rows.append(Pair(layout, direction, test, replace(test, masked=False)))
    return rows


class WaitCoverageTests(unittest.TestCase):
    def test_denominator_and_mirrors(self):
        for count, label in enumerate(("NoTrigger", "OneWay", "OneLayout", "OneLayout", "Multiple")):
            result = coverage(LAYOUTS, matrix(count))
            self.assertEqual((result["layouts"], result["directions"], result["valid"]), (3, 6, 6))
            self.assertEqual((result["both"], result["single"], result["label"]), (count//2, count%2, label))
        for bad in (matrix()[:-1], matrix()[:-1] + matrix()[:1]):
            with self.assertRaises(ValueError):
                coverage(LAYOUTS, bad)

    def test_before_decision_and_fallbacks(self):
        rows = matrix()
        cases = (Prefix(22, False, None, None, True, end="Contact"),
                 Prefix(23, True, None, None, True, end="Boundary"),
                 Prefix(27, True, None, None, True, end="Contact"),
                 Prefix(23, False, 23, "Unavailable", False, 22, "MissingEye"),
                 Prefix(25, True, 25, "Unavailable", False, 25, "Unbounded"),
                 Prefix(32, True, 32, "Uncertain", False))
        result = coverage(LAYOUTS, [replace(row, test=p, control=p) for row, p in zip(rows, cases)])
        self.assertEqual([result[k] for k in ("directions", "reached", "valid", "uncertain", "delayed",
                                             "early", "missing", "unsupported", "deadline", "opened")],
                         [6, 5, 4, 4, 3, 3, 1, 1, 1, 3])
        rows[0] = replace(rows[0], test=cases[1], control=cases[1])
        self.assertEqual(coverage(LAYOUTS, rows)["label"], "Interrupted")

    def test_technical_failure_never_becomes_a_nontrigger(self):
        rows = matrix(1)
        first = rows[0]
        for change in (dict(control=OPEN), dict(control=BLOCK), dict(same_source=False), dict(same_prefix=False),
                       dict(first_pulse=173), dict(first_action=174), dict(first_position=176),
                       dict(test=replace(BLOCK, end="Fault"))):
            damaged = [replace(first, **change), *rows[1:]]
            before = deepcopy(damaged)
            with self.assertRaises(ValueError):
                coverage(LAYOUTS, damaged)
            self.assertEqual(before, damaged)
        rows[0] = replace(first, first_pulse=174, first_action=175, first_position=176)
        self.assertEqual(coverage(LAYOUTS, rows)["single"], 1)

    def test_separate_wait_mask_and_total_costs(self):
        trial = Outcome("Complete", True, 20, ((1, 0, 0),) * 204)
        groups = {(l, h): dict(Adaptive=trial, Wait23=replace(trial, minimum_m=21),
                               EqualTime=trial, Rate=replace(trial, minimum_m=19))
                  for l, h in product(LAYOUTS, "RL")}
        self.assertIsNone(contrasts(LAYOUTS, matrix(), groups)["wait"]["delayed_loss_m"])
        pairs = matrix(1)
        groups["A", "R"]["Adaptive"] = replace(trial, minimum_m=22, end="Boundary", passed=False,
                                              steps=trial.steps[:174] + ((2, .25, .25),) * 6)
        groups["A", "R"]["EqualTime"] = replace(trial, minimum_m=18, steps=trial.steps[:180] + ((15, 1, 1),)*24)
        pairs[0] = replace(pairs[0], test=replace(BLOCK, delivered=29, end="Boundary"))
        result = contrasts(LAYOUTS, pairs, groups)
        self.assertEqual([result[k]["delayed_loss_m"] for k in ("wait", "mask", "overall")], [[3], [-4], [-3]])
        mask = result["mask"]
        self.assertEqual((mask["lost"], mask["lost_complete"]), (1, 1))
        self.assertEqual(mask["rows"]["A", "R"], dict(common=180, clearance=4, peak=1, effort=.025,
                                                       end=("Boundary", "Complete"), passed=(False, True),
                                                       completed=False, new_failure=True))
        groups["A", "R"]["Adaptive"] = replace(groups["A", "R"]["Adaptive"], steps=((2, 0, 0),) * 180)
        with self.assertRaisesRegex(ValueError, "before decision"):
            contrasts(LAYOUTS, pairs, groups)
        del groups["A", "R"]["Wait23"]
        with self.assertRaises(ValueError):
            contrasts(LAYOUTS, pairs, groups)

    def test_wrong_boundary_late_lock_and_mismatched_control(self):
        span = dict(Low=Decimal(".1875"), High=Decimal(".20"))
        first, last = decision(23, span), decision(24, span)
        side = dict(Shifts=[span, span], Choice=last, Masked=False, FirstUncertain=23, Failure=None,
                    FailedAt=None, InitialBytes=1, DeliveryBytes=0, Elapsed=[1]*24)
        row = dict(Flight="fixture", OffsetPx=0, VerticalPx=0, Adaptive=side, EqualTime=deepcopy(side))
        audit_pair(row, ([first], last))
        for change in (dict(Masked=True), dict(Choice=first), dict(Shifts=[span, dict(Low=0, High=0)])):
            with self.assertRaises(ValueError):
                audit_pair(dict(row, EqualTime=dict(side, **change)), ([first], last))
        side.update(Elapsed=[1]*25, Choice=decision(25, span), Shifts=[span]*3)
        with self.assertRaises(ValueError):
            audit_pair(dict(row, EqualTime=deepcopy(side)), ([first], side["Choice"]))


if __name__ == "__main__":
    unittest.main()
