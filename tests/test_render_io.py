"""No graphics backend or third-party packages needed."""

import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "chrono_scene"))
from render_io import render_workspace, save_frame


class RenderIOTests(unittest.TestCase):
    def setUp(self):
        case = tempfile.TemporaryDirectory()
        self.addCleanup(case.cleanup)
        self.scene = Path(case.name) / "飞行 实验室"
        self.scene.mkdir()
        self.atlas = self.scene / "instruments.png"
        self.atlas.write_bytes(b"test atlas")

    def test_non_ascii_temp_and_cwd_restore_on_failure(self):
        start = Path.cwd()
        with patch("tempfile.gettempdir", return_value=str(self.scene)):
            with self.assertRaisesRegex(RuntimeError, "stop"):
                with render_workspace(self.atlas):
                    work = Path.cwd()
                    self.assertTrue(str(work).isascii())
                    self.assertEqual(Path("instruments.png").read_bytes(), b"test atlas")
                    raise RuntimeError("stop")
        self.assertEqual(Path.cwd(), start)
        self.assertFalse(work.exists())

    def test_missing_atlas(self):
        with self.assertRaisesRegex(FileNotFoundError, "ChronoFlight.cmd"):
            with render_workspace(self.scene / "unknown.png"):
                self.fail("entered workspace without atlas")

    def test_no_writable_ascii_root(self):
        with patch.dict(os.environ, {}, clear=True):
            with patch("tempfile.gettempdir", return_value=str(self.scene)):
                with self.assertRaisesRegex(RuntimeError, "FLIGHTLAB_RENDER_TEMP"):
                    with render_workspace(self.atlas):
                        self.fail("unexpected fallback")

    def test_failed_export_preserves_existing_destination(self):
        target = self.scene / "截图.png"
        target.write_bytes(b"previous frame")
        with render_workspace(self.atlas):
            for writer in (lambda _: None, lambda path: Path(path).write_bytes(b"partial")):
                with self.assertRaises(OSError):
                    save_frame(writer, target)
                self.assertEqual(target.read_bytes(), b"previous frame")


if __name__ == "__main__":
    unittest.main()
