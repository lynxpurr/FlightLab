"""Exact four-cell conjunctions and archived consistency (§12.4.19)."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import intent_evidence as evidence
from intent_design import read_design
import intent_joint as joint


class JointTests(unittest.TestCase):
    def test_equal_margins_allow_four_distinct_joint_outcomes(self):
        for bits, expected in (("1111", (2, 2, 1)), ("1010", (2, 0, 0)),
                               ("1100", (0, 2, 0)), ("1001", (0, 0, 0))):
            first = [c == "1" for c in bits]
            result = joint.summarize([first, [not v for v in first]])
            for name, n, hits in zip(("ChangeCue", "ChangeSide", "AllFour"), (4, 4, 2), expected):
                self.assertEqual(result[name], dict(Planned=n, Success=hits, Failed=n-hits, Unknown=0))

    def test_one_known_failure_is_enough_but_one_success_is_not(self):
        r = joint.summarize([[False, True, None, None]])
        self.assertEqual(r["ChangeCue"], dict(Planned=2, Success=0, Failed=1, Unknown=1))
        self.assertEqual(r["ChangeSide"], r["ChangeCue"])
        self.assertEqual(r["AllFour"], dict(Planned=1, Success=0, Failed=1, Unknown=0))
        self.assertEqual(joint.summarize([[True, True, True, None]])["AllFour"]["Unknown"], 1)

    def test_reject_invalid_evidence(self):
        for rows in ([], [[False, None]], [[True, 1, True, None]], [[True, None, False, 0.0]]):
            with self.assertRaises(ValueError):
                joint.summarize(rows)

    def test_all_two_row_completions(self):
        self.assertEqual(joint.exhaustive(), dict(Observed=6561, Completed=65536))


class JointEvidenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.batch = evidence.example()
        cls.audit, cls.tables, cls.comparisons = evidence.assess(read_design(), cls.batch)

    def test_joint_failures_by_arm_and_partition(self):
        report = joint.compare(self.batch, self.tables)
        self.assertEqual(len(report), 12)
        failures = {"Dev.ATower.Normal": 2, "Dev.ATower.Shuffle": 1,
                    "Dev.ATower.Silent": 1, "Holdout.AArch.Shuffle": 1}
        for key, summary in report.items():
            n = 12 if key.startswith("Dev.") else 18
            f = failures.get(key, 0)
            for label in ("ChangeCue", "ChangeSide"):
                self.assertEqual(summary[label], dict(Planned=2*n, Success=0, Failed=f, Unknown=2*n-f))
            f = int(f != 0)
            self.assertEqual(summary["AllFour"], dict(Planned=n, Success=0, Failed=f, Unknown=n-f))

    def test_order_does_not_matter_and_normal_counts_once(self):
        shuffled = deepcopy(self.tables)
        for table in shuffled.values():
            table["Rows"].reverse()
        batch = dict(self.batch, Rows=self.batch["Rows"][::-1])
        self.assertEqual(joint.compare(batch, shuffled), joint.compare(self.batch, self.tables))

    def test_reject_tampered_references_even_if_totals_stay_constant(self):
        for defect in ("Fit", "Group", "duplicate", "drop", "unknown", "both"):
            tables = deepcopy(self.tables)
            rows = tables["Dev.ATower.Shuffle.Success"]["Rows"]
            if defect in ("Fit", "Group"):
                rows[0]["Slot"][defect] = 999 if defect == "Fit" else "G8"
            elif defect == "duplicate":
                rows[-1] = deepcopy(rows[0])
            elif defect == "drop":
                rows.pop()
            elif defect == "unknown":
                next(r for r in rows if r["Hit"] is None)["Hit"] = False
            else:
                for control in ("Silent", "Shuffle"):
                    rows = tables[f"Dev.ATower.{control}.Success"]["Rows"]
                    for row in rows:
                        s = row["Slot"]
                        if s["Mode"] == "Normal" and s["View"] == "e" and s["Fit"] == 101 and s["Cell"][0] == "A":
                            row["Hit"] = not row["Hit"]
            with self.subTest(defect=defect), self.assertRaises(ValueError):
                joint.compare(self.batch, tables)

    def test_same_verified_snapshot_and_same_value_wrong_source(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)/"sync"
            evidence.write(folder, self.batch, self.audit, self.tables, self.comparisons)
            before = {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in folder.rglob("*.json")}
            self.assertEqual(joint.review(folder), joint.compare(self.batch, self.tables))
            self.assertEqual(before, {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in folder.rglob("*.json")})
            path = folder/"tables"/"Dev.ATower.Shuffle.Success.json"
            row = evidence.read(path)
            row["Rows"][0]["Source"]["Group"] = "G8"
            path.write_text(json.dumps(row), encoding="utf8")
            with self.assertRaisesRegex(ValueError, "source"):
                joint.review(folder)
