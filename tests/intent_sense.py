"""FLY-007 synthetic input bytes and independent hand vectors (§12.4.9)."""
import argparse
from hashlib import sha256
from itertools import product, zip_longest
import math
from pathlib import Path
import struct

from intent_choice import check_cue
from intent_design import fields


def single(value):
    if type(value) not in (float, int):
        raise ValueError("expected a real number")
    try:
        rounded, = struct.unpack("<f", struct.pack("<f", value))
    except (OverflowError, struct.error) as error:
        raise ValueError("outside binary32 range") from error
    if not math.isfinite(rounded):
        raise ValueError("nonfinite binary32 value")
    return rounded or 0.0


VERSION = "FLY-007/sense-draft-v1"
BANK, AZ, EL = (single(math.pi/n) for n in (1, 3, 6))


def bearing(marker):
    if not isinstance(marker, dict) or type(marker.get("Visible")) is not bool:
        raise ValueError("expected visibility flag")
    if not marker["Visible"]:
        fields(marker, ("Visible",), "hidden marker")
        return b"\x00"
    fields(marker, ("Visible", "Azimuth", "Elevation"), "visible marker")
    az, el = single(marker["Azimuth"]), single(marker["Elevation"])
    if abs(az) > AZ or abs(el) > EL:
        raise ValueError("outside synthetic field of view")
    return struct.pack("<Bff", 1, az, el)


def encode(obs, cue, tick):
    """Consume one current observation and an explicit receipt. Exclude all envelope fields."""
    check_cue(cue)
    fields(obs, ("Version", "Tick", "Self", "Tower", "Arch"), "observation")
    if (obs["Version"] != VERSION or type(tick) is not int or tick < 0 or tick % 6
            or type(obs["Tick"]) is not int or obs["Tick"] != tick):
        raise ValueError("wrong version or sampling time")
    own = obs["Self"]
    fields(own, ("Bank", "BodyRate"), "local input")
    rate = own["BodyRate"]
    fields(rate, ("Y", "Z"), "body rates")
    bank = single(own["Bank"])
    if abs(bank) > BANK:
        raise ValueError("invalid bank angle")
    local = struct.pack("<fff", bank, single(rate["Y"]), single(rate["Z"]))
    return bytes(cue)+local+bearing(obs["Tower"])+bearing(obs["Arch"])


def observation(tick, tower, arch):
    def marker(code):
        if code == "H":
            return dict(Visible=False)
        az, el = {"C": (0, 0), "L": (-AZ, EL), "R": (AZ, -EL)}[code]
        return dict(Visible=True, Azimuth=az, Elevation=el)

    return dict(Version=VERSION, Tick=tick, Self=dict(Bank=.25, BodyRate=dict(Y=-.125, Z=.5)),
                Tower=marker(tower), Arch=marker(arch))


def probes():
    for tick, cue, tower, arch in product((0, 6), ([1, 0], [0, 1], [0, 0]), "HCLR", "HCLR"):
        yield observation(tick, tower, arch), cue, tick
    limits = (("Self", "Bank", BANK), ("Tower", "Azimuth", AZ), ("Tower", "Elevation", EL),
              ("Arch", "Azimuth", AZ), ("Arch", "Elevation", EL))
    for group, field, limit in limits:
        bits, = struct.unpack("<I", struct.pack("<f", limit))
        for sign, offset in product((1, -1), (-1, 0, 1)):
            obs = observation(0, "C", "C")
            neighbor, = struct.unpack("<f", struct.pack("<I", bits+offset))
            obs[group][field] = sign*neighbor
            yield obs, [1, 0], 0


def hand_vectors():
    """Independent byte table. No encoder, float conversion or probe generator."""
    markers = {"H": "00", "C": "010000000000000000",
               "L": "01920a86bf920a063f", "R": "01920a863f920a06bf"}
    own = "0000803e000000be0000003f"
    for t in (0, 6):
        for cue in ("0100", "0001", "0000"):
            for a, left in markers.items():
                for b, right in markers.items():
                    yield f"tick {t} cue {cue} {a}{b}", cue+own+left+right
    base = bytes.fromhex("0100"+own+markers["C"]*2)
    for name, pos, word in (("Bank", 2, 0x40490fdb), ("Tower.Az", 15, 0x3f860a92),
                            ("Tower.El", 19, 0x3f060a92), ("Arch.Az", 24, 0x3f860a92),
                            ("Arch.El", 28, 0x3f060a92)):
        for sign in (0, 0x80000000):
            for offset in (-1, 0, 1):
                bits = (word+offset) | sign
                changed = base[:pos]+bits.to_bytes(4, "little")+base[pos+4:]
                yield f"{name} {bits:08x}", "reject" if offset == 1 else changed.hex()


def verify(raw):
    for number, (actual, ref) in enumerate(zip_longest(raw.splitlines(keepends=True), hand_vectors()), 1):
        if ref is None:
            raise ValueError(f"unexpected line {number}")
        label, expected = ref
        if actual != (expected+"\n").encode("ascii"):
            raise ValueError(f"input byte mismatch on line {number}: {label}")


def report():
    lines = []
    for obs, cue, tick in probes():
        try:
            line = encode(obs, cue, tick).hex()
        except ValueError:
            line = "reject"
        lines.append(line)
    raw = ("\n".join(lines)+"\n").encode("ascii")
    verify(raw)
    return raw


def write(path):
    raw = report()
    with path.open("xb") as stream:
        stream.write(raw)
    if path.read_bytes() != raw:
        raise ValueError("saved input bytes changed")
    return raw


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="create a new synthetic vector file")
    mode.add_argument("--verify", type=Path, help="check Python or C# output against hand vectors")
    args = parser.parse_args()
    if args.verify:
        data = args.verify.read_bytes()
        verify(data)
    else:
        data = write(args.write) if args.write else report()
    print("PASS FLY-007 synthetic input: 96 grid, 20 boundary, 10 rejected", sha256(data).hexdigest())
