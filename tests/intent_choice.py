"""FLY-007 synthetic observations and observer-side scoring. No pilot or engine."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

from exploration_drive import save
from exploration_drive_audit import canonical
from intent_choice_audit import verify, version_digest

RULES = {"ATower": ("Tower", "Arch"), "AArch": ("Arch", "Tower")}
CUES = ([1, 0], [0, 1], [0, 0])
D = 12


def frame(cue, tower_side, tick=0):
    """Only the two visible, symmetric observations in §12.2."""
    return dict(Version="FLY-007/frame-v1", Tick=tick, Cue=cue, Self=dict(Bank=0),
                Tower=dict(Visible=True, Side=tower_side), Arch=dict(Visible=True, Side=-tower_side))


def check_cue(cue):
    if not isinstance(cue, list) or any(type(x) is not int for x in cue) or cue not in CUES:
        raise ValueError("missing or invalid delivery")


def drive_bytes(obs):
    """Validate the entire nested payload before crossing the input boundary."""
    if not isinstance(obs, dict) or not isinstance(obs.get("Tower"), dict):
        raise ValueError("missing observation")
    cue, tick, side = obs.get("Cue"), obs.get("Tick"), obs["Tower"].get("Side")
    check_cue(cue)
    if (type(tick) is not int or tick < 0 or tick % 6 or type(side) is not int or side not in (-1, 1)
            or canonical(obs) != canonical(frame(cue, side, tick))):
        raise ValueError("unexpected observation or extra input")
    return canonical(obs).encode()


class Delivery:
    """One current frame per window. Retry only the identical last sample."""

    def __init__(self):
        self.reset()

    def reset(self):
        self.tick = 0
        self.last = None

    def sample(self, obs, *, paused=False, retry=False):
        if paused:
            if obs is not None or retry:
                raise ValueError("no sampling while paused")
            return None
        raw = drive_bytes(obs)
        if retry:
            if raw != self.last:
                raise ValueError("retry mismatch")
            return self.last
        if obs["Tick"] != self.tick:
            raise ValueError("missing, repeated or out-of-order frame")
        self.tick += 6
        self.last = raw
        return raw


def static_examples():
    return [dict(Rule=rule, Frame=frame(cue.copy(), side)) for rule in RULES for cue in CUES for side in (-1, 1)]


def target(rule, cue):
    check_cue(cue)
    if rule not in ("ATower", "AArch"):
        raise ValueError("unknown scoring convention")
    return RULES[rule][cue.index(1)] if any(cue) else None


def score_static(row):
    raw = Delivery().sample(row.get("Frame"))
    obs = json.loads(raw)
    goal = target(row.get("Rule"), obs["Cue"])
    result = dict(DriveSHA256=sha256(raw).hexdigest(), Target=goal, Side=None, Hits=None,
                  Sum=None, Product=None, Command=None, Applied=None, Trajectory=None, First=None, Success=None)
    if goal is not None:
        # Observer only. Both arithmetic checks already know the convention.
        c = 1 if goal == "Tower" else -1
        x = -obs["Tower"]["Side"]
        left = obs[goal]["Side"] < 0
        add, product = c+x-1, c*x
        predictions = dict(Left=True, CueOnly=obs["Cue"][0] == 1, Tower=x > 0, Arch=x < 0,
                           Sum=add > 0, Product=product > 0)
        result.update(Side="Left" if left else "Right", Sum=add, Product=product,
                      Hits={key: guess == left for key, guess in predictions.items()})
    return result


def static_counts(rows):
    counts = {}
    for rule in RULES:
        cells = [r["Result"] for r in rows if r["Rule"] == rule]
        scored = [c["Hits"] for c in cells if c["Target"] is not None]
        counts[rule] = dict(Planned=len(scored), NoCue=len(cells)-len(scored),
                            **{k: sum(h[k] for h in scored) for k in scored[0]})
    return counts


def event_examples():
    """Zone occupancy at each step, including the required outside start."""
    cases = [
        ("AtCutoff", "Normal", 12, {12: ("Tower", False)}),
        ("WrongFirst", "Normal", 12, {6: ("Arch", False), 12: ("Tower", True)}),
        ("NoChoice", "Normal", 12, {}),
        ("Interrupted", "Takeover", 8, {6: ("Tower", False)}),
    ]
    rows = []
    for name, reason, end, entries in cases:
        steps = []
        for t in range(end+1):
            zone, arrived = entries.get(t, (None, False))
            steps.append(dict(Step=t, Zone=zone, Arrived=arrived))
        rows.append(dict(Case=name, Rule="ATower", Cue=[1, 0], DeliveryTick=0, EndStep=end,
                         Reason=reason, Steps=steps))
    return rows


def score_event(row):
    goal = target(row.get("Rule"), row.get("Cue"))
    end, reason, tick = row.get("EndStep"), row.get("Reason"), row.get("DeliveryTick")
    if (type(tick) is not int or tick != 0 or type(end) is not int or not 0 <= end <= D
            or reason not in ("Normal", "Takeover", "Timeout", "LossOfControl", "OutOfBounds", "Fault")
            or (reason == "Normal" and end != D) or "Steps" not in row):
        raise ValueError("invalid delivery or termination")
    steps = row["Steps"]
    s = dict(Target=goal, Reason=reason, Complete=steps is not None, First=None, FirstStep=None,
             Success=None, Arrived=None, ArrivalStep=None)
    if steps is None:
        return s
    if not isinstance(steps, list) or len(steps) != end+1:
        raise ValueError("missing steps or continuation after termination")
    for t, sample in enumerate(steps):
        if (not isinstance(sample, dict) or set(sample) != {"Step", "Zone", "Arrived"}
                or type(sample["Step"]) is not int or sample["Step"] != t
                or sample["Zone"] not in (None, "Tower", "Arch") or type(sample["Arrived"]) is not bool
                or (sample["Arrived"] and sample["Zone"] is None) or (t == 0 and sample["Zone"] is not None)):
            raise ValueError(f"invalid zone evidence at step {t}")
        if s["First"] is None and sample["Zone"] is not None:
            s.update(First=sample["Zone"], FirstStep=t)
        if sample["Arrived"] and sample["Zone"] == goal and s["ArrivalStep"] is None:
            s["ArrivalStep"] = t
    if goal is not None:
        s.update(Success=s["First"] == goal and reason == "Normal", Arrived=s["ArrivalStep"] is not None)
    return s


def event_summary(rows):
    free = dict(Planned=0, Tower=0, Arch=0, Unchosen=0, Missing=0)
    counts = dict(Planned=0, Success=0, Arrived=0, InterruptedAfterArrival=0, Complete=True,
                  FailureCounts=dict(Interrupted=0, WrongFirst=0, Unchosen=0),
                  Failures=[], Missing=[], NoCue=free)
    seen = set()
    for row in rows:
        name = row.get("Case")
        if not isinstance(name, str) or not name or name in seen:
            raise ValueError("missing or duplicate case")
        seen.add(name)
        s = score_event(row)
        if not s["Complete"]:
            counts["Complete"] = False
            counts["Missing"].append(name)
        if s["Target"] is None:
            free["Planned"] += 1
            free[(s["First"] or "Unchosen") if s["Complete"] else "Missing"] += 1
            continue
        counts["Planned"] += 1
        if s["Success"] is False:
            counts["Failures"].append(name)
            if s["Reason"] != "Normal":
                category = "Interrupted"
            else:
                category = "Unchosen" if s["First"] is None else "WrongFirst"
            counts["FailureCounts"][category] += 1
        counts["Success"] += s["Success"] is True
        if s["Arrived"]:
            counts["Arrived"] += 1
            counts["InterruptedAfterArrival"] += s["Reason"] != "Normal"
    return counts


def paired_counts(groups):
    """One convention, four planned slots per group in A-L, A-R, B-L, B-R order."""
    if not groups or any(len(g) != 4 or any(v is not None and type(v) is not bool for v in g) for g in groups):
        raise ValueError("expected four planned slots per group")

    def pairs(indices):
        return dict(Success=sum(g[i] is True and g[j] is True for g in groups for i, j in indices),
                    Planned=2*len(groups))

    return dict(ByCell=[sum(g[i] is True for g in groups) for i in range(4)],
                ChangeCue=pairs(((0, 2), (1, 3))), ChangeSide=pairs(((0, 1), (2, 3))),
                AllFour=dict(Success=sum(all(g) for g in groups), Planned=len(groups)),
                Complete=all(None not in g for g in groups))


def report():
    cells, events = static_examples(), event_examples()
    inputs = dict(Static=cells, Events=events)
    static = [dict(**r, Result=score_static(r)) for r in cells]
    result = dict(Format="FLY-007/choice-v1", VersionSHA256=version_digest(),
                  InputSHA256=sha256(canonical(inputs).encode()).hexdigest(), Cutoff=D,
                  Static=static, StaticCounts=static_counts(static),
                  Events=[dict(**r, Result=score_event(r)) for r in events],
                  EventCounts=event_summary(events), Paired=None)
    verify(json.dumps(result))
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true", help="independently check an existing report")
    args = parser.parse_args()
    if args.verify:
        verify(args.output.read_bytes())
        print("PASS FLY-007 choice verification")
    else:
        print("PASS FLY-007 synthetic choice", save(report(), args.output))
