"""Synthetic CT-08 checks. No original graph, model or private recordings needed."""
from contextlib import contextmanager, redirect_stdout
from copy import deepcopy
import io
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import numpy as np
import coast_graphs as c
from locked_rewire_checks import ring


@contextmanager
def registered_sources():
    """Restore only CT-08's registered lock text for synthetic protocol tests."""
    spec = c.read(c.PLAN)
    with TemporaryDirectory() as directory:
        root = Path(directory)
        for name in spec["Sources"]:
            data = (c.HERE / name).read_bytes()
            if name == "requirements.lock":
                pins = spec["Dependencies"]
                data = data.replace(b"numpy==2.2.6", b"numpy==" + pins["NumPy"].encode("ascii"))
                data = data.replace(b"pyarrow==26.0.1", b"pyarrow==" + pins["PyArrow"].encode("ascii"))
            (root / name).write_bytes(data)
        with patch.object(c, "HERE", root):
            yield root


class RegistrationChecks(unittest.TestCase):
    def test_current_lock_does_not_reproduce_ct08(self):
        with self.assertRaisesRegex(ValueError, "CT-08 source drift: requirements.lock"):
            c.read_plan()

    def test_changed_registered_lock_is_rejected(self):
        with registered_sources() as root:
            with (root / "requirements.lock").open("ab") as stream:
                stream.write(b"# changed")
            with self.assertRaisesRegex(ValueError, "CT-08 source drift: requirements.lock"):
                c.read_plan()


