"""Local visibility, input counts and limits in pre-return readout comparisons."""
import unittest

from companion_early_readout import action, axis, combine, means, measure, stages, summarize

WEIGHTS = dict(Roll=[2, 0, 0, 0, 0], Yaw=[0]*5)


def log(azimuths):
    rows = []
    last = None
    for i, az in enumerate(azimuths):
        if az is not None:
            last, value = i, az
        elif last is not None and i-last <= 600:
            value = 0 if not azimuths[last] else 1 if azimuths[last] > 0 else -1
        else:
            value = 0
        p = [0]*18
        p[int(value < 0)] = round(8*abs(value))
        rows.append(dict(Tick=i*6, Delivered=dict(Visible=az is not None, Azimuth=az or 0),
                         Signal=[value]+[0]*8, Pulses=p, Applied=dict(Roll=.46*value, Yaw=.58*value)))
    return rows


class EarlyTests(unittest.TestCase):
    def test_last_visible_side_and_expiry(self):
        x = log([None, .3, -.2]+[None]*601+[.8])
        phases = [p for p, _ in stages(x)]
        self.assertEqual(phases, ["Unseen", "Visible", "Visible"]+["Search"]*600+["Expired"])
        for i in (3, 602, 603):
            before = x[i]["Signal"][0]
            x[i]["Signal"][0] += 1
            with self.assertRaisesRegex(ValueError, "last bearing"):
                list(stages(x))
            x[i]["Signal"][0] = before

    def test_zero_fill_and_early_ends_are_not_missing_or_visible(self):
        x = log([None, 0, None, None])
        row = measure(x, "Teacher", WEIGHTS)
        self.assertIsNone(row["FirstFixed"])
        self.assertEqual(row["Phases"]["Search"]["Windows"], 2)
        self.assertEqual((row["BeforeReturn"], row["Turn"], row["AfterRelease"]), (4, 0, 0))
        self.assertIsNone(means(row["Phases"]["Expired"])["L1Mean"])

    def test_seats_return_independently_and_stop_at_first_return(self):
        for r in (2, 6):
            x = log([.3]+[None]*(r-1)+[.3]+[None]*90)
            x[r]["Applied"] = None
            row = measure(x, "Teacher", WEIGHTS)
            self.assertEqual((row["BeforeReturn"], row["Turn"], row["AfterRelease"]), (r, 90, 1))
            self.assertEqual(row["FirstFixed"], 0)
            self.assertEqual(measure(x[:r+1], "Teacher", WEIGHTS)["Turn"], 1)

    def test_signed_pulses_round_to_even_and_limits_hide_changes(self):
        x, y = log([-.0625, .8])
        self.assertGreater(action(x, "Teacher", WEIGHTS)["TeacherBearingL1"], 0)
        x["Pulses"][0:2] = [1, 1]
        with self.assertRaisesRegex(ValueError, "pulses"):
            action(x, "Teacher", WEIGHTS)
        result = action(y, "Teacher", WEIGHTS)
        self.assertTrue(result["DirectLimited"])
        self.assertEqual(result["DirectBearingL1"], 0)
        with self.assertRaisesRegex(ValueError, "source"):
            action(y, "Direct", WEIGHTS)

    def test_zero_and_group_boundaries_break_sign_runs(self):
        rows = [dict(Tick=i*6, Delta=[v, 0]) for i, v in enumerate([0, 1, 1, 0, 1, -1, -1, -1])]
        self.assertEqual(axis(rows, 0), dict(Positive=3, Zero=2, Negative=3, First=6, Longest=3))
        x, y = [action(s, "Teacher", WEIGHTS) for s in log([.25, 1])]
        total = combine([summarize([x]), summarize([y, y])])
        self.assertEqual(total["Roll"]["Longest"], 2)
        self.assertAlmostEqual(means(total)["L1Mean"], (x["L1"]+2*y["L1"])/3)
