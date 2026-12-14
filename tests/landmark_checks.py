"""AF-02 framing and per-session state, without access to a connectome."""
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import landmarks


class Counter:
    class graph:
        n = 18

    def reset(self):
        self.tick = 0

    def advance(self, drive):
        assert drive.shape == (500, 18)
        self.tick += 500
        return np.argwhere(drive.T).astype(np.int32)


class LandmarkTests(unittest.TestCase):
    session = "0123456789ab4def8bcdef0123456789"
    other = "1123456789ab4def8bcdef0123456789"
    pulses = [1, 0, 0, 8] + [0] * 14

    def step(self, window=0, session=None):
        return dict(Session=session or self.session, Window=window, Pulses=self.pulses)

    def serve(self, *frames):
        with patch.object(landmarks, "receive", side_effect=[*frames, {"Close": True}]), \
                patch.object(landmarks, "send") as send:
            landmarks.serve(Counter(), np.arange(18))
            return [call.kwargs for call in send.call_args_list]

    def test_continuity_and_reset(self):
        replies = self.serve(dict(Reset=self.session), self.step(), self.step(1),
                             dict(Reset=self.other), self.step(session=self.other))
        self.assertEqual([r["Tick"] for r in replies if "Tick" in r], [500, 1000, 500])
        self.assertEqual(replies[1]["Counts"], self.pulses)
        self.assertEqual(replies[-1], dict(Closed=True))

    def test_only_stimulus_reaches_worker(self):
        for extra in (dict(Layout=1), dict(Teacher=[0, 1]), dict(Window=True), dict(Pulses=[0]*17),
                      dict(Pulses=[9]+[0]*17), dict(Pulses=[1, 1]+[0]*16), dict(Pulses=[False]*18)):
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                self.serve(dict(Reset=self.session), self.step() | extra)

    def test_stale_or_skipped_reply(self):
        for frame in (self.step(), self.step(2), self.step(1, self.other), dict(Reset=self.session), dict(Close=1)):
            with self.subTest(frame=frame), self.assertRaises(ValueError):
                self.serve(dict(Reset=self.session), self.step(), frame)
