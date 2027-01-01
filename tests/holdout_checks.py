"""Model-free AT-19 split checks in the isolated NumPy CI environment."""

import json
from pathlib import Path
import unittest

import numpy as np


def read(name):
    return json.loads((Path(__file__).resolve().parents[1] / "docs" / f"flybrain-{name}.json").read_bytes())


class HoldoutTests(unittest.TestCase):
    def test_initial_phases_and_unique_new_seeds(self):
        train = read("train-v1")
        old = set(read("level-v1")["seeds"])
        old.update(row["Seed"] for split in train.values() for row in split)
        old.update([97001, read("feedback-v1")["PulsePlanSeed"]])
        for block in read("holdout-v1")["Blocks"]:
            self.assertNotIn(block["Seed"], old)
            old.add(block["Seed"])
            np.testing.assert_array_equal(
                np.random.default_rng(block["Seed"]).random(9), block["Phase"]
            )

    def test_no_development_schedule_reuse(self):
        def key(c):
            return tuple(c.get(k, 0) for k in
                         ("Tick", "HeightM", "SpeedMps", "HeadingDeg", "BankDeg", "WindMps", "PeriodTicks"))

        previous = {key(c) for name in ("feedback-dev-v1", "feedback-dev-wind-v2")
                    for c in read(name)["Cases"]}
        for block in read("holdout-v1")["Blocks"]:
            for c in block["Cases"][1:]:
                self.assertNotIn(key(c), previous)
                previous.add(key(c))

    def test_signed_pairs(self):
        for block in read("holdout-v1")["Blocks"]:
            samples = block["Cases"][1:]
            self.assertEqual(len(samples), 8)
            for left, right in zip(samples[::2], samples[1::2]):
                self.assertEqual(left["Tick"], right["Tick"])
                self.assertEqual(left.get("PeriodTicks"), right.get("PeriodTicks"))
                for k in ("HeightM", "SpeedMps", "HeadingDeg", "BankDeg", "WindMps"):
                    self.assertEqual(left.get(k, 0), -right.get(k, 0))


if __name__ == "__main__":
    unittest.main()
