"""Segment checks start at a verified boundary, never at an untrusted file."""
from copy import deepcopy
from hashlib import sha256
from itertools import product
import json
import unittest
from unittest.mock import patch

from exploration_checkpoint import Session
from exploration_drive_audit import count
from exploration_readout import frames, stream
from exploration_segments import Boundary, encode


class SegmentTests(unittest.TestCase):
    def test_reverse_count_can_start_from_each_prior_value(self):
        for initial in range(4):
            for n in range(8):
                for symbols in product((1, "H"), repeat=n):
                    expected = initial
                    for x in symbols:
                        expected = min(expected+1, 3) if x == 1 else max(expected-1, 0)
                    self.assertEqual(count(symbols, 1, initial), expected)

    def test_each_boundary_matches_full_restore_and_next_output(self):
        inputs = frames(["H", 0, .25, .25, "H", .25, -.5, -.5, 0, -.5, .25])
        expected = list(stream(inputs, len(inputs)))
        full = Session()
        boundary = Boundary()
        for stop in (1, 4, 6, 9, 11):
            part = inputs[boundary.window:stop]
            original = boundary.checkpoint
            raw = boundary.build(part)
            for frame in part:
                full.commit(frame)
            with patch("exploration_checkpoint.evaluate", side_effect=AssertionError("called readout")):
                after = boundary.follow(raw, part, stop)
            self.assertEqual(boundary.checkpoint, original)
            self.assertEqual(after.checkpoint, full.checkpoint())
            self.assertEqual(after.window, stop)
            restored = after.session()
            self.assertEqual(restored.checkpoint(), after.checkpoint)
            if stop < len(inputs):
                with self.assertRaises(ValueError):
                    restored.commit(inputs[stop])
                restored.resume()
                self.assertEqual(restored.commit(inputs[stop]), expected[stop])
                self.assertEqual(after.session().checkpoint(), after.checkpoint)
            boundary = after

    def test_tampering_does_not_poison_retry(self):
        inputs = frames([.25, .25, .25, "H", .25, .25])
        origin = Boundary()
        left = origin.follow(origin.build(inputs[:2]), inputs[:2], 2)
        raw = left.build(inputs[2:])
        prior = left.checkpoint
        for key in ("Format", "Plan", "Start", "Stop", "PreviousSHA256", "StartPrefixSHA256",
                    "EndPrefixSHA256", "SegmentSHA256", "CheckpointSHA256", "Checkpoint"):
            damaged = json.loads(raw)
            damaged.pop(key)
            with self.assertRaises(ValueError):
                left.follow(json.dumps(damaged).encode(), inputs[2:], 6)
        for change in (
            lambda r: r.update(Start=2.0),
            lambda r: r.update(Stop=7),
            lambda r: r.update(PreviousSHA256="0"*64),
            lambda r: r.update(StartPrefixSHA256=r["EndPrefixSHA256"]),
            lambda r: r.update(SegmentSHA256=r["StartPrefixSHA256"]),
            lambda r: r.update(Extra=1),
            lambda r: r["Checkpoint"].update(RandomState=0),
            lambda r: r["Checkpoint"]["Drives"]["Habituation"].update(Counts=[0]*5),
        ):
            damaged = json.loads(raw)
            change(damaged)
            with self.assertRaises(ValueError):
                left.follow(json.dumps(damaged).encode(), inputs[2:], 6)
        for bad in (raw[:-8], b'{"Start":2,'+raw[1:], b"null"):
            with self.assertRaises(ValueError):
                left.follow(bad, inputs[2:], 6)
        self.assertEqual(left.checkpoint, prior)
        self.assertEqual(left.follow(raw, inputs[2:], 6).window, 6)

    def test_recomputed_checksum_cannot_authorize_changed_counts(self):
        inputs = frames([.25, .25, "H", .25])
        root = Boundary()
        left = root.follow(root.build(inputs[:2]), inputs[:2], 2)
        raw = left.build(inputs[2:])
        record = json.loads(raw)
        counts = record["Checkpoint"]["Drives"]["Habituation"]["Counts"]
        self.assertEqual(counts[3], 2)
        counts[3] = 1
        record["CheckpointSHA256"] = sha256(encode(record["Checkpoint"])).hexdigest()
        with self.assertRaises(ValueError):
            left.follow(encode(record), inputs[2:], 4)
        self.assertEqual(left.follow(raw, inputs[2:], 4).window, 4)

    def test_wrong_branch_same_bin_and_incomplete_inputs(self):
        source = frames([0, .25, .5, "H"])
        other = frames([.125, .25, .5, "H"])
        root = Boundary()
        a, b = (root.follow(root.build(rows[:2]), rows[:2], 2) for rows in (source, other))
        self.assertNotEqual(a.checkpoint, b.checkpoint)
        raw = a.build(source[2:])
        for parent, records, stop in (
            (b, other[2:], 4), (a, source[2:3], 4), (a, source[2:], 3), (a, source[2:], 4.0),
            (a, source[2:][::-1], 4), (a, [dict(source[2], Bank=.4375), source[3]], 4),
            (a, [source[2], source[2]], 4), (a, [dict(source[2], Tick=1), source[3]], 4),
            (a, [dict(source[2], Bank=True), source[3]], 4),
        ):
            with self.assertRaises(ValueError):
                parent.follow(raw, records, stop)
        with self.assertRaises(ValueError):
            a.build([])
        end = a.follow(raw, source[2:], 4)
        with self.assertRaises(ValueError):
            end.follow(raw, source[2:], 4)

    def test_observer_and_future_are_outside_segment(self):
        inputs = frames([.25, "H", -.5])
        decorated = [dict(x, Map=3, Score=1, Future=2, PairedCommand=4, PeerPrivate=8) for x in inputs]
        root = Boundary()
        raw = root.build(inputs)
        self.assertEqual(root.build(decorated), raw)
        end = root.follow(raw, decorated, 3)
        alt = deepcopy(inputs)
        alt.append(dict(Window=3, Tick=18, Observed=True, Bank=0))
        self.assertEqual(root.follow(raw, alt[:3], 3).checkpoint, end.checkpoint)
        with self.assertRaises(ValueError):
            root.follow(raw, alt, 3)
