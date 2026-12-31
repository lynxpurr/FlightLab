"""Signed MA-04 factor paths, sample boundaries and masking counterexamples."""
from copy import deepcopy
import unittest

from companion_channels_audit import clip, f32
from companion_quantization_audit import steering
from companion_search_factors import cells, combine, describe, effects, search_segment, window

FIT = dict(Roll=[.4, 0, -.3, 0, .1], Yaw=[.48, 0, 0, .05, 0])


def sample(x, fit=None):
    pulses = [0]*18
    for i, v in enumerate(x):
        pulses[2*i+int(v < 0)] = round(8*abs(v))
    features = [round(8*v)/8 for v in x] if fit else x
    lateral = dict(zip(("Roll", "Yaw"), steering(features, fit)))
    raw = {k: f32(v) for k, v in lateral.items()}
    return dict(Signal=x, Pulses=pulses, Lateral=lateral, Raw=raw, Applied={k: clip(v) for k, v in raw.items()})


class FactorTests(unittest.TestCase):
    def test_signed_paths_and_interaction(self):
        grid = dict(TC=3, TQ=1, DC=8, DQ=4)
        self.assertEqual(effects(grid), dict(Total=1, CoefficientsC=5, BodyD=-4, BodyT=-2,
                                             CoefficientsQ=3, Interaction=-2))
        self.assertIsNone(effects(dict(grid, TQ=None))["Interaction"])
        self.assertEqual(effects(dict(grid, TQ=None))["BodyD"], -4)
        with self.assertRaises(ValueError):
            effects(dict(grid, Bad=0))

    def test_mirror_and_signed_ties(self):
        a = [1, 0, .0625, -.1875, .3125]
        ca, cb = (sample(x) for x in (a, [-v for v in a]))
        q = cells(a, ca["Pulses"], FIT)
        self.assertEqual(q["DQ"], steering([1, 0, 0, -.25, .25], FIT))
        x, y = (window(s, "TC", FIT) for s in (ca, cb))
        for level in x:
            for axis in x[level]:
                for k, v in x[level][axis].items():
                    self.assertEqual(v, -y[level][axis][k])
        with self.assertRaisesRegex(ValueError, "source"):
            window(ca, "DQ", FIT)
        bad = deepcopy(ca)
        bad["Pulses"][0] -= 1
        with self.assertRaisesRegex(ValueError, "count"):
            window(bad, "TC", FIT)
        with self.assertRaisesRegex(ValueError, "sign"):
            window(sample([.5, 0, 0, 0, 0]), "TC", FIT)

    def test_single_precision_and_limit_can_hide_distinct_effects(self):
        fit = dict(Roll=[2, 0, .1, 0, 0], Yaw=[.58+1e-10, 0, 0, 0, 0])
        r = window(sample([1, 0, .3, 0, 0], fit), "DQ", fit)
        self.assertNotEqual(r["Lateral"]["Yaw"]["Total"], 0)
        self.assertEqual(r["Raw"]["Yaw"]["Total"], 0)
        self.assertNotEqual(r["Raw"]["Roll"]["BodyD"], 0)
        self.assertEqual(r["Applied"]["Roll"]["BodyD"], 0)

    def test_zero_side_expiry_and_separate_runs(self):
        def segment(side, n):
            seen = dict(Tick=0, Delivered=dict(Visible=True, Azimuth=side))
            hidden = [dict(sample([side if i <= 600 else 0, 0, 0, .1, 0]),
                           Tick=6*i, Delivered=dict(Visible=False)) for i in range(1, n+1)]
            return search_segment([seen, *hidden], "TC", FIT)
        zero, empty = segment(0, 1), segment(1, 0)
        self.assertEqual(zero["ZeroSide"], 1)
        self.assertIsNone(empty["First"])
        self.assertIsNone(combine([zero["Stats"]])["Applied"]["Toward"]["Total"]["Mean"])
        a, b = segment(1, 601), segment(-1, 2)
        self.assertEqual((a["Windows"], a["Last"]), (600, 3600))
        both = combine([a["Stats"], b["Stats"]])["Applied"]["Toward"]["Total"]
        self.assertEqual((both["Count"], both["Negative"], both["Longest"]), (602, 602, 600))
        self.assertEqual(describe([1, 0, 1, None, 1, 1, -1])["Longest"], 2)
