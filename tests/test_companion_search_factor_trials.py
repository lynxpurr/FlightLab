"""Counterexamples for crossed MA-04 trials, including missing returns and early stops."""
from copy import deepcopy
import unittest

from companion_search_factor_trials import common_prefix, decompose, gap_prefix, source_cells
from companion_search_readout_audit import verify_seat


def log(mix):
    rows = []
    for i, visible in enumerate((True, False)):
        x = [.5, 1][i]
        marker = dict(Visible=visible, Azimuth=.5 if visible else 0, Elevation=0, Range=0)
        own = dict(Bank=.015625, BodyRate=dict(X=0, Y=0, Z=0), Height=600, Airspeed=100,
                   Climb=0, Throttle=.12810223)
        # The continuous bank channel is 1/32 and its quantized value is zero.
        roll, yaw = .46*x-.35/32, .58*x
        if not visible:
            roll, yaw = (.46, .58) if mix == "TQ" else (.5+.25/32, .5)
        lateral = dict(Roll=roll, Yaw=yaw)
        applied = dict(**lateral, Pitch=0, Thrust=0, Brake=False)
        rows.append(dict(Tick=6*i, Original=marker, Delivered=marker, Own=own,
                         Signal=[x, 0, 1/32, 0, 0, int(visible), 0, 0, 0],
                         Pulses=[4 if visible else 8]+[0]*9+[8 if visible else 0]+[0]*7,
                         Lateral=lateral, Raw=applied, Applied=applied))
    return rows


class FactorTrialTests(unittest.TestCase):
    def test_original_and_exchange_are_reversed_for_direct_launch(self):
        self.assertEqual(source_cells("Teacher"), ("TC", "DQ"))
        self.assertEqual(source_cells("Direct"), ("DQ", "TC"))
        with self.assertRaises(ValueError):
            source_cells("Unregistered")

    def test_wrong_cell_and_full_exchange_are_detected(self):
        weights = dict(Roll=[.5, 0, .25, 0, 0], Yaw=[.5, 0, 0, 0, 0])
        frames = [[0, 600, 0, 0, 0, 600, 0, 0]]*13
        for mix in ("TQ", "DC"):
            rows = log(mix)
            self.assertEqual(verify_seat(rows, frames, "B", "Teacher", weights, mix=mix), 1)
            for wrong in ({"TQ", "DC", None, "TC"}-{mix}):
                with self.assertRaises(ValueError):
                    verify_seat(rows, frames, "B", "Teacher", weights, mix=wrong)

    def test_common_prefix_and_no_return(self):
        base = dict(A=log("TQ"), B=log("TQ"), Frames=[[1]]*13, Distance=[90]*13, Heading=[5]*13,
                    End="Boundary")
        gap = deepcopy(base)
        self.assertIsNone(gap_prefix(base, gap, 190)["FirstGapTick"])
        gap["A"][1] = log("DC")[1]
        row = common_prefix(dict(TQ=base, DC=gap), "TQ")
        self.assertEqual(row["Differences"]["DC"]["FirstApplied"], 7)
        with self.assertRaisesRegex(ValueError, "without return"):
            gap_prefix(base, gap, 190)
        gap["B"][1]["Signal"] = []
        with self.assertRaisesRegex(ValueError, "input"):
            common_prefix(dict(TQ=base, DC=gap), "TQ")

    def test_same_original_gap_cost_can_hide_different_effects(self):
        full = dict(TC=1, TQ=2, DC=5, DQ=9)
        gap = dict(TC=-2, TQ=-4, DC=4, DQ=6)
        paths, changes = decompose(full, gap)
        self.assertEqual(changes, dict(TC=-3, TQ=-6, DC=-1, DQ=-3))
        self.assertEqual(paths["DeltaMargin"]["Total"], 0)
        self.assertEqual(paths["DeltaMargin"]["CoefficientsC"], 2)
        self.assertEqual(paths["DeltaMargin"]["Interaction"], 1)
        paths, _ = decompose(full, dict(gap, DC=None))
        self.assertIsNone(paths["DeltaMargin"]["CoefficientsC"])
        self.assertIsNone(paths["DeltaMargin"]["Interaction"])
        self.assertEqual(paths["DeltaMargin"]["CoefficientsQ"], 3)
        with self.assertRaises(ValueError):
            decompose(full, {"TC": 0})
