"""Hand checks for finite quantization of an observer's displacement (§12.4.21)."""
from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
import unittest

import intent_precision as precision
from intent_precision_audit import probe
import intent_rounding as rounding
from intent_choice import drive_bytes, frame
from intent_sense import encode, observation


def case(*pairs, end=12):
    row = probe("Rounded", [0], end)
    spans = row["Readings"]["Segments"]
    for span in spans:
        span.pop("Length2")
        span["Reports"] = [dict(Quantum=1, Value=0)]
    spans[-1]["Reports"] = [dict(Quantum=q, Value=v) for q, v in pairs]
    return row


class RoundingTests(unittest.TestCase):
    def test_midpoints_belong_to_even_indices(self):
        for q, value, expected in ((8, 296, range(293, 300)), (8, 304, range(300, 309)),
                                   (2, 300, [299, 300, 301]), (2, 402, [402]),
                                   (3, 300, [299, 300, 301]), (1, 0, [0]), (8, 0, range(5))):
            self.assertEqual(rounding.possible(q, value), list(expected))
        huge = 8 * 10**22
        self.assertEqual(rounding.possible(8, huge), list(range(huge-4, huge+5)))

    def test_finer_alone_can_lose_an_already_certain_choice(self):
        coarse = rounding.review(case((8, 304)))
        fine = rounding.review(case((2, 300)))
        both = rounding.review(case((2, 300), (8, 304)))
        self.assertTrue(coarse["Consensus"]["Success"])
        self.assertIsNone(fine["Consensus"]["Success"])
        self.assertTrue(both["Consensus"]["Success"])
        self.assertEqual(both["Domains"][-1], [300, 301])
        self.assertEqual(both, rounding.review(case((8, 304), (2, 300))))
        self.assertFalse(rounding.review(case((8, 296)))["Consensus"]["Success"])

    def test_arrival_can_be_resolved_without_changing_choice(self):
        a = rounding.review(case((2, 384)))
        b = rounding.review(case((2, 384), (1, 384)))
        self.assertTrue(a["Consensus"]["Success"])
        self.assertIsNone(a["Consensus"]["Arrived"])
        self.assertTrue(b["Consensus"]["Arrived"])
        self.assertEqual(b["Consensus"]["ArrivalStep"], 12)

    def test_disjoint_readouts_and_impossible_motion_not_missing(self):
        partial = rounding.review(case((2, 400)))
        self.assertEqual((partial["Status"], partial["Total"], partial["Compatible"]), ("Partial", 3, 2))
        self.assertEqual(partial["Domains"][-1], [399, 400, 401])
        self.assertEqual(partial["Cause"], None)
        for pairs, cause, total in ((((2, 402),), "Geometry", 1),
                                    (((8, 296), (2, 300), (1, 300)), "Readouts", 0)):
            r = rounding.review(case(*pairs))
            self.assertEqual((r["Status"], r["Cause"], r["Total"]), ("Contradiction", cause, total))
            self.assertIsNone(r["Consensus"])
        missing = rounding.review(dict(case((8, 304)), Readings=None))
        self.assertEqual((missing["Status"], missing["Domains"], missing["Total"]), ("Missing", None, None))

    def test_no_conflation_between_steps(self):
        row = case((1, 400), end=8)
        row["Readings"]["Segments"][5]["Reports"] = [dict(Quantum=1, Value=300)]
        saved = deepcopy(row)
        r = rounding.review(row)
        self.assertEqual(r["Consensus"], dict(First="Tower", FirstStep=6, Success=False,
                                              Arrived=True, ArrivalStep=8))
        self.assertEqual(saved, row)
        with self.assertRaises(ValueError):
            precision.review(row)
        with self.assertRaises(ValueError):
            rounding.review(probe("Raw", [300]))

    def test_no_invalid_inputs_even_after_disjoint_step(self):
        for bad in ([], [dict(Value=300)], [dict(Quantum=2, Value=300, Target="Tower")],
                    [dict(Quantum=2, Value=300), dict(Quantum=2, Value=302)]):
            row = case((8, 296), (1, 300))
            spans = row["Readings"]["Segments"]
            spans[0]["Reports"], spans[-1]["Reports"] = spans[-1]["Reports"], bad
            with self.assertRaises(ValueError):
                rounding.review(row)
        for q, value in ((2, 301), (True, 0), (2, False), (1, -1), (0, 300), (2.0, 300),
                         (3, 1.0), (6, 300), (1, None)):
            with self.assertRaises(ValueError):
                rounding.review(case((q, value)))

    def test_precision_stays_with_the_observer(self):
        for key in ("Reports", "Quantum", "Domains"):
            with self.assertRaises(ValueError):
                drive_bytes(dict(frame([1, 0], -1), **{key: 4}))
            with self.assertRaises(ValueError):
                encode(dict(observation(0, "H", "H"), **{key: 4}), [1, 0], 0)

    def test_read_only_hand_probe_cli(self):
        cmd = [sys.executable, "-B", "-X", "utf8", str(Path(rounding.__file__).resolve())]
        root = Path(__file__).resolve().parents[1]
        for args, values, valid, success in (
                (["2", "300"], [299, 300, 301], 3, None),
                (["2", "300", "--reading", "8", "304"], [300, 301], 2, True),
                (["2", "400"], [399, 400, 401], 2, True)):
            result = json.loads(subprocess.check_output(cmd+["--reading", *args], cwd=root))
            self.assertEqual((result["LastStepValues"], result["Compatible"]), (values, valid))
            self.assertEqual(result["FeasibleValues"], [v for v in values if v <= 400])
            self.assertIs(result["Consensus"]["Success"], success)
        bad = subprocess.run(cmd+["--reading", "2", "301"], cwd=root, capture_output=True)
        self.assertNotEqual(bad.returncode, 0)
        self.assertIn(b"off-grid", bad.stderr)

    def test_complete_round_trip_sweep(self):
        totals = rounding.sweep()
        self.assertEqual(totals["Singles"], 409*5)
        self.assertEqual(totals["Combined"], 409*31)
        self.assertEqual(totals["Refinements"], 409*75)
        self.assertEqual(totals["ByStatus"], dict(All=12412, Partial=31, Contradiction=236))
