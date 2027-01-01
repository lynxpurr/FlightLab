"""Exact common-suffix analysis of the registered AF-05 arithmetic readouts."""
import argparse
from collections import deque
from itertools import combinations
from pathlib import Path

from exploration_drive import MODES, State, advance, save
from exploration_drive_audit import canonical, snapshot
from exploration_readout import PLAN, check_plan, decision, direct, gain, frames, stream
from exploration_readout_audit import encoded

SYMBOLS = ("H", -2, -1, 0, 1, 2)
CHANNELS = ("DirectRaw", "DirectLimited", "GainRaw", "GainLimited")


def key(mode, state):
    # Only Background uses the clock. Retain phase everywhere for equal-time comparisons.
    previous = state.previous if mode == "Novelty" else "H"
    counts = state.counts if mode == "Habituation" else (0,)*5
    return state.window % 4, previous, counts


def graph(mode):
    """Explore each reachable memory once, retaining a raw prefix for independent replay."""
    pending = deque([(State(), ())])
    edges, outputs = {}, {}
    while pending:
        state, prefix = pending.popleft()
        src = key(mode, state)
        if src in edges:
            continue
        edges[src] = {}
        values = []
        for x in SYMBOLS:
            stimulus, after = advance(mode, state, x)
            past = prefix+(x,)
            wanted = encoded(past)
            if after.snapshot() != snapshot(mode, past):
                raise ValueError(f"state mismatch {mode} {past}")
            outputs_at_x = []
            for name, read in (("Direct", direct), ("Gain", gain)):
                row = decision(state.window, read(stimulus), list(stimulus))
                if canonical(row) != canonical(wanted[name+"."+mode]):
                    raise ValueError(f"readout mismatch {mode} {past}")
                outputs_at_x.extend((row["Raw"]["Yaw"], row["Limited"]["Yaw"]))
            values.append(outputs_at_x)
            edges[src][x] = key(mode, after)
            pending.append((after, past))
        # One vector over all possible current symbols for each channel.
        outputs[src] = dict(zip(CHANNELS, zip(*values), strict=True))
    return edges, outputs


def analyze(mode):
    edges, outputs = graph(mode)
    for start in edges:
        end = start
        for _ in range(3):
            end = edges[end]["H"]
        if end != ((start[0]+3) % 4, "H", (0,)*5):
            raise ValueError("history survived withdrawal")

    # Every pair at a common phase can be aligned by prepending multiples of four Hs.
    # A common next symbol can never separate an already merged pair.
    pairs = set()
    for phase in range(4):
        aligned = (s for s in edges if s[0] == phase)
        pairs.update(frozenset(pair) for pair in combinations(aligned, 2))
    rounds = []
    while True:
        different = {k: sum(outputs[a][k] != outputs[b][k] for a, b in pairs) for k in CHANNELS}
        rounds.append(dict(SharedPast=len(rounds), Pairs=len(pairs), Different=different))
        following = set()
        for a, b in pairs:
            for x in SYMBOLS:
                u, v = edges[a][x], edges[b][x]
                if u != v:
                    following.add(frozenset((u, v)))
        if following == pairs:
            break
        if not following < pairs:
            raise ValueError("suffix pair sets must be nested")
        pairs = following
    depth = {k: next((r["SharedPast"] for r in rounds if not r["Different"][k]), None) for k in CHANNELS}
    return dict(States=len(edges), Edges=sum(map(len, edges.values())), Rounds=rounds, MinimumPast=depth)


def witness(n):
    def last(prefix, gap):
        values = prefix + ["H", .25]*n + ["H"]*gap + [.25]
        _, rows = deque(stream(frames(values), len(values)), maxlen=1).pop()
        return rows["Direct.Habituation"]["Limited"]["Yaw"]

    starts = [["H", "H"], [.25, .25]]
    return dict(SharedPast=2*n, Limited=[last(s, 0) for s in starts],
                AfterWithdrawal=[last(s, 3) for s in starts])


def report():
    check_plan()
    return dict(Format="FLY-003/af-05-readout-depth-v1", ReadoutPlan=PLAN,
                Modes={mode: analyze(mode) for mode in MODES},
                Witnesses=[witness(n) for n in (1, 4, 32, 256)])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print("AF-05 suffix analysis", save(report(), args.output))
