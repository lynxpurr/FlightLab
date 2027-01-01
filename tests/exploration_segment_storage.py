"""Publish and resume AF-05 synthetic segment files without overwriting evidence."""
import argparse
import os
from pathlib import Path
import re
from uuid import uuid4

from exploration_readout import check_plan, frames
from exploration_segments import Boundary


def write_payload(out, data):
    if out.write(data) != len(data):
        raise OSError("short segment write")
    out.flush()
    os.fsync(out.fileno())


def publish(path, raw):
    """Link a closed, flushed file into place. The destination must not exist."""
    stage = path.with_name(f".pending-{uuid4().hex}.tmp")
    out = stage.open("xb")
    try:
        with out:
            write_payload(out, raw)
        os.link(stage, path)
    finally:
        stage.unlink(missing_ok=True)


def schedule(windows, width):
    if type(windows) is not int or type(width) is not int or min(windows, width) < 1:
        raise ValueError("invalid recording length or segment width")
    return [(i, min(i+width, windows), f"segment-{i:08d}.json") for i in range(0, windows, width)]


def inventory(folder, windows, width, *, partial=False):
    """Only an explicit recovery may stop before the trusted schedule ends."""
    plan = schedule(windows, width)
    present = set()
    for path in folder.iterdir():
        if not path.is_file() or path.is_symlink():
            raise ValueError("unexpected segment entry")
        if not re.fullmatch(r"\.pending-[0-9a-f]{32}\.tmp", path.name):
            present.add(path.name)
    expected = plan[:len(present)] if partial else plan
    if present != {name for _, _, name in expected}:
        raise ValueError("missing, out-of-order or extra segment files")
    return expected


def recover(folder, inputs, width, *, partial=False):
    boundary = Boundary()
    for start, stop, name in inventory(folder, len(inputs), width, partial=partial):
        boundary = boundary.follow((folder/name).read_bytes(), inputs[start:stop], stop)
    return boundary


def write_chain(folder, inputs, width, *, resume=False):
    plan = schedule(len(inputs), width)
    if resume:
        boundary = recover(folder, inputs, width, partial=True)
    else:
        folder.mkdir()
        boundary = Boundary()
    for start, stop, name in plan:
        if stop <= boundary.window:
            continue
        chunk = inputs[start:stop]
        raw = boundary.build(chunk)
        following = boundary.follow(raw, chunk, stop)
        publish(folder/name, raw)
        boundary = following
    return boundary


def batches():
    for sign, label in ((1, "positive"), (-1, "negative")):
        bank = sign/4
        block = ["H", 0, sign/16, sign/8, 3*sign/16, 3*sign/8, sign/2, -bank]
        inputs = frames([bank]*2 + ["H", bank]*1024 + block*256 + [bank])
        for width in (127, 512):
            yield f"{label}-{width}", inputs, width


def capture(folder, *, resume=False):
    check_plan()
    jobs = list(batches())
    if not resume:
        folder.mkdir()
    present = list(folder.iterdir())
    if (any(not path.is_dir() or path.resolve() != folder.resolve()/path.name for path in present)
            or {p.name for p in present} != {name for name, _, _ in jobs[:len(present)]}):
        raise ValueError("unexpected or missing recording folder")
    for i, (name, inputs, width) in enumerate(jobs):
        if i < len(present)-1:
            recover(folder/name, inputs, width)
        else:
            write_chain(folder/name, inputs, width, resume=i < len(present))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--resume", action="store_true", help="verify the committed prefix and fill its missing tail")
    args = parser.parse_args()
    capture(args.folder, resume=args.resume)
    print("PASS AF-05 long synthetic segments")
