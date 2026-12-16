"""Offline AF-04 duration diagnostic on paired G and T reports (standard library)."""
import argparse
from collections import Counter, defaultdict
from contextlib import ExitStack
from dataclasses import dataclass
from fractions import Fraction
import hashlib
import json
from pathlib import Path
import re
import tempfile
import time


FORMATS = {"G": "FLY-003/af-04-bearing-v4", "T": "FLY-003/af-04-timing-v5"}
DRIVERS = ("Direct", "Neural")
RESOLUTIONS = (128, 256, 512)
METHODS = ("Moment", "128", "256", "512")
WINDOWS = range(16, 33)
OFFSETS = tuple(i / 8 for i in range(-4, 4))
LIMIT = Fraction(7, 20)
STATES = ("Above", "AtOrBelow", "Undecided", "Unavailable")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def interval(n):
    return Fraction(n - 8, 20)


def absolute(lo, hi):
    require(lo <= hi, "reversed drift interval")
    return max(0, lo, -hi), max(abs(lo), abs(hi))


def classify(bounds, limit=LIMIT):
    if bounds is None:
        return "Unavailable"
    lo, hi = bounds
    if lo > limit:
        return "Above"
    return "AtOrBelow" if hi <= limit else "Undecided"


def checked_reading(lo, hi, n):
    # Compare exact rationals, including ties. This unit conversion does not
    # test a different threshold. A common rate is examined separately.
    value = absolute(lo, hi)
    dt = interval(n)
    scaled = absolute(lo / dt, hi / dt)
    require(classify(value) == classify(scaled, LIMIT / dt), "unit conversion changed decision")
    return value


def read_reports(batch, vertical_dir, precision_dir):
    hashes = {}

    def read(folder, name):
        raw = (folder / (name + ".json")).read_bytes()
        hashes[name] = hashlib.sha256(raw).hexdigest().upper()
        # Keep the original decimal tokens. Offsets are exact eighths.
        def reject(token):
            raise ValueError(f"non-finite value in {name}: {token}")

        return json.loads(raw, parse_float=Fraction, parse_constant=reject)

    vertical = read(vertical_dir, "vertical")
    bounds = read(vertical_dir, "bounds")
    precision = read(precision_dir, "precision")
    summary = vertical["SummaryHash"]
    require(re.fullmatch("[0-9A-F]{64}", summary), "invalid summary digest")
    for doc in (vertical, bounds, precision):
        require(doc["Format"] == FORMATS[batch] and doc["SummaryHash"] == summary,
                f"{batch} archive mismatch")
        require(doc["DriftLimit"] == LIMIT, "unexpected pixel threshold")
    for doc in (vertical, precision):
        require(sorted(doc["OffsetsPx"]) == list(OFFSETS) and doc["Controls"] == 4352,
                "unexpected phase grid or control count")
    require(bounds["Resolution"] == 128 and precision["ZeroEyeChecks"] == 2048,
            "baseline or zero-offset control mismatch")
    levels = precision["Levels"]
    require(tuple(p["Resolution"] for p in levels) == RESOLUTIONS, "wrong resolution set")
    return ({"Format": FORMATS[batch], "SummaryHash": summary, "SHA256": hashes},
            vertical["Windows"], bounds["Windows"], levels)


def index(rows):
    result = {}
    for row in rows:
        key = row["Flight"], row["Window"], row["OffsetPx"], row["VerticalPx"]
        if type(key[1]) is not int or any(isinstance(x, bool) for x in key[2:]):
            raise ValueError(f"invalid window or offset {key}")
        if key in result:
            raise ValueError(f"duplicate window {key}")
        result[key] = row
    return result


def expected_grid(batch):
    # Both registered plans have the same ordering of conflict strata.
    for i in range(1, 9):
        for driver in DRIVERS:
            for heading in ("L", "R"):
                name = f"{batch}{i:02}-{heading}-{driver}-Full-Drift"
                for x in OFFSETS:
                    for y in OFFSETS:
                        yield (name, x, y), driver, i in (1, 2, 5, 6)


@dataclass
class History:
    key: tuple  # flight, horizontal offset, vertical offset
    conflict: bool
    values: list
    missing_from: int | None

    @property
    def layout(self):
        return self.key[0][:3]


