"""FLY-007 §12.4.25. Read back synthetic payloads separately from their outer evidence."""
import argparse
import json
import math
from pathlib import Path
import struct

from exploration_drive_audit import unique_keys
import intent_sense as sense
import intent_sense_clock as samples


def decode(data):
    """Decode a canonical sense-draft-v1 payload. No clock or source can be inferred."""
    if type(data) is not bytes or len(data) not in (16, 24, 32) or data[:2] not in (
            b"\x00\x00", b"\x01\x00", b"\x00\x01"):
        raise ValueError("invalid payload length or cue")
    offset = 2

    def number(limit=math.inf):
        nonlocal offset
        if offset+4 > len(data):
            raise ValueError("missing scalar")
        value, = struct.unpack_from("<f", data, offset)
        offset += 4
        if not math.isfinite(value) or abs(value) > limit or (value == 0 and math.copysign(1, value) < 0):
            raise ValueError("invalid scalar or noncanonical zero")
        return value

    def marker():
        nonlocal offset
        if offset >= len(data) or data[offset] not in (0, 1):
            raise ValueError("missing or invalid visibility flag")
        visible = data[offset]
        offset += 1
        if not visible:
            return dict(Visible=False)
        return dict(Visible=True, Azimuth=number(sense.AZ), Elevation=number(sense.EL))

    own = dict(Bank=number(sense.BANK), BodyRate=dict(Y=number(), Z=number()))
    result = dict(Cue=list(data[:2]), Self=own, Tower=marker(), Arch=marker())
    if offset != len(data):
        raise ValueError("trailing payload data")
    return result


class PayloadMismatch(ValueError):
    """The data are well formed but differ from the expected sample."""


def check_payload(data, expected):
    fields = decode(data)
    if data != expected:
        raise PayloadMismatch("sample payload mismatch")
    return fields


def _legal_bits(data):
    # Separate fixed layouts and unsigned magnitude comparisons, no float decoding.
    layout = {
        (16, 0): (15, 0, ()), (24, 0): (15, 1, (16,)),
        (24, 1): (23, 0, (15,)), (32, 1): (23, 1, (15, 24)),
    }.get((len(data), data[14]))
    if layout is None or int.from_bytes(data[:2], "little") not in (0, 1, 256):
        return False
    flag, value, angles = layout
    if data[flag] != value:
        return False
    limits = {2: 0x40490fdb, 6: 0x7f7fffff, 10: 0x7f7fffff}
    for pos in angles:
        limits[pos] = 0x3f860a92
        limits[pos+4] = 0x3f060a92
    for pos, limit in limits.items():
        bits = int.from_bytes(data[pos:pos+4], "little")
        if bits == 0x80000000 or (bits & 0x7fffffff) > limit:
            return False
    return True


def _changes(data):
    for end in range(len(data)):
        try:
            decode(data[:end])
        except ValueError:
            continue
        raise ValueError(f"accepted {end}-byte prefix")
    invalid = 0
    for i, byte in enumerate(data):
        for bit in range(8):
            changed = data[:i]+bytes([byte ^ (1 << bit)])+data[i+1:]
            try:
                check_payload(changed, data)
            except PayloadMismatch:
                valid = True
            except ValueError:
                valid = False
            else:
                raise ValueError("changed payload matched the original sample")
            if valid != _legal_bits(changed):
                raise ValueError(f"bit check disagrees at byte {i}, bit {bit}")
            invalid += not valid
    return invalid


def _expected(obs, cue):
    return dict(Cue=cue, Self=obs["Self"], Tower=obs["Tower"], Arch=obs["Arch"])


def vectors(raw):
    sense.verify(raw)
    decoded = rejected = prefixes = invalid = 0
    for i, (line, (obs, cue, _)) in enumerate(zip(raw.splitlines(), sense.probes(), strict=True)):
        if line == b"reject":
            rejected += 1
            continue
        data = bytes.fromhex(line.decode("ascii"))
        if decode(data) != _expected(obs, cue):
            raise ValueError(f"wrong decoded fields on line {i+1}")
        decoded += 1
        if i < 96:
            prefixes += len(data)
            invalid += _changes(data)
    return dict(Decoded=decoded, RejectMarkers=rejected, Prefixes=prefixes,
                Flips=8*prefixes, Invalid=invalid, ValidChanges=8*prefixes-invalid)


def windows(directory, raw, saved=None):
    # Verify the enclosing reports first, including time, identity and all input bytes.
    if saved is None:
        report = samples.report(directory, raw)
    else:
        samples.verify(directory, raw, saved)
        report = json.loads(saved, object_pairs_hook=unique_keys)
    probes = json.loads(raw, object_pairs_hook=unique_keys)["Checks"]
    seen = {}
    sampled = absent = size = 0
    for probe, row in zip(probes, report["Checks"], strict=True):
        for w, payload in zip(probe["Windows"], row["Inputs"], strict=True):
            if w["Sampled"] is None:
                if payload is not None:
                    raise ValueError("unexpected input for unsampled window")
                absent += 1
                continue
            data = bytes.fromhex(payload)
            if decode(data) != _expected(samples.observation(w["Sampled"]), w["Delivered"]):
                raise ValueError(f"{row['Case']} window {w['Window']}: wrong decoded sample")
            seen.setdefault(data, set()).add(row["Case"])
            sampled += 1
            size += len(data)
    return dict(Sampled=sampled, Absent=absent, Bytes=size, Distinct=len(seen),
                SharedAcrossCases=sum(len(cases) > 1 for cases in seen.values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved synchronous evidence directory")
    parser.add_argument("clock", type=Path, help="saved clock review")
    parser.add_argument("--vectors", type=Path, help="read saved Python or C# hand vectors")
    parser.add_argument("--samples", type=Path, help="read saved sample report instead of replay")
    args = parser.parse_args()
    grid = vectors(args.vectors.read_bytes() if args.vectors else sense.report())
    bound = windows(args.directory, args.clock.read_bytes(), args.samples.read_bytes() if args.samples else None)
    print("PASS FLY-007 synthetic decoding", grid, bound)
