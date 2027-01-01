"""Hand-counted paired paths, missing evidence and unequal observation times."""
from copy import deepcopy
import unittest

from exploration_pairs import compare


def fixture(end="Complete", xs=(.5, 1.5, 2.5, 3.5)):
    return dict(Pilot="Straight", Environment="Empty", RandomStream="fixture-1", Hz=2,
                Initial=dict(X=.5, Z=.5, Heading=0), BudgetSteps=3, End=end,
                Grid=dict(Origin=[0, 0], Mask=["1111"], CellMeters=1),
                Frames=[[i, x, .5] for i, x in enumerate(xs)])


class PairTests(unittest.TestCase):
    def test_same_horizon_and_reversal(self):
        a, b = fixture(), fixture(xs=(.5, 1.5, .5, 1.5))
        b["Pilot"] = "Return"
        result = compare(a, b)
        self.assertEqual(result["Common"]["Tick"], 3)
        delta = result["Budget"]["Delta"]
        self.assertEqual(delta, result["Common"]["Delta"])
        self.assertEqual((delta["Coverage"], delta["RevisitFraction"]), (-.5, 2/3))
        self.assertEqual(compare(b, a)["Common"]["Delta"], {k: -v for k, v in delta.items()})

    def test_no_padding_and_no_future_leak(self):
        a, b = fixture("Contact", (.5, 2.5)), fixture()
        original = deepcopy(b)
        r = compare(a, b)
        self.assertEqual(r["Budget"]["Delta"]["Covered"], 1)
        self.assertEqual(r["Common"]["Delta"]["Covered"], -1)
        self.assertEqual(r["Common"]["Right"]["End"], "Prefix")
        self.assertEqual(r["Common"]["Tick"], 1)
        self.assertEqual(r["Budget"]["Left"]["Seconds"], .5)
        self.assertEqual(sum(v["Seconds"] for v in r["Budget"]["Left"]["Visits"]), .5)
        self.assertEqual(b, original)
        b["Frames"][-1][1] = .5
        self.assertEqual(compare(a, b)["Common"], r["Common"])
        self.assertNotEqual(compare(a, b)["Budget"], r["Budget"])
        self.assertEqual(compare(b, a)["Common"]["Delta"]["Covered"], 1)

    def test_terminal_at_start_differs_from_missing(self):
        for reason in ("Fault", "Exit", "Takeover", "Contact"):
            r = compare(fixture(), fixture(reason, (.5,)))
            self.assertEqual(r["RightEnd"], reason)
            self.assertEqual(r["Common"]["Tick"], 0)
            self.assertEqual(r["Budget"]["Right"]["Covered"], 1)
            self.assertIsNone(r["Budget"]["Delta"]["NewPerKm"])
            self.assertIsNone(r["Common"]["Delta"]["RevisitFraction"])
        r = compare(fixture(), fixture("Missing", ()))
        self.assertIsNone(r["Common"])
        self.assertIsNone(r["Budget"]["Delta"])
        self.assertIsNone(r["Budget"]["Right"])
        self.assertEqual(r["Budget"]["Left"]["Steps"], 3)
        self.assertEqual(r["RightEnd"], "Missing")

    def test_boundary_and_last_tick_contact(self):
        r = compare(fixture("Boundary", (.5, 4.5)), fixture("Contact"))
        self.assertEqual(r["Common"]["Left"]["OutsideSeconds"], .0625)
        self.assertEqual(r["Common"]["Right"]["OutsideSeconds"], 0)
        self.assertEqual(r["RightEnd"], "Contact")

    def test_reject_mismatched_conditions(self):
        for k, value in (("Hz", 1), ("Grid", dict(fixture()["Grid"], Mask=["1110"])),
                         ("RandomStream", "other"), ("Environment", "wind"),
                         ("BudgetSteps", 4), ("Initial", dict(fixture()["Initial"], Heading=1))):
            with self.subTest(k=k), self.assertRaisesRegex(ValueError, k):
                compare(fixture(), fixture("Fault") | {k: value})

    def test_refuse_bad_horizon_and_corruption_beyond_common_prefix(self):
        for bad in (fixture(xs=(.5,)), fixture("Exit", (.5,)*5), fixture("Missing"),
                    fixture("Unknown"), fixture("Fault", ()), fixture() | {"Hz": True},
                    fixture(xs=(1, 1, 1, 1))):
            with self.assertRaises(ValueError):
                compare(bad, fixture())
        bad = fixture()
        bad["Frames"][-1][0] = 2
        with self.assertRaisesRegex(ValueError, "tick"):
            compare(fixture("Takeover", (.5,)), bad)
