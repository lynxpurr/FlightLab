"""Review §12.4.8 synthetic delivery clocks against a verified synchronous directory."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_design import read_design
import intent_evidence as evidence
from intent_timing import Receiver

DEV = "Dev.G3.e.ATower.101."
MODES = ("Normal.AL", "Shuffle.AL", "Silent.AL", "Free.-L")
PROBES = ((5, 0), (5, 1), (5, 2), (6, 6))


def location(name, window, sent, received):
    return f"{name} window {window} sent={sent} received={received}"


def replay(receiver, record, through, sent, delay, *, on_sample=None):
    """Walk ticks in order. Read only current observations, never score or extend the trace."""
    end = record["EndStep"]
    if type(through) is not int or through > end or through not in (6, 8, 12):
        raise ValueError(f"{record['Case']}: invalid observation horizon")
    if end == 6:
        if sent is not None or delay is not None:
            raise ValueError(f"{record['Case']}: second window after termination")
    elif through == 6 or type(sent) is not int or type(delay) is not int or (sent, delay) not in PROBES:
        raise ValueError(f"{record['Case']}: invalid second window probe")

    epoch = receiver.reset()
    log = record["Log"]
    windows = []
    for i, deadline in enumerate(range(0, end, 6)):
        start = sent if i else 0
        arrival = start+delay if i else 0
        window = dict(Window=i, Sent=start, Intended=log[3*i]["Cue"], Received=None, Source=None,
                      Delivered=None, Status="Unseen", Sampled=None, SampleSHA256=None)
        windows.append(window)
        try:
            receiver.issue(epoch, i, start)
            for tick in range(start, through+1):
                if tick == arrival:
                    receipt = log[3*i+1]
                    window.update(Received=tick, Source=receipt["Source"], Delivered=receipt["Cue"])
                    if tick > deadline:
                        window["Status"] = "Late"
                        break
                    receiver.receive(epoch, i, tick, receipt["Cue"])
                if tick == deadline:
                    frame = log[3*i+2]["Frame"]
                    obs = {k: v for k, v in frame.items() if k != "Cue"}
                    try:
                        raw = receiver.sample(epoch, obs)
                    except TimeoutError:
                        continue  # Only the observer can see a later receipt.
                    if raw != canonical(frame).encode():
                        raise ValueError("sampled bytes changed")
                    window.update(Status="OnTime", Sampled=tick, SampleSHA256=sha256(raw).hexdigest())
                    if on_sample is not None:
                        on_sample(tick, window["Delivered"].copy())
                    break
        except ValueError as error:
            where = location(record["Case"], i, start, window["Received"])
            raise ValueError(f"{where}: {error}") from error
    return windows


def reference(record, result, through, sent, delay):
    """Intersect delivery and observer intervals using the verified original sample hashes."""
    windows = []
    for i, digest in enumerate(result["SampleSHA256"]):
        issue, receipt, sample = record["Log"][3*i:3*i+3]
        start = sent if i else issue["Tick"]
        arrival = start+delay if i else receipt["Tick"]
        seen = arrival <= through
        usable = seen and arrival <= sample["Tick"]
        windows.append(dict(Window=i, Sent=start, Intended=issue["Cue"],
                            Received=arrival if seen else None, Source=receipt["Source"] if seen else None,
                            Delivered=result["Delivered"] if seen else None,
                            Status="OnTime" if usable else ("Late" if seen else "Unseen"),
                            Sampled=sample["Tick"] if usable else None, SampleSHA256=digest if usable else None))
    return windows


def probes():
    for mode in MODES:
        for sent, delay in PROBES:
            for through in (8, 12):
                yield DEV+mode, through, sent, delay
    yield DEV+"Normal.BL", 6, None, None


def pair(rows):
    """Refer to two checks by index. A late observer receipt doesn't qualify for comparison."""
    def select(case, delay):
        index, = [i for i, r in enumerate(rows) if r["Case"] == DEV+case and r["Through"] == 12
                  and r["Delay"] == delay and r["Windows"][1]["Sent"] == 5]
        return index, rows[index]["Windows"][1]

    normal, a = select("Normal.AL", 1)
    control, b = select("Shuffle.AL", 2)
    left, right = a["Sampled"] is not None, b["Sampled"] is not None
    status = {(True, True): "Both", (True, False): "OnlyNormal",
              (False, True): "OnlyControl", (False, False): "Neither"}[left, right]
    return dict(Normal=normal, Control=control, Window=1, Status=status,
                Changed=a["Delivered"] != b["Delivered"] if left and right else None)


