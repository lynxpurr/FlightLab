"""Observer-only compatibility of four squared distances with one fixed separation."""
from copy import deepcopy
from itertools import product
import unittest

import intent_crossings as crossing
import intent_separation as separation
from intent_choice import drive_bytes, frame
from intent_sense import encode, observation
from intent_split_steps import record


class SeparationTests(unittest.TestCase):
    def test_static_closed_regions_and_outer_boundary(self):
        p = (100, 100)
        for s, allowed in ((100, False), (101, True), (400, True), (401, False)):
            self.assertIs(separation.compatible(p, p, 0, s), allowed)

    def test_fully_constrained_scalars(self):
        for start, stop, length, s in (
            ((100, 400), (100, 400), 400, 300),
            ((100, 400), (400, 100), 100, 900),
            ((100, 900), (900, 100), 1600, 400),
        ):
            for a, b in ((start, stop), (stop, start), (start[::-1], stop[::-1])):
                for delta in (-1, 0, 1):
                    with self.subTest(a=a, b=b, delta=delta):
                        self.assertIs(separation.compatible(a, b, length, s+delta), delta == 0)

    def test_local_steps_do_not_imply_a_single_separation(self):
        row = record("Through", True, 5)
        row["Segments"][0]["Length2"] = 400
        row["Segments"][1]["Length2"] = 100
        for p in row["Distances"][2:]:
            p.update(Tower2=400, Arch2=100)
        self.assertTrue(crossing.review(row)["Segment"]["Arrived"])
        for s, step in ((300, 2), (900, 1)):
            with self.assertRaisesRegex(ValueError, f"step {step}"):
                separation.check_record(row, s)

    def test_all_twenty_hand_histories(self):
        for name, s in (("Through", 300), ("Tangent", 300), ("TowerFirst", 400), ("ArchFirst", 400)):
            for split, end in ((False, 12), (True, 12), (True, 5), (True, 6), (True, 7)):
                row = record(name, split, end)
                before = deepcopy(row)
                self.assertEqual(separation.check_record(row, s), "Consistent")
                self.assertEqual(row, before)

    def test_missing_layers_are_not_consistency_evidence(self):
        row = record("Through", False, 12)
        self.assertEqual(separation.check_record(row, None), "Unknown")
        row["Segments"] = None
        self.assertEqual(separation.check_record(row, 300), "Unknown")
        with self.assertRaisesRegex(ValueError, "step 0"):
            separation.check_record(row, 901)
        row["Distances"] = None
        self.assertEqual(separation.check_record(row, 300), "Unknown")

    def test_known_corruption_not_hidden_by_missing_separation(self):
        row = record("Tangent", True, 6)
        row["Segments"][0]["Step"] = False
        with self.assertRaises(ValueError):
            separation.check_record(row, None)

    def test_degenerate_step_and_impossible_triangle(self):
        for a, b, length in (((100, 400), (101, 400), 0), ((100, 400), (100, 400), 401),
                             ((100, 400), (100, 0), 0)):
            self.assertFalse(separation.compatible(a, b, length, 300))
        # A zero determinant alone also occurs when a principal minor is negative.
        self.assertFalse(separation.compatible((1, 1), (1, 1), 0, 300))

    def test_scalar_types_and_observer_isolation(self):
        for bad in (300.0, True, -1, "300", None):
            values = [100, 400, 100, 400, 400, 300]
            for i in range(len(values)):
                changed = values.copy()
                changed[i] = bad
                with self.assertRaises(ValueError):
                    separation.compatible(changed[:2], changed[2:4], *changed[4:])
        for key in ("Separation2", "Consistent"):
            with self.assertRaises(ValueError):
                drive_bytes(dict(frame([1, 0], -1), **{key: 300}))
            with self.assertRaises(ValueError):
                encode(dict(observation(0, "C", "C"), **{key: 300}), [1, 0], 0)

    def test_projection_and_gram_checks_agree_even_for_bad_triangle_inputs(self):
        for a, b, c, d, length in product((0, 25, 100, 400), repeat=5):
            for s in (100, 101, 300, 400):
                self.assertEqual(separation.compatible((a, c), (b, d), length, s),
                                 separation.projected((a, c), (b, d), length, s))

    def test_sweep(self):
        totals = separation.review()
        self.assertEqual((totals["Checks"], totals["Histories"]), (53091, 20))
        self.assertEqual((totals["Compatible"], totals["Rejected"]), (5302, 47789))
