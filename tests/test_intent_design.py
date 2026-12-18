"""FLY-007 split and budget checks, with opaque fixture identifiers only."""
from collections import Counter
from copy import deepcopy
from itertools import combinations, product
import json
import unittest
from unittest.mock import patch

from intent_design import EXAMPLE, audit_slots, parse, read_design, report, slots, validate, verify


class DesignTests(unittest.TestCase):
    def setUp(self):
        self.raw = EXAMPLE.read_bytes()
        self.plan = parse(self.raw)

    def test_hand_budget_and_independent_counts(self):
        result = report(self.raw)
        self.assertEqual(result["Groups"], {"Train": 2, "Dev": 2, "Holdout": 3})
        self.assertEqual(result["Slots"], {"Train": 32, "Dev": 336, "Holdout": 504})
        self.assertEqual(result["TotalSteps"], 10464)
        self.assertEqual(result["TotalWindows"], 1744)
        for split, n in (("Dev", 336), ("Holdout", 504)):
            block = result["ByMode"][split]
            self.assertEqual(block, dict(Normal=n*2//7, Shuffle=n*2//7, Silent=n*2//7, Free=n//7))
        self.assertEqual(result["ByMode"]["Train"], {"Demo": 32})
        self.assertEqual(report(self.raw), result)
        with patch("intent_design.slots", side_effect=AssertionError):
            verify(self.raw, json.dumps(result))

    def test_mirrors_keep_four_cells_each_and_fits_do_not_multiply_demonstrations(self):
        original = list(slots(self.plan))
        self.assertEqual(len(original), 872)
        self.assertEqual(len({tuple(sorted(row.items())) for row in original}), 872)
        train = [r for r in original if r["Split"] == "Train"]
        self.assertTrue(all(r["Fit"] is None and r["Mode"] == "Demo" for r in train))
        for view in ("i", "j"):
            subset = [r for r in original if r["View"] == view and r["Rule"] == "ATower" and r["Fit"] == 101]
            self.assertEqual(Counter(r["Cell"] for r in subset), dict(AL=3, AR=3, BL=3, BR=3, **{"-L": 1, "-R": 1}))
        self.plan["Fits"]["ATower"].append(104)
        self.plan["Fits"]["AArch"].append(204)
        self.plan["SlotLimits"].update(Dev=448, Holdout=672)
        extra = list(slots(self.plan))
        self.assertEqual([r for r in extra if r["Split"] == "Train"], train)
        self.assertEqual(len(extra), 32+448+672)

    def test_direction_and_seed_order_are_not_pair_identity(self):
        rows = list(slots(self.plan))
        for entries in self.plan["Splits"].values():
            entries.reverse()
        self.plan["Groups"].reverse()
        self.plan["Fits"]["ATower"].reverse()
        self.assertEqual(list(slots(self.plan)), rows)

    def test_split_collision_with_no_change_in_total_counts(self):
        for left, right in (("Train", "Dev"), ("Dev", "Holdout"), ("Holdout", "Train")):
            plan = deepcopy(self.plan)
            a, b = plan["Splits"][left], plan["Splits"][right]
            a[0], b[0] = b[0], a[0]
            with self.subTest(pair=(left, right)), self.assertRaisesRegex(ValueError, "mirror"):
                validate(plan)

    def test_every_seen_member_excludes_its_group_from_train_and_holdout(self):
        for split in ("Train", "Holdout"):
            for item in self.plan["Splits"][split]:
                with self.subTest(item=item), self.assertRaisesRegex(ValueError, "seen"):
                    validate(dict(self.plan, PreviouslySeen=[item]))

    def test_missing_duplicate_aliased_or_unknown_identifiers(self):
        for change in (
            lambda p: p["Splits"]["Train"].pop(),
            lambda p: p["Splits"]["Dev"].append("a"),
            lambda p: p["Splits"]["Holdout"].__setitem__(2, "unknown"),
            lambda p: p["Splits"].update(Extra=["x"]),
            lambda p: p["Groups"][1].update(Id="G1"),
            lambda p: p["Groups"][1].update(Mirror="c"),
            lambda p: p["Groups"][1].update(Original="b"),
            lambda p: p["Groups"][1].update(Mirror=" a"),
            lambda p: p["Groups"][1].update(Original=True),
            lambda p: p["Groups"][0].update(Score=1),
            lambda p: p["PreviouslySeen"].append("f"),
            lambda p: p.update(Format="actual", Goal="Tower"),
        ):
            plan = deepcopy(self.plan)
            change(plan)
            with self.subTest(change=change), self.assertRaises(ValueError):
                validate(plan)

    def test_seeds_cannot_be_reused_between_groups_roles_or_fits(self):
        for change in (
            lambda p: p["Groups"][5].update(World=11),
            lambda p: p["Groups"][0].update(Shuffle=21),
            lambda p: p["Groups"][2].update(Environment=203),
            lambda p: p["Fits"]["AArch"].__setitem__(1, 102),
            lambda p: p["Fits"]["ATower"].__setitem__(0, 103),
            lambda p: p["Fits"]["ATower"].pop(),
            lambda p: p["Fits"].update(AArch=[]),
            lambda p: p["Groups"][4].update(World=True),
            lambda p: p["Groups"][4].update(Environment=1.0),
            lambda p: p["Groups"][4].update(Shuffle=-1),
        ):
            plan = deepcopy(self.plan)
            change(plan)
            with self.subTest(change=change), self.assertRaises(ValueError):
                validate(plan)

    def test_each_split_has_a_separate_budget_and_partial_windows_round_up(self):
        small = dict(self.plan, Steps=7)
        result = report(json.dumps(small).encode())
        self.assertEqual((result["TotalSteps"], result["TotalWindows"]), (6104, 1744))
        for changes in (dict(Steps=0), dict(Window=True), dict(Window=12),
                        dict(SlotLimits={"Train": 32, "Dev": 335, "Holdout": 505}),
                        dict(SlotLimits={"Train": 96, "Dev": 336, "Holdout": 504})):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                validate(dict(self.plan, **changes))

    def test_reject_omissions_and_equal_size_substitutions(self):
        rows = list(slots(self.plan))
        audit_slots(self.plan, rows[::-1])
        for bad in (rows[1:], rows+[rows[-1]], [rows[1]]+rows[1:],
                    [dict(rows[0], View="i")]+rows[1:], [dict(rows[0], Fit=101)]+rows[1:],
                    rows[:-1]+[dict(rows[-1], Cell="AL")], rows[:-1]+[dict(rows[-1], Fit=101)]):
            with self.assertRaises(ValueError):
                audit_slots(self.plan, bad)
        with patch("intent_design.slots", return_value=rows[:-1]+[rows[-2]]):
            with self.assertRaises(ValueError):
                report(self.raw)

    def test_all_cross_partition_view_exchanges_and_seed_collisions(self):
        swaps = 0
        for left, right in combinations(self.plan["Splits"], 2):
            plan = deepcopy(self.plan)
            a, b = plan["Splits"][left], plan["Splits"][right]
            for i, j in product(range(len(a)), range(len(b))):
                a[i], b[j] = b[j], a[i]
                with self.assertRaisesRegex(ValueError, "mirror"):
                    validate(plan)
                a[i], b[j] = b[j], a[i]
                swaps += 1
        self.assertEqual(swaps, 64)
        seeds = [(g, key) for g in self.plan["Groups"] for key in ("World", "Environment", "Shuffle")]
        seeds.extend((row, i) for row in self.plan["Fits"].values() for i in range(len(row)))
        collisions = 0
        for (a, i), (b, j) in combinations(seeds, 2):
            old = b[j]
            b[j] = a[i]
            with self.assertRaisesRegex(ValueError, "seed collision"):
                validate(self.plan)
            b[j] = old
            collisions += 1
        self.assertEqual(collisions, 351)

    def test_report_is_bound_to_the_plan_even_if_all_counts_match(self):
        r = report(self.raw)
        self.assertEqual(read_design(expected=r["DesignSHA256"]), self.raw)
        with self.assertRaises(ValueError):
            read_design(expected="0"*64)
        changed = deepcopy(self.plan)
        a, b = changed["Splits"]["Train"], changed["Splits"]["Holdout"]
        a[:2], b[:2] = b[:2], a[:2]
        raw = json.dumps(changed).encode()
        self.assertEqual(report(raw)["Slots"], r["Slots"])
        with self.assertRaises(ValueError):
            verify(raw, json.dumps(r))
        with self.assertRaises(ValueError):
            parse(raw, expected=r["DesignSHA256"])
        for k in ("DesignSHA256", "SlotsSHA256", "TotalSteps", "ByMode"):
            with self.assertRaises(ValueError):
                verify(self.raw, json.dumps(dict(r, **{k: None})))
        with self.assertRaises(ValueError):
            parse(b'{"Steps":12,' + self.raw[1:])
