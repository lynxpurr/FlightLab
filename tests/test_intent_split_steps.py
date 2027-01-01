"""Cut a synthetic straight step in half. Never synthesize lengths for the old evidence."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import intent_crossings as crossing
from intent_design import read_design
import intent_evidence as evidence
import intent_split_steps as split


class SplitStepTests(unittest.TestCase):
    def test_totals(self):
        self.assertEqual(split.check(), dict(Checks=120, Planned=80, Free=40, Success=16,
                                             Arrived=36, InterruptedAfterArrival=16))

    def test_cutoff_limits_the_visible_prefix(self):
        full = split.record("ArchFirst", True, 12)
        for end in (5, 6, 7):
            short = split.record("ArchFirst", True, end)
            self.assertEqual(short["Distances"], full["Distances"][:end+1])
            self.assertEqual(short["Segments"], full["Segments"][:end])
            result = crossing.review(short)["Segment"]
            self.assertFalse(result["Success"])
            self.assertEqual(result["First"], "Arch" if end >= 6 else None)
            self.assertEqual(result["FirstAt"], "1/4" if end >= 6 else None)
            self.assertEqual(result["ArrivalAt"], "2/5" if end == 7 else None)
            short["Segments"].append(dict(Step=end+1, Length2=0))
            with self.assertRaises(ValueError):
                crossing.review(short)

    def test_tangent_at_middle_not_reassigned_to_step_seven(self):
        whole = crossing.review(split.record("Tangent", False, 12))["Segment"]
        half = crossing.review(split.record("Tangent", True, 12))["Segment"]
        self.assertEqual((whole["FirstStep"], whole["FirstAt"]), (7, "1/2"))
        self.assertEqual((half["FirstStep"], half["FirstAt"]), (6, "1"))
        self.assertIsNone(half["ArrivalAt"])

    def test_changed_timestamps_first_and_post_takeover_are_detected(self):
        original = crossing.review
        for field, value in (("FirstAt", "0"), ("FirstStep", 7), ("First", "Arch"),
                             ("ArrivalAt", "2/5"), ("ArrivalStep", 7)):
            def wrong(row):
                output = original(row)
                if row["EndStep"] == 6:
                    output["Segment"][field] = value
                return output

            with (self.subTest(field=field), patch.object(crossing, "review", side_effect=wrong),
                  self.assertRaises(ValueError)):
                split.check()

    def test_late_conflict_still_rejected_after_valid_first_and_arrival(self):
        row = split.record("TowerFirst", True, 12)
        row["Distances"][7].update(Tower2=100, Arch2=100)
        row["Segments"][6]["Length2"] = 300
        with self.assertRaisesRegex(crossing.Overlap, "step 7"):
            crossing.review(row)


class LegacyCrossingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.batch = evidence.example()
        cls.audit, cls.tables, cls.comparisons = evidence.assess(read_design(), cls.batch)

    def test_read_only_evidence_and_rejection_of_an_edited_source(self):
        with TemporaryDirectory() as tmp:
            d = Path(tmp)/"evidence"
            evidence.write(d, self.batch, self.audit, self.tables, self.comparisons)
            before = {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in d.rglob("*.json")}
            self.assertEqual(len(before), 19)
            with patch.object(crossing, "contacts", side_effect=AssertionError):
                result = split.check_saved(d)
            self.assertEqual(result, dict(Records=12, EndpointComplete=11, Tasks=720, Known=9,
                                          FreeRecorded=2, SegmentComplete=0, Success=3, Arrived=4))
            self.assertEqual(before, {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in d.rglob("*.json")})
            (d/"audit.json").write_text("{}", encoding="utf8")
            with self.assertRaisesRegex(ValueError, "audit.json"):
                split.check_saved(d)

    def test_no_crossing_or_score_may_be_imputed(self):
        original = crossing.review
        for layer, field, value in (("Segment", "Success", False), ("Segment", "ArrivalAt", "0"),
                                    ("Endpoint", "Target", None), ("Endpoint", "FirstStep", 7)):
            def wrong(row):
                result = original(row)
                result[layer][field] = value
                return result

            with (self.subTest(layer=layer, field=field), patch.object(crossing, "review", side_effect=wrong),
                  self.assertRaises(ValueError)):
                split.compare(self.batch, self.audit)
