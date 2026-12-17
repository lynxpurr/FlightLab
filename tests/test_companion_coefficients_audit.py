"""Counterexamples for matched exchanges of two frozen lateral readouts."""
from copy import deepcopy
import unittest

from companion_coefficients_audit import (compare_runs, compare_scores, conditions,
                                          history_effects, match_entry)


def item(mode="Both", pilot="Direct", margin=2, cost=-3):
    def score(m):
        return dict(Terminal=dict(Margin=m, Pass=m is not None and m >= 0))
    return dict(Pilot=pilot, Layout="H04", Mode=mode, Delay=190, Full=score(margin),
                Gap=score(None if cost is None else margin+cost), DeltaMargin=cost)


class CoefficientTests(unittest.TestCase):
    def test_identity_includes_history_direction_time_representation_and_arm(self):
        p = item()
        key = "H04-Dual-Direct-LastSide-Both-Coefficients-Teacher-190-Both-Gap"
        basis, after = conditions(p)
        self.assertEqual(after, "Teacher")
        match_entry(key, basis, after, 190, "Both", "Gap")
        for word, wrong in (("H04", "H04Mirror"), ("Teacher", "Direct"), ("190", "390"),
                            ("-Both-Gap", "-Body-Gap"), ("Gap", "Full"), ("Direct", "Teacher")):
            with self.assertRaises(ValueError):
                match_entry(key.replace(word, wrong), basis, after, 190, "Both", "Gap")
        with self.assertRaises(ValueError):
            conditions(dict(p, Layout="H01"))

    def test_compare_preserves_recovery_inputs_and_earlier_clock(self):
        def sample(t):
            return dict(Tick=t, Original={}, Delivered={}, Own={}, Signal=[.25], Pulses=[2, 0],
                        Applied=dict(Yaw=.1))
        x = dict(A=[sample(0), sample(6), sample(12)], B=[sample(0), sample(6), sample(12)],
                 Frames=[[1]]*19, Distance=[100]*19, Heading=[15]*19)
        y = deepcopy(x)
        y["A"][1]["Applied"] = dict(Yaw=.11)
        y["Distance"][8] = 101
        diff = compare_runs(x, y, 6)
        self.assertEqual((diff["FirstApplied"], diff["FirstGeometry"]), (7, 8))
        for field in ("Original", "Own", "Delivered", "Signal", "Pulses"):
            bad = deepcopy(y)
            bad["A"][1][field] = None
            with self.assertRaises(ValueError):
                compare_runs(x, bad, 6)
        with self.assertRaises(ValueError):
            compare_runs(x, y, 12)
        y["Frames"][6] = [2]
        with self.assertRaises(ValueError):
            compare_runs(x, y, 6)

    def test_change_in_control_can_reverse_the_margin_conclusion(self):
        old, new = item(), item(margin=6, cost=-5)
        d = compare_scores(old, new)
        self.assertEqual((d["Full"], d["Gap"], d["DeltaMargin"]), (4, 2, -2))
        self.assertEqual((d["FullStatus"], d["GapStatus"]), ("Kept", "Gained"))
        with self.assertRaises(ValueError):
            compare_scores(old, dict(new, Layout="H04Mirror"))
        with self.assertRaises(ValueError):
            compare_scores(old, dict(new, DeltaMargin=0))
        missing = compare_scores(old, item(cost=None))
        self.assertIsNone(missing["DeltaMargin"])
        self.assertIsNone(missing["Gap"])

    def test_history_comparison_holds_post_coefficients_fixed(self):
        tt = item(pilot="Teacher", cost=-1)
        dd = item(cost=-3)
        td = dict(item(pilot="Teacher", cost=-2), After="Direct")
        dt = dict(item(cost=-5), After="Teacher")
        rows = history_effects([tt, dd], [td, dt])
        self.assertEqual({r["After"]: r["DeltaMargin"] for r in rows}, {"Teacher": -4, "Direct": -1})
        for wrong in ([td], [td, dt, dt], [td, dict(dt, After="Direct")], [td, dict(dt, Delay=390)]):
            with self.assertRaises(ValueError):
                history_effects([tt, dd], wrong)
