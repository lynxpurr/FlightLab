"""Independent boundary and mismatch checks for first-search readout exchange."""
from copy import deepcopy
import unittest

from companion_search_readout_audit import compare, compare_event, schedule, verify_seat


def samples(values):
    rows = []
    for i, v in enumerate(values):
        marker = dict(Visible=v is not None, Azimuth=v or 0, Elevation=0, Range=0)
        rows.append(dict(Tick=6*i, Original=marker, Delivered=marker, Signal=[], Pulses=[], Own={}, Applied={}))
    return rows


class SearchReadoutTests(unittest.TestCase):
    def test_acquisition_zero_side_timeout_and_unfinished_search(self):
        rows = samples([None, -.25, 0]+[None]*601)
        states = list(schedule(rows))
        self.assertEqual(states[:3], [(None, None, False)]*3)
        self.assertEqual(states[3:603], [(0, None, True)]*600)
        self.assertEqual(states[-1], (None, None, False))
        self.assertEqual(list(schedule(samples([None]*2))), [(None, None, False)]*2)

    def test_return_stops_exchange_even_when_marker_disappears_again(self):
        rows = samples([-.25, .25, None, -.25]+[None]*90)
        states = list(schedule(rows))
        self.assertEqual(states[2:5], [(1, None, True), (None, 1, False), (-1, 1, False)])
        self.assertEqual(states[92:], [(-1, 1, False), (None, None, False)])

    def test_wrong_readout_on_loss_and_forged_marker(self):
        log = samples([.5, None])
        for i, s in enumerate(log):
            s["Own"] = dict(Bank=0, BodyRate=dict(X=0, Y=0, Z=0), Height=600, Airspeed=100,
                            Climb=0, Throttle=.12810223)
            s["Signal"] = [1 if i else .5, 0, 0, 0, 0, 1-i, 0, 0, 0]
            s["Pulses"] = [8 if i else 4]+[0]*9+[8*(1-i)]+[0]*7
            s["Lateral"] = dict(Roll=0 if i else .23, Yaw=0 if i else .29)
            s["Raw"] = s["Applied"] = dict(**s["Lateral"], Pitch=0, Thrust=0, Brake=False)
        weights = dict(Roll=[0]*5, Yaw=[0]*5)
        frames = [[0, 600, 0, 0, 0, 600, 0, 0]]*13
        self.assertEqual(verify_seat(log, frames, "B", "Teacher", weights), 1)
        for k, value in (("Lateral", dict(Roll=.46, Yaw=.58)), ("Delivered", log[0]["Original"]),
                         ("Pulses", [0]*18)):
            bad = deepcopy(log)
            bad[1][k] = value
            with self.assertRaises(ValueError):
                verify_seat(bad, frames, "B", "Teacher", weights)

    def test_first_loss_prefix_and_later_seat_clock_can_differ(self):
        x = dict(A=samples([.2, None, .2]), B=samples([.2, .2, None]), End="Boundary",
                 Distance=[100]*19, Heading=[0]*19, Frames=[[1]]*19)
        y = deepcopy(x)
        y["A"][1]["Applied"] = dict(Roll=1)
        y["B"][2] = samples([.2]*3)[2]
        result = compare(x, y, dict(A=1, B=0))
        self.assertEqual((result["FirstLoss"], result["AgainstOriginal"]["FirstApplied"]), (6, 7))
        self.assertIsNone(result["B"]["Lost"]["TickDelta"])
        self.assertIsNone(result["MarginChange"])
        for key in ("Signal", "Pulses", "Own", "Delivered"):
            bad = deepcopy(y)
            bad["B"][1][key] = dict(Visible=True, Azimuth=.3) if key == "Delivered" else None
            with self.assertRaises(ValueError):
                compare(x, bad, {})

    def test_intervention_minus_original_is_independent_of_pilot(self):
        info = compare_event([9, 5], [8, 4], 1, 0)
        self.assertEqual((info["Own"], info["AtOriginal"], info["AtExchange"]), (-3, 1, 1))
        self.assertTrue(info["SignReversal"])
