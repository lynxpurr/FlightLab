"""AF-05 restart boundaries use committed observations only."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from exploration_checkpoint import Session
from exploration_readout import frames, stream


class CheckpointTests(unittest.TestCase):
    def test_empty_and_committed_state(self):
        run = Session()
        empty = json.loads(run.checkpoint())
        self.assertEqual((empty["Window"], empty["Tick"], empty["RandomState"]), (0, 0, 65001))
        self.assertEqual(empty["PrefixSHA256"],
                         "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
        inputs = frames(["H", 0, .25, .25, -.5])
        for row in inputs:
            run.commit(row)
        saved = json.loads(run.checkpoint())
        self.assertEqual((saved["Window"], saved["Tick"]), (5, 30))
        self.assertEqual(saved["Drives"]["Habituation"], dict(Window=5, Previous=-2, Counts=[1, 0, 0, 1, 0]))
        self.assertEqual(saved["Drives"]["Novelty"], dict(Window=5, Previous=-2, Counts=[0]*5))
        self.assertNotEqual(saved["RandomState"], 65001)
        end = Session.restore(run.checkpoint(), inputs)
        self.assertEqual(end.checkpoint(), run.checkpoint())

    def test_prefix_digest_is_over_delivered_single_precision_bytes(self):
        run = Session()
        for row in frames(["H", 0, -.25, .5]):
            run.commit(row)
        # Big-endian IEEE 754 values. H and B are single-byte tags.
        payload = bytes.fromhex("48 42 00000000 42 be800000 42 3f000000")
        raw = run.checkpoint()
        self.assertEqual(json.loads(raw)["PrefixSHA256"], sha256(payload).hexdigest())
        same_delivery = frames(["H", 0, -.25, .5+2**-30])
        with patch("exploration_checkpoint.evaluate", side_effect=AssertionError("replayed readout")):
            self.assertEqual(Session.restore(raw, same_delivery).checkpoint(), raw)

    def test_every_cut_round_trips_to_disk_including_both_endpoints(self):
        inputs = frames(["H", 0, .125, -.25, -.375, -.5, "H", .25])
        expected = list(stream(inputs, 8))
        source = Session()
        with TemporaryDirectory() as folder:
            for k in range(9):
                path = Path(folder)/f"{k}.json"
                source.save(path)
                with self.assertRaises(FileExistsError):
                    source.save(path)
                saved = path.read_bytes()
                resumed = Session.restore(saved, inputs[:k])
                self.assertEqual(resumed.checkpoint(), saved)
                resumed.resume()
                self.assertEqual([resumed.commit(row) for row in inputs[k:]], expected[k:])
                if k < 8:
                    self.assertEqual(source.commit(inputs[k]), expected[k])

    def test_pause_preview_retry_and_rejected_steps_do_not_advance(self):
        inputs = frames([.25, .25, -.5])
        run = Session()
        run.commit(inputs[0])
        run.pause()
        raw = run.checkpoint()
        expected = list(stream(inputs, 3))
        for session in (run, Session.restore(raw, inputs[:1])):
            with self.assertRaises(ValueError):
                session.commit(inputs[1])
            self.assertEqual(session.preview(inputs[1]), expected[1])
            session.resume()
            session.preview(dict(inputs[1], Bank=.5))
            for bad in (inputs[0], inputs[2], dict(inputs[1], Bank=True), dict(inputs[1], Tick=0)):
                with self.assertRaises(ValueError):
                    session.commit(bad)
            self.assertEqual(session.checkpoint(), raw)
            self.assertEqual(session.commit(inputs[1]), expected[1])
            self.assertEqual(session.commit(inputs[2]), expected[2])

    def test_reject_corruption_before_resume(self):
        prefix = frames([.5, .5, .5, 0])
        session = Session()
        for row in prefix:
            session.commit(row)
        raw = session.checkpoint()
        for change in (
            lambda d: d.update(Format="future"),
            lambda d: d.update(Plan="other"),
            lambda d: d.update(Window=4.0),
            lambda d: d.update(Tick=25),
            lambda d: d.update(RandomState=65001),
            lambda d: d.update(PrefixSHA256="0"*64),
            lambda d: d.update(Unknown=1),
            lambda d: d["Drives"].pop("Off"),
            lambda d: d["Drives"]["Background"].update(Window=3),
            lambda d: d["Drives"]["Novelty"].update(Previous=False),
            lambda d: d["Drives"]["Habituation"].update(Counts=[0]*5),
            lambda d: d["Drives"].update(Off=d["Drives"]["Habituation"]),
        ):
            data = json.loads(raw)
            change(data)
            with self.subTest(line=change.__code__.co_firstlineno), self.assertRaises(ValueError):
                Session.restore(json.dumps(data).encode(), prefix)
        for bad in (raw[:25], b'{"Tick":24,'+raw[1:], b'null', b'{}', b'[]'):
            with self.assertRaises(ValueError):
                Session.restore(bad, prefix)
        self.assertEqual(session.checkpoint(), raw)

    def test_same_symbols_and_same_final_state_do_not_authorize_a_different_prefix(self):
        prefix = frames([0, "H", "H", "H"])
        run = Session()
        for row in prefix:
            run.commit(row)
        raw = run.checkpoint()
        for different in (prefix[:3], prefix+[None], frames([.125, "H", "H", "H"]),
                          frames(["H"]*4), frames([-0.0, "H", "H", "H"]),
                          [prefix[0], prefix[2], prefix[1], prefix[3]]):
            with self.assertRaises(ValueError):
                Session.restore(raw, different)
        decorated = [dict(row, Score=9, Visits=1, Map=2, Future=3, PeerPrivate=4, PairedCommand=5) for row in prefix]
        self.assertEqual(Session.restore(raw, decorated).checkpoint(), raw)

    def test_bad_length_fails_without_inspecting_the_suffix(self):
        class Unreadable(dict):
            def get(self, *args):
                raise AssertionError("future frame inspected")

        with self.assertRaises(ValueError):
            Session.restore(Session().checkpoint(), [Unreadable()])

    def test_branch_at_cut_without_consuming_any_future(self):
        prefix = frames([.25, .25])
        run = Session()
        for row in prefix:
            run.commit(row)
        raw = run.checkpoint()
        for x in ("H", 0, .25, -.25, .5):
            branch = Session.restore(raw, prefix)
            branch.resume()
            suffix = frames([.25, .25, x])
            self.assertEqual(branch.commit(suffix[-1]), list(stream(suffix, 3))[-1])
        self.assertEqual(run.checkpoint(), raw)
