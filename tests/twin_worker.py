"""MA-03 worker. A venv launcher and the Python interpreter can have different PIDs."""
import os
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "flybrain"))
import landmarks


def main():
    print(os.getpid(), flush=True)
    if sys.argv[1:] == ["--stall"]:
        send = landmarks.send

        def delayed(**fields):
            if fields.get("Window") == 1:
                print("MA03_STALLED", file=sys.stderr, flush=True)
                time.sleep(60)
            send(**fields)

        landmarks.send = delayed
    elif sys.argv[1:]:
        raise ValueError("unexpected MA-03 arguments")
    landmarks.main()


if __name__ == "__main__":
    main()
