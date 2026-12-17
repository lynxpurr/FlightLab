"""Verify the fixed AF-05 report, then check a supplied replay against raw prefixes."""
import argparse
from collections import defaultdict
from hashlib import sha256
from itertools import product, zip_longest
import json
from pathlib import Path

MODES = ("Off", "Background", "Novelty", "Habituation")
SLOTS = ("Presence", "Positive", "Negative", "Background", "Novelty")
# Unit-gain lookup, independent of the signed encoder under test.
BASE = {"H": (0, 0, 0), -2: (2, 0, 2), -1: (2, 0, 1), 0: (2, 0, 0), 1: (2, 1, 0), 2: (2, 2, 0)}


def count(prefix, target, initial=0):
    # Each suffix with signed sum s constrains the final count to [s, s+3]
    # until saturation fixes it. Intersect backwards, including the empty
    # suffix. Otherwise clamp the incoming count shifted by the net sum.
    low, high, total = 0, 3, 0
    for x in reversed(prefix):
        total += 1 if x == target else -1
        low = max(low, total)
        high = min(high, total+3)
        if low == high:
            return low
    return min(high, max(low, initial+total))


def snapshot(mode, prefix):
    counts = [count(prefix, x) for x in range(-2, 3)] if mode == "Habituation" else [0]*5
    return dict(Window=len(prefix), Previous=prefix[-1] if prefix else "H", Counts=counts)


def reference(mode, prefix):
    """Reconstruct a single row solely from the requested inclusive prefix."""
    i, x = len(prefix)-1, prefix[-1]
    past = prefix[:-1]
    before = snapshot(mode, past)
    gain = 4 if x == "H" else (4, 3, 2, 1)[before["Counts"][x+2]]
    sensory = [gain*unit for unit in BASE[x]]
    background = (1, 0, 0, 0)[i % 4] if mode == "Background" else 0
    novel = mode == "Novelty" and x != "H" and (not past or past[-1] != x)
    return dict(Window=i, Symbol=x, Before=before, After=snapshot(mode, prefix),
                Stimulus=sensory+[background, 8 if novel else 0])


def differences(left, right):
    def summary(flags):
        return dict(FirstWindow=flags.index(True) if any(flags) else None, DifferentWindows=sum(flags))

    rows = list(zip(left, right, strict=True))
    changed = [a["Stimulus"] != b["Stimulus"] for a, b in rows]
    state_only = sum(not diff and a["After"] != b["After"] for diff, (a, b) in zip(changed, rows))
    slots = {name: summary([a["Stimulus"][k] != b["Stimulus"][k] for a, b in rows])
             for k, name in enumerate(SLOTS)}
    return dict(**summary(changed), StateOnlyWindows=state_only, Slots=slots)


def unique_keys(items):
    result = dict(items)
    if len(result) != len(items):
        raise ValueError("duplicate report field")
    return result


def canonical(value):
    # Python equality alone accepts False == 0 and 1.0 == 1.
    return json.dumps(value, sort_keys=True, allow_nan=False)


def verify_fixtures(raw):
    report = json.loads(raw, object_pairs_hook=unique_keys)
    expected = dict(Format="FLY-003/af-05-drive-v1", Hz=20, Slots=list(SLOTS),
                    CountOrder=[-2, -1, 0, 1, 2], Cases=[])
    sequences = [["H"]*8, [0]*8]
    for sign in (1, -1):
        sequences += [[sign]*8, [sign]*4 + [2*sign]*4, [sign, 2*sign]*4,
                      ["H", 0, 0, sign, sign, "H", sign, sign]]
    for symbols in sequences:
        runs = {mode: [reference(mode, symbols[:end]) for end in range(1, 9)] for mode in MODES}
        pairs = {mode: differences(runs["Off"], runs[mode]) for mode in MODES[1:]}
        expected["Cases"].append(dict(Symbols=symbols, Runs=runs, AgainstOff=pairs))
    if canonical(report) != canonical(expected):
        raise ValueError("fixed drive report differs from registered symbols or independent reconstruction")

    cases = report["Cases"]

    def totals(key):
        return {m: sum(c["AgainstOff"][m][key] for c in cases) for m in MODES[1:]}

    return dict(ModeWindows=sum(len(run) for c in cases for run in c["Runs"].values()),
                Pairs=sum(len(c["AgainstOff"]) for c in cases),
                DifferentWindows=totals("DifferentWindows"), StateOnlyWindows=totals("StateOnlyWindows"))


def first_failure(subject, mode, symbols):
    inputs = [dict(Window=i, Symbol=x) for i, x in enumerate(symbols)]
    expected = [reference(mode, symbols[:i+1]) for i in range(len(symbols))]
    rows = []
    try:
        for i, (actual, wanted) in enumerate(zip_longest(subject(mode, inputs), expected)):
            if wanted is None or canonical(actual) != canonical(wanted):
                return rows, dict(Window=i, Actual=actual, Expected=wanted)
            rows.append(actual)
    except (ValueError, TypeError, IndexError, KeyError) as error:
        return rows, dict(Window=len(rows), Error=type(error).__name__)
    return rows, None


def sweep(subject, histories):
    """The supplied replay produces actual rows only. Keep a bounded failure sample."""
    groups = {mode: defaultdict(set) for mode in MODES}
    windows = dict.fromkeys(MODES, 0)
    failures = []
    failed = histories_seen = 0
    for symbols in histories:
        histories_seen += 1
        for mode in MODES:
            actual, failure = first_failure(subject, mode, symbols)
            if failure is not None:
                failed += 1
                if len(failures) < 5:
                    failures.append(dict(Symbols=list(symbols), Mode=mode, **failure))
                continue
            windows[mode] += len(actual)
            for row in actual:
                groups[mode][row["Window"], row["Symbol"]].add(tuple(row["Stimulus"]))
    by_mode = {}
    for mode, values in groups.items():
        sizes = [len(v) for v in values.values()]
        by_mode[mode] = dict(Windows=windows[mode], Groups=len(values),
                             HistorySensitive=sum(n > 1 for n in sizes), MaxDistinct=max(sizes, default=0))
    return dict(Histories=histories_seen, ModeWindows=sum(windows.values()), ByMode=by_mode,
                FailedRuns=failed, Failures=failures)


def audit(raw, subject):
    fixed = verify_fixtures(raw)
    exhaustive = sweep(subject, product(("H", -2, -1, 0, 1, 2), repeat=5))
    return dict(Format="FLY-003/af-05-drive-audit-v1", SourceSHA256=sha256(raw).hexdigest(),
                Fixed=fixed, Exhaustive=exhaustive)


if __name__ == "__main__":
    from exploration_drive import replay, save

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixtures", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    report = audit(args.fixtures.read_bytes(), replay)
    digest = save(report, args.output)
    if report["Exhaustive"]["FailedRuns"]:
        raise SystemExit("FAIL AF-05 history check " + digest)
    print("PASS", report["Exhaustive"], digest)
