"""Cross-check AF-05 replay boundaries and the two lossy alternatives."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from exploration_checkpoint import capture
from exploration_checkpoint_audit import check_cuts, sweep, witnesses
from exploration_readout import generate


class ReplayTests(unittest.TestCase):
    def test_all_suffixes_and_inventory(self):
        raw = json.dumps(generate()).encode()
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)/"cuts"
            self.assertEqual(capture(folder), 54)
            with self.assertRaises(FileExistsError):
                capture(folder)
            result = check_cuts(folder, raw)
            self.assertEqual(result["Checkpoints"], 54)
            self.assertEqual(result["Distinct"], 41)
            self.assertEqual(result["ReadoutWindows"], 2592)
            self.assertEqual(len(result["Files"]), 54)
            with self.assertRaises(ValueError):
                check_cuts(folder, b"{}")
            with (folder/"extra.json").open("xb") as extra:
                extra.write(b"{}")
            with self.assertRaises(ValueError):
                check_cuts(folder, raw)
            (folder/"extra.json").unlink()
            target = folder/"positive-Base-2.json"
            target.write_bytes((folder/"positive-Within-2.json").read_bytes())
            with self.assertRaises(ValueError):
                check_cuts(folder, raw)
            target.unlink()
            with self.assertRaises(ValueError):
                check_cuts(folder, raw)

    def test_replay_every_edge_from_a_checkpoint(self):
        result = sweep()
        self.assertEqual(result["ByDepth"], [1, 6, 36, 216, 1296, 7776])
        self.assertEqual(result["Prefixes"], 9331)
        self.assertEqual(result["Edges"], 9330)
        self.assertEqual(result["ReadoutWindows"], 111960)

    def test_absolute_first_difference_recovery_and_mirrors(self):
        pairs = witnesses()
        self.assertEqual(len(pairs), 48)
        for row in pairs:
            sign, start, variant = row["Sign"], row["Start"], row["Variant"]
            k = row["SharedPast"]+2
            # At k the full count is 1 or 2. Suffix alone yields 1, reset yields 0.
            full = 1 if start == "HH" else 2
            alternative = {"Restore": full, "Suffix": 1, "Clear": 0}[variant]
            changes = 0 if full == alternative else 3-alternative
            self.assertEqual(row["Window"], k)
            self.assertEqual(row["FirstLimited"], [sign*(4-full)/8, sign*(4-alternative)/8])
            self.assertEqual(row["LastLimited"], [sign*.5, sign*.5])
            expected = dict(FirstWindow=k if changes else None, DifferentWindows=changes)
            self.assertEqual(row["Before"], expected)
            self.assertEqual(row["After"], dict(FirstWindow=k if changes > 1 else None,
                                                DifferentWindows=max(0, changes-1)))
            for name in ("DirectRaw", "DirectLimited", "GainRaw", "GainLimited"):
                self.assertEqual(row[name], expected)
            direction = "Positive" if sign == 1 else "Negative"
            for name, diff in row["Slots"].items():
                if name in ("Presence", direction):
                    self.assertEqual(diff, expected)
                else:
                    self.assertEqual(diff, dict(FirstWindow=None, DifferentWindows=0))
