"""Compare AF-05 full-prefix and incremental verification on fixed synthetic records."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_checkpoint import Session
from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from exploration_readout import PLAN, check_plan
from exploration_segment_storage import inventory
from exploration_segments import Boundary, encode


def synthetic(sign):
    """Reconstruct the registered schedule by window index, independently of batches()."""
    inputs = []
    for i in range(4099):
        units = 4
        if 2 <= i < 2050:
            units = None if i % 2 == 0 else 4
        elif 2050 <= i < 4098:
            units = (None, 0, 1, 2, 3, 6, 8, -4)[(i-2050) % 8]
        frame = dict(Window=i, Tick=i*6, Observed=units is not None)
        if units is not None:
            frame["Bank"] = units*sign/16
        inputs.append(frame)
    return inputs


class Metered(list):
    """Count actual frame deliveries as the verifier iterates over its input."""

    def __init__(self, inputs, start, stop, counts):
        super().__init__(inputs[start:stop])
        self.start = start
        self.counts = counts
        self.reads = 0

    def __iter__(self):
        for i, frame in enumerate(super().__iter__(), self.start):
            self.counts[i] += 1
            self.reads += 1
            yield frame


def totals(counts):
    reads = sum(counts)
    unique = sum(n > 0 for n in counts)
    return dict(Reads=reads, Unique=unique, Repeated=reads-unique, Maximum=max(counts))


def probe(live, full, incremental, frame):
    """Continue all three sessions for exactly one window after a nonfinal cut."""
    expected = live.commit(frame)
    if len(expected[1]) != 12:
        raise ValueError("incomplete reference readouts")
    for restored in (full, incremental):
        restored.resume()
        if (canonical(restored.commit(frame)) != canonical(expected)
                or restored.checkpoint() != live.checkpoint()):
            raise ValueError(f"continuation mismatch at window {frame['Window']}")
    return sha256(encode(expected)).hexdigest()


def compare(folder, inputs, width):
    n = len(inputs)
    full_counts, incremental_counts = [0]*n, [0]*n
    live, boundary = Session(), Boundary()
    segments = []
    readouts = 0
    for start, stop, name in inventory(folder, n, width):
        raw = (folder/name).read_bytes()
        chunk = Metered(inputs, start, stop, incremental_counts)
        boundary = boundary.follow(raw, chunk, stop)
        checkpoint = encode(json.loads(raw, object_pairs_hook=unique_keys)["Checkpoint"])
        prefix = Metered(inputs, 0, stop, full_counts)
        full = Session.restore(checkpoint, prefix)
        if prefix.reads != stop or chunk.reads != stop-start:
            raise ValueError(f"unexpected verification reads for {name}")

        # The previous probe already advanced the live reference by one window.
        while live.window < stop:
            live.commit(inputs[live.window])
        if not (live.checkpoint() == checkpoint == full.checkpoint() == boundary.checkpoint):
            raise ValueError(f"checkpoint mismatch at {name}")
        digest = None
        if stop < n:
            digest = probe(live, full, boundary.session(), inputs[stop])
            readouts += 12
        segments.append(dict(Start=start, Stop=stop, FullReads=prefix.reads, IncrementalReads=chunk.reads,
                             SegmentFileSHA256=sha256(raw).hexdigest(),
                             CheckpointSHA256=sha256(checkpoint).hexdigest(),
                             ProbeWindow=stop if stop < n else None, ProbeSHA256=digest))
    if any(count != 1 for count in incremental_counts) or any(count < 1 for count in full_counts):
        raise ValueError("missing or revisited window")
    return dict(Full=totals(full_counts), Incremental=totals(incremental_counts),
                ProbeReadouts=readouts, Segments=segments)


def audit(folder):
    check_plan()
    names = {"positive-127", "positive-512", "negative-127", "negative-512"}
    paths = list(folder.iterdir())
    if ({p.name for p in paths} != names
            or any(not p.is_dir() or p.resolve() != folder.resolve()/p.name for p in paths)):
        raise ValueError("unexpected recording folders")
    groups = {}
    for sign, label in ((1, "positive"), (-1, "negative")):
        inputs = synthetic(sign)
        ends = set()
        for width in (127, 512):
            name = f"{label}-{width}"
            group = compare(folder/name, inputs, width)
            groups[name] = group
            ends.add(group["Segments"][-1]["CheckpointSHA256"])
        if len(ends) != 1:
            raise ValueError(f"final state depends on segment width for {label}")
    segments = sum(len(g["Segments"]) for g in groups.values())
    probes = sum(g["ProbeReadouts"] for g in groups.values())
    if segments != 84 or probes != 960:
        raise ValueError("unexpected segment or probe count")
    return dict(Format="FLY-003/af-05-segment-audit-v1", Plan=PLAN, Segments=segments,
                ProbeReadouts=probes, FullReads=sum(g["Full"]["Reads"] for g in groups.values()),
                IncrementalReads=sum(g["Incremental"]["Reads"] for g in groups.values()), Groups=groups)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print("PASS AF-05 segment audit", save(audit(args.folder), args.output))
