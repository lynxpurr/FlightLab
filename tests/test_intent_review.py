"""Synthetic counterexamples for the FLY-007 review. No candidate or layout."""
from copy import deepcopy
from fractions import Fraction
from itertools import product
import unittest

from intent_design import read_design
from intent_effect import analyze_scheduled
from intent_schedule import Schedule
import intent_authority as authority


class AuthorityTests(unittest.TestCase):
    def setUp(self):
        self.rows = authority.examples()

    def test_change_of_id_is_distinct_from_change_of_value(self):
        for case, count in (("Normal", 6), ("Takeover", 2)):
            row = self.rows[case]
            result = authority.check(row)
            self.assertEqual(result["Accepted"], {"A": True, "B": True})
            self.assertEqual(result["BSteps"], dict(Roll=count, Yaw=count, Pitch=count, Thrust=count))
            for axis in ("Roll", "Yaw", "Pitch", "Thrust"):
                a, b = [step["Axes"][axis] for step in row["Applied"][5:7]]
                self.assertNotEqual(a["Id"], b["Id"])
                self.assertEqual(a["Value"] == b["Value"], axis in ("Yaw", "Thrust"))
                self.assertEqual(b["Source"], "Pilot" if axis in ("Roll", "Yaw") else "Assist")

    def test_takeover_at_six_and_rejection_have_different_submission_evidence(self):
        for case, expected in (("Boundary", {"A": True}), ("Rejected", {"A": True, "B": False})):
            row = self.rows[case]
            self.assertEqual(len(row["Applied"]), 6)
            self.assertEqual(len(row["Windows"]), len(expected))
            result = authority.check(row)
            self.assertEqual(result["Accepted"], expected)
            self.assertEqual(result["BSteps"], dict.fromkeys(("Roll", "Yaw", "Pitch", "Thrust"), 0))

    def test_same_values_cannot_mask_an_old_command_or_unauthorized_axis(self):
        for axis in ("Pitch", "Roll", "Yaw", "Thrust"):
            for field, value in (("Id", f"Normal.A.{axis}"), ("Id", f"Takeover.B.{axis}"),
                                 ("Source", "Pilot" if axis in ("Pitch", "Thrust") else "Assist")):
                row = deepcopy(self.rows["Normal"])
                row["Applied"][6]["Axes"][axis][field] = value
                with self.assertRaisesRegex(ValueError, f"Normal.*7.*{axis}"):
                    authority.check(row)

    def test_a_shared_wrong_owner_in_all_layers_is_not_self_certifying(self):
        for axis in ("Roll", "Yaw", "Pitch", "Thrust"):
            row = deepcopy(self.rows["Normal"])
            wrong = "Assist" if axis in ("Roll", "Yaw") else "Pilot"
            for item in [row["Windows"][1], row["Submissions"][1], *row["Applied"][6:]]:
                item["Axes"][axis]["Source"] = wrong
            with self.assertRaises(ValueError):
                authority.check(row)

    def test_no_continuation_past_takeover_or_rejection(self):
        for case in ("Boundary", "Takeover", "Rejected"):
            row = self.rows[case]
            row["Applied"].append(deepcopy(self.rows["Normal"]["Applied"][row["EndStep"]]))
            with self.assertRaises(ValueError):
                authority.check(row)

    def test_wrong_order_clock_omission_or_extra_fields(self):
        for mutate in (lambda r: r["Windows"].reverse(),
                       lambda r: r["Windows"][1].update(Sampled=7),
                       lambda r: r["Windows"][1].update(Ready=5),
                       lambda r: r["Windows"][0].update(Target="Tower"),
                       lambda r: r["Submissions"][1].update(Tick=6.0),
                       lambda r: r["Submissions"][1].update(Accepted=1),
                       lambda r: r["Submissions"][1].update(Accepted=False),
                       lambda r: r["Submissions"].pop(),
                       lambda r: r["Applied"].pop(5),
                       lambda r: r["Applied"][6].update(Step=6),
                       lambda r: r["Applied"][2]["Axes"].pop("Yaw"),
                       lambda r: r["Applied"][5]["Axes"]["Roll"].update(Value=-.25),
                       lambda r: r["Applied"][7]["Axes"]["Thrust"].update(Value=False),
                       lambda r: r["Applied"][1]["Axes"].update(Brake=True)):
            row = deepcopy(self.rows["Normal"])
            mutate(row)
            with self.assertRaises(ValueError):
                authority.check(row)

    def test_missing_whole_layers_do_not_support_attribution(self):
        for missing in (("Applied",), ("Submissions",), ("Submissions", "Applied")):
            row = deepcopy(self.rows["Normal"])
            for field in missing:
                row[field] = None
            result = authority.check(row)
            self.assertIsNone(result["BSteps"])
            self.assertEqual(result["Accepted"], None if "Submissions" in missing else {"A": True, "B": True})
        row = dict(self.rows["Normal"], Submissions=None)
        row["Applied"][0]["Axes"]["Yaw"]["Source"] = "Assist"
        with self.assertRaises(ValueError):
            authority.check(row)


class ContrastReviewTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.plan = Schedule(read_design())

    def scores(self, split, rule, control, positive=True):
        # Fill binary outcomes directly. The source slot, not the effect summary, identifies swaps.
        batch = self.plan.template(split, rule, control, "Success")
        for row in batch["Rows"]:
            changed = row["Source"] != row["Slot"]
            row["Hit"] = positive != changed
        return batch

    def test_full_plan_contrast_limits_if_unchanged_pairs_reproduce(self):
        for split, rule, control, positive in product(("Dev", "Holdout"), ("ATower", "AArch"),
                                                       ("Shuffle", "Silent"), (True, False)):
            batch = self.scores(split, rule, control, positive)
            result = analyze_scheduled(self.plan, batch)
            n = 48 if split == "Dev" else 72
            limit = Fraction(1, 2) if control == "Shuffle" else Fraction(1)
            self.assertEqual(result["Pairs"]["Planned"], n)
            self.assertEqual(result["Pairs"]["Changed"], n*limit)
            self.assertEqual(result["Effect"]["Mean"], str(limit if positive else -limit))
            self.assertEqual(result["Effect"]["Variance"], "0")
            self.assertEqual(result["ByDelivery"]["Unchanged"]["NormalOnly"], 0)
            self.assertEqual(result["ByDelivery"]["Unchanged"]["ControlOnly"], 0)

    def test_not_an_unconditional_bound_or_an_imputation_rule(self):
        batch = self.scores("Dev", "ATower", "Shuffle")
        unchanged = next(r for r in batch["Rows"]
                         if r["Slot"]["Mode"] == "Shuffle" and r["Source"] == r["Slot"])
        unchanged["Hit"] = False
        mismatch = analyze_scheduled(self.plan, batch)
        self.assertEqual(mismatch["ByDelivery"]["Unchanged"]["NormalOnly"], 1)
        self.assertEqual(mismatch["Effect"]["Mean"], "25/48")
        unchanged["Hit"] = None
        incomplete = analyze_scheduled(self.plan, batch)
        self.assertEqual(incomplete["Pairs"]["Planned"], 48)
        self.assertIsNone(incomplete["Effect"])
        self.assertEqual(incomplete["Bounds"], ["1/2", "25/48"])


if __name__ == "__main__":
    unittest.main()
