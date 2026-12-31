"""Hand checks for the synthetic two-position cue plan in §12.4.5."""
from collections import Counter
from copy import deepcopy
from itertools import product
import json
import unittest

from exploration_drive_audit import canonical
from intent_design import parse, read_design
import intent_effect as effect
import intent_schedule as schedule


class ScheduleTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = read_design()
        cls.rows = schedule.schedule(cls.raw)

    def test_all_evaluation_slots_and_both_positions(self):
        self.assertEqual(len(self.rows), 840)
        counts = Counter()
        swaps = Counter()
        for row in self.rows:
            s = row["Slot"]
            mode = s["Mode"]
            counts[mode] += 1
            if mode in ("Silent", "Free"):
                self.assertIsNone(row["Source"])
                self.assertEqual(row["Delivered"], [0, 0])
                continue
            if mode == "Normal":
                self.assertEqual(row["Source"], s)
            if row["Source"] != s:
                self.assertEqual(mode, "Shuffle")
                swaps[s["Group"], s["Rule"], s["Fit"], s["Cell"]] += 1
        self.assertEqual(counts, dict(Normal=240, Shuffle=240, Silent=240, Free=120))
        self.assertEqual(len(swaps), 120)
        self.assertEqual(set(swaps.values()), {1})
        self.assertEqual(Counter(k[3] for k in swaps), dict(AL=30, AR=30, BL=30, BR=30))

    def test_hand_checked_sources_and_cues_across_mirrors_and_groups(self):
        for row in self.rows:
            s = row["Slot"]
            if s["Mode"] != "Shuffle":
                continue
            donor = {"e": "L", "f": "R", "g": "R", "h": "L", "i": "L",
                     "j": "R", "k": "R", "l": "L", "m": "L", "n": "R"}[s["View"]]
            cue, side = s["Cell"]
            if donor == side:
                cue = {"A": "B", "B": "A"}[cue]
            self.assertEqual(row["Source"], dict(s, Cell=cue+side))
            self.assertEqual(row["Delivered"], [1, 0] if cue == "A" else [0, 1])

    def test_all_480_same_value_wrong_sources_rejected(self):
        bad = 0
        for row in self.rows:
            source = row["Source"]
            if source is not None:
                # Same cue from another fit in the same rule and position.
                fit = source["Fit"]
                other = dict(source, Fit=fit + (1 if fit % 100 < 3 else -2))
                with self.assertRaisesRegex(ValueError, "source"):
                    schedule.check_delivery(dict(row, Source=other), row)
                bad += 1
        self.assertEqual(bad, 480)

    def test_reference_detects_complementing_the_wrong_member(self):
        plan = parse(self.raw)
        rows = deepcopy(self.rows)
        # Invert the exchange in both views. Even per-cell change counts survive.
        for row in rows:
            s = row["Slot"]
            if s["Mode"] == "Shuffle" and s["Group"] == "G5":
                src = row["Source"]
                src["Cell"] = ("B" if src["Cell"][0] == "A" else "A")+s["Cell"][1]
                row["Delivered"].reverse()
        with self.assertRaises(ValueError):
            schedule.audit(plan, rows)

    def test_audit_requires_exact_slot_set_and_pinned_design(self):
        plan = parse(self.raw)
        schedule.audit(plan, list(reversed(self.rows)))
        for invalid in (self.rows[:-1], self.rows+[self.rows[-1]],
                        self.rows[1:]+[self.rows[-1]], [dict(self.rows[0], Hit=False)]+self.rows[1:]):
            with self.assertRaises(ValueError):
                schedule.audit(plan, invalid)
        with self.assertRaises(ValueError):
            schedule.schedule(self.raw + b" ")

    def test_all_16_empty_templates_preserve_denominators_and_unknowns(self):
        for split, rule, control, metric in product(("Dev", "Holdout"), ("ATower", "AArch"),
                                                    ("Shuffle", "Silent"), ("Success", "Arrived")):
            with self.subTest(key=(split, rule, control, metric)):
                batch = schedule.template(split, rule, control, metric)
                r = effect.analyze(self.raw, batch)
                n = 12 if split == "Dev" else 18
                self.assertEqual(r["Format"], "FLY-007/sourced-effect-v1")
                self.assertEqual(len(batch["Rows"]), 8*n)
                self.assertEqual(r["Pairs"]["Planned"], 4*n)
                self.assertEqual(r["Pairs"]["Missing"], 4*n)
                self.assertIsNone(r["Effect"])
                self.assertEqual(r["Bounds"], ["-1", "1"])
                self.assertEqual(set(r["DeliveryByCell"]), {"AL", "AR", "BL", "BR"})
                for counts in r["DeliveryByCell"].values():
                    changed = n//2 if control == "Shuffle" else n
                    self.assertEqual(counts["Changed"]["Planned"], changed)
                    self.assertEqual(counts["Unchanged"]["Planned"], n-changed)

    def test_single_hit_does_not_change_identity_or_hide_unchanged_cases(self):
        batch = schedule.template("Holdout", "ATower", "Shuffle", "Success")
        for row in batch["Rows"]:
            s = row["Slot"]
            row["Hit"] = (s["View"], s["Fit"], s["Mode"], s["Cell"]) == ("i", 101, "Normal", "AR")
        r = effect.analyze(self.raw, batch)
        self.assertEqual(r["Effect"]["Mean"], "1/72")
        self.assertEqual(r["DeliveryByCell"]["AR"]["Unchanged"]["NormalOnly"], 1)
        self.assertEqual(r["DeliveryByCell"]["AR"]["Changed"]["Neither"], 9)
        batch["Rows"].reverse()
        effect.verify(self.raw, batch, json.dumps(r))
        r["DeliveryByCell"]["AR"]["Unchanged"]["NormalOnly"] = 0
        with self.assertRaises(ValueError):
            effect.verify(self.raw, batch, json.dumps(r))

    def test_sourced_batches_require_exact_sources_not_just_cue_bits(self):
        batch = schedule.template("Dev", "AArch", "Silent", "Arrived")
        for mutate in (lambda row: row.pop("Source"),
                       lambda row: row.update(Source=None),
                       lambda row: row["Source"].update(Fit=201.0),
                       lambda row: row["Source"].update(View="f"),
                       lambda row: row["Source"].update(Mode="Shuffle"),
                       lambda row: row.update(Delivered=[False, True]),
                       lambda row: row.update(Delivered=[0, 1])):
            changed = deepcopy(batch)
            mutate(changed["Rows"][0])
            with self.assertRaises(ValueError):
                effect.analyze(self.raw, changed)
        silent = next(row for row in batch["Rows"] if row["Slot"]["Mode"] == "Silent")
        silent["Source"] = silent["Slot"].copy()
        with self.assertRaises(ValueError):
            effect.analyze(self.raw, batch)

    def test_incompatible_formats_and_invalid_requests_are_rejected(self):
        for selection in (("Train", "ATower", "Shuffle", "Success"),
                          ("Dev", "ATower", "Free", "Success"),
                          ("Dev", "ATower", "Silent", "First"),
                          ("Holdout", "X", "Shuffle", "Arrived")):
            with self.assertRaises(ValueError):
                schedule.template(*selection)
        original = effect.example()
        batch = schedule.template("Holdout", "ATower", "Shuffle", "Success")
        original["Format"], batch["Format"] = batch["Format"], original["Format"]
        for mixed in (original, batch):
            with self.assertRaises(ValueError):
                effect.analyze(self.raw, mixed)
