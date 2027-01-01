"""Protocol v2 decoder and rule regressions, using only the standard library."""
import importlib.util
import io
import json
from pathlib import Path
import unittest
import uuid

spec = importlib.util.spec_from_file_location("coast", Path(__file__).resolve().parents[1] / "flybrain/coast.py")
coast = importlib.util.module_from_spec(spec)
spec.loader.exec_module(coast)


class CoastProtocolTests(unittest.TestCase):
    def setUp(self):
        session = uuid.uuid4().hex
        self.hello = dict(v=2, type="hello", backend="R", suite="coast-v1", width=38, window_us=50000)
        self.reset = dict(v=2, type="reset", episode=session)
        self.step = dict(v=2, type="step", episode=session, seq=0, tick=0, obs=[0] * 12,
                         scene=dict(gates=[[1, 0, 0, 600, 38], [0] * 5], near=[[0] * 8, [0] * 8]))

    def serve(self, *steps, hello=None, reset=None):
        lines = [hello or self.hello, reset or self.reset, *steps, dict(v=2, type="close")]
        source = io.BytesIO(b"".join((json.dumps(line) + "\n").encode() for line in lines))
        output = io.StringIO()
        coast.serve(source, output)
        return [json.loads(line) for line in output.getvalue().splitlines()]

    def test_flatten_and_clock(self):
        replies = self.serve(self.step, self.step | dict(seq=1, tick=6))
        self.assertEqual([reply["type"] for reply in replies], ["ready", "reset_ok", "action", "action", "closed"])
        self.assertEqual(replies[2]["seen"], [0] * 12 + [1, 0, 0, 600, 38] + [0] * 21)
        self.assertEqual(replies[3]["u"], [0] * 4)

    def test_refuse_old_or_privileged_inputs(self):
        for fields in (dict(v=1), dict(width=12), dict(suite="level-v1"), dict(backend="b1"), dict(model="weights.json")):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                self.serve(hello=self.hello | fields)
        for fields in (dict(episode="S2-52001"), dict(seed=52001), dict(route="A R C")):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                self.serve(reset=self.reset | fields)
        for fields in (dict(v=1), dict(tick=6), dict(seq=1), dict(seq=False), dict(episode=uuid.uuid4().hex),
                       dict(case="S5"), dict(obs=[0]*11), dict(obs=[True]*12), dict(obs=[float("nan")]*12)):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                self.serve(self.step | fields)
        with self.assertRaises(ValueError):
            self.serve(self.step, self.step)
        with self.assertRaises(ValueError):
            coast.serve(io.BytesIO(b'{"v":2,"v":2}\n'), io.StringIO())

    def test_padding_and_dimensions(self):
        scene = self.step["scene"]
        for fields in (dict(near=[[0]*8]), dict(gates=[[0]*4, [0]*5]), dict(gates=[[0]*5, [1, 0, 0, 1, 38]]),
                       dict(near=[[0]*7+[1], [0]*8]), dict(near=[[1, 0, 0, 1501, 0, 0, 0, 12], [0]*8]),
                       dict(gates=[[1, 0, 0, 600, -1], [0]*5]), dict(traffic="hidden")):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                self.serve(self.step | dict(scene=scene | fields))

    def test_stable_choice_in_a_turn_and_mirrored_traffic(self):
        gates = [[1, -100, 0, 1100, 38], [1, 100, 0, 1100, 38]]

        def yaw(heading_error, dx, ds, dvx, radius):
            values = [0, 0, heading_error] + [0]*9
            scene = dict(gates=gates, near=[[1, dx, 0, ds, dvx, 0, -100, radius], [0]*8])
            return coast.coast_rule(coast.flatten(values, scene))[2]

        self.assertLess(yaw(0, 0, 1100, 0, 32), 0)
        self.assertLess(yaw(.0016, 0, 1100, .004, 32), 0)
        self.assertLess(yaw(0, -620, 1200, 60, 12), 0)
        self.assertGreater(yaw(0, 620, 1200, -60, 12), 0)


if __name__ == "__main__":
    unittest.main()
