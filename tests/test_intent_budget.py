"""Hand arithmetic for §12.4.13. No sampled layouts or fitted methods."""
from dataclasses import replace
from fractions import Fraction
from itertools import product
import unittest

import intent_budget as budget
import intent_design as design
import intent_effect as effect
from intent_schedule import Schedule


class BudgetTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.schedule = Schedule(design.read_design())
        cls.plan = cls.schedule.plan
        cls.two = budget.Costs(learned=2, configurations=4, fixed_replays=(1,))

    def test_single_method_keeps_configuration_limit_unknown(self):
        self.assertEqual(budget.account(self.plan, budget.Costs()),
                         dict(Demos=32, Configurations=None, Dev=336, Holdout=504,
                              Slots=872, Steps=10464, Windows=1744))

    def test_adding_methods_does_not_duplicate_demos(self):
        self.assertEqual(budget.account(self.plan, self.two),
                         dict(Demos=32, Configurations=48, Dev=784, Holdout=1176,
                              Slots=1992, Steps=23904, Windows=3984))
        extra = budget.account(self.plan, replace(self.two, configurations=5))
        self.assertEqual((extra["Configurations"], extra["Slots"]), (60, 1992))

    def test_fixed_only_has_no_fits_or_demos(self):
        cost = budget.Costs(learned=0, fixed_replays=(1, 2))
        self.assertEqual(budget.account(self.plan, cost),
                         dict(Demos=0, Configurations=0, Dev=336, Holdout=504,
                              Slots=840, Steps=10080, Windows=1680))

    def test_partial_windows_round_up_per_slot(self):
        for steps, windows in ((1, 1992), (6, 1992), (7, 3984), (12, 3984), (13, 5976)):
            cost = replace(self.two, steps=steps)
            row = budget.account(self.plan, cost)
            self.assertEqual((row["Steps"], row["Windows"]), (steps*1992, windows))

    def test_reject_pseudo_counts_and_no_work(self):
        for fields in (dict(learned=True), dict(learned=-1), dict(learned=0, fixed_replays=()),
                       dict(steps=12.0), dict(steps=0), dict(fixed_replays=(False,)),
                       dict(fixed_replays=(1, 0)), dict(configurations=0), dict(configurations=True),
                       dict(learned=0, configurations=4)):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                budget.account(self.plan, replace(self.two, **fields))

    def test_reject_total_only_rounding_repeated_demos_and_fit_inflation(self):
        case = replace(self.two, steps=13)
        good = budget.account(self.plan, case)
        for field, value in (("Windows", 4316), ("Demos", 64), ("Dev", 1008),
                             ("Configurations", None), ("Slots", 1992.0)):
            with self.subTest(field=field), self.assertRaises(ValueError):
                budget.check_cost(self.plan, case, dict(good, **{field: value}))

    def test_strict_bounds_use_integer_arithmetic(self):
        for n, given in ((12, 10), (18, 14), (24, 19), (36, 28)):
            self.assertEqual(budget.minimum(n, Fraction(3, 4)), given)
        for n in (48, 72):
            self.assertEqual(budget.minimum(n, Fraction(1, 2)), n//2+1)
            self.assertEqual(budget.minimum(n, Fraction(1, 3)), n//3+1)
        self.assertEqual(budget.minimum(10**20, Fraction(1, 10)), 10**19+1)
        for n, q in ((True, Fraction(1)), (0, Fraction(0)), (12, .75),
                     (12, Fraction(-1, 4)), (12, Fraction(5, 4))):
            with self.assertRaises(ValueError):
                budget.minimum(n, q)

    def test_eight_empty_success_comparisons(self):
        result = budget.review()
        self.assertEqual(len(result["Comparisons"]), 8)
        for split, rule, control in product(("Dev", "Holdout"), design.RULES, ("Shuffle", "Silent")):
            row = result["Comparisons"][split, rule, control]
            n, m, p = (12, 24, 48) if split == "Dev" else (18, 36, 72)
            self.assertEqual((row["Cell"], row["AllFour"], row["ChangeCue"], row["ChangeSide"],
                              row["Pairs"]), (n, n, m, m, p))
            self.assertEqual(row["Changed"], p//2 if control == "Shuffle" else p)
            self.assertEqual(row["NetAboveHalf"], p//2+1)
            self.assertEqual(row["NetAboveThird"], p//3+1)
            self.assertEqual(row["CellAboveThreeQuarters"], 10 if n == 12 else 14)
            self.assertEqual(row["DoubleAboveThreeQuarters"], 19 if n == 12 else 28)

    def test_cap_depends_on_reproduction(self):
        for n, changed in ((48, 24), (72, 36)):
            self.assertEqual(budget.net_cap(n, changed, replayed=True), changed)
            self.assertEqual(budget.net_cap(n, changed, replayed=False), n)
            self.assertEqual(budget.net_cap(n, changed, replayed=None), n)
        for changed in (-1, True, 49):
            with self.assertRaises(ValueError):
                budget.net_cap(48, changed, replayed=True)

    def test_wrong_cell_counts_hidden_by_correct_total(self):
        batch = self.schedule.template("Dev", "ATower", "Shuffle", "Success")
        result = effect.analyze_scheduled(self.schedule, batch)
        for cell, delta in (("AL", 1), ("AR", -1)):
            counts = result["DeliveryByCell"][cell]
            counts["Changed"]["Planned"] += delta
            counts["Unchanged"]["Planned"] -= delta
        with self.assertRaises(ValueError):
            budget.check_empty(self.plan, result)

    def test_reject_count_aliases_and_false_summary(self):
        for defect in ("float", "joint", "total", "missing"):
            batch = self.schedule.template("Dev", "ATower", "Shuffle", "Success")
            result = effect.analyze_scheduled(self.schedule, batch)
            if defect == "float":
                result["Pairs"]["Planned"] = 48.0
            elif defect == "joint":
                result["Arms"]["Normal"]["Joint"]["AllFour"]["Success"] = 1
            elif defect == "total":
                result["ByDelivery"]["Changed"]["Planned"] = 48
            else:
                result["DeliveryByCell"]["BL"]["Changed"]["Missing"] = 0
            with self.subTest(defect=defect), self.assertRaises(ValueError):
                budget.check_empty(self.plan, result)

    def test_reject_wrong_joint_denominator_and_nonempty_input(self):
        for defect in ("joint", "score", "metric"):
            metric = "Arrived" if defect == "metric" else "Success"
            batch = self.schedule.template("Holdout", "AArch", "Silent", metric)
            if defect == "score":
                batch["Rows"][0]["Hit"] = False
            result = effect.analyze_scheduled(self.schedule, batch)
            if defect == "joint":
                result["Arms"]["Silent"]["Joint"]["ChangeCue"]["Planned"] = 18
            with self.subTest(defect=defect), self.assertRaises(ValueError):
                budget.check_empty(self.plan, result)
