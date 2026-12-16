"""Synthetic paired-flight audit tests. No private layouts or models."""
from itertools import product
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import coast_pair_report as report


def flight(arm, passed, gap, yaw):
    row = dict(Policy=arm, Solver="Native", Case="S3", Seed=64501, Folder=arm,
               Passed=passed, Gap=gap, Gates="A L C", Variation=1., SimSeconds=2.,
               NormalizedState="state", World="world")
    commands = [(0., 0., value, 0.) for value in yaw]
    return row, commands, list(map(report.f32, commands))


class PairedChecks(unittest.TestCase):
    def test_precision_tail_and_first_divergence(self):
        ref = flight(report.BASE, True, 24., [.5, .5, .5])
        edited = flight("L1", True, 22., [.5+1e-12, .4])
        row = report.compare(ref, edited)
        self.assertEqual((row["DoubleDifferent"], row["AppliedDifferent"]), (2, 1))
        self.assertEqual((row["FirstSequence"], row["FirstApply"]), (1, 7))
        self.assertEqual(row["GapDelta"], -2.)
        tail = report.compare(ref, flight("P", False, 0., [.5+1e-12]))
        self.assertIsNone(tail["FirstApply"])
        self.assertTrue(tail["LengthMismatch"])
        self.assertFalse(tail["SameActions"])
        self.assertEqual(tail["Overlap"], 1)
        self.assertTrue(report.compare(ref, flight("P", True, 24., [.5+1e-12]*3))["SameActions"])

    def test_empty_gap_and_paired_outcomes(self):
        pairs = [report.compare(flight(report.BASE, a, None, [0.]), flight("Z", b, 4., [0.]))
                 for a in (True, False) for b in (True, False)]
        stats = report.paired_stats(pairs + [pairs[1]])
        self.assertEqual(stats["Outcomes"], dict(Both=1, B0Only=2, OtherOnly=1, Neither=1))
        self.assertEqual(stats["NetWins"], 1)
        self.assertIsNone(stats["MeanGapDelta"])
        self.assertEqual(stats["GapPairs"], 0)

    def test_reject_cross_engine_scene_and_seed(self):
        ref = flight(report.BASE, True, None, [0.])
        for key, value in (("Solver", "Chrono"), ("Case", "S1"), ("Seed", 64502), ("Policy", report.BASE)):
            other = flight("D", True, None, [0.])
            other[0][key] = value
            with self.subTest(key=key), self.assertRaises(ValueError):
                report.compare(ref, other)

    def test_gate_requires_per_case_and_no_contact(self):
        spec = dict(Engines=["Native"], Policies=[report.BASE], Cases=list("ABCDE"),
                    MinPass=17, MinPerCase=3, MaxContact=0)
        rows = [dict(Policy=report.BASE, Solver="Native", Case=case, Gates="A B C", FirstViolation=None,
                     Passed=True, Gap=None, ContactTick=None, Variation=0., SimSeconds=2., CaptureSeconds=3., Windows=40)
                for case in spec["Cases"] for i in range(4)]
        def passes():
            return report.summarize(spec, rows, [])[0]["Meets"]
        for i in (0, 4, 8):
            rows[i]["Passed"] = False
        self.assertTrue(passes())
        rows[0]["ContactTick"] = 5
        self.assertFalse(passes())
        rows[0]["ContactTick"] = None
        rows[4]["Passed"] = True
        rows[1]["Passed"] = False
        self.assertFalse(passes())
        rows.pop()
        with self.assertRaises(ValueError):
            passes()

    def test_matrix_rejects_rehashed_wrong_order_or_reused_sessions(self):
        pin = json.loads((report.DOCS / "flybrain-coast-frozen-v1.json").read_bytes())
        spec = json.loads((report.DOCS / "flybrain-coast-signals-v1.json").read_bytes())
        start = spec["Fresh"]["Seed"]
        rows = []
        for arm, solver, case, seed in product(spec["Policies"], spec["Engines"], spec["Cases"], range(start, start+4)):
            ident = dict(Policy=arm, Solver=solver, Case=case, Seed=seed, Folder=f"{solver}-{arm}-{case}-{seed}")
            rows.append(dict(Id=ident, Session=f"{len(rows)+1:032x}"))
        data = dict(Format="FLY-002/coast-paired-v1", Plan=pin["Plan"], Freeze=report.FREEZE,
                    Commitment=pin["Commitment"], Worker=report.sha((report.HERE / "coast_locked.py").read_bytes()),
                    Episodes=rows, Seconds=[1.]*len(rows))
        with TemporaryDirectory() as tmp:
            def check(batch):
                raw = json.dumps(batch).encode()
                (Path(tmp) / "summary.json").write_bytes(raw)
                report.checked(Path(tmp), report.sha(raw))
            check(data)
            for changes in (dict(Episodes=rows[:-1]), dict(Episodes=rows[::-1]), dict(Commitment="0"*64),
                            dict(Worker="0"*64), dict(Seconds=[]), dict(Freeze="1"*64)):
                with self.assertRaises(ValueError):
                    check(dict(data, **changes))
            rows[-1]["Session"] = rows[0]["Session"]
            with self.assertRaisesRegex(ValueError, "repeated session"):
                check(data)

    def test_hold_actions_through_short_final_window(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp)
            wire = folder / "wire.jsonl"
            wire.write_bytes(b"".join(json.dumps(dict(arm="P", session="test", sequence=i,
                                                       tick=6*i, applied=v)).encode()+b"\n"
                                      for i, v in enumerate((.5, -.5))))
            row = dict(Id=dict(Policy="P"), Score=dict(Termination=dict(Tick=7)),
                       Session="test", WireHash=report.sha(wire.read_bytes()))
            header = "tick," + "x,"*18 + "pitch,roll,yaw,thrust,tail\n"
            def state(last):
                return (header+"".join(str(i)+","+"0,"*18+"0,0,"+str(.5 if i<7 else last)+",0,x\n"
                                        for i in range(8))).encode()
            self.assertEqual(len(report.actions(folder, row, state(-.5))[0]), 2)
            with self.assertRaisesRegex(ValueError, "application tick"):
                report.actions(folder, row, state(.5))
            wire.write_bytes(b"")
            with self.assertRaises(ValueError):
                report.actions(folder, row, state(-.5))


if __name__ == "__main__":
    unittest.main()
