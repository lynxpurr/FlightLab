"""A successful interval anywhere cannot stand in for terminal maintenance."""
import unittest

from companion_delayed_audit import terminal


def suffix(start, last, end="Complete", accepted=True):
    segment = dict(Start=start, Last=last, Intervals=last - start)
    return dict(From=300, EndTick=7200, End=end, TerminalSteps=last - start if last == 7200 else 0,
                MeetsLimit=accepted, Spans={k: [segment.copy()] for k in ("InBand", "Aligned", "Joint")})


class DelayedTests(unittest.TestCase):
    def test_terminal_boundary_and_contact(self):
        terminal(suffix(6600, 7200), 300, 7200, "Complete")
        for case in (suffix(6601, 7200), suffix(6500, 7199), suffix(6600, 7200, "Contact")):
            with self.assertRaisesRegex(ValueError, "terminal coverage"):
                terminal(case, 300, 7200, case["End"])

    def test_broken_geometry_and_late_cutoff(self):
        data = suffix(6400, 7200)
        data["Spans"]["InBand"][0].update(Start=6401, Intervals=799)
        with self.assertRaisesRegex(ValueError, "intersection"):
            terminal(data, 300, 7200, "Complete")
        with self.assertRaisesRegex(ValueError, "horizon"):
            terminal(data, 306, 7200, "Complete")

    def test_early_stop_does_not_create_an_endpoint(self):
        data = dict(From=300, EndTick=299, End="Contact", TerminalSteps=0, MeetsLimit=False, Spans=None)
        self.assertEqual(terminal(data, 300, 299, "Contact"), set())
        with self.assertRaisesRegex(ValueError, "missing geometry"):
            terminal(data | dict(EndTick=300), 300, 300, "Contact")
