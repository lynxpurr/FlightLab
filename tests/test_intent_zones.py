"""FLY-007 observer-only distance boundaries and first-entry checks."""
from copy import deepcopy
import json
import unittest
from unittest.mock import patch

from intent_choice import drive_bytes, event_examples, frame, score_event
from intent_zones import classify, examples, reconstruct, report, verify


class ZoneTests(unittest.TestCase):
    def test_four_distances_reconstruct_all_original_events(self):
        for row, event in zip(examples(), event_examples(), strict=True):
            self.assertEqual(reconstruct(row), event)
        self.assertEqual([score_event(reconstruct(r))["Success"] for r in examples()], [True, False, False, False])
        self.assertEqual([score_event(reconstruct(r))["Arrived"] for r in examples()], [False, True, False, False])

    def test_inclusive_rings_and_overlap(self):
        values = [0, 3, 4, 5, 24, 25, 26, 100]
        rejected = 0
        for i, tower in enumerate(values):
            for j, arch in enumerate(values):
                if i < 6 and j < 6:
                    with self.assertRaises(ValueError):
                        classify(tower, arch)
                    rejected += 1
                else:
                    expected = "Tower" if i < 6 else "Arch" if j < 6 else None
                    self.assertEqual(classify(tower, arch), (expected, i < 3 or j < 3))
        self.assertEqual(rejected, 36)

    def test_a_single_unit_changes_only_the_corresponding_judgment(self):
        first, wrong, outside, interrupted = examples()
        first["Distances"][12]["Tower2"] = 26
        wrong["Distances"][12]["Tower2"] = 5
        outside["Distances"][12]["Tower2"] = 25
        interrupted["Distances"][6]["Tower2"] = 4
        a, b, c, d = [score_event(reconstruct(r)) for r in (first, wrong, outside, interrupted)]
        self.assertEqual((a["First"], a["Success"], a["Arrived"]), (None, False, False))
        self.assertEqual((b["First"], b["FirstStep"], b["Success"], b["Arrived"]), ("Arch", 6, False, False))
        self.assertEqual((c["FirstStep"], c["Success"], c["Arrived"]), (12, True, False))
        self.assertEqual((d["Success"], d["ArrivalStep"], d["Reason"]), (False, 6, "Takeover"))

    def test_label_exchange_and_rule_reversal_preserve_success_and_arrival(self):
        for row in examples():
            before = score_event(reconstruct(row))
            row["Rule"] = "AArch"
            for point in row["Distances"]:
                point["Tower2"], point["Arch2"] = point["Arch2"], point["Tower2"]
            after = score_event(reconstruct(row))
            for k in ("FirstStep", "Success", "ArrivalStep", "Arrived"):
                self.assertEqual(before[k], after[k])
            self.assertEqual(after["First"], {None: None, "Tower": "Arch", "Arch": "Tower"}[before["First"]])

    def test_free_and_missing_keep_distinct_evidence(self):
        row = examples()[1]
        row["Cue"] = [0, 0]
        result = score_event(reconstruct(row))
        self.assertEqual(result["First"], "Arch")
        self.assertIsNone(result["Success"])
        self.assertTrue(result["Complete"])
        row.update(Cue=[1, 0], Distances=None)
        result = score_event(reconstruct(row))
        self.assertFalse(result["Complete"])
        self.assertIsNone(result["First"])
        self.assertIsNone(result["Arrived"])

    def test_no_injected_evidence_and_no_post_terminal_entries(self):
        for change in (
            lambda r: r["Distances"].pop(), lambda r: r["Distances"].reverse(),
            lambda r: r["Distances"][2].update(Step=1), lambda r: r["Distances"][1].update(Step=True),
            lambda r: r["Distances"][0].update(Tower2=25), lambda r: r["Distances"][1].pop("Arch2"),
            lambda r: r["Distances"][6].update(Arch2=0), lambda r: r["Distances"][2].update(Arrived=True),
            lambda r: r["Distances"].append(dict(Step=9, Tower2=0, Arch2=100)),
            lambda r: r.update(Steps=[]), lambda r: r.pop("Distances"),
            lambda r: r.update(EndStep=-1, Distances=[]), lambda r: r.update(EndStep=13, Distances=None),
        ):
            row = examples()[3]
            change(row)
            with self.assertRaises(ValueError):
                reconstruct(row)
        for value in (-1, None, 0.0, False, float("nan"), "25"):
            with self.assertRaises(ValueError):
                classify(100, value)
        for key in ("Tower2", "Arch2", "Distances", "Zone"):
            with self.assertRaises(ValueError):
                drive_bytes(dict(frame([1, 0], -1), **{key: 25}))

    def test_exhaustive_totals_and_independent_verification(self):
        r = report()
        self.assertEqual(r["Histories"], 28**3)
        for counts in r["Targets"].values():
            self.assertEqual(counts["Success"], 10944)
            self.assertEqual(counts["Unchosen"], 4**3)
            self.assertEqual(counts["Arrived"], 28**3-22**3)
            self.assertEqual(counts["WrongThenArrived"], 3888)
            self.assertEqual(counts["FirstCorrectByStep"], [9408, 1344, 192])
            self.assertEqual(counts["ArrivalByStep"], [4704, 3696, 2904])
        with patch("intent_zones.reconstruct", side_effect=AssertionError), \
                patch("intent_zones.score_event", side_effect=AssertionError):
            verify(json.dumps(r))
        for change in (
            lambda x: x["Targets"]["Arch"].update(WrongThenArrived=0),
            lambda x: x["Examples"][0]["Result"].update(First=None),
            lambda x: x.update(ResultsSHA256=""), lambda x: x["Examples"][0]["Input"]["Distances"].pop(),
        ):
            bad = deepcopy(r)
            change(bad)
            with self.assertRaises(ValueError):
                verify(json.dumps(bad))

    def test_bad_boundary_cannot_pass_the_sweep(self):
        with patch("intent_zones.classify", return_value=(None, False)):
            with self.assertRaises(ValueError):
                report()
