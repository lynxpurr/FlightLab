"""Optional Windows bootstrap. Installs tools locally without changing PATH."""
import hashlib
import os
from pathlib import Path
import subprocess
import tempfile
import time
import zipfile

TOOLS = Path(os.environ["LOCALAPPDATA"]) / "FlightLab" / "tools"
MONO = "Godot_v4.8-stable_mono_win64"


def download(url, archive, fallback=None):
    """Resume interrupted transfers inside this install attempt only."""
    for attempt in range(6):
        if attempt == 2 and fallback:
            print("Switching download host...", flush=True)
            archive.unlink(missing_ok=True)
            url = fallback
        result = subprocess.run([
            "curl.exe", "-fsSL", "--proto", "=https", "--proto-redir", "=https",
            "--connect-timeout", "30", "--speed-limit", "1024", "--speed-time", "25",
            "--max-time", "900", "--continue-at", "-", "-o", str(archive), url,
        ])
        if result.returncode == 0:
            return
        if attempt == 5:
            result.check_returncode()
        if result.returncode == 33:  # Host does not support resuming this transfer.
            archive.unlink(missing_ok=True)
        print(f"Download interrupted. Retrying ({attempt + 1}/5)...", flush=True)
        time.sleep(2)


def install(name, executable, url, digest, fallback=None):
    target = TOOLS / name
    if (target / executable).is_file():
        print(f"Already installed: {name}")
        return
    if target.exists():
        raise RuntimeError(f"Incomplete installation. Inspect {target} before retrying.")
    with tempfile.TemporaryDirectory(dir=TOOLS) as directory:
        archive = Path(directory) / "tool.zip"
        print(f"Downloading {name}...", flush=True)
        download(url, archive, fallback)
        with archive.open("rb") as stream:
            if hashlib.file_digest(stream, "sha512").hexdigest() != digest:
                raise ValueError(f"SHA-512 verification failed: {name}")
        unpacked = Path(directory) / "unpacked"
        with zipfile.ZipFile(archive) as bundle:
            bundle.extractall(unpacked)
        if not (unpacked / executable).is_file():
            raise RuntimeError("Unexpected archive layout")
        unpacked.rename(target)


if __name__ == "__main__":
    TOOLS.mkdir(parents=True, exist_ok=True)
    install("sdk-10.0.405", "dotnet.exe",
            "https://dotnetcli.blob.core.windows.net/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip",
            "0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282")
    install("engine-4.8", f"{MONO}/{MONO}.exe",
            "https://downloads.godotengine.org/?version=4.8&flavor=stable&slug=mono_win64.zip&platform=windows.64",
            "949d5e8cb5c6e59d6c62ba925e41eb944500a11f5bf3f1959bfc6adf7b416b61229814de9a9ab6f834f40db6324c7a7dd76c16bdd631a7829d1e128c234fca79",
            fallback=f"https://github.com/godotengine/godot-builds/releases/download/4.8-stable/{MONO}.zip")
