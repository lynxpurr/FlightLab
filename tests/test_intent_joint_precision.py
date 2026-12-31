"""The four cells may share an uncertain but fixed separation (§12.4.22)."""
from copy import deepcopy
import unittest

import intent_joint_precision as joint
import intent_precision as precision


class SharedEvidenceTests(unittest.TestCase):
    def test_hand_vectors_and_gaps_in_counts(self):
        for codes, patterns, cue, side, four in (
                (("P",)*4, ["0011", "1100"], [0], [1], [0]),
                (("P", "R")*2, ["0110", "1001"], [0], [0], [0]),
                (("P", "R", "R", "P"), ["0101", "1010"], [1], [0], [0]),
                (("P", "P", "R", "R"), ["0000", "1111"], [0, 2], [0, 2], [0, 1]),
                (("P3", "P", "R", "R"), ["1111"], [2], [2], [1])):
            with self.subTest(codes=codes):
                output = joint.review("ATower", joint.example("ATower", codes))
                self.assertEqual(output["Patterns"], patterns)
                self.assertEqual(output["Counts"], dict(ChangeCue=cue, ChangeSide=side, AllFour=four))

    def test_impossible_combination_not_a_failure(self):
        rows = joint.example("ATower", ("P3", "P9", "R", "R"))
        self.assertTrue(all(precision.review(row)["Compatible"] for row in rows.values()))
        result = joint.review("ATower", rows)
        self.assertEqual(result["Status"], "Contradiction")
        self.assertEqual(result["Patterns"], [])
        self.assertIsNone(result["Counts"])

    def test_no_reassignment_of_individual_scores(self):
        rows = joint.example("ATower", ("P3", "P", "R", "R"))
        original = deepcopy(rows)
        joint_result = joint.review("ATower", rows)
        self.assertEqual(joint_result["Feasible"], [300])
        self.assertEqual(original, rows)
        for key in ("AR", "BL", "BR"):
            self.assertIn("Success", precision.review(rows[key])["Uncertain"])

    def test_missing_cells_only_supply_bounds(self):
        rows = joint.example("AArch", ("P3", "Missing", "R", "R"))
        result = joint.review("AArch", rows)
        self.assertEqual(result["Missing"], ["AR"])
        self.assertEqual(result["Patterns"], ["0000", "0100"])
        all_missing = joint.review("ATower", joint.example("ATower", ("Missing",)*4))
        self.assertEqual(len(all_missing["Patterns"]), 16)
        self.assertEqual(all_missing["Missing"], ["AL", "AR", "BL", "BR"])

    def test_reject_cross_cell_wrong_rule_and_wrong_intention(self):
        for change in (lambda rows: rows.pop("AL"), lambda rows: rows.update(AR=rows["AL"]),
                       lambda rows: rows["AL"].update(Cue=[0, 1]), lambda rows: rows["AR"].update(Rule="AArch"),
                       lambda rows: rows["BL"]["Readings"].update(Separation2=[300, 400]),
                       lambda rows: rows["BR"].update(Cue=[0, 0])):
            rows = joint.example("ATower", ("P",)*4)
            change(rows)
            with self.assertRaises(ValueError):
                joint.review("ATower", rows)

    def test_order_is_irrelevant(self):
        rows = joint.example("ATower", ("P", "R", "R", "Missing"))
        expected = joint.review("ATower", rows)
        for row in rows.values():
            if row["Readings"]:
                row["Readings"]["Separation2"].reverse()
                row["Readings"]["Distances"][-1]["Pairs"].reverse()
        self.assertEqual(joint.review("ATower", dict(reversed(rows.items()))), expected)

    def test_all_symbolic_assignments(self):
        totals = joint.sweep()
        self.assertEqual(totals["Checks"], 1250)
        self.assertEqual(totals["Feasible"], 862)
        self.assertEqual(totals["Contradiction"], 388)
