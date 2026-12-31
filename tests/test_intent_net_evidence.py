"""Both differences use one normal total, even when only a few outcomes are known."""
from itertools import product
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from intent_design import read_design
import intent_evidence as evidence
import intent_net_evidence as net


class NetBoundsTests(unittest.TestCase):
    def test_every_partial_assignment_of_two_triplets(self):
        cases = completions = 0
        for hits in product((False, True, None), repeat=6):
            report = net.summarize({"Normal": hits[:2], "Shuffle": hits[2:4], "Silent": hits[4:]})
            expected = {}
            for a, b, c, d, e, f in product(*[(0, 1) if v is None else (v,) for v in hits]):
                expected.setdefault((a-c+b-d, a-e+b-f), set()).add(a+b)
                completions += 1
            self.assertEqual(report["Feasible"], len(expected))
            self.assertEqual(report["Unknown"], hits.count(None))
            self.assertEqual(report["Known"], 6-hits.count(None))
            for x, y in product(range(-2, 3), repeat=2):
                support = expected.get((x, y), set())
                result = net.normal_range(report["Wins"], x, y)
                actual = set() if result is None else set(range(result[0], result[1]+1))
                self.assertEqual(actual, support)
            cases += 1
        self.assertEqual((cases, completions), (729, 4096))

    def test_unknown_not_failure_and_no_extra_shared_geometry(self):
        for d in (1, 4, 48, 72):
            result = net.summarize({mode: [None]*d for mode in ("Normal", "Shuffle", "Silent")})
            self.assertEqual(result["Planned"], d)
            self.assertEqual(result["Feasible"], 3*d*d+3*d+1)
            self.assertEqual(result["Excluded"], d*(d+1))
            self.assertIsNone(net.normal_range(result["Wins"], d, -d))
            self.assertEqual(net.normal_range(result["Wins"], 0, 0), [0, d])

    def test_bad_denominators_and_integer_substitutes(self):
        valid = dict(Normal=[True], Shuffle=[False], Silent=[None])
        for change in (dict(Shuffle=[True, False]), dict(Silent=[0]), dict(Normal=[1]),
                       dict(Free=[False]), dict(Normal=[], Shuffle=[], Silent=[])):
            with self.assertRaises(ValueError):
                net.summarize(dict(valid, **change))
        for arg in (True, 1.0, "0", None):
            with self.assertRaises(ValueError):
                net.normal_range(net.summarize(valid)["Wins"], 0, arg)


class NetSnapshotTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.batch = evidence.example()
        cls.audit, cls.tables, cls.comparisons = evidence.assess(read_design(), cls.batch)
        folder = TemporaryDirectory()
        cls.addClassCleanup(folder.cleanup)
        cls.root = Path(folder.name).resolve() / "sync"
        evidence.write(cls.root, cls.batch, cls.audit, cls.tables, cls.comparisons)
        cls.before = cls.state()
        cls.groups = net.review(cls.root)

    @classmethod
    def state(cls):
        return {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in cls.root.rglob("*.json")}

    def test_distinct_denominators_and_read_only(self):
        self.assertEqual(len(self.before), 19)
        self.assertEqual(self.state(), self.before)
        self.assertEqual(len(self.groups), 8)
        self.assertEqual(sum(g["Planned"] for g in self.groups.values()), 480)
        self.assertEqual(sum(g["Known"] for g in self.groups.values()), 18)
        self.assertEqual(sum(g["Unknown"] for g in self.groups.values()), 1422)

    def test_dev_choice_hand_bounds_and_opposite_corners(self):
        r = self.groups["Dev.ATower.Success"]
        self.assertEqual(r["Planned"], 48)
        self.assertEqual(r["Wins"], dict(Normal=[1, 45], Shuffle=[1, 47], Silent=[0, 47]))
        self.assertEqual(r["Bounds"], dict(Shuffle=[-46, 44], Silent=[-46, 45]))
        self.assertEqual((r["Feasible"], r["Excluded"]), (6392, 1980))
        self.assertIsNone(net.normal_range(r["Wins"], 44, -46))
        self.assertEqual(net.normal_range(r["Wins"], 44, 45), [45, 45])
        self.assertEqual(net.normal_range(r["Wins"], -46, -46), [1, 1])

    def test_arrival_after_wrong_choice_or_before_takeover(self):
        r = self.groups["Dev.ATower.Arrived"]
        self.assertEqual(r["Wins"], dict(Normal=[2, 46], Shuffle=[1, 47], Silent=[0, 47]))
        self.assertEqual(r["Bounds"], dict(Shuffle=[-45, 45], Silent=[-45, 46]))
        self.assertEqual((r["Feasible"], r["Excluded"]), (6392, 1980))

    def test_holdout_missing_distances_and_unobserved_groups(self):
        for metric in ("Success", "Arrived"):
            r = self.groups["Holdout.AArch."+metric]
            self.assertEqual(r["Planned"], 72)
            self.assertEqual(r["Wins"], dict(Normal=[1, 72], Shuffle=[0, 71], Silent=[0, 72]))
            self.assertEqual(r["Bounds"], dict(Shuffle=[-70, 72], Silent=[-71, 72]))
            self.assertEqual((r["Feasible"], r["Excluded"]), (15480, 5112))
            for group, count in (("Dev.AArch.", 7057), ("Holdout.ATower.", 15769)):
                self.assertEqual(self.groups[group+metric]["Feasible"], count)
                self.assertEqual(self.groups[group+metric]["Known"], 0)

    def test_common_wrong_scores_and_wrong_sources_are_rejected(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve()/"altered"
            evidence.write(root, self.batch, self.audit, self.tables, self.comparisons)
            for control in ("Shuffle", "Silent"):
                p = root/"tables"/f"Dev.ATower.{control}.Success.json"
                table = evidence.read(p)
                row = next(r for r in table["Rows"] if r["Slot"]["Mode"] == "Normal" and r["Hit"] is True)
                row["Hit"] = False
                p.write_text(json.dumps(table), encoding="utf8")
            with self.assertRaisesRegex(ValueError, "evidence mismatch"):
                net.review(root)
            row["Source"]["Fit"] += 1
            p.write_text(json.dumps(table), encoding="utf8")
            with self.assertRaisesRegex(ValueError, "delivery source"):
                net.review(root)

    def test_mismatched_old_projection_or_plan_is_rejected(self):
        group = self.groups["Dev.ATower.Success"]
        old = self.comparisons["Comparisons"]["Dev.ATower.Shuffle.Success"]
        for changes in (dict(Bounds=["-46/48", "1"]), dict(Pairs=dict(old["Pairs"], Planned=47))):
            with self.assertRaises(ValueError):
                net.check_projection(group, "Shuffle", dict(old, **changes))
