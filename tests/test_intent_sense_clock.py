"""Verify the §12.4.10 sampling boundary against saved §12.4.7 and §12.4.8 evidence."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from intent_design import read_design
import intent_clock_review as clock
import intent_evidence as evidence
import intent_sense as sense
import intent_sense_clock as review


class SampleClockTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        cls.root = Path(temp.name).resolve()
        cls.source = cls.root/"sync"
        batch = evidence.example()
        evidence.write(cls.source, batch, *evidence.assess(read_design(), batch))
        cls.clock = clock.report(cls.source)
        cls.raw = json.dumps(cls.clock).encode()
        cls.result = review.report(cls.source, cls.raw)

    def test_all_input_lengths_and_bit_patterns(self):
        self.assertEqual(self.result["ClockSHA256"], sha256(self.raw).hexdigest())
        self.assertEqual(self.result["EvidenceSHA256"], self.clock["EvidenceSHA256"])
        self.assertEqual(self.result["Totals"], dict(Checks=33, First=33, Second=16, Missing=16,
                                                     Bytes=1440, Distinct=6))
        cues = {"Normal.AL": "0100", "Normal.BL": "0001", "Shuffle.AL": "0001",
                "Silent.AL": "0000", "Free.-L": "0000"}
        for row, probe in zip(self.result["Checks"], self.clock["Checks"], strict=True):
            prefix = cues[probe["Case"].removeprefix(clock.DEV)]
            first = prefix+"0000803e000000be0000003f01920a86bf920a063f01920a863f920a06bf"
            second = prefix+"000080be0000003e000000bf00010000000000000000"
            self.assertEqual(row["Case"], probe["Case"])
            self.assertEqual(row["Through"], probe["Through"])
            expected = [first]
            if probe["Reason"] != "Takeover":
                expected.append(second if probe["Delay"] in (0, 1) else None)
            self.assertEqual(row["Inputs"], expected)

    def test_current_observation_and_receipt_only_at_successful_samples(self):
        actual = []
        expected = []
        for probe in self.clock["Checks"]:
            for w in probe["Windows"]:
                if w["Sampled"] is not None:
                    expected.append((w["Sampled"], w["Delivered"]))

        def capture(obs, cue, tick):
            self.assertEqual(set(obs), {"Version", "Tick", "Self", "Tower", "Arch"})
            self.assertEqual(obs["Tick"], tick)
            if tick == 6:
                self.assertEqual(obs["Tower"], {"Visible": False})
            actual.append((tick, cue))
            return original(obs, cue, tick)

        original = sense.encode
        with patch.object(sense, "encode", side_effect=capture), patch.object(
                review, "observation", wraps=review.observation) as fetched:
            self.assertEqual(review.report(self.source, self.raw), self.result)
        self.assertEqual([c.args for c in fetched.call_args_list], [(t,) for t, _ in expected])
        self.assertEqual(actual, expected)
        self.assertEqual(len(actual), 49)

    def test_only_normal_has_a_second_input_and_zero_cue_is_not_a_timeout(self):
        a, b = self.clock["Pair"]["Normal"], self.clock["Pair"]["Control"]
        rows = self.result["Checks"]
        self.assertIsNotNone(rows[a]["Inputs"][1])
        self.assertIsNone(rows[b]["Inputs"][1])
        self.assertEqual(self.result["Pair"], self.clock["Pair"])
        self.assertIsNone(self.result["Pair"]["Changed"])
        silent = [r["Inputs"] for r in rows if r["Case"].endswith("Silent.AL")]
        free = [r["Inputs"] for r in rows if r["Case"].endswith("Free.-L")]
        self.assertEqual(silent, free)
        self.assertEqual(sum(v is not None and v.startswith("0000") for _, v in silent), 4)

    def test_reject_invalid_clock_before_sampling(self):
        for change in (lambda rows: rows[0]["Windows"][1].update(Source=clock.DEV+"Normal.AR"),
                       lambda rows: rows[13]["Windows"][1].update(Sampled=6, Delivered=[0, 0]),
                       lambda rows: rows[-1]["Windows"].append(rows[0]["Windows"][1])):
            bad = deepcopy(self.clock)
            change(bad["Checks"])
            with patch.object(review, "observation", side_effect=AssertionError), self.assertRaises(ValueError):
                review.report(self.source, json.dumps(bad).encode())

    def test_duplicate_and_ineligible_callbacks_fail_before_observation(self):
        replay = clock.replay

        def extra(receiver, record, through, sent, delay, *, on_sample):
            result = replay(receiver, record, through, sent, delay, on_sample=on_sample)
            on_sample(0 if delay == 0 else 6, [1, 0])
            return result

        records, checked = clock.verified_records(self.source, self.raw)
        for index, calls in ((0, [0, 6]), (4, [0])):
            probe = checked["Checks"][index]
            record = records[probe["Case"]]
            with patch.object(clock, "replay", side_effect=extra), patch.object(
                    review, "observation", wraps=review.observation) as fetched:
                with self.assertRaisesRegex(ValueError, "unexpected sample"):
                    review.replay(review.Receiver(), record, probe, 5)
            self.assertEqual([c.args[0] for c in fetched.call_args_list], calls)

    def test_stale_angles_and_wrong_input_bytes_fail_at_their_window(self):
        old = review.observation(0)
        current = review.observation(6)
        current["Tower"] = old["Tower"]
        with patch.object(review, "observation", side_effect=[old, current]):
            with self.assertRaisesRegex(ValueError, r"Normal.AL.*window 1.*sent=5.*received=5"):
                review.report(self.source, self.raw)
        with patch.object(sense, "encode", return_value=bytes(32)):
            with self.assertRaisesRegex(ValueError, "window 0"):
                review.report(self.source, self.raw)

    def test_independent_check_catches_fallback_reuse_and_source_substitution(self):
        raw = json.dumps(self.result).encode()
        with patch.object(sense, "encode", side_effect=AssertionError), patch.object(
                clock, "replay", side_effect=AssertionError):
            review.verify(self.source, self.raw, raw)
            with self.assertRaises(ValueError):
                review.verify(self.source, self.raw+b"\n", raw)
        for replacement in (self.result["Checks"][13]["Inputs"][0], "00"*24):
            bad = deepcopy(self.result)
            bad["Checks"][13]["Inputs"][1] = replacement
            with self.assertRaisesRegex(ValueError, "Shuffle.AL.*window 1"):
                review.verify(self.source, self.raw, json.dumps(bad).encode())
        bad = deepcopy(self.result)
        bad["Checks"][-1]["Inputs"].append(None)
        with self.assertRaises(ValueError):
            review.verify(self.source, self.raw, json.dumps(bad).encode())

    def test_exclusive_write_and_read_only_verification(self):
        path = self.root/"review.json"

        def saved():
            return {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in self.source.rglob("*.json")}

        before = saved()
        review.write(self.source, self.raw, path)
        self.assertEqual(json.loads(path.read_bytes()), self.result)
        with self.assertRaises(FileExistsError):
            review.write(self.source, self.raw, path)
        with self.assertRaises(ValueError):
            review.write(self.source, self.raw, self.source/"review.json")
        self.assertEqual(saved(), before)


if __name__ == "__main__":
    unittest.main()
