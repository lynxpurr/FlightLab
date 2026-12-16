"""Synthetic CT-07 callback logs with a partial final window."""
from copy import deepcopy
import unittest

from coast_timing import percentiles, reconstruct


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
    return dict(Launch=1, Start=94, Finish=194, Closed=200, Tick=7, Calls=calls, Frames=[95, 107, 172],
                Windows=[dict(Tick=0, Dispatch=101, Available=116, Apply=121),
                         dict(Tick=6, Dispatch=181, Available=185, Apply=191)])


class TimingTests(unittest.TestCase):
    def test_extra_wait_and_partial_window(self):
        counts, ms, wall = reconstruct(episode(), 1000)
        self.assertEqual(counts, dict(dispatch=2, wait=1, commit=7))
        self.assertEqual(wall, .1)
        self.assertEqual(ms["frame"], [12, 65])
        self.assertEqual(ms["to_ready"], [15, 4])
        self.assertEqual(ms["to_apply"], [20, 10])
        self.assertEqual(ms["ready_to_apply"], [5, 6])
        self.assertEqual(percentiles(range(100, 0, -1)), [100, 50, 95, 99, 100])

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
        for field, value in (("Windows", good["Windows"][:1]), ("Frames", [95, 95]),
                             ("Finish", 190), ("Start", 101), ("Tick", 8)):
            with self.subTest(field=field), self.assertRaises(ValueError):
                reconstruct(dict(good, **{field: value}), 1000)


if __name__ == "__main__":
    unittest.main()
