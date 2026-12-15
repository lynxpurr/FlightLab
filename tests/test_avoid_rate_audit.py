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
