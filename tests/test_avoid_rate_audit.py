"""Synthetic checks for the independent v6 audit."""
from copy import deepcopy
from itertools import product
import unittest

import avoid_rate_audit as audit


def frames():
    # A small symmetric spot around x = 31 with a one-pixel shift in the last eight.
    return [dict(Tick=i * 6, **{side: dict(X=30 + int(i >= 15), Y=31, Width=2, Height=2, Gray="S0tLSw==")
                               for side in ("Left", "Right")}) for i in range(23)]


def fixture():
    def trial(m, passed=True):
        return dict(End="Complete", MinimumM=m, Pass=passed)
    rows = []
    for layout, heading in product(audit.LAYOUTS, (-15, 15)):
        hazard = layout in audit.CONFLICT
        rows.append(dict(Layout=layout, Heading=heading, Conflict=hazard, Decision=None, ExcessTurn=None,
                         Rate=trial(23), Early=trial(23, layout != "Q08"), Drift=trial(21),
                         Wait23=trial(23, hazard), Return=trial(35, hazard)))
    return rows


class RateAuditTests(unittest.TestCase):
    def test_prefix_only_and_disabled_history(self):
        original = frames()
        d = audit.infer(original, True)
        self.assertTrue(d["Suppressed"])
        self.assertLessEqual(d["Shift"]["Low"], 1)
        self.assertGreaterEqual(d["Shift"]["High"], 1)
        self.assertEqual(d, audit.infer(original + [None], True))
        self.assertEqual(audit.infer([], False)["State"], "Unavailable")

    def test_rolling_last_eight_and_fixed_first_eight(self):
        sequence = frames()
        for i in range(23, 32):
            sequence.append(dict(sequence[0], Tick=6 * i))
        for resolution in (128, 256, 512):
            first = audit.infer(sequence, True, 23, resolution)
            last = audit.infer(sequence, True, 32, resolution)
            self.assertTrue(first["Suppressed"])
            self.assertEqual(last["State"], "BelowOrEqual")
            self.assertEqual(last["Shift"]["Low"], -last["Shift"]["High"])
        with self.assertRaises(ValueError):
            audit.infer(sequence, True, 33)

    def test_missing_in_middle_wrong_time_and_unsupported_crop(self):
        for missing in (1, 12, 23):
            images = frames()
            images[missing - 1]["Left"] = None
            self.assertEqual(audit.infer(images, True)["State"], "Unavailable")
        images = frames()
        images[15]["Right"]["X"] = 0
        self.assertFalse(audit.infer(images, True)["Suppressed"])
        images[0]["Tick"] = 6
        with self.assertRaises(ValueError):
            audit.infer(images, True)

    def test_only_whole_applied_windows_after_minimum(self):
        self.assertIsNone(audit.recovery([True] * 126, 1))
        self.assertEqual(audit.recovery([True] * 127, 1), 126)
        self.assertEqual(audit.recovery([True] * 121, 0), 120)
        self.assertIsNone(audit.recovery([True] * 120 + [False], 0))

    def test_half_intensity_can_round_opposite_ways_after_reflection(self):
        def raster(cx, x, data):
            return dict(LeftX=cx, Y=31.5, Radius=24 / 35,
                        Image=dict(Left=dict(X=x, Y=30, Width=3, Height=3, Gray=data)))
        left = raster(29.585714285714285, 28, "AC4AGv9FAC4A")
        right = raster(66.41428571428571, 65, "AC4ARf8ZAC4A")
        self.assertEqual(audit.redraw(left, "Left")[28, 31], 26)
        self.assertEqual(audit.redraw(right, "Left")[67, 31], 25)
        right["Image"]["Left"]["Gray"] = "AC4ARf8aAC4A"
        with self.assertRaisesRegex(ValueError, "re-rendered crop"):
            audit.redraw(right, "Left")

    def test_deadline_refinement_requires_matching_undecided_512_control(self):
        sequence = [dict(frames()[0], Tick=6*i) for i in range(32)]
        choice = audit.infer(sequence, True, 32, 512)
        with self.assertRaisesRegex(ValueError, "deadline control"):
            audit.refine_deadline(sequence, choice)
        # A spot translated by 0.30 px, right on the final decision boundary.
        moved = dict(sequence[0]["Left"], Gray="DnYOdg==")
        for i in range(24, 32):
            sequence[i] = dict(sequence[i], Left=moved, Right=moved)
        choice = audit.infer(sequence, True, 32, 512)
        self.assertEqual(choice["State"], "Uncertain")
        before = deepcopy(choice)
        self.assertEqual([r[0] for r in audit.refine_deadline(sequence, choice)], [1024, 2048])
        self.assertEqual(choice, before)

    def test_phase_decisions_check_lock_equality_and_lost_support(self):
        values = [dict(Window=n, Shift=dict(Low=-.4, High=0), State="Uncertain", Suppressed=False)
                  for n in range(23, 33)]
        row = dict(Readings=values, IfWaiting=values[-1])
        audit.verify_series(row)
        values[1] = dict(Window=24, Shift=dict(Low=0, High=.2), State="BelowOrEqual", Suppressed=False)
        with self.assertRaisesRegex(ValueError, "first decision"):
            audit.verify_series(row)
        row["IfWaiting"] = values[1]
        audit.verify_series(row)
        values[2] = dict(Window=25, Shift=None, State="Unavailable", Suppressed=False)
        with self.assertRaisesRegex(ValueError, "recovered missing eye"):
            audit.verify_series(row)

    def test_grid_refinement_checks_both_edges_and_support_after_decision(self):
        def series(width):
            return dict(Readings=[dict(Window=n, Shift=dict(Low=-width, High=width)) for n in range(23, 33)])
        grid = {(("Q03", level), .125, 0): series(width)
                for level, width in [(512, .02), (128, .04), (256, .03)]}
        audit.verify_refinements(grid)
        for level in (256, 512):
            for span in (dict(Low=-.05, High=.02), dict(Low=-.02, High=.05), None):
                with self.subTest(level=level, span=span):
                    bad = deepcopy(grid)
                    bad[("Q03", level), .125, 0]["Readings"][-1]["Shift"] = span
                    with self.assertRaisesRegex(ValueError, "grid refinement .*window 32"):
                        audit.verify_refinements(bad)
        for row in grid.values():
            row["Readings"][-1]["Shift"] = None
        audit.verify_refinements(grid)

    def test_fixed_wait_requires_exact_release_even_when_pulses_stay_zero(self):
        pulses = [[0] * 18 for _ in range(33)]
        rows = [dict(Tick=i * 6, Waiting=i < 24, Suppressed=i < 24) for i in range(33)]
        audit.check_fixed_wait("Q01", rows, pulses, 24)
        for release in (23, 25):
            with self.assertRaisesRegex(ValueError, "fixed wait clock"):
                audit.check_fixed_wait("Q01", rows, pulses, release)
        for field, value in (("Tick", 150), ("Waiting", True), ("Suppressed", True)):
            corrupted = deepcopy(rows)
            corrupted[24][field] = value
            with self.assertRaisesRegex(ValueError, "tick 144"):
                audit.check_fixed_wait("Q01", corrupted, pulses, 24)
        with self.assertRaisesRegex(ValueError, "fixed wait length"):
            audit.check_fixed_wait("Q01", rows[:-1], pulses, 24)
        pulses[23][0] = 1
        with self.assertRaisesRegex(ValueError, "tick 138"):
            audit.check_fixed_wait("Q01", rows, pulses, 24)

    def test_partial_common_cost_does_not_include_later_steps(self):
        a = audit.Flight("a", "Complete", 2, b"", [], [], [], [(0, 0), (3, .1), (8, .2)], 0, None, None)
        b = audit.Flight("b", "Contact", 0, b"", [], [], [], [(0, 0), (2, .2)], 0, None, None)
        saved = dict(Control="b", Step=1, Current=dict(PeakM=3, Effort=.1), Baseline=dict(PeakM=2, Effort=.2))
        audit.common(a, b, saved)
        saved["Current"]["PeakM"] = 8
        with self.assertRaises(ValueError):
            audit.common(a, b, saved)

    def test_direction_and_clearance_vetoes(self):
        original = fixture()
        self.assertTrue(audit.score(original)["MeetsTarget"])
        for mode in ("Return", "Wait23", "Early"):
            changed = deepcopy(original)
            changed[0][mode]["MinimumM"] += .01
            self.assertFalse(audit.score(changed)["ClearancePass"])
        changed = deepcopy(original)
        changed[0]["Rate"].update(End="Boundary", Pass=False)
        result = audit.score(changed)
        self.assertEqual(result["ImprovedGroups"], 3)
        self.assertEqual(result["Pairs"][0]["AddedFailures"], 1)
        self.assertFalse(result["MeetsTarget"])

    def test_clear_gains_and_unique_mirrors(self):
        rows = fixture()
        rows[-2]["Early"]["Pass"] = True
        self.assertTrue(audit.score(rows)["MeetsTarget"])
        rows[-1]["Early"]["Pass"] = True
        self.assertFalse(audit.score(rows)["MeetsTarget"])
        rows[-1] = rows[-2]
        with self.assertRaises(ValueError):
            audit.score(rows)


if __name__ == "__main__":
    unittest.main()
