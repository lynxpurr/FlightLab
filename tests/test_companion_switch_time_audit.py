"""Counterexamples for signed timing paths and matched MA-04 stages."""
from copy import deepcopy
import unittest

from companion_switch_time_audit import CLOCK, compare_stages, decompose, paths


def scores(l, s, r, original):
    return dict(Release=l, GapStart=s, Restore=r, Original=original)


class TimingTests(unittest.TestCase):
    def test_reverse_substitution_keeps_the_same_sign_and_chronological_order(self):
        d = scores(7, 5, 4, -1)
        t = scores(2, 3, 9, 11)
        row = decompose(d, t)
        self.assertEqual(row["DirectMinusTeacher"], -12)
        self.assertEqual(row["Direct"], dict(BeforeRelease=-4, ReleaseToGap=-2, DuringGap=-1, AfterRestore=-5))
        self.assertEqual(row["Teacher"], dict(BeforeRelease=-3, ReleaseToGap=-1, DuringGap=-6, AfterRestore=-2))
        row = decompose(dict(d, GapStart=None), t)
        self.assertEqual(list(row["Direct"].values()), [-4, None, None, -5])
        self.assertEqual(sum(row["Teacher"].values()), -12)
        row = decompose(d, dict(t, Original=None))
        self.assertIsNone(row["DirectMinusTeacher"])
        self.assertIsNone(row["Direct"]["BeforeRelease"])
        self.assertIsNone(row["Teacher"]["AfterRestore"])

    def test_paths_reject_missing_duplicate_or_unpaired_results(self):
        def stage(m, cost):
            return dict(Full=dict(Terminal=dict(Margin=m)), Gap=dict(Terminal=dict(Margin=m+cost)),
                        DeltaMargin=cost)
        def entry(pilot, cost):
            return dict(Layout="H04", Pilot=pilot, Delay=190,
                        Stages={k: stage(i, cost*i) for i, k in enumerate([*CLOCK, "Original"])})
        d, t = entry("Direct", -2), entry("Teacher", 1)
        row, = paths([d, t])
        self.assertEqual(row["DeltaMargin"]["DirectMinusTeacher"], -9)
        self.assertEqual(row["Full"]["DirectMinusTeacher"], 0)
        for rows in ([d], [d, d, t], [d, dict(t, Delay=390)], [d, dict(t, Layout="H04Mirror")]):
            with self.assertRaises(ValueError):
                paths(rows)
        t["Stages"]["Restore"]["DeltaMargin"] += 1
        with self.assertRaises(ValueError):
            paths([d, t])

    def test_adjacent_stages_check_both_arms_at_earliest_local_switch(self):
        def sample(t):
            return dict(Tick=t, Original={}, Delivered={}, Own={}, Signal=[0], Pulses=[0], Applied=0)
        def seat(offset):
            return dict(Returned=offset, Released=offset+6, S=offset+12, R=offset+18)
        x = dict(A=[sample(i*6) for i in range(5)], B=[sample(i*6) for i in range(5)],
                 Frames=[[1]]*31, Distance=[120]*31, Heading=[0]*31)
        arm = dict(A=seat(6), B=seat(0))
        p = dict(Layout="H05", Pilot="Direct", Delay=190, Mode="Continuous",
                 Status="Kept", DeltaMargin=0, Full=arm, Gap=arm)
        block = {k: (deepcopy(p), deepcopy(x), deepcopy(x)) for k in [*CLOCK, "Original"]}
        for i, name in enumerate(CLOCK, 1):
            block[name][1]["B"][i]["Applied"] = 1
            block[name][2]["B"][i]["Applied"] = -1
        result = compare_stages(block)
        for i, name in enumerate(CLOCK, 1):
            self.assertEqual(result[name]["FullVsLater"]["FirstApplied"], 6*i+1)
            self.assertEqual(result[name]["GapVsLater"]["FirstApplied"], 6*i+1)
            for index in (1, 2):
                bad = deepcopy(block)
                bad[name][index]["A"][i-1]["Applied"] = 1
                with self.assertRaises(ValueError):
                    compare_stages(bad)
        block["Original"][0]["Full"]["A"]["Returned"] = 0
        with self.assertRaises(ValueError):
            compare_stages(block)
