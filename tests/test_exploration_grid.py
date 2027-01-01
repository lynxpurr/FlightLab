"""Hand-counted horizontal tracks for the independent AF-05 observer."""
from contextlib import redirect_stdout
from io import StringIO
from itertools import product
import json
from math import sqrt
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from exploration_grid import save, score


def track(*points, mask=("1111",)*4, origin=(0, 0), size=1, hz=1, end="Complete"):
    return dict(Grid=dict(Origin=list(origin), CellMeters=size, Mask=list(mask)), Hz=hz, End=end,
                Frames=[[i, x, z] for i, (x, z) in enumerate(points)])


def cells(report):
    return [(v["X"], v["Z"]) for v in report["Visits"]]


class GridTests(unittest.TestCase):
    def test_stationary_start_and_in_cell_motion(self):
        for points in ([(0, 0)], [(.5, .5)]*5):
            r = score(track(*points, hz=2))
            self.assertEqual(cells(r), [(0, 0)])
            self.assertEqual(r["Coverage"], 1/16)
            self.assertEqual(r["Visits"][0]["Seconds"], (len(points)-1)/2)
            self.assertIsNone(r["RevisitFraction"])
            self.assertIsNone(r["NewPerKm"])
        self.assertEqual(score(track((.2, 0), (.8, 0)))["NewPerKm"], 0)

    def test_multiple_cells_and_mask(self):
        r = score(track((50, 50), (350, 50), size=100, mask=["1011"], hz=2))
        self.assertEqual(cells(r), [(0, 0), (1, 0), (2, 0), (3, 0)])
        self.assertEqual([v["Seconds"] for v in r["Visits"]], [1/12, 1/6, 1/6, 1/12])
        self.assertEqual((r["Covered"], r["Reachable"], r["Crossings"], r["Revisits"]), (3, 3, 3, 0))
        self.assertEqual((r["DistanceMeters"], r["NewPerKm"]), (300, 20/3))
        s = score(track((.2, 0), (1.8, 0), mask=["01"]))
        self.assertEqual((s["Covered"], s["NewCells"]), (1, 1))

    def test_edges_reversal_and_terminal_touch(self):
        r = score(track((.5, 1), (2, 1), (.5, 1)))
        self.assertEqual(cells(r), [(0, 1), (1, 1), (0, 1)])
        self.assertEqual(r["RevisitFraction"], .5)
        self.assertEqual(r["DistanceMeters"], 3)
        r = score(track((1, 1), (.5, 1), (1, 1), (1, 1)))
        self.assertEqual(cells(r), [(1, 1), (0, 1), (1, 1)])
        self.assertEqual([v["Seconds"] for v in r["Visits"]], [0, 2, 1])

    def test_corner_and_subdivision_invariance(self):
        a = score(track((.5, 3.5), (3.5, .5)))
        b = score(track(*[(.5+i/2, 3.5-i/2) for i in range(7)], hz=6))
        self.assertEqual(cells(a), [(0, 3), (1, 2), (2, 1), (3, 0)])
        self.assertEqual(a["Visits"], b["Visits"])
        self.assertEqual(a["Coverage"], b["Coverage"])
        self.assertAlmostEqual(a["DistanceMeters"], sqrt(18))
        self.assertAlmostEqual(a["DistanceMeters"], b["DistanceMeters"])
        # Distinct but very close crossings must not be coalesced like a corner.
        c = score(track((.5, .5), (1.5, 1.500000001)))
        self.assertEqual(cells(c), [(0, 0), (0, 1), (1, 1)])

    def test_all_half_cell_chords_against_uniform_time_oracle(self):
        # For these endpoints all crossing times have denominator 1..6.
        # Sixty equal subintervals therefore put every crossing on a boundary.
        points = list(product(range(7), repeat=2))
        for (x, z), (u, v) in product(points, repeat=2):
            r = score(track((x/2, z/2), (u/2, v/2)))
            expected = [[(x//2, z//2), 0]]
            for k in range(1, 120, 2):
                cell = ((x*(120-k)+u*k)//240, (z*(120-k)+v*k)//240)
                if cell != expected[-1][0]:
                    expected.append([cell, 0])
                expected[-1][1] += 1
            self.assertEqual(cells(r), [cell for cell, _ in expected])
            self.assertEqual([v["Seconds"] for v in r["Visits"]], [n/60 for _, n in expected])

    def test_closed_loop_and_reflection(self):
        points = [(.5, .5), (2.5, .5), (2.5, 2.5), (.5, 2.5), (.5, .5)]
        a = score(track(*points))
        b = score(track(*[(4-x, z) for x, z in points]))
        self.assertEqual(cells(b), [(3-x, z) for x, z in cells(a)])
        self.assertEqual((a["Covered"], a["Crossings"], a["Revisits"]), (8, 8, 1))
        self.assertEqual(a["NewPerKm"], 875)
        self.assertEqual(a["RevisitFraction"], 1/8)
        for k in ("DistanceMeters", "Seconds", "Coverage", "NewPerKm", "RevisitFraction"):
            self.assertEqual(a[k], b[k])

    def test_decimal_origin_and_last_outside_endpoint(self):
        r = score(track((-.15, -.15), (.15, .15), origin=(-.2, -.2), size=.1))
        self.assertEqual(cells(r), [(0, 0), (1, 1), (2, 2), (3, 3)])
        r = score(track((.5, 0), (1.5, 0), (-.5, 0), mask=["11"], end="Boundary"))
        self.assertEqual(cells(r), [(0, 0), (1, 0), (0, 0)])
        self.assertEqual(r["OutsideSeconds"], .25)
        self.assertEqual(sum(v["Seconds"] for v in r["Visits"])+r["OutsideSeconds"], 2)
        self.assertEqual((r["Steps"], r["End"], r["DistanceMeters"]), (2, "Boundary", 3))

    def test_invalid_grid_track_or_time(self):
        for invalid in (track(), track((0, 0), mask=["00"]), track((0, 0), mask=["11", "1"]),
                        track((0, 0), mask=["10X"]), track((0, 0), size=0), track((0, 0), hz=0),
                        track((float("nan"), 0)), track((1, 0), (4, 0)),
                        track((-1, 0), end="Boundary"), track((1, 1), (4, 1), (5, 1), end="Boundary")):
            with self.assertRaises(ValueError):
                score(invalid)
        for tick in (0, 2, True):
            bad = track((1, 1), (2, 1))
            bad["Frames"][1][0] = tick
            with self.assertRaisesRegex(ValueError, "tick"):
                score(bad)

    def test_deterministic_report_and_no_overwrite(self):
        with TemporaryDirectory() as folder, redirect_stdout(StringIO()):
            source, a, b = (Path(folder)/f"{k}.json" for k in ("input", "a", "b"))
            source.write_text(json.dumps(track((.5, .5), (1.5, 1.5))), encoding="utf8")
            save(source, a)
            save(source, b)
            self.assertEqual(a.read_bytes(), b.read_bytes())
            with self.assertRaises(FileExistsError):
                save(source, a)
