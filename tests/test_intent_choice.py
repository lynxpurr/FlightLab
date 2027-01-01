"""FLY-007 hand calculations for scoring only, with no pilot or geometry."""
from copy import deepcopy
from hashlib import sha256
from itertools import product
import json
import unittest
from unittest.mock import patch

from intent_choice import (Delivery, drive_bytes, event_examples, event_summary, frame,
                           paired_counts, report, score_event, score_static, static_examples)
from intent_choice_audit import verify


class IntentTests(unittest.TestCase):
    def test_twelve_static_cells(self):
        # Convention, raw cue, tower direction, expected object, side, sum, product.
        expected = [
            ("ATower", [1, 0], -1, "Tower", "Left",   1,  1),
            ("ATower", [1, 0],  1, "Tower", "Right", -1, -1),
            ("ATower", [0, 1], -1, "Arch",  "Right", -1, -1),
            ("ATower", [0, 1],  1, "Arch",  "Left",  -3,  1),
            ("ATower", [0, 0], -1, None, None, None, None),
            ("ATower", [0, 0],  1, None, None, None, None),
            ("AArch",  [1, 0], -1, "Arch",  "Right", -1, -1),
            ("AArch",  [1, 0],  1, "Arch",  "Left",  -3,  1),
            ("AArch",  [0, 1], -1, "Tower", "Left",   1,  1),
            ("AArch",  [0, 1],  1, "Tower", "Right", -1, -1),
            ("AArch",  [0, 0], -1, None, None, None, None),
            ("AArch",  [0, 0],  1, None, None, None, None),
        ]
        for row, want in zip(static_examples(), expected, strict=True):
            result = score_static(row)
            obs = row["Frame"]
            self.assertEqual((row["Rule"], obs["Cue"], obs["Tower"]["Side"], result["Target"],
                              result["Side"], result["Sum"], result["Product"]), want)
            for field in ("Command", "Applied", "Trajectory", "First", "Success"):
                self.assertIsNone(result[field])
            if want[3] is None:
                self.assertIsNone(result["Hits"])
        for counts in report()["StaticCounts"].values():
            self.assertEqual(counts, dict(Planned=4, NoCue=2, Left=2, CueOnly=2, Tower=2, Arch=2,
                                          Sum=3, Product=4))

    def test_independent_event_examples(self):
        expected = [
            ("Tower", 12, True,  False, None, "Normal"),
            ("Arch",   6, False, True,  12,   "Normal"),
            (None,  None, False, False, None, "Normal"),
            ("Tower",  6, False, False, None, "Takeover"),
        ]
        for row, want in zip(event_examples(), expected, strict=True):
            s = score_event(row)
            self.assertEqual(tuple(s[k] for k in ("First", "FirstStep", "Success", "Arrived",
                                                  "ArrivalStep", "Reason")), want)
        counts = event_summary(event_examples())
        self.assertEqual((counts["Planned"], counts["Success"], counts["Arrived"]), (4, 1, 1))
        self.assertEqual(counts["Failures"], ["WrongFirst", "NoChoice", "Interrupted"])
        self.assertEqual(counts["Missing"], [])
        self.assertEqual(counts["FailureCounts"], dict(Interrupted=1, WrongFirst=1, Unchosen=1))
        self.assertTrue(counts["Complete"])

    def test_convention_observer_pair_and_future_never_enter_frame(self):
        rows = static_examples()
        for row, alternate in zip(rows[:6], rows[6:], strict=True):
            raw = drive_bytes(row["Frame"])
            self.assertEqual(raw, drive_bytes(alternate["Frame"]))
            row.update(Observer={"Score": 1, "Map": [9], "Goal": "Tower"}, OtherPrivate=1,
                       Pair={"Action": 1}, Future=[None])
            self.assertEqual(score_static(row)["DriveSHA256"], sha256(raw).hexdigest())
            self.assertEqual(score_static(alternate)["DriveSHA256"], sha256(raw).hexdigest())
            if any(row["Frame"]["Cue"]):
                for key in ("Target", "Side"):
                    self.assertNotEqual(score_static(row)[key], score_static(alternate)[key])

    def test_delivery_uses_only_the_current_frame(self):
        # Divergent previous inputs, identical current delivery, different suffixes.
        outputs = []
        for first, last in (([1, 0], [0, 0]), ([0, 1], [1, 0])):
            stream = Delivery()
            stream.sample(frame(first, 1))
            current = frame([0, 1], -1, tick=6)
            outputs.append(stream.sample(current))
            current["Cue"][0] = 1
            stream.sample(frame(last, -1, tick=12))
        self.assertEqual(outputs, [drive_bytes(frame([0, 1], -1, tick=6))]*2)

    def test_mirror_and_swap_change_only_the_declared_fields(self):
        rows = static_examples()
        for offset in (0, 6):
            for i in range(4):
                row, mirror, swap = [rows[offset+j] for j in (i, i ^ 1, i ^ 2)]
                original = json.loads(drive_bytes(row["Frame"]))
                mirrored = deepcopy(original)
                for key in ("Tower", "Arch"):
                    mirrored[key]["Side"] *= -1
                self.assertEqual(mirrored, json.loads(drive_bytes(mirror["Frame"])))
                original["Cue"].reverse()
                self.assertEqual(original, json.loads(drive_bytes(swap["Frame"])))
                self.assertEqual(score_static(row)["Target"], score_static(mirror)["Target"])
                self.assertNotEqual(score_static(row)["Target"], score_static(swap)["Target"])
                for other in (swap, mirror):
                    self.assertNotEqual(score_static(row)["Side"], score_static(other)["Side"])

    def test_reject_missing_or_illegal_cue_and_covert_channels(self):
        for cue in (None, [], [1], [1, 1], [2, 0], [-1, 0], [True, 0], [0, 0.0], [1, 0, 0], "A"):
            with self.subTest(cue=cue), self.assertRaises(ValueError):
                drive_bytes(frame(cue, -1))
        for change in (
            lambda f: f.pop("Cue"), lambda f: f.pop("Self"), lambda f: f["Tower"].pop("Visible"),
            lambda f: f["Tower"].update(Visible=1), lambda f: f["Arch"].update(Side=-1),
            lambda f: f["Self"].update(Bank=1), lambda f: f.update(Tick=False),
            lambda f: f.update(Version="old"), lambda f: f.update(Target="Tower"),
            lambda f: f["Tower"].update(SelectedBearing=1), lambda f: f.update(HeadingError=0),
            lambda f: f.update(NextFrame={}), lambda f: f["Self"].update(ScenarioId=4),
            lambda f: f.update(Map={}), lambda f: f.update(PairDecision=1), lambda f: f.update(Score=0),
        ):
            f = frame([1, 0], -1)
            change(f)
            with self.subTest(change=change), self.assertRaises(ValueError):
                drive_bytes(f)

    def test_pause_retry_reset_and_no_implicit_hold(self):
        stream = Delivery()
        a, b = frame([1, 0], -1), frame([0, 0], -1, tick=6)
        self.assertIsNone(stream.sample(None, paused=True))
        raw = stream.sample(a)
        self.assertIsNone(stream.sample(None, paused=True))
        self.assertEqual(raw, stream.sample(a, retry=True))
        for f, retry in ((a, False), (frame([0, 1], -1), True), (b, True), (None, False),
                         (frame([0, 1], 1, tick=12), False)):
            with self.assertRaises(ValueError):
                stream.sample(f, retry=retry)
        self.assertEqual(json.loads(stream.sample(b))["Cue"], [0, 0])
        stream.reset()
        with self.assertRaises(ValueError):
            stream.sample(b, retry=True)
        self.assertEqual(stream.sample(a), Delivery().sample(a))

    def test_missing_no_cue_and_no_choice_have_distinct_denominators(self):
        rows = event_examples()
        rows[0]["Steps"] = None
        rows[1]["Cue"] = [0, 0]
        missing, free, empty = map(score_event, rows[:3])
        self.assertFalse(missing["Complete"])
        self.assertIsNone(missing["Success"])
        self.assertIsNone(missing["Arrived"])
        self.assertIsNone(free["Target"])
        self.assertIsNone(free["Success"])
        self.assertIsNone(free["Arrived"])
        self.assertEqual(free["First"], "Arch")
        self.assertIs(empty["Success"], False)
        result = event_summary(rows)
        self.assertFalse(result["Complete"])
        self.assertEqual(result["Planned"], 3)
        self.assertEqual(result["Missing"], ["AtCutoff"])
        self.assertEqual(result["Failures"], ["NoChoice", "Interrupted"])
        self.assertEqual(result["FailureCounts"], dict(Interrupted=1, WrongFirst=0, Unchosen=1))
        self.assertEqual(result["NoCue"], dict(Planned=1, Tower=0, Arch=1, Unchosen=0, Missing=0))
        rows[2]["Cue"] = [0, 0]
        self.assertEqual(event_summary(rows)["NoCue"]["Unchosen"], 1)

    def test_first_entry_and_arrival_across_both_conventions(self):
        row = event_examples()[2]
        for rule, cue, goal in (("ATower", [1, 0], "Tower"), ("ATower", [0, 1], "Arch"),
                                ("AArch", [1, 0], "Arch"), ("AArch", [0, 1], "Tower")):
            other = "Tower" if goal == "Arch" else "Arch"
            row.update(Rule=rule, Cue=cue)
            for first in range(1, 13):
                for arrival in range(first, 13):
                    for wrong in (False, True):
                        if wrong and first == arrival:
                            continue
                        steps = deepcopy(row["Steps"])
                        steps[first].update(Zone=other if wrong else goal, Arrived=wrong)
                        steps[arrival].update(Zone=goal, Arrived=True)
                        result = score_event(dict(row, Steps=steps))
                        self.assertEqual((result["FirstStep"], result["Success"], result["ArrivalStep"]),
                                         (first, not wrong, arrival))
                        self.assertIs(result["Arrived"], True)

    def test_no_cue_missing_and_duplicate_cases(self):
        row = event_examples()[0]
        with self.assertRaises(ValueError):
            event_summary([row, row])
        row.update(Cue=[0, 0], Steps=None)
        outcome = event_summary([row])
        self.assertEqual(outcome["Planned"], 0)
        self.assertEqual(outcome["NoCue"]["Missing"], 1)
        self.assertFalse(outcome["Complete"])

    def test_arrival_before_interruption_does_not_restore_success(self):
        for reason in ("Takeover", "Timeout", "LossOfControl", "OutOfBounds", "Fault"):
            row = event_examples()[3]
            row["Reason"] = reason
            row["Steps"][6]["Arrived"] = True
            result = event_summary([row])
            self.assertEqual((result["Success"], result["Arrived"], result["InterruptedAfterArrival"]),
                             (0, 1, 1))
            self.assertEqual(score_event(row)["Reason"], reason)

    def test_reject_invalid_zones_clocks_and_post_terminal_steps(self):
        for change in (
            lambda r: r["Steps"][6].update(Zone=["Tower", "Arch"]),
            lambda r: r["Steps"][0].update(Zone="Tower"), lambda r: r["Steps"][1].update(Arrived=True),
            lambda r: r["Steps"][7].update(Step=6), lambda r: r["Steps"][2].pop("Zone"),
            lambda r: r["Steps"].pop(5), lambda r: r["Steps"].reverse(),
            lambda r: r["Steps"].append(dict(Step=r["EndStep"]+1, Zone="Tower", Arrived=False)),
            lambda r: r.update(EndStep=13), lambda r: r.update(Reason="Unknown"),
            lambda r: r.pop("Cue"), lambda r: r.update(Cue=[1, 1]), lambda r: r.update(Rule="unknown"),
        ):
            for row in event_examples():
                with self.subTest(case=row["Case"], change=change), self.assertRaises(ValueError):
                    change(row)
                    score_event(row)
        with self.assertRaises(ValueError):
            score_event(dict(event_examples()[3], Reason="Normal"))

    def test_both_members_must_succeed_and_missing_stays_planned(self):
        # Four cells ordered A-left, A-right, B-left, B-right by tower position.
        result = paired_counts([[True]*4, [True, True, False, None], [True, False, True, False]])
        self.assertEqual(result["ByCell"], [3, 2, 2, 1])
        self.assertEqual(result["ChangeCue"], dict(Success=3, Planned=6))
        self.assertEqual(result["ChangeSide"], dict(Success=3, Planned=6))
        self.assertEqual(result["AllFour"], dict(Success=1, Planned=3))
        self.assertFalse(result["Complete"])
        self.assertEqual(paired_counts([[True, True, False, False]])["ChangeCue"]["Success"], 0)
        for bad in ([], [[True]*3], [[True, 1, False, False]]):
            with self.assertRaises(ValueError):
                paired_counts(bad)

    def test_every_success_failure_and_missing_pattern(self):
        for cells in product((True, False, None), repeat=4):
            a, b, c, d = cells
            result = paired_counts([cells])
            self.assertEqual(result["ChangeCue"]["Success"], bool(a and c)+bool(b and d))
            self.assertEqual(result["ChangeSide"]["Success"], bool(a and b)+bool(c and d))
            self.assertEqual(result["AllFour"]["Success"], int(all(cells)))
            self.assertEqual(result["Complete"], None not in cells)

    def test_independent_audit_rejects_rewritten_results_and_inputs(self):
        good = report()
        self.assertEqual(json.dumps(good), json.dumps(report()))
        with patch("intent_choice.score_event", side_effect=AssertionError), \
                patch("intent_choice.score_static", side_effect=AssertionError):
            verify(json.dumps(good))
        for change in (
            lambda r: r["Static"].pop(), lambda r: r["Static"].reverse(),
            lambda r: r["Static"][0]["Result"].update(DriveSHA256="changed"),
            lambda r: r["Static"][0]["Result"].update(Command=0),
            lambda r: r["Events"][3].update(EndStep=12), lambda r: r.update(Paired={}),
            lambda r: r["Static"][0]["Result"].update(Target="Arch"),
            lambda r: r["Static"][0]["Frame"].update(Score=1),
            lambda r: r["Static"][4]["Result"].update(Hits={}),
            lambda r: r["StaticCounts"]["ATower"].update(Planned=6),
            lambda r: r["Events"][1]["Result"].update(First="Tower"),
            lambda r: r["Events"].pop(), lambda r: r["Events"][2]["Steps"].pop(),
            lambda r: r["EventCounts"]["Failures"].clear(),
            lambda r: r["EventCounts"]["FailureCounts"].update(Unchosen=0),
            lambda r: r.update(InputSHA256=""), lambda r: r.update(VersionSHA256=""),
        ):
            bad = deepcopy(good)
            change(bad)
            with self.subTest(change=change), self.assertRaises(ValueError):
                verify(json.dumps(bad))
        with self.assertRaises(ValueError):
            verify('{"Cutoff": 12, ' + json.dumps(good)[1:])
