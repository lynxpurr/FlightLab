"""FLY-007 §12.4.14. Synthetic identity relationships only, no geometry or sampling."""
from itertools import combinations

from intent_design import fields, identifier, parse, read_design, validate


class DuplicatePair(ValueError):
    pass


class SeenOutsideDev(ValueError):
    pass


def symbols():
    """Hand symbols stand in for independently supplied forward and reflected identities."""
    rows = (("a", "b", "01", "02"), ("c", "d", "03", "04"), ("e", "f", "05", "06"),
            ("g", "h", "07", "08"), ("i", "j", "09", "10"), ("k", "l", "11", "12"),
            ("m", "n", "13", "14"))
    current = {}
    for left, right, a, b in rows:
        current[left], current[right] = (a, b), (b, a)
    return current, {"f": ("06", "05")}


def audit(plan, current, history):
    """Return known development groups. Absence of a match never proves novelty."""
    splits = validate(plan)
    views = {name for members in plan["Splits"].values() for name in members}
    fields(current, views, "direction identities")
    fields(history, plan["PreviouslySeen"], "historical identities")
    if not history:
        raise ValueError("missing historical evidence for the synthetic review")

    # One identity must have the same inverse everywhere, including old aliases.
    inverse = {}
    for records in (current, history):
        for name, pair in records.items():
            if type(pair) is not tuple or len(pair) != 2:
                raise ValueError(f"{name}: missing forward or reflected identity")
            a, b = map(identifier, pair)
            if a == b or inverse.setdefault(a, b) != b or inverse.setdefault(b, a) != a:
                raise ValueError(f"{name}: ambiguous reflected identity")

    owners = {}
    for group in plan["Groups"]:
        name = group["Id"]
        pair = current[group["Original"]]
        if current[group["Mirror"]] != pair[::-1]:
            raise ValueError(f"{name}: directions are not reciprocal")
        key = min(pair)
        if key in owners:
            raise DuplicatePair(f"{name}: duplicate identity of {owners[key]}")
        owners[key] = name

    seen = set()
    for label, pair in history.items():
        if label in current and current[label] != pair:
            raise ValueError(f"{label}: identity changed under the same name")
        name = owners.get(min(pair))
        if name is not None:
            if splits[name] != "Dev":
                raise SeenOutsideDev(f"{name}: seen identity in {splits[name]}")
            seen.add(name)
    return sorted(seen)


def review():
    plan = parse(read_design())
    current, history = symbols()
    known = audit(plan, current, history)
    extended = dict(plan, PreviouslySeen=["f", "past"])
    blocked = allowed = duplicates = 0
    for view, pair in current.items():
        try:
            seen = audit(extended, current, dict(history, past=pair))
        except SeenOutsideDev:
            if view in "efgh":
                raise
            blocked += 1
        else:
            if view not in "efgh" or seen != (["G3"] if view in "ef" else ["G3", "G4"]):
                raise ValueError(f"{view}: historical alias missed or wrong group reported")
            allowed += 1

    for source, target in combinations(plan["Groups"], 2):
        for direction in ("Original", "Mirror"):
            pair = current[source[direction]]
            changed = current.copy()
            changed[target["Original"]], changed[target["Mirror"]] = pair, pair[::-1]
            try:
                audit(plan, changed, history)
            except DuplicatePair:
                duplicates += 1
            else:
                raise ValueError("duplicate identity not detected")
    totals = dict(SeenDev=known, Blocked=blocked, AllowedDev=allowed, Duplicates=duplicates)
    if totals != dict(SeenDev=["G3"], Blocked=10, AllowedDev=4, Duplicates=42):
        raise ValueError("unexpected identity probe counts")
    return totals


if __name__ == "__main__":
    print("PASS FLY-007 synthetic identity relationships", review())
