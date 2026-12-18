"""Hand counts and rejection cases for §12.4.8. No engine or flight data."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from intent_design import read_design
import intent_evidence as evidence
import intent_clock_review as review
from intent_timing import Receiver

DEV = "Dev.G3.e.ATower.101."


class ClockReviewTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        cls.root = Path(temp.name).resolve()
        cls.source = cls.root/"sync"
        cls.batch = evidence.example()
        cls.audit, tables, comparisons = evidence.assess(read_design(), cls.batch)
        evidence.write(cls.source, cls.batch, cls.audit, tables, comparisons)
        cls.result = review.report(cls.source)
        cls.rows = cls.result["Checks"]

    def test_hand_table_and_exact_source_bytes_for_all_four_modes(self):
        self.assertEqual(self.result["Totals"], dict(Checks=33, OnTime=16, Late=12, Unseen=4,
                                                     FirstOnly=1, Samples=49))
        self.assertEqual(self.result["EvidenceSHA256"], self.audit["EvidenceSHA256"])
        self.assertEqual(len(self.rows), 33)
        expected = {
            (5, 0, 8): (5, "OnTime"), (5, 0, 12): (5, "OnTime"),
            (5, 1, 8): (6, "OnTime"), (5, 1, 12): (6, "OnTime"),
            (5, 2, 8): (7, "Late"), (5, 2, 12): (7, "Late"),
            (6, 6, 8): (None, "Unseen"), (6, 6, 12): (12, "Late"),
        }
        for mode, intent, donor, bits in (
                ("Normal.AL", [1, 0], DEV+"Normal.AL", [1, 0]),
                ("Shuffle.AL", [1, 0], DEV+"Shuffle.BL", [0, 1]),
                ("Silent.AL", [1, 0], None, [0, 0]),
                ("Free.-L", [0, 0], None, [0, 0])):
            name = DEV+mode
            first, second = self.audit["Results"][name]["SampleSHA256"]
            found = {}
            for row in self.rows:
                if row["Case"] != name:
                    continue
                self.assertEqual((row["EndStep"], row["Reason"]), (12, "Normal"))
                a, b = row["Windows"]
                self.assertEqual(a, dict(Window=0, Sent=0, Intended=intent, Received=0, Source=donor,
                                         Delivered=bits, Status="OnTime", Sampled=0, SampleSHA256=first))
                key = (b["Sent"], row["Delay"], row["Through"])
                received, status = expected[key]
                found[key] = (b["Received"], b["Status"])
                self.assertEqual(b, dict(Window=1, Sent=key[0], Intended=intent, Received=received,
                                         Source=donor if received else None, Delivered=bits if received else None,
                                         Status=status, Sampled=6 if status == "OnTime" else None,
                                         SampleSHA256=second if status == "OnTime" else None))
            self.assertEqual(found, expected)

    def test_takeover_does_not_start_a_second_window(self):
        row, = [r for r in self.rows if r["Case"] == DEV+"Normal.BL"]
        self.assertEqual((row["Through"], row["EndStep"], row["Reason"], row["Delay"]),
                         (6, 6, "Takeover", None))
        first, = row["Windows"]
        self.assertEqual(first["Sampled"], 0)
        self.assertEqual(first["SampleSHA256"], self.audit["Results"][row["Case"]]["SampleSHA256"][0])
        record = self.record("Normal.BL")
        receiver = Receiver()
        with patch.object(receiver, "issue", wraps=receiver.issue) as issued:
            review.replay(receiver, record, 6, None, None)
            issued.assert_called_once_with(receiver.epoch, 0, 0)

    def test_one_sided_pair_reuses_checked_rows_without_comparing_late_bits(self):
        pair = self.result["Pair"]
        self.assertEqual((pair["Window"], pair["Status"]), (1, "OnlyNormal"))
        self.assertIsNone(pair["Changed"])
        for field, name, tick, sampled in (("Normal", "Normal.AL", 6, 6), ("Control", "Shuffle.AL", 7, None)):
            row = self.rows[pair[field]]
            self.assertEqual((row["Case"], row["Through"]), (DEV+name, 12))
            w = row["Windows"][1]
            self.assertEqual((w["Received"], w["Sampled"]), (tick, sampled))

    def record(self, mode):
        return deepcopy(next(r["Record"] for r in self.batch["Rows"]
                             if r["Record"] and r["Record"]["Case"] == DEV+mode))

    def test_unseen_payload_is_never_opened_and_late_cue_cannot_backfill(self):
        record = self.record("Normal.AL")
        record["Log"][4] = None
        receiver = Receiver()
        second = review.replay(receiver, record, 8, 6, 6)[1]
        self.assertIsNone(second["Delivered"])
        self.assertIsNone(second["SampleSHA256"])
        with self.assertRaises(ValueError):
            receiver.receive(receiver.epoch, 1, 6, [1, 0])
        with self.assertRaises(ValueError):
            receiver.sample(receiver.epoch, {"Tick": 6})

    def test_replay_resets_between_probes_and_rejects_stale_packets(self):
        receiver = Receiver()
        record = self.record("Normal.AL")
        review.replay(receiver, record, 8, 6, 6)
        old = receiver.epoch
        original = receiver.receive

        def stale(epoch, window, tick, bits):
            return original(old if window else epoch, window, tick, bits)

        with patch.object(receiver, "receive", side_effect=stale):
            with self.assertRaisesRegex(ValueError, r"Normal.AL.*window 1.*sent=5.*received=6.*epoch"):
                review.replay(receiver, record, 12, 5, 1)

    def test_clock_may_not_extend_or_start_after_termination(self):
        for mode, through, sent, delay in (("Normal.BL", 6, 5, 1), ("Normal.BL", 8, None, None),
                                           ("Normal.AL", 13, 6, 6), ("Normal.AL", 8, 5, True)):
            with self.subTest(mode=mode, through=through), self.assertRaises(ValueError):
                review.replay(Receiver(), self.record(mode), through, sent, delay)

    def test_replay_must_match_reference_even_if_totals_do_not_change(self):
        original = review.replay

        def wrong_source(*args):
            windows = original(*args)
            windows[1]["Source"] = DEV+"Normal.AR"
            return windows

        with patch.object(review, "replay", side_effect=wrong_source):
            with self.assertRaisesRegex(ValueError, r"Normal.AL.*window 1.*sent=5.*received=5"):
                review.report(self.source)

    def test_changed_driver_bytes_fail_before_publication(self):
        with patch.object(Receiver, "sample", return_value=b"wrong"):
            with self.assertRaisesRegex(ValueError, r"Normal.AL.*window 0.*sent=0.*received=0"):
                review.report(self.source)

    def test_reject_same_value_wrong_source_or_modified_score_before_replay(self):
        for filename in ("evidence.json", "audit.json"):
            path = self.source/filename
            before = path.read_bytes()
            doc = json.loads(before)
            if filename == "evidence.json":
                record = next(r["Record"] for r in doc["Rows"]
                              if r["Record"] and r["Record"]["Case"] == DEV+"Normal.AL")
                record["Log"][4]["Source"] = DEV+"Normal.AR"
            else:
                doc["Results"][DEV+"Normal.AL"]["Success"] = False
            try:
                path.write_text(json.dumps(doc), encoding="utf8")
                error = (r"Normal.AL.*window 1.*sent=6.*received=6.*receipt"
                         if filename == "evidence.json" else "audit.json")
                with patch.object(review, "replay", side_effect=AssertionError):
                    with self.assertRaisesRegex(ValueError, error):
                        review.report(self.source)
            finally:
                path.write_bytes(before)

    def test_forged_receipts_samples_totals_and_pair_are_rejected(self):
        for field, value in (("Source", DEV+"Normal.AR"), ("Received", 6.0),
                             ("Sampled", 7), ("SampleSHA256", "old")):
            bad = deepcopy(self.result)
            bad["Checks"][bad["Pair"]["Normal"]]["Windows"][1][field] = value
            with self.assertRaisesRegex(ValueError, r"Normal.AL.*window 1.*sent=5.*received=6"):
                review.check(bad, self.result)
        for modify in (
                lambda r: r["Pair"].update(Changed=True),
                lambda r: r["Pair"].update(Control=r["Pair"]["Normal"]),
                lambda r: r["Totals"].update(Samples=50),
                lambda r: r["Checks"].pop(),
                lambda r: r.update(EvidenceSHA256="wrong"),
                lambda r: r["Checks"][r["Pair"]["Control"]]["Windows"][1].update(Sampled=7),
                lambda r: next(x for x in r["Checks"] if x["EndStep"] == 6)["Windows"].append({})):
            bad = deepcopy(self.result)
            modify(bad)
            with self.assertRaises(ValueError):
                review.check(bad, self.result)

    def test_read_only_independent_verification_and_exclusive_output(self):
        def snapshot():
            return {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in self.source.rglob("*") if p.is_file()}

        before = snapshot()
        self.assertEqual(len(before), 19)
        path = self.root/"review.json"
        review.write(self.source, path)
        raw = path.read_bytes()
        self.assertEqual(json.loads(raw), self.result)
        with patch.object(review, "replay", side_effect=AssertionError):
            review.verify(self.source, raw)
            with self.assertRaisesRegex(ValueError, r"window 1.*sent=5.*received=7"):
                review.verify(self.source, raw.replace(b'"Status": "Late"', b'"Status": "OnTime"', 1))
            with self.assertRaisesRegex(ValueError, "duplicate"):
                review.verify(self.source, b'{"Pair": {}, "Pair": {}}')
        with self.assertRaises(FileExistsError):
            review.write(self.source, path)
        with self.assertRaises(ValueError):
            review.write(self.source, self.source/"tables"/"clock.json")
        self.assertEqual(path.read_bytes(), raw)
        self.assertEqual(snapshot(), before)


if __name__ == "__main__":
    unittest.main()
