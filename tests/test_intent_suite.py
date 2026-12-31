"""Cross-report checks that do not depend on individual file validators."""
from copy import deepcopy
import json
import unittest

from intent_suite import build, check, cross_check


class SuiteTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = build()
        cls.data = {name: json.loads(raw) for name, raw in cls.raw.items()}

    def test_one_check_covers_all_windows_and_events(self):
        self.assertEqual(check(self.raw), dict(Static=12, Traces=4, Cases=56, Samples=112, Timing=2352,
                                               ZoneScores=43904))

    def test_all_four_files_are_required_and_timing_binds_the_exact_source(self):
        for missing in self.raw:
            with self.assertRaises(ValueError):
                check({key: val for key, val in self.raw.items() if key != missing})
        with self.assertRaises(ValueError):
            check(dict(self.raw, matrix=self.raw["matrix"]+b" "))

    def test_original_target_and_received_bits_are_checked_separately(self):
        for mutate in (
            lambda d: d["choice"]["Static"][0]["Result"].update(Target="Arch"),
            lambda d: d["matrix"]["Cases"][4]["Result"].update(Target="Arch"),
            lambda d: d["matrix"]["Cases"][4]["Result"]["SampleSHA256"].reverse(),
            lambda d: d["matrix"]["Cases"][4]["Record"]["Log"][4].update(Cue=[1, 0]),
            lambda d: d["matrix"]["Cases"][8]["Result"].update(Success=None),
            lambda d: d["matrix"]["Cases"][12]["Result"].update(Success=False),
        ):
            data = deepcopy(self.data)
            mutate(data)
            with self.subTest(change=mutate), self.assertRaises(ValueError):
                cross_check(data)

    def test_observations_are_shared_across_rules_and_cues(self):
        for key in ("Cue", "Self"):
            data = deepcopy(self.data)
            obs = data["choice"]["Static"][6]["Frame"]
            obs[key] = [0, 1] if key == "Cue" else {"Bank": 1}
            with self.assertRaises(ValueError):
                cross_check(data)

    def test_rederive_the_event_instead_of_trusting_an_attached_result(self):
        for mutate in (
            lambda d: d["zones"]["Examples"][0]["Input"]["Distances"][12].update(Tower2=26),
            lambda d: d["zones"]["Examples"][1]["Event"]["Steps"][6].update(Zone="Tower"),
            lambda d: d["choice"]["Events"][2]["Result"].update(First="Tower"),
            lambda d: d["matrix"]["Cases"][0]["Record"]["Outcome"]["Steps"][12].update(Arrived=True),
            lambda d: d["zones"].update(ChoiceVersionSHA256="wrong"),
        ):
            data = deepcopy(self.data)
            mutate(data)
            with self.subTest(change=mutate), self.assertRaises(ValueError):
                cross_check(data)
