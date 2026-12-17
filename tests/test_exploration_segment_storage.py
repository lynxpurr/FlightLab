"""AF-05 journal publication failures, interrupted processes and strict recovery."""
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from exploration_readout import frames
from exploration_segment_storage import capture, publish, recover, write_chain


def committed(folder):
    return {p.name: p.read_bytes() for p in folder.glob("*.json")}


class SegmentStorageTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.folder = self.root/"recording"
        self.inputs = frames([.25, .25, "H", .25, 0, -.5, -.25, "H", .125, .375])

    def test_exclusive_publish_and_idempotent_resume(self):
        write_chain(self.folder, self.inputs, 3)
        prior = committed(self.folder)
        self.assertEqual(len(prior), 4)
        with self.assertRaises(FileExistsError):
            write_chain(self.folder, self.inputs, 3)
        with self.assertRaises(FileExistsError):
            publish(self.folder/min(prior), b"replacement")
        write_chain(self.folder, self.inputs, 3, resume=True)
        self.assertEqual(committed(self.folder), prior)
        self.assertEqual(len(list(self.folder.iterdir())), 4)
        self.assertEqual(recover(self.folder, self.inputs, 3).window, 10)

    def test_failed_flush_does_not_publish_or_replace(self):
        dest = self.root/"unit.json"
        with patch("exploration_segment_storage.os.fsync", side_effect=OSError("flush failed")):
            with self.assertRaises(OSError):
                publish(dest, b"abc")
        self.assertEqual(list(self.root.iterdir()), [])
        publish(dest, b"abc")
        self.assertEqual(dest.read_bytes(), b"abc")

    def test_failed_write_after_a_complete_segment(self):
        from exploration_segment_storage import write_payload
        calls = 0

        def short_write(out, data):
            nonlocal calls
            calls += 1
            if calls == 2:
                out.write(data[:len(data)//2])
                raise OSError("interrupted segment")
            write_payload(out, data)

        with patch("exploration_segment_storage.write_payload", short_write), self.assertRaises(OSError):
            write_chain(self.folder, self.inputs, 3)
        prior = committed(self.folder)
        self.assertEqual(len(prior), 1)
        self.assertEqual(len(list(self.folder.iterdir())), 1)
        with self.assertRaises(ValueError):
            recover(self.folder, self.inputs, 3)
        self.assertEqual(recover(self.folder, self.inputs, 3, partial=True).window, 3)
        write_chain(self.folder, self.inputs, 3, resume=True)
        self.assertEqual(committed(self.folder)[min(prior)], prior[min(prior)])
        write_chain(self.root/"full", self.inputs, 3)
        self.assertEqual(committed(self.folder), committed(self.root/"full"))

    def test_killed_writer_leaves_only_an_uncommitted_temporary_file(self):
        # Exit our disposable writer between the payload write and publication.
        root = Path(__file__).resolve().parents[1]
        script = """
import os, sys
from pathlib import Path
sys.path.insert(0, str(Path.cwd()/"tests"))
import exploration_segment_storage as store
from exploration_readout import frames
original = store.write_payload
def stop(out, data):
    if len(list(Path(sys.argv[1]).glob("*.json"))) == 1:
        out.write(data[:len(data)//2])
        out.flush()
        os._exit(72)
    original(out, data)
store.write_payload = stop
store.write_chain(Path(sys.argv[1]), frames([.25]*9), 3)
"""
        result = subprocess.run([sys.executable, "-I", "-B", "-c", script, self.folder], cwd=root)
        self.assertEqual(result.returncode, 72)
        self.assertEqual(len(committed(self.folder)), 1)
        temporary, = self.folder.glob("*.tmp")
        residue = temporary.read_bytes()
        self.assertTrue(residue)
        write_chain(self.folder, frames([.25]*9), 3, resume=True)
        self.assertEqual(temporary.read_bytes(), residue)
        write_chain(self.root/"full", frames([.25]*9), 3)
        self.assertEqual(committed(self.folder), committed(self.root/"full"))

    def test_no_repair_of_gaps_replacements_or_extra_records(self):
        for fault in ("gap", "swap", "repeat", "extra", "truncated"):
            folder = self.root/fault
            write_chain(folder, self.inputs, 3)
            first, second, third, last = sorted(folder.glob("*.json"))
            if fault == "gap":
                second.unlink()
            elif fault == "swap":
                left, right = first.read_bytes(), third.read_bytes()
                first.write_bytes(right)
                third.write_bytes(left)
            elif fault == "repeat":
                third.write_bytes(first.read_bytes())
            elif fault == "extra":
                (folder/"unexpected.json").write_bytes(first.read_bytes())
            else:
                last.write_bytes(last.read_bytes()[:20])
            damaged = committed(folder)
            with self.subTest(fault=fault), self.assertRaises(ValueError):
                write_chain(folder, self.inputs, 3, resume=True)
            self.assertEqual(committed(folder), damaged)

    def test_only_the_last_recording_can_be_partial(self):
        jobs = [(name, self.inputs, 3) for name in ("a", "b", "c")]
        self.folder.mkdir()
        with patch("exploration_segment_storage.batches", return_value=jobs):
            write_chain(self.folder/"a", self.inputs, 3)
            write_chain(self.folder/"b", self.inputs, 3)
            sorted((self.folder/"a").glob("*.json"))[-1].unlink()
            with self.assertRaises(ValueError):
                capture(self.folder, resume=True)
            self.assertFalse((self.folder/"c").exists())
            self.assertEqual(len(committed(self.folder/"a")), 3)
            write_chain(self.folder/"a", self.inputs, 3, resume=True)
            sorted((self.folder/"b").glob("*.json"))[-1].unlink()
            capture(self.folder, resume=True)
            for name in ("b", "c"):
                self.assertEqual(committed(self.folder/name), committed(self.folder/"a"))

    def test_wrong_source_or_schedule_never_appends(self):
        write_chain(self.folder, self.inputs, 3)
        sorted(self.folder.glob("*.json"))[-1].unlink()
        prior = committed(self.folder)
        other = [dict(self.inputs[0], Bank=.1875)]+self.inputs[1:]
        for source, width in ((other, 3), (self.inputs, 4), (self.inputs, True), (self.inputs, 0)):
            with self.assertRaises(ValueError):
                write_chain(self.folder, source, width, resume=True)
        self.assertEqual(committed(self.folder), prior)
