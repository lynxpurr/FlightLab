"""Hand examples and impossible histories in §12.4.20."""
from copy import deepcopy
import unittest

from intent_choice import drive_bytes, frame
import intent_precision as precision
from intent_sense import encode, observation


def hand(last, end=12, reason="Normal"):
    points = [dict(Step=t, Pairs=[[100, 400]]) for t in range(end+1)]
    steps = [dict(Step=t, Length2=[0] if t != end else last) for t in range(1, end+1)]
    return dict(Case="Test", Rule="ATower", Cue=[1, 0], EndStep=end, Reason=reason,
                Readings=dict(Separation2=[300], Distances=points, Segments=steps))


class PrecisionTests(unittest.TestCase):
    def test_two_tangencies_and_fieldwise_consensus(self):
        for lengths, first, success, arrived in (
                ([298, 299], "Unchosen", False, False), ([299, 300], None, None, False),
                ([300, 301], "Tower", True, False), ([383, 384], "Tower", True, None),
                ([384, 385], "Tower", True, True)):
            with self.subTest(lengths=lengths):
                result = precision.review(hand(lengths))
                self.assertEqual((result["Status"], result["Compatible"], result["Excluded"]), ("All", 2, 0))
                self.assertEqual(result["Consensus"], dict(First=first, Success=success, Arrived=arrived,
                    FirstStep=12 if first == "Tower" else None, ArrivalStep=12 if arrived else None))
                self.assertEqual(sum(item["Count"] for item in result["Outcomes"]), 2)
        self.assertEqual(set(precision.review(hand([299, 300]))["Uncertain"]),
                         {"First", "FirstStep", "Success"})
        self.assertEqual(set(precision.review(hand([383, 384]))["Uncertain"]), {"Arrived", "ArrivalStep"})

    def test_partial_contradictory_and_missing_are_distinct(self):
        partial = precision.review(hand([399, 400, 401]))
        self.assertEqual((partial["Status"], partial["Compatible"], partial["Excluded"]), ("Partial", 2, 1))
        self.assertTrue(partial["Consensus"]["Arrived"])
        self.assertEqual(partial["Uncertain"], [])
        bad = precision.review(hand([401, 402]))
        missing = precision.review(dict(hand([300]), Readings=None))
        self.assertEqual((bad["Status"], bad["Total"], bad["Compatible"]), ("Contradiction", 2, 0))
        self.assertEqual((missing["Status"], missing["Total"], missing["Compatible"]), ("Missing", None, None))
        for result in (bad, missing):
            self.assertIsNone(result["Consensus"])
            self.assertFalse(result["Outcomes"])

    def test_uncertain_first_can_still_establish_failure(self):
        row = dict(hand([298, 299, 300]), Rule="AArch")
        result = precision.review(row)
        self.assertIsNone(result["Consensus"]["First"])
        self.assertIs(result["Consensus"]["Success"], False)
        self.assertIs(result["Consensus"]["Arrived"], False)
        self.assertEqual(len(result["Outcomes"]), 2)
        self.assertEqual({r["First"]: r["Count"] for r in result["Outcomes"]}, {"Unchosen": 2, "Tower": 1})

    def test_takeover_and_free_never_count_as_success(self):
        r = precision.review(hand([383, 384], 8, "Takeover"))
        self.assertFalse(r["Consensus"]["Success"])
        self.assertIn("Arrived", r["Uncertain"])
        free = precision.review(dict(hand([383, 384]), Cue=[0, 0]))
        self.assertEqual(free["Uncertain"], [])
        self.assertEqual(free["Consensus"], dict(First="Tower", FirstStep=12, Success=None,
                                                 Arrived=None, ArrivalStep=None))
        self.assertEqual(len(free["Outcomes"]), 1)

    def test_one_fixed_separation_including_after_first_arrival(self):
        row = hand([100], 2, "Takeover")
        r = row["Readings"]
        r["Separation2"] = [300, 900]
        r["Segments"][0]["Length2"] = [400]
        r["Distances"][2]["Pairs"] = [[400, 100]]
        self.assertEqual(precision.review(row)["Status"], "Contradiction")
        r["Segments"][1]["Length2"].append(400)
        self.assertEqual(precision.review(row)["Compatible"], 1)

    def test_endpoint_shared_once_not_redrawn_or_split_apart(self):
        row = hand([0], 2, "Takeover")
        points = row["Readings"]["Distances"]
        points[1]["Pairs"].append([100, 399])
        points[2]["Pairs"] = [[100, 399]]
        result = precision.review(row)
        self.assertEqual((result["Status"], result["Total"]), ("Contradiction", 2))
        for p in points:
            p["Pairs"] = [[100, 400], [400, 100]]
        result = precision.review(row)
        self.assertEqual((result["Total"], result["Compatible"]), (8, 2))

    def test_known_object_and_arrival_do_not_pin_step(self):
        row = hand([400])
        row["Readings"]["Segments"][5]["Length2"] = [299, 400]
        report = precision.review(row)
        self.assertEqual(set(report["Uncertain"]), {"FirstStep", "ArrivalStep"})
        self.assertEqual(report["Consensus"], dict(First="Tower", Success=True, Arrived=True,
                                                   FirstStep=None, ArrivalStep=None))
        self.assertEqual({(o["FirstStep"], o["ArrivalStep"]) for o in report["Outcomes"]}, {(6, 6), (12, 12)})

    def test_all_twelve_steps_against_closed_form(self):
        row = hand([0])
        for step in row["Readings"]["Segments"]:
            step["Length2"] = [299, 300, 383, 384, 400, 401]
        r = precision.review(row)
        self.assertEqual((r["Total"], r["Compatible"], r["Excluded"]), (6**12, 5**12, 6**12-5**12))
        self.assertEqual(sum(o["Count"] for o in r["Outcomes"] if o["Success"]), 5**12-1)
        self.assertEqual(sum(o["Count"] for o in r["Outcomes"] if o["Arrived"]), 5**12-3**12)
        self.assertEqual(sum(o["Count"] for o in r["Outcomes"]), 5**12)

    def test_order_invariance_and_no_mutation(self):
        row = hand([400, 300, 299])
        row["Readings"]["Separation2"] = [301, 300]
        before = deepcopy(row)
        result = precision.review(row)
        self.assertEqual(row, before)
        row["Readings"]["Segments"][-1]["Length2"].reverse()
        row["Readings"]["Separation2"].reverse()
        self.assertEqual(precision.review(row), result)

    def test_strict_domains_and_terminal_boundary(self):
        for change in (lambda d: d.pop("Distances"), lambda d: d.update(Separation2=None),
                       lambda d: d.update(Separation2=[True]), lambda d: d.update(Separation2=[300, 300]),
                       lambda d: d["Distances"][0].update(Pairs=[[100], [400]]),
                       lambda d: d["Distances"][0].update(Pairs=[[100, 400]]*2),
                       lambda d: d["Distances"][0].update(Pairs=[[100, 400.0]]),
                       lambda d: d["Distances"][1].update(Step=True),
                       lambda d: d["Segments"].append(dict(Step=9, Length2=[0])),
                       lambda d: d["Segments"][0].update(Next=1),
                       lambda d: d["Segments"].reverse(), lambda d: d["Segments"].pop()):
            row = hand([300], 8, "Takeover")
            change(row["Readings"])
            with self.assertRaises(ValueError):
                precision.review(row)
        for values in ([], [1, 1], [False], [300.0], [-1], ["300"], None):
            with self.assertRaises(ValueError):
                precision.review(hand(values))
        with self.assertRaises(ValueError):
            precision.review(dict(hand([300]), EndStep=6, Readings=None))

    def test_observer_only(self):
        for k in ("Readings", "Outcomes", "Uncertain", "Separation2"):
            with self.assertRaises(ValueError):
                drive_bytes(dict(frame([1, 0], -1), **{k: [300]}))
            with self.assertRaises(ValueError):
                encode(dict(observation(0, "H", "C"), **{k: [300]}), [1, 0], 0)
