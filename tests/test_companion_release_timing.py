"""Timing interventions can change encoding at the boundary, never earlier observations."""
from copy import deepcopy
import unittest

from companion_clock_alignment import events
from companion_release_reference import key
from companion_release_timing import boundary, summarize
from companion_search_readout_audit import schedule


def record():
    a = []
    for i in range(97):
        marker = dict(Visible=i in (0, 2), Azimuth=.5 if i in (0, 2) else 0, Elevation=0)
        a.append(dict(Tick=6*i, Original=marker, Delivered=marker, Signal=[int(i < 92)],
                      Own=dict(Bank=0, BodyRate=dict(Y=0, Z=0)), Applied=dict(Roll=0, Yaw=-1 if i < 92 else 0)))
    return dict(A=a, B=deepcopy(a), Distance=[200]*583, Heading=[3]*583, Frames=[[1]]*583, End="Contact")


class ReleaseTimingTests(unittest.TestCase):
    def test_schedule_and_key_depend_on_local_duration(self):
        log = record()["A"]
        for n in (89, 90, 91):
            t = n+2
            self.assertEqual(events(log, windows=n)["Released"], t*6)
            self.assertIsNone(events(log[:t], windows=n)["Released"])
            modes = list(schedule(log, windows=n))
            self.assertEqual(modes[t-1], (1, -1, False))
            self.assertEqual(modes[t], (None, None, False))
        basis = dict(Key="H03", Pilot="Direct")
        self.assertEqual(key(basis, "DQ", 90), "H03-Release-Both-Stop-Both")
        self.assertEqual(key(basis, "TC", 89), "H03-SearchReadout-Timing-89")
        self.assertEqual(key(basis, "DC", 91), "H03-SearchReadout-DC-Timing-91")

    def test_signal_can_change_at_first_switch_but_state_must_match(self):
        for n in (89, 91):
            ref = record()
            clocks = {s: events(ref[s]) for s in "AB"}
            other = deepcopy(ref)
            i = min(n, 90)+2
            for s in "AB":
                other[s][i]["Signal"] = [int(n == 91)]
                other[s][i]["Applied"]["Yaw"] = -int(n == 91)
            other["Frames"][i*6+1] = [2]
            self.assertEqual(boundary(ref, other, clocks, n, None)["FirstApplied"], i*6+1)
            other["Frames"][i*6] = [2]
            with self.assertRaisesRegex(ValueError, "premature"):
                boundary(ref, other, clocks, n, None)
            other["Frames"][i*6] = [1]
            other["A"][i]["Applied"]["Yaw"] = .3
            with self.assertRaisesRegex(ValueError, "first timing command"):
                boundary(ref, other, clocks, n, None)
            other["A"][i]["Delivered"] = dict(Visible=True)
            with self.assertRaisesRegex(ValueError, "observation"):
                boundary(ref, other, clocks, n, None)

    def test_later_seat_cannot_change_early(self):
        ref = record()
        clocks = dict(A=dict(Returned=12), B=dict(Returned=24))
        other = deepcopy(ref)
        other["A"][91]["Applied"]["Yaw"] = 0
        other["B"][91]["Signal"] = [0]
        with self.assertRaisesRegex(ValueError, "peer"):
            boundary(ref, other, clocks, 89, None)
        with self.assertRaisesRegex(ValueError, "before possible"):
            boundary(ref, other, {s: dict(Returned=None) for s in "AB"}, 89, None)

    def test_keep_original_visibility_strata_and_incomplete_pairs(self):
        pairs = [dict(ReferenceVisibility=a, Visibility=b, Status=s) for a, b, s in
                 (("AlwaysOne", "Recovered", "Lost"), ("AlwaysOne", "AlwaysOne", "Gained"),
                  ("Never", "NoRelease", "Incomplete"))]
        stats = summarize(pairs)
        self.assertEqual(stats["ByReference"]["AlwaysOne"], {"Lost": 1, "Gained": 1})
        self.assertEqual(stats["BothAlwaysOne"], {"Gained": 1})
        self.assertEqual(stats["Visibility"]["Never->NoRelease"], 1)
