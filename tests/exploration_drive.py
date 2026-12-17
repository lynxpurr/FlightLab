"""Synthetic AF-05 drives. No flight logs, pilot, model or observer inputs."""
import argparse
from dataclasses import dataclass
from hashlib import sha256
import json
from pathlib import Path

MODES = ("Off", "Background", "Novelty", "Habituation")
SLOTS = ("Presence", "Positive", "Negative", "Background", "Novelty")
VISIBLE = (-2, -1, 0, 1, 2)


def check_symbol(x):
    if not ((type(x) is str and x == "H") or (type(x) is int and x in VISIBLE)):
        raise ValueError("missing or invalid symbol")


@dataclass(frozen=True)
class State:
    window: int = 0
    previous: int | str = "H"
    counts: tuple = (0, 0, 0, 0, 0)  # Indexed in VISIBLE order.

    def snapshot(self):
        return dict(Window=self.window, Previous=self.previous, Counts=list(self.counts))


def advance(mode, state, symbol):
    """Compute a stimulus and prospective next state without committing either."""
    if mode not in MODES:
        raise ValueError("invalid drive mode")
    check_symbol(symbol)
    visible = symbol != "H"
    counts = state.counts
    gain = 4
    if mode == "Habituation" and visible:
        gain -= counts[symbol+2]
    x = symbol if visible else 0
    stimulus = (2*gain if visible else 0, gain*max(x, 0), gain*max(-x, 0),
                int(mode == "Background" and state.window % 4 == 0),
                8 if mode == "Novelty" and visible and symbol != state.previous else 0)
    if mode == "Habituation":
        counts = tuple(min(3, h+1) if symbol == s else max(0, h-1)
                       for s, h in zip(VISIBLE, counts, strict=True))
    return stimulus, State(state.window+1, symbol, counts)


class Drive:
    def __init__(self, mode):
        if mode not in MODES:
            raise ValueError("invalid drive mode")
        self._mode = mode
        self.reset()

    @property
    def state(self):
        return self._state

    def reset(self):
        self._state = State()
        self._paused = False

    def pause(self):
        self._paused = True

    def resume(self):
        self._paused = False

    def _evaluate(self, window, symbol):
        if type(window) is not int or window != self.state.window:
            raise ValueError("expected window " + str(self.state.window))
        return advance(self._mode, self.state, symbol)

    def preview(self, window, symbol):
        return self._evaluate(window, symbol)[0]

    def commit(self, window, symbol):
        if self._paused:
            raise ValueError("drive is paused")
        stimulus, after = self._evaluate(window, symbol)
        row = dict(Window=window, Symbol=symbol, Before=self.state.snapshot(),
                   Stimulus=list(stimulus), After=after.snapshot())
        self._state = after
        return row


def replay(mode, frames):
    """Project only the delivered window and symbol, one frame per request."""
    drive = Drive(mode)
    for frame in frames:
        if not isinstance(frame, dict):
            raise ValueError("missing frame")
        yield drive.commit(frame.get("Window"), frame.get("Symbol"))
    if not drive.state.window:
        raise ValueError("empty history")


def compare(off, driven):
    if not off:
        raise ValueError("empty pair")
    slots = {key: [] for key in SLOTS}
    changed, state_only = [], 0
    for i, (a, b) in enumerate(zip(off, driven, strict=True)):
        for row in (a, b):
            check_symbol(row.get("Symbol"))
            if type(row.get("Window")) is not int or row["Window"] != i:
                raise ValueError("mismatched window")
        if a["Symbol"] != b["Symbol"]:
            raise ValueError("mismatched input")
        for name, left, right in zip(SLOTS, a["Stimulus"], b["Stimulus"], strict=True):
            if left != right:
                slots[name].append(i)
        if a["Stimulus"] != b["Stimulus"]:
            changed.append(i)
        elif a["After"] != b["After"]:
            state_only += 1

    def summary(indices):
        return dict(FirstWindow=indices[0] if indices else None, DifferentWindows=len(indices))

    return dict(**summary(changed), StateOnlyWindows=state_only,
                Slots={name: summary(indices) for name, indices in slots.items()})


def fixtures():
    sequences = [["H"]*8, [0]*8, [1]*8, [1]*4 + [2]*4, [1, 2]*4, ["H", 0, 0, 1, 1, "H", 1, 1]]
    sequences.extend([x if x == "H" else -x for x in seq] for seq in sequences[2:])
    cases = []
    for symbols in sequences:
        frames = [dict(Window=i, Symbol=x) for i, x in enumerate(symbols)]
        runs = {mode: list(replay(mode, frames)) for mode in MODES}
        pairs = {mode: compare(runs["Off"], runs[mode]) for mode in MODES[1:]}
        cases.append(dict(Symbols=symbols, Runs=runs, AgainstOff=pairs))
    return dict(Format="FLY-003/af-05-drive-v1", Hz=20, Slots=list(SLOTS), CountOrder=list(VISIBLE), Cases=cases)


def save(report, path):
    raw = (json.dumps(report, allow_nan=False, indent=2)+"\n").encode()
    with path.open("xb") as stream:
        stream.write(raw)
    return sha256(raw).hexdigest()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print("AF-05 fixtures", save(fixtures(), args.output))
