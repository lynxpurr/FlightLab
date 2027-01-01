"""Timing and attribution counterexamples for post-release encoder suppression."""
import unittest

from companion_stop_search_audit import encoding, ending


class StopSearchTests(unittest.TestCase):
    def test_missing_bearing_on_release_and_after_later_loss(self):
        ref = [-.2, -1, .3, 1, 1, -.4, -1]
        info = dict(Bearing=[-.2, -1, .3, 1, 0, -.4, 0], Assisted=[6, 18], FirstDifferentSample=24, PostWindows=0)
        seen = {0, 12, 30}
        self.assertEqual(encoding(info, ref, seen, "LastSide", 24, 24, 37), 24)
        for index, value in ((3, 0), (4, 1), (6, -1)):
            values = info["Bearing"].copy()
            values[index] = value
            with self.assertRaisesRegex(ValueError, "invisible bearing"):
                encoding(info | dict(Bearing=values), ref, seen, "LastSide", 24, 24, 37)
        with self.assertRaisesRegex(ValueError, "search clock"):
            encoding(info | dict(Assisted=[6, 18, 24]), ref, seen, "LastSide", 24, 24, 37)

    def test_direction_sign_and_exact_search_limit(self):
        for mode, sign in (("FixedLeft", -1), ("LastSide", 1), ("FixedRight", 1)):
            values = [.1] + 600 * [sign] + [0]
            info = dict(Bearing=values, Assisted=list(range(6, 3601, 6)), FirstDifferentSample=None, PostWindows=1)
            self.assertIsNone(encoding(info, values, {0}, mode, None, 3600, 3612))
            values[-1] = sign
            with self.assertRaisesRegex(ValueError, "invisible bearing"):
                encoding(info, values, {0}, mode, None, 3600, 3612)

    def test_return_at_cutoff_delays_first_effect(self):
        values = [0, .1, 1, -.2, 0]
        info = dict(Bearing=values, Assisted=[12], FirstDifferentSample=24, PostWindows=0)
        ref = [0, .1, 1, -.2, -1]
        self.assertEqual(encoding(info, ref, {6, 18}, "LastSide", 18, 18, 30), 24)
        with self.assertRaisesRegex(ValueError, "first bearing"):
            encoding(info | dict(FirstDifferentSample=18), ref, {6, 18}, "LastSide", 18, 18, 30)

    def test_first_success_can_end_before_terminal_success(self):
        spans = [dict(Last=100, Intervals=1), dict(Last=1800, Intervals=600), dict(Last=7200, Intervals=721)]
        post = dict(Spans=dict(Joint=spans), VisibleA=0, VisibleB=300)
        self.assertEqual(ending(post, 7200), dict(success=1, first_to_end=0, last_to_end=1, one_sided=1))
        spans[-1]["Intervals"] = 599
        self.assertEqual(ending(post, 7200)["last_to_end"], 0)
