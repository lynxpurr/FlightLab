"""Exercise the Windows bootstrap without downloading or installing any tools."""

from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

spec = spec_from_file_location("flightlab_bootstrap", Path(__file__).resolve().parents[1] / "setup.py")
bootstrap = module_from_spec(spec)
spec.loader.exec_module(bootstrap)


class BootstrapTests(unittest.TestCase):
    def test_interrupted_transfer_resumes(self):
        with tempfile.TemporaryDirectory() as root:
            file = Path(root) / "tool.zip"
            def curl(args):
                self.assertIn("--continue-at", args)
                if not file.exists():
                    file.write_bytes(b"first")
                    return subprocess.CompletedProcess(args, 28)
                self.assertEqual(file.read_bytes(), b"first")
                file.write_bytes(b"first and last")
                return subprocess.CompletedProcess(args, 0)

            with patch.object(subprocess, "run", side_effect=curl), patch.object(bootstrap.time, "sleep"):
                bootstrap.download("https://example.invalid/archive", file)
            self.assertEqual(file.read_bytes(), b"first and last")

    def test_new_host_restarts_from_byte_zero(self):
        with tempfile.TemporaryDirectory() as root:
            file = Path(root) / "tool.zip"
            hosts = []

            def curl(args):
                hosts.append(args[-1])
                self.assertIn("--proto-redir", args)
                if len(hosts) <= 2:
                    file.write_bytes(b"partial")
                    return subprocess.CompletedProcess(args, 28)
                self.assertFalse(file.exists())
                file.write_bytes(b"complete")
                return subprocess.CompletedProcess(args, 0)

            first, second = "https://example.invalid/a", "https://example.invalid/b"
            with patch.object(subprocess, "run", side_effect=curl), patch.object(bootstrap.time, "sleep"):
                bootstrap.download(first, file, second)
            self.assertEqual(hosts, [first, first, second])
            self.assertEqual(file.read_bytes(), b"complete")

    def test_hash_mismatch_never_installs(self):
        with tempfile.TemporaryDirectory() as root:
            tools = Path(root)
            with patch.object(bootstrap, "TOOLS", tools), patch.object(
                bootstrap, "download", side_effect=lambda _, path, fallback: path.write_bytes(b"broken")
            ):
                with self.assertRaisesRegex(ValueError, "SHA-512"):
                    bootstrap.install("test", "app.exe", "https://example.invalid/archive", "0" * 128)
            self.assertEqual(list(tools.iterdir()), [])


if __name__ == "__main__":
    unittest.main()
