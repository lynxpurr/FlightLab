"""Crossed resampling and missing-case counterexamples for FLY-007."""
from copy import deepcopy
from fractions import Fraction
from itertools import product
import json
from pathlib import Path
import subprocess
import sys
import unittest

from intent_design import read_design
from intent_effect import analyze, crossed, example, exhaustive, verify


class EffectTests(unittest.TestCase):
    def setUp(self):
        self.raw = read_design()
        self.batch = example()

    def test_zero_mean_can_hide_opposing_paired_changes(self):
        result = analyze(self.raw, self.batch)
        self.assertEqual(result["Pairs"], dict(Planned=72, Changed=36, Both=0, Neither=40,
                                               NormalOnly=16, ControlOnly=16, Missing=0))
        self.assertEqual(result["Bounds"], ["0", "0"])
        stats = result["Effect"]
        self.assertEqual(stats["Mean"], "0")
        self.assertEqual(stats["ByGroup"], ["1/2", "0", "-1/2"])
        self.assertEqual(stats["ByFit"], ["1/6", "0", "-1/6"])
        self.assertEqual(stats["Variance"], "16/243")
        self.assertEqual(result["Groups"], ["G5", "G6", "G7"])
        self.assertEqual(result["Fits"], [101, 102, 103])
        self.assertEqual(result["Net"], [[4, 4, 4], [4, 0, -4], [-4, -4, -4]])
        self.assertEqual(result["Resamples"], 729)

    def test_per_cell_and_joint_success_do_not_pool_mirrors_as_independent_groups(self):
        result = analyze(self.raw, self.batch)
        for arm in ("Normal", "Shuffle"):
            block = result["Arms"][arm]
            self.assertEqual(block["PlannedPerCell"], 18)
            self.assertEqual(block["Hits"], {"AL": 8, "AR": 0, "BL": 8, "BR": 0})
            self.assertEqual(block["Missing"], {"AL": 0, "AR": 0, "BL": 0, "BR": 0})
            self.assertEqual(block["Joint"]["ChangeCue"], dict(Planned=36, Success=8))
            self.assertEqual(block["Joint"]["ChangeSide"], dict(Planned=36, Success=0))
            self.assertEqual(block["Joint"]["AllFour"], dict(Planned=18, Success=0))
        self.assertEqual(result["Pairs"]["Planned"], 72)
        self.assertEqual(len(result["Groups"]), 3)
        self.assertEqual(result["ByDelivery"]["Unchanged"]["Neither"], 36)
        self.assertEqual(result["ByDelivery"]["Changed"]["NormalOnly"], 16)
        self.assertEqual(result["ByDelivery"]["Changed"]["ControlOnly"], 16)

    def test_unchanged_delivery_can_have_a_different_outcome(self):
        # Do not suppress a divergence just because the cue bits matched.
        self.batch["Rows"][1]["Hit"] = True
        result = analyze(self.raw, self.batch)
        self.assertEqual(result["ByDelivery"]["Unchanged"]["NormalOnly"], 1)
        self.assertEqual(result["Effect"]["Mean"], "1/72")
        self.batch["Rows"][1]["Hit"] = None
        result = analyze(self.raw, self.batch)
        self.assertEqual(result["Arms"]["Normal"]["Missing"]["AR"], 1)
        self.assertEqual(result["Arms"]["Normal"]["PlannedPerCell"], 18)
        self.assertFalse(result["Arms"]["Normal"]["Joint"]["Complete"])
        self.assertTrue(result["Arms"]["Shuffle"]["Joint"]["Complete"])

    def test_all_small_grids_match_direct_resampling(self):
        for values in product((-1, 0, 1), repeat=4):
            grid = [values[:2], values[2:]]
            with self.subTest(grid=grid):
                measured = crossed(grid)
                n, mean, variance = exhaustive(grid)
                self.assertEqual(n, 16)
                self.assertEqual(Fraction(measured["Mean"]), mean)
                self.assertEqual(Fraction(measured["Variance"]), variance)
        self.assertEqual(crossed([[1, 1], [-1, -1]])["Variance"], "1/2")
        self.assertEqual(crossed([[1, -1], [-1, 1]])["Variance"], "1/4")
        self.assertEqual(crossed([[1, 1], [1, 1]])["Variance"], "0")
        self.assertIsNone(crossed([[0, 1]])["Variance"])
        self.assertIsNone(crossed([[1], [0]])["Variance"])
        for grid in ([], [[]], [[0], [1, 2]]):
            with self.assertRaises(ValueError):
                crossed(grid)

    def test_keep_pair_in_denominator_and_bound_all_missing_patterns(self):
        for left, right in product((True, False, None), repeat=2):
            batch = deepcopy(self.batch)
            # Replace one +1 pair. Remaining net = -1.
            for row in batch["Rows"]:
                s = row["Slot"]
                if (s["Group"], s["Fit"], s["View"], s["Cell"]) == ("G5", 101, "i", "AL"):
                    row["Hit"] = left if s["Mode"] == "Normal" else right
            r = analyze(self.raw, batch)
            possibilities = [Fraction(a-b-1, 72) for a, b in product((0, 1), repeat=2)
                             if (left is None or left == a) and (right is None or right == b)]
            self.assertEqual(r["Bounds"], [str(min(possibilities)), str(max(possibilities))])
            self.assertEqual(r["Pairs"]["Planned"], 72)
            if None in (left, right):
                self.assertEqual(r["Pairs"]["Missing"], 1)
                self.assertIsNone(r["Effect"])
                self.assertIsNone(r["Net"][0][0])
                self.assertIsNone(r["Resamples"])
            else:
                self.assertEqual(r["Effect"]["Mean"], str(possibilities[0]))

    def test_all_missing_is_not_zero_and_all_tied_is_not_missing(self):
        for row in self.batch["Rows"]:
            row["Hit"] = None
        r = analyze(self.raw, self.batch)
        self.assertEqual(r["Bounds"], ["-1", "1"])
        self.assertEqual(r["Pairs"]["Missing"], 72)
        for row in self.batch["Rows"]:
            row["Hit"] = True
        r = analyze(self.raw, self.batch)
        self.assertEqual(r["Pairs"]["Both"], 72)
        self.assertEqual(r["Effect"]["Variance"], "0")

    def test_control_and_rule_can_vary_but_never_mix(self):
        batch = example(split="Dev", rule="AArch", control="Silent", metric="Arrived")
        r = analyze(self.raw, batch)
        self.assertEqual(r["Pairs"]["Planned"], 48)
        self.assertEqual(r["Pairs"]["Changed"], 48)
        self.assertEqual(r["Fits"], [201, 202, 203])
        self.assertEqual(r["Resamples"], 108)
        self.assertEqual(r["Metric"], "Arrived")
        self.assertIsNone(r["Arms"]["Normal"]["Joint"])
        self.assertEqual(r["ByDelivery"]["Unchanged"]["Planned"], 0)
        batch["Rows"].reverse()
        self.assertEqual(analyze(self.raw, batch), r)

    def test_reject_wrong_arms_membership_and_delivery(self):
        for change in (
            lambda b: b.update(Split="Train"), lambda b: b.update(Rule="AArch"),
            lambda b: b.update(Metric="Heading"), lambda b: b.update(Control="Free"),
            lambda b: b.update(DesignSHA256=""), lambda b: b["Rows"].pop(),
            lambda b: b["Rows"].append(b["Rows"][0]),
            lambda b: b["Rows"].__setitem__(0, b["Rows"][1]),
            lambda b: b["Rows"][0]["Slot"].update(View="a"),
            lambda b: b["Rows"][0]["Slot"].update(Fit=101.0),
            lambda b: b["Rows"][0].update(Hit=0),
            lambda b: b["Rows"][0].update(Delivered=[True, 0]),
            lambda b: b["Rows"][0].update(Delivered=[0, 0]),
            lambda b: b["Rows"][0].update(Delivered=[0, 1]),
            lambda b: b["Rows"][4].update(Delivered=[1, 0]),
        ):
            batch = deepcopy(self.batch)
            change(batch)
            with self.subTest(change=change), self.assertRaises(ValueError):
                analyze(self.raw, batch)

    def test_equal_cue_totals_can_hide_cross_position_shuffle(self):
        rows = [r for r in self.batch["Rows"] if r["Slot"]["Mode"] == "Shuffle"]
        # Move one delivered A to the opposite position, preserving the overall A/B count.
        rows[0]["Delivered"], rows[1]["Delivered"] = rows[1]["Delivered"], rows[0]["Delivered"]
        with self.assertRaises(ValueError):
            analyze(self.raw, self.batch)

    def test_valid_but_unplanned_permutation_must_not_pass(self):
        # Swap the affected side in a single view. All cue counts and changed totals survive.
        for row in self.batch["Rows"]:
            s = row["Slot"]
            if s["View"] == "i" and s["Fit"] == 101 and s["Mode"] == "Shuffle":
                row["Delivered"].reverse()
        with self.assertRaisesRegex(ValueError, "planned"):
            analyze(self.raw, self.batch)

    def test_bound_both_missing_and_one_sided_pairs_by_completing_all_assignments(self):
        batch = deepcopy(self.batch)
        # Three missing values, including both arms of one pair.
        lost = [0, 4, 1]
        for i in lost:
            batch["Rows"][i]["Hit"] = None
        partial = analyze(self.raw, batch)
        self.assertEqual(partial["Pairs"]["Missing"], 2)
        self.assertIsNone(partial["Effect"])
        completions = []
        for bits in product((True, False), repeat=3):
            for index, value in zip(lost, bits):
                batch["Rows"][index]["Hit"] = value
            completions.append(Fraction(analyze(self.raw, batch)["Effect"]["Mean"]))
        self.assertEqual(partial["Bounds"], [str(min(completions)), str(max(completions))])

    def test_group_and_fit_labels_are_not_extra_repetitions(self):
        grid = [[1, 0, -1], [-1, 1, 0], [0, 1, 1], [1, -1, 0]]
        result = crossed(grid)
        other = crossed(list(zip(*grid)))
        self.assertEqual(result["ByGroup"], other["ByFit"])
        self.assertEqual(result["Mean"], other["Mean"])
        self.assertEqual(result["Variance"], other["Variance"])
        self.assertEqual(crossed([[-x for x in row] for row in grid])["Variance"], result["Variance"])
        with self.assertRaises(ValueError):
            exhaustive(grid)

    def test_cli_checks_expected_design_even_for_the_builtin_table(self):
        script = Path(__file__).resolve().with_name("intent_effect.py")
        command = [sys.executable, "-B", "-X", "utf8", str(script), "--expect"]
        digest = self.batch["DesignSHA256"]
        ok = subprocess.run(command + [digest], capture_output=True)
        self.assertEqual(ok.returncode, 0, ok.stderr)
        self.assertEqual(json.loads(ok.stdout), analyze(self.raw, self.batch))
        bad = subprocess.run(command + ["0"*64], capture_output=True)
        self.assertNotEqual(bad.returncode, 0)
        self.assertIn(b"design digest mismatch", bad.stderr)
        self.assertFalse(bad.stdout)

    def test_tampered_report_or_changed_input_rejected(self):
        before = deepcopy(self.batch)
        r = analyze(self.raw, self.batch)
        self.assertEqual(before, self.batch)
        verify(self.raw, self.batch, json.dumps(r))
        for key in ("Pairs", "Bounds", "Effect", "Net", "ScoresSHA256"):
            with self.assertRaises(ValueError):
                verify(self.raw, self.batch, json.dumps(dict(r, **{key: {}})))
        self.batch["Rows"][0]["Hit"] = None
        with self.assertRaises(ValueError):
            verify(self.raw, self.batch, json.dumps(r))
