"""Reserve two private coast layouts. Only the commitment goes into the fit."""
import hashlib
import json
from pathlib import Path
import secrets
import sys

PLAN = Path(__file__).resolve().parents[1] / "docs/flybrain-coast-train-v1.json"
PLAN_HASH = "9C227BC1432F23489BC7A9B7F04D669B0F9431E735EDE272E1CB88B24958301C"


def seal(folder):
    raw = PLAN.read_bytes()
    if hashlib.sha256(raw).hexdigest().upper() != PLAN_HASH:
        raise ValueError("Unexpected training plan")
    blind = json.loads(raw)["Blind"]
    rng = secrets.SystemRandom()
    choices = {name: rng.sample(blind[name], 2) for name in ("A", "B", "C", "Offset")}
    layouts = [dict({name: values[i] for name, values in choices.items()},
                    Shift=rng.randint(*bounds), Seed=blind["Seed"] + 2*i)
               for i, bounds in enumerate(blind["Shift"])]
    folder = folder.resolve()
    if PLAN.parents[1] in [folder, *folder.parents]:
        raise ValueError("Keep the private layouts outside the checkout")
    folder.mkdir(parents=True, exist_ok=False)
    blob = json.dumps(dict(Salt=secrets.token_hex(32), Layouts=layouts), sort_keys=True).encode()
    (folder / "private.json").write_bytes(blob)
    commitment = hashlib.sha256(blob).hexdigest().upper()
    (folder / "commitment.txt").write_bytes(commitment.encode())
    print("Reserved holdout SHA-256", commitment)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("coast_split.py <new private directory>")
    seal(Path(sys.argv[1]))
