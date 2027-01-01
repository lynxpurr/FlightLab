"""Observer-only delivery plan for the pinned synthetic split in §12.4.5."""
from copy import deepcopy
from hashlib import sha256

from exploration_drive_audit import canonical
from intent_design import EXAMPLE_SHA256, RULES, fields, parse, read_design, reference, slots
import intent_matrix

SOURCED = "FLY-007/sourced-scores-v1"


def planned(plan):
    groups = {g["Id"]: g for g in plan["Groups"]}
    for s in slots(plan):
        if s["Split"] == "Train":
            continue
        source = None
        delivered = [0, 0]
        if s["Mode"] in ("Normal", "Shuffle"):
            cue, side = s["Cell"]
            group = groups[s["Group"]]
            swap_left = (group["Shuffle"] % 2 == 1) != (s["View"] == group["Mirror"])
            if s["Mode"] == "Shuffle" and (side == "L") == swap_left:
                cue = "B" if cue == "A" else "A"
            source = dict(s, Cell=cue+side)
            delivered = [int(cue == "A"), int(cue == "B")]
        yield dict(Slot=s, Source=source, Delivered=delivered)


def check_delivery(row, expected):
    if canonical(row["Source"]) != canonical(expected["Source"]):
        raise ValueError("incorrect delivery source")
    if canonical(row["Delivered"]) != canonical(expected["Delivered"]):
        raise ValueError("cue differs from scheduled delivery")


def audit(plan, rows):
    """Use the explicit view table, independent slot expansion and the original 56 tasks."""
    blocks = {view: 0 for view in "ehilm"} | {view: 1 for view in "fgjkn"}
    tasks = {t["Case"]: t for t in intent_matrix.schedule()}
    remaining = {canonical(s) for s in reference(plan) if s["Split"] in ("Dev", "Holdout")}
    for row in rows:
        fields(row, ("Slot", "Source", "Delivered"), "planned delivery")
        s = row["Slot"]
        key = canonical(s)
        if key not in remaining:
            raise ValueError("duplicate or unexpected delivery slot")
        remaining.remove(key)
        block = blocks[s["View"]]
        task = tasks[f'{s["Rule"]}.{block}.{s["Mode"]}.{s["Cell"]}']
        donor = tasks.get(task["Source"])
        expected = dict(Source=None, Delivered=[0, 0])
        if donor is not None:
            expected = dict(Source=dict(s, Cell=donor["Cell"]), Delivered=donor["Cue"])
        check_delivery(row, expected)
    if remaining:
        raise ValueError("incomplete delivery schedule")


class Schedule:
    """Validate once per operation. Keep the originals separate from editable table rows."""

    def __init__(self, raw):
        self.plan = parse(raw, expected=EXAMPLE_SHA256)
        self.digest = sha256(raw).hexdigest()
        rows = list(planned(self.plan))
        audit(self.plan, rows)
        self.by_slot = {canonical(row["Slot"]): row for row in rows}

    def template(self, split, rule, control, metric):
        if (split not in ("Dev", "Holdout") or rule not in RULES or control not in ("Shuffle", "Silent")
                or metric not in ("Success", "Arrived")):
            raise ValueError("invalid template selection")
        rows = []
        for entry in self.by_slot.values():
            s = entry["Slot"]
            if s["Split"] == split and s["Rule"] == rule and s["Mode"] in ("Normal", control):
                rows.append(dict(deepcopy(entry), Hit=None))
        return dict(Format=SOURCED, DesignSHA256=self.digest, Split=split,
                    Rule=rule, Control=control, Metric=metric, Rows=rows)


def schedule(raw):
    return list(Schedule(raw).by_slot.values())


def template(split, rule, control, metric):
    return Schedule(read_design()).template(split, rule, control, metric)
