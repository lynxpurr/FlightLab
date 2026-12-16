"""AF-04 report-only diagnostics. All examples are synthetic."""
from copy import deepcopy
from fractions import Fraction as F
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import avoid_duration as audit


def history(name, conflict, value, heading="R", dx=0):
    return audit.History((f"{name}-{heading}-Neural-Full-Drift", dx, 0), conflict,
                         [value] * len(audit.WINDOWS), None)


class DurationInputs(unittest.TestCase):
    def setUp(self):
        self.grid = [(("G01-R-Neural-Full-Drift", 0, 0), "Neural", True)]
        self.vertical = []
        self.baseline = []
        for n in audit.WINDOWS:
            common = dict(Flight=self.grid[0][0][0], Driver="Neural", Conflict=True,
                          Window=n, OffsetPx=0, VerticalPx=0)
            self.vertical.append(dict(common, MomentPx=F(1, 5), Eyes={"Missing": 0}))
            self.baseline.append(dict(common, Shift=dict(Low=F(1, 10), High=F(3, 10)), Above=False))
        self.levels = [dict(Windows=deepcopy(self.baseline)) for _ in audit.RESOLUTIONS]

    def load(self):
        return audit.histories(self.vertical, self.baseline, self.levels, self.grid)

    def test_wrong_archive_format_digest_threshold_and_resolutions(self):
        with TemporaryDirectory() as folder:
            path = Path(folder)
            common = dict(Format=audit.FORMATS["G"], SummaryHash="A" * 64, DriftLimit=.35,
                          OffsetsPx=audit.OFFSETS, Controls=4352, Windows=[])
            (path / "vertical.json").write_text(json.dumps(common))
            (path / "bounds.json").write_text(json.dumps(dict(common, Resolution=128)))
            expected = dict(common, ZeroEyeChecks=2048, Levels=[dict(Resolution=n) for n in audit.RESOLUTIONS])
            for change in ({}, dict(Format=audit.FORMATS["T"]), dict(SummaryHash="B" * 64),
                           dict(DriftLimit=.351), dict(Levels=[])):
                (path / "precision.json").write_text(json.dumps(dict(expected, **change)))
                if change:
                    with self.assertRaises(ValueError):
                        audit.read_reports("G", path, path)
                else:
                    self.assertEqual(audit.read_reports("G", path, path)[0]["SummaryHash"], "A" * 64)

    def test_order_independent_and_no_repeated_moment(self):
        self.vertical.reverse()
        self.levels[-1]["Windows"].reverse()
        self.assertEqual(len(self.load()["Neural", "Moment"]), 1)
        self.assertEqual(len(list(audit.expected_grid("T"))), 2048)

    def test_reject_duplicate_missing_or_wrong_phase(self):
        for replacement in (self.vertical[1:], [self.vertical[1], *self.vertical[1:]],
                            [dict(self.vertical[0], VerticalPx=.125), *self.vertical[1:]]):
            with self.assertRaises(ValueError):
                audit.histories(replacement, self.baseline, self.levels, self.grid)

    def test_reject_bad_metadata_baseline_decision_and_widening(self):
        for i, change in [(0, dict(Shift=dict(Low=.12, High=.29))), (1, dict(Conflict=False)),
                          (1, dict(Driver="Direct")), (2, dict(Above=True)),
                          (2, dict(Shift=dict(Low=0, High=1))), (2, dict(Shift=None, Above=None))]:
            levels = deepcopy(self.levels)
            levels[i]["Windows"][3].update(change)
            with self.assertRaises(ValueError):
                audit.histories(self.vertical, self.baseline, levels, self.grid)

    def test_missing_prefix_and_future_isolation(self):
        before = self.load()
        for row in self.vertical[8:]:
            row.update(MomentPx=None, Eyes={"Missing": 1})
        for rows in [self.baseline, *(p["Windows"] for p in self.levels)]:
            for row in rows[8:]:
                row.update(Shift=None, Above=None)
        for k, (h,) in self.load().items():
            self.assertEqual(h.values[:8], before[k][0].values[:8])
            self.assertEqual(h.missing_from, 24)
            self.assertEqual(h.values[8:], [None] * 9)
        self.vertical[-1].update(MomentPx=0, Eyes={"Missing": 0})
        with self.assertRaises(ValueError):
            self.load()

    def test_unsupported_is_not_a_missing_eye(self):
        for rows in [self.baseline, *(p["Windows"] for p in self.levels)]:
            rows[-1].update(Shift=None, Above=None)
        result = self.load()
        row = audit.history_row("Neural", "512", result["Neural", "512"][0])
        self.assertIsNone(row["MissingFrom"])
        self.assertEqual(row["UnsupportedFrom"], 32)
        self.assertIsNotNone(result["Neural", "Moment"][0].values[-1])


