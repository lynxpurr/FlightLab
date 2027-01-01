"""Synthetic CT-04 checks. No graph, private layouts or trained weights required."""
import inspect
import json
from pathlib import Path
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import coast_model as model
import coast_audit as audit
import coast_split
import train_coast as fit


class CoastTrainingTests(unittest.TestCase):
    def test_reserved_splits_and_fingerprints(self):
        spec = model.plan()
        self.assertEqual(spec["FitCases"], ["S1", "S2", "S3", "S4"])
        self.assertNotIn("S5", spec["FitCases"])
        self.assertEqual(model.digest(model.HERE / "coast.py"), spec["TeacherSha256"])
        self.assertEqual(model.PLAN_HASH, coast_split.PLAN_HASH)
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp) / "reserve"
            coast_split.seal(folder)
            self.assertEqual(model.digest(folder / "private.json"), (folder / "commitment.txt").read_text("ascii"))
            private = json.loads((folder / "private.json").read_bytes())
            with self.assertRaises(FileExistsError):
                coast_split.seal(folder)
        rows = spec["Train"] + spec["Validation"] + private["Layouts"]
        for key, public in [("A", 600), ("B", 1700), ("C", 2800), ("Offset", 100), ("Shift", 0)]:
            self.assertEqual(len({row[key] for row in rows} | {public}), len(rows)+1)
        seeds = {row["Seed"] + i for row in rows for i in range(2)}
        self.assertEqual(len(seeds), 10)
        self.assertFalse(seeds.intersection([52001, 52002, 52003, 52004, spec["PhaseSeed"]]))

    def test_sensory_channels_only_follow_visible_objects(self):
        obs = [0.]*38
        self.assertEqual(model.sensory(obs), [0.]*9)
        obs[12:22] = [1., -100., 0., 1100., 38., 1., 100., 0., 1100., 38.]
        left, right = model.sensory(obs)[3:5]
        self.assertLess(left, 0)
        self.assertAlmostEqual(right, -left)
        obs[22:30] = [1., -620., 0., 1200., 60., 0., -100., 12.]
        self.assertEqual(model.sensory(obs)[5:], [0., 0., left, right])
        obs[30:38] = [1., -140., 0., 1100., 4., 0., -100., 18.]
        self.assertEqual(model.sensory(obs)[5:], [left, right, left, right])
        obs[25] = -1
        self.assertEqual(model.sensory(obs)[5:], [left, right, 0., 0.])
        with self.assertRaises(ValueError):
            model.sensory(obs[:12])

    def test_readout_cannot_access_scene(self):
        self.assertEqual(list(inspect.signature(model.decode).parameters), ["counts", "weights"])
        self.assertEqual(model.decode([0]*18, [1]*9), [0.]*4)
        self.assertEqual(model.decode([0, 4]+[0]*16, [1]*9), [0., 0., -.5, 0.])
        for invalid in ([1]*17, [24]*18, [True]*18, [-1]*18):
            with self.assertRaises(ValueError):
                model.decode(invalid, [1]*9)

    def test_scalar_counterfactual_keeps_phase_and_detects_worker_drift(self):
        obs = [0.]*38
        obs[2] = .0625
        phase = [.25]*9
        first = audit.encode(obs, [1.]*9, phase)
        second = audit.encode(obs, [1.]*9, phase)
        self.assertEqual(first, [0]*18)
        self.assertEqual(second, [1]+[0]*17)
        reply = {"neural": {"counts": [0]*18, "rates": [20]+[0]*17, "raw": [0.]*4}, "u": [0.]*4}
        row = audit.compare(second, reply, [1.]*9)
        self.assertEqual((row["nonzero"], row["unequal"], row["raw_changed"], row["applied_changed"]), (1, 1, 1, 1))
        with self.assertRaisesRegex(ValueError, "stimulus"):
            audit.compare(first, reply, [1.]*9)

    def test_ridge_uses_training_only_and_validates_clipped_actions(self):
        x = np.eye(9)
        y = np.arange(1., 10.)
        weights, winner, _ = fit.fit(x, y, x, np.ones(9), [.1, 1.])
        self.assertEqual(winner["penalty"], .1)
        np.testing.assert_allclose(weights, y / 1.1)
        _, winner, _ = fit.fit(x, y, x*100, np.ones(9), [1., .1])
        self.assertEqual(winner["penalty"], 1.)
        with self.assertRaises(ValueError):
            fit.scales([("empty", [([0]*38, 0)])])

    def test_reject_public_or_changed_teacher_rows(self):
        for case, seed in [("S5", 64101), ("S1", 52001), ("S1", 64201)]:
            row = {"Id": {"Case": case, "Seed": seed}}
            with self.assertRaisesRegex(ValueError, "split changed"):
                fit.read_split(Path("."), model.plan(), {"Train": [row]*16}, "Train")


if __name__ == "__main__":
    unittest.main()
