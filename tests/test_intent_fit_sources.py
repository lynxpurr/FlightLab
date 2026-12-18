"""Hand checks for FLY-007 symbolic fit permissions, not evidence of actual training."""
from copy import deepcopy
import unittest

import intent_design as design
import intent_fit_sources as sources


class FitSourceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = design.read_design()
        cls.original = sources.bind(cls.raw)

    def setUp(self):
        self.data = deepcopy(self.original)
        self.fits = self.data["Fits"]
        self.rows = self.data["Evaluation"]

    def test_reference_counts_and_digest_separation(self):
        self.assertEqual(sources.verify(self.raw, self.data),
                         dict(Fits=6, References=96, Demos=32, Dev=336, Holdout=504))
        self.assertEqual(len({f["Binding"] for f in self.fits}), 6)
        for f in self.fits:
            self.assertEqual(len(f["Demos"]), 16)
            used = [r["Slot"] for r in self.rows if r["Binding"] == f["Binding"]]
            self.assertEqual(sum(s["Split"] == "Dev" for s in used), 56)
            self.assertEqual(sum(s["Split"] == "Holdout" for s in used), 84)
            self.assertEqual(sum(s["Mode"] == "Free" for s in used), 20)
            self.assertTrue(all(s["Rule"] == f["Rule"] and s["Fit"] == f["Fit"] for s in used))
            self.assertTrue(all(s["Split"] == "Train" and s["Rule"] == f["Rule"] for s in f["Demos"]))

    def test_input_order_is_not_provenance(self):
        self.fits.reverse()
        self.rows.reverse()
        for f in self.fits:
            f["Demos"].reverse()
        self.assertEqual(sources.verify(self.raw, self.data), sources.verify(self.raw, self.original))
        # Independent enumeration of G1 a/b and G2 c/d, four cells per direction.
        self.assertEqual(sources.binding_set(self.data),
                         "4b299b2d13b8eb85bbbc1050e80c79595dc65c5c5596742b77f09abcb4440294")

    def test_recomputed_foreign_sources_cannot_authorize_themselves(self):
        f = self.fits[0]
        peer = next(x for x in self.fits if x["Rule"] != f["Rule"])
        self.assertEqual(peer["Demos"][0]["Cell"], f["Demos"][0]["Cell"])
        for slot in (peer["Demos"][0], f["Demos"][1],
                     *(next(r["Slot"] for r in self.rows if r["Slot"]["Split"] == part)
                       for part in ("Dev", "Holdout"))):
            f["Demos"][0] = slot
            old = f["Binding"]
            f["Binding"] = sources.digest(f["Rule"], f["Fit"], f["Demos"])
            for row in self.rows:
                if row["Binding"] == old:
                    row["Binding"] = f["Binding"]
            with self.subTest(slot=slot), self.assertRaises(ValueError):
                sources.verify(self.raw, self.data)

    def test_shared_demo_lists_are_independent(self):
        a, b = self.fits[:2]
        self.assertEqual(a["Demos"], b["Demos"])
        a["Demos"][0]["Cell"] = "BL"
        self.assertNotEqual(a["Demos"], b["Demos"])
        with self.assertRaises(ValueError):
            sources.verify(self.raw, self.data)

    def test_swap_same_rule_evaluations_across_both_splits(self):
        a, b = (f["Binding"] for f in self.fits[:2])
        for row in self.rows:
            row["Binding"] = {a: b, b: a}.get(row["Binding"], row["Binding"])
        with self.assertRaises(ValueError):
            sources.verify(self.raw, self.data)

    def test_reject_omissions_duplicates_and_edited_ids(self):
        for table in (self.fits, self.rows, self.fits[0]["Demos"]):
            original = table.pop()
            with self.assertRaises(ValueError):
                sources.verify(self.raw, self.data)
            table.append(table[0])
            with self.assertRaises(ValueError):
                sources.verify(self.raw, self.data)
            table[-1] = original
        self.fits[0]["Fit"] = float(self.fits[0]["Fit"])
        with self.assertRaises(ValueError):
            sources.verify(self.raw, self.data)

    def test_unbound_free_row_or_new_field_rejected(self):
        free = next(r for r in self.rows if r["Slot"]["Mode"] == "Free")
        saved = free.pop("Binding")
        with self.assertRaises(ValueError):
            sources.verify(self.raw, self.data)
        free["Binding"] = saved
        free["Score"] = 0
        with self.assertRaises(ValueError):
            sources.verify(self.raw, self.data)

    def test_only_pinned_design_bytes(self):
        with self.assertRaises(ValueError):
            sources.verify(self.raw+b" ", self.data)
        with self.assertRaises(ValueError):
            sources.bind(self.raw+b" ")
