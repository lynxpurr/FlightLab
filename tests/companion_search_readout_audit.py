"""Validate first-search-only readout swaps against unmodified MA-04 controls."""
import argparse
from collections import Counter
from pathlib import Path

from companion_audit import read, require
from companion_channels_audit import decode, delivery, encode, sign
from companion_clock_alignment import align, controls, events
from companion_coefficients_audit import compare_runs
from companion_recovery_audit import PROTOCOL, difference, references, save, tail, verify_vertical
from companion_recovery_trials import member, verify_geometry
from companion_quantization_audit import steering


def schedule(log, *, windows=PROTOCOL["SelectedWindows"]):
    # Reconstruct the intervals from visibility, independently of the C# pilot.
    times = events(log, windows=windows)
    loss, back = times["Lost"], times["Returned"]
    due = None if back is None else back+6*windows
    first = last = side = None
    for row in log:
        t = row["Tick"]
        marker = row["Delivered"]
        if marker["Visible"]:
            side = sign(marker["Azimuth"])
            last = t
            if first is None:
                first = side
        search = None
        if not marker["Visible"] and last is not None and t-last <= 3600 and (due is None or t < due):
            search = side
        turn = -first if back is not None and back <= t < due else None
        exchanged = loss is not None and loss <= t < loss+3600 and (back is None or t < back)
        require(not exchanged or search is not None, "exchange outside search")
        yield search, turn, exchanged


