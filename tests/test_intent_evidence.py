"""Hand table, corrupt deliveries and conflicting evidence for FLY-007 §12.4.7."""
from copy import deepcopy
import unittest
from unittest.mock import patch

from intent_comparisons import reconcile
from intent_design import read_design
import intent_evidence as evidence
import intent_schedule


def record(batch, suffix):
    return next(r["Record"] for r in batch["Rows"] if r["Record"] and r["Record"]["Case"].endswith(suffix))


class EvidenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = read_design()
        cls.batch = evidence.example()
        cls.report, cls.tables, cls.comparisons = evidence.assess(cls.raw, cls.batch)

    def test_fixed_hand_table(self):
        counts = self.report["Counts"]
        self.assertEqual(counts, dict(Planned=840, Recorded=12, Absent=828, Samples=23, MissingDistances=1,
                                     Tasks=720, Known=9, Success=3, Arrived=4, InterruptedAfterArrival=1,
                                     Free=dict(Planned=120, Tower=1, Arch=1, Unchosen=0, Missing=118)))
        self.assertEqual(self.comparisons["Counts"]["Unknown"], 1422)
        self.assertEqual(sum(row["Hit"] is not None for t in self.tables.values() for row in t["Rows"]), 28)
        # Hand labels are ordered by intended cue, independent of the receipt.
        for name, first, when, success, arrived in (
            ("101.Normal.AL", "Tower", 12, True, False),
            ("101.Normal.AR", "Arch", 6, False, True),
            ("101.Normal.BL", "Arch", 3, False, True),
            ("101.Normal.BR", None, None, False, False),
            ("101.Shuffle.AL", "Arch", 5, False, False),
            ("101.Shuffle.AR", "Tower", 8, True, True),
            ("101.Silent.AL", "Arch", 4, False, False),
            ("101.Free.-L", "Arch", 4, None, None),
            ("202.Normal.AR", "Arch", 9, True, True),
            ("202.Shuffle.AR", "Tower", 9, False, False),
            ("202.Silent.BR", None, None, None, None),
            ("202.Free.-R", "Tower", 9, None, None),
        ):
            r = self.report["Results"][record(self.batch, name)["Case"]]
            self.assertEqual((r["First"], r["FirstStep"], r["Success"], r["Arrived"]),
                             (first, when, success, arrived), name)

    def test_held_intent_and_free_preference_never_enter_frames(self):
        def result(suffix):
            return self.report["Results"][record(self.batch, suffix)["Case"]]
        x, y = result("101.Silent.AL"), result("101.Free.-L")
        self.assertEqual(x["SampleSHA256"], y["SampleSHA256"])
        self.assertEqual((x["Target"], y["Target"]), ("Tower", None))
        self.assertEqual(result("101.Shuffle.AL")["Target"], "Tower")
        self.assertEqual(result("202.Shuffle.AR")["Target"], "Arch")
        self.assertEqual(result("101.Normal.AR")["ArrivalStep"], 12)
        self.assertEqual(len(result("101.Normal.BL")["SampleSHA256"]), 1)

    def test_control_comparisons_retain_unobserved_slots(self):
        d = self.comparisons["Comparisons"]["Dev.ATower.Shuffle.Success"]
        self.assertEqual(d["Pairs"], dict(Planned=48, Changed=24, NormalOnly=1, ControlOnly=1,
                                          Both=0, Neither=0, Missing=46))
        self.assertIsNone(d["Effect"])
        self.assertEqual(d["ByDelivery"]["Unchanged"]["ControlOnly"], 1)
        h = self.comparisons["Comparisons"]["Holdout.AArch.Shuffle.Arrived"]
        self.assertEqual((h["Pairs"]["NormalOnly"], h["Pairs"]["Missing"]), (1, 71))
        self.assertFalse(self.report["Results"][record(self.batch, "202.Silent.BR")["Case"]]["Complete"])

    def test_only_confirmed_receipts_count_as_observed_changes(self):
        by_control = self.report["Receipts"]
        self.assertEqual(len(by_control), 8)
        self.assertEqual(by_control["Dev.ATower.Shuffle"],
                         dict(Planned=48, OnlyNormal=2, OnlyControl=0, Neither=44,
                              Changed=1, Unchanged=1, MissingDistances=0))
        self.assertEqual(by_control["Holdout.AArch.Silent"],
                         dict(Planned=72, OnlyNormal=1, OnlyControl=1, Neither=70,
                              Changed=0, Unchanged=0, MissingDistances=0))
        self.assertEqual(sum(v["Changed"] for v in by_control.values()), 3)
        self.assertEqual(sum(v["Unchanged"] for v in by_control.values()), 1)
        for item in by_control.values():
            self.assertEqual(item["Planned"], sum(item[k] for k in
                             ("OnlyNormal", "OnlyControl", "Neither", "Changed", "Unchanged")))
        batch = deepcopy(self.batch)
        record(batch, "101.Normal.AL")["Distances"] = None
        observed = evidence.observe(self.raw, batch)
        updated = evidence.receipts(batch["Rows"], observed)
        self.assertEqual(updated["Dev.ATower.Shuffle"]["Changed"], 1)
        self.assertEqual(updated["Dev.ATower.Shuffle"]["MissingDistances"], 1)
        self.assertEqual(updated["Dev.ATower.Silent"]["MissingDistances"], 1)

    def test_corruption_after_sample_validation_cannot_reach_the_report(self):
        original = evidence.audit
        for attribute in ("Samples", "Delivered", "Changed", "Planned"):
            def corrupt(event, frames, mode):
                result = original(event, frames, mode)
                if attribute == "Samples":
                    result["Samples"][0] += b"extra"
                elif attribute == "Delivered":
                    result[attribute] = [0, 0]
                else:
                    result[attribute] = not result[attribute]
                return result
            with patch("intent_evidence.audit", corrupt), self.assertRaisesRegex(ValueError, "sample"):
                evidence.observe(self.raw, self.batch)

    def test_total_preserving_joint_forgery_is_invisible_to_tables_alone(self):
        tables = deepcopy(self.tables)
        for control in ("Shuffle", "Silent"):
            table = tables[f"Dev.ATower.{control}.Success"]
            for row in table["Rows"]:
                s = row["Slot"]
                if (s["Mode"], s["Fit"], s["View"]) == ("Normal", 101, "e") and s["Cell"] in ("AL", "AR"):
                    row["Hit"] = not row["Hit"]
        self.assertEqual(reconcile(self.raw, tables)["Counts"], self.comparisons["Counts"])
        with self.assertRaisesRegex(ValueError, "evidence.*101.Normal"):
            evidence.assess(self.raw, self.batch, tables)

    def test_unrecorded_and_missing_distance_results_cannot_be_filled_in(self):
        for suffix in ("101.Silent.AR", "202.Silent.BR"):
            tables = deepcopy(self.tables)
            for table in tables.values():
                for row in table["Rows"]:
                    if evidence.case_name(row["Slot"]).endswith(suffix):
                        row["Hit"] = False
            with self.assertRaisesRegex(ValueError, "evidence"):
                evidence.assess(self.raw, self.batch, tables)

    def test_complete_slot_set_required_and_no_relabeling(self):
        for change in (lambda b: b["Rows"].pop(), lambda b: b["Rows"].append(b["Rows"][0]),
                       lambda b: b["Rows"][0]["Slot"].update(Fit=101.0),
                       lambda b: b.update(DesignSHA256=""), lambda b: b.update(Format="other"),
                       lambda b: record(b, "101.Normal.AL").update(Case="other"),
                       lambda b: record(b, "101.Normal.AL").update(Hit=True)):
            batch = deepcopy(self.batch)
            change(batch)
            with self.assertRaises(ValueError):
                evidence.observe(self.raw, batch)

    def test_all_log_stages_and_driver_boundary_checked(self):
        for mutate in (
            lambda log: log.pop(),
            lambda log: log[0].update(Cue=[0, 1]),
            lambda log: log[1].update(Source=log[1]["Source"].replace("101.", "102.")),
            lambda log: log[1].update(Cue=[1, 0]),
            lambda log: log[2]["Frame"].update(Cue=[1, 0]),
            lambda log: log[3].update(Tick=0),
            lambda log: log[4].update(Tick=6.0),
            lambda log: log[5]["Frame"]["Tower"].update(Side=1),
            lambda log: log[5]["Frame"].update(Self={"Bank": 0, "Target": "Tower"}),
            lambda log: log[2]["Frame"].update(Future=log[5]["Frame"]),
            lambda log: log[0].update(Kind="Receive"),
        ):
            batch = deepcopy(self.batch)
            mutate(record(batch, "101.Shuffle.AL")["Log"])
            with self.assertRaises(ValueError):
                evidence.observe(self.raw, batch)

    def test_no_samples_past_takeover_or_invalid_endpoints(self):
        for mutate in (
            lambda r: r["Log"].extend(deepcopy(r["Log"])),
            lambda r: r.update(EndStep=6.0),
            lambda r: r.update(Reason="Normal"),
            lambda r: r["Distances"].pop(1),
            lambda r: r["Distances"][0].update(Tower2=25),
            lambda r: r["Distances"][3].update(Tower2=25),
            lambda r: r["Distances"][1].update(Step=0),
            lambda r: r["Distances"][-1].update(Arch2=True),
        ):
            batch = deepcopy(self.batch)
            mutate(record(batch, "101.Normal.BL"))
            with self.assertRaises(ValueError):
                evidence.observe(self.raw, batch)

    def test_missing_entire_history_and_no_choice_have_distinct_measures(self):
        batch = deepcopy(self.batch)
        row = record(batch, "101.Normal.BR")
        row["Distances"] = None
        results = evidence.observe(self.raw, batch)
        self.assertIsNone(results[row["Case"]]["Success"])
        self.assertFalse(self.report["Results"][row["Case"]]["Success"])
        self.assertEqual(len(results[row["Case"]]["SampleSHA256"]), 2)

    def test_corrupted_first_step_and_arrival_detected_by_direct_distance_scan(self):
        import intent_delivery
        baseline = intent_delivery.score_event
        for key, value in (("FirstStep", 1), ("ArrivalStep", 12), ("Success", False), ("Arrived", True)):
            def corrupt(event):
                return dict(baseline(event), **{key: value})
            with patch("intent_delivery.score_event", corrupt), self.assertRaisesRegex(ValueError, "distance"):
                evidence.observe(self.raw, self.batch)

    def test_one_schedule_audit_per_assessment_without_cross_call_state(self):
        with patch.object(intent_schedule, "audit", wraps=intent_schedule.audit) as audit_plan:
            _, tables, _ = evidence.assess(self.raw, self.batch)
            self.assertEqual(audit_plan.call_count, 1)
            evidence.assess(self.raw, self.batch, tables)
            self.assertEqual(audit_plan.call_count, 2)
        with patch.object(intent_schedule, "audit", side_effect=ValueError("bad plan")):
            with self.assertRaisesRegex(ValueError, "bad plan"):
                evidence.assess(self.raw, self.batch)

    def test_tables_do_not_share_mutable_delivery_fields(self):
        _, tables, _ = evidence.assess(self.raw, self.batch)
        ids = set()
        for table in tables.values():
            for row in table["Rows"]:
                for obj in (row, row["Slot"], row["Source"], row["Delivered"]):
                    if obj is not None:
                        self.assertNotIn(id(obj), ids)
                        ids.add(id(obj))
        row = tables["Dev.ATower.Silent.Success"]["Rows"][0]
        row["Delivered"].reverse()
        with self.assertRaisesRegex(ValueError, "cue"):
            evidence.assess(self.raw, self.batch, tables)

    def test_raw_and_table_order_do_not_change_reports(self):
        batch, tables = deepcopy(self.batch), deepcopy(self.tables)
        batch["Rows"].reverse()
        for table in tables.values():
            table["Rows"].reverse()
        report, _, comparisons = evidence.assess(self.raw, batch, tables)
        self.assertEqual(report, self.report)
        self.assertEqual(comparisons, self.comparisons)