def check_windows(row, actual):
    expected = row["Windows"]
    for i, w in enumerate(expected):
        if not isinstance(actual, list) or i >= len(actual) or canonical(actual[i]) != canonical(w):
            where = location(row["Case"], i, w["Sent"], w["Received"])
            raise ValueError(f"{where}: clock mismatch through {row['Through']}")
    if len(actual) != len(expected):
        raise ValueError(f"{row['Case']}: unexpected window {len(expected)} after termination")


def check(actual, expected):
    """Reject every difference, including extra fields and type substitutions."""
    if canonical(actual) == canonical(expected):
        return
    rows = actual.get("Checks") if isinstance(actual, dict) else None
    if not isinstance(rows, list) or len(rows) != len(expected["Checks"]):
        raise ValueError("missing or extra clock checks")
    for row, ref in zip(rows, expected["Checks"], strict=True):
        if canonical(row) == canonical(ref):
            continue
        windows = row.get("Windows") if isinstance(row, dict) else None
        check_windows(ref, windows)
        raise ValueError(f"{ref['Case']}: incorrect clock trace metadata")
    raise ValueError("clock report metadata, totals or pair mismatch")


def _inputs(directory):
    batch, audit = evidence.verified_inputs(directory, read_design(), evidence.example())
    records = {r["Record"]["Case"]: r["Record"] for r in batch["Rows"] if r["Record"]}
    return records, audit


def report(directory, *, simulate=True):
    return _review(*_inputs(directory), simulate=simulate)


def _review(records, audit, *, simulate):
    receiver = Receiver() if simulate else None
    rows = []
    for name, through, sent, delay in probes():
        record = records[name]
        expected = reference(record, audit["Results"][name], through, sent, delay)
        row = dict(Case=name, EndStep=record["EndStep"], Reason=record["Reason"], Through=through,
                   Delay=delay, Windows=expected)
        if simulate:
            observed = replay(receiver, record, through, sent, delay)
            check_windows(row, observed)
            row["Windows"] = observed
        rows.append(row)

    second = [r["Windows"][1]["Status"] for r in rows if len(r["Windows"]) == 2]
    totals = dict(Checks=len(rows), OnTime=second.count("OnTime"), Late=second.count("Late"),
                  Unseen=second.count("Unseen"), FirstOnly=len(rows)-len(second),
                  Samples=sum(w["Sampled"] is not None for r in rows for w in r["Windows"]))
    comparison = pair(rows)
    if (totals != dict(Checks=33, OnTime=16, Late=12, Unseen=4, FirstOnly=1, Samples=49)
            or comparison["Status"] != "OnlyNormal" or comparison["Changed"] is not None):
        raise ValueError("clock checks disagree with §12.4.8")
    return dict(Format="FLY-007/clock-review-v1", EvidenceSHA256=audit["EvidenceSHA256"],
                AuditSHA256=evidence.digest(audit), Totals=totals, Checks=rows, Pair=comparison)


def verified_records(directory, raw):
    """Return the same checked snapshot for subsequent read-only clock probes."""
    actual = json.loads(raw, object_pairs_hook=unique_keys)
    records, audit = _inputs(directory)
    expected = _review(records, audit, simulate=False)
    check(actual, expected)
    return records, expected


def verify(directory, raw):
    verified_records(directory, raw)


def write(directory, output):
    if output.resolve().is_relative_to(directory.resolve()):
        raise ValueError("save the clock review outside the evidence directory")
    result = report(directory)
    digest = save(result, output)
    verify(directory, output.read_bytes())
    return digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved §12.4.7 synthetic evidence directory")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", type=Path, help="create a separate clock report and verify it")
    mode.add_argument("--verify", type=Path, help="recompute a saved report without clock replay")
    args = parser.parse_args()
    if args.verify:
        verify(args.directory, args.verify.read_bytes())
        print("PASS FLY-007 independent clock review")
    elif args.write:
        print("PASS FLY-007 clock report SHA256", write(args.directory, args.write))
    else:
        print("PASS FLY-007 synthetic clock review", report(args.directory)["Totals"])
