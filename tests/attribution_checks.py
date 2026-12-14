"""AT-14 synthetic tests. Run with the FlyBrain Python, without loading a model."""

from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import numpy as np
import attribution as a


class AttributionTests(unittest.TestCase):
    def test_teacher_encoding_and_reset(self):
        obs = np.zeros((5, 12))
        obs[:, 0] = [.0625, .0625, -.0625, -.0625, 2]
        obs[:, 1] = [-2, 0, 0, 0, 0]
        obs[:, 10] = .25
        mapping = dict(center=[0] * 8 + [.25], scales=[1] * 9)
        pulses = a.encode(obs, 41001, mapping)
        np.testing.assert_array_equal(pulses[:, :2], [[1, 0], [0, 0], [0, 0], [0, 1], [8, 0]])
        self.assertEqual(pulses[0, 3], 8)
        self.assertFalse(pulses[:, 4:].any())
        np.testing.assert_array_equal(a.encode(obs, 41001, mapping), pulses)
        self.assertFalse(np.array_equal(a.encode(obs, 41002, mapping), pulses))

    def test_count_difference_is_signed(self):
        counts = np.zeros((1, 18), dtype=np.uint8)
        counts[0, 1] = 8
        self.assertEqual(a.features(counts)[0, 0], -1)

    def test_silence_stays_in_the_fit(self):
        weights, fit = a.fit(np.zeros((13200, 18), dtype=np.uint8), np.ones((13200, 4)))
        self.assertEqual((fit["TrainRank"], fit["ValidationRank"]), (0, 0))
        self.assertFalse(weights.any())
        self.assertEqual(fit["Selected"], .01)
        self.assertEqual(fit["RelativeMse"], [1] * 5)

    def test_evaluation_never_enters_fit(self):
        rng = np.random.default_rng(3)
        x = rng.integers(9, size=(14000, 18), dtype=np.uint8)
        y = rng.normal(size=(13200, 4))
        weights, fit = a.fit(x, y)
        x[13200:] = 0
        again, evidence = a.fit(x, y)
        np.testing.assert_array_equal(weights, again)
        self.assertEqual(evidence, fit)
        self.assertEqual(np.count_nonzero(weights), 18)

    def test_divergence_window_and_clipping(self):
        reference = np.zeros((1200, 18), dtype=np.uint8)
        reference[601, 0] = 8
        counts = reference.copy()
        counts[601, 0] = 7
        weights = np.zeros((9, 4))
        weights[0, 0] = 2
        frozen, refit = a.diagnose(reference, reference, counts, ["a", "b"], [weights, weights / 4])
        self.assertEqual(frozen["FirstCount"], dict(Key="b", Seq=1, Tick=6))
        self.assertEqual(frozen["FirstRaw"], frozen["FirstCount"])
        self.assertIsNone(frozen["FirstApplied"])
        self.assertEqual(refit["FirstApplied"], frozen["FirstCount"])
        self.assertEqual(frozen["Silent"]["Windows"], 1199)
        self.assertEqual(frozen["Active"]["CountChanged"], 1)
        self.assertEqual(frozen["Active"]["CountTotal"], 7)
        self.assertEqual(frozen["Active"]["ReferenceTotal"], 8)

    def test_residual_firing_in_silent_window(self):
        zero = np.zeros((600, 18), dtype=np.uint8)
        counts = zero.copy()
        counts[10, 1] = 1
        report, _ = a.diagnose(zero, zero, counts, ["a"], [np.ones((9, 4))] * 2)
        self.assertEqual(report["Silent"]["CountChanged"], 1)
        self.assertEqual(report["Silent"]["Rank"], 1)
        self.assertIsNone(report["Active"]["MaxRawDelta"])


if __name__ == "__main__":
    unittest.main()
