"""Hand checks for §12.4.9. No pilot, geometry, model or saved flight."""
from collections import Counter
from copy import deepcopy
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import intent_sense as sense


def example():
    return dict(Version="FLY-007/sense-draft-v1", Tick=0,
                Self=dict(Bank=.25, BodyRate=dict(Y=-.125, Z=.5)),
                Tower=dict(Visible=False), Arch=dict(Visible=False))


class SenseTests(unittest.TestCase):
    def test_hidden_forward_and_declared_order(self):
        obs = example()
        hidden = bytes.fromhex("01000000803e000000be0000003f0000")
        self.assertEqual(sense.encode(obs, [1, 0], 0), hidden)
        obs["Tower"] = dict(Visible=True, Azimuth=-0.0, Elevation=0)
        self.assertEqual(sense.encode(obs, [1, 0], 0), hidden[:-2]+b"\x01"+bytes(9))
        obs["Arch"] = dict(Visible=True, Azimuth=.25, Elevation=-.5)
        self.assertEqual(sense.encode(obs, [1, 0], 0),
                         hidden[:-2]+b"\x01"+bytes(8)+bytes.fromhex("010000803e000000bf"))

    def test_tick_and_receipts_cannot_leak_other_information(self):
        obs = example()
        before = deepcopy(obs)
        a, b, off = (sense.encode(obs, cue, 0) for cue in ([1, 0], [0, 1], [0, 0]))
        self.assertEqual(b, b"\x00\x01"+a[2:])
        self.assertEqual(off, bytes(2)+a[2:])
        self.assertEqual(sense.encode(dict(obs, Tick=6), [1, 0], 6), a)
        self.assertEqual(obs, before)
        for cue in (None, 0, [], [0], [1, 1], [True, 0], [0, 0.0], (1, 0), "10", [1, 0, 0]):
            with self.assertRaises(ValueError):
                sense.encode(obs, cue, 0)

    def test_reject_wrong_envelope_or_injected_fields_at_every_depth(self):
        for tick, current in ((6, 0), (0, 6), (6, 6.0), (False, 0), (-6, -6), (5, 5), (0, False)):
            with self.assertRaises(ValueError):
                sense.encode(dict(example(), Tick=tick), [1, 0], current)
        for change in (lambda o: o.update(Version="FLY-007/frame-v1"), lambda o: o.update(Cue=[1, 0]),
                       lambda o: o.update(Next=example()), lambda o: o.update(Rule="ATower"),
                       lambda o: o["Self"].update(Score=0), lambda o: o["Self"]["BodyRate"].update(X=0),
                       lambda o: o["Tower"].update(Target=True), lambda o: o["Arch"].update(Range=4),
                       lambda o: o["Self"].pop("Bank"), lambda o: o["Self"]["BodyRate"].pop("Y"),
                       lambda o: o.pop("Tower"), lambda o: o.update(Arch=None)):
            obs = example()
            change(obs)
            with self.assertRaises(ValueError):
                sense.encode(obs, [1, 0], 0)

    def test_visibility_is_not_an_angle_sentinel(self):
        for name in ("Tower", "Arch"):
            for marker in ({}, {"Visible": 0}, {"Visible": True}, {"Visible": True, "Azimuth": 0},
                           {"Visible": False, "Azimuth": 0, "Elevation": 0}, {"Visible": False, "Elevation": None},
                           {"Visible": 1, "Azimuth": .5, "Elevation": 0}):
                with self.assertRaises(ValueError):
                    sense.encode(dict(example(), **{name: marker}), [1, 0], 0)

    def test_reject_non_numbers_nonfinite_and_overflow(self):
        for bad in (False, None, "1", 10**400, 1e40, float("inf"), -float("inf"), float("nan")):
            for field in ("Bank", "Y", "Z", "Azimuth", "Elevation"):
                obs = example()
                obs["Arch"] = dict(Visible=True, Azimuth=0, Elevation=0)
                target = (obs["Self"] if field == "Bank" else
                          obs["Self"]["BodyRate"] if field in ("Y", "Z") else obs["Arch"])
                target[field] = bad
                with self.assertRaises(ValueError):
                    sense.encode(obs, [0, 0], 0)

    def test_round_before_boundary_check_and_normalize_zero_after_rounding(self):
        obs = example()
        obs["Self"]["Bank"] = 3.1415927410125732
        limit = sense.encode(obs, [1, 0], 0)
        self.assertEqual(limit[2:6].hex(), "db0f4940")
        obs["Self"]["Bank"] += 2**-25
        self.assertEqual(sense.encode(obs, [1, 0], 0), limit)
        obs["Self"]["Bank"] += 2**-22
        with self.assertRaises(ValueError):
            sense.encode(obs, [1, 0], 0)
        obs["Self"] = dict(Bank=-0.0, BodyRate=dict(Y=-2**-160, Z=0))
        self.assertEqual(sense.encode(obs, [0, 0], 0), bytes(16))

    def test_full_grid_and_neighboring_float_words(self):
        raw = sense.report()
        lines = raw.splitlines()
        self.assertEqual(len(lines), 126)
        grid = list(map(bytes.fromhex, raw.decode().splitlines()[:96]))
        self.assertEqual(Counter(map(len, grid)), {16: 6, 24: 36, 32: 54})
        self.assertEqual(sum(map(len, grid)), 2688)
        self.assertEqual(grid[:48], grid[48:])
        self.assertEqual(len(set(grid)), 48)
        self.assertEqual([i for i, line in enumerate(lines[96:]) if line == b"reject"], list(range(2, 30, 3)))
        self.assertEqual(raw, sense.report())
        with patch.object(sense, "encode", side_effect=AssertionError):
            sense.verify(raw)

    def test_reject_corruption_wrong_order_newlines_and_wrong_rejections(self):
        raw = sense.report()
        lines = raw.splitlines(keepends=True)
        for bad in (raw.replace(b"\n", b"\r\n"), raw[:-1], raw+lines[0],
                    lines[1]+lines[0]+b"".join(lines[2:]), raw.replace(b"reject", lines[96].rstrip(), 1)):
            with self.assertRaises(ValueError):
                sense.verify(bad)
        with patch.object(sense, "encode", return_value=bytes(16)):
            with self.assertRaisesRegex(ValueError, "line 1"):
                sense.report()

    def test_file_creation_is_exclusive(self):
        with TemporaryDirectory() as temp:
            path = Path(temp)/"samples.txt"
            sense.write(path)
            before = path.read_bytes()
            with self.assertRaises(FileExistsError):
                sense.write(path)
            self.assertEqual(path.read_bytes(), before)
            self.assertEqual(before, sense.report())


if __name__ == "__main__":
    unittest.main()
