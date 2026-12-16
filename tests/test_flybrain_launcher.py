"""Exercise the Windows launcher without an SDK, game, private model or data."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


@unittest.skipUnless(os.name == "nt", "Windows batch launcher")
class LauncherChecks(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory(prefix="flight launcher ")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        shutil.copyfile(Path(__file__).resolve().parents[1] / "FlyBrain.cmd", self.root / "FlyBrain.cmd")
        self.env = dict(os.environ, LOCALAPPDATA=str(self.root), FLIGHTLAB_BRAIN_PYTHON=sys.executable)
        sdk = self.root / "FlightLab/tools/sdk-10.0.405"
        sdk.mkdir(parents=True)
        (sdk / "dotnet.exe").touch()
        worker = self.root / "flybrain/coast_graphs.py"
        worker.parent.mkdir()
        worker.write_text('import sys\n'
                          'from pathlib import Path\n'
                          'assert [Path(arg).name for arg in sys.argv[1:3]] == ["model folder", "output folder"]\n'
                          'sys.exit(7 if sys.argv[-1] == "--verify" else 0)\n', encoding="ascii")

    def launch(self, *args):
        return subprocess.run(["cmd.exe", "/d", "/c", "FlyBrain.cmd", *args], cwd=self.root,
                              env=self.env, capture_output=True, timeout=15).returncode

    def test_rejected_options_reach_caller(self):
        for args in (("coast", "graphs"), ("coast", "graphs", "model", "output", "--bad"),
                     ("coast", "graphs", "model", "output", "--verify", "extra"),
                     ("coast", "demo", "--teacher", "native", "--bad"),
                     ("coast", "smoke", "--teacher", "", "--after-commit"),
                     ("coast", "timing", "--teacher", "wrong"),
                     ("report",), ("probe",), ("smoke", "--backend", "wrong")):
            with self.subTest(args=args):
                self.assertEqual(self.launch(*args), 2)

    def test_graph_worker_exit_status_and_paths_with_spaces(self):
        args = ("coast", "graphs", "model folder", "output folder")
        self.assertEqual(self.launch(*args), 0)
        self.assertEqual(self.launch(*args, "--verify"), 7)
