"""Check §12.4.11 using only the receiver's prefix at tick six."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import intent_clock_review as clock
import intent_deadline as deadline
from intent_design import read_design
import intent_evidence as evidence

ISSUE = dict(Kind="Issue", Tick=5)
RECEIVE = dict(Kind="Receive", Tick=6, Cue=[0, 0])
SAMPLE = dict(Kind="Sample", Tick=6)
TIMEOUT = dict(Kind="Timeout", Tick=6)
END = dict(Kind="Takeover", Tick=6)


class DeadlineTests(unittest.TestCase):
    def test_missing_timeout_and_no_second_window_are_distinct(self):
        for prefix, status, eligible, cue in (
                ([ISSUE, RECEIVE, SAMPLE], "OnTime", True, [0, 0]),
                ([ISSUE, TIMEOUT], "Timeout", False, None),
                ([END], "NoWindow", None, None),
                (None, "Unknown", None, None)):
            decision = deadline.classify(prefix)
            self.assertEqual(decision["Status"], status)
            self.assertIs(decision["Eligible"], eligible)
            self.assertEqual(decision["Cue"], cue)

    def test_exact_deadline_receipt_order_and_cue_copy(self):
        for tick in (5, 6):
            receive = dict(RECEIVE, Cue=[0, 1], Tick=tick)
            decision = deadline.classify([dict(ISSUE, Tick=tick), receive, SAMPLE])
            receive["Cue"].reverse()
            self.assertEqual(decision, dict(Status="OnTime", Eligible=True, Cue=[0, 1]))

    def test_a_dropped_event_cannot_assert_timeout(self):
        for history in ([], [ISSUE], [ISSUE, RECEIVE], [ISSUE, SAMPLE], [RECEIVE, SAMPLE], [TIMEOUT],
                        [ISSUE, RECEIVE, TIMEOUT], [ISSUE, TIMEOUT, RECEIVE], [ISSUE, SAMPLE, RECEIVE],
                        [END, ISSUE], [ISSUE, END], [END, END], [ISSUE, RECEIVE, RECEIVE, SAMPLE]):
            with self.subTest(history=history), self.assertRaises(ValueError):
                deadline.classify(history)

    def test_late_receipts_and_observer_metadata_do_not_belong_to_the_prefix(self):
        for change in (dict(Tick=4), dict(Tick=7), dict(Tick=6.0), dict(Cue=[False, 0]),
                       dict(Through=8), dict(Delay=1), dict(Score=0), dict(Next={}), dict(Case="old")):
            with self.assertRaises(ValueError):
                deadline.classify([ISSUE, dict(RECEIVE, **change), SAMPLE])
        for prefix in ([dict(ISSUE, Tick=True), TIMEOUT], [ISSUE, dict(TIMEOUT, Tick=7)],
                       [ISSUE, dict(TIMEOUT, Cue=[0, 0])], [dict(END, Tick=6.0)]):
            with self.assertRaises(ValueError):
                deadline.classify(prefix)


class DeadlineReviewTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        cls.source = Path(tmp.name).resolve()/"evidence"
        batch = evidence.example()
        evidence.write(cls.source, batch, *evidence.assess(read_design(), batch))
        cls.raw = json.dumps(clock.report(cls.source)).encode()
        cls.rows = deadline.review(cls.source, cls.raw)

    def test_prefixes_match_despite_future_differences(self):
        self.assertEqual(self.rows["Totals"], dict(Checks=33, OnTime=16, Timeout=16, NoWindow=1,
                                                  Pairs=16, RemovedUnknown=33))
        probes = self.rows["Checks"]
        self.assertEqual(probes[-1]["Prefix"], [END])
        for i in range(0, 32, 2):
            self.assertEqual(probes[i]["Prefix"], probes[i+1]["Prefix"])
            self.assertEqual(probes[i]["Decision"], probes[i+1]["Decision"])
            if i % 8 == 6:
                self.assertEqual(probes[i]["Prefix"], [dict(ISSUE, Tick=6), TIMEOUT])
        with patch.object(deadline, "classify", wraps=deadline.classify) as judge:
            self.assertEqual(deadline.remove_one(probes), 33)
        histories = [call.args[0] for call in judge.call_args_list]
        self.assertEqual(len(histories), 33*33)
        for i in range(33):
            self.assertEqual([j for j, p in enumerate(histories[33*i:33*i+33]) if p is None], [i])

    def test_observer_horizon_pairing_cannot_depend_on_list_order(self):
        rows = list(reversed(self.rows["Checks"]))
        self.assertEqual(deadline.pairs(rows), 16)
        for field, value in (("Through", 12), ("Delay", 1), ("Prefix", [END]), ("Decision", None)):
            altered = deepcopy(self.rows["Checks"])
            altered[0][field] = value
            with self.assertRaises(ValueError):
                deadline.pairs(altered)

    def test_invalid_clock_cannot_supply_its_own_deadline(self):
        broken = json.loads(self.raw)
        broken["Checks"][5]["Windows"][1]["Received"] = 6
        with patch.object(deadline, "classify", side_effect=AssertionError), self.assertRaises(ValueError):
            deadline.review(self.source, json.dumps(broken).encode())

    def test_summary_disagreement_is_rejected_even_if_totals_hold(self):
        original = deadline.classify

        def changed(prefix):
            decision = original(prefix)
            if decision["Cue"] == [1, 0]:
                decision["Cue"] = [0, 1]
            return decision

        with patch.object(deadline, "classify", side_effect=changed):
            with self.assertRaisesRegex(ValueError, "Normal.AL"):
                deadline.review(self.source, self.raw)


if __name__ == "__main__":
    unittest.main()
