"""AF-05 artificial bank delivery, split points and paired perturbations."""
from itertools import islice
import math
import unittest

from exploration_bank import bank_delta, deliver, report
from exploration_drive import replay


def frames(values):
    return [dict(Window=i, Tick=i*6, Observed=False) if x == "H" else
            dict(Window=i, Tick=i*6, Observed=True, Bank=x) for i, x in enumerate(values)]


def symbols(values):
    return [r["Symbol"] for r in deliver(frames(values), len(values))]


class BankTests(unittest.TestCase):
    def test_ties_and_immediate_float32_neighbours(self):
        low, high = 1/8, 3/8
        values = [0, low-2**-27, low, low+2**-26, high-2**-25, high, high+2**-25, .5, math.pi]
        for sign in (-1, 1):
            self.assertEqual(symbols([sign*v for v in values]), [0, 0, 0, sign, sign]+[2*sign]*4)
        # A binary64 step at the tie disappears on delivery as binary32.
        self.assertEqual(symbols([math.nextafter(low, 1), math.nextafter(high, 0), -0.0]), [0, 2, 0])

    def test_visible_zero_and_unobserved_are_distinct(self):
        values = ["H", 0, 1/8, 1/4, 3/8, 1/2, "H", 1/4]
        self.assertEqual(symbols(values), ["H", 0, 0, 1, 2, 2, "H", 1])
        rows = list(replay("Novelty", deliver(frames(values), 8)))
        self.assertEqual([r["Stimulus"][4] for r in rows], [0, 8, 0, 8, 8, 0, 0, 8])

    def test_missing_hidden_and_bad_clocks_rejected(self):
        a, b = frames([0, 0])
        for bad in (None, {}, dict(b, Observed=False), dict(b, Observed=1),
                    dict(b, Window=1.0), dict(b, Tick=6.0), dict(b, Tick=5), dict(b, Window=2), a,
                    *({k: v for k, v in b.items() if k != field} for field in b),
                    *(dict(b, Bank=x) for x in (None, True, "0", "H", math.nan, math.inf, -math.inf,
                                                3.15, -4, 1e100, 10**400))):
            delivered = deliver([a, bad], 2)
            self.assertEqual(next(delivered), dict(Window=0, Symbol=0))
            with self.assertRaises(ValueError):
                next(delivered)
        for inputs, budget in (([a], 2), ([a, b], 1), ([], 0), ([a], True)):
            with self.assertRaises(ValueError):
                list(deliver(inputs, budget))

    def test_observer_changes_and_undelivered_suffix(self):
        source = frames([-.25, -.25, "H", 0])
        expected = list(deliver(source, 4))
        altered = [dict(r, Map=1, Score=2, Visits=3, Future=4, Geometry=5, PeerPrivate=6, PairedCommand=7)
                   for r in source]
        self.assertEqual(list(deliver(altered, 4)), expected)

        def blocked():
            yield from source[:2]
            self.fail("requested undelivered bank")

        self.assertEqual(list(islice(deliver(blocked(), 4), 2)), expected[:2])

    def test_pair_requires_same_clock_and_observation_mask(self):
        left = frames([0, 1/8])
        for right in (frames([0]), frames([0, "H"]), [left[0], dict(left[1], Tick=7)]):
            with self.assertRaises(ValueError):
                bank_delta(left, right)

    def test_registered_perturbations_and_all_boundary_triples(self):
        result = report()
        self.assertEqual((len(result["Cases"]), result["ModeWindows"], len(result["Pairs"])), (6, 192, 16))
        self.assertEqual(result["Boundary"], dict(Inputs=18, Histories=5832, ModeWindows=69984))
        for case in result["Cases"]:
            if case["Variant"] == "Within":
                continue
            runs = case["Runs"]
            novel = [r["Stimulus"][4] for r in runs["Novelty"]]
            presence = [r["Stimulus"][0] for r in runs["Habituation"]]
            crossed = case["Variant"] == "Across"
            self.assertEqual(novel[2:4], [8, 0] if crossed else [0, 8])
            self.assertEqual(presence[2:4], [8, 6] if crossed else [6, 8])
        for pair in result["Pairs"]:
            if pair["Variant"] == "Within":
                self.assertEqual(pair["Bank"], dict(FirstWindow=1, DifferentWindows=6))
                self.assertEqual(pair["Symbol"], dict(FirstWindow=None, DifferentWindows=0))
                self.assertIsNone(pair["Stimulus"]["FirstWindow"])
                self.assertEqual(pair["Stimulus"]["DifferentWindows"], 0)
            else:
                self.assertEqual(pair["Variant"], "Across")
                self.assertEqual(pair["Bank"], dict(FirstWindow=2, DifferentWindows=1))
                self.assertEqual(pair["Symbol"], pair["Bank"])
                self.assertEqual(pair["Stimulus"]["FirstWindow"], 2)
                history = pair["Mode"] in ("Novelty", "Habituation")
                self.assertEqual(pair["Stimulus"]["DifferentWindows"], 2 if history else 1)
                self.assertEqual(pair["Stimulus"]["Slots"]["Background"]["DifferentWindows"], 0)
                slot = "Positive" if pair["Sign"] == 1 else "Negative"
                self.assertEqual(pair["Stimulus"]["Slots"][slot]["DifferentWindows"],
                                 2 if pair["Mode"] == "Habituation" else 1)
