"""Hand-calculated AF-05 sampling boundaries. No commands or physics."""
import json
import unittest
from unittest.mock import patch

from exploration_readout import decision, generate
from exploration_sampling import compare, report


class SamplingTests(unittest.TestCase):
    def setUp(self):
        self.left = [decision(0, 0), decision(1, -.25)]
        self.right = [decision(0, 0), decision(1, .25)]

    def test_second_window_is_visible_before_its_first_sample(self):
        for end, steps, waiting, partial, complete in (
            (6, 0, 1, 0, 0), (7, 1, 0, 1, 0), (11, 5, 0, 1, 0), (12, 6, 0, 0, 1),
        ):
            self.assertEqual(compare(self.left, self.right, 0, end), dict(
                FirstWindow=1, DifferentWindows=1, ComparedSteps=end,
                FirstStep=7 if steps else None, DifferentSteps=steps,
                Waiting=waiting, Partial=partial, Complete=complete))

    def test_delay_has_no_initial_fill_and_does_not_extend_the_tail(self):
        self.assertEqual(compare(self.left, self.right, 6, 12), dict(
            FirstWindow=1, DifferentWindows=1, ComparedSteps=6, FirstStep=None,
            DifferentSteps=0, Waiting=1, Partial=0, Complete=0))
        self.right[0] = decision(0, 1)
        for t in range(7):
            result = compare(self.left, self.right, 6, t)
            self.assertEqual(result["ComparedSteps"], 0)
            self.assertIsNone(result["FirstStep"])
            self.assertEqual(result["Waiting"], 1+int(t == 6))
        for t in range(7, 13):
            result = compare(self.left, self.right, 6, t)
            self.assertEqual(result["FirstStep"], 7)
            self.assertEqual(result["DifferentSteps"], t-6)

    def test_clipping_mirror_and_future_isolation(self):
        left, right = [decision(0, 1.5), None], [decision(0, 2), None]
        for delay in (0, 6):
            for end in range(6):
                result = compare(left, right, delay, end)
                self.assertIsNone(result["FirstWindow"])
                self.assertEqual(result["DifferentSteps"], 0)
            for end in range(13):
                self.assertEqual(compare(self.left, self.right, delay, end),
                                 compare(self.right, self.left, delay, end))

    def test_bad_timebase_or_missing_window(self):
        for delay, end in ((-1, 6), (True, 6), (3, 6), (0, -1), (0, 13), (6, 6.0)):
            with self.assertRaises(ValueError):
                compare(self.left, self.right, delay, end)
        with self.assertRaises(ValueError):
            compare(self.left, self.right[:-1], 0, 6)
        self.right[1]["Tick"] = 7
        with self.assertRaises(ValueError):
            compare(self.left, self.right, 0, 6)

    def test_last_window_can_be_waiting_after_an_earlier_difference(self):
        # A pair already differs at step 1. The second difference is still waiting at step 6.
        self.right[0] = decision(0, .5)
        self.assertEqual(compare(self.left, self.right, 0, 6), dict(
            FirstWindow=0, DifferentWindows=2, ComparedSteps=6, FirstStep=1, DifferentSteps=6,
            Waiting=1, Partial=0, Complete=1))
        self.assertEqual(compare(self.left, self.right, 6, 12)["Waiting"], 1)

    def test_source_and_independent_cut_checks(self):
        source = generate()
        for change in (
            lambda s: s["Fixed"].pop(),
            lambda s: s["Perturbed"][0].update(Path="Clock"),
            lambda s: s["Cases"][0]["Runs"]["Silent"][0].update(Command={}),
            lambda s: s["Cases"][1]["Runs"]["Random"][3]["Limited"].update(Yaw=0),
        ):
            other = generate()
            change(other)
            with self.assertRaises(ValueError):
                report(json.dumps(other).encode())
        raw = json.dumps(source).encode()
        with patch("exploration_sampling.compare", return_value={}):
            with self.assertRaisesRegex(ValueError, "cutoff"):
                report(raw)
        result = report(raw)
        self.assertEqual(result["Checks"], 12936)
        for kind, n in (("Fixed", 84), ("Perturbed", 48)):
            for group in result[kind]:
                self.assertEqual(len(group["Pairs"]), n)
                self.assertEqual(len(group["Cuts"]), 49)
                self.assertEqual(group["Cuts"][0]["SampledPairs"], 0)
                for cut in group["Cuts"]:
                    self.assertEqual(cut["ChangedPairs"], cut["SampledPairs"]+cut["WaitingPairs"])
                last = group["Cuts"][-1]
                for field in ("Waiting", "Partial", "Complete", "DifferentSteps"):
                    self.assertEqual(last[field], sum(p["End"][field] for p in group["Pairs"]))
                for pair in group["Pairs"]:
                    self.assertEqual(pair["End"]["DifferentWindows"], len(pair["Windows"]))
                    if not group["Delay"]:
                        self.assertEqual(pair["End"]["DifferentSteps"], 6*len(pair["Windows"]))
