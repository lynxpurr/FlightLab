"""Synthetic MA-04 timing and report corruption checks. No experiment data."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import companion_audit as audit


class CompanionAuditTests(unittest.TestCase):
    def test_interrupted_separation_and_interleaved_returns(self):
        a = {0, 120, 246, *range(258, 378, 6)}
        b = {0, 252, *range(258, 378, 6)}
        result = audit.events(a, b, 378, "Complete")
        self.assertEqual(result["Separation"], dict(Start=126, LastSample=240, Confirmed=246))
        self.assertEqual(result["After"]["DelayA"], 0)
        self.assertEqual(result["After"]["DelayB"], 6)
        self.assertEqual(result["After"]["DelayMutual"], 12)
        self.assertEqual(result["ReunionDelay"], 132)
        self.assertTrue(result["Scored"])
        self.assertFalse(audit.events(a, b, 382, "Contact")["Scored"])

    def test_partial_tail_and_missing_precondition(self):
        bits = {0, *range(126, 240, 6)}
        result = audit.events(bits, bits, 245, "Boundary")
        self.assertIsNone(result["Reunion"])
        self.assertEqual(result["After"]["LongestMutualWindows"], 19)
        self.assertIsNone(audit.events({0}, {6}, 180, "Complete")["After"])
        with self.assertRaisesRegex(ValueError, "partial"):
            audit.events(bits | {240}, bits, 245, "Contact")
        with self.assertRaisesRegex(ValueError, "technical"):
            audit.events(bits, bits, 245, "Fault")

    def test_bad_segments(self):
        for bad in (dict(Start=0, Until=5, Windows=1), dict(Start=12, Until=24, Windows=2),
                    dict(Start=6, Until=12, Windows=1)):
            with self.assertRaisesRegex(ValueError, "interval"):
                audit.ticks([dict(Start=0, Until=6, Windows=1), bad], 18)

    def test_per_loss_clock_and_scan_stop(self):
        self.assertEqual(list(audit.active({12}, 600, "ScanLeft")), [(0, 6), (6, 6)])
        self.assertEqual(len(list(audit.active(set(), 600, "ScanRight"))), 80)
        self.assertEqual(len(list(audit.active({0}, 7200, "Decay"))), 20)
        for mode in ("LastSide", "FixedLeft", "FixedRight"):
            rows = list(audit.active({0, 3612}, 3622, mode))
            self.assertEqual(len(rows), 601)
            self.assertEqual(rows[-2:], [(3600, 6), (3618, 4)])
            self.assertEqual(list(audit.active(set(), 7200, mode)), [])

    def test_rehashed_tail_swap_or_forgery(self):
        with TemporaryDirectory() as d:
            folder = Path(d)
            seat = dict(First=None, Lost=None, Returned=None, FirstRecall=None, Visible=[], Absent=[], Recall=[])
            tail = dict(Visible=False, HistoryAge=None, Applied={})
            flight = dict(Steps=4, Windows=0, TailSteps=4, End="Contact", Outcome="Contact", AfterReunion=None,
                          Events=dict(A=seat, B=seat, **audit.events(set(), set(), 4, "Contact")),
                          Partial=dict(A=tail, B=tail, Sample=0, FirstApplied=1))
            entry = dict(Name="example", Id=dict(Run="pair", A="a", B="b"))
            rows = [dict(Request=dict(Seat=s, Window=0, Tick=0, Run="pair", Session=s.lower(),
                                      Sense=dict(Other=dict(Visible=False))), History=None, Applied={}) for s in "AB"]

            def verify(lines):
                raw = "".join(json.dumps(r) + "\n" for r in lines).encode()
                (folder / "example.jsonl").write_bytes(raw)
                audit.check_log(folder, dict(entry, Hash=sha256(raw).hexdigest().upper()), flight)

            verify(rows)
            for changed in (rows[::-1], rows[:1], [rows[0], rows[0]]):
                with self.assertRaises(ValueError):
                    verify(changed)
            rows[1]["Request"]["Sense"]["Other"]["Visible"] = True
            with self.assertRaisesRegex(ValueError, "marker"):
                verify(rows)
