"""Boundaries and identity checks for the post-hoc release window audit."""
import unittest

from companion_clock_alignment import events
from companion_release_windows import full_group, local, shared


def log(back=2, count=120, hidden=(), angle=.25):
    rows = []
    for i in range(count):
        seen = (i == 0 or i >= back) and i not in hidden
        marker = dict(Visible=seen, Azimuth=angle if seen else 0, Elevation=-.51 if seen else 0)
        rows.append(dict(Tick=6*i, Delivered=marker, Signal=[min(1, max(-1, angle))]+[0]*6+[-int(seen)],
                         Pulses=[8*int(angle > 0), 8*int(angle < 0)]+[0]*13+[8*int(seen)],
                         Applied=dict(Roll=.12, Yaw=-angle)))
    return rows


def joint(a, b):
    run = dict(A=a, B=b, Distance=[300]*721)
    return shared(run, {s: events(run[s]) for s in "AB"})


class ReleaseWindowsTests(unittest.TestCase):
    def test_edges_use_actual_marker_and_turn_state(self):
        a = log(hidden={91, 92}, angle=1.04)
        view = local(a, events(a))
        self.assertEqual((view["Windows"], view["MissingBefore"], view["MissingAfter"]), (41, 0, 0))
        before, at, after = view["Trace"][19:22]
        self.assertEqual((before["Offset"], before["Turn"], before["Search"]), (-1, -1, 1))
        self.assertIsNone(before["Azimuth"])
        self.assertFalse(before["BearingClipped"])
        self.assertEqual((at["Tick"], at["Search"], at["Turn"], at["Elevation"]), (552, None, None, None))
        self.assertTrue(after["Visible"] and after["BearingClipped"] and after["ElevationClipped"])
        self.assertEqual((after["Azimuth"], after["BearingSignal"], after["BearingPulses"],
                          after["ElevationPulses"]), (1.04, 1, 8, -8))
        self.assertEqual([(x["From"], x["To"]) for x in view["Intervals"] if not x["State"]], [(-1, 0)])
        self.assertTrue(view["After"][0]["OpenLeft"])

    def test_zero_and_mirror(self):
        for angle in (0, -.25, .25):
            rows = log(angle=angle)
            at = local(rows, events(rows))["Trace"][20]
            self.assertTrue(at["Visible"])
            self.assertEqual((at["Azimuth"], at["Roll"], at["Yaw"]), (angle, .12, -angle))
            self.assertEqual(at["BearingPulses"], 8*((angle > 0)-(angle < 0)))

    def test_joint_uses_same_tick_when_only_one_released_earlier(self):
        # Both local origins are visible. Only B sees the other at the shared origin.
        a, b = log(hidden={94, 95}), log(back=4, hidden={95, 96})
        j = joint(a, b)
        self.assertEqual(j["Counts"], dict(Start=564, Both=23, One=2, Neither=1, Distance=300))
        self.assertEqual(j["Category"], "Recovered")
        self.assertEqual([(s["State"], s["From"], s["To"]) for s in j["After"]],
                         [(1, 0, 0), (0, 1, 1), (1, 2, 2), (2, 3, 25)])
        self.assertEqual(j["Slice"]["Windows"], 41)
        self.assertEqual(joint(a, a)["Category"], "Recovered")
        self.assertEqual(joint(log(), log())["Category"], "AlwaysVisible")

    def test_recovery_outside_slice_and_at_last_sample(self):
        for back in (113, 114, 119, 120):
            a = log(hidden=range(92, back))
            j = joint(a, a)
            self.assertEqual(j["Slice"]["Intervals"][-1]["State"], 0)
            self.assertEqual(j["Slice"]["Intervals"][-1]["OpenRight"], back > 113)
            self.assertEqual(j["After"][0]["Windows"], back-92)
            self.assertEqual(j["Category"], "Never" if back == 120 else "Recovered")

    def test_truncation_missing_release_and_bad_clock(self):
        a = log(count=96, hidden={95})
        self.assertEqual(local(a, events(a))["MissingAfter"], 17)
        self.assertEqual(joint(a, a)["Category"], "Unresolved")
        self.assertEqual(joint(a, log(count=96, hidden=range(92, 95)))["Category"], "AlwaysOne")
        for b in (log(count=92), log(back=96, count=96)):
            self.assertIsNone(local(b, events(b)))
            self.assertIsNone(joint(b, b))
        with self.assertRaisesRegex(ValueError, "sample clock"):
            events(a[:90]+a[91:])
        with self.assertRaises(ValueError):
            joint(a, a[:-1])

    def test_unmasked_identity_and_cell_checks(self):
        for pilot, original, exchange in (("Teacher", "TC", "DQ"), ("Direct", "DQ", "TC")):
            basis = dict(Pilot=pilot, Key="sample")
            keys = {original: "-Release-Both-Stop-Both", exchange: "-SearchReadout",
                    "TQ": "-SearchReadout-TQ", "DC": "-SearchReadout-DC"}
            block = {cell: {None: dict(Key="sample"+suffix)} for cell, suffix in keys.items()}
            self.assertEqual(full_group(basis, block)["TQ"]["Key"], "sample-SearchReadout-TQ")
            for bad in (block["TQ"], {}, {None: dict(Key="sample-SearchReadout-DC-190-Bearing-Gap-20")}):
                with self.assertRaisesRegex(ValueError, "unmasked"):
                    full_group(basis, block | {"DC": bad})
            del block["DC"]
            with self.assertRaisesRegex(ValueError, "cells"):
                full_group(basis, block)