class DurationComparisons(unittest.TestCase):
    def test_reflection_zero_and_signed_equality(self):
        t = F(7, 20)
        for n in (16, 23, 32):
            for a, b, expected in [(-t, t, "AtOrBelow"), (t, t, "AtOrBelow"),
                                   (t, t + F(1, 1000), "Undecided"), (t + 1, t + 2, "Above")]:
                value = audit.checked_reading(a, b, n)
                self.assertEqual(value, audit.checked_reading(-b, -a, n))
                self.assertEqual(audit.classify(value), expected)
        self.assertEqual(audit.absolute(-2, 1), (0, 2))

    def test_combined_batches_and_origin_use_independent_denominators(self):
        data = {}
        for driver in audit.DRIVERS:
            for method in audit.METHODS:
                group = [history("G01", True, (0, 1)), history("G03", False, (2, 2)),
                         history("T01", True, (0, 1)), history("T08", False, (3, 3)),
                         history("T08", False, (1, 1), dx=.125)]
                for h in group:
                    h.key = (h.key[0].replace("Neural", driver), *h.key[1:])
                data[driver, method] = group
        first = {}
        samples = {}

        def collect(name, row):
            if row["Driver"] != "Neural" or row["Method"] != "Moment":
                return
            if name == "first" and row["Span"] == "Window" and row["Unit"] == "px":
                first[row["Batch"], row["Scope"], row["Omitted"]] = row["First"]
            if name == "windows" and row["Window"] == 32 and not row["Conflict"]:
                samples[row["Batch"], row["Scope"]] = row["Samples"]

        audit.analyze(data, collect)
        self.assertEqual(first["G", "Grid", None], 16)
        self.assertEqual(first["GT", "Origin", None], 16)
        self.assertIsNone(first["GT", "Grid", None])
        self.assertEqual(first["GT", "Grid", "T08"], 16)
        self.assertEqual(samples["GT", "Origin"], 2)
        self.assertEqual(samples["GT", "Grid"], 3)

    def test_transitions_and_reversals_across_uncertainty(self):
        h = history("G03", False, None)
        h.values[:7] = [(0, 1), (0, 0), (0, 1), (0, 1), (1, 1), (0, 0), (0, 1)]
        row = audit.history_row("Neural", "512", h)
        self.assertEqual((row["FirstDecided"], row["FirstAbove"]), (17, 20))
        self.assertEqual(row["Reversals"], [20, 21])
        self.assertEqual(row["BackToUndecided"], [18, 22])
        counts = list(audit.state_counts([h]))
        self.assertIsNone(counts[0]["Transitions"])
        self.assertEqual(counts[7]["Transitions"][2][3], 1)
        self.assertEqual(counts[7]["DeliveryStep"], 138)
        self.assertEqual(counts[7]["IntervalSeconds"], .75)
        self.assertEqual(counts[-1]["IntervalSeconds"], 1.2)

    def test_ties_and_whole_layout_removal(self):
        group = [history("T01", True, (0, 2), sign, dx) for sign in ("L", "R") for dx in (0, .125)]
        group += [history("T02", True, (0, 1)), history("T08", False, (2, 3))]
        rows = {r["Omitted"]: r for r in audit.separation(audit.layout_edges(group), False, True)
                if r["Start"] == 16}
        self.assertFalse(rows[None]["Separated"])  # Equality cannot separate the strata.
        self.assertEqual(len(rows[None]["C"]["Keys"]), 4 * 17)
        self.assertEqual(rows["T01"]["Change"], 1)
        self.assertEqual(rows["T01"]["C"]["Samples"], 17)
        self.assertIsNone(rows["T08"]["Separated"])
        self.assertIsNone(rows["T08"]["Gap"])

    def test_incomplete_group_has_only_a_subset_gap(self):
        group = [history("G01", True, None), history("G02", True, (0, 1)), history("G03", False, (2, 2))]
        row = next(audit.separation(audit.layout_edges(group), False, False))
        self.assertEqual(row["Gap"], 1)
        self.assertFalse(row["Complete"])
        self.assertIsNone(row["Separated"])

    def test_scale_before_pooling_and_keep_single_windows_local(self):
        a, b = history("T01", True, None), history("T08", False, None)
        for i, n in enumerate(audit.WINDOWS):
            dt = audit.interval(n)
            a.values[i], b.values[i] = (0, dt), (2 * dt, 2 * dt)
        edges = audit.layout_edges([a, b])
        px = next(audit.separation(edges, False, True))
        self.assertFalse(px["Separated"])
        self.assertEqual(px["C"]["Keys"][0][1], 32)
        self.assertEqual(px["U"]["Keys"][0][1], 16)
        rate = next(audit.separation(edges, True, True))
        self.assertEqual(rate["Gap"], 1)
        self.assertEqual(len(rate["C"]["Keys"]), 17)
        a.values[-1] = (0, 10)
        self.assertEqual(next(audit.separation(audit.layout_edges([a, b]), True, False))["Gap"], 1)


if __name__ == "__main__":
    unittest.main()
