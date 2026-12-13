"""Interactive Windows desktop required. Run with python tests/graphics.py."""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
NAMES = {"runway", "climb", "side", "coast", "approach", "stop"}


def launch(folder, env, *args):
    proc = subprocess.run(
        ["cmd.exe", "/d", "/c", "ChronoFlight.cmd", *args],
        cwd=folder, env=env, timeout=120, check=True, stdout=subprocess.PIPE,
    )
    if args[0] == "--frames" and b"Rendered 90 frames" not in proc.stdout:
        raise RuntimeError("Viewer exited before rendering all 90 frames")


def check_images(folder):
    expected = {f"chrono-{name}.png" for name in NAMES}
    if {p.name for p in folder.glob("*.png")} != expected:
        raise RuntimeError(f"Missing or unexpected images in {folder}")
    subprocess.run(
        ["pwsh.exe", "-NoProfile", "-NonInteractive", "-Command", """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Drawing
        foreach ($file in Get-ChildItem -File -Filter '*.png') {
            $image = [Drawing.Bitmap]::new($file.FullName)
            try {
                if ($image.Width -ne 1280 -or $image.Height -ne 760) { throw $file.Name }
                $null = $image.GetPixel(640, 380)
            } finally { $image.Dispose() }
        }
        """], cwd=folder, check=True, timeout=45,
    )


def main():
    if os.name != "nt":
        raise SystemExit("This graphics test requires Windows.")
    with tempfile.TemporaryDirectory(prefix="flightlab-qa-") as temp:
        root = Path(temp)
        alternate = root / "中文 临时目录"
        alternate.mkdir()
        for label in ("Plain Path", "中文目录", "飞行 实验室"):
            case = root / label
            case.mkdir()
            shutil.copy2(ROOT / "ChronoFlight.cmd", case)
            scene = case / "chrono_scene"
            scene.mkdir()
            for source in (ROOT / "chrono_scene").iterdir():
                if source.suffix in {".ps1", ".py"}:
                    shutil.copy2(source, scene)
            env = os.environ.copy()
            if label != "Plain Path":
                env.update(TMP=str(alternate), TEMP=str(alternate), TMPDIR=str(alternate))
            atlas = scene / "instruments.png"
            for phase in ("fresh", "reuse"):
                launch(case, env, "--frames", "90")
                if phase == "fresh":
                    first = atlas.stat().st_mtime_ns
                if not atlas.is_file() or atlas.stat().st_mtime_ns != first:
                    raise RuntimeError(f"Unexpected atlas rebuild in {case}")
                launch(case, env, "--capture")
                output = case / "captures"
                check_images(output)
                output.rename(case / phase)
                print(f"PASS {label} {phase}: 90 frames, 6 screenshots", flush=True)


if __name__ == "__main__":
    main()
