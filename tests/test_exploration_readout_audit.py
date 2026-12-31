"""Independent readout reconstruction and adversarial report checks."""
from copy import deepcopy
import json
import unittest

from exploration_readout import generate, stream
from exploration_readout_audit import sweep, verify


class ReadoutAuditTests(unittest.TestCase):
    def test_independent_report(self):
        raw = json.dumps(generate()).encode()
        self.assertEqual(verify(raw), dict(Cases=6, Windows=576, Fixed=84, Perturbed=48))
        with self.assertRaises(ValueError):
            verify(b'{"Plan": "duplicate",'+raw[1:])

    def test_corruptions_rejected(self):
        original = generate()
        for change in (
            lambda r: r.update(Plan=""),
            lambda r: r["Cases"].pop(),
            lambda r: r["Cases"][0].update(Sign=True),
            lambda r: r["Cases"][1]["Frames"][1].update(Bank=0),
            lambda r: r["Cases"][0]["Frames"][0].update(Bank=0),
            lambda r: r["Cases"][0]["Runs"]["Clock"].pop(),
            lambda r: r["Cases"][0]["Runs"]["Random"][1].update(Tick=5),
            lambda r: r["Cases"][0]["Runs"]["Direct.Off"][0]["Raw"].update(Yaw=False),
            lambda r: r["Cases"][0]["Runs"]["Gain.Background"][4]["Raw"].update(Yaw=1),
            lambda r: r["Cases"][0]["Runs"]["Gain.Novelty"][4]["Limited"].update(Yaw=2),
            lambda r: r["Cases"][0]["Runs"]["Continuous"][3].update(Stimulus=[8, 4, 0, 0, 0]),
            lambda r: r["Cases"][0]["Runs"]["Continuous"][1]["Raw"].update(Yaw=0),
            lambda r: r["Cases"][0]["Runs"]["Gain.Off"][2].update(Command={}),
            lambda r: r["Cases"][4].update(Applied=[]),
            lambda r: r["Fixed"][0].update(Right="Direct.Off"),
            lambda r: r["Fixed"][0]["Raw"]["Yaw"].update(FirstWindow=1),
            lambda r: r["Perturbed"][0]["Limited"]["Pitch"].update(DifferentWindows=8),
            lambda r: r["Perturbed"].reverse(),
        ):
            with self.subTest(line=change.__code__.co_firstlineno):
                report = deepcopy(original)
                change(report)
                with self.assertRaises(ValueError):
                    verify(json.dumps(report).encode())

    def test_sweep_rejects_wrong_value_and_truncation(self):
        def wrong(inputs, n):
            for symbol, rows in stream(inputs, n):
                rows["Gain.Novelty"]["Limited"]["Yaw"] = 1
                yield symbol, rows

        def truncated(inputs, n):
            yield next(stream(inputs, n))

        for faulty in (wrong, truncated):
            with self.assertRaises(ValueError):
                sweep(faulty, [("H",)*5])

    def test_all_symbol_histories(self):
        result = sweep(stream)
        self.assertEqual(result["Histories"], 7776)
        self.assertEqual(result["Windows"], 311040)
        for name, row in result["Paths"].items():
            self.assertEqual(row["Windows"], 38880)
            self.assertEqual(row["Groups"], 30)
            expected = (0, 0)
            if name.endswith("Habituation"):
                expected = (16, 16)
            if name == "Gain.Novelty":
                expected = (16, 8)
            self.assertEqual((row["Raw"]["Sensitive"], row["Limited"]["Sensitive"]), expected, name)
            self.assertEqual(row["Raw"]["Different"]-row["Limited"]["Different"], row["Masked"])
        self.assertEqual(result["Paths"]["Gain.Background"]["Masked"], 5184)
        self.assertEqual(result["Paths"]["Gain.Habituation"]["Limited"]["MaxDistinct"], 4)
