"""Hand-entered observations only. No controller or model runs in these tests."""
from copy import deepcopy
import unittest

from exploration_layers import compare, examples


class LayerTests(unittest.TestCase):
    def test_first_differences_by_axis_and_slot(self):
        for name, (left, right) in examples().items():
            result = compare(left, right)
            for slot, diff in result["Stimulus"].items():
                self.assertEqual(diff, dict(FirstWindow=1, DifferentWindows=1) if slot == "Novelty"
                                 else dict(FirstWindow=None, DifferentWindows=0))
            for layer in ("Raw", "Limited", "Command"):
                for axis, diff in result[layer].items():
                    changed = axis == "Yaw" and (name in ("Pending", "Truncated") or
                                                (layer == "Raw" and name == "Clipped"))
                    self.assertEqual(diff, dict(FirstWindow=1 if changed else None, DifferentWindows=int(changed)))
            for axis, diff in result["Applied"].items():
                changed = axis == "Yaw" and name == "Truncated"
                self.assertEqual(diff, dict(FirstStep=7 if changed else None, DifferentSteps=int(changed)))
            self.assertEqual(result["LastWindowSteps"], {"Pending": 0, "Truncated": 1}.get(name, 6))

    def test_whole_layer_unavailable_is_not_equality(self):
        for key in ("Raw", "Limited", "Command", "Applied", "Stimulus"):
            left, right = examples()["Truncated"]
            if key == "Applied":
                right[key] = None
            else:
                for row in right["Decisions"]:
                    row[key] = None
            result = compare(left, right)
            self.assertIsNone(result[key])
            if key != "Applied":
                self.assertEqual(result["Applied"]["Yaw"]["FirstStep"], 7)

    def test_reject_misalignment_partial_loss_and_invalid_controls(self):
        left, source = examples()["Truncated"]
        for change in (
            lambda t: t.pop("Applied"),
            lambda t: t["Decisions"].pop(),
            lambda t: t["Decisions"][0].pop("Raw"),
            lambda t: t["Decisions"][1].update(Tick=5),
            lambda t: t["Decisions"][1].update(Window=True),
            lambda t: t["Decisions"][1].update(Symbol=True),
            lambda t: t["Decisions"][1].update(Stimulus=[8, 4, 0, 0, 0]),
            lambda t: t["Decisions"][1].update(Raw=None),
            lambda t: t["Decisions"][1]["Raw"].update(Yaw=float("nan")),
            lambda t: t["Decisions"][1]["Raw"].update(Pitch=False),
            lambda t: t["Decisions"][1]["Limited"].update(Yaw=.5),
            lambda t: t["Decisions"][1]["Command"].update(Yaw=1.25),
            lambda t: t["Decisions"][1]["Command"].pop("Thrust"),
            lambda t: t["Applied"].pop(),
            lambda t: t["Applied"][0].update(Step=True),
            lambda t: t["Applied"][5]["Axes"].update(Yaw=.25),
            lambda t: t["Applied"][6]["Axes"].update(Yaw=0),
        ):
            right = deepcopy(source)
            change(right)
            with self.assertRaises(ValueError):
                compare(left, right)
        with self.assertRaises(ValueError):
            compare(left, examples()["Pending"][1])
        other = deepcopy(source)
        other["Decisions"][1].update(Symbol=-1, Stimulus=[8, 0, 4, 0, 8])
        with self.assertRaises(ValueError):
            compare(left, other)

    def test_no_applied_step_yet_and_no_fabricated_limit(self):
        left, right = examples()["Pending"]
        for trace in (left, right):
            trace.update(EndStep=0, Applied=[], Decisions=trace["Decisions"][:1])
        self.assertIsNone(compare(left, right)["Applied"])
        left, right = examples()["Truncated"]
        for row in right["Decisions"]:
            row["Limited"] = None
        right["Decisions"][1]["Raw"]["Yaw"] = .75
        with self.assertRaises(ValueError):
            compare(left, right)

    def test_first_and_last_step_of_each_held_interval(self):
        left, right = examples()["StimulusOnly"]
        for w, first in enumerate((1, 7)):
            for key in ("Raw", "Limited", "Command"):
                right["Decisions"][w][key]["Roll"] = -.5
            for step in right["Applied"][first-1:first+5]:
                step["Axes"]["Roll"] = -.5
            diff = compare(left, right)
            self.assertEqual(diff["Applied"]["Roll"], dict(FirstStep=1, DifferentSteps=6*(w+1)))
            self.assertEqual(diff["Command"]["Roll"], dict(FirstWindow=0, DifferentWindows=w+1))
