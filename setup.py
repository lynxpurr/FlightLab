"""Optional Windows bootstrap. Installs tools locally without changing PATH."""
import hashlib
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile

TOOLS = Path(os.environ["LOCALAPPDATA"]) / "FlightLab" / "tools"
MONO = "Godot_v4.5.1-stable_mono_win64"


def install(name, executable, url, digest):
    target = TOOLS / name
    if (target / executable).is_file():
        print(f"Already installed: {name}")
        return
    if target.exists():
        raise RuntimeError(f"Incomplete installation. Inspect {target} before retrying.")
    with tempfile.TemporaryDirectory(dir=TOOLS) as directory:
        archive = Path(directory) / "tool.zip"
        subprocess.run(["curl.exe", "-fsSL", "--retry", "3", "-o", str(archive), url], check=True)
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
    install("engine", f"{MONO}/{MONO}.exe",
            f"https://github.com/godotengine/godot-builds/releases/download/4.5.1-stable/{MONO}.zip",
            "168fb2502fe979f7a2258d036cae9e5d6a32c96263fe9193a3e34e2be60d5024732a28f713b1ce3f962a74b731a72b1501df891e80bc97ddc1638191199b8a13")
