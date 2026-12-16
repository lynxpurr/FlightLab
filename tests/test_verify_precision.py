"""Regression checks for matching stereo reconstructions to phase histories."""
import unittest

from verify_precision import check_input_history


class PrecisionTests(unittest.TestCase):
    def test_phase_swap_detected_even_when_final_shift_matches(self):
        # The two histories differ at frame 9, outside the last eight at window 17.
        eye = dict(X=30, Y=31, Width=2, Height=1, Gray="AQM=")
        images = [dict(Tick=i * 6, Left=eye, Right=eye) for i in range(17)]
        images[8]["Left"] = dict(eye, Gray="AwE=")
        projected = {("T03", n, x, 0): dict(MomentPx=-.03125 if n == 16 and x == 0 else 0)
                     for n in (16, 17) for x in (0, -.25)}
        check_input_history(("T03", 17, 0, 0), images, projected)
        with self.assertRaisesRegex(AssertionError, "stereo moment"):
            check_input_history(("T03", 17, -.25, 0), images, projected)


if __name__ == "__main__":
    unittest.main()
