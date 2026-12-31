"""Observer-only FLY-007 delivery checks for hand-filled events. No policy or shuffle generator."""
from collections import Counter
import json

from intent_choice import Delivery, score_event


def audit(event, frames, mode):
    """The event's Cue is the planned instruction. Only frames reach the sampler."""
    result = score_event(event)
    intended = event["Cue"]
    # These synthetic windows must each have at least one step before termination.
    if not isinstance(frames, list) or not frames or len(frames) != len(range(0, event["EndStep"], 6)):
        raise ValueError("expected one delivery per consumed window")
    stream = Delivery()
    samples = [stream.sample(f) for f in frames]
    delivered = json.loads(samples[0])["Cue"]
    if any(json.loads(raw)["Cue"] != delivered for raw in samples[1:]):
        raise ValueError("delivery changed during a sustained instruction")
    allowed = {
        "Free": not any(intended) and not any(delivered),
        "Silent": any(intended) and not any(delivered),
        "Normal": any(intended) and delivered == intended,
        "Shuffle": any(intended) and any(delivered),
    }
    if not allowed.get(mode):
        raise ValueError("inconsistent instruction and delivery")
    return dict(**result, Samples=samples, Delivered=delivered, Planned=int(any(intended)),
                Changed=intended != delivered)


def audit_shuffle(plan, records):
    """Check a supplied permutation within one scoring convention, including fixed points."""
    if not plan or len(records) != len(plan):
        raise ValueError("incomplete shuffle")
    before, after = Counter(), Counter()
    seen = set()
    counts = dict(Planned=len(plan), Changed=[], Success=0, Complete=True)
    for event, record in zip(plan, records, strict=True):
        name = event.get("Case")
        if (not isinstance(name, str) or not name or name in seen or event.get("Rule") != plan[0].get("Rule")
                or not isinstance(record, dict) or record.get("Case") != name):
            raise ValueError("wrong shuffle case or convention")
        seen.add(name)
        row = audit(event, record.get("Frames"), "Shuffle")
        before[tuple(event["Cue"])] += 1
        after[tuple(row["Delivered"])] += 1
        if row["Changed"]:
            counts["Changed"].append(name)
        counts["Success"] += row["Success"] is True
        counts["Complete"] &= row["Complete"]
    if before != after:
        raise ValueError("deliveries are not a permutation of planned cues")
    return counts
