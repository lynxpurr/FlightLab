"""Round trips and rejection cases for the saved synthetic evidence directory."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from intent_design import read_design
import intent_evidence as evidence


class EvidenceDirectoryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = read_design()
        cls.batch = evidence.example()
        cls.report, cls.tables, cls.comparisons = evidence.assess(cls.raw, cls.batch)

    def test_round_trip_read_only_and_no_replacement(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve() / "new"
            evidence.write(root, self.batch, self.report, self.tables, self.comparisons)

            def state():
                return {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in root.rglob("*.json")}

            before = state()
            self.assertEqual(len(before), 19)
            self.assertEqual(evidence.verify(root, self.raw, self.batch), self.report)
            with self.assertRaises(FileExistsError):
                evidence.write(root, self.batch, self.report, self.tables, self.comparisons)
            self.assertEqual(state(), before)

    def test_new_self_consistent_source_still_requires_the_matching_reference(self):
        modified = deepcopy(self.batch)
        row = next(row for row in modified["Rows"] if row["Record"])
        row["Record"]["Distances"][0]["Tower2"] = 101
        report, tables, comparisons = evidence.assess(self.raw, modified)
        self.assertEqual(comparisons, self.comparisons)
        self.assertNotEqual(report["EvidenceSHA256"], self.report["EvidenceSHA256"])
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve() / "new"
            evidence.write(root, modified, report, tables, comparisons)
            with self.assertRaisesRegex(ValueError, "reference"):
                evidence.verify(root, self.raw, self.batch)
            self.assertEqual(evidence.verify(root, self.raw, modified), report)

    def test_both_reports_and_nested_fields_are_checked(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve() / "new"
            evidence.write(root, self.batch, self.report, self.tables, self.comparisons)
            for name, field in (("audit.json", "Receipts"), ("comparisons.json", "Comparisons")):
                p = root/name
                before = p.read_bytes()
                doc = json.loads(before)
                doc[field] = {}
                p.write_text(json.dumps(doc), encoding="utf8")
                with self.assertRaisesRegex(ValueError, name):
                    evidence.verify(root, self.raw, self.batch)
                p.write_bytes(before)
            (root/"evidence.json").write_bytes(b'{"Rows": [], "Rows": []}')
            with self.assertRaisesRegex(ValueError, "duplicate"):
                evidence.verify(root, self.raw, self.batch)

    def test_an_extra_table_invalidates_the_directory(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve() / "new"
            evidence.write(root, self.batch, self.report, self.tables, self.comparisons)
            (root/"tables"/"other.json").write_bytes(b"{}")
            with self.assertRaisesRegex(ValueError, "16 named"):
                evidence.verify(root, self.raw, self.batch)
