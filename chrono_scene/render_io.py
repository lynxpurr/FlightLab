"""Keep Irrlicht's narrow file API inside a short, per-process ASCII directory."""

from contextlib import chdir, contextmanager
import os
from pathlib import Path
import shutil
import tempfile
import uuid


def _scratch(scene):
    # A user's TEMP, home directory and checkout can all contain non-ASCII text.
    roots = [
        os.getenv("FLIGHTLAB_RENDER_TEMP"),
        tempfile.gettempdir(),
        scene,
        os.getenv("LOCALAPPDATA"),
    ]
    if os.getenv("SystemRoot"):
        roots.append(Path(os.environ["SystemRoot"]) / "Temp")
    for root in roots:
        if not root:
            continue
        try:
            path = Path(root).resolve()
            if str(path).isascii():
                return tempfile.TemporaryDirectory(dir=path, prefix="flightlab-")
        except OSError:
            continue
    raise RuntimeError(
        "Irrlicht needs a writable ASCII path. Set FLIGHTLAB_RENDER_TEMP "
        "to an existing writable folder whose full path contains only ASCII."
    )


@contextmanager
def render_workspace(atlas):
    """Use only in the standalone viewer process. Restore cwd before cleanup."""
    atlas = Path(atlas).resolve()
    if not atlas.is_file():
        raise FileNotFoundError(f"Missing atlas {atlas}. Run ChronoFlight.cmd to build it.")
    with _scratch(atlas.parent) as work, chdir(work):
        shutil.copyfile(atlas, "instruments.png")
        yield


def save_frame(write_image, destination):
    """Only publish a completed frame. The destination may be on another volume."""
    destination = Path(destination).resolve()
    local = Path(f"{uuid.uuid4().hex}.png")
    write_image(local.name)
    if not local.is_file():
        raise OSError(f"Irrlicht did not produce a frame for {destination}")
    data = local.read_bytes()
    if not (
        data.startswith(b"\x89PNG\r\n\x1a\n")
        and data.endswith(b"\x00\x00\x00\x00IEND\xae\x42\x60\x82")
    ):
        raise OSError(f"Incomplete PNG from Irrlicht for {destination}")
    with tempfile.TemporaryDirectory(dir=destination.parent, prefix=".frame-") as staging:
        pending = Path(staging) / "frame.png"
        pending.write_bytes(data)
        pending.replace(destination)
