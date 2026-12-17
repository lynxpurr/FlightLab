"""Boundary cases for terminal spans and the two different peak times."""
import unittest

from companion_recovery_tail import bracket, profile


def track(distance=250):
    return dict(Distance=[distance]*7201, Heading=[15]*7201, End="Complete")


class RecoveryTailTests(unittest.TestCase):
    def test_inclusive_band_and_isolated_violations(self):
        x = track()
        x["Distance"][6600] = 60
        self.assertEqual(profile(x)["Joint"]["Intervals"], 600)
        x["Distance"][6601] = 59.99
        x["Distance"][7199] = 250.01
        x["Heading"][6601] = 15.01
        p = profile(x)
        self.assertEqual(p["Far"]["Runs"], [[7199, 7199]])
        self.assertEqual(p["Near"]["Intervals"], 0)
        self.assertEqual(p["Angle"]["Endpoints"], 1)
        self.assertEqual(p["Joint"]["Runs"], [[6600, 6600], [6602, 7198], [7200, 7200]])
        self.assertEqual(p["Joint"]["Intervals"], 596)
        self.assertFalse(p["Pass"])

    def test_left_carry_exact_start_and_right_censoring(self):
        x = track()
        x["Distance"][6598:6602] = [251]*4
        x["Distance"][7200] = 251
        p = profile(x)
        self.assertEqual(p["Far"]["Runs"], [[6600, 6601], [7200, 7200]])
        self.assertEqual(p["FarStart"], 6598)
        self.assertEqual(p["FarShape"], "Split")
        self.assertTrue(p["FarAtEnd"])
        x["Distance"][6599] = x["Distance"][7200] = 250
        p = profile(x)
        self.assertEqual(p["FarStart"], 6600)
        self.assertEqual(p["FarShape"], "Opening")
        self.assertFalse(p["FarAtEnd"])
        self.assertEqual(profile(track(251))["FarShape"], "Entire")

    def test_tied_peaks_and_opposite_signs(self):
        x, y = track(100), track(100)
        x["Distance"][6600:6602] = [201, 201]
        y["Distance"][7200] = 200
        p = bracket(x, y, 1)
        self.assertEqual((p["FullTick"], p["GapTick"]), (6600, 7200))
        self.assertEqual((p["AtFull"], p["PeakDifference"], p["AtGap"]), (-101, -1, 100))
        self.assertTrue(p["Opposite"])
        self.assertFalse(bracket(x, x, 0)["Opposite"])
        with self.assertRaisesRegex(ValueError, "peak difference"):
            bracket(x, y, -1)

    def test_truncation_does_not_create_a_peak_or_a_pass(self):
        x = track(251)
        x["End"] = "Boundary"
        for key in ("Distance", "Heading"):
            x[key].pop()
        p = profile(x)
        self.assertEqual(p["Far"]["Endpoints"], 600)
        self.assertIsNone(p["FarShape"])
        self.assertIsNone(p["FarAtEnd"])
        self.assertFalse(p["Pass"])
        self.assertIsNone(bracket(track(), x, None))
        with self.assertRaises(ValueError):
            bracket(track(), x, 0)
