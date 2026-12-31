"""Hand witnesses and finite-state checks for AF-05 suffix dependence."""
from itertools import combinations, permutations, product
import unittest

from exploration_drive_audit import snapshot

from exploration_readout_depth import analyze, graph, witness


class DepthTests(unittest.TestCase):
    def test_clock_and_current_symbol_alone(self):
        for mode in ("Off", "Background"):
            result = analyze(mode)
            self.assertEqual((result["States"], result["Edges"]), (4, 24))
            self.assertEqual(result["Rounds"][0]["Pairs"], 0)
            self.assertEqual(set(result["MinimumPast"].values()), {0})

    def test_previous_symbol_only_for_novelty_gain(self):
        result = analyze("Novelty")
        self.assertEqual(result["States"], 24)
        self.assertEqual([r["Pairs"] for r in result["Rounds"]], [60, 0])
        self.assertEqual(result["MinimumPast"], dict(DirectRaw=0, DirectLimited=0, GainRaw=1, GainLimited=1))
        # At each phase, H and zero have the same effect on all signed outputs.
        # For limited gain, only previous +1 and -1 can be distinguished.
        first = result["Rounds"][0]["Different"]
        self.assertEqual(first["GainRaw"], 4*(15-1))
        self.assertEqual(first["GainLimited"], 4*(15-6))

    def test_distinct_pairs_persist_for_habituation(self):
        result = analyze("Habituation")
        self.assertEqual(set(result["MinimumPast"].values()), {None})
        sizes = [r["Pairs"] for r in result["Rounds"]]
        self.assertTrue(all(a > b for a, b in zip(sizes, sizes[1:])))
        self.assertGreater(sizes[-1], 0)
        for row in result["Rounds"]:
            counts = set(row["Different"].values())
            self.assertEqual(len(counts), 1)
            self.assertGreater(min(counts), 0)

    def test_rebuild_habituation_pairs_from_raw_suffixes(self):
        # Zero, one active count, or two active counts (1+1 or 2+1).
        visible = tuple(range(-2, 3))
        starts = [()] + [(x,)*n for x in visible for n in (1, 2, 3)]
        starts += [(x, x, y) for x, y in combinations(visible, 2)]
        starts += [(x, x, x, y) for x, y in permutations(visible, 2)]
        observed = analyze("Habituation")
        self.assertEqual(observed["States"], 4*len(starts))
        self.assertEqual(len(observed["Rounds"]), 4)
        for k in range(5):
            pairs = set()
            for suffix in product(("H", *visible), repeat=k):
                ends = {tuple(snapshot("Habituation", s+suffix)["Counts"]) for s in starts}
                pairs.update(combinations(sorted(ends), 2))
            # Only the zero symbol's count is invisible in the yaw readout.
            distinguishable = sum(a[:2]+a[3:] != b[:2]+b[3:] for a, b in pairs)
            row = observed["Rounds"][min(k, 3)]
            self.assertEqual(row["Pairs"], 4*len(pairs))
            self.assertEqual(row["Different"]["DirectLimited"], 4*distinguishable)

    def test_arbitrarily_long_common_suffix_and_withdrawal(self):
        for n in (1, 4, 32, 256):
            row = witness(n)
            self.assertEqual(row["SharedPast"], 2*n)
            self.assertEqual(row["Limited"], [.375, .25])
            self.assertEqual(row["AfterWithdrawal"], [.5, .5])

    def test_three_empty_windows_clear_every_memory_at_fixed_phase(self):
        for mode in ("Off", "Background", "Novelty", "Habituation"):
            edges, _ = graph(mode)
            for state in edges:
                end = state
                for _ in range(3):
                    end = edges[end]["H"]
                self.assertEqual(end[0], (state[0]+3) % 4)
                self.assertEqual(end[1:], ("H", (0,)*5))
