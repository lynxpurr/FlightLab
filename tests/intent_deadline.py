"""Observer-only classification of the synthetic receiver history through tick 6."""
import argparse
from collections import Counter
from pathlib import Path

from exploration_drive_audit import canonical
from intent_choice import check_cue
import intent_clock_review as clock
from intent_design import fields
import intent_sense_clock as samples
from intent_timing import Receiver


class PrefixReceiver(Receiver):
    """Retain the second issue, its actual receipt and the result of the sampling attempt."""

    def reset(self):
        self.prefix = []
        return super().reset()

    def issue(self, epoch, window, tick):
        super().issue(epoch, window, tick)
        if window == 1:
            self.prefix.append(dict(Kind="Issue", Tick=tick))

    def receive(self, epoch, window, tick, cue):
        super().receive(epoch, window, tick, cue)
        if window == 1:
            self.prefix.append(dict(Kind="Receive", Tick=tick, Cue=cue.copy()))

    def sample(self, epoch, obs, *, paused=False, retry=False):
        try:
            raw = super().sample(epoch, obs, paused=paused, retry=retry)
        except TimeoutError:
            self.prefix.append(dict(Kind="Timeout", Tick=obs["Tick"]))
            raise
        if not paused and not retry and obs["Tick"] == 6:
            self.prefix.append(dict(Kind="Sample", Tick=6))
        return raw


def classify(prefix):
    """Missing evidence does not prove that the deadline passed without a receipt."""
    if prefix is None:
        return dict(Status="Unknown", Eligible=None, Cue=None)
    if not isinstance(prefix, list):
        raise ValueError("expected a deadline event list")
    if len(prefix) == 1 and canonical(prefix[0]) == canonical(dict(Kind="Takeover", Tick=6)):
        return dict(Status="NoWindow", Eligible=None, Cue=None)
    if len(prefix) not in (2, 3):
        raise ValueError("incomplete or extra deadline events")
    issue = prefix[0]
    fields(issue, ("Kind", "Tick"), "second issue")
    if issue["Kind"] != "Issue" or type(issue["Tick"]) is not int or issue["Tick"] not in (5, 6):
        raise ValueError("invalid second issue")
    if len(prefix) == 2:
        if canonical(prefix[1]) != canonical(dict(Kind="Timeout", Tick=6)):
            raise ValueError("timeout needs an explicit receiver event")
        return dict(Status="Timeout", Eligible=False, Cue=None)
    receipt = prefix[1]
    fields(receipt, ("Kind", "Tick", "Cue"), "second receipt")
    if (receipt["Kind"] != "Receive" or type(receipt["Tick"]) is not int
            or not issue["Tick"] <= receipt["Tick"] <= 6
            or canonical(prefix[2]) != canonical(dict(Kind="Sample", Tick=6))):
        raise ValueError("invalid receipt or sampling boundary")
    check_cue(receipt["Cue"])
    return dict(Status="OnTime", Eligible=True, Cue=receipt["Cue"].copy())


def pairs(rows):
    """Compare only matching histories across the two observation cutoffs."""
    groups = {}
    for row in rows:
        if row["Through"] == 6:
            continue
        key = row["Case"], row["Sent"], row["Delay"]
        group = groups.setdefault(key, {})
        if row["Through"] in group:
            raise ValueError(f"{key}: duplicate cutoff")
        group[row["Through"]] = canonical([row["Prefix"], row["Decision"]])
    for key, group in groups.items():
        if set(group) != {8, 12} or group[8] != group[12]:
            raise ValueError(f"{key}: different histories through tick 6")
    return len(groups)


def remove_one(rows):
    """Remove each complete prefix in turn. Only that slot may become unknown."""
    prefixes = [r["Prefix"] for r in rows]
    decisions = [r["Decision"] for r in rows]
    for i, row in enumerate(rows):
        altered = prefixes.copy()
        altered[i] = None
        expected = decisions.copy()
        expected[i] = dict(Status="Unknown", Eligible=None, Cue=None)
        if canonical([classify(p) for p in altered]) != canonical(expected):
            raise ValueError(f"{row['Case']}: dropping prefix {i} changed other slots or inferred a result")
    return len(rows)


def review(directory, raw):
    records, checked = clock.verified_records(directory, raw)
    receiver = PrefixReceiver()
    rows = []
    for probe in checked["Checks"]:
        name = probe["Case"]
        record = records[name]
        sent = probe["Windows"][1]["Sent"] if len(probe["Windows"]) == 2 else None
        inputs = samples.replay(receiver, record, probe, sent)
        if inputs != samples.reference(record, probe):
            raise ValueError(f"{name}: sample bytes disagree")
        prefix = receiver.prefix
        if record["EndStep"] == 6:
            if prefix or record["Reason"] != "Takeover":
                raise ValueError(f"{name}: unexpected second window")
            prefix = [dict(Kind="Takeover", Tick=6)]
        decision = classify(prefix)
        # The independent check uses only the number of windows and actual input bytes.
        if len(inputs) == 1:
            expected = dict(Status="NoWindow", Eligible=None, Cue=None)
        elif inputs[1] is None:
            expected = dict(Status="Timeout", Eligible=False, Cue=None)
        else:
            expected = dict(Status="OnTime", Eligible=True, Cue=list(bytes.fromhex(inputs[1])[:2]))
        if canonical(decision) != canonical(expected):
            raise ValueError(f"{name}: deadline and sampled input disagree")
        rows.append(dict(Case=name, Sent=sent, Delay=probe["Delay"], Through=probe["Through"],
                         Prefix=prefix, Decision=decision))

    counts = Counter(r["Decision"]["Status"] for r in rows)
    totals = dict(Checks=len(rows), **counts, Pairs=pairs(rows), RemovedUnknown=remove_one(rows))
    if totals != dict(Checks=33, OnTime=16, Timeout=16, NoWindow=1, Pairs=16, RemovedUnknown=33):
        raise ValueError("deadline totals disagree with §12.4.11")
    return dict(Totals=totals, Checks=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="saved synchronous evidence directory")
    parser.add_argument("clock", type=Path, help="saved clock review")
    args = parser.parse_args()
    print("PASS FLY-007 synthetic deadline review", review(args.directory, args.clock.read_bytes())["Totals"])
