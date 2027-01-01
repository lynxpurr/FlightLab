"""Hand calculations for the fixed, outcome-independent FLY-007 schedule."""
from copy import deepcopy
from itertools import product
import json
import unittest
from unittest.mock import patch

from intent_matrix import evaluate, examples, report, schedule
from intent_matrix_audit import verify


class MatrixTests(unittest.TestCase):
    def setUp(self):
        self.records = examples()

    def test_plan_has_no_outcomes_and_shuffle_preserves_position(self):
        tasks = schedule()
        self.assertEqual(len(tasks), 56)
        self.assertEqual(len({t["Case"] for t in tasks}), 56)
        for task in tasks:
            self.assertEqual(set(task), {"Case", "Rule", "Group", "Mode", "Cell", "Cue", "TowerSide", "Source"})
        for base in (0, 28):
            for offset, sources in ((0, ["BL", "AR", "AL", "BR"]), (14, ["AL", "BR", "BL", "AR"])):
                rows = tasks[base+offset:base+offset+14]
                self.assertEqual([t["Cell"] for t in rows], ["AL", "AR", "BL", "BR"]*3 + ["-L", "-R"])
                self.assertEqual([t["Source"].split(".")[-1] for t in rows[4:8]], sources)
                self.assertTrue(all(t["Source"] is None for t in rows[8:]))

    def test_hand_counted_cells_and_pairs(self):
        result = evaluate(self.records)
        for rule, cells, hits, cue, side, all_four in (
                ("ATower", [1, 1, 1, 1], 4, 2, 2, 1), ("AArch", [1, 1, 0, 0], 2, 0, 1, 0)):
            summary = result["Summary"][rule]
            self.assertEqual(summary["Free"], dict(Planned=4, Tower=2, Arch=1, Unchosen=1, Missing=0))
            for mode in ("Normal", "Shuffle", "Silent"):
                block = summary[mode]
                counts = block["Counts"]
                self.assertEqual((counts["Planned"], counts["Success"], counts["Arrived"]), (8, hits, 2))
                self.assertEqual(counts["FailureCounts"], dict(Interrupted=1, WrongFirst=6-hits, Unchosen=1))
                self.assertEqual(block["Pairs"], dict(
                    ByCell=cells, ChangeCue=dict(Planned=4, Success=cue), ChangeSide=dict(Planned=4, Success=side),
                    AllFour=dict(Planned=2, Success=all_four), Complete=True))
                self.assertEqual(block["ArrivalsByCell"], [1, 1, 0, 0] if rule == "ATower" else [0, 0, 1, 1])
            for mode, changed in (("Shuffle", 4), ("Silent", 8)):
                diff = summary["AgainstNormal"][mode]
                self.assertEqual((diff["Planned"], len(diff["Changed"])), (8, changed))
                for key, both in (("Success", hits), ("Arrived", 2)):
                    self.assertEqual(diff[key], dict(Both=both, Neither=8-both, NormalOnly=0, OtherOnly=0,
                                                     Missing=0, Delta=0))

    def test_only_delivered_inputs_affect_driver_bytes(self):
        before = deepcopy(self.records)
        cases = evaluate(self.records)["Cases"]
        self.assertEqual(self.records, before)
        samples = [r["Result"]["SampleSHA256"] for r in cases]
        self.assertEqual(samples[:28], samples[28:])
        self.assertEqual(samples[4:8], [samples[i] for i in (2, 1, 0, 3)])
        self.assertEqual(samples[8:12], samples[12:14]*2)
        self.assertNotEqual(samples[0], samples[4])
        self.assertEqual(cases[4]["Result"]["Target"], "Tower")
        self.assertIsNone(cases[12]["Result"]["Success"])
        self.assertIsNot(cases[8]["Result"]["Success"], None)

    def test_individual_changes_are_not_hidden_by_zero_net_difference(self):
        # First normal trial succeeds, but the matching shuffle fails and arrives.
        self.records[4]["Outcome"] = deepcopy(self.records[2]["Outcome"])
        # In the next block, turn one failure into a success.
        self.records[18]["Outcome"] = deepcopy(self.records[0]["Outcome"])
        diff = evaluate(self.records)["Summary"]["ATower"]["AgainstNormal"]["Shuffle"]
        for key in ("Success", "Arrived"):
            self.assertEqual((diff[key]["NormalOnly"], diff[key]["OtherOnly"], diff[key]["Delta"]), (1, 1, 0))
        self.records[18]["Outcome"]["Steps"] = None
        block = evaluate(self.records)["Summary"]["ATower"]
        self.assertFalse(block["Shuffle"]["Pairs"]["Complete"])
        self.assertEqual(block["Shuffle"]["Counts"]["Planned"], 8)
        for key in ("Success", "Arrived"):
            d = block["AgainstNormal"]["Shuffle"][key]
            self.assertEqual(d["Missing"], 1)
            self.assertIsNone(d["Delta"])
            self.assertEqual(d["Both"]+d["Neither"]+d["NormalOnly"]+d["OtherOnly"], 7)

    def test_direction_and_missing_for_all_pair_states(self):
        outcomes = [self.records[i]["Outcome"] for i in (0, 2)] + [dict(self.records[0]["Outcome"], Steps=None)]
        for left, right in product(range(3), repeat=2):
            self.records[0]["Outcome"], self.records[4]["Outcome"] = outcomes[left], outcomes[right]
            diff = evaluate(self.records)["Summary"]["ATower"]["AgainstNormal"]["Shuffle"]
            expected = None if 2 in (left, right) else right-left
            self.assertEqual(diff["Success"]["Delta"], expected)
            self.assertEqual(diff["Arrived"]["Delta"], None if expected is None else -expected)

    def test_reject_missing_extra_reordered_and_misbound_records(self):
        for change in (
            lambda rows: rows.pop(), lambda rows: rows.reverse(), lambda rows: rows.append(rows[0]),
            lambda rows: rows[1].update(Case=rows[0]["Case"]), lambda rows: rows[0].update(Rule="AArch"),
            lambda rows: rows[0]["Outcome"].update(Cue=[0, 1]), lambda rows: rows[1]["Outcome"]["Steps"].pop(),
            lambda rows: rows[0]["Log"].pop(), lambda rows: rows[0]["Log"].reverse(),
            lambda rows: rows[0]["Log"][3].update(Tick=5), lambda rows: rows[0]["Log"][1].update(Tick=False),
            lambda rows: rows[0]["Log"][4].update(Tick=7), lambda rows: rows[1]["Log"][5].update(Tick=0),
            lambda rows: rows[8]["Log"][0].update(Cue=[0, 0]),
            lambda rows: rows[0]["Log"][2]["Frame"].update(Target="Tower"),
            lambda rows: rows[1]["Log"][2]["Frame"].update(Pair="AR"),
            lambda rows: rows[4]["Log"][1].update(Source=rows[32]["Case"]),
            lambda rows: rows[8]["Log"][4].update(Cue=[1, 0]),
            lambda rows: rows[0]["Log"][5]["Frame"]["Tower"].update(Side=1),
        ):
            with self.subTest(change=change), self.assertRaises(ValueError):
                rows = deepcopy(self.records)
                change(rows)
                evaluate(rows)

    def test_same_totals_and_valid_frames_cannot_substitute_another_permutation(self):
        # Exchange both cue assignments and source IDs between two left-side cases.
        for index in (1, 2, 4, 5):
            a, b = self.records[4]["Log"], self.records[6]["Log"]
            a[index], b[index] = b[index], a[index]
        with self.assertRaises(ValueError):
            evaluate(self.records)

    def test_each_missing_trace_retains_its_slot_and_marks_the_whole_report(self):
        for i, record in enumerate(self.records):
            with self.subTest(case=record["Case"]):
                steps = record["Outcome"]["Steps"]
                record["Outcome"]["Steps"] = None
                result = evaluate(self.records)
                record["Outcome"]["Steps"] = steps
                self.assertFalse(result["Complete"])
                case = result["Cases"][i]
                self.assertIsNone(case["Record"]["Outcome"]["Steps"])
                task = case["Task"]
                self.assertIsNone(case["Result"]["Success"])
                self.assertIsNone(case["Result"]["Arrived"])
                summary = result["Summary"][task["Rule"]]
                if task["Mode"] == "Free":
                    self.assertEqual((summary["Free"]["Missing"], summary["Free"]["Planned"]), (1, 4))
                else:
                    counts = summary[task["Mode"]]["Counts"]
                    self.assertEqual(counts["Missing"], [task["Case"]])
                    self.assertEqual(counts["Planned"], 8)
                for mode in ("Shuffle", "Silent"):
                    diff = summary["AgainstNormal"][mode]
                    impacted = task["Mode"] in ("Normal", mode)
                    for key in ("Success", "Arrived"):
                        self.assertEqual(diff[key]["Missing"], int(impacted))
                        self.assertEqual(diff[key]["Delta"] is None, impacted)

    def test_a_source_change_cannot_be_hidden_by_identical_cue_bytes(self):
        # Reuse a same-cue source at the opposite position; no sampled bit has changed.
        for row in self.records:
            for step in (1, 4):
                delivery = row["Log"][step]
                source = delivery["Source"]
                if source is not None:
                    delivery["Source"] = source[:-1]+("L" if source.endswith("R") else "R")
                    with self.subTest(case=row["Case"], index=step), self.assertRaises(ValueError):
                        evaluate(self.records)
                    delivery["Source"] = source

    def test_independent_verifier_and_repeatability(self):
        r = report()
        self.assertTrue(r["Complete"])
        self.assertEqual(json.dumps(r), json.dumps(report()))
        with patch("intent_matrix.evaluate", side_effect=AssertionError), \
                patch("intent_matrix.schedule", side_effect=AssertionError):
            verify(json.dumps(r))
        for change in (
            lambda x: x["Cases"].pop(), lambda x: x["Cases"][0]["Task"].update(Group=True),
            lambda x: x["Cases"][4]["Record"]["Log"][1].update(Source=None),
            lambda x: x["Cases"][0]["Result"].update(Success=False),
            lambda x: x["Cases"][3]["Result"].update(SampleSHA256=[]),
            lambda x: x["Summary"]["ATower"]["Normal"]["Counts"]["Failures"].clear(),
            lambda x: x["Summary"]["AArch"]["Silent"]["Pairs"]["ChangeSide"].update(Success=2),
            lambda x: x["Summary"]["AArch"]["AgainstNormal"]["Shuffle"].update(Changed=[]),
            lambda x: x.update(InputSHA256=""), lambda x: x.update(PlanSHA256=""), lambda x: x.update(VersionSHA256=""),
        ):
            with self.subTest(change=change), self.assertRaises(ValueError):
                bad = deepcopy(r)
                change(bad)
                verify(json.dumps(bad))
        with self.assertRaises(ValueError):
            verify('{"Cases": [], ' + json.dumps(r)[1:])

    def test_rescoring_rewritten_evidence_does_not_replace_fixed_inputs(self):
        self.records[4]["Outcome"] = deepcopy(self.records[2]["Outcome"])
        with self.assertRaises(ValueError):
            verify(json.dumps(evaluate(self.records)))
