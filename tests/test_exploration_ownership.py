"""Hand-written AF-05 clocks, including same-value takeover."""
from copy import deepcopy
import json
import unittest
from unittest.mock import patch

from exploration_ownership import compare, examples, report, replay, verify


class OwnershipTests(unittest.TestCase):
    def setUp(self):
        self.rows = examples()
        self.base = self.rows[0]

    def test_seven_hand_calculations(self):
        # End, accepted, B steps, first owner diff/count, first value diff/count.
        expected = [
            (12, True,  6, None, 0, None, 0),
            (12, False, 0,    7, 6,    7, 6),
            ( 6, True,  0, None, 0, None, 0),
            ( 7, True,  1, None, 0, None, 0),
            (12, True,  0,    7, 6, None, 0),
            (12, True,  2,    9, 4, None, 0),
            (12, True,  2,    9, 4,    9, 4),
        ]
        for row, want in zip(self.rows, expected, strict=True):
            with self.subTest(case=row["Case"]):
                result = compare(self.base, row)
                owners, values = result["Ownership"], result["Values"]
                self.assertEqual((result["ComparedSteps"], result["Accepted"]["B"], result["BSteps"],
                                  owners["Yaw"]["FirstStep"], owners["Yaw"]["DifferentSteps"],
                                  values["Yaw"]["FirstStep"], values["Yaw"]["DifferentSteps"]), want)
                self.assertTrue(result["Accepted"]["A"])
                for axis in ("Pitch", "Roll", "Thrust"):
                    for layer in (owners, values):
                        self.assertEqual(layer[axis], dict(FirstStep=None, DifferentSteps=0))
                self.assertEqual(compare(row, self.base)["ComparedSteps"], want[0])

    def test_manual_records_and_replay_include_command_identity(self):
        for row, tail in zip(self.rows, ("BBBBBB", "AAAAAA", "", "B", "MMMMMM", "BBMMMM", "BBMMMM"),
                             strict=True):
            self.assertEqual("".join(s["Axes"]["Yaw"]["Id"] for s in row["Applied"]), "AAAAAA"+tail)
            self.assertEqual(replay(row["Events"]), row["Applied"])
        self.assertEqual(self.rows[5]["Applied"][8]["Axes"]["Yaw"], dict(Source="Manual", Id="M", Value=.25))

    def test_missing_layer_is_not_zero(self):
        row = self.rows[5]
        row["Events"] = [e for e in row["Events"] if e["Kind"] != "Submit"]
        diff = compare(self.base, row)
        for key in ("Accepted", "Ownership", "BSteps"):
            self.assertIsNone(diff[key])
        self.assertEqual(diff["Values"]["Yaw"]["DifferentSteps"], 0)
        row = self.rows[1]
        row["Applied"] = None
        diff = compare(self.base, row)
        self.assertFalse(diff["Accepted"]["B"])
        for key in ("BSteps", "ComparedSteps", "Ownership", "Values"):
            self.assertIsNone(diff[key])
        self.assertIsNone(compare(row, self.base)["Ownership"])

    def test_mirror_observer_and_later_events(self):
        mirror = examples(sign=-1)
        for row, other in zip(self.rows, mirror, strict=True):
            row["Observer"] = {"Map": 9, "Score": 2, "Pair": "M", "Future": [0]}
            self.assertEqual(compare(self.base, row), compare(mirror[0], other))
            for t in (0, 5, 6, 8):
                # No prefix may see the later decision or takeover.
                prefix = [e for e in row["Events"] if e["Tick"] <= t and e["Kind"] != "End"]
                if t <= len(row["Applied"]):
                    self.assertEqual(replay(prefix, until=t), row["Applied"][:t])
        self.assertEqual(mirror[0]["Applied"][6]["Axes"]["Yaw"]["Value"], -.25)

    def test_all_cutoffs_and_takeover_ticks(self):
        for end in range(6, 13):
            for tick in range(6, end+1):
                for accepted in (True, False):
                    row = deepcopy(self.rows[5])
                    row["Events"][3]["Accepted"] = accepted
                    row["Events"][4]["Tick"] = tick
                    row["Events"][-1]["Tick"] = end
                    prefix = self.rows[0 if accepted else 1]["Applied"][:tick]
                    row["Applied"] = prefix + self.rows[4]["Applied"][tick:end]
                    result = compare(self.base, row)
                    self.assertEqual(result["BSteps"], tick-6 if accepted else 0)
                    self.assertEqual(result["Ownership"]["Yaw"]["DifferentSteps"],
                                     end-tick if accepted else end-6)
                    self.assertEqual(result["Values"]["Yaw"]["DifferentSteps"], 0 if accepted else tick-6)

    def test_invalid_event_history(self):
        for mutate in (
            lambda e: e.pop(1), lambda e: e.pop(2), lambda e: e.pop(), lambda e: e.insert(1, e[1]),
            lambda e: e.reverse(), lambda e: e.__setitem__(slice(3, 5), [e[4], e[3]]),
            lambda e: e[1].update(Accepted=False), lambda e: e[3].pop("Accepted"),
            lambda e: e[3].update(Accepted=1), lambda e: e[2].update(Window=0),
            lambda e: e[3].update(Tick=7), lambda e: e[3].update(Value=-.25),
            lambda e: e[3].update(Id="A"), lambda e: e[4].update(Axis="Roll"),
            lambda e: e[4].update(Tick=13), lambda e: e[-1].update(Tick=12.0),
        ):
            with self.subTest(mutate=mutate), self.assertRaises(ValueError):
                row = deepcopy(self.rows[4])
                mutate(row["Events"])
                compare(self.base, row)

    def test_reject_bad_or_extra_steps_even_outside_common_prefix(self):
        for i, mutate in (
            (1, lambda s: s[6]["Axes"]["Yaw"].update(Id="B")),
            (5, lambda s: s[8]["Axes"]["Yaw"].update(Id="B")),
            (5, lambda s: s[8]["Axes"]["Yaw"].update(Source="External")),
            (5, lambda s: s[8]["Axes"].update(Yaw=[s[8]["Axes"]["Yaw"]]*2)),
            (6, lambda s: s[9]["Axes"]["Yaw"].update(Value=.25)),
            (0, lambda s: s[0]["Axes"]["Pitch"].update(Value=False)),
            (0, lambda s: s[1]["Axes"].pop("Thrust")),
            (0, lambda s: s[7].update(Step=7)),
            (0, lambda s: s.reverse()), (0, lambda s: s.pop()),
            (2, lambda s: s.append(self.base["Applied"][6])),
        ):
            with self.subTest(case=i, mutate=mutate), self.assertRaises(ValueError):
                row = deepcopy(self.rows[i])
                mutate(row["Applied"])
                compare(self.rows[2], row)

    def test_interval_check_is_independent_of_replay(self):
        # Corrupt both replay and the supplied record in the same way.
        row = self.rows[5]
        row["Applied"][8]["Axes"]["Yaw"] = row["Applied"][7]["Axes"]["Yaw"]
        with patch("exploration_ownership.replay", return_value=row["Applied"]):
            with self.assertRaisesRegex(ValueError, "interval"):
                compare(row, row)

    def test_reproducible_report_and_tamper_detection(self):
        first = report()
        self.assertEqual(json.dumps(first), json.dumps(report()))
        self.assertEqual(len(first["Cases"]), 7)
        verify(json.dumps(first))
        for mutate in (lambda r: r["Cases"].pop(), lambda r: r["Cases"][2]["Result"].update(BSteps=1),
                       lambda r: r["Cases"][4]["Result"]["Ownership"]["Yaw"].update(FirstStep=None)):
            bad = deepcopy(first)
            mutate(bad)
            with self.assertRaises(ValueError):
                verify(json.dumps(bad))
