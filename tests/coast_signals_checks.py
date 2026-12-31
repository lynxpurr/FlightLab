"""Small CT-09 fixtures without model files or experiment data."""
import copy
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import numpy as np
import coast_signal_fit as fit
import coast_signal_report as report
import coast_signals as signals
from coast_graphs_checks import registered_sources


def record():
    return dict(steps=500, counts=[1]+[0]*17, rates=[20]+[0]*17, brain_tick=500)


class SignalChecks(unittest.TestCase):
    def test_registered_splits_and_arm_order(self):
        with self.assertRaisesRegex(ValueError, "CT-08 source drift: requirements.lock"):
            signals.plan()
        with registered_sources():
            spec = signals.plan()
        self.assertEqual(list(spec["LockedSeeds"].values()), [95201, 95202, 95203])
        self.assertEqual(spec["Comparisons"], ["P", "L1", "L2", "L3", "L1R", "L2R", "L3R"])
        self.assertEqual(sum(pair[1] for pair in spec["Splits"].values()), 71385)

    def test_time_and_input_isolation(self):
        stats = record()
        pulse = [1]+[0]*17
        signals.confirm(stats, pulse, 0)
        for invalid in (dict(brain_tick=1000), dict(rates=[0]*18), dict(steps=499),
                        dict(counts=[24]*18), dict(counts=[True]*18), dict(counts=[1]*17)):
            with self.assertRaises(ValueError):
                signals.confirm(dict(stats, **invalid), pulse, 0)
        with self.assertRaises(ValueError):
            signals.confirm(stats, pulse, 1)

    def test_replay_needs_unclipped_and_clipped_commands_and_stats(self):
        stats = record()
        reply = dict(neural=dict(stats, raw=[0., 0., 2., 0.]), u=[0., 0., 1., 0.])
        weights = [16.]*9
        signals.reproduce(stats, reply, weights)
        for key, value in (("raw", [0., 0., 1., 0.]), ("counts", [0]*18), ("brain_tick", 0)):
            changed = copy.deepcopy(reply)
            changed["neural"][key] = value
            with self.assertRaises(ValueError):
                signals.reproduce(stats, changed, weights)
        with self.assertRaises(ValueError):
            signals.reproduce(stats, dict(reply, u=[0., 0., 2., 0.]), weights)

    def test_reject_split_substitution_and_modified_files(self):
        with TemporaryDirectory() as tmp:
            base = Path(tmp)
            (base / "B0").mkdir()
            file = base / "B0/episode.jsonl"
            file.write_text(json.dumps(record())+"\n", encoding="ascii")
            row = dict(Id=dict(Folder="episode"), Score=dict(Termination=dict(Tick=5)), WireHash="123")
            entry = dict(Split="Train", Windows=1, Folder="episode", Wire="123", Features=signals.model.digest(file))
            args = (base, "B0", entry)
            self.assertEqual(fit.features(*args, "Train", row), [record()])
            with self.assertRaises(ValueError):
                fit.features(*args, "Diagnostic", row)
            file.write_bytes(file.read_bytes()*2)
            with self.assertRaises(ValueError):
                fit.features(*args, "Train", row)
            entry["Features"] = signals.model.digest(file)
            with self.assertRaises(ValueError):
                fit.features(*args, "Train", row)

    def test_signed_feature_and_rank_zero_tie(self):
        x = fit.design(np.asarray([[0, 8]+[0]*16], dtype=np.uint8))
        self.assertEqual(x[0, 0], -1.)
        zero = (np.zeros((2, 9)), np.array([1., -1.]))
        result = fit.fit_grid(zero, zero, [.001, .01, .1, 1.])
        self.assertEqual(result["rank"], 0)
        self.assertEqual(result["winner"], dict(penalty=.001, mse=1.))
        self.assertEqual(result["candidates"], [[0.]*9]*4)

    def test_clipping_precision_and_first_application(self):
        ones = [1]+[0]*17
        original = report.command(ones, [8.]*9)
        clipped = report.command(ones, [9.]*9)
        rounded = report.command(ones, [8.-1e-8]*9)
        self.assertNotEqual(clipped["Raw"], original["Raw"])
        self.assertEqual(clipped["Clipped"], original["Clipped"])
        self.assertNotEqual(rounded["Clipped"], original["Clipped"])
        self.assertEqual(rounded["Applied"], original["Applied"])
        delta = report.difference(ones, [0]*18, ones, clipped, original)
        first = dict.fromkeys(delta)
        report.first_at(first, delta, 2)
        report.first_at(first, delta, 3)
        self.assertEqual(first["VsB0"], dict(Sequence=2, Tick=12, ApplyTick=13))
        self.assertIsNone(first["VsPulse"])
        self.assertIsNone(first["Applied"])

    def test_refit_uses_own_counts_and_weights_and_resets_phase(self):
        labels = ["B0", "L1", "L2", "L3"]
        totals = {k: {s: report.empty() for s in ("All", "Active", "Zero")}
                  for k in [*labels, "P", "L1R", "L2R", "L3R"]}
        row = dict(Id=dict(Folder="test"), Score=dict(Termination=dict(Tick=1)))
        data = {k: [record()] for k in labels}
        data["L2"][0]["counts"][0] = 2
        fitted = dict(Phase=[.75]*9, Scales=[1.]*9, Fits={k: dict(weights=[w]*9)
                      for k, w in (("B0", 1.), ("L1R", 2.), ("L2R", 3.), ("L3R", 4.))})
        values = [0.]*38
        values[2] = .05
        reply = dict(neural=dict(record(), raw=[0., 0., .125, 0.]), u=[0., 0., .125, 0.])
        windows = []
        with patch.object(signals, "inputs", return_value=[(values, reply)]):
            for _ in range(2):
                report.trial(row, None, data, fitted, totals, windows.append)
        self.assertEqual(windows[0], windows[1])
        self.assertEqual(windows[0]["Commands"]["L2R"]["Applied"], .75)
        self.assertEqual(windows[0]["Commands"]["L2"]["Applied"], .25)
        self.assertEqual(totals["L2"]["All"]["Channels"]["VsB0"], [2]+[0]*17)
        report.validate_groups(totals, 2)
        self.assertIsNone(totals["L2"]["Zero"]["SilentFraction"])
        with self.assertRaises(ValueError):
            report.validate_groups(totals, 3)


if __name__ == "__main__":
    unittest.main()
