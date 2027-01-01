"""Counterexamples for local MA-04 turn timing and observer-only statistics."""
import unittest

from companion_turn_audit import check_post, check_probe, check_seat, visibility


def flight():
    score = dict(Start=127, Confirmed=727, LongestStart=127, LongestSteps=600, Sustained=True)
    return dict(Case=dict(Key="trial", Seats="AOnly", Mode="Opposite"),
                Flight=dict(Steps=730, End="Complete", Events=dict(Reunion=dict(Confirmed=126)),
                            AfterReunion=score),
                Post=dict(Key="trial", From=126, Frames=605, End="Complete", LongestSteps=600,
                          Joint=601, InBand=601, Aligned=601))


def spans():
    return {k: [dict(Start=127, Last=727, Intervals=600)] for k in ("Joint", "InBand", "Aligned")}


class TurnAuditTests(unittest.TestCase):
    def test_partial_return_changes_command_on_next_step(self):
        row = flight()
        row["A"] = dict(FirstBearing=12, ReturnBearing=-5, Reacquired=726, LostAgain=None, Trigger=726,
                        ActiveSteps=4, FirstActionChange=727)
        row["Flight"].update(End="Contact", Partial=dict(A=dict(Applied=dict(Roll=0, Yaw=-1))))
        action = dict(Tick=726, Steps=4, Visible=True, Direction=-1, BeforeRoll=0, BeforeYaw=0, Roll=0, Yaw=-1)
        self.assertEqual(727, check_seat(row, "A", {12, 726}, [action]))
        for change in (dict(Tick=727), dict(Steps=6), dict(Direction=1, Yaw=1), dict(Roll=0.5)):
            with self.assertRaises(ValueError):
                check_seat(row, "A", {12, 726}, [action | change])
        row["Case"]["Seats"] = "BOnly"
        with self.assertRaisesRegex(ValueError, "trigger"):
            check_seat(row, "A", {12, 726}, [action])

    def test_one_clock_despite_repeated_returns(self):
        row = flight()
        row["Flight"]["Steps"] = 558
        row["A"] = dict(FirstBearing=-10, ReturnBearing=10, Reacquired=12, LostAgain=18, Trigger=12,
                        ActiveSteps=546, FirstActionChange=19)
        seen = {0, 12, 36}
        actions = [dict(Tick=t, Steps=6, Direction=int(t < 552), Visible=t in seen,
                        BeforeYaw=1 if t == 12 else 0, BeforeRoll=0, Roll=0, Yaw=int(t < 552))
                   for t in range(12, 558, 6)]
        self.assertEqual(19, check_seat(row, "A", seen, actions))
        actions[-1].update(Yaw=1, Direction=1)
        with self.assertRaisesRegex(ValueError, "action"):
            check_seat(row, "A", seen, actions)

    def test_mask_distinguishes_underlying_and_applied_controls(self):
        base = dict(Flight=dict(Steps=7200, End="Complete"), A=dict(Reacquired=36), B=dict(Reacquired=54))
        left = dict(Returned=36, MaskFrom=42, FirstMarkerDifference=42, FirstPulseDifference=42,
                    FirstPilotDifference=43, ChangedPilotWindows=1, FirstAppliedDifference=None, ChangedAppliedWindows=0)
        right = dict(Returned=54, MaskFrom=None, FirstMarkerDifference=None, FirstPulseDifference=None,
                     FirstPilotDifference=None, ChangedPilotWindows=0, FirstAppliedDifference=None, ChangedAppliedWindows=0)
        probe = dict(A=left, B=right, Mode="Opposite", Mask="AOnly", FirstFrameDifference=None,
                     SameFlight=True, CommonFrames=7201, Steps=7200, End="Complete")
        check_probe(probe, base)
        for change in (dict(Mask="BOnly"), dict(Mode="Off"), dict(A=left | dict(MaskFrom=36)),
                       dict(A=left | dict(FirstPulseDifference=48)), dict(B=right | dict(FirstMarkerDifference=60)),
                       dict(FirstFrameDifference=43), dict(A=left | dict(ChangedAppliedWindows=1))):
            with self.assertRaises(ValueError):
                check_probe(probe | change, base)

    def test_joint_must_be_intersection(self):
        row, log = flight(), spans()
        check_post(row, log)
        log["InBand"][0].update(Start=128, Last=728)
        with self.assertRaisesRegex(ValueError, "intersection"):
            check_post(row, log)

    def test_gap_and_veto(self):
        row, log = flight(), spans()
        row["Flight"]["End"] = row["Post"]["End"] = "Contact"
        with self.assertRaisesRegex(ValueError, "intervals"):
            check_post(row, log)
        row["Flight"]["AfterReunion"]["Sustained"] = False
        check_post(row, log)
        for runs in log.values():
            runs[0].update(Last=726, Intervals=599)
            runs.append(dict(Start=728, Last=728, Intervals=0))
        with self.assertRaisesRegex(ValueError, "intervals"):
            check_post(row, log)

    def test_visibility_uses_sample_onsets_and_excludes_confirmation(self):
        row, log = flight(), spans()
        seen = {"A": {126, 132, 138, 726}, "B": {132, 144, 726}}
        self.assertEqual(visibility(row, log, seen), dict(success=1, to_end=0, mutual=2, one=2, neither=96))
        row["Flight"]["AfterReunion"].update(Start=126, Confirmed=726)
        log["Joint"][0].update(Start=126, Last=730, Intervals=604)
        self.assertEqual(visibility(row, log, seen), dict(success=1, to_end=1, mutual=1, one=3, neither=96))
