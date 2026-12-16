"""Synthetic release boundaries and corrupted MA-04 observer reports."""
import unittest

from companion_release_audit import boundary, check_probe, observe


def seat(stop):
    pilot = dict(Pitch=0, Thrust=0, Brake=False, Roll=.25, Yaw=.1)
    before = dict(Tick=546, Steps=6, Visible=False, Overridden=True, Pilot=pilot, Applied=pilot | dict(Yaw=-1))
    at = dict(Tick=552, Steps=stop - 552, Visible=False, Overridden=False, Pilot=pilot, Applied=pilot)
    return dict(Returned=12, Due=552, Released=552 if stop > 552 else None, OverrideSteps=540,
                Before=before, AtDue=at if stop > 552 else None)


class ReleaseTests(unittest.TestCase):
    def test_exact_stop_and_one_step_tail(self):
        boundary(seat(552), {0, 12}, 552, True)
        boundary(seat(553), {0, 12}, 553, True)
        for change in (dict(Released=553), dict(OverrideSteps=541), dict(AtDue=None), dict(Due=546)):
            with self.assertRaises(ValueError):
                boundary(seat(553) | change, {0, 12}, 553, True)

    def test_release_command_must_be_current(self):
        data = seat(556)
        sample = data["AtDue"]
        sample["Applied"] = sample["Pilot"] | dict(Yaw=-1)
        with self.assertRaisesRegex(ValueError, "pilot not restored"):
            boundary(data, {0, 12}, 556, True)

    def test_later_seat_clock_and_contact_veto(self):
        spans = {k: [dict(Start=564, Last=1164, Intervals=600)] for k in ("InBand", "Aligned", "Joint")}
        extent = dict(AtStart=True, FirstEnter=564, FirstExit=1165, ToEnd=False)
        post = dict(From=564, Windows=100, VisibleA=1, VisibleB=0, Mutual=0, Neither=99, Spans=spans,
                    Heading=extent, Distance=extent, Joint=extent,
                    Score=dict(Start=564, Confirmed=1164, LongestStart=564, LongestSteps=600, Sustained=False))
        row = dict(A=dict(Due=552), B=dict(Due=564), Post=post,
                   Flight=dict(Steps=1165, End="Contact", Events=dict(Reunion=dict(Confirmed=246))))
        bits = dict(A={552, 564, 1164}, B={1164})
        observe(row, bits)
        with self.assertRaisesRegex(ValueError, "visibility"):
            observe(row | dict(Post=post | dict(From=552)), bits)
        post["Score"]["Sustained"] = True
        with self.assertRaisesRegex(ValueError, "maintenance"):
            observe(row, bits)

    def test_mask_without_a_visible_marker_is_a_null_effect(self):
        base = dict(Key="ref", Basis=dict(Pilot="Teacher", Assist="LastSide"), Release="Both",
                    Flight=dict(Steps=7200, End="Complete"), A=seat(558), B=seat(558))
        detail = dict(Returned=12, MaskFrom=None, FirstMarkerDifference=None, FirstPulseDifference=None,
                      FirstPilotDifference=None, FirstAppliedDifference=None, ChangedPilotWindows=0, ChangedAppliedWindows=0)
        log = dict(Visible=[0, 12], Marker=[], Pulse=[], Pilot=[], Applied=[])
        c = dict(Key="ref-Mask-AOnly-90", Mode="Opposite", Mask="AOnly", Steps=7200, End="Complete", CommonFrames=7201,
                 FirstFrameDifference=None, SameFlight=True, A=detail | dict(MaskFrom=552), B=detail)
        probe = dict(DelayWindows=90, Contrast=c, A=log, B=log, **base["Basis"])
        bits = dict(A={0, 12}, B={0, 12})
        check_probe(probe, base, bits)
        with self.assertRaisesRegex(ValueError, "marker difference"):
            check_probe(probe, base, dict(A={0, 12, 552}, B={0, 12}))
        with self.assertRaisesRegex(ValueError, "cutoff"):
            check_probe(probe | dict(A=log | dict(Visible=[0, 12, 552])), base, bits)
