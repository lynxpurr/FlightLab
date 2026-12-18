"""Independent checks for the segment observer and its saved output."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import intent_crossing_audit as audit
import intent_crossings as crossing


class CrossingAuditTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.report = audit.report()

    def test_domain_and_symmetric_order_counts(self):
        totals = self.report["Sweep"]["Counts"]
        self.assertEqual(sum(totals.values()), 110000)
        self.assertEqual(totals["Impossible"], 104101)
        self.assertEqual(totals["Conflict"], 2342)
        self.assertEqual(totals["TowerFirst"], 195)
        self.assertEqual(totals["TowerOnly"], 1169)
        self.assertEqual(totals["Outside"], 829)
        self.assertEqual(totals["TowerOnly"], totals["ArchOnly"])
        self.assertEqual(totals["TowerFirst"], totals["ArchFirst"])
        self.assertEqual(len(self.report["Cases"]), 11)

    def test_verify_without_production_scoring_or_interval_code(self):
        with (patch.object(crossing, "contacts", side_effect=AssertionError),
              patch.object(crossing, "review", side_effect=AssertionError)):
            audit.verify(json.dumps(self.report))

    def test_saved_time_and_digest_cannot_be_substituted(self):
        changed = json.loads(json.dumps(self.report))
        changed["Cases"]["Through"]["Segment"]["FirstAt"] = "1/2"
        with self.assertRaises(ValueError):
            audit.verify(json.dumps(changed))
        altered = dict(self.report["Sweep"], SHA256="0"*64)
        with self.assertRaises(ValueError):
            audit.verify(json.dumps(dict(self.report, Sweep=altered)))
        with self.assertRaises(ValueError):
            audit.verify('{"Cases": {}, "Cases": {}}')

    def test_measured_omission_is_detected(self):
        with patch.object(crossing, "contacts", return_value=[]), self.assertRaises(ValueError):
            audit.report()

    def test_no_overwrite_and_full_readback(self):
        with TemporaryDirectory() as directory:
            output = Path(directory)/"segments.json"
            audit.write(output)
            before = output.read_bytes()
            self.assertEqual(json.loads(before), self.report)
            with self.assertRaises(FileExistsError):
                audit.write(output)
            self.assertEqual(output.read_bytes(), before)

    def test_irrational_overlap_and_exact_order(self):
        for start, stop, length in (((100, 100), (100, 100), 301),
                                    ((100, 400), (400, 100), 899),
                                    ((100, 900), (900, 100), 1599)):
            result = audit.reference(start, stop, length)
            if result == "Conflict":
                with self.assertRaises(crossing.Overlap):
                    crossing.contacts(start, stop, length)
            else:
                self.assertEqual(crossing.contacts(start, stop, length), result)
