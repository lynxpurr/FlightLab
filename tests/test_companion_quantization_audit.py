"""Counterexamples for post-release fixed-observation contrasts."""
from collections import Counter
import unittest

from companion_quantization_audit import measure, mixed


class QuantizationTests(unittest.TestCase):
    def test_nonzero_bearing_with_zero_pulses(self):
        sample = dict(Signal=[.0625, 0, 0, 0, 0], Pulses=[0]*18)
        base, bearing, body, both = mixed(sample, None)
        self.assertEqual(base, body)
        self.assertNotEqual(base, bearing)
        self.assertEqual(bearing, both)
        self.assertEqual(both, (0, 0))

    def test_body_only_and_limit(self):
        weights = dict(Roll=[0, 0, 4, 0, 0], Yaw=[0, 0, 0, 0, 0])
        sample = dict(Signal=[0, 0, .28, 0, 0], Pulses=[0]*4 + [2] + [0]*13)
        self.assertEqual(mixed(sample, weights), [(1, 0)] * 4)
        self.assertNotEqual(mixed(sample, None)[0], mixed(sample, None)[2])

    def test_extra_slot_and_swapped_source(self):
        sample = dict(Signal=[.0625, 0, 0, 0, 0], Pulses=[0]*18, Applied=dict(Roll=0, Yaw=0))
        weights = dict(Roll=[1, 0, 0, 0, 0], Yaw=[1, 0, 0, 0, 0])
        group = Counter()
        measure(group, sample, "Direct", weights)
        self.assertEqual(group["NonzeroBearingZeroPulses"], 1)
        self.assertEqual(group["TeacherBodyChanged"], 0)
        with self.assertRaisesRegex(ValueError, "source action"):
            measure(group, sample, "Teacher", weights)
        sample["Signal"][1] = .1
        with self.assertRaisesRegex(ValueError, "second slot"):
            mixed(sample, None)
