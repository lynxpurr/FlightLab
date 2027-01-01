"""Hand calculations for registered AF-05 readouts on synthetic inputs."""
from itertools import islice
import unittest

from exploration_readout import direct, gain, frames, generate, stream


def columns(values, name, layer="Limited"):
    data = stream(frames(values), len(values))
    return [rows[name][layer]["Yaw"] for _, rows in data]


BASE = ["H", 0, .125, .25, .375, .5, "H", .25]
WITHIN = ["H", .0625, 0, .1875, .4375, .75, "H", .3125]
ACROSS = ["H", 0, .1875, .25, .375, .5, "H", .25]


class ReadoutTests(unittest.TestCase):
    def test_only_delivered_slots(self):
        for stimulus, straight, amplified in (
            ([0, 0, 0, 1, 0], 0, 0), ([8, 0, 0, 0, 8], 0, 0),
            ([8, 4, 0, 0, 8], .5, 1), ([8, 0, 8, 1, 0], -1, -2),
            ([6, 0, 3, 0, 0], -.375, -.375),
        ):
            self.assertEqual(direct(stimulus), straight)
            self.assertEqual(gain(stimulus), amplified)
        for bad in (None, [], [0]*6, [True, 0, 0, 0, 0], [8, 4., 0, 0, 0], [8, -1, 0, 0, 0],
                    [8, 9, 0, 0, 0], [8, 0, 0, 2, 0], [8, 0, 0, 0, 1], [8, 4, 0, 1, 8]):
            for read in (direct, gain):
                with self.assertRaises(ValueError):
                    read(bad)

    def test_hand_computation_and_clipping(self):
        self.assertEqual(columns(BASE, "Direct.Off"), [0, 0, 0, .5, 1, 1, 0, .5])
        self.assertEqual(columns(BASE, "Gain.Background", "Raw"), [0, 0, 0, .5, 2, 1, 0, .5])
        self.assertEqual(columns(BASE, "Gain.Background"), columns(BASE, "Direct.Off"))
        self.assertEqual(columns(BASE, "Gain.Novelty", "Raw"), [0, 0, 0, 1, 2, 1, 0, 1])
        self.assertEqual(columns(BASE, "Gain.Novelty"), [0, 0, 0, 1, 1, 1, 0, 1])
        self.assertEqual(columns(BASE, "Gain.Habituation"), [0, 0, 0, .5, 1, .75, 0, .5])
        self.assertEqual(columns(BASE, "Clock"), [.5, .5, -.5, -.5]*2)
        self.assertEqual(columns(BASE, "Silent"), [0]*8)

    def test_same_bin_and_crossing(self):
        self.assertEqual(columns(WITHIN, "Continuous", "Raw"), [0, .125, 0, .375, .875, 1.5, 0, .625])
        self.assertEqual(columns(WITHIN, "Continuous"), [0, .125, 0, .375, .875, 1, 0, .625])
        for name in ("Direct.Off", "Gain.Novelty", "Gain.Habituation", "Random", "Clock"):
            self.assertEqual(columns(WITHIN, name), columns(BASE, name))
        self.assertEqual(columns(ACROSS, "Gain.Novelty")[2:4], [1, .5])
        self.assertEqual(columns(ACROSS, "Direct.Habituation")[2:4], [.5, .375])
        self.assertEqual(columns(ACROSS, "Gain.Habituation")[2:4], [.5, .375])
        self.assertEqual(columns(ACROSS, "Direct.Off")[2:4], [.5, .5])

    def test_mirror_and_state_reset(self):
        values = [.25]*5 + ["H", .25, .25]
        opposite = [-.25]*5 + ["H", -.25, -.25]
        self.assertEqual(columns(values, "Direct.Habituation"), [.5, .375, .25, .125, .125, 0, .25, .125])
        for name in ("Direct.Off", "Gain.Novelty", "Gain.Background", "Gain.Habituation", "Continuous"):
            self.assertEqual(columns(opposite, name), [-x for x in columns(values, name)])
        for name in ("Random", "Clock", "Silent"):
            self.assertEqual(columns(values, name), columns(opposite, name))

    def test_prefix_is_delivered_lazily_and_observer_is_irrelevant(self):
        initial = list(stream(frames(BASE), 8))
        altered = [dict(f, Map=1, Score=2, Visits=3, Geometry=4, Future=5, PairedCommand=6, PeerPrivate=7)
                   for f in frames(BASE)]
        self.assertEqual(list(stream(altered, 8)), initial)
        for end in range(1, 8):
            def limited():
                yield from altered[:end]
                self.fail("undelivered frame")
            self.assertEqual(list(islice(stream(limited(), 8), end)), initial[:end])
            self.assertEqual(list(stream(frames(BASE[:end]+[.5]*(8-end)), 8))[:end], initial[:end])

    def test_registered_totals_and_unmeasured_layers(self):
        result = generate()
        self.assertEqual(len(result["Cases"]), 6)
        self.assertEqual(sum(len(run) for c in result["Cases"] for run in c["Runs"].values()), 576)
        self.assertEqual(len(result["Fixed"]), 84)
        self.assertEqual(len(result["Perturbed"]), 48)
        for pair in result["Fixed"] + result["Perturbed"]:
            self.assertIsNone(pair["Command"])
            self.assertIsNone(pair["Applied"])
            for axis in ("Pitch", "Roll", "Thrust"):
                self.assertEqual(pair["Limited"][axis]["DifferentWindows"], 0)
