"""Hand calculations for §12.4.16, independent of the generated observer report."""
from copy import deepcopy
import unittest

from intent_choice import drive_bytes, frame
import intent_crossings as crossing
from intent_sense import encode, observation
import intent_zones as zones


def one_change(length2, start=(100, 400), stop=(100, 400), end=12, reason="Normal"):
    distances = [dict(Step=t, Tower2=start[0], Arch2=start[1]) for t in range(end)]
    distances.append(dict(Step=end, Tower2=stop[0], Arch2=stop[1]))
    segments = [dict(Step=t, Length2=length2 if t == end else 0) for t in range(1, end+1)]
    return dict(Case="Hand", Rule="ATower", Cue=[1, 0], DeliveryTick=0, EndStep=end,
                Reason=reason, Distances=distances, Segments=segments)


class SegmentTests(unittest.TestCase):
    def test_same_endpoints_cannot_certify_a_crossing(self):
        endpoints = []
        for length, first, arrival in ((0, None, None), (299, None, None), (300, "1/2", None),
                                       (384, "(384-sqrt(32256))/768", "1/2"), (400, "1/4", "2/5")):
            row = one_change(length)
            result = crossing.review(row)
            endpoints.append(result["Endpoint"])
            s = result["Segment"]
            self.assertEqual((s["FirstAt"], s["ArrivalAt"]), (first, arrival))
            self.assertEqual((s["Success"], s["Arrived"]), (first is not None, arrival is not None))
            self.assertEqual(s["FirstStep"], 12 if first else None)
            self.assertEqual(s["ArrivalStep"], 12 if arrival else None)
        self.assertTrue(all(r == endpoints[0] for r in endpoints))
        self.assertFalse(endpoints[0]["Success"])
        self.assertFalse(endpoints[0]["Arrived"])

    def test_order_and_arrival_are_separate_even_in_one_step(self):
        a, b = (100, 900), (900, 100)
        self.assertEqual(crossing.contacts(a, b, 1600), [("Tower", "1/8", "1/5"), ("Arch", "5/8", "7/10")])
        for start, stop, first, success, hit in ((a, b, "Tower", True, "1/5"), (b, a, "Arch", False, "7/10")):
            s = crossing.review(one_change(1600, start, stop))["Segment"]
            self.assertEqual((s["First"], s["FirstAt"], s["Success"]), (first, "1/8", success))
            self.assertEqual((s["Arrived"], s["ArrivalAt"]), (True, hit))

    def test_last_endpoint_and_takeover_are_inclusive(self):
        row = one_change(25, stop=(25, 325))
        result = crossing.review(row)
        self.assertEqual(result["Segment"], dict(result["Endpoint"], FirstAt="1", ArrivalAt=None))
        self.assertTrue(result["Endpoint"]["Success"])
        for end in (8, 12):
            s = crossing.review(one_change(400, end=end, reason="Takeover"))["Segment"]
            self.assertEqual((s["FirstStep"], s["ArrivalStep"], s["Success"], s["Arrived"]),
                             (end, end, False, True))

    def test_reject_intersections_including_one_shared_instant(self):
        for a, b, length in (((100, 100), (100, 100), 300), ((100, 400), (400, 100), 900),
                             ((100, 100), (100, 100), 400), ((100, 324), (324, 100), 784)):
            with self.subTest(length=length), self.assertRaisesRegex(ValueError, "overlap"):
                crossing.review(one_change(length, a, b))

    def test_tangencies_separated_by_less_than_float_resolution(self):
        k = 10**18
        start = ((k+1)**2+25, k*k+25)
        stop = ((k-1)**2+25, k*k+25)
        self.assertEqual(crossing.contacts(start, stop, 4*k*k),
                         [("Arch", "1/2", None), ("Tower", f"{k+1}/{2*k}", None)])

    def test_line_would_intersect_beyond_the_completed_segment(self):
        for a, b in (((49, 400), (36, 365)), ((36, 365), (49, 400))):
            self.assertEqual(crossing.contacts(a, b, 1), [])

    def test_shared_endpoint_is_owned_by_the_earlier_step(self):
        row = one_change(25, stop=(25, 325))
        row["Distances"][11].update(Tower2=25, Arch2=325)
        row["Segments"][10]["Length2"] = 25
        row["Segments"][11]["Length2"] = 0
        s = crossing.review(row)["Segment"]
        self.assertEqual((s["FirstStep"], s["FirstAt"]), (11, "1"))
        self.assertIsNone(s["ArrivalAt"])

    def test_free_keeps_choice_and_loses_target_metrics(self):
        old = one_change(400)
        before = deepcopy(old)
        r = crossing.review(dict(old, Cue=[0, 0]))["Segment"]
        self.assertEqual((r["First"], r["FirstAt"]), ("Tower", "1/4"))
        for key in ("Target", "Success", "Arrived", "ArrivalStep", "ArrivalAt"):
            self.assertIsNone(r[key])
        self.assertEqual(old, before)

    def test_original_evidence_has_no_lengths(self):
        for example in zones.examples():
            result = crossing.review(dict(example, Segments=None))
            self.assertTrue(result["Endpoint"]["Complete"])
            self.assertFalse(result["Segment"]["Complete"])
            for key in ("First", "FirstStep", "FirstAt", "Success", "Arrived", "ArrivalStep", "ArrivalAt"):
                self.assertIsNone(result["Segment"][key])
        self.assertFalse(crossing.review(dict(one_change(400), Distances=None,
                                              Segments=None))["Endpoint"]["Complete"])

    def test_swapping_objects_and_rules_preserves_hits(self):
        row = one_change(1600, (900, 100), (100, 900))
        other = one_change(1600, (100, 900), (900, 100))
        other["Rule"] = "AArch"
        a, b = (crossing.review(x)["Segment"] for x in (row, other))
        self.assertEqual(dict(a, First="Tower", Target="Arch"), b)

    def test_local_inconsistency_and_continuation_are_invalid(self):
        for mutate in (
            lambda r: r["Segments"].pop(),
            lambda r: r["Segments"].reverse(),
            lambda r: r["Segments"][0].update(Step=True),
            lambda r: r["Segments"][-1].update(Step=7),
            lambda r: r["Segments"].append(dict(Step=9, Length2=0)),
            lambda r: r["Segments"][2].update(Goal="Tower"),
            lambda r: r["Distances"][4].update(Arch2=500),
            lambda r: r.update(Distances=None),
            lambda r: r.update(Segments={}),
            lambda r: r.update(Score=True),
            lambda r: r.update(EndStep=8, Reason="Normal"),
        ):
            row = one_change(400, end=8, reason="Takeover")
            mutate(row)
            with self.assertRaises(ValueError):
                crossing.review(row)
        for x in (401, False, 100.0, -1, None, "300"):
            with self.subTest(x=x), self.assertRaises(ValueError):
                crossing.review(one_change(x))

    def test_segment_evidence_never_enters_a_frame(self):
        for key in ("Length2", "Segments", "FirstAt", "ArrivalAt"):
            with self.assertRaises(ValueError):
                drive_bytes(dict(frame([1, 0], -1), **{key: 400}))
            with self.assertRaises(ValueError):
                encode(dict(observation(0, "H", "C"), **{key: 400}), [1, 0], 0)
