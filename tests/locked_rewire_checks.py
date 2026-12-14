"""Synthetic AT-12 checks. Only the separate FlyBrain Python is required."""

import copy
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import numpy as np
from locked_rewire import audit, conflicts, lock_mask, read_plan, rewire


def ring(n, degree):
    source = np.repeat(np.arange(n, dtype=np.int32), degree)
    target = (source + np.tile(np.arange(1, degree + 1, dtype=np.int32), n)) % n
    return SimpleNamespace(
        n=n, row=np.arange(0, len(target) + 1, degree, dtype=np.int32),
        ids=np.arange(n), dst=target, w=np.arange(len(target)) * 0.1 - 10,
    )


class LockedTests(unittest.TestCase):
    def setUp(self):
        self.graph = ring(257, 5)
        self.pairs = [(10 * i, 10 * i + 5) for i in range(18)]
        self.policy = read_plan()["Rewire"]

    def test_repeated_seed_and_metrics(self):
        original = self.graph
        before = copy.deepcopy(original)
        first, report = rewire(original, self.pairs, 101, self.policy)
        again, repeat = rewire(original, self.pairs, 101, self.policy)
        other, _ = rewire(original, self.pairs, 102, self.policy)
        self.assertTrue(report["Repairs"])
        self.assertEqual(report, repeat)
        self.assertFalse(first.dst.flags.writeable)
        self.assertFalse(np.array_equal(first.dst, other.dst))
        np.testing.assert_array_equal(first.dst, again.dst)
        np.testing.assert_array_equal(first.dst[4:900:50], [j for _, j in self.pairs])
        self.assertEqual(report["Preserved"], 18)
        for field in ["row", "w", "ids", "dst"]:
            np.testing.assert_array_equal(getattr(before, field), getattr(original, field))
        for field in ["row", "w", "ids"]:
            np.testing.assert_array_equal(getattr(before, field), getattr(first, field))
        np.testing.assert_array_equal(np.bincount(first.dst), np.bincount(before.dst))
        src = np.repeat(np.arange(original.n), 5)
        self.assertFalse(np.any(first.dst == src))
        edges = set(zip(src, first.dst))
        self.assertEqual(len(edges), len(first.dst))
        changed = len(set(zip(src, before.dst)) - edges)
        self.assertEqual(report["Changed"], changed / len(src))
        self.assertEqual(report["ChangedUnlocked"], changed / (len(src) - 18))

    def test_locked_late_copy_wins(self):
        src = np.array([0, 0, 0, 0, 1, 1, 1, 1])
        dst = np.array([2, 0, 2, 2, 3, 3, 1, 0])
        locked = np.zeros(8, dtype=bool)
        locked[3] = True
        np.testing.assert_array_equal(conflicts(src, dst, 4, locked), [0, 1, 2, 5, 6])
        locked[1] = True
        with self.assertRaisesRegex(ValueError, "locked slots"):
            conflicts(src, dst, 4, locked)

    def test_invalid_locks(self):
        for pairs in ([], [(0, 8)], [(0, -1)], [(0, 257)], [(0, 1), (0, 2)], [(2.0, 3)]):
            with self.subTest(pairs=pairs), self.assertRaises(ValueError):
                lock_mask(self.graph, pairs)
        self.graph.dst[1] = 1
        with self.assertRaisesRegex(ValueError, "ambiguous"):
            lock_mask(self.graph, [(0, 1)])

    def test_impossible_targets_and_budget(self):
        with self.assertRaisesRegex(ValueError, "no movable"):
            one = SimpleNamespace(n=2, row=np.array([0, 1, 1]), dst=np.array([1]))
            lock_mask(one, [(0, 1)])
        with self.assertRaisesRegex(ValueError, "insufficient"):
            rewire(ring(2, 1), [(0, 1)], 1, self.policy)
        with self.assertRaisesRegex(ValueError, "converge"):
            rewire(self.graph, self.pairs, 101, dict(self.policy, MaxRepairs=0))
        for field in ["MinAllEdgeChange", "MinUnlockedEdgeChange"]:
            with self.assertRaisesRegex(ValueError, "insufficient"):
                rewire(self.graph, self.pairs, 101, {**self.policy, field: 1.0})

    def test_independent_audit_rejects_damage(self):
        candidate, _ = rewire(self.graph, self.pairs, 101, self.policy)
        for field in ["w", "row", "ids", "dst"]:
            damaged = copy.deepcopy(candidate)
            getattr(damaged, field)[4] += 1
            with self.subTest(field=field), self.assertRaises(ValueError):
                audit(self.graph, damaged, self.pairs, self.policy)
        for new_target, error in [(0, "self-loop"), (2, "duplicate edge")]:
            damaged = copy.deepcopy(self.graph)
            other = np.flatnonzero(damaged.dst == new_target)[-1]
            damaged.dst[[0, other]] = damaged.dst[[other, 0]]
            with self.assertRaisesRegex(ValueError, error):
                audit(self.graph, damaged, self.pairs, self.policy)

    def test_swap_within_row_is_not_an_edge_change(self):
        same = copy.deepcopy(self.graph)
        same.dst[[0, 1]] = same.dst[[1, 0]]
        policy = dict(self.policy, MinAllEdgeChange=0, MinUnlockedEdgeChange=0)
        report = audit(self.graph, same, self.pairs, policy)
        self.assertEqual((report["Changed"], report["ChangedUnlocked"]), (0, 0))


if __name__ == "__main__":
    unittest.main()
