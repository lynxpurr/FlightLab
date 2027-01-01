import json
from pathlib import Path
import struct
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import intent_clock_review as clock
from intent_design import read_design
import intent_evidence as evidence
import intent_sense as sense
import intent_sense_clock as samples
import intent_sense_decode as reader


HIDDEN = bytes.fromhex("01000000803e000000be0000003f0000")
CENTER = b"\x01"+bytes(8)


def replace_word(raw, offset, word):
    return raw[:offset]+word.to_bytes(4, "little")+raw[offset+4:]


class DraftDecoderTests(unittest.TestCase):
    def test_no_implicit_metadata_or_encoder_dependency(self):
        with patch.object(sense, "encode", side_effect=AssertionError):
            self.assertEqual(reader.decode(HIDDEN), dict(Cue=[1, 0], Tower=dict(Visible=False),
                             Arch=dict(Visible=False), Self=dict(Bank=.25, BodyRate=dict(Y=-.125, Z=.5))))

    def test_same_length_different_landmark(self):
        for first, second, name in ((CENTER, b"\x00", "Tower"), (b"\x00", CENTER, "Arch")):
            result = reader.decode(HIDDEN[:14]+first+second)
            self.assertEqual(result[name], dict(Visible=True, Azimuth=0, Elevation=0))
            self.assertEqual(result["Tower" if name == "Arch" else "Arch"], dict(Visible=False))

    def test_reject_malformed_and_noncanonical_packets(self):
        full = HIDDEN[:14]+CENTER*2
        for bad in (None, [], bytearray(HIDDEN), b"", HIDDEN[:-1], HIDDEN+bytes(8),
                    full[:-8], full[:16], full+b"\x00", b"\x01\x01"+HIDDEN[2:],
                    b"\x02"+HIDDEN[1:], HIDDEN[:14]+b"\x02\x00", HIDDEN[:-1]+b"\xff"):
            with self.assertRaises(ValueError):
                reader.decode(bad)

    def test_every_scalar_rejects_negative_zero_nonfinite_and_overflow(self):
        full = HIDDEN[:14]+CENTER*2
        for pos, limit in ((2, 0x40490fdb), (6, 0x7f7fffff), (10, 0x7f7fffff),
                           (15, 0x3f860a92), (19, 0x3f060a92), (24, 0x3f860a92), (28, 0x3f060a92)):
            for sign in (0, 0x80000000):
                for word in (1, limit):
                    reader.decode(replace_word(full, pos, word | sign))
                for word in (limit+1, 0x7f800000, 0x7fc00001, 0x80000000):
                    with self.assertRaises(ValueError):
                        reader.decode(replace_word(full, pos, word | sign))

    def test_changed_payload_can_be_well_formed(self):
        for raw in (bytes(2)+HIDDEN[2:], replace_word(HIDDEN, 6, 0x80000001)):
            self.assertNotEqual(reader.decode(raw), reader.decode(HIDDEN))
            with self.assertRaisesRegex(ValueError, "mismatch"):
                reader.check_payload(raw, HIDDEN)
        self.assertEqual(reader.decode(HIDDEN), reader.check_payload(HIDDEN, HIDDEN))
        self.assertEqual(reader.decode(replace_word(HIDDEN, 10, 1))["Self"]["BodyRate"]["Z"],
                         struct.unpack("<f", bytes.fromhex("01000000"))[0])

    def test_all_bit_positions_prefixes_and_grid(self):
        result = reader.vectors(sense.report())
        self.assertEqual(result, dict(Decoded=116, RejectMarkers=10, Prefixes=2688,
                                      Flips=21504, Invalid=6586, ValidChanges=14918))

    def test_reject_swap_of_valid_vector_lines_and_bad_reject_marker(self):
        lines = sense.report().splitlines(keepends=True)
        lines[0], lines[1] = lines[1], lines[0]
        with self.assertRaisesRegex(ValueError, "line 1"):
            reader.vectors(b"".join(lines))
        lines[0], lines[1] = lines[1], lines[0]
        lines[-1] = b"00\n"
        with self.assertRaisesRegex(ValueError, "line 126"):
            reader.vectors(b"".join(lines))


class SampleBindingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        folder = TemporaryDirectory()
        cls.addClassCleanup(folder.cleanup)
        cls.source = Path(folder.name).resolve()/"sync"
        batch = evidence.example()
        evidence.write(cls.source, batch, *evidence.assess(read_design(), batch))
        cls.raw = json.dumps(clock.report(cls.source)).encode()
        cls.saved = json.dumps(samples.report(cls.source, cls.raw)).encode()

    def test_replay_and_read_only_saved_inputs(self):
        expected = dict(Sampled=49, Absent=16, Bytes=1440, Distinct=6, SharedAcrossCases=3)
        self.assertEqual(reader.windows(self.source, self.raw), expected)
        with patch.object(sense, "encode", side_effect=AssertionError):
            self.assertEqual(reader.windows(self.source, self.raw, self.saved), expected)

    def test_valid_bytes_cannot_authorize_a_different_window_or_an_absent_sample(self):
        for index in (0, 13):
            doc = json.loads(self.saved)
            row = doc["Checks"][index]
            row["Inputs"][1] = row["Inputs"][0]
            with self.assertRaisesRegex(ValueError, "window 1"):
                reader.windows(self.source, self.raw, json.dumps(doc).encode())

    def test_one_visibility_bit_can_exchange_the_two_landmarks(self):
        doc = json.loads(self.saved)
        row = doc["Checks"][0]
        original = bytes.fromhex(row["Inputs"][1])
        self.assertEqual(original[14:], b"\x00"+CENTER)
        changed = original[:14]+b"\x01"+original[15:]
        fields = reader.decode(changed)
        self.assertEqual(fields["Tower"], dict(Visible=True, Azimuth=2.0**-149, Elevation=0))
        self.assertEqual(fields["Arch"], dict(Visible=False))
        with self.assertRaises(reader.PayloadMismatch):
            reader.check_payload(changed, original)
        row["Inputs"][1] = changed.hex()
        with self.assertRaisesRegex(ValueError, "window 1"):
            reader.windows(self.source, self.raw, json.dumps(doc).encode())

    def test_identical_payloads_do_not_bind_case(self):
        doc = json.loads(self.saved)
        silent = next(row for row in doc["Checks"] if row["Case"].endswith("Silent.AL"))
        free = next(row for row in doc["Checks"] if row["Case"].endswith("Free.-L"))
        self.assertEqual(silent["Inputs"], free["Inputs"])
        silent["Case"] = free["Case"]
        with self.assertRaisesRegex(ValueError, "metadata"):
            reader.windows(self.source, self.raw, json.dumps(doc).encode())
