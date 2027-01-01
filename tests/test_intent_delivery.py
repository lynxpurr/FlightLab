"""Counterexamples for the §12.4 draft. Only existing synthetic observations."""
from copy import deepcopy
import unittest

from intent_choice import event_examples, frame
from intent_delivery import audit, audit_shuffle


class DeliveryAuditTests(unittest.TestCase):
    def setUp(self):
        # Same first choice (arch) and normal completion in every condition.
        self.event = event_examples()[1]
        self.a, self.b, self.none = [1, 0], [0, 1], [0, 0]

    def frames(self, cue):
        return [frame(cue.copy(), -1, tick=t) for t in (0, 6)]

    def test_intention_not_delivery_sets_target_and_denominator(self):
        rows = []
        for mode, original, delivered, target, success, changed in (
            ("Normal", self.a, self.a, "Tower", False, False),
            ("Shuffle", self.a, self.a, "Tower", False, False),
            ("Shuffle", self.a, self.b, "Tower", False, True),
            ("Silent", self.a, self.none, "Tower", False, True),
            ("Free", self.none, self.none, None, None, False),
            ("Normal", self.b, self.b, "Arch", True, False),
        ):
            event = dict(self.event, Cue=original)
            r = audit(event, self.frames(delivered), mode)
            self.assertEqual((r["Target"], r["Success"], r["Changed"]), (target, success, changed))
            self.assertEqual(r["First"], "Arch")
            self.assertEqual(r["Planned"], int(target is not None))
            rows.append(r)
        for i, j in ((0, 1), (2, 5), (3, 4)):
            self.assertEqual(rows[i]["Samples"], rows[j]["Samples"])
        self.assertNotEqual(rows[0]["Samples"], rows[2]["Samples"])
        self.assertIs(rows[2]["Arrived"], True)
        self.assertIs(rows[5]["Arrived"], False)

    def test_actual_changes_are_not_the_shuffle_denominator(self):
        plan = [dict(self.event, Case=str(i), Cue=cue) for i, cue in enumerate((self.a, self.a, self.b, self.b))]
        delivered = [dict(Case=str(i), Frames=self.frames(cue))
                     for i, cue in enumerate((self.a, self.b, self.a, self.b))]
        before = deepcopy((plan, delivered))
        result = audit_shuffle(plan, delivered)
        self.assertEqual(result, dict(Planned=4, Changed=["1", "2"], Success=2, Complete=True))
        self.assertEqual((plan, delivered), before)
        plan[2]["Steps"] = None
        self.assertEqual(audit_shuffle(plan, delivered),
                         dict(Planned=4, Changed=["1", "2"], Success=1, Complete=False))
        unbalanced = [dict(row, Frames=self.frames(self.a)) for row in delivered]
        for bad in (delivered[:-1], delivered+delivered[:1], unbalanced, delivered[::-1]):
            with self.assertRaises(ValueError):
                audit_shuffle(plan, bad)
        with self.assertRaises(ValueError):
            audit_shuffle([plan[0], plan[0], *plan[2:]], [delivered[0], delivered[0], *delivered[2:]])
        with self.assertRaises(ValueError):
            audit_shuffle([dict(plan[0], Rule="AArch"), *plan[1:]], delivered)

    def test_no_silent_fallback_or_mid_trial_replacement(self):
        a, b = self.frames(self.a), self.frames(self.b)
        for samples in (None, [], a[:1], [a[0], None], [a[0], b[1]], a[::-1], a+a[:1],
                        [a[0], dict(a[1], Intended=self.a)], [a[0], dict(a[1], Tick=12)]):
            with self.subTest(samples=samples), self.assertRaises(ValueError):
                audit(self.event, samples, "Shuffle")
        for mode, delivered in (("Normal", self.b), ("Free", self.none), ("Silent", self.b),
                                ("Shuffle", self.none), ("Unknown", self.a)):
            with self.assertRaises(ValueError):
                audit(self.event, self.frames(delivered), mode)
        with self.assertRaises(ValueError):
            audit(dict(self.event, Cue=self.none), a, "Shuffle")

    def test_interruption_limits_delivery_to_consumed_windows(self):
        event = event_examples()[3]
        event.update(EndStep=6, Steps=event["Steps"][:7])
        samples = self.frames(self.a)
        result = audit(event, samples[:1], "Normal")
        self.assertIs(result["Success"], False)
        self.assertEqual(len(result["Samples"]), 1)
        with self.assertRaises(ValueError):
            audit(event, samples, "Normal")
