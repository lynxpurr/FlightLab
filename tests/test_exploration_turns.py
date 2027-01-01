"""Boundary samples and held-command timing in the fixed-direction audit."""
import unittest

from exploration_turns import analyze, fixed, response


def record(signs, windows):
    decisions, frames = [], [None]
    for w in range(windows):
        side = 0 if w < 100 else signs[w//100-1]
        roll, yaw = fixed(w, side)
        command = dict(Roll=roll, Yaw=yaw)
        decisions.append(dict(Command=command, Bank=0))
        frames.extend(dict(State=dict(Applied=command.copy())) for _ in range(6))
    return dict(Decisions=decisions, Frames=frames, Trial=dict(Pilot="Local"))


class TurnTests(unittest.TestCase):
    def test_pre_turn_and_partial_turn(self):
        self.assertEqual(analyze(record([], 100))["Status"], "BeforeTurn")
        r = record([-1], 121)
        self.assertEqual(analyze(r)["Status"], "Matched")
        segment = response(r["Decisions"], 100)
        self.assertEqual(segment["Bank20"], 0)
        self.assertIsNone(segment["Bank40"])
        self.assertIsNone(segment["NextDirection"])
        self.assertIsNone(segment["FirstNegativeAfterPositive"])
        r["Trial"]["Pilot"] = "Zero"
        self.assertEqual(analyze(r)["Status"], "Zero")

    def test_mirrored_reversal_through_zero(self):
        for s in (-1, 1):
            r = record([s, s], 201)
            for t, bank in [(100, -.1), (120, .4), (140, 0), (141, -.2), (200, -.1)]:
                r["Decisions"][t]["Bank"] = s*bank
            a = analyze(r)["Segments"][0]
            self.assertEqual((a["Bank20"], a["Bank40"], a["Bank100"]), (.4, 0, -.1))
            self.assertEqual((a["FirstPositive"], a["FirstNegativeAfterPositive"]), (20, 41))
            self.assertFalse(a["Changed"])

    def test_switch_onset_and_truncated_hold(self):
        r = record([-1, 1], 201)
        r["Frames"] = r["Frames"][:-5]
        out = analyze(r)
        self.assertEqual((out["FirstWindow"], out["FirstStep"]), (200, 1201))
        self.assertEqual((out["DifferentWindows"], out["DifferentSteps"]), (1, 1))
        self.assertTrue(out["Segments"][0]["Changed"])
        r["Frames"][1200]["State"]["Applied"]["Yaw"] = -.25
        with self.assertRaisesRegex(ValueError, "application"):
            analyze(r)
