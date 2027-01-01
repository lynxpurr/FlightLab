"""Event alignment counterexamples, with physical ticks distinct from decision windows."""
from copy import deepcopy
import unittest

from companion_clock_alignment import align, compare, events, overlap


def samples(bits):
    return [dict(Tick=6*i, Original={}, Delivered=dict(Visible=bool(int(bit))), Own={},
                 Applied=dict(Roll=0, Yaw=0, Pitch=0, Thrust=0), Signal=[0], Pulses=[0])
            for i, bit in enumerate(bits)]


class AlignmentTests(unittest.TestCase):
    def test_opening_occlusion_adjacent_visible_samples_and_release_boundary(self):
        x = samples("001101" + "0"*90)
        self.assertEqual(events(x), dict(Lost=24, Returned=30, Released=570))
        self.assertIsNone(events(x[:-1])["Released"])
        self.assertIsNone(events(x[:5])["Returned"])
        self.assertIsNone(events(samples("0011"))["Lost"])
        x[2]["Tick"] += 1
        with self.assertRaises(ValueError):
            events(x)

    def test_same_tick_and_two_orders_with_reversal(self):
        d, t = [10, 8], [11, 9]
        sync = align(d, t, 1, 1)
        self.assertEqual((sync["Own"], sync["AtDirect"], sync["AtTeacher"]), (-1, -1, -1))
        self.assertFalse(sync["SignReversal"])
        x, y = align(d, t, 0, 1), align(t, d, 1, 0)
        self.assertEqual((x["TickDelta"], x["Own"], x["AtDirect"], x["AtTeacher"]), (-1, 1, -1, -1))
        self.assertEqual((x["DirectDrift"], x["TeacherDrift"]), (2, 2))
        self.assertTrue(x["SignReversal"] and y["SignReversal"])
        self.assertEqual(y["Own"], -x["Own"])
        self.assertEqual(y["TickDelta"], 1)

    def test_missing_event_or_early_end_does_not_erase_other_contrasts(self):
        x = align([10], [11, 9], 0, 1)
        self.assertEqual((x["Own"], x["AtDirect"], x["AtTeacher"]), (1, -1, None))
        self.assertIsNone(x["SignReversal"])
        y = align([10], [11, 9], 0, None)
        self.assertEqual(y["AtDirect"], -1)
        self.assertIsNone(y["Own"])
        self.assertIsNone(y["TickDelta"])

    def test_only_common_turn_steps_with_both_endpoints_and_recrossing(self):
        def seat(a, b, c, d):
            return dict(Returned=dict(DirectTick=a, TeacherTick=b), Released=dict(DirectTick=c, TeacherTick=d))
        seats = dict(A=seat(0, 1, 5, 6), B=seat(2, 1, 6, 7))
        d, t = [10, 14, 9, 9, 11, 10, 0, 0], [10]*8
        row = overlap(d, t, seats)
        self.assertEqual((row["Start"], row["Stop"], row["Minimum"], row["Maximum"]), (2, 5, -1, 1))
        self.assertEqual((row["LastNegative"], row["FirstNonnegative"], row["NegativeAgain"]), (3, 4, False))
        d[3:6] = [10, 9, 9]
        self.assertTrue(overlap(d, t, seats)["NegativeAgain"])
        self.assertIsNone(overlap(d[:5], t, seats))
        for tick in (None, 6):
            seats["B"]["Returned"]["TeacherTick"] = tick
            self.assertIsNone(overlap(d, t, seats))

    def test_each_seat_uses_its_own_clock_and_input_prefix(self):
        t = dict(Key="T", Frames=[[0]]*25, Distance=[100]*25, Heading=[0]*25,
                 A=samples("1010"), B=samples("1101"))
        d = deepcopy(t)
        d["Key"] = "D"
        d["B"][1]["Applied"]["Yaw"] = 1
        d["B"][2]["Delivered"]["Visible"] = True
        d["Distance"][7] = 99
        row = compare(d, t)
        self.assertEqual(row["A"]["Returned"]["DirectTick"], 12)
        self.assertEqual(row["B"]["Returned"]["TeacherTick"], 18)
        self.assertIsNone(row["B"]["Returned"]["DirectTick"])
        self.assertEqual(row["B"]["FirstLateral"], 6)
        self.assertEqual(row["FirstDifference"]["FirstGeometry"], 7)
        for key in ("Signal", "Delivered", "Own", "Pulses"):
            bad = deepcopy(d)
            bad["A"][1][key] = None
            with self.assertRaises(ValueError):
                compare(bad, t)
        d["Frames"][6] = [1]
        with self.assertRaises(ValueError):
            compare(d, t)
