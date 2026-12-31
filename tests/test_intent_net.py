import unittest
from copy import deepcopy
from itertools import product

import intent_net as net


X = ("P", "P", "R", "R")
Y = ("R", "R", "P", "P")
Z = ("P",)*4


class PairedNetTests(unittest.TestCase):
    def example(self, normal=X, shuffle=X, silent=X, rule="ATower"):
        return net.example(rule, normal, shuffle, silent)

    def test_same_normal_cannot_take_both_extremes(self):
        rows = self.example()
        for scope, values, count in (("Independent", range(-4, 5), 61),
                                     ("WithinMode", (-4, 0, 4), 7),
                                     ("Shared", (0,), 1)):
            with self.subTest(scope=scope):
                report = net.review("ATower", rows, scope=scope)
                expected = [(x, y) for x, y in product(values, repeat=2) if abs(x-y) <= 4]
                self.assertEqual(report["Nets"], expected)
                self.assertEqual(len(expected), count)
                self.assertEqual(report["Planned"], 4)
                self.assertEqual(report["Status"], "Consistent")
                self.assertEqual(report["Missing"], [])

    def test_two_upper_bounds_need_incompatible_separations(self):
        rows = self.example(Z, X, Y)
        mixed = net.review("ATower", rows, scope="WithinMode")
        self.assertEqual(mixed["Nets"], [(-2, -2), (-2, 2), (2, -2), (2, 2)])
        shared = net.review("ATower", rows, scope="Shared")
        self.assertEqual(shared["Nets"], [(-2, 2), (2, -2)])

    def test_net_can_skip_zero_and_intermediate_values(self):
        report = net.review("ATower", self.example(X, Y, X), scope="Shared")
        self.assertEqual(report["Nets"], [(-4, 0), (4, 0)])

    def test_missing_normal_only_completed_once(self):
        for rule, expected in (("ATower", [(-1, -1), (0, 0)]), ("AArch", [(0, 0), (1, 1)])):
            rows = self.example(("Missing", "P3", "R", "R"), rule=rule)
            result = net.review(rule, rows, scope="Shared")
            self.assertEqual(result["Status"], "Incomplete")
            self.assertEqual(result["Missing"], ["Normal.AL"])
            self.assertEqual(result["Nets"], expected)
            self.assertEqual(result["Planned"], 4)

    def test_missing_everywhere_gives_bounds_only(self):
        rows = self.example(*[("Missing",)*4]*3)
        for scope in ("Independent", "WithinMode", "Shared"):
            result = net.review("ATower", rows, scope=scope)
            self.assertEqual(len(result["Nets"]), 61)
            self.assertEqual(len(result["Missing"]), 12)
            self.assertEqual(result["Status"], "Incomplete")

    def test_incompatible_separations_across_conditions(self):
        rows = self.example(("P3", *X[1:]), ("P9", *X[1:]), ("Missing", *X[1:]))
        self.assertTrue(net.review("ATower", rows, scope="WithinMode")["Nets"])
        result = net.review("ATower", rows, scope="Shared")
        self.assertEqual(result["Status"], "Contradiction")
        self.assertEqual(result["Missing"], ["Silent.AL"])
        self.assertEqual(result["Nets"], [])

    def test_incompatible_cells_only_independent_is_possible(self):
        rows = self.example(("P3", "P9", "R", "R"))
        self.assertTrue(net.review("ATower", rows, scope="Independent")["Nets"])
        for scope in ("WithinMode", "Shared"):
            self.assertEqual(net.review("ATower", rows, scope=scope)["Status"], "Contradiction")

    def test_each_row_uses_its_own_termination_even_at_shared_separation(self):
        rows = self.example(("P3", *X[1:]))
        rows["Silent"]["BL"]["Reason"] = "Takeover"
        self.assertEqual(net.review("ATower", rows, scope="Shared")["Nets"], [(0, 1)])

    def test_shared_separation_does_not_force_same_endpoint_or_motion(self):
        rows = self.example(("P3", *X[1:]))
        rows["Normal"]["AL"]["Readings"]["Segments"][-1]["Length2"].append(0)
        result = net.review("ATower", rows, scope="Shared")
        self.assertEqual(result["Status"], "Consistent")
        self.assertEqual(result["Nets"], [(-1, -1), (0, 0)])

    def test_impossible_local_geometry_is_not_missing(self):
        rows = self.example()
        rows["Shuffle"]["BR"]["Readings"]["Segments"][-1]["Length2"] = [50000]
        report = net.review("ATower", rows, scope="Independent")
        self.assertEqual(report["Status"], "Contradiction")
        self.assertEqual(report["Missing"], [])
        self.assertEqual(report["Nets"], [])

    def test_reject_wrong_origin_missing_row_and_extra_outcome(self):
        for change in (lambda r: r["Silent"].update(AL=r["Normal"]["AL"]),
                       lambda r: r["Shuffle"].update(AL=r["Shuffle"]["AR"]),
                       lambda r: r["Normal"]["BR"].update(Cue=[1, 0]),
                       lambda r: r["Silent"]["AL"].update(Rule="AArch"),
                       lambda r: r["Normal"].pop("AR"), lambda r: r.pop("Normal"),
                       lambda r: r.update(Free=r["Silent"]),
                       lambda r: r["Shuffle"]["AL"].update(Hit=True)):
            rows = self.example()
            change(rows)
            with self.assertRaises(ValueError):
                net.review("ATower", rows, scope="Independent")

    def test_require_explicit_scope_and_known_rule(self):
        rows = self.example()
        with self.assertRaises(TypeError):
            net.review("ATower", rows)
        with self.assertRaises(ValueError):
            net.review("ATower", rows, scope="Auto")
        with self.assertRaises(ValueError):
            net.review("Other", rows, scope="Shared")

    def test_does_not_mutate_inputs_or_depend_on_iteration_order(self):
        rows = self.example(X, Y, ("Missing", *Z[1:]))
        original = deepcopy(rows)
        for scope in ("Independent", "WithinMode", "Shared"):
            result = net.review("ATower", rows, scope=scope)
            reordered = {m: dict(reversed(arm.items())) for m, arm in reversed(rows.items())}
            self.assertEqual(result, net.review("ATower", reordered, scope=scope))
        self.assertEqual(rows, original)

    def test_all_three_scopes_against_independent_truth_table(self):
        totals = net.sweep()
        self.assertEqual(totals["Checks"], 3000)
        self.assertEqual(totals["Contradiction"], 2*4*(5**3 - (2*4**3-3**3)))
