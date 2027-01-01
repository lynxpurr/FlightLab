"""CT-05 tests with synthetic observations and paired records only."""
from pathlib import Path
import json
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import coast_control_report as report
import coast_fit_controls as fit
import coast_model as model
import coast_reserve as reserve


class CoastControlTests(unittest.TestCase):
    def test_registration_and_split(self):
        old, new = model.plan(), reserve.plan()
        self.assertEqual(new["ParentPlan"], model.PLAN_HASH)
        self.assertEqual(new["RewireSha256"], fit.sources()["rewire.py"])
        self.assertEqual(new["RegressionArms"], ["M", "P"])
        self.assertEqual(len(set(new["FreshArms"])), 10)
        for key in ("A", "B", "C", "Offset"):
            used = set(old["Blind"][key]) | {r[key] for r in old["Train"] + old["Validation"]}
            self.assertTrue(used.isdisjoint(new["Fresh"][key]))
        with tempfile.TemporaryDirectory() as tmp:
            dest = Path(tmp) / "private"
            sha = reserve.reserve(dest)
            self.assertEqual(sha, model.digest(dest / "private.json"))
            self.assertEqual(sha, (dest / "commitment.txt").read_text("ascii"))
            rows = json.loads((dest / "private.json").read_bytes())["Layouts"]
            self.assertEqual([r["Seed"] for r in rows], [64401, 64403])
            with self.assertRaises(FileExistsError):
                reserve.reserve(dest)
        with self.assertRaisesRegex(ValueError, "outside"):
            reserve.reserve(model.HERE / "forbidden")

    def test_silent_graph_preserves_zero_solution_and_first_tie(self):
        x = np.zeros((3, 9))
        result = fit.ridge(x, np.ones(3), x[:1], np.array([.5]), model.plan()["Ridge"])
        self.assertEqual(result["rank"], 0)
        self.assertEqual(result["winner"], dict(penalty=.001, mse=.25))
        self.assertEqual(result["weights"], [0.]*9)

    def test_direct_uses_fixed_scales_and_training_labels_only(self):
        obs = [0.]*38
        obs[2], obs[7] = 4., -.18
        x, y = fit.continuous([(None, [(obs, -.3)])], [2.]*9)
        np.testing.assert_array_equal(x, [[1., -.09] + [0.]*7])
        result = fit.ridge(x, y, x, -y, [.1])
        np.testing.assert_allclose(result["weights"], x[0] * y[0] / (x[0] @ x[0] + .1))

    def test_state_hash_keeps_aircraft_changes(self):
        def state(arm, yaw):
            return report.state_hash(b"x,"*27 + b"group,yaw\n" + b"0,"*27 + arm.encode() + b"," + yaw, arm)
        self.assertEqual(state("P", b"0"), state("Coast-B0", b"0"))
        self.assertNotEqual(state("P", b"0"), state("Coast-B0", b"1"))

    def test_action_precision_is_reported_separately(self):
        baseline = [(0., 0., .1, 0.)]
        rounded = report.action_comparison(baseline, [(0., 0., .1 + 1e-16, 0.)])
        self.assertTrue(rounded["same_actions"])
        self.assertEqual(rounded["differing_double_windows"], 1)
        self.assertGreater(rounded["max_double_delta"], 0.)
        self.assertFalse(report.action_comparison(baseline, [(0., .2, .1, 0.)])["same_actions"])

    def test_pair_preserves_early_stop_and_rejects_cross_engine(self):
        base = dict(batch="fresh", engine="Native", case="S4", seed=64401, passed=True, gates="A R C",
                    gap=40., first="", first_tick=None, terminal="Finish", contact=False, arm="Coast-B0")
        other = dict(base, passed=False, gates="A", gap=-.1, first="InsufficientClearance", first_tick=31,
                     terminal="Contact", contact=True, arm="M")
        b = base, "a", "b", [(0., 0., yaw, 0.) for yaw in (0., .2, .1)]
        m = other, "a", "c", b[-1][:2]
        p = report.compare(b, m)
        self.assertEqual((p["outcome"], p["first_action_window"], p["gap_delta"]), ("b_only", 2, -40.1))
        self.assertTrue(p["gate_change"] and p["contact"] and not p["same_world"])
        other["engine"] = "Chrono"
        with self.assertRaisesRegex(ValueError, "mismatched"):
            report.compare(b, m)
        with self.assertRaisesRegex(ValueError, "duplicate"):
            report.pair_matrix([b, b])
        with self.assertRaisesRegex(ValueError, "missing"):
            report.pair_matrix([b])

    def test_mask_and_source_tampering(self):
        with tempfile.TemporaryDirectory() as tmp:
            file = Path(tmp) / "wire.jsonl"
            near = [[1]*8, [0]*8]
            file.write_text(json.dumps(dict(Request=json.dumps(dict(type="step", seq=0, scene=dict(near=near))),
                                            Reply=json.dumps(dict(seq=0, seen=[0]*38)))), "ascii")
            row = dict(Id=dict(Policy="M"), WireHash=model.digest(file))
            with self.assertRaisesRegex(ValueError, "unmasked"):
                report.decision_metrics(file, row)
            file.write_bytes(b"")
            with self.assertRaisesRegex(ValueError, "changed"):
                report.decision_metrics(file, row)


if __name__ == "__main__":
    unittest.main()
