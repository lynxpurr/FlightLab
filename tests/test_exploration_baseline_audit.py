"""AF-05 control reconstruction, signed timing boundaries and evidence rejection."""
from copy import deepcopy
from itertools import islice
from math import cos, sin
import unittest

from exploration_baseline_audit import cases, directions, reconstruct, termination


def fixture(pilot="Local", seed=65001, bank=.1):
    trial = dict(Heading=15, Seed=seed, Sign=1, Pilot=pilot)
    entry = dict(Trial=trial, Steps=601, End="Boundary")
    frames, decisions = [], []
    held = dict(Pitch=0, Roll=0, Yaw=0, Thrust=0, Brake=False)
    for i in range(602):
        angle = bank if i == 600 else 0
        state = dict(Tick=i, Position=dict(X=10001 if i == 601 else 0, Y=600, Z=0),
                     Velocity=dict(X=25.881905, Y=0, Z=-96.59258),
                     Attitude=dict(X=0, Y=0, Z=-sin(angle/2), W=cos(angle/2)),
                     Applied=held, End="Boundary" if i == 601 else None)
        frames.append(dict(State=state, Touch=False, Fault=False))
        if i % 6 == 0:
            if i == 600 and pilot != "Zero":
                side = (1 if seed == 65001 else -1) if pilot == "Random" else (-1 if bank > 0 else 1)
                held = dict(held, Roll=.125*side, Yaw=.25*side)
            decisions.append(dict(Window=i//6, Tick=i, Bank=angle, Command=held))
    return dict(Trial=trial, Frames=frames, Decisions=decisions), entry


class BaselineTests(unittest.TestCase):
    def test_registered_streams_and_reflection(self):
        self.assertEqual(len(list(cases())), 8)
        for seed, expected in ((65001, [1, 1, 1, 1, 1, -1, -1, 1, 1, 1]),
                               (65002, [-1, -1, -1, -1, -1, 1, 1, 1, -1, -1])):
            self.assertEqual(list(islice(directions(seed, 1), len(expected))), expected)
            self.assertEqual(list(islice(directions(seed, -1), len(expected))), [-s for s in expected])

    def test_local_bank_and_random_do_not_share_direction_input(self):
        for bank in (-.1, 0, .1):
            for kind in ("Zero", "Local", "Random"):
                run, entry = fixture(kind, bank=bank)
                _, info = reconstruct(run, entry)
                self.assertEqual(info["FirstTurn"], None if kind == "Zero" else 600)
                self.assertEqual(info["Negative"], int(kind == "Local" and bank > 0))
                self.assertEqual(info["Windows"], 101)

    def test_early_end_order(self):
        frame = fixture()[0]["Frames"][-1]
        frame["State"]["Tick"] = 14400
        self.assertEqual(termination(frame), "Boundary")
        frame["Fault"] = True
        self.assertEqual(termination(frame), "Fault")
        frame["Touch"] = True
        self.assertEqual(termination(frame), "Contact")

    def test_invalid_first_control_bank_and_applied_step(self):
        run, entry = fixture()
        altered = deepcopy(run)
        altered["Decisions"][-1]["Bank"] *= -1
        with self.assertRaisesRegex(ValueError, "local bank"):
            reconstruct(altered, entry)
        altered = deepcopy(run)
        altered["Decisions"][-1]["Command"] = dict(altered["Decisions"][-1]["Command"], Yaw=.25)
        with self.assertRaisesRegex(ValueError, "command"):
            reconstruct(altered, entry)
        run["Frames"][600]["State"]["Applied"] = run["Decisions"][-1]["Command"]
        with self.assertRaisesRegex(ValueError, "held controls"):
            reconstruct(run, entry)

    def test_unreported_terminal_wrong_trial_and_lost_last_step(self):
        run, entry = fixture()
        with self.assertRaisesRegex(ValueError, "identity"):
            reconstruct(run, dict(entry, Trial=dict(entry["Trial"], Sign=-1)))
        run["Frames"][500]["Touch"] = True
        with self.assertRaisesRegex(ValueError, "clock or end"):
            reconstruct(run, entry)
        run["Frames"].pop()
        with self.assertRaisesRegex(ValueError, "length"):
            reconstruct(run, entry)
