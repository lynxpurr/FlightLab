"""Physical endpoints, incomplete flights and same-tick signed comparisons."""
import unittest

from companion_recovery_audit import tail
from companion_release_distance import analyze, compare, periods


def flight(ds=None, hs=None, start=3600, end="Complete", key="TC"):
    if ds is None:
        ds = [270]*7201
    if hs is None:
        hs = [0]*len(ds)
    run = dict(Distance=ds, Heading=hs, End=end)
    joint = None if start is None else dict(Counts=dict(Start=start))
    info = dict(Key=key, Joint=joint, Terminal=tail(run, end), Layout="H05", Pilot="Teacher")
    return run, analyze(run, info)


class ReleaseDistanceTests(unittest.TestCase):
    def test_closed_thresholds_reentry_and_multiple_reasons(self):
        ds = [40, 60, 250, 59.9, 200, 250.1, 60]
        hs = [0, 15, 15.01, 16, 0, 20, 15]
        broad = periods(ds, hs, 1, alignment=False)
        both = periods(ds, hs, 1, alignment=True)
        self.assertEqual(broad["Longest"], dict(Start=1, Last=2, Endpoints=2, Exit=["Near", "Angle"]))
        self.assertEqual(both["Longest"]["Exit"], ["Angle"])
        self.assertEqual([s["Start"] for s in both["Spans"]], [1, 4, 6])
        self.assertEqual(both["Spans"][1]["Exit"], ["Far", "Angle"])
        self.assertEqual(both["Suffix"]["Start"], 6)
        self.assertIsNone(both["Confirmed"])

    def test_600_endpoints_cannot_confirm_then_a_single_tick_resets(self):
        ds = [270]*7201
        ds[3600:4200] = [250]*600
        self.assertEqual(flight(ds)[1]["Status"], "TooShort")
        ds[4201:4801] = [60]*600
        self.assertEqual(flight(ds)[1]["Status"], "TooShort")
        ds[4801] = 60
        _, row = flight(ds)
        self.assertEqual(row["Status"], "LostAfterHold")
        self.assertEqual((row["Aligned"]["FirstHeld"], row["Aligned"]["Confirmed"]), (4201, 4801))
        self.assertIsNone(row["Aligned"]["Suffix"])

    def test_final_window_and_pre_release_hold(self):
        ds = [250]*7201
        ds[3599:6601] = [251]*3002
        _, row = flight(ds)
        self.assertEqual(row["Status"], "TooShort")
        self.assertEqual(row["Terminal"]["FirstStart"], 0)
        self.assertIsNone(row["Aligned"]["FirstHeld"])
        ds[6600] = 250
        _, row = flight(ds)
        self.assertEqual(row["Status"], "Pass")
        self.assertEqual(row["Aligned"]["Confirmed"], 7200)
        ds[7200] = 251
        self.assertEqual(flight(ds)[1]["Status"], "TooShort")

    def test_align_at_the_same_endpoint(self):
        ds = [251]*7201
        hs = [15]*7201
        self.assertEqual(flight(ds, hs)[1]["Status"], "NeverClose")
        ds[5000] = 250
        hs[5000] = 15.01
        self.assertEqual(flight(ds, hs)[1]["Status"], "NeverAligned")
        hs[5000] = 15
        self.assertEqual(flight(ds, hs)[1]["Status"], "TooShort")

    def test_incomplete_not_scored_as_distance_failure(self):
        a, x = flight()
        for b, y in (flight([120]*6900, end="Contact"), flight(start=None), flight(start=6606)):
            self.assertIn(y["Status"], ("NoRelease", "Stopped", "LateRelease"))
            pair = compare({"TC": a, "TQ": b}, {"TC": x, "TQ": y}, "TC", "TQ")
            self.assertEqual(pair["Status"], "Incomplete")
            self.assertIsNone(pair["Delta"])

    def test_common_clock_signed_decomposition_and_first_extrema(self):
        ds = [249]*7201
        ds[3600], ds[3606], ds[3620], ds[3621], ds[6600], ds[7100] = 100, 300, 170, 170, 190, 140
        a, x = flight(ds)
        ds = [260]*7201
        ds[3606], ds[6600] = 320, 200
        b, y = flight(ds, start=3606, key="TQ")
        runs, rows = {"TC": a, "TQ": b}, {"TC": x, "TQ": y}
        p = compare(runs, rows, "TC", "TQ")
        self.assertEqual((p["Tick"], p["Status"]), (3606, "Lost"))
        self.assertEqual((p["Before"]["MinimumTick"], p["Before"]["PeakTick"]), (3620, 6601))
        self.assertEqual(p["After"]["MinimumTick"], 6600)
        self.assertEqual(p["Delta"], dict(D=20, C=-10, S=-19, P=11, Margin=-11))
        q = compare(runs, rows, "TQ", "TC")
        self.assertEqual(q["Status"], "Gained")
        self.assertEqual(q["Delta"], {k: -v for k, v in p["Delta"].items()})
        y["Pilot"] = "Direct"
        with self.assertRaisesRegex(ValueError, "pairing"):
            compare(runs, rows, "TC", "TQ")

    def test_reject_inconsistent_old_score(self):
        run, info = flight()
        info["Terminal"]["Pass"] = True
        with self.assertRaisesRegex(ValueError, "terminal score"):
            analyze(run, {k: v for k, v in info.items() if k not in ("DistanceOnly", "Aligned", "Status")})
