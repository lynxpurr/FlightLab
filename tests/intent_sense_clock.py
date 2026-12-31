"""FLY-007 draft input bytes only at verified sampling events (§12.4.10)."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
import intent_clock_review as clock
import intent_sense as sense
from intent_timing import Receiver


def observation(tick):
    """Two hand observations. No case identity, task, other window or outcome."""
    if tick == 0:
        return sense.observation(0, "L", "R")
    if tick == 6:
        obs = sense.observation(6, "H", "C")
        obs["Self"] = dict(Bank=-.25, BodyRate=dict(Y=.125, Z=-.5))
        return obs
    raise ValueError("unexpected sampling time")


def reference(record, probe):
    """Direct time comparisons and hand-entered little-endian bytes, without the encoder."""
    first = "0000803e000000be0000003f01920a86bf920a063f01920a863f920a06bf"
    second = "000080be0000003e000000bf00010000000000000000"
    log = record["Log"]
    inputs = [bytes(log[1]["Cue"]).hex()+first]
    if record["EndStep"] > 6:
        arrival = probe["Windows"][1]["Sent"]+probe["Delay"]
        usable = arrival <= min(6, probe["Through"])
        inputs.append(bytes(log[4]["Cue"]).hex()+second if usable else None)
    return inputs


def replay(receiver, record, probe, sent):
    windows = probe["Windows"]
    inputs = [None]*len(windows)

    def sample(tick, delivered):
        if type(tick) is not int or tick not in range(0, 6*len(windows), 6):
            raise ValueError(f"{record['Case']}: unexpected sample time")
        i = tick//6
        if (inputs[i] is not None or windows[i]["Sampled"] != tick
                or canonical(delivered) != canonical(windows[i]["Delivered"])):
            raise ValueError(f"{record['Case']} window {i}: unexpected sample")
        inputs[i] = sense.encode(observation(tick), delivered, tick).hex()

    observed = clock.replay(receiver, record, probe["Through"], sent, probe["Delay"], on_sample=sample)
    clock.check_windows(probe, observed)
    return inputs


def report(directory, raw, *, simulate=True):
    records, checked = clock.verified_records(directory, raw)
    receiver = Receiver() if simulate else None
    rows = []
    for probe in checked["Checks"]:
        name = probe["Case"]
        record = records[name]
        windows = probe["Windows"]
        sent = windows[1]["Sent"] if len(windows) > 1 else None
        expected = reference(record, probe)
        inputs = replay(receiver, record, probe, sent) if simulate else expected
        for i, (actual, wanted) in enumerate(zip(inputs, expected, strict=True)):
            if actual != wanted:
                w = windows[i]
                where = clock.location(name, i, w["Sent"], w["Received"])
                raise ValueError(f"{where}: draft input mismatch")
        rows.append(dict(Case=name, Through=probe["Through"], Sent=sent, Delay=probe["Delay"], Inputs=inputs))

    pair = checked["Pair"]
    if rows[pair["Normal"]]["Inputs"][1] is None or rows[pair["Control"]]["Inputs"][1] is not None:
        raise ValueError("invalid one-sided sample pair")
    samples = [bytes.fromhex(v) for r in rows for v in r["Inputs"] if v is not None]
    counts = dict(Checks=len(rows), First=sum(r["Inputs"][0] is not None for r in rows),
                  Second=sum(len(r["Inputs"]) == 2 and r["Inputs"][1] is not None for r in rows),
                  Missing=sum(r["Inputs"].count(None) for r in rows),
                  Bytes=sum(map(len, samples)), Distinct=len(set(samples)))
    if counts != dict(Checks=33, First=33, Second=16, Missing=16, Bytes=1440, Distinct=6):
        raise ValueError("input counts disagree with §12.4.10")
    return dict(Format="FLY-007/sense-clock-v1", ClockSHA256=sha256(raw).hexdigest(),
                EvidenceSHA256=checked["EvidenceSHA256"], Totals=counts, Checks=rows, Pair=pair)


def verify(directory, raw, saved):
    actual = json.loads(saved, object_pairs_hook=unique_keys)
    expected = report(directory, raw, simulate=False)
    if canonical(actual) == canonical(expected):
        return
    rows = actual.get("Checks") if isinstance(actual, dict) else None
    if isinstance(rows, list):
        for row, ref in zip(rows, expected["Checks"]):
            inputs = row.get("Inputs") if isinstance(row, dict) else None
            if not isinstance(inputs, list) or len(inputs) != len(ref["Inputs"]):
                raise ValueError(f"{ref['Case']}: invalid saved window count")
            for i, (got, wanted) in enumerate(zip(inputs, ref["Inputs"])):
                if got != wanted:
                    raise ValueError(f"{ref['Case']} window {i}: incorrect saved input")
    raise ValueError("incorrect saved sample metadata or source")


def write(directory, raw, output):
    if output.resolve().is_relative_to(directory.resolve()):
        raise ValueError("keep the input report outside the synchronous evidence directory")
    digest = save(report(directory, raw), output)
    verify(directory, raw, output.read_bytes())
    return digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved synchronous evidence directory")
    parser.add_argument("clock", type=Path, help="independently checked clock review")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="save to a new file and verify")
    mode.add_argument("--verify", type=Path, help="reconstruct by times and literal bytes without replay")
    args = parser.parse_args()
    source = args.clock.read_bytes()
    if args.verify:
        verify(args.directory, source, args.verify.read_bytes())
        print("PASS FLY-007 independent sample input check")
    elif args.write:
        print("PASS FLY-007 sample input SHA256", write(args.directory, source, args.write))
    else:
        print("PASS FLY-007 synthetic sample inputs", report(args.directory, source)["Totals"])
