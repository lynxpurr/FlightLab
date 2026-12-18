"""Boundary and isolation checks for the two-window FLY-007 delivery clock."""
from copy import deepcopy
import json
import unittest
from unittest.mock import patch

from intent_choice import frame
from intent_matrix import report as matrix
from intent_timing import Receiver, report, trial, verify


def observation(tick, side=-1):
    obs = frame(None, side, tick)
    del obs["Cue"]
    return obs


class TimingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.cases = matrix()
        cls.source = json.dumps(cls.cases).encode()

    def setUp(self):
        self.receiver = Receiver()
        self.receiver.issue(0, 0, 0)
        self.receiver.receive(0, 0, 0, [1, 0])
        self.first = self.receiver.sample(0, observation(0))

    def test_exact_deadline_is_usable_and_no_metadata_reaches_sampler(self):
        r = self.receiver
        r.issue(0, 1, 6)
        received = [0, 1]
        r.receive(0, 1, 6, received)
        received.reverse()
        self.assertEqual(json.loads(r.sample(0, observation(6))), frame([0, 1], -1, 6))

    def test_no_backfill_after_missed_deadline_even_for_same_value(self):
        r = self.receiver
        r.issue(0, 1, 1)
        with self.assertRaises(TimeoutError):
            r.sample(0, observation(6))
        for tick in (6, 7):
            with self.assertRaises(ValueError):
                r.receive(0, 1, tick, [1, 0])
        with self.assertRaises(ValueError):
            r.sample(0, observation(6), retry=True)
        with self.assertRaises(ValueError):
            r.sample(0, observation(6))

    def test_pause_and_exact_retry_do_not_consume_pending_message(self):
        r = self.receiver
        r.issue(0, 1, 3)
        r.receive(0, 1, 5, [0, 0])
        self.assertIsNone(r.sample(0, None, paused=True))
        self.assertEqual(r.sample(0, observation(0), retry=True), self.first)
        with self.assertRaises(ValueError):
            r.sample(0, observation(0, 1), retry=True)
        sample = r.sample(0, observation(6))
        self.assertEqual(json.loads(sample)["Cue"], [0, 0])
        self.assertEqual(sample, r.sample(0, observation(6), retry=True))
        with self.assertRaises(ValueError):
            r.sample(0, observation(6))

    def test_reset_fences_off_old_packets_and_cached_frames(self):
        r = self.receiver
        r.issue(0, 1, 1)
        epoch = r.reset()
        self.assertEqual(epoch, 1)
        r.issue(epoch, 0, 0)
        for args in ((0, 1, 4), (0, 0, 0), (epoch, 1, 0)):
            with self.assertRaises(ValueError):
                r.receive(*args, [1, 0])
        with self.assertRaises(ValueError):
            r.sample(0, observation(0), retry=True)
        with self.assertRaises(ValueError):
            r.sample(epoch, observation(0), retry=True)
        r.receive(epoch, 0, 0, [0, 1])
        self.assertEqual(json.loads(r.sample(epoch, observation(0)))["Cue"], [0, 1])

    def test_bad_envelopes_and_injection_do_not_mutate_pending_delivery(self):
        r = self.receiver
        with self.assertRaises(ValueError):
            r.receive(0, 1, 3, [0, 0])
        for args in ((0, 1, 0), (0, 1, 7), (0, 1, True), (False, 1, 4), (0, True, 4), (0, 2, 6)):
            with self.assertRaises(ValueError):
                r.issue(*args)
        r.issue(0, 1, 3)
        with self.assertRaises(ValueError):
            r.issue(0, 1, 3)
        for args in ((0, 0, 3, [1, 0]), (0, 1, 2, [0, 1]), (0, 1, 7, [0, 1]), (0, 1, 6.0, [0, 0]),
                     (0, 1, 4, [False, 1]), (0, 1, 3, None), (0, 1, 3, [1, 1])):
            with self.assertRaises(ValueError):
                r.receive(*args)
        r.receive(0, 1, 4, [1, 0])
        with self.assertRaises(ValueError):
            r.receive(0, 1, 4, [1, 0])
        for obs in (frame([1, 0], -1, 6), dict(observation(6), Rule="ATower"),
                    dict(observation(6), Epoch=0), observation(12)):
            with self.assertRaises(ValueError):
                r.sample(0, obs)
        self.assertEqual(json.loads(r.sample(0, observation(6)))["Cue"], [1, 0])

    def test_long_runs_pause_retry_and_reset_with_pending_and_expired_windows(self):
        r = self.receiver
        for stop in range(1, 17):
            epoch = r.reset()
            for window in range(stop):
                tick = 6*window
                cue = ([1, 0], [0, 1], [0, 0])[window % 3]
                side = (-1, 1)[window % 2]
                sent = tick-(window % 6)
                r.issue(epoch, window, sent)
                with self.assertRaises(ValueError):
                    r.receive(epoch-1, window, tick, cue)
                r.receive(epoch, window, tick, cue)
                obs = observation(tick, side)
                sample = r.sample(epoch, obs)
                self.assertEqual(json.loads(sample), frame(cue, side, tick))
                for _ in range(2):
                    self.assertIsNone(r.sample(epoch, None, paused=True))
                    self.assertEqual(r.sample(epoch, obs, retry=True), sample)
            r.issue(epoch, stop, 6*stop)
            if stop % 2:
                r.receive(epoch, stop, 6*stop, [0, 1])
            else:
                with self.assertRaises(TimeoutError):
                    r.sample(epoch, observation(6*stop))

    def test_missing_first_window_and_reversed_clocks(self):
        r = Receiver()
        with self.assertRaises(TimeoutError):
            r.sample(0, observation(0))
        with self.assertRaises(ValueError):
            r.issue(0, 0, 0)
        for sent, delay in ((0, 1), (7, 0), (1, -1), (6, 7), (True, 0), (1, 1.0)):
            with self.assertRaises(ValueError):
                trial(self.cases["Cases"][0], sent, delay)

    def test_late_and_unseen_do_not_expose_future_payloads(self):
        # X ends at step 8. A receipt at 8 is visible only to the observer.
        case = deepcopy(self.cases["Cases"][17])
        self.assertEqual(case["Record"]["Outcome"]["EndStep"], 8)
        samples = case["Result"]["SampleSHA256"]
        for sent, delay, seen, status in ((1, 0, 1, "OnTime"), (1, 5, 6, "OnTime"),
                                         (6, 0, 6, "OnTime"), (4, 3, 7, "Late"),
                                         (6, 2, 8, "Late"), (6, 3, None, "Unseen")):
            expected = [samples[0], samples[1] if status == "OnTime" else None]
            self.assertEqual(trial(case, sent, delay), dict(Received=seen, Status=status, SampleSHA256=expected))
        case["Record"]["Log"][4]["Cue"] = None
        for delay in (1, 3):
            self.assertEqual(trial(case, 6, delay)["SampleSHA256"], [samples[0], None])

    def test_complete_sweep_and_verification_without_receiver(self):
        r = report(self.source)
        self.assertEqual(r["Totals"], dict(Checks=2352, OnTime=1176, Exact=336, Late=1096, Unseen=80))
        self.assertEqual(len(r["Schedule"]), 42)
        self.assertEqual(json.dumps(r), json.dumps(report(self.source)))
        with patch("intent_timing.trial", side_effect=AssertionError):
            verify(self.source, json.dumps(r))
        for change in (lambda x: x["Schedule"].pop(), lambda x: x["Totals"].update(Unseen=0),
                       lambda x: x["Schedule"][0].update(Delay=2), lambda x: x.update(SourceSHA256=""),
                       lambda x: x["Schedule"][-1].update(ResultsSHA256="")):
            bad = deepcopy(r)
            change(bad)
            with self.assertRaises(ValueError):
                verify(self.source, json.dumps(bad))

    def test_wrong_source_or_clock_cannot_certify_itself(self):
        bad = deepcopy(self.cases)
        bad["Cases"][0]["Record"]["Log"][1]["Cue"] = [0, 1]
        with self.assertRaises(ValueError):
            report(json.dumps(bad).encode())
        with patch("intent_timing.trial", return_value=dict(Received=6, Status="OnTime", SampleSHA256=[])):
            with self.assertRaisesRegex(ValueError, "clock"):
                report(self.source)
