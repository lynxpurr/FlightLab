"""Untrained A1 adapter. The readout only sees eight spike counts per window."""

import hashlib
import numpy as np

NAMES = ["pitch+", "pitch-", "roll+", "roll-", "yaw+", "yaw-", "thrust+", "thrust-"]
STRENGTHS = (300, 600, 900)


def scan(cpu):
    """Pick channels by isolated stimulus only. Keep a third seed out of selection."""
    graph = cpu.graph

    def responses(seed):
        drive = np.zeros((10000, 21), bool)
        train = np.random.default_rng(seed).random(10000) < 0.06
        counts = np.zeros((21, graph.n), np.int32)
        for j in range(21):
            cpu.reset()
            drive[:, j] = train
            spikes = cpu.advance(drive)
            drive[:, j] = False
            counts[j] = np.bincount(spikes[:, 0], minlength=graph.n)
        counts[:, graph.inputs] = 0
        return counts

    a, b = responses(74123), responses(74124)
    best = []
    for j in range(21):
        rival = np.delete(np.maximum(a, b), j, axis=0).max(axis=0)
        margin = np.minimum(a[j], b[j]) - rival
        k = int(np.argmax(margin))
        if margin[k] > 0:
            best.append((-int(margin[k]), j, k))
    winners = sorted(best)[:8]
    inputs = [j for _, j, _ in winners]
    outputs = [k for _, _, k in winners]
    if len(set(outputs)) != 8 or set(outputs).intersection(graph.inputs):
        raise ValueError("No distinct downstream readouts")
    held = responses(74125)
    for _, j, k in winners:
        if held[j, k] <= np.delete(held[:, k], j).max():
            raise ValueError(f"Failed held-out response for {j}")
    mapping = dict(
        version="A1",
        axes=NAMES,
        slots=inputs,
        outputs=outputs,
        input_ids=[str(graph.ids[graph.inputs[j]]) for j in inputs],
        output_ids=[str(graph.ids[k]) for k in outputs],
        tonic_hz=20,
        strengths_hz=STRENGTHS,
        gain_per_hz=0.0002,
        window_ms=50,
        scan_hz=600,
        selection=[74123, 74124],
        validation=74125,
        margins=[-m for m, _, _ in winners],
        responses=[x[:, outputs].tolist() for x in (a, b, held)],
    )
    cpu.reset()
    return mapping


def encode(obs, strength):
    h, s, heading, vertical, pitch, bank, x, y, z, alpha, lever, power = obs
    drives = np.clip(
        [
            h / 40 - vertical / 5 - pitch - x,
            heading / 0.4 - bank / 0.35 + z,
            heading / 0.4 + y,
            s / 10 - 2 * (lever - 0.128),
        ],
        -1,
        1,
    )
    return 20 + strength * np.maximum(np.column_stack((drives, -drives)).ravel(), 0)


def decode(counts):
    hz = counts * 20
    return (0.0002 * (hz[::2] - hz[1::2])).tolist()


def step(cpu, mapping, rng, obs, strength):
    rates = encode(obs, strength)
    probability = np.zeros(21)
    probability[mapping["slots"]] = rates / 10000
    events = rng.random((500, 21)) < probability
    spikes = cpu.advance(events)
    hist = np.bincount(spikes[:, 0], minlength=cpu.graph.n)
    counts = hist[mapping["outputs"]]
    return dict(
        u=decode(counts),
        rates=rates.tolist(),
        counts=counts.tolist(),
        spike_count=len(spikes),
        active=int(np.count_nonzero(hist)),
        touched=cpu.touched,
        steps=500,
        brain_tick=cpu.tick,
        spikes_sha256=hashlib.sha256(spikes.tobytes()).hexdigest(),
    )