def histories(vertical, bounds, levels, grid):
    source, baseline = index(vertical), index(bounds)
    passes = [index(level["Windows"]) for level in levels]
    require(passes[0] == baseline, "1/128 does not reproduce bounds.json")
    require(all(p.keys() == source.keys() for p in passes), "unpaired windows")
    require(len(source) == len(grid) * len(WINDOWS), "incomplete grid")
    result = defaultdict(list)
    for (flight, x, y), driver, conflict in grid:
        series = [[] for _ in METHODS]
        missing_from = None
        for n in WINDOWS:
            key = flight, n, x, y
            if key not in source:
                raise ValueError(f"missing window {key}")
            row = source[key]
            readings = [p[key] for p in passes]
            if any(w["Driver"] != driver or w["Conflict"] is not conflict for w in [row, *readings]):
                raise ValueError(f"driver or stratum mismatch {key}")
            missing = row["Eyes"]["Missing"] > 0
            if missing and missing_from is None:
                missing_from = n
            moment = row["MomentPx"]
            if missing != (moment is None) or (missing_from is not None and not missing):
                raise ValueError(f"inconsistent missing-eye prefix {key}")
            series[0].append(None if missing else checked_reading(moment, moment, n))
            prior = None
            for j, w in enumerate(readings, 1):
                s = w["Shift"]
                if s is not None and (missing or (series[j] and series[j][-1] is None)):
                    raise ValueError(f"recovered invalid prefix {key}")
                if j > 1:
                    if (prior is None) != (s is None):
                        raise ValueError(f"refinement changed availability {key}")
                    if s and not prior["Low"] <= s["Low"] <= s["High"] <= prior["High"]:
                        raise ValueError(f"non-nested refinement {key}")
                value = None if s is None else checked_reading(s["Low"], s["High"], n)
                decision = {"Above": True, "AtOrBelow": False}.get(classify(value))
                if w["Above"] is not decision:
                    raise ValueError(f"incorrect threshold decision {key}")
                series[j].append(value)
                prior = s
        for method, values in zip(METHODS, series):
            result[driver, method].append(History((flight, x, y), conflict, values, missing_from))
    return result


def events(states):
    first = above = last = previous = None
    reversals, returns = [], []
    for n, state in enumerate(states, 16):
        if state in ("Above", "AtOrBelow"):
            first = first or n
            if state == "Above":
                above = above or n
            if last is not None and state != last:
                reversals.append(n)
            last = state
        elif state == "Undecided" and previous in ("Above", "AtOrBelow"):
            returns.append(n)
        previous = state
    return dict(FirstDecided=first, FirstAbove=above, Reversals=reversals, BackToUndecided=returns)


def history_row(driver, method, history):
    states = [classify(v) for v in history.values]
    flight, dx, dy = history.key
    unsupported = next((n for n, s in zip(WINDOWS, states) if s == "Unavailable" and
                        (history.missing_from is None or n < history.missing_from)), None)
    return dict(Driver=driver, Method=method, Flight=flight, Conflict=history.conflict,
                OffsetPx=dx, VerticalPx=dy, States=states, MissingFrom=history.missing_from,
                UnsupportedFrom=unsupported, **events(states))


def state_counts(group):
    previous = None
    for i, n in enumerate(WINDOWS):
        states = [classify(h.values[i]) for h in group]
        counts = Counter(states)
        matrix = None
        if previous is not None:
            pairs = Counter(zip(previous, states))
            matrix = [[pairs[a, b] for b in STATES] for a in STATES]
        yield dict(Window=n, ExposureStep=6 * (n - 1), DeliveryStep=6 * n, DeliverySeconds=n / 20,
                   IntervalSeconds=float(interval(n)), Samples=len(group),
                   Counts={s: counts[s] for s in STATES}, Transitions=matrix)
        previous = states


@dataclass(frozen=True)
class Edge:
    samples: int
    unavailable: int
    value: Fraction | None
    sources: tuple


def extreme(candidates, conflict):
    """Pool (sample count, missing count, value, tied keys) without dropping ties."""
    count = missing = 0
    best = None
    keys = []
    for part in candidates:
        count += part.samples
        missing += part.unavailable
        v = part.value
        if v is None:
            continue
        if best is None or (v > best if conflict else v < best):
            best = v
            keys = []
        if best == v:
            keys.extend(part.sources)
    return Edge(count, missing, best, tuple(keys))


def layout_edges(group):
    # Collapse each layout only after every phase and both headings have
    # contributed. Removing a layout can then reuse all other layouts.
    by_layout = defaultdict(list)
    for h in group:
        by_layout[h.layout].append(h)
    edges = {}
    for layout, histories_in_layout in by_layout.items():
        conflict = histories_in_layout[0].conflict
        require(all(h.conflict == conflict for h in histories_in_layout), "mixed layout")
        windows = []
        for i, n in enumerate(WINDOWS):
            points = []
            for history in histories_in_layout:
                value = history.values[i]
                if value is None:
                    points.append(Edge(1, 1, None, ()))
                else:
                    flight, x, y = history.key
                    endpoint = value[1] if conflict else value[0]
                    points.append(Edge(1, 0, endpoint, ((flight, n, x, y),)))
            windows.append(extreme(points, conflict))
        edges[layout] = conflict, windows
    return edges


def ranges(edges, omitted, conflict, rate, suffix):
    """One window or all windows from n through 32. Scale before pooling over time."""
    tail = None
    out = {}
    for n in reversed(WINDOWS):
        selected = (series[n - 16] for name, (layer, series) in edges.items()
                    if name != omitted and layer == conflict)
        part = extreme(selected, conflict)
        if rate and part.value is not None:
            part = Edge(part.samples, part.unavailable, part.value / interval(n), part.sources)
        if suffix and tail is not None:
            part = extreme((part, tail), conflict)
        tail = out[n] = part
    return out


