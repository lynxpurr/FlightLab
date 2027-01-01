"""Small synthetic network checks. Run with the separate FlyBrain Python."""

from pathlib import Path
import sys
from types import SimpleNamespace
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import numpy as np
from rewire import conflicts, rewire
from train_b1 import ridge


class RewireTests(unittest.TestCase):
    def test_conflicts(self):
        source = np.array([0, 0, 1, 1, 1, 2])
        target = np.array([1, 1, 1, 2, 2, 2])
        bad = conflicts(source, target, 3)
        self.assertEqual(len(bad), 4)
        self.assertTrue({2, 5}.issubset(bad))

    def test_rewire(self):
        n = 257
        source = np.repeat(np.arange(n, dtype=np.int32), 5)
        target = (source + np.tile(np.arange(1, 6, dtype=np.int32), n)) % n
        graph = SimpleNamespace(
            n=n,
            ids=np.arange(n),
            row=np.arange(0, len(target) + 1, 5, dtype=np.int32),
            dst=target.copy(),
            w=np.arange(len(target)) * 0.1 - 10,
        )
        x, evidence = rewire(graph, 101, 0.85, [(0, 1), (1, 2)])
        y, repeat = rewire(graph, 101, 0.85, [(0, 1), (1, 2)])
        other, _ = rewire(graph, 102, 0.85, [(0, 1), (1, 2)])
        self.assertEqual(evidence, repeat)
        np.testing.assert_array_equal(graph.dst, target)
        np.testing.assert_array_equal(x.dst, y.dst)
        self.assertFalse(np.array_equal(x.dst, other.dst))
        self.assertIs(x.w, graph.w)
        self.assertIs(x.row, graph.row)
        self.assertIs(x.ids, graph.ids)
        np.testing.assert_array_equal(np.bincount(x.dst), np.bincount(target))
        self.assertFalse(np.any(source == x.dst))
        edges = set(zip(source, x.dst))
        self.assertEqual(len(edges), len(target))
        self.assertEqual(evidence["retained"], len(edges & set(zip(source, target))))

    def test_silent_fit(self):
        labels = np.arange(240).reshape(60, 4)
        self.assertFalse(np.any(ridge(np.zeros((60, 9)), labels, 0.01)))


if __name__ == "__main__":
    unittest.main()
