"""One protocol-v2 session for the frozen coastal candidate."""
import json
from pathlib import Path
import sys
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
from coast import MAX_LINE, flatten, unique
import coast_model as model
from full import require


def receive():
    line = sys.stdin.buffer.readline(MAX_LINE + 1)
    require(line.endswith(b"\n") and len(line) <= MAX_LINE, "invalid line")
    frame = json.loads(line.decode("utf-8"), object_pairs_hook=unique)
    require(type(frame) is dict and type(frame["v"]) is int and frame["v"] == 2, "invalid protocol")
    return frame


def send(kind, **data):
    print(json.dumps(dict(v=2, type=kind, **data), allow_nan=False, separators=(",", ":")), flush=True)


def serve(sha, brain, weights):
    contract = dict(backend="Coast-B0", suite="coast-v1", width=38, window_us=50000, model=sha)
    require(receive() == dict(v=2, type="hello", **contract), "coast handshake")
    send("ready", **contract)
    reset = receive()
    episode = reset["episode"]
    require(reset == dict(v=2, type="reset", episode=episode)
            and uuid.UUID(episode).hex == episode and uuid.UUID(episode).version == 4, "episode")
    brain.reset()
    send("reset_ok", episode=episode)
    seq = 0
    while True:
        frame = receive()
        if frame == dict(v=2, type="close"):
            send("closed")
            return
        require(frame.keys() == {"v", "type", "episode", "seq", "tick", "obs", "scene"}
                and frame["type"] == "step" and frame["episode"] == episode
                and type(frame["seq"]) is int and frame["seq"] == seq
                and type(frame["tick"]) is int and frame["tick"] == 6*seq, "coast decision clock")
        values = flatten(frame["obs"], frame["scene"])
        stats = brain.step(values)
        raw = model.decode(stats["counts"], weights)
        send("action", episode=episode, seq=seq, tick=6*seq, seen=values,
             u=[max(-1., min(1., x)) for x in raw], neural=dict(raw=raw, **stats))
        seq += 1


if __name__ == "__main__":
    fingerprint, runner, readout = model.load(Path(sys.argv[1]))
    try:
        serve(fingerprint, runner, readout)
    finally:
        runner.cpu.close()
