"""FLY-007 §12.4.15. Bind symbolic permissions only. No weights, labels or training."""
from collections import Counter
from copy import deepcopy
from hashlib import sha256

from exploration_drive_audit import canonical
import intent_design as design


def digest(rule, fit, demos):
    key = dict(DesignSHA256=design.EXAMPLE_SHA256, Rule=rule, Fit=fit,
               Demos=sorted(demos, key=canonical))
    return sha256(canonical(key).encode("utf8")).hexdigest()


def binding_set(data):
    return sha256(canonical(sorted(f["Binding"] for f in data["Fits"])).encode()).hexdigest()


def bind(raw):
    plan = design.parse(raw, expected=design.EXAMPLE_SHA256)
    demos = {r: [] for r in design.RULES}
    evaluation = []
    for slot in design.slots(plan):
        if slot["Mode"] == "Demo":
            demos[slot["Rule"]].append(slot)
        else:
            evaluation.append(slot)
    fits, bindings = [], {}
    for rule, seeds in plan["Fits"].items():
        for seed in seeds:
            binding = digest(rule, seed, demos[rule])
            bindings[rule, seed] = binding
            fits.append(dict(Rule=rule, Fit=seed, Demos=deepcopy(demos[rule]), Binding=binding))
    return dict(Fits=fits, Evaluation=[
        dict(Slot=s, Binding=bindings[s["Rule"], s["Fit"]]) for s in evaluation])


def verify(raw, data):
    """Derive both allowed sources and expected consumers from the partition members."""
    plan = design.parse(raw, expected=design.EXAMPLE_SHA256)
    design.fields(data, ("Fits", "Evaluation"), "source review")
    if not all(isinstance(v, list) for v in data.values()):
        raise ValueError("expected fit and evaluation lists")

    slots = list(design.reference(plan))
    train = [s for s in slots if s["Split"] == "Train"]
    expected = {}
    for s in slots:
        key = s["Rule"], s["Fit"]
        if s["Split"] != "Train" and key not in expected:
            demos = [d for d in train if d["Rule"] == s["Rule"]]
            expected[key] = (sorted(map(canonical, demos)), digest(*key, demos))

    remaining = expected.copy()
    references = 0
    for item in data["Fits"]:
        design.fields(item, ("Rule", "Fit", "Demos", "Binding"), "fit permission")
        rule, seed, sources = item["Rule"], item["Fit"], item["Demos"]
        if (type(rule) is not str or type(seed) is not int or (rule, seed) not in remaining
                or not isinstance(sources, list)):
            raise ValueError("unknown or repeated fit")
        allowed, binding = remaining.pop((rule, seed))
        if sorted(map(canonical, sources)) != allowed or item["Binding"] != binding:
            raise ValueError(f"{rule} {seed}: incorrect training permissions or binding")
        references += len(sources)
    if remaining:
        raise ValueError("missing fit permissions")

    wanted = {canonical(s): expected[s["Rule"], s["Fit"]][1]
              for s in slots if s["Split"] != "Train"}
    counts = Counter()
    for row in data["Evaluation"]:
        design.fields(row, ("Slot", "Binding"), "evaluation binding")
        slot = row["Slot"]
        key = canonical(slot)
        if key not in wanted or row["Binding"] != wanted.pop(key):
            raise ValueError(f"wrong fit, repeated or unexpected slot: {key}")
        counts[slot["Split"]] += 1
    if wanted:
        raise ValueError("unbound evaluation slots")
    return dict(Fits=len(expected), References=references, Demos=len(train),
                Dev=counts["Dev"], Holdout=counts["Holdout"])


if __name__ == "__main__":
    raw = design.read_design()
    permissions = bind(raw)
    totals = verify(raw, permissions)
    print("PASS FLY-007 symbolic fit sources", totals, binding_set(permissions))
