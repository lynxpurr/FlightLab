"""Missing, silent and asynchronous windows in the release visibility audit."""
from copy import deepcopy
import unittest

from companion_search_visibility import contrast, exposure, joint, release


def log(back, n, visible=(), zero=()):
    return [dict(Tick=w*6, Delivered=dict(Visible=w in (0, back) or w in visible or w in zero,
                                         Azimuth=.25 if w in visible else 0),
                 Original={}, Own={}, Applied={}, Signal=[0], Pulses=[0, 0]) for w in range(n)]


class VisibilityTests(unittest.TestCase):
    def test_hidden_at_release_visible_again_later(self):
        a = log(2, 100, (91, 94, 96))
        b = log(4, 100, (94, 95))
        x, y = release(a), release(b)
        self.assertEqual(x, dict(Tick=552, Before=True, At=False, Windows=8, Visible=2, First=564, Last=576))
        self.assertTrue(y["At"])
        data = dict(A=a, B=b, Distance=[100]*601)
        self.assertEqual(joint(data, x, y), dict(Start=564, Distance=100, Both=1, One=2, Neither=3))
        self.assertIsNone(joint(data, x, release(b[:94])))
        self.assertIsNone(release(a[:92])["At"])

    def test_visible_zero_is_not_hidden_or_effective(self):
        a = log(2, 213, (191, 192, 211, 212), (194,))
        self.assertEqual(exposure(a, 190), dict(Start=1152, Windows=20, Visible=3, Nonzero=2))
        self.assertEqual(exposure(a[:211], 190)["Windows"], 19)
        self.assertEqual(exposure(a[:120], 190)["Windows"], 0)
        self.assertIsNone(exposure(a[:2], 190)["Windows"])
        a[211]["Signal"][0] = .25
        with self.assertRaisesRegex(ValueError, "unmasked"):
            exposure(a, 190)

    def test_nonzero_bearing_can_have_unchanged_pulses(self):
        full = dict(Key="full", A=log(2, 215, (192,)), B=log(4, 215), End="Boundary",
                    Frames=[[0]]*1291, Distance=[100]*1291, Heading=[5]*1291)
        full["A"][192]["Delivered"]["Azimuth"] = -.0625
        cut = deepcopy(full)
        full["A"][192]["Signal"][0] = -.0625
        x = contrast(full, cut, 190)
        self.assertEqual(x["Status"], "ControlUnchanged")
        self.assertTrue(x["SamePulses"] and x["SameGeometry"])
        self.assertEqual(x["Baseline"]["A"]["PulseWindows"], 0)
        full["A"][192]["Signal"][0] = -.063
        full["A"][192]["Pulses"][1] = 1
        x = contrast(full, cut, 190)
        self.assertFalse(x["SamePulses"])
        self.assertEqual(x["Baseline"]["A"]["PulseWindows"], 1)

    def test_no_exposure_requires_the_same_trajectory(self):
        full = dict(Key="full", A=log(2, 215, zero=(192,)), B=log(4, 215), End="Boundary",
                    Frames=[[0]]*1291, Distance=[100]*1291, Heading=[5]*1291)
        cut = deepcopy(full)
        cut["Key"] = "cut"
        self.assertEqual(contrast(full, cut, 190)["Status"], "NoBearing")
        self.assertEqual(contrast(full, cut, 390)["Status"], "Incomplete")
        cut["B"][-1]["Applied"] = dict(Roll=.1)
        with self.assertRaisesRegex(ValueError, "without bearing exposure"):
            contrast(full, cut, 190)
