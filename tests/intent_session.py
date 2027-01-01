"""FLY-007 §12.4.12. Two hand windows, no transport, pilot or physics."""
from dataclasses import dataclass, replace
from itertools import count, product

import intent_authority as authority
from intent_choice import check_cue
import intent_sense as sense
from intent_sense_clock import observation


@dataclass(frozen=True)
class Key:
    epoch: int
    source: str
    window: int
    tick: int


@dataclass(frozen=True)
class Request:
    key: Key
    raw: bytes


class Session:
    """Only the same-tick issue/receipt case. The observer owns all identifiers."""

    _epochs = count()  # Process-local identifiers, never encoded or serialized.

    def __init__(self):
        self.reset()

    def reset(self):
        self.epoch = next(self._epochs)
        self.held = None
        self.steps = ""
        self.samples = []
        self.accepted = []
        self.end = None
        self.paused = self.reviewing = False
        self._clear()

    def _clear(self):
        self.issued = False
        self.cue = self.pending = self.reply_id = None

    @property
    def tick(self):
        return len(self.steps)

    @property
    def key(self):
        return Key(self.epoch, "slot", self.tick // 6, self.tick)

    def _current(self, key):
        # Python considers True == 1 and 6.0 == 6. Neither identifies a window.
        return (self.end is None and self.tick % 6 == 0 and type(key) is Key
                and type(key.source) is str
                and all(type(v) is int for v in (key.epoch, key.window, key.tick))
                and key == self.key)

    def issue(self, key):
        if not self._current(key) or self.issued:
            return False
        self.issued = True
        return True

    def receive(self, key, cue):
        if not self._current(key) or not self.issued or self.cue is not None or self.pending:
            return False
        check_cue(cue)
        self.cue = cue.copy()
        return True

    def request(self):
        if self.paused or self.reviewing or not self.issued or self.pending:
            return None
        if self.cue is None:
            self._finish("Timeout")
            return None
        raw = sense.encode(observation(self.tick), self.cue, self.tick)
        self.pending = Request(self.key, raw)
        self.samples.append(self.pending)
        self.cue = None
        return self.pending

    def retry(self, request):
        if (type(request) is Request and self._current(request.key)
                and type(request.raw) is bytes and request == self.pending):
            return self.pending
        return None

    def reply(self, request, *, accepted=True):
        if self.retry(request) is None or self.reply_id is not None:
            return False
        if type(accepted) is not bool:
            raise ValueError("invalid submission decision")
        if not accepted:
            self._finish("Rejected")
            return False
        self.reply_id = "AB"[request.key.window]
        self.accepted.append(self.reply_id)
        return True

    def step(self):
        """Append one hand command label, never a simulated aircraft state."""
        if self.end is not None or self.paused or self.reviewing:
            return False
        if self.tick % 6 == 0:
            if self.reply_id is None:
                return False
            self.held = self.reply_id
            self._clear()
        self.steps += self.held
        if self.tick == 12:
            self._finish("Normal")
        return True

    def _finish(self, reason):
        if self.end is None:
            self.end = reason
            self.held = None
            self._clear()

    def takeover(self):
        self._finish("Takeover")


def sample(s):
    key = s.key
    if not s.issue(key) or not s.receive(key, [1, 0]):
        raise ValueError("current cue rejected")
    return s.request()


def check_trace(row):
    """Compare the session with independently transcribed four-axis evidence."""
    checked = authority.check(row)
    if checked["Accepted"] is None or checked["BSteps"] is None:
        raise ValueError("complete submissions and applied steps required")
    s = Session()
    for step in range(1, 13):
        if (row["Case"], step) in (("Boundary", 7), ("Takeover", 9)):
            s.takeover()
        elif step in (1, 7):
            s.reply(sample(s), accepted=not (row["Case"] == "Rejected" and step == 7))
        if not s.step():
            break
    if (s.tick != row["EndStep"] or s.end != row["Reason"] or s.step()
            or [r.key.tick for r in s.samples] != [w["Sampled"] for w in row["Windows"]]
            or s.accepted != [label for label, ok in checked["Accepted"].items() if ok]):
        raise ValueError(f"{row['Case']}: session disagrees with decision evidence")
    for label, item in zip(s.steps, row["Applied"], strict=True):
        for axis, action in item["Axes"].items():
            if action["Id"] != f"{row['Case']}.{label}.{axis}":
                raise ValueError(f"{row['Case']}: wrong owner at step {item['Step']} on {axis}")


def check_freeze(before, during, after):
    s = Session()
    if not s.reply(sample(s)) or not all(s.step() for _ in range(6)):
        raise ValueError("failed first window")
    s.paused, s.reviewing = before
    req = sample(s)
    if (req is None) != any(before) or s.step():
        raise ValueError("unexpected sampling or advance before reply")
    if req is None:
        s.paused = s.reviewing = False
        req = s.request()
    s.paused, s.reviewing = during
    if (req is None or s.retry(replace(req)) is not req or not s.reply(req)
            or s.reply(req) or s.request() is not None):
        raise ValueError("pending request must accept exactly one reply")
    s.paused, s.reviewing = after
    advanced = s.step()
    if advanced == any(after) or s.tick != 6 + int(advanced):
        raise ValueError("advance during freeze or blocked after resume")
    if not advanced:
        s.paused = s.reviewing = False
        if not s.step():
            raise ValueError("lost accepted reply")
    if (s.steps != "AAAAAAB" or s.accepted != ["A", "B"] or s.end is not None
            or [r.key.tick for r in s.samples] != [0, 6]):
        raise ValueError("wrong consumption, reply or first effective step")


def review():
    rows = authority.examples()
    for row in rows.values():
        check_trace(row)
    flags = list(product((False, True), repeat=2))
    schedules = 0
    for before, during, after in product(flags, repeat=3):
        check_freeze(before, during, after)
        schedules += 1
    return dict(FreezeSchedules=schedules, AuthorityTraces=len(rows))


if __name__ == "__main__":
    print("PASS FLY-007 synthetic sessions", review())
