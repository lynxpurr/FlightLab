"""CT-05 fresh paired controls. Only a salted commitment is supplied to the fit."""
import hashlib
import json
from pathlib import Path
import secrets
import sys

PLAN = Path(__file__).resolve().parents[1] / "docs/flybrain-coast-controls-v1.json"
EXPECTED = "06F61371AEE211037C850A81BE1D6C1CC3288AB7BA5DC21C8E09D9397144222E"


def plan():
    raw = PLAN.read_bytes()
    if hashlib.sha256(raw).hexdigest().upper() != EXPECTED:
        raise ValueError("CT-05 plan changed")
    return json.loads(raw)


def reserve(folder):
    folder = folder.resolve()
    if folder.is_relative_to(PLAN.parents[1]):
        raise ValueError("Choose a private destination outside the repository")
    fresh = plan()["Fresh"]
    rng = secrets.SystemRandom()
    columns = {k: rng.sample(fresh[k], 2) for k in ("A", "B", "C", "Offset")}
    rows = [dict({k: values[i] for k, values in columns.items()},
                 Shift=rng.randint(*bounds), Seed=fresh["Seed"] + 2*i)
            for i, bounds in enumerate(fresh["Shift"])]
    raw = json.dumps(dict(Salt=secrets.token_hex(32), Layouts=rows), sort_keys=True).encode()
    folder.mkdir(exist_ok=False, parents=True)
    (folder / "private.json").write_bytes(raw)
    commitment = hashlib.sha256(raw).hexdigest().upper()
    (folder / "commitment.txt").write_bytes(commitment.encode())
    return commitment


if __name__ == "__main__":
    print(reserve(Path(sys.argv[1])))
