"""FLY-007 synthetic timing replay. No pilot, transport or fallback controls."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical, unique_keys
from intent_choice import Delivery, check_cue
from intent_matrix_audit import verify as verify_matrix


class Receiver:
    """One pending cue. Only the sample tick, observation and received bits enter the frame."""

    def __init__(self):
        self.epoch = -1
        self.reset()

    def reset(self):
        self.epoch += 1
        self.stream = Delivery()
        self.sent = self.pending = None
        self.expired = False
        return self.epoch

    def _current(self, epoch, window, tick):
        if (any(type(x) is not int for x in (epoch, window, tick)) or epoch != self.epoch
                or window*6 != self.stream.tick or self.expired
                or not max(0, self.stream.tick-5) <= tick <= self.stream.tick):
            raise ValueError("wrong epoch, window or timestamp")

    def issue(self, epoch, window, tick):
        self._current(epoch, window, tick)
        if self.sent is not None:
            raise ValueError("duplicate issue")
        self.sent = tick

    def receive(self, epoch, window, tick, cue):
        self._current(epoch, window, tick)
        if self.sent is None or tick < self.sent or self.pending is not None:
            raise ValueError("unissued, premature or duplicate receipt")
        check_cue(cue)
        self.pending = cue.copy()

    def sample(self, epoch, obs, *, paused=False, retry=False):
        if type(epoch) is not int or epoch != self.epoch or self.expired:
            raise ValueError("inactive receiver")
        if paused:
            return self.stream.sample(obs, paused=True, retry=retry)
        if not isinstance(obs, dict) or "Cue" in obs:
            raise ValueError("only the receiver can supply the cue")
        if retry:
            if self.stream.last is None:
                raise ValueError("no prior sample")
            return self.stream.sample(dict(obs, Cue=json.loads(self.stream.last)["Cue"]), retry=True)
        if type(obs.get("Tick")) is not int or obs["Tick"] != self.stream.tick:
            raise ValueError("wrong sampling time")
        if self.pending is None:
            self.expired = True
            raise TimeoutError("cue unavailable at the sampling deadline")
        raw = self.stream.sample(dict(obs, Cue=self.pending))
        self.sent = self.pending = None
        return raw


def trial(case, sent, delay):
    """Visit ticks in order. After a missed deadline only the observer can record arrival."""
    if type(sent) is not int or not 1 <= sent <= 6 or type(delay) is not int or not 0 <= delay <= 6:
        raise ValueError("invalid timing probe")
    log = case["Record"]["Log"]
    end = case["Record"]["Outcome"]["EndStep"]
    receiver = Receiver()
    samples = []
    receipt = None
    for t in range(end+1):
        window = int(t != 0)
        if t == 0 or t == sent:
            receiver.issue(0, window, t)
        if t == 0 or t == sent+delay:
            if window:
                receipt = t
            if t <= 6:
                receiver.receive(0, window, t, log[3*window+1]["Cue"])
        if t in (0, 6):
            obs = {k: v for k, v in log[3*window+2]["Frame"].items() if k != "Cue"}
            try:
                raw = receiver.sample(0, obs)
            except TimeoutError:
                samples.append(None)
            else:
                if raw != canonical(log[3*window+2]["Frame"]).encode():
                    raise ValueError("clock replay changed the sampled bytes")
                samples.append(sha256(raw).hexdigest())
    status = "OnTime" if samples[1] else ("Late" if receipt is not None else "Unseen")
    return dict(Received=receipt, Status=status, SampleSHA256=samples)


def reference(case, sent, delay):
    """Intersect the delivery time independently with the deadline and recorded horizon."""
    arrival = sent+delay
    end = case["Record"]["Outcome"]["EndStep"]
    status = "Unseen" if arrival > end else ("Late" if arrival > 6 else "OnTime")
    first, second = case["Result"]["SampleSHA256"]
    return dict(Received=arrival if arrival <= end else None, Status=status,
                SampleSHA256=[first, second if delay <= 6-sent else None])


def sweep(source, *, replay):
    verify_matrix(source)
    cases = json.loads(source, object_pairs_hook=unique_keys)["Cases"]
    schedule = []
    for sent in range(1, 7):
        for delay in range(7):
            results = []
            for case in cases:
                row = reference(case, sent, delay)
                if replay:
                    observed = trial(case, sent, delay)
                    if canonical(observed) != canonical(row):
                        raise ValueError(f"clock mismatch {case['Task']['Case']} at {sent}+{delay}")
                    row = observed
                results.append(dict(Case=case["Task"]["Case"], **row))
            counts = {s: sum(r["Status"] == s for r in results) for s in ("OnTime", "Late", "Unseen")}
            schedule.append(dict(Sent=sent, Delay=delay, Checks=len(results), **counts,
                                 Exact=sum(r["Received"] == 6 for r in results),
                                 ResultsSHA256=sha256(canonical(results).encode()).hexdigest()))
    totals = {k: sum(s[k] for s in schedule) for k in ("Checks", "OnTime", "Exact", "Late", "Unseen")}
    if totals != dict(Checks=2352, OnTime=1176, Exact=336, Late=1096, Unseen=80):
        raise ValueError("clock totals disagree with the hand counts")
    return dict(Format="FLY-007/timing-v1", SourceSHA256=sha256(source).hexdigest(),
                ScriptSHA256=sha256(Path(__file__).read_bytes()).hexdigest(), Totals=totals, Schedule=schedule)


def report(source):
    return sweep(source, replay=True)


def verify(source, raw):
    if canonical(json.loads(raw, object_pairs_hook=unique_keys)) != canonical(sweep(source, replay=False)):
        raise ValueError("incorrect timing report")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("matrix", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true", help="check by time intervals without replay")
    args = parser.parse_args()
    source = args.matrix.read_bytes()
    if args.verify:
        verify(source, args.output.read_bytes())
        print("PASS FLY-007 timing verification")
    else:
        result = report(source)
        print("PASS FLY-007 synthetic timing", result["Totals"], save(result, args.output))
