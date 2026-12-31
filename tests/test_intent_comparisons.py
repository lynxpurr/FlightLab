"""Check shared outcomes without counting comparisons as new observations."""
from copy import deepcopy
import json
import unittest

import intent_comparisons as compare
from intent_design import read_design
from intent_effect import analyze


class ComparisonTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = read_design()
        cls.tables = compare.templates()

    def test_empty_set_has_all_planned_metrics_and_no_observations(self):
        result = compare.reconcile(self.raw, self.tables)
        self.assertEqual(result["Counts"], dict(Tables=16, Rows=1920, Slots=720, Metrics=1440,
                                               ReusedNormal=480, Unknown=1440))
        self.assertEqual(len(result["Comparisons"]), 16)
        for r in result["Comparisons"].values():
            self.assertIsNone(r["Effect"])

    def test_same_totals_with_inconsistent_normal_slots_fail(self):
        tables = deepcopy(self.tables)
        left = tables["Dev.ATower.Shuffle.Success"]
        right = tables["Dev.ATower.Silent.Success"]
        for table, bits in ((left, (True, False)), (right, (False, True))):
            normal = [row for row in table["Rows"] if row["Slot"]["Mode"] == "Normal"]
            for row, hit in zip(normal[:2], bits):
                row["Hit"] = hit
            # Both inputs pass alone with the same count.
            self.assertEqual(sum(analyze(self.raw, table)["Arms"]["Normal"]["Hits"].values()), 1)
        with self.assertRaisesRegex(ValueError, "shared normal"):
            compare.reconcile(self.raw, tables)

    def test_missing_and_false_are_distinct_across_controls(self):
        tables = deepcopy(self.tables)
        tables["Dev.ATower.Silent.Success"]["Rows"][0]["Hit"] = False
        with self.assertRaisesRegex(ValueError, "shared normal"):
            compare.reconcile(self.raw, tables)

    def test_metrics_and_controls_remain_distinct_under_permutation(self):
        tables = deepcopy(self.tables)
        for key, table in tables.items():
            for row in table["Rows"]:
                mode = row["Slot"]["Mode"]
                if mode == "Normal":
                    row["Hit"] = table["Metric"] == "Arrived"
                else:
                    row["Hit"] = mode == "Shuffle"
        result = compare.reconcile(self.raw, tables)
        self.assertEqual(result["Counts"]["Unknown"], 0)
        comparisons = result["Comparisons"]
        for key, expected in (("Dev.ATower.Shuffle.Success", "-1"), ("Dev.ATower.Silent.Success", "0"),
                              ("Holdout.AArch.Shuffle.Arrived", "0"), ("Holdout.AArch.Silent.Arrived", "1")):
            self.assertEqual(comparisons[key]["Effect"]["Mean"], expected)
        for table in tables.values():
            table["Rows"].reverse()
        compare.verify(self.raw, dict(reversed(list(tables.items()))), json.dumps(result))

    def test_missing_extra_renamed_and_repeated_tables_rejected(self):
        left, right = "Dev.ATower.Shuffle.Success", "Dev.ATower.Shuffle.Arrived"
        missing = dict(self.tables)
        missing.pop(left)
        bad = [missing, dict(self.tables, Other=self.tables[left]),
               {**self.tables, left: self.tables[right]}, {**self.tables, left: self.tables[right], right: self.tables[left]}]
        for tables in bad:
            with self.assertRaises(ValueError):
                compare.reconcile(self.raw, tables)
        tables = deepcopy(self.tables)
        tables[left]["Format"] = "FLY-007/synthetic-scores-v1"
        with self.assertRaises(ValueError):
            compare.reconcile(self.raw, tables)

    def test_unknown_count_is_per_slot_and_metric_and_report_is_bound_to_inputs(self):
        tables = deepcopy(self.tables)
        for control in ("Shuffle", "Silent"):
            tables[f"Dev.ATower.{control}.Success"]["Rows"][0]["Hit"] = True
        r = compare.reconcile(self.raw, tables)
        self.assertEqual(r["Counts"]["Unknown"], 1439)
        with self.assertRaises(ValueError):
            compare.verify(self.raw, self.tables, json.dumps(r))
        r["Counts"]["ReusedNormal"] = 0
        with self.assertRaises(ValueError):
            compare.verify(self.raw, tables, json.dumps(r))