def describe(side):
    return dict(Samples=side.samples, Unavailable=side.unavailable,
                Value=None if side.value is None else float(side.value), Keys=side.sources)


def separation(edges, rate, suffix):
    # Keep exact values until the sign, ties and omission effect are fixed.
    full_gaps = {}
    for omitted in (None, *sorted(edges)):
        c = ranges(edges, omitted, True, rate, suffix)
        u = ranges(edges, omitted, False, rate, suffix)
        for n in WINDOWS:
            upper, lower = c[n], u[n]
            gap = delta = None
            complete = (upper.samples > 0 and lower.samples > 0 and
                        upper.unavailable == lower.unavailable == 0)
            if upper.value is not None and lower.value is not None:
                gap = lower.value - upper.value
            if omitted is None:
                full_gaps[n] = gap
            elif gap is not None and full_gaps[n] is not None:
                delta = gap - full_gaps[n]
                require(delta >= 0, "removing a layout reduced the gap")
            yield dict(Omitted=omitted, Start=n, End=32 if suffix else n,
                       Span="Suffix" if suffix else "Window", Unit="px/s" if rate else "px",
                       C=describe(upper), U=describe(lower), Complete=complete,
                       Gap=None if gap is None else float(gap),
                       Change=None if delta is None else float(delta),
                       Separated=gap > 0 if complete else None)


def analyze(data, emit):
    for driver in DRIVERS:
        for method in METHODS:
            histories_for_method = data[driver, method]
            for h in histories_for_method:
                emit("histories", history_row(driver, method, h))
            for batch in ("G", "T", "GT"):
                for scope in ("Origin", "Grid"):
                    tags = dict(Batch=batch, Scope=scope, Driver=driver, Method=method)
                    group = [h for h in histories_for_method if h.layout[0] in batch and
                             (scope == "Grid" or h.key[1:] == (0, 0))]
                    for conflict in (True, False):
                        layer = [h for h in group if h.conflict == conflict]
                        for row in state_counts(layer):
                            emit("windows", dict(tags, Conflict=conflict, **row))
                    edges = layout_edges(group)
                    for rate in (False, True):
                        for suffix in (False, True):
                            first = {}
                            for row in separation(edges, rate, suffix):
                                emit("ranges", dict(tags, **row))
                                omitted = row["Omitted"]
                                first.setdefault(omitted, None)
                                if row["Separated"] and first[omitted] is None:
                                    first[omitted] = row["Start"]
                            for omitted, n in first.items():
                                emit("first", dict(tags, Omitted=omitted, First=n,
                                                   Unit="px/s" if rate else "px",
                                                   Span="Suffix" if suffix else "Window"))


def load_batch(batch, folders):
    meta, vertical, bounds, levels = read_reports(batch, *folders)
    return meta, histories(vertical, bounds, levels, list(expected_grid(batch)))


def run(g, t):
    start = time.perf_counter()
    inputs = {}
    data = defaultdict(list)
    for batch, folders in (("G", g), ("T", t)):
        meta, group = load_batch(batch, folders)
        inputs[batch] = meta
        for tag, items in group.items():
            data[tag].extend(items)
    require(inputs["G"]["SummaryHash"] != inputs["T"]["SummaryHash"], "reused archive")
    loaded = time.perf_counter()

    root = Path(__file__).resolve().parents[1] / "reports" / "flybrain"
    root.mkdir(parents=True, exist_ok=True)
    dest = Path(tempfile.mkdtemp(prefix="af04-duration-", dir=root))
    counts = Counter()
    with ExitStack() as stack:
        files = {name: stack.enter_context((dest / (name + ".jsonl")).open("xb"))
                 for name in ("histories", "windows", "ranges", "first")}

        def emit(name, row):
            files[name].write((json.dumps(row, separators=(",", ":"), allow_nan=False) + "\n").encode())
            counts[name] += 1

        analyze(data, emit)
    elapsed = dict(LoadAndValidateSeconds=loaded - start,
                   AnalyzeAndWriteSeconds=time.perf_counter() - loaded)
    digests = {name: hashlib.sha256((dest / (name + ".jsonl")).read_bytes()).hexdigest().upper()
               for name in files}
    manifest = dict(Format="FLY-003/af-04-duration-v1", Inputs=inputs, Methods=METHODS,
                    DriftLimitPx=float(LIMIT), Windows=list(WINDOWS), TransitionOrder=STATES,
                    SourceKey=["Flight", "Window", "OffsetPx", "VerticalPx"],
                    Clock="Derived from delivery number, exposure verified by upstream replay",
                    Rows=counts, SHA256=digests)
    for name, obj in (("elapsed", elapsed), ("manifest", manifest)):
        (dest / (name + ".json")).write_bytes((json.dumps(obj, indent=2) + "\n").encode())
    print(f"AF-04 duration: {dest}")
    print("PASS paired G/T duration", dict(counts), elapsed)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("g", "t"):
        parser.add_argument("--" + key, nargs=2, type=Path, required=True, metavar=("VERTICAL_DIR", "PRECISION_DIR"))
    args = parser.parse_args()
    run(args.g, args.t)
