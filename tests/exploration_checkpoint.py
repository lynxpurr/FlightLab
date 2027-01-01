"""AF-05 synthetic readout checkpoints at committed window boundaries."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import struct

from exploration_bank import interval, observation
from exploration_drive import MODES, State
from exploration_drive_audit import canonical, snapshot, unique_keys
from exploration_readout import PLAN, ReadoutState, check_plan, evaluate, frames, sequences
from exploration_readout_audit import random_step

FORMAT = "FLY-003/af-05-checkpoint-v1"


def token(bank):
    return b"H" if bank == "H" else b"B"+struct.pack(">f", bank)


def checked_prefix(data, prefix):
    """Check the supplied committed prefix only. No readout evaluation or drive replay."""
    if not isinstance(prefix, (list, tuple)) or not isinstance(data, dict):
        raise ValueError("expected a prefix and checkpoint")
    k = len(prefix)
    if type(data.get("Window")) is not int or data["Window"] != k:
        raise ValueError("wrong prefix length")
    digest, symbols, seed = sha256(), [], 65001
    for i, frame in enumerate(prefix):
        bank = observation(frame, i)
        digest.update(token(bank))
        symbols.append(interval(bank))
        seed = random_step(seed)
    expected = dict(Format=FORMAT, Plan=PLAN, Window=k, Tick=6*k, RandomState=seed,
                    PrefixSHA256=digest.hexdigest(), Drives={m: snapshot(m, symbols) for m in MODES})
    if canonical(data) != canonical(expected):
        raise ValueError("checkpoint does not match committed prefix")
    return digest


class Session:
    def __init__(self):
        self._state = ReadoutState()
        self._prefix = sha256()
        self._paused = False

    @property
    def window(self):
        return self._state.window

    def pause(self):
        self._paused = True

    def resume(self):
        self._paused = False

    def preview(self, frame):
        return evaluate(self._state, observation(frame, self.window))[0]

    def commit(self, frame):
        if self._paused:
            raise ValueError("session is paused")
        bank = observation(frame, self.window)
        result, after = evaluate(self._state, bank)
        self._prefix.update(token(bank))
        self._state = after
        return result

    def checkpoint(self):
        states = {m: s.snapshot() for m, s in zip(MODES, self._state.drives, strict=True)}
        data = dict(Format=FORMAT, Plan=PLAN, Window=self.window, Tick=6*self.window,
                    RandomState=self._state.random_state, PrefixSHA256=self._prefix.hexdigest(), Drives=states)
        return (canonical(data)+"\n").encode()

    def save(self, path):
        raw = self.checkpoint()
        with path.open("xb") as stream:
            stream.write(raw)

    @classmethod
    def restore(cls, raw, prefix):
        """Return a paused instance. The caller retains ownership of the old session."""
        data = json.loads(raw, object_pairs_hook=unique_keys)
        digest = checked_prefix(data, prefix)
        return cls._from_checked(data, digest)

    @classmethod
    def _from_checked(cls, data, digest):
        """Load only after full-prefix or incremental validation has succeeded."""
        states = []
        for mode in MODES:
            s = data["Drives"][mode]
            states.append(State(s["Window"], s["Previous"], tuple(s["Counts"])))
        run = cls()
        run._state = ReadoutState(tuple(states), data["RandomState"])
        run._prefix = digest
        run.pause()
        return run


def histories():
    for sign in (1, -1):
        for name, values in sequences().items():
            label = ("positive-" if sign == 1 else "negative-")+name
            yield label, frames(["H" if x == "H" else sign*x for x in values])


def capture(folder):
    check_plan()
    folder.mkdir()
    total = 0
    for label, inputs in histories():
        run = Session()
        run.save(folder / f"{label}-0.json")
        total += 1
        for frame in inputs:
            run.commit(frame)
            run.save(folder / f"{label}-{run.window}.json")
            total += 1
    return total


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    print("AF-05 synthetic checkpoints", capture(args.folder))
