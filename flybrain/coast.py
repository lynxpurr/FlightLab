"""FLY-002 protocol v2. Stdlib-only zero and observation-only rule drivers."""
import json
import math
import sys
import uuid

MAX_LINE = 65536


def require(condition):
    if not condition:
        raise ValueError("invalid coast frame")


def unique(pairs):
    obj = dict(pairs)
    require(len(obj) == len(pairs))
    return obj


def numbers(row, width):
    require(isinstance(row, list) and len(row) == width)
    require(all(type(x) in (int, float) and math.isfinite(x) for x in row))
    return row


def flatten(obs, scene):
    values = numbers(obs, 12).copy()
    require(isinstance(scene, dict) and scene.keys() == {"gates", "near"})
    for name, width in (("gates", 5), ("near", 8)):
        rows = scene[name]
        require(isinstance(rows, list) and len(rows) == 2)
        empty = False
        for row in rows:
            values.extend(numbers(row, width))
            if row[0] == 0:
                require(not any(row))
                empty = True
            else:
                require(not empty and row[0] == 1 and row[-1] > 0)
                if name == "near":
                    require(sum(x*x for x in row[1:4]) <= 1500**2)
    return values


def coast_rule(values):
    """Estimate horizontal traffic position at closest approach along the course."""
    heading = -values[2]
    speed = 100 - values[1]
    own_vx = speed * math.sin(heading)
    target = 0.0

    def margin(gate):
        gap = math.inf
        for slot in (22, 30):
            valid, dx, _, ds, dvx, _, dvs, radius = values[slot:slot+8]
            if valid and ds >= 0 and dvs < 0:
                # Heading lags or leads ground track in a turn. Do not extrapolate
                # slow apparent motion inside a 6% airspeed uncertainty band.
                vx = dvx + own_vx
                predicted = dx if abs(vx) <= .06 * speed else dx + vx * ds / -dvs
                gap = min(gap, abs(gate[1] - predicted) - radius)
        return gap

    if values[12]:
        gate = values[12:17]
        if values[17] and margin(values[17:22]) > margin(gate) + 1e-7:
            gate = values[17:22]
        target = math.atan2(gate[1], max(180, gate[3] - 90))
    return [0, 0, max(-1, min(1, 6 * (target - heading))), 0]


def serve(source, output):
    def receive():
        line = source.readline(MAX_LINE + 1)
        require(line.endswith(b"\n") and len(line) <= MAX_LINE)
        msg = json.loads(line.decode("utf-8"), object_pairs_hook=unique)
        require(isinstance(msg, dict) and type(msg["v"]) is int and msg["v"] == 2)
        return msg

    def send(kind, **fields):
        output.write(json.dumps(dict(v=2, type=kind, **fields), allow_nan=False, separators=(",", ":")) + "\n")
        output.flush()

    hello = receive()
    policy = hello["backend"]
    require(policy in ("Z", "R"))
    contract = dict(suite="coast-v1", backend=policy, width=38, window_us=50000)
    require(hello == dict(v=2, type="hello", **contract))
    send("ready", **contract)
    reset = receive()
    episode = reset["episode"]
    require(reset == dict(v=2, type="reset", episode=episode))
    require(isinstance(episode, str) and uuid.UUID(episode).hex == episode and int(episode, 16) != 0)
    send("reset_ok", episode=episode)
    seq = 0
    while True:
        step = receive()
        if step == dict(v=2, type="close"):
            send("closed")
            return
        require(step.keys() == {"v", "type", "episode", "seq", "tick", "obs", "scene"})
        require(step["type"] == "step" and step["episode"] == episode)
        require(type(step["seq"]) is int and type(step["tick"]) is int)
        require(step["seq"] == seq and step["tick"] == 6 * seq)
        values = flatten(step["obs"], step["scene"])
        action = coast_rule(values) if policy == "R" else [0] * 4
        send("action", episode=episode, seq=seq, tick=6 * seq, seen=values, u=action)
        seq += 1


if __name__ == "__main__":
    try:
        serve(sys.stdin.buffer, sys.stdout)
    except (ValueError, KeyError, TypeError, OverflowError) as error:
        print(f"coast-v1 protocol error: {error}", file=sys.stderr)
        sys.exit(2)
