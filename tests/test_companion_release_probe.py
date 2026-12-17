"""Test first common release boundary and local decoders without a simulator."""
import unittest

from companion_release_probe import alternatives, probe


def sample(az, visible=True):
    return dict(Delivered=dict(Azimuth=az, Elevation=0, Visible=visible),
                Own=dict(Bank=0, BodyRate=dict(Y=0, Z=0)), Applied=dict(Roll=0, Yaw=0))


class ProbeTests(unittest.TestCase):
    def test_signed_ties_bank_limit_and_first_side(self):
        weights = dict(Roll=[1, 0, 0, 0, 0], Yaw=[-1, 0, 0, 0, 0])
        for side in (-1, 1):
            row = sample(side*.0625)
            row["Own"]["Bank"] = 2*side
            stopped, turning = alternatives(row, -side, weights)
            self.assertEqual(stopped, (0, 0))
            self.assertEqual(turning, (-side, side))
            row["Delivered"]["Azimuth"] = .1875*side
            self.assertEqual(alternatives(row, 0, weights)[0], (.25*side, -.25*side))

    def test_only_first_seat_at_risk_and_no_future_samples_needed(self):
        run = dict(A=[sample(.5)]+[sample(0, False) for _ in range(92)], B=[], Distance=[100]*559)
        clocks = dict(A=dict(Returned=12), B=dict(Returned=24))
        run["A"][91]["Applied"]["Yaw"] = -1
        for early in (89, 90):
            row = probe(run, clocks, early, None)
            self.assertEqual(row["Tick"], 12+early*6)
            self.assertEqual(list(row["Seats"]), ["A"])
            self.assertEqual(row["Status"], "Changed")
            self.assertEqual(row["Seats"]["A"]["Early"], (0, 0))
        run["A"][91]["Applied"]["Yaw"] = 1
        with self.assertRaisesRegex(ValueError, "recorded"):
            probe(run, clocks, 89, None)

    def test_zero_direction_early_stop_and_no_return(self):
        log = [sample(0) for _ in range(93)]
        run = dict(A=log, B=log, Distance=[100]*553)
        clocks = dict(A=dict(Returned=12), B=dict(Returned=12))
        self.assertEqual(probe(run, clocks, 89, None)["Status"], "Same")
        self.assertEqual(probe(run, clocks, 90, None)["Status"], "Unavailable")
        self.assertIsNone(probe(run, {s: dict(Returned=None) for s in "AB"}, 89, None)["Tick"])
        with self.assertRaisesRegex(ValueError, "adjacent"):
            probe(run, clocks, 91, None)
