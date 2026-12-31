"""Timing and attribution counterexamples for gaps after a search readout swap."""
import unittest

from companion_search_gaps_audit import changes
from companion_search_readout_audit import verify_seat


def result(full, gap):
    def score(margin):
        return dict(Terminal=dict(Pass=margin is not None and margin >= 0, Margin=margin))
    return dict(Pilot="Direct", Mode="Both", Delay=190, Layout="H04", Full=score(full), Gap=score(gap),
                DeltaMargin=None if gap is None else gap-full)


def log(back):
    rows = []
    for i in range(back+211):
        # An initially visible zero sets the search side and the turn to zero.
        # Hold the visible marker fixed after return, except at the last gap window.
        visible = i == 0 or i >= back and i != back+209
        marker = dict(Visible=visible, Azimuth=.5 if visible and i else 0, Elevation=0, Range=0)
        own = dict(Bank=0, BodyRate=dict(X=0, Y=0, Z=0), Height=600, Airspeed=100,
                   Climb=0, Throttle=.12810223)
        value = .5 if back <= i < back+190 or i == back+210 else 0
        signal = [value, 0, 0, 0, 0, int(visible), 0, 0, 0]
        pulses = [int(value*8)]+[0]*9+[8*int(visible)]+[0]*7
        active = i >= back+90 and value
        lateral = dict(Roll=.23 if active else 0, Yaw=.29 if active else 0)
        applied = dict(**lateral, Pitch=0, Thrust=0, Brake=False)
        rows.append(dict(Tick=6*i, Original=marker, Delivered=marker, Own=own, Signal=signal,
                         Pulses=pulses, Lateral=lateral, Raw=applied, Applied=applied))
    return rows


class SearchGapTests(unittest.TestCase):
    def test_two_local_deadlines_mask_only_the_bearing_and_do_not_wait_for_visibility(self):
        for seat, back in (("A", 2), ("B", 5)):
            rows = log(back)
            frames = [[0, 600, 0, 0, 0, 600, 0, 0]]*(6*len(rows)+1)
            weights = dict(Roll=[0]*5, Yaw=[0]*5)
            self.assertEqual(verify_seat(rows, frames, seat, "Teacher", weights, 190), back-1)
            for delay in (189, 191, 390, None):
                with self.assertRaisesRegex(ValueError, "encoded channels"):
                    verify_seat(rows, frames, seat, "Teacher", weights, delay)
            rows[back+210]["Signal"][0] = 0
            with self.assertRaisesRegex(ValueError, "encoded channels"):
                verify_seat(rows, frames, seat, "Teacher", weights, 190)

    def test_gap_qualifies_while_its_cost_increases(self):
        delta = changes(result(2, -1), result(10, 5))
        self.assertEqual((delta["Full"], delta["Gap"], delta["DeltaMargin"]), (8, 6, -2))
        self.assertEqual(delta["GapStatus"], "Gained")
        self.assertIsNone(changes(result(2, -1), result(10, None))["DeltaMargin"])

    def test_positive_gap_gain_can_shrink_and_both_flights_still_fail(self):
        delta = changes(result(-10, -5), result(-8, -4))
        self.assertEqual(delta["DeltaMargin"], -1)
        self.assertEqual((delta["FullStatus"], delta["GapStatus"]), ("Neither", "Neither"))

    def test_pilot_layout_delay_and_mode_must_match(self):
        original = result(2, 1)
        for key, wrong in (("Pilot", "Teacher"), ("Layout", "H04Mirror"), ("Delay", 390), ("Mode", "Body")):
            with self.assertRaisesRegex(ValueError, "different gap conditions"):
                changes(original, dict(original, **{key: wrong}))
        with self.assertRaisesRegex(ValueError, "paired margins"):
            changes(original, dict(original, DeltaMargin=1))
