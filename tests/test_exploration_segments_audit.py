"""Read counts and independent AF-05 long-recording checks."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from exploration_checkpoint import Session
from exploration_readout import frames
from exploration_segment_storage import batches, write_chain
from exploration_segments_audit import Metered, audit, compare, probe, synthetic


class SegmentAuditTests(unittest.TestCase):
    def test_measure_delivery_not_slice_length(self):
        inputs = frames([0, .25, -.25, "H", 0])
        counts = [0]*5
        section = Metered(inputs, 1, 4, counts)
        self.assertEqual(len(section), 3)
        self.assertEqual(counts, [0]*5)
        self.assertEqual(next(iter(section)), inputs[1])
        self.assertEqual(counts, [0, 1, 0, 0, 0])
        self.assertEqual(list(section), inputs[1:4])
        self.assertEqual(counts, [0, 2, 1, 1, 0])

    def test_fixed_schedule_and_partial_tail(self):
        inputs = frames([.25, .25, "H", .25, 0, -.5, .125, .375])
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)/"cuts"
            write_chain(folder, inputs, 3)
            group = compare(folder, inputs, 3)
            self.assertEqual(group["Full"], dict(Reads=17, Unique=8, Repeated=9, Maximum=3))
            self.assertEqual(group["Incremental"], dict(Reads=8, Unique=8, Repeated=0, Maximum=1))
            self.assertEqual(group["ProbeReadouts"], 24)
            self.assertEqual([s["FullReads"] for s in group["Segments"]], [3, 6, 8])
            self.assertEqual([s["IncrementalReads"] for s in group["Segments"]], [3, 3, 2])
            self.assertEqual([s["ProbeWindow"] for s in group["Segments"]], [3, 6, None])
            with self.assertRaises(ValueError):
                compare(folder, inputs[:-1], 3)
            with self.assertRaises(ValueError):
                compare(folder, inputs, 5)
            inputs[0]["Bank"] = .1875
            with self.assertRaises(ValueError):
                compare(folder, inputs, 3)

    def test_single_segment_has_no_probe(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)/"only"
            inputs = frames(["H"])
            write_chain(folder, inputs, 8)
            result = compare(folder, inputs, 8)
            self.assertEqual(result["Full"], result["Incremental"])
            self.assertEqual(result["ProbeReadouts"], 0)
            self.assertIsNone(result["Segments"][0]["ProbeSHA256"])

    def test_probe_rejects_different_output_or_next_state(self):
        frame = frames([.25])[0]
        for changed in ("output", "state"):
            restored = Session()
            commit = restored.commit

            def faulty_commit(frame):
                symbol, rows = commit(frame)
                if changed == "output":
                    rows["Silent"]["Limited"]["Yaw"] = 1
                else:
                    commit(dict(frame, Window=1, Tick=6))
                return symbol, rows

            with patch.object(restored, "commit", faulty_commit), self.assertRaisesRegex(ValueError, "continuation"):
                probe(Session(), Session(), restored, frame)

    def test_one_window_segments_do_not_double_advance_the_reference(self):
        inputs = frames([.25, "H", .25, .25])
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)/"positive-127"
            write_chain(folder, inputs, 1)
            group = compare(folder, inputs, 1)
            self.assertEqual(group["ProbeReadouts"], 36)
            self.assertEqual(group["Full"]["Reads"], 10)
            self.assertEqual(group["Incremental"]["Reads"], 4)
            with self.assertRaisesRegex(ValueError, "folders"):
                audit(Path(tmp))

    def test_source_is_rebuilt_from_index(self):
        jobs = list(batches())
        self.assertEqual(len(jobs), 4)
        for name, inputs, width in jobs:
            self.assertEqual(len(inputs), 4099)
            self.assertEqual(inputs, synthetic(1 if name.startswith("positive") else -1))
            self.assertIn(width, (127, 512))

    def test_long_sequence_across_both_segment_widths(self):
        with TemporaryDirectory() as tmp:
            inputs = synthetic(1)
            final = []
            for width in (127, 512):
                folder = Path(tmp)/str(width)
                write_chain(folder, inputs, width)
                result = compare(folder, inputs, width)
                ends = list(range(width, 4099, width))+[4099]
                self.assertEqual([s["Stop"] for s in result["Segments"]], ends)
                self.assertEqual(result["Full"]["Reads"], sum(ends))
                self.assertEqual(result["Incremental"]["Repeated"], 0)
                self.assertEqual(result["Incremental"]["Reads"], 4099)
                self.assertEqual(result["ProbeReadouts"], (len(ends)-1)*12)
                final.append(result["Segments"][-1]["CheckpointSHA256"])
            self.assertEqual(final[0], final[1])
