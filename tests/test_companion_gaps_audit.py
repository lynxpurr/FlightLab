"""Counterexamples for local interruption endpoints, recovery and terminal counts."""
import unittest

from companion_channels_audit import active_arm
from companion_gaps_audit import after_gap, distance_margin, restoration, terminal_loss


class GapTests(unittest.TestCase):
    def test_exclusive_local_end(self):
        self.assertEqual([active_arm("Bearing", t, 18, 1) for t in (12, 18, 24, 30)],
                         ["Full", "Bearing", "Full", "Full"])
        self.assertEqual(active_arm("Bearing", 60, None, 1), "Full")
        self.assertEqual(active_arm("Bearing", 60, 18, None), "Bearing")

    def test_recovery_requires_an_observation_and_a_nonzero_feature(self):
        gap = dict(RestoreA=6, RestoreB=12, AgainstPermanent=dict(FirstFrame=None))
        blind = dict(Tick=0, Delivered=dict(Visible=False))
        marker = dict(Tick=6, Delivered=dict(Visible=True), Pulses=[0, 0], Signal=[.05])
        run = dict(A=[blind, blind], B=[blind, marker])
        self.assertEqual(after_gap(run, gap, "Direct"), "absent")
        run["A"][1] = marker
        self.assertEqual(after_gap(run, gap, "Direct"), "immediate")
        with self.assertRaisesRegex(ValueError, "restored bearing effect"):
            after_gap(run, gap, "Teacher")
        gap["AgainstPermanent"]["FirstFrame"] = 7
        self.assertEqual(after_gap(run, gap, "Teacher"), "immediate")

    def test_different_clocks_and_no_early_effect(self):
        ref = dict(A=dict(Returned=12), B=dict(Returned=18))
        seat = dict.fromkeys(("Delivered", "Signal", "Pulse", "Readout", "AppliedSample"))
        comparison = dict(FirstFrame=1159, A=seat, B=seat)
        run = dict(Terminal=dict(EndTick=7200), AgainstFull=dict(FirstFrame=None))
        gap = dict(Windows=1, Run=run, AgainstPermanent=comparison, RestoreA=1158, RestoreB=1164)
        restoration(gap, ref, 190, run)
        with self.assertRaisesRegex(ValueError, "local restoration"):
            restoration(dict(gap, RestoreB=1158), ref, 190, run)
        comparison["FirstFrame"] = 1158
        with self.assertRaisesRegex(ValueError, "prefix"):
            restoration(gap, ref, 190, run)

    def test_distance_and_heading_are_separate(self):
        data = dict(Distance=[250]*7201, Heading=[15]*7201)
        self.assertEqual(terminal_loss(data), ())
        self.assertEqual(distance_margin(data), (0, 0, None))
        data["Distance"][6600] = 251
        self.assertEqual(distance_margin(data), (-1, 1, 6600))
        self.assertEqual(terminal_loss(data), ("far",))
        data["Heading"][7200] = 16
        self.assertEqual(terminal_loss(data), ("far", "heading"))
        data["Distance"].pop()
        self.assertEqual(terminal_loss(data), "early end")
        self.assertIsNone(distance_margin(data))
