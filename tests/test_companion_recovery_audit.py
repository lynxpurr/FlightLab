"""Small, independent counterexamples for the paired MA-04 observer."""
from copy import deepcopy
import unittest

from companion_recovery_audit import (clock, contrast, describe, heading, journal, point,
                                      references, tail, verify_vertical)


def track(stop=7200):
    return dict(Distance=[250.] * (stop + 1), Heading=[15.] * (stop + 1))


def sample(tick, bearing=None):
    return dict(Tick=tick, Delivered=dict(Visible=bearing is not None), Signal=[bearing or 0],
                Pulses=[round(max(0, bearing or 0) * 8), round(max(0, -(bearing or 0)) * 8)],
                Applied=dict(Yaw=bearing or 0))


class RecoveryTests(unittest.TestCase):
    def test_journal_missing_reordered_extra_and_damaged(self):
        rows = [b'{"Key":"A"}\n', b'{"Key":"B"}\n']
        self.assertEqual(len(journal(iter(rows), ["A", "B"])), 2)
        with self.assertRaisesRegex(ValueError, "changed gap journal"):
            journal(iter(rows), ["A", "B"], "wrong digest")
        for bad in (rows[:1], rows[::-1], rows + rows, [rows[0], rows[1][:-1]]):
            with self.assertRaises(ValueError):
                journal(iter(bad), ["A", "B"])

    def test_orientation_and_seat_identity(self):
        ref = next(references())
        self.assertEqual(ref["Layout"]["Name"], "H02")
        a = [sample(0, .1), sample(6), sample(12, .1)]
        b = [sample(0, -.2), sample(6), sample(12), sample(18, -.2)]
        self.assertEqual(clock(a, 190), dict(Returned=12, Released=552, S=1152, R=1272))
        self.assertEqual(clock(b, 390)["R"], 2478)
        self.assertEqual(clock(b + [sample(24), sample(30, -.1)], 190)["R"], 1278)
        for rows in (a[1:], a[::-1], a + [sample(24)], a[:2]):
            with self.assertRaises(ValueError):
                clock(rows, 190)
        left = dict(A=a, B=b, **track(18))
        for bad in (dict(left, A=b, B=a), dict(left, B=a)):
            with self.assertRaises(ValueError):
                contrast(left, bad, 12)
        # Both seats return simultaneously, but only one orientation is valid.
        for name, sign in (("H02", 1), ("H02Mirror", -1)):
            self.assertEqual(next(x["Layout"]["Mirror"] for x in references()
                                  if x["Layout"]["Name"] == name), sign == -1)
            with self.assertRaises(ValueError):
                journal(iter([('{"Key":"' + name + '"}\n').encode()]), [name + "Mirror"])

    def test_hidden_zero_silent_and_delayed_pulse(self):
        rows = [sample(0, .2), sample(6), sample(12, 0), sample(18, -.0625), sample(24, -.125)]
        for i, expected in enumerate(("Hidden", "Zero", "Silent", "Pulse"), 1):
            info = describe(rows, i * 6)
            self.assertEqual(info["AtR"], expected)
            self.assertEqual(info["FirstVisible"], max(12, i * 6))
            self.assertEqual(info["FirstNonzero"], max(18, i * 6))
            self.assertEqual(info["FirstPulse"], 24)
        self.assertEqual(describe(rows, 30)["AtR"], "Missing")
        self.assertIsNone(describe(rows[:-1], 18)["FirstPulse"])

    def test_effect_is_after_sample_and_observed_geometry_can_lag(self):
        ref = dict(A=[sample(0), sample(6), sample(12)], B=[sample(0), sample(6), sample(12)], **track(18))
        gap = deepcopy(ref)
        gap["B"][1] = sample(6, -.5)
        gap["Heading"][9] = 14
        gap["Distance"][10:13] = [247] * 3
        diff = contrast(ref, gap, 6)
        self.assertEqual((diff["A"], diff["B"], diff["FirstApplied"], diff["FirstGeometry"]), (None, 6, 7, 9))
        self.assertEqual(point(ref, gap, 6)["Distance"]["Delta"], 0)
        self.assertEqual(point(ref, gap, 12)["Distance"]["Delta"], -3)
        with self.assertRaises(ValueError):
            contrast(ref, gap, 12)
        gap["Distance"][6] -= .1
        with self.assertRaises(ValueError):
            contrast(ref, gap, 6)

    def test_early_end_never_fills_missing_endpoints(self):
        ref, cut = track(), track(7199)
        self.assertIsNone(point(ref, cut, 7200)["Distance"])
        self.assertTrue(point(ref, cut, 7200)["Missing"])
        self.assertIsNone(tail(cut, "Boundary")["Margin"])
        self.assertFalse(tail(ref, "Contact")["Pass"])
        self.assertFalse(tail(ref, "Fault")["Pass"])
        with self.assertRaises(ValueError):
            tail(cut, "Complete")
        cut["Heading"].pop()
        with self.assertRaises(ValueError):
            tail(cut, "Boundary")

    def test_peaks_are_not_same_tick_differences(self):
        x, y = track(), track()
        x["Distance"][6601] = 251
        y["Distance"][6602:6604] = [252, 252]
        a, b = tail(x, "Complete"), tail(y, "Complete")
        self.assertEqual((a["PeakTick"], b["PeakTick"], b["Far"]), (6601, 6602, 2))
        self.assertEqual(a["Margin"] - b["Margin"], 1)
        self.assertEqual(point(x, y, 6602)["Distance"]["Delta"], 2)

    def test_wrap_equality_and_broken_streak(self):
        self.assertEqual([heading(*ab) for ab in ((179, -179), (359, 1), (90, 105))], [2, 2, 15])
        data = track()
        data["Distance"][6600] = 60
        data["Heading"][6599] = 16
        info = tail(data, "Complete", 6599)
        self.assertTrue(info["Pass"])
        self.assertEqual((info["FirstStart"], info["FirstConfirmed"], info["Margin"]), (6600, 7200, 0))
        data["Distance"][6600] -= .01
        data["Heading"][7200] += .01
        info = tail(data, "Complete", 6599)
        self.assertEqual((info["Near"], info["Angle"], info["Pass"], info["FirstStart"]), (1, 1, False, None))

    def test_vertical_control_tamper(self):
        row = dict(Own=dict(Height=600, Climb=0, BodyRate=dict(X=0), Airspeed=100, Throttle=.12810223),
                   Raw=dict(Pitch=0, Thrust=0))
        verify_vertical(row)
        for field in ("Pitch", "Thrust"):
            with self.assertRaises(ValueError):
                verify_vertical(dict(row, Raw=row["Raw"] | {field: .01}))
