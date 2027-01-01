"""Adversarial cases for the closed-loop MA-04 observer."""
import gzip
from hashlib import sha256
import unittest

from companion_channels_audit import check_stream, f32
from companion_quantization_audit import mixed
from companion_recovery_trials import MODES, effects, member, readout, verify_geometry
from companion_recovery_audit import references


class RecoveryTrialTests(unittest.TestCase):
    def test_member_digest_boundaries_and_wrong_reference(self):
        sample = b'{"Key":"H02"}'
        raw = gzip.compress(b'{"Sample":' + sample + b',"Geometry":[]}\n')
        digest = sha256(sample).hexdigest().upper()
        self.assertEqual(member(raw, digest)["Sample"]["Key"], "H02")
        for bad, h in ((raw + raw, digest), (raw[:-1], digest), (raw, "bad")):
            with self.assertRaises(ValueError):
                member(bad, h)

    def test_seats_heading_and_position(self):
        layout = next(references())["Layout"]
        start = [-275, 600, 0, 53, 275, 600, 85, -53]
        row = [0, 0, 0, 179, 3, 4, 0, -179]
        data = dict(Distance=[556.5294, 5], Heading=[106, 2])
        verify_geometry(data, [start, row], layout)
        for bad in ([start, row[:-1]], [start], [start, row[:4] + [2] + row[5:]],
                    [start[4:] + start[:4], row], [start, row[:7] + [178]]):
            with self.assertRaises(ValueError):
                verify_geometry(data, bad, layout)
        with self.assertRaises(ValueError):
            verify_geometry(data, [start, row], dict(layout, Mirror=True))

    def test_four_modes_keep_frozen_coefficients(self):
        weights = {"Roll": [.25, 0, -.25, 0, .125], "Yaw": [.5, 0, 0, .0625, 0]}
        for side in (1, -1):
            for x0 in (1/16, 1/16 + 2**-27, .1875, 1):
                signal = [side*x0, 0, -.15625, .04, .08, 1, 0, .3, 0]
                counts = [round(8*max(0, s*v)) for v in signal for s in (1, -1)]
                for w in (None, weights):
                    for mode, expected in zip(MODES, mixed(dict(Signal=signal, Pulses=counts), w)):
                        result = readout(mode)(signal, counts, w)
                        self.assertEqual(tuple(map(f32, result)), expected)
        with self.assertRaises(ValueError):
            readout("Body")([0, .25, 0, 0, 0], [0]*18, None)

    def test_unmodified_encoding_is_checked_even_after_switch(self):
        marker = dict(Visible=True, Azimuth=.125, Elevation=0, Range=0)
        hidden = dict(Visible=False, Azimuth=0, Elevation=0, Range=0)

        def fixture(t, m, x, roll, yaw):
            raw = dict(Roll=roll, Yaw=yaw, Brake=False)
            return dict(Tick=t, Original=m, Delivered=m, Own=dict(Bank=0, BodyRate=dict(Y=0, Z=0)),
                        Signal=[x, 0, 0, 0, 0, int(m["Visible"]), 0, 0, 0],
                        Pulses=[int(x*8)] + [0]*9 + [8*int(m["Visible"])] + [0]*7,
                        Lateral=dict(Roll=roll, Yaw=yaw), Raw=raw, Applied=raw)
        log = [fixture(0, marker, .125, .46*.125, .58*.125), fixture(6, hidden, 1, .46, .58)]
        log.extend(fixture(t, marker, .125, 0, -1) for t in range(12, 552, 6))
        log.append(fixture(552, marker, .125, .46*.125, .58*.125))

        def replay():
            check_stream(log, "A", None, "Full", "Both", 90, 12, 20, recovery=(552, readout("Both")))

        replay()
        log[-1]["Pulses"][0] = 0
        with self.assertRaisesRegex(ValueError, "paired pulses"):
            replay()

    def test_matched_effects_never_fill_missing_or_swap_sign(self):
        rows = [dict(Mode=k, DeltaMargin=v) for k, v in zip(MODES, (1, 4, -2, 0))]
        self.assertEqual(effects(rows), dict(BearingGivenContinuous=3, BearingGivenQuantized=2,
                                             BodyGivenContinuous=-3, BodyGivenQuantized=-4))
        rows[-1]["DeltaMargin"] = None
        self.assertIsNone(effects(rows)["BodyGivenQuantized"])
        with self.assertRaises(ValueError):
            effects(rows[:-1] + rows[:1])
