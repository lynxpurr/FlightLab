"""Synthetic CT-07 callback logs with a partial final window."""
from copy import deepcopy
import unittest

from coast_timing import CELLS, compare, percentiles, reconstruct, takeover


def episode():
    calls = []
    def poll(tick, steps, pending=False, queued=False):
        start = 100 + 10 * len(calls)
        calls.append(dict(Begin=start, End=start + 4, Tick=tick, Steps=steps, Pending=pending, InFlight=queued))

    poll(0, 0, queued=True)
    poll(0, 0, True, True)
    poll(0, 1, True)
    for i in range(1, 6):
        poll(i, 1)
    poll(6, 0, queued=True)
    poll(6, 1, True)
    return dict(Launch=1, Start=94, Finish=194, Closed=200, Tick=7, Calls=calls, Frames=[95, 107, 176],
                Windows=[dict(Tick=0, Dispatch=101, Available=116, Apply=121),
                         dict(Tick=6, Dispatch=181, Available=185, Apply=191)])


def combined():
    row = episode()
    # Callback 7 commits the sixth step at tick 6. Callback 8 sees
    # the same outstanding request and must wait, without dispatching.
    row["Calls"][7]["InFlight"] = True
    row["Calls"][8]["Pending"] = True
    row["Windows"][1]["Dispatch"] = 173
    row["PendingDispatch"] = None
    return row


class TimingTests(unittest.TestCase):
    def test_commit_dispatch_with_a_wait_and_a_partial_last_window(self):
        row = combined()
        counts, ms, wall = reconstruct(row, 1000, True)
        self.assertEqual(counts, dict(dispatch=1, combined=1, wait=2, commit=7))
        self.assertEqual(wall, .1)
        self.assertEqual(ms["to_ready"], [15, 12])
        self.assertEqual(ms["to_apply"], [20, 18])
        self.assertEqual(ms["ready_to_apply"], [5, 6])
        with self.assertRaises(ValueError):
            reconstruct(row, 1000)
        with self.assertRaises(ValueError):
            reconstruct(episode(), 1000, True)

    def test_no_dispatch_on_terminal_sixth_step(self):
        row = combined()
        row.update(Tick=6, Finish=174, Frames=[95, 107], Calls=row["Calls"][:8], Windows=row["Windows"][:1])
        with self.assertRaises(ValueError):
            reconstruct(row, 1000, True)
        row["Calls"][-1]["InFlight"] = False
        self.assertEqual(reconstruct(row, 1000, True)[0], dict(dispatch=1, wait=1, commit=6))
        with self.assertRaises(ValueError):
            reconstruct(dict(row, PendingDispatch=173), 1000, True)

    def test_no_wait_when_next_action_ready_and_no_early_apply(self):
        good = combined()
        del good["Calls"][8]
        self.assertEqual(reconstruct(good, 1000, True)[0]["wait"], 1)
        for change in (dict(Dispatch=175), dict(Dispatch=169), dict(Apply=174), dict(Available=192)):
            row = deepcopy(good)
            row["Windows"][1].update(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                reconstruct(row, 1000, True)

    def test_commit_dispatch_canceled_on_takeover(self):
        row = dict(combined(), Tick=12, Finish=0, Key=270, Confirmed=281, Closed=299,
                   Frames=[95, 107, 176, 274], PendingDispatch=243)
        for tick in range(7, 12):
            begin = 200 + (tick - 7)*10
            row["Calls"].append(dict(Begin=begin, End=begin+4, Steps=1, Tick=tick, Pending=False, InFlight=tick == 11))
        self.assertTrue(takeover(row, 1000, True))
        row["Calls"].append(dict(Begin=250, End=254, Steps=0, Tick=12, Pending=True, InFlight=True))
        self.assertTrue(takeover(row, 1000, True))
        for invalid in (None, 239, 250):
            with self.assertRaises(ValueError):
                takeover(dict(row, PendingDispatch=invalid), 1000, True)

    def test_comparison_requires_matched_settings_and_commands(self):
        cells = {key: (("state", "world", "score", "protocol"), .83) for key in CELLS}
        old = ("CT-07/baseline-v1", "A", cells)
        tag = "CT-07/after-commit-v1"
        with self.assertRaises(ValueError):
            compare(old, old)
        with self.assertRaises(ValueError):
            compare(old, (tag, "B", cells))
        changed = cells.copy()
        changed[sorted(CELLS)[0]] = (("state", "world", "score", "wrong"), .99)
        with self.assertRaises(ValueError):
            compare(old, (tag, "A", changed))

    def test_extra_wait_and_partial_window(self):
        counts, ms, wall = reconstruct(episode(), 1000)
        self.assertEqual(counts, dict(dispatch=2, wait=1, commit=7))
        self.assertEqual(wall, .1)
        self.assertEqual(ms["frame"], [12, 69])
        self.assertEqual(ms["to_ready"], [15, 4])
        self.assertEqual(ms["to_apply"], [20, 10])
        self.assertEqual(ms["ready_to_apply"], [5, 6])
        self.assertEqual(percentiles(range(100, 0, -1)), [100, 50, 95, 99, 100])

    def test_takeover_with_and_without_an_outstanding_request(self):
        row = dict(episode(), Tick=12, Finish=0, Key=270, Confirmed=281, Closed=299, Frames=[95, 107, 176, 274])
        for tick in range(7, 12):
            begin = 200 + (tick - 7)*10
            row["Calls"].append(dict(Begin=begin, End=begin+4, Steps=1, Tick=tick, Pending=False, InFlight=False))
        self.assertFalse(takeover(row, 1000))
        row["Calls"].append(dict(Begin=250, End=254, Steps=0, Tick=12, Pending=False, InFlight=True))
        self.assertTrue(takeover(row, 1000))
        for field, value in (("Key", 253), ("Confirmed", 273), ("Frames", [95, 107, 176])):
            with self.subTest(field=field), self.assertRaises(ValueError):
                takeover(dict(row, **{field: value}), 1000)
        row["Calls"][-1]["Pending"] = True
        with self.assertRaises(ValueError):
            takeover(row, 1000)

    def test_reject_reordered_changed_or_reused_actions(self):
        good = episode()
        for group, index, fields in (("Windows", 0, dict(Available=130)), ("Windows", 1, dict(Apply=188)),
                                     ("Windows", 1, dict(Dispatch=179)), ("Windows", 1, dict(Tick=0)),
                                     ("Calls", 1, dict(InFlight=False)), ("Calls", 1, dict(Pending=False)),
                                     ("Calls", 3, dict(Steps=2)), ("Calls", 4, dict(Tick=1)),
                                     ("Calls", 0, dict(Steps=1)), ("Calls", 9, dict(End=200))):
            row = deepcopy(good)
            row[group][index].update(fields)
            with self.subTest(group=group, fields=fields), self.assertRaises(ValueError):
                reconstruct(row, 1000)
        for field, value in (("Windows", good["Windows"][:1]), ("Frames", [95, 95]), ("Frames", [95, 102]),
                             ("Finish", 190), ("Start", 101), ("Tick", 8)):
            with self.subTest(field=field), self.assertRaises(ValueError):
                reconstruct(dict(good, **{field: value}), 1000)


if __name__ == "__main__":
    unittest.main()
