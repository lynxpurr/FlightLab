"""Independent name and mirror counterexamples from §12.4.14."""
from copy import deepcopy
import unittest

from intent_design import parse, read_design, validate
import intent_identity as identity


class IdentityTests(unittest.TestCase):
    def setUp(self):
        self.plan = parse(read_design())
        self.current, self.history = identity.symbols()

    def audit(self):
        return identity.audit(self.plan, self.current, self.history)

    def test_seen_group_survives_renaming_and_reordering(self):
        self.assertEqual(self.audit(), ["G3"])
        self.plan["Groups"][2]["Mirror"] = "renamed"
        self.plan["Splits"]["Dev"] = ["h", "g", "renamed", "e"]
        self.plan["Groups"].reverse()
        self.current["renamed"] = self.current.pop("f")
        self.assertEqual(self.audit(), ["G3"])

    def test_history_follows_a_group_moved_under_an_alias(self):
        self.plan["PreviouslySeen"] = ["old"]
        self.history["old"] = self.history.pop("f")
        self.plan["Splits"]["Dev"] = ["i", "j", "g", "h"]
        self.plan["Splits"]["Holdout"] = ["e", "f", "k", "l", "m", "n"]
        validate(self.plan)  # Names alone leave the alias undetected.
        with self.assertRaisesRegex(ValueError, "G3.*Holdout"):
            self.audit()

    def test_seen_mirror_marks_whole_group_even_if_names_disagree(self):
        self.plan["PreviouslySeen"].append("past")
        for name in "abcdefghijklmn":
            self.history["past"] = self.current[name]
            with self.subTest(name=name):
                if name in "efgh":
                    self.assertEqual(self.audit(), ["G3"] if name in "ef" else ["G3", "G4"])
                else:
                    with self.assertRaisesRegex(ValueError, "Train|Holdout"):
                        self.audit()

    def test_duplicate_identity_rejected_within_development_too(self):
        self.current["g"], self.current["h"] = self.current["f"], self.current["e"]
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.audit()

    def test_missing_or_extra_directions_and_history(self):
        for evidence in (self.current, self.history):
            key = next(iter(evidence))
            saved = evidence.pop(key)
            with self.assertRaises(ValueError):
                self.audit()
            evidence[key] = saved
            evidence["extra"] = saved
            with self.assertRaises(ValueError):
                self.audit()
            del evidence["extra"]

    def test_erased_history_is_not_an_empty_match(self):
        self.plan["PreviouslySeen"] = []
        self.history = {}
        with self.assertRaises(ValueError):
            self.audit()

    def test_declared_unrelated_history_does_not_create_a_hit(self):
        self.plan["PreviouslySeen"] = ["past"]
        self.history = {"past": ("99", "98")}
        self.assertEqual(self.audit(), [])

    def test_one_sided_identity_collision_and_bad_pair(self):
        baseline = deepcopy(self.current)
        for pair in ((self.current["a"][0], "fresh"), ("x", "x"), ("x", 2), ("x",), "xy", None):
            self.current = baseline.copy()
            self.current["m"] = pair
            if type(pair) is tuple:
                self.current["n"] = pair[::-1]
            with self.subTest(pair=pair), self.assertRaises(ValueError):
                self.audit()
        self.current = baseline.copy()
        self.current["b"] = self.current["a"]
        with self.assertRaises(ValueError):
            self.audit()

    def test_old_label_with_new_identity_and_conflicting_old_mirrors(self):
        self.history["f"] = ("new", "other")
        with self.assertRaises(ValueError):
            self.audit()
        self.plan["PreviouslySeen"] = ["old", "older"]
        self.history = {"old": ("same", "one"), "older": ("same", "two")}
        with self.assertRaises(ValueError):
            self.audit()

    def test_all_hand_probes_leave_original_files_unchanged(self):
        before = read_design()
        self.assertEqual(identity.review(), dict(SeenDev=["G3"], Blocked=10, AllowedDev=4, Duplicates=42))
        self.assertEqual(read_design(), before)
