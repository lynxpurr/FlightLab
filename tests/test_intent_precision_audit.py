"""Independent small-domain enumeration and full 12-step count checks."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import intent_precision as precision
import intent_precision_audit as audit


class PrecisionAuditTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.summary = audit.report()

    def test_nonempty_domains_and_all_step_counts(self):
        sweep = self.summary["Sweep"]
        self.assertEqual((sweep["Sets"], sweep["Assignments"]), (1029, 5184))
        self.assertEqual(sum(sweep["ByStatus"].values()), 1029)
        self.assertEqual(sweep["ByStatus"], dict(All=753, Partial=201, Contradiction=75))
        self.assertEqual(len(self.summary["Twelve"]["Outcomes"]), 91)
        self.assertEqual(self.summary["Twelve"]["Compatible"], 244140625)

    def test_independent_verification_and_duplicate_key_rejection(self):
        with (patch.object(precision, "review", side_effect=AssertionError),
              patch.object(precision, "histories", side_effect=AssertionError)):
            audit.verify(json.dumps(self.summary))
        with self.assertRaisesRegex(ValueError, "duplicate"):
            audit.verify('{"Sweep": {}, "Sweep": {}}')

    def test_equal_total_cannot_hide_redistributed_counts(self):
        data = json.loads(json.dumps(self.summary))
        rows = data["Twelve"]["Outcomes"]
        rows[0]["Count"], rows[-1]["Count"] = rows[-1]["Count"], rows[0]["Count"]
        with self.assertRaises(ValueError):
            audit.verify(json.dumps(data))

    def test_ambiguous_success_must_not_be_replaced_by_false(self):
        data = json.loads(json.dumps(self.summary))
        data["Cases"]["Choice"]["Result"]["Consensus"]["Success"] = False
        with self.assertRaises(ValueError):
            audit.verify(json.dumps(data))

    def test_preserve_new_report_on_repeated_write(self):
        with TemporaryDirectory() as folder:
            path = Path(folder)/"precision.json"
            audit.write(path)
            before = path.read_bytes()
            self.assertEqual(self.summary, json.loads(before))
            with self.assertRaises(FileExistsError):
                audit.write(path)
            self.assertEqual(path.read_bytes(), before)

    def test_corrupt_calculation_is_not_accepted_as_its_own_reference(self):
        run = precision.review

        def altered(row):
            result = run(row)
            if row["Case"] == "Grid":
                result["Compatible"] += 1
            return result

        with patch.object(precision, "review", side_effect=altered), self.assertRaises(ValueError):
            audit.report()