def verify_seat(log, frames, seat, pilot, weights, delay=None, mix=None, *,
                windows=PROTOCOL["SelectedWindows"], exchange=True):
    require(mix in (None, "TQ", "DC"), "unknown search factor")

    def crossed(signal, pulses, _):
        q = [(a-b)/8 for a, b in zip(pulses[:10:2], pulses[1:10:2])]
        require(q[:2] == signal[:2] and q[0] in (-1, 0, 1), "search symbol")
        return steering(q, None) if mix == "TQ" else steering(signal[:5], weights)

    require(len(log) == (len(frames)+4)//6, "search seat length")
    back = events(log, windows=windows)["Returned"]
    due = None if delay is None or back is None else back + 6*delay
    changed = 0
    for row, (search, turn, active) in zip(log, schedule(log, windows=windows), strict=True):
        exchanged = active and exchange
        marker = delivery(row["Original"], "Full")
        require(marker == row["Delivered"], "search marker")
        direct = (pilot == "Direct") != exchanged
        mask = due is not None and due <= row["Tick"] < due+120
        values = encode(row["Own"], marker, "Bearing" if mask else "Full", search)
        decode(row, values, weights if direct else None, turn, crossed if exchanged and mix else None)
        verify_vertical(row)
        require(row["Own"]["Height"] == frames[row["Tick"]][1 if seat == "A" else 5], "search seat height")
        changed += exchanged
    return changed


def verify(row, entry, basis, outcome, weights, delay=None, mix=None):
    data, frames = row["Sample"], row["Geometry"]
    key = basis["Key"] + "-SearchReadout" + (f"-{mix}" if mix else "")
    if delay is not None:
        require(delay in PROTOCOL["Delays"], "unexpected delay")
        key += f"-{delay}-Bearing-Gap-20"
    end = entry["End"]
    require(entry["Key"] == data["Key"] == key and entry["Steps"] == len(frames)-1 and
            end in ("Complete", "Contact", "Boundary", "Fault"), "search flight")
    verify_geometry(data, frames, basis["Layout"])
    counts = {s: verify_seat(data[s], frames, s, basis["Pilot"], weights, delay, mix) for s in "AB"}
    expected = dict(Key=key, ReturnA=events(data["A"])["Returned"], ReturnB=events(data["B"])["Returned"],
                    MeetsLimit=tail(data, end)["Pass"])
    if mix is not None:
        expected.update(Mix=mix, Delay=delay, GapWindows=20 if delay else 0)
    elif delay is not None:
        expected.update(Delay=delay, GapWindows=20)
    require(outcome == expected, "search outcome")
    return data | dict(Frames=frames, End=end), counts


def compare_event(x, y, a, b):
    # The first trajectory here is always the intervention, even when it
    # launched with the teacher. Preserve both physical time comparisons.
    point = align(x, y, a, b)
    return dict(ExchangeTick=a, OriginalTick=b, TickDelta=point["TickDelta"],
                ExchangeDistance=point["DirectDistance"], OriginalDistance=point["TeacherDistance"],
                Own=point["Own"], AtExchange=point["AtDirect"], AtOriginal=point["AtTeacher"],
                OriginalDrift=point["TeacherDrift"], ExchangeDrift=point["DirectDrift"],
                SignReversal=point["SignReversal"])


def compare(original, changed, counts):
    clocks = {s: (events(changed[s]), events(original[s])) for s in "AB"}
    first = min((c["Lost"] for pair in clocks.values() for c in pair if c["Lost"] is not None), default=None)
    if first is None:
        require(all(original[k] == changed[k] for k in ("Frames", "A", "B", "End")), "change without loss")
    else:
        require(any(x["Lost"] == y["Lost"] == first for x, y in clocks.values()), "first loss mismatch")
    before = tail(original, original["End"])
    after = tail(changed, changed["End"])
    report = dict(Original=before, Exchange=after, SwitchedWindows=counts,
                  MarginChange=difference(after["Margin"], before["Margin"]),
                  FirstLoss=first, AgainstOriginal=compare_runs(original, changed, first or 0))
    for seat, (x, y) in clocks.items():
        report[seat] = {k: compare_event(changed["Distance"], original["Distance"], x[k], y[k]) for k in x}
    return report


def journal(model, trials, stage):
    s = read(trials / "summary.json")
    mixes = ("TQ", "DC") if stage == "search-factors" else (None,)
    delays = {"search-readout": [None], "search-gaps": PROTOCOL["Delays"],
              "search-factors": [None, *PROTOCOL["Delays"]]}[stage]
    entries = s["Entries"]
    require(s["Format"] == f"FLY-004/ma-04-turns-{stage}-v1" and s["SearchLimit"] == 600 and
            all(s[k] == v for k, v in PROTOCOL.items() if k != "Delays") and
            s["Flights"] == len(entries) == 28*len(mixes)*len(delays), "search protocol")
    weights = read(model / "candidate.json", PROTOCOL["FrozenCandidate"])["CountReadout"]
    require(s["Steps"] == sum(e["Steps"] for e in entries) and
            s["Ends"] == Counter(e["End"] for e in entries), "search totals")
    with (trials / "samples.jsonl.gz").open("rb") as stream:
        expected = ((b, m, d) for b in references() for m in mixes for d in delays)
        for (basis, mix, delay), entry, outcome in zip(expected, entries, s["Outcomes"], strict=True):
            require(entry["Bytes"] > 0, "empty search member")
            data = member(stream.read(entry["Bytes"]))
            run, counts = verify(data, entry, basis, outcome, weights, delay, mix)
            yield basis, mix, delay, run, counts
        require(stream.read(1) == b"", "trailing search samples")


def flights(model, trials, *, gaps=False):
    stage = "search-gaps" if gaps else "search-readout"
    for basis, _, delay, run, counts in journal(model, trials, stage):
        yield basis, delay, run, counts


def audit(model, gaps, recovery, trials):
    protocol = {k: v for k, v in PROTOCOL.items() if k != "Delays"}
    pairs = []
    old = controls(model, gaps, recovery)
    for (basis, _, changed, counts), (layout, pilot, original) in zip(flights(model, trials), old, strict=True):
        require((layout, pilot) == (basis["Layout"]["Name"], basis["Pilot"]), "search reference order")
        pairs.append(dict(Layout=layout, Pilot=pilot, OriginalKey=original["Key"], ExchangeKey=changed["Key"],
                          **compare(original, changed, counts)))
    steps = sum(p["Exchange"]["Steps"] for p in pairs)
    ends = Counter(p["Exchange"]["End"] for p in pairs)
    missing = {k: sum(p[seat][k]["ExchangeTick"] is None for p in pairs for seat in "AB")
               for k in ("Lost", "Returned", "Released")}
    return dict(Format="FLY-004/ma-04-search-readout-audit-v1", **protocol, SearchLimit=600,
                Flights=len(pairs), Steps=steps, Rows=2*len(pairs), Pairs=pairs, MissingSeats=missing,
                Ends={k: ends[k] for k in ("Complete", "Boundary", "Contact", "Fault")})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("model", "gaps", "recovery", "trials", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    save(audit(args.model, args.gaps, args.recovery, args.trials), args.output)
