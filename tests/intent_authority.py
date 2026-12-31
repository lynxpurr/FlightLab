"""Hand-entered FLY-007 review traces, independent of delivery, scoring and flight."""
from copy import deepcopy

from exploration_drive_audit import canonical
from intent_design import fields


def examples():
    """The letters in the last column are transcribed independently of submissions."""
    rows = {}
    for case, reason, end, decisions, steps in (
            ("Normal", "Normal", 12, (True, True), "AAAAAABBBBBB"),
            ("Takeover", "Takeover", 8, (True, True), "AAAAAABB"),
            ("Boundary", "Takeover", 6, (True,), "AAAAAA"),
            ("Rejected", "Rejected", 6, (True, False), "AAAAAA")):
        windows, submissions, applied = [], [], []
        for i, ok in enumerate(decisions):
            name = case+"."+"AB"[i]+"."
            axes = dict(Roll=dict(Source="Pilot", Id=name+"Roll", Value=(.25, -.25)[i]),
                        Yaw=dict(Source="Pilot", Id=name+"Yaw", Value=-.125),
                        Pitch=dict(Source="Assist", Id=name+"Pitch", Value=(0, .125)[i]),
                        Thrust=dict(Source="Assist", Id=name+"Thrust", Value=0))
            windows.append(dict(Sampled=i*6, Ready=i*6, Axes=axes))
            submissions.append(dict(Tick=i*6, Accepted=ok, Axes=deepcopy(axes)))
        for step, label in enumerate(steps, 1):
            values = {"A": (.25, -.125, 0, 0), "B": (-.25, -.125, .125, 0)}[label]
            axes = {}
            for axis, value in zip(("Roll", "Yaw", "Pitch", "Thrust"), values, strict=True):
                source = "Assist" if axis in ("Pitch", "Thrust") else "Pilot"
                axes[axis] = dict(Source=source, Id=f"{case}.{label}.{axis}", Value=value)
            applied.append(dict(Step=step, Axes=axes))
        rows[case] = dict(Case=case, Reason=reason, EndStep=end, Windows=windows,
                          Submissions=submissions, Applied=applied)
    return rows


def check(row):
    """Check only the four specified traces. Never reconstruct an absent layer as evidence."""
    fields(row, ("Case", "Reason", "EndStep", "Windows", "Submissions", "Applied"), "authority trace")
    case, end, reason = row["Case"], row["EndStep"], row["Reason"]
    expected = {"Normal": ("Normal", 12), "Boundary": ("Takeover", 6),
                "Takeover": ("Takeover", 8), "Rejected": ("Rejected", 6)}
    if (not isinstance(case, str) or type(end) is not int or expected.get(case) != (reason, end)):
        raise ValueError("unexpected trace or termination")
    windows, submissions, applied = row["Windows"], row["Submissions"], row["Applied"]
    times = [0] if end == 6 and reason == "Takeover" else [0, 6]
    for layer in (windows, submissions, applied):
        if layer is not None and not isinstance(layer, list):
            raise ValueError(f"{case}: invalid trace layer")
    if not windows or len(windows) != len(times) or (submissions is not None and len(submissions) != len(times)):
        raise ValueError(f"{case}: missing or extra decision")

    # Check permissions independently of agreement between the three layers.
    owners = dict(Pitch="Assist", Thrust="Assist", Roll="Pilot", Yaw="Pilot")
    commands = {"A": dict(Roll=.25, Pitch=0, Yaw=-.125, Thrust=0),
                "B": dict(Roll=-.25, Pitch=.125, Yaw=-.125, Thrust=0)}
    accepted = {} if submissions is not None else None
    for i, t in enumerate(times):
        label = "AB"[i]
        axes = {axis: dict(Source=owner, Id=f"{case}.{label}.{axis}", Value=commands[label][axis])
                for axis, owner in owners.items()}
        if canonical(windows[i]) != canonical(dict(Sampled=t, Ready=t, Axes=axes)):
            raise ValueError(f"{case}: unexpected decision at {t}")
        if submissions is not None:
            ok = not (reason == "Rejected" and t == end)
            if canonical(submissions[i]) != canonical(dict(Tick=t, Accepted=ok, Axes=axes)):
                raise ValueError(f"{case}: invalid submission at {t}")
            accepted[label] = submissions[i]["Accepted"]

    counts = None
    if applied is not None:
        if len(applied) != end:
            raise ValueError(f"{case}: incomplete steps or continuation after termination")
        if accepted is not None:
            counts = dict.fromkeys(owners, 0)
        for step, item in enumerate(applied, 1):
            fields(item, ("Step", "Axes"), "applied step")
            if type(item["Step"]) is not int or item["Step"] != step:
                raise ValueError(f"{case}: incorrect step {step}")
            fields(item["Axes"], owners, "applied axes")
            # At t=6 the first command still owns step 6. A rejected command owns no steps.
            decision = windows[(step-1)//6]
            for axis, actual in item["Axes"].items():
                if canonical(actual) != canonical(decision["Axes"][axis]):
                    raise ValueError(f"{case}: inconsistent step {step} axis {axis}")
                if counts is not None and accepted.get("B") and actual["Id"] == submissions[1]["Axes"][axis]["Id"]:
                    counts[axis] += 1
    return dict(Accepted=accepted, BSteps=counts)
