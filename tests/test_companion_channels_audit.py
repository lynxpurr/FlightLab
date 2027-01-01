"""Negative controls for the independent channel journal reader."""
import unittest

from companion_channels_audit import (HIDDEN, bearing_onset, check_stream, compare, decode, delivery,
                                      encode, geometry, seat_delta)


def sample(t, visible, az=.0625):
    marker = dict(Visible=True, Azimuth=az, Elevation=-.125, Range=0) if visible else HIDDEN
    own = dict(Bank=0, BodyRate=dict(Y=0, Z=0))
    signal = encode(own, marker, "Full")
    raw = dict(Roll=.46 * signal[0], Yaw=.58 * signal[0], Pitch=0, Thrust=0, Brake=False)
    return dict(Tick=t, Original=marker, Delivered=marker, Own=own, Signal=signal,
                Pulses=[0]*10 + [8*visible] + [0]*4 + [2*visible, 0, 0],
                Lateral=dict(Roll=raw["Roll"], Yaw=raw["Yaw"]), Raw=raw, Applied=raw.copy())


class ChannelTests(unittest.TestCase):
    def test_zero_angle_still_visible_and_hidden_must_have_no_payload(self):
        s = sample(0, True, 0)
        self.assertEqual(encode(s["Own"], s["Original"], "Angles")[5], 1)
        self.assertEqual(delivery(s["Original"], "Withdrawn"), HIDDEN)
        with self.assertRaisesRegex(ValueError, "original marker"):
            delivery(dict(HIDDEN, Elevation=.1), "Elevation")

    def test_quantization_tie_and_untargeted_pulses(self):
        s = sample(0, True, -.0625)
        decode(s, s["Signal"], None)
        for k in (1, 10, 15):
            s["Pulses"][k] += 1
            with self.assertRaisesRegex(ValueError, "paired pulses"):
                decode(s, s["Signal"], None)
            s["Pulses"][k] -= 1
        with self.assertRaisesRegex(ValueError, "limited controls"):
            decode(dict(s, Applied=dict(s["Applied"], Roll=0)), s["Signal"], None)

    def test_prefix_requires_local_return_and_raw_marker(self):
        seq = [sample(0, True), sample(6, False), sample(12, True)]
        with self.assertRaisesRegex(ValueError, "local return"):
            check_stream(seq, "B", None, "Angles", "AOnly", 90, 6)
        seq[0]["Original"] = HIDDEN
        with self.assertRaisesRegex(ValueError, "delivery at 0"):
            check_stream(seq, "B", None, "Angles", "AOnly", 90, 12)

    def test_first_nonzero_pair_and_hidden_seat(self):
        x = [sample(0, True), sample(6, True, .125)]
        x[1]["Pulses"][0] = 1
        ref = dict(A=dict(Returned=0), B=dict(Returned=0), Basis=dict(Pilot="Direct"))
        delta = dict(A=dict(AppliedSample=6), FirstFrame=7)
        self.assertEqual(bearing_onset({"A": x}, ref, "AOnly", 0, delta), 1)
        with self.assertRaisesRegex(ValueError, "bearing onset"):
            bearing_onset({"A": x}, ref, "AOnly", 0, dict(delta, FirstFrame=1, A=dict(AppliedSample=0)))
        self.assertEqual(bearing_onset({"B": [sample(0, False)]}, ref, "BOnly", 0, dict(FirstFrame=None)), "absent")

    def test_paired_prefix_and_sample_vs_frame(self):
        x = dict(A=[sample(0, True)], B=[], Distance=[80, 81], Heading=[0, 1])
        marker = x["A"][0]["Original"]
        y = dict(x, A=[dict(sample(0, True, 0), Original=marker, Delivered=marker)])
        delta = dict(Left="Full", Right="Bearing", A=seat_delta(x["A"], y["A"]),
                     B=seat_delta([], []), CommonFrames=2, FirstFrame=1)
        compare(x, y, "Full", "Bearing", delta)
        with self.assertRaisesRegex(ValueError, "channel deltas"):
            compare(x, y, "Full", "Bearing", dict(delta, FirstFrame=0))
        y["A"][0]["Original"] = HIDDEN
        with self.assertRaisesRegex(ValueError, "original prefix"):
            compare(x, y, "Full", "Bearing", delta)

    def test_all_terminal_endpoints_and_technical_end(self):
        span = dict(Start=6600, Last=7200, Intervals=600)
        result = dict(From=6600, EndTick=7200, End="Complete", MeetsLimit=True, TerminalSteps=600,
                      Spans={k: [span] for k in ("InBand", "Aligned", "Joint")})
        data = dict(Distance=[60]*7201, Heading=[15]*7201)
        geometry(data, result, 6600)
        data["Distance"][6600] = 251
        with self.assertRaisesRegex(ValueError, "endpoint spans"):
            geometry(data, result, 6600)
        with self.assertRaisesRegex(ValueError, "horizon"):
            geometry(data, dict(result, End="Fault"), 6600)
