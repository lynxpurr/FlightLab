"""Protocol v1 diagnostic worker. Uses no neural model or environment packages."""

import hashlib
import json
import math
from pathlib import Path
import sys
import time

LIMIT = 65536
POLICY = sys.argv[1]
FAULT = sys.argv[2] if len(sys.argv) == 3 else ""
MODEL = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
MAPPING = hashlib.sha256(("mock-v1/" + POLICY).encode()).hexdigest()


def send(kind, **values):
    line = json.dumps(dict(v=1, type=kind, **values), allow_nan=False).encode() + b"\n"
    if len(line) > LIMIT:
        raise ValueError("line length")
    sys.stdout.buffer.write(line)
    sys.stdout.buffer.flush()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def main():
    require(POLICY in ("zero", "feedback"), "unknown mock policy")
    ready = False
    episode = None
    seq = 0
    while line := sys.stdin.buffer.readline(LIMIT + 1):
        require(len(line) <= LIMIT and line.endswith(b"\n"), "framing")
        msg = json.loads(line.decode("utf-8"))
        require(msg["v"] == 1, "version")
        kind = msg["type"]
        if kind == "hello" and not ready:
            require(msg["backend"] == "mock" and msg["window_us"] == 50000, "capabilities")
            if FAULT == "load-timeout":
                time.sleep(60)
            send(
                "ready",
                backend="mock",
                python=sys.version.split()[0],
                model=MODEL,
                mapping=MAPPING,
                window_us=50000,
                persistent=FAULT != "capability",
            )
            ready = True
        elif kind == "reset" and ready:
            require(
                msg["episode"]
                and msg["episode"] != episode
                and msg["model"] == MODEL
                and msg["mapping"] == MAPPING
                and msg["ratio"] == 1
                and type(msg["seed"]) is int,
                "reset",
            )
            episode, seq = msg["episode"], 0
            if FAULT == "reset-timeout":
                time.sleep(60)
            send("reset_ok", episode=episode)
        elif kind == "step" and episode:
            require(msg["episode"] == episode and msg["seq"] == seq and msg["tick"] == 6 * seq, "clock")
            obs = msg["obs"]
            require(len(obs) == 12 and all(math.isfinite(v) for v in obs), "observation")
            u = [0, 0, 0, 0]
            if POLICY == "feedback":
                # Exercise all four axes with a bounded, observation-dependent signal.
                u = [
                    math.tanh(x)
                    for x in (
                        0.002 * obs[0] - 0.04 * obs[3],
                        obs[2] - 2 * obs[5],
                        0.5 * obs[2],
                        0.03 * obs[1] - 0.7 * (obs[10] - 0.128),
                    )
                ]
            reply = dict(episode=episode, seq=seq, tick=6 * seq, u=u)
            if seq == 1:
                if FAULT == "hang":
                    time.sleep(60)
                if FAULT == "delay":
                    time.sleep(0.3)
                if FAULT == "exit":
                    return 8
                if FAULT == "stderr":
                    sys.stderr.write("x" * 200000)
                    sys.stderr.flush()
                if FAULT == "error":
                    send("error", code="mock", reason="injected")
                    return 1
                if FAULT in ("truncated", "long", "version", "nan", "duplicate-key", "utf8"):
                    raw = json.dumps(dict(v=1, type="action", **reply)).encode()
                    sys.stdout.buffer.write(
                        {
                            "truncated": raw,
                            "long": b" " * LIMIT + raw + b"\n",
                            "version": raw.replace(b'"v": 1', b'"v": 2') + b"\n",
                            "nan": raw.replace(b"[0,", b"[NaN,") + b"\n",
                            "duplicate-key": b'{"v":1,' + raw[1:] + b"\n",
                            "utf8": b"\xff\n",
                        }[FAULT]
                    )
                    sys.stdout.buffer.flush()
                    return 0
                if FAULT == "order":
                    reply["seq"] += 1
                if FAULT == "duplicate":
                    reply.update(seq=0, tick=0)
                if FAULT == "tick":
                    reply["tick"] += 1
                if FAULT == "stale":
                    reply["episode"] = "old"
                if FAULT == "bounds":
                    u[2] = 1.01
                if FAULT == "shape":
                    u.pop()
            send("action", **reply)
            seq += 1
        elif kind == "close" and ready:
            if FAULT == "close-timeout":
                time.sleep(60)
            send("closed")
            return 0
        else:
            raise ValueError("unexpected message")
    return 1


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (KeyError, ValueError, TypeError, OverflowError) as exc:
        send("error", code="invalid", reason=str(exc)[:128])
        sys.exit(2)
