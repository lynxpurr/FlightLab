"""Check contiguous AF-05 segments from a verified in-memory boundary."""
from hashlib import sha256
import json

from exploration_bank import interval, observation
from exploration_checkpoint import FORMAT as CHECKPOINT_FORMAT, Session, token
from exploration_drive_audit import MODES, canonical, count, unique_keys
from exploration_readout import PLAN
from exploration_readout_audit import random_step

FORMAT = "FLY-003/af-05-segment-v1"


def encode(data):
    return (canonical(data)+"\n").encode()


class Boundary:
    """A verified prefix. Only follow() advances it, returning an independent boundary."""

    def __init__(self):
        self._raw = Session().checkpoint()
        self._prefix = sha256()

    @property
    def checkpoint(self):
        return self._raw

    @property
    def window(self):
        return json.loads(self._raw)["Window"]

    def session(self):
        return Session._from_checked(json.loads(self._raw), self._prefix.copy())

    def _header(self, stop):
        return dict(Format=FORMAT, Plan=PLAN, Start=self.window, Stop=stop,
                    PreviousSHA256=sha256(self._raw).hexdigest(), StartPrefixSHA256=self._prefix.hexdigest())

    def build(self, frames):
        """Produce an untrusted record on a disposable session."""
        if not isinstance(frames, (list, tuple)) or not frames:
            raise ValueError("expected a non-empty segment")
        run = self.session()
        run.resume()
        segment = sha256()
        for frame in frames:
            segment.update(token(observation(frame, run.window)))
            run.commit(frame)
        raw = run.checkpoint()
        data = json.loads(raw)
        return encode(dict(**self._header(run.window), SegmentSHA256=segment.hexdigest(),
                           EndPrefixSHA256=data["PrefixSHA256"], CheckpointSHA256=sha256(raw).hexdigest(),
                           Checkpoint=data))

    def follow(self, raw, frames, stop):
        """Verify against caller-supplied bounds and deliveries, without running a drive."""
        if (type(stop) is not int or stop <= self.window or not isinstance(frames, (list, tuple))
                or len(frames) != stop-self.window):
            raise ValueError("wrong segment range")
        record = json.loads(raw, object_pairs_hook=unique_keys)
        header = self._header(stop)
        if not isinstance(record, dict) or canonical({k: record.get(k) for k in header}) != canonical(header):
            raise ValueError("segment does not follow this checkpoint")

        start = json.loads(self._raw)
        prefix, segment = self._prefix.copy(), sha256()
        seed = start["RandomState"]
        symbols = []
        for i, frame in enumerate(frames, start["Window"]):
            bank = observation(frame, i)
            chunk = token(bank)
            prefix.update(chunk)
            segment.update(chunk)
            symbols.append(interval(bank))
            seed = random_step(seed)

        drives = {}
        for mode in MODES:
            counts = [0]*5
            if mode == "Habituation":
                prior = start["Drives"][mode]["Counts"]
                counts = [count(symbols, x, prior[x+2]) for x in range(-2, 3)]
            drives[mode] = dict(Window=stop, Previous=symbols[-1], Counts=counts)
        end = dict(Format=CHECKPOINT_FORMAT, Plan=PLAN, Window=stop, Tick=stop*6, Drives=drives,
                   PrefixSHA256=prefix.hexdigest(), RandomState=seed)
        checked = encode(end)
        expected = dict(**header, SegmentSHA256=segment.hexdigest(), EndPrefixSHA256=prefix.hexdigest(),
                        CheckpointSHA256=sha256(checked).hexdigest(), Checkpoint=end)
        if canonical(record) != canonical(expected):
            raise ValueError("segment or end checkpoint mismatch")
        result = Boundary()
        result._raw = checked
        result._prefix = prefix
        return result