class CoastGraphs(unittest.TestCase):
    def setUp(self):
        self.tmp = TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name).resolve()
        with registered_sources():
            self.spec = c.read_plan()
        self.graph = graph = ring(257, 5)
        self.pairs = [[10*i, 10*i+5] for i in range(18)]
        self.mapping = dict(pairs=self.pairs, ids=graph.ids[self.pairs].astype(str).tolist(),
                            scales=[1.] * 9, features=c.coast_model.FEATURES)
        self.spec["Graph"] = c.fingerprint(graph)

    def test_ordered_locks_and_weights(self):
        slots = c.check_source(self.spec, self.graph, self.mapping)
        self.assertEqual([s["Slot"] for s in slots], list(range(4, 900, 50)))
        for i, row in enumerate(slots):
            self.assertEqual(row["Pair"], self.pairs[i])
            self.assertEqual(float.fromhex(row["Weight"]), self.graph.w[row["Slot"]])
        for a in (self.graph.row, self.graph.ids, self.graph.dst, self.graph.w):
            self.assertFalse(a.flags.writeable)

    def test_changed_graph_or_misaligned_nodes(self):
        for field in ("w", "ids", "row", "dst"):
            bad = deepcopy(self.graph)
            getattr(bad, field)[4] += 1
            with self.subTest(field=field), self.assertRaises(ValueError):
                c.check_source(self.spec, bad, self.mapping)
        for value in (0, np.nan, np.inf):
            bad = deepcopy(self.graph)
            bad.w[4] = value
            with self.assertRaises(ValueError):
                c.check_source(dict(self.spec, Graph=c.fingerprint(bad)), bad, self.mapping)
        for key in ("pairs", "ids"):
            wrong = deepcopy(self.mapping)
            wrong[key].reverse()
            with self.assertRaises(ValueError):
                c.check_source(self.spec, self.graph, wrong)

    def test_wrong_parent_and_reordered_mapping_even_with_matching_ids(self):
        f = self.root / "model.json"
        seal = self.root / "frozen.sha256"
        source = self.root / "mapping.json"
        source.write_text(c.encode(self.mapping), encoding="ascii")
        model = dict(mapping=self.mapping, weights=[.1]*9, version=self.spec["Candidate"],
                     plan=self.spec["TrainingPlan"], phase_seed=self.spec["PhaseSeed"], sources=c.coast_model.sources())
        f.write_text(c.encode(model), encoding="ascii")
        spec = dict(self.spec, ModelHash=c.coast_model.digest(f), MappingSource=c.coast_model.digest(source))
        seal.write_text(spec["ModelHash"], encoding="ascii")
        self.assertEqual(c.parent(spec, self.root, source), model)
        with self.assertRaisesRegex(ValueError, "wrong frozen"):
            c.parent(self.spec, self.root, source)
        wrong = deepcopy(self.mapping)
        wrong["pairs"].reverse()
        wrong["ids"].reverse()
        source.write_text(c.encode(wrong), encoding="ascii")
        with self.assertRaisesRegex(ValueError, "wrong B1"):
            c.parent(spec, self.root, source)
        with self.assertRaisesRegex(ValueError, "ordered mapping"):
            c.parent(dict(spec, MappingSource=c.coast_model.digest(source)), self.root, source)

    def synthetic(self):
        slots = c.check_source(self.spec, self.graph, self.mapping)
        policy = self.spec["Rewire"]
        self.spec["KnownTargets"] = {str(s): c.locked.rewire(self.graph, self.pairs, s, policy)[1]["Targets"]
                                     for s in policy["Seeds"]}
        self.folder = self.root / "graphs"
        self.candidate = self.root / "candidate"
        header = dict(Program=c.probe.digest(Path(c.__file__)), Slots=slots)
        for name, result in [("read_plan", self.spec), ("inputs", (self.graph, self.pairs, header))]:
            mock = patch.object(c, name, return_value=result)
            mock.start()
            self.addCleanup(mock.stop)
        self.enterContext(redirect_stdout(io.StringIO()))

    def test_two_independent_passes_recheck_and_no_overwrite(self):
        self.synthetic()
        with patch.object(c.locked, "rewire", wraps=c.locked.rewire) as rewire:
            c.run(self.candidate, self.folder, False)
            self.assertEqual(rewire.call_count, 6)
            self.assertTrue(all(args.args[0] is self.graph for args in rewire.call_args_list))
            c.run(self.candidate, self.folder, True)
            self.assertEqual(rewire.call_count, 6)
        with self.assertRaises(FileExistsError):
            c.run(self.candidate, self.folder, False)
        with self.assertRaises(ValueError):
            c.run(self.candidate, self.candidate / "output", False)
        report = self.folder / "summary.json"
        report.write_bytes(report.read_bytes() + b" ")
        with self.assertRaisesRegex(ValueError, "changed CT-08 summary"):
            c.run(self.candidate, self.folder, True)

    def test_wrong_target_or_corrupted_cache(self):
        self.synthetic()
        c.run(self.candidate, self.folder, False)
        a, b, _ = self.spec["Rewire"]["Seeds"]
        cache = c.cache_path(self.folder, a)
        for bad in (b"", c.cache_path(self.folder, b).read_bytes(), cache.read_bytes() + b"x"):
            cache.write_bytes(bad)
            with self.assertRaises(ValueError):
                c.run(self.candidate, self.folder, True)

    def test_incomplete_or_changed_build_trace(self):
        self.synthetic()
        c.run(self.candidate, self.folder, False)
        log = self.folder / "builds.jsonl"
        lines = log.read_bytes().splitlines(keepends=True)
        for bad in (lines[:-1], lines[::-1], lines + lines[:1]):
            log.write_bytes(b"".join(bad))
            with self.assertRaisesRegex(ValueError, "missing or reordered"):
                c.run(self.candidate, self.folder, True)
        for key, value in (("Repairs", [1, 2]), ("Weights", "bad"), ("Targets", "bad")):
            row = json.loads(lines[1])
            row[key] = value
            log.write_bytes(lines[0] + c.encode(row).encode() + b"".join(lines[2:]))
            with self.assertRaisesRegex(ValueError, "different repeated"):
                c.run(self.candidate, self.folder, True)

    def test_bad_expected_digest_stops_and_preserves_attempt(self):
        self.synthetic()
        self.spec["KnownTargets"]["95201"] = "0"*64
        with self.assertRaisesRegex(ValueError, "unregistered graph"):
            c.run(self.candidate, self.folder, False)
        rows = (self.folder / "builds.jsonl").read_bytes().splitlines()
        self.assertEqual(len(rows), 2)
        self.assertEqual(json.loads(rows[-1])["Failure"], "ValueError")
        self.assertFalse((self.folder / "summary.json").exists())
        self.assertFalse((self.folder / "frozen.sha256").exists())


if __name__ == "__main__":
    unittest.main()
