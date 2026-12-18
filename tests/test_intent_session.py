"""Independent checkpoints for the synthetic session table in §12.4.12."""
from dataclasses import replace
import unittest
from unittest.mock import patch

import intent_authority
import intent_session as session


def deliver(s, cue=None):
    key = s.key
    if not s.issue(key) or not s.receive(key, [1, 0] if cue is None else cue):
        raise AssertionError("current receipt rejected")
    return s.request()


def first_six(s):
    if not s.reply(deliver(s)) or not all(s.step() for _ in range(6)):
        raise AssertionError("first window failed")


class SessionTests(unittest.TestCase):
    def setUp(self):
        self.s = session.Session()
        first_six(self.s)
        self.assertEqual(self.s.steps, "AAAAAA")

    def checkpoint(self, consumed, accepted, step, end=None):
        s = self.s
        self.assertEqual(s.step(), step)
        self.assertEqual((len(s.samples)-1, len(s.accepted)-1, s.steps, s.end),
                         (consumed, accepted, "AAAAAAB" if step else "AAAAAA", end))

    def test_first_step_of_second_window(self):
        s = self.s
        req = deliver(s)
        self.assertEqual(req.raw.hex(), "0100000080be0000003e000000bf00010000000000000000")
        self.assertTrue(s.reply(req))
        self.assertEqual(s.tick, 6)
        self.checkpoint(1, 1, True)
        self.assertIsNone(s.retry(req))
        self.assertFalse(s.reply(req))
        self.assertFalse(s.issue(s.key))

    def test_pause_before_sampling(self):
        s = self.s
        self.assertTrue(s.issue(s.key))
        self.assertTrue(s.receive(s.key, [0, 0]))
        s.paused = True
        with patch.object(session, "observation", side_effect=AssertionError):
            self.assertIsNone(s.request())
            self.checkpoint(0, 0, False)
        s.paused = False
        req = s.request()
        self.assertEqual(req.raw[:2], bytes(2))
        self.assertTrue(s.reply(req))
        self.checkpoint(1, 1, True)

    def test_reply_during_pause_or_review(self):
        for flag in ("paused", "reviewing"):
            with self.subTest(flag=flag):
                s = self.s = session.Session()
                first_six(s)
                req = deliver(s)
                setattr(s, flag, True)
                self.assertTrue(s.reply(req))
                self.checkpoint(1, 1, False)
                setattr(s, flag, False)
                self.checkpoint(1, 1, True)

    def test_cache_hit_never_reencodes_or_consumes(self):
        s = self.s
        expected = session.observation(6)
        with (patch.object(session, "observation", wraps=session.observation) as read,
              patch.object(session.sense, "encode", wraps=session.sense.encode) as encode):
            req = deliver(s)
            self.assertIsNone(s.request())
            self.assertIs(s.retry(replace(req)), req)
            self.assertTrue(s.reply(req))
            self.assertFalse(s.reply(req, accepted=False))
            self.assertFalse(s.reply(req))
            self.checkpoint(1, 1, True)
            read.assert_called_once_with(6)
            encode.assert_called_once_with(expected, [1, 0], 6)

    def test_wrong_origin_bad_bytes_and_numeric_aliases(self):
        s = self.s
        req = deliver(s)
        for key in (replace(req.key, source="other"), replace(req.key, window=0),
                    replace(req.key, tick=0), replace(req.key, epoch=False),
                    replace(req.key, window=True), replace(req.key, tick=6.0)):
            bad = replace(req, key=key)
            self.assertIsNone(s.retry(bad))
            self.assertFalse(s.reply(bad, accepted=False))
        for raw in (bytes(1)+req.raw[1:], req.raw[:-1], bytearray(req.raw)):
            bad = replace(req, raw=raw)
            self.assertIsNone(s.retry(bad))
            self.assertFalse(s.reply(bad))
        self.assertIs(s.retry(req), req)
        self.assertTrue(s.reply(req))
        self.checkpoint(1, 1, True)

    def test_equal_requests_from_concurrent_sessions_are_distinct(self):
        s = self.s
        other = session.Session()
        first_six(other)
        req, foreign = deliver(s), deliver(other)
        self.assertEqual(req.raw, foreign.raw)
        self.assertIsNone(s.retry(foreign))
        self.assertFalse(s.reply(foreign, accepted=False))
        self.assertTrue(s.reply(req))
        self.checkpoint(1, 1, True)

    def test_reset_drops_unconsumed_cue_and_held_command(self):
        s = self.s
        self.assertTrue(s.issue(s.key))
        self.assertTrue(s.receive(s.key, [1, 0]))
        s.reset()
        self.assertIsNone(s.held)
        self.assertIsNone(s.request())
        self.assertFalse(s.step())
        self.assertTrue(s.issue(s.key))
        self.assertIsNone(s.request())
        self.assertEqual(s.end, "Timeout")

    def test_reset_discards_cache_reply_and_old_equal_messages(self):
        s = self.s
        old = deliver(s)
        self.assertTrue(s.reply(old))
        s.paused = s.reviewing = True
        s.reset()
        self.assertFalse(s.step())
        self.assertIsNone(s.retry(old))
        first_six(s)
        self.assertFalse(s.issue(old.key))
        self.assertTrue(s.issue(s.key))
        self.assertFalse(s.receive(old.key, [1, 0]))
        self.assertTrue(s.receive(s.key, [1, 0]))
        req = s.request()
        self.assertEqual(req.raw, old.raw)
        self.assertIsNone(s.retry(old))
        self.assertFalse(s.reply(old, accepted=False))
        self.assertTrue(s.reply(req))
        self.checkpoint(1, 1, True)

    def test_no_reply_blocks_step_and_allows_later_reply(self):
        s = self.s
        req = deliver(s)
        self.checkpoint(1, 0, False)
        self.assertTrue(s.reply(req))
        self.checkpoint(1, 1, True)

    def test_timeout_only_at_an_active_issued_deadline(self):
        s = self.s
        key = s.key
        with patch.object(session, "observation", side_effect=AssertionError):
            self.assertIsNone(s.request())
            self.assertIsNone(s.end)
            self.assertTrue(s.issue(key))
            s.reviewing = True
            self.assertIsNone(s.request())
            self.assertIsNone(s.end)
            s.reviewing = False
            self.assertIsNone(s.request())
            self.assertFalse(s.receive(key, [1, 0]))
            self.checkpoint(0, 0, False, "Timeout")

    def test_rejection_after_sampling(self):
        s = self.s
        req = deliver(s)
        self.assertFalse(s.reply(req, accepted=False))
        self.assertFalse(s.reply(req))
        self.assertIsNone(s.retry(req))
        self.checkpoint(1, 0, False, "Rejected")
        s.takeover()
        self.assertEqual(s.end, "Rejected")

    def test_takeover_before_sampling(self):
        s = self.s
        key = s.key
        s.takeover()
        self.assertFalse(s.issue(key))
        self.assertIsNone(s.request())
        self.checkpoint(0, 0, False, "Takeover")

    def test_takeover_after_reply_before_step(self):
        s = self.s
        req = deliver(s)
        self.assertTrue(s.reply(req))
        s.takeover()
        self.assertIsNone(s.retry(req))
        self.assertFalse(s.reply(req))
        self.checkpoint(1, 1, False, "Takeover")

    def test_receipt_identity_order_and_copy(self):
        s = self.s
        key, cue = s.key, [0, 1]
        wrong = replace(key, source="other")
        self.assertFalse(s.receive(key, cue))
        self.assertFalse(s.issue(wrong))
        self.assertTrue(s.issue(key))
        self.assertFalse(s.issue(key))
        self.assertFalse(s.receive(wrong, cue))
        with self.assertRaises(ValueError):
            s.receive(key, [True, 0])
        self.assertTrue(s.receive(key, cue))
        self.assertFalse(s.receive(key, cue))
        cue.reverse()
        self.assertEqual(s.request().raw[:2], bytes((0, 1)))
        self.assertFalse(s.receive(key, cue))

    def test_all_freeze_orders_and_hand_traces(self):
        self.assertEqual(session.review(), dict(FreezeSchedules=64, AuthorityTraces=4))

    def test_hand_trace_cannot_lose_a_layer_or_change_an_equal_axis(self):
        for layer in ("Applied", "Submissions", "Id"):
            row = intent_authority.examples()["Normal"]
            if layer == "Id":
                row["Applied"][6]["Axes"]["Yaw"]["Id"] = "Normal.A.Yaw"
            else:
                row[layer] = None
            with self.assertRaises(ValueError):
                session.check_trace(row)
