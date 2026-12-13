"""FLY-001 AT-05. Supply four unmodified inputs separately (docs/flybrain-probe.md)."""

import argparse
import ast
import csv
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import platform
import sys
import time

START = time.perf_counter()
import numpy as np  # noqa: E402

HERE = Path(__file__).resolve().parent
REV = "72b04ce1436cd2a6d864bfac7d278e3a168a6d4a"
FILES = {
    "2025_Completeness_783.csv": "52b0ac6094cd32c546f8d4c341e094376f48f4e791f8db9b166de5dff8199ea4",
    "2025_Connectivity_783.parquet": "efeb23fb99098e9c390f6869969b2a121a2ee92c833cfc45ecb2c1d8e1af0347",
    "benchmark.py": "e18dae9072baf9ee0f0581282641c58864fdc138c6e75b718a542eb27d272874",
    "run_brian2_cuda.py": "0184fb8bbd28e36643a0bcffbe64675d58cb1bcce27cbe1fc08deb8cb1777722",
}


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def validate(data):
    for name, expected in FILES.items():
        if digest(data / name) != expected:
            raise ValueError(f"SHA-256 mismatch for {name}")


def verify(folder):
    """Re-check spike pairs, stimulus identity, isolation and timings without a model."""
    result = json.loads((folder / "result.json").read_text(encoding="utf8"))
    if (
        result["status"] != "complete"
        or result["backend"] != "full"
        or result["upstream"] != REV
        or result["dt_ms"] != 0.1
        or result["neurons"] != 138639
        or result["edges"] != 15091983
        or result["connectivity_sum"] != 54492922
        or result["seed"] != 53101
        or result["target"] != "Brian2 numpy CPU"
        or result["brian2"] != "2.8.0"
        or not all(
            result[k] is True
            for k in ("exact", "switch_exact", "same_prefix", "rng_restored", "isolated")
        )
    ):
        raise ValueError("incomplete or incompatible probe")
    for key, expected in FILES.items():
        if result["source_hashes"][key] != expected:
            raise ValueError(key)
    for name in ["probe.py", "requirements.lock"]:
        if digest(folder / name) != result["source_hashes"][name]:
            raise ValueError(name)
    targets = result["indices"]
    identity = json.dumps([result["input_ids"], targets], separators=(",", ":")).encode()
    if (
        hashlib.sha256(identity).hexdigest()
        != "30cdc9646d754c88c5bf87b497d58c0a049f32a4507fceb286584e52b1c63a72"
    ):
        raise ValueError("input identity")
    rng = np.random.default_rng(result["seed"])
    events = rng.random((10000, 21)) < 0.02
    for name in ["events", "changed"]:
        if name == "changed":
            events[5000:] = rng.random((5000, 21)) < 0.005
        if not np.array_equal(events, np.load(folder / (name + ".npy"), allow_pickle=False)):
            raise ValueError(name)

    def read(key):
        a = np.load(folder / (key + ".npy"), allow_pickle=False)
        if (
            a.dtype != np.dtype("<i4")
            or a.ndim != 2
            or a.shape[1] != 2
            or np.any(a < 0)
            or np.any(a[:, 0] >= result["neurons"])
            or np.any(a[:, 1] >= 10000)
            or not np.array_equal(a, np.unique(a, axis=0))
        ):
            raise ValueError(f"invalid neuron/tick pairs in {key}")
        if result[key] != stats(a, targets):
            raise ValueError(f"spike metadata mismatch for {key}")
        return a

    whole = read("whole")
    switch = read("switch_live")
    if (
        not result["whole"]["downstream"]
        or not result["sugar200Hz"]["downstream"]
        or not np.any(whole[:, 1] >= 9500)
        or len(read("silence"))
        or np.array_equal(whole, switch)
    ):
        raise ValueError("no response, no input switch or episode leakage")
    for ref, obs in [
        (whole, read("windows")),
        (whole, read("after_reset")),
        (switch, read("switch_whole")),
        (read("sugar200Hz"), read("seeded_reference")),
        (whole[whole[:, 1] < 5000], switch[switch[:, 1] < 5000]),
    ]:
        if not np.array_equal(ref, obs):
            raise ValueError("spikes differ")
    a = np.array(result["windows_ms"])
    if (
        a.shape != (100,)
        or not np.all(np.isfinite(a) & (a > 0))
        or not np.allclose(
            [result["mean_ms"], result["effective_ratio"], result["episode_brain_seconds"]],
            [a.mean(), 50 / a.mean(), a.mean() * 0.6],
        )
        or not np.allclose(
            [result["percentiles_ms"][k] for k in ("p50", "p95", "p99")], np.percentile(a, [50, 95, 99])
        )
    ):
        raise ValueError("invalid timing summary")
    print(f"PASS AT-05   {len(whole)} spikes   {a.mean():.1f} ms/window   {50 / a.mean():.4f}x")


def stats(pairs, targets):
    return dict(
        spikes=len(pairs),
        active=len(np.unique(pairs[:, 0])),
        downstream=int(np.count_nonzero(~np.isin(pairs[:, 0], targets))),
        sha256=hashlib.sha256(pairs.tobytes()).hexdigest(),
    )


def probe(data, out, preflight):
    import psutil
    import pyarrow.parquet as pq
    import brian2 as b
    import importlib.metadata

    for req in (HERE / "requirements.lock").read_text(encoding="utf8").splitlines():
        package, version = req.split("==")
        if importlib.metadata.version(package) != version:
            raise ValueError(f"Expected {req}")
    if sys.version_info[:2] != (3, 12) or sys.platform != "win32" or sys.maxsize < 2**32:
        raise ValueError("Expected 64-bit Python 3.12 on Windows")
    validate(data)
    out.mkdir(parents=True)
    print(out, flush=True)
    process = psutil.Process()
    report = dict(
        status="partial",
        backend="full",
        target="Brian2 numpy CPU",
        python=sys.version,
        brian2=b.__version__,
        os=platform.platform(),
        gpu="unused",
        seed=53101,
        upstream=REV,
        source_hashes={},
        available_before=psutil.virtual_memory().available,
        dt_ms=0.1,
    )

    def save():
        report.update(
            elapsed_s=time.perf_counter() - START,
            peak_working_set_bytes=process.memory_info().peak_wset,
        )
        (out / "result.json").write_text(json.dumps(report, indent=2), encoding="utf8")
        print(round(report["elapsed_s"], 2), report["status"], flush=True)

    report["source_hashes"] = FILES.copy()
    report["warmup_windows"] = 10
    report["internal_steps_per_window"] = 500
    for path in [Path(__file__), HERE / "requirements.lock"]:
        report["source_hashes"][path.name] = digest(path)
        (out / path.name).write_bytes(path.read_bytes())
    tree = ast.parse((data / "benchmark.py").read_bytes())
    ref = next(
        ast.literal_eval(n.value)["sugar"]
        for n in tree.body
        if isinstance(n, ast.Assign) and getattr(n.targets[0], "id", "") == "EXPERIMENTS"
    )
    with (data / "2025_Completeness_783.csv").open(encoding="utf8") as f:
        ids = np.array([int(row[""]) for row in csv.DictReader(f)], dtype=np.int64)
    if len(np.unique(ids)) != len(ids):
        raise ValueError("duplicate root")
    lookup = {int(v): i for i, v in enumerate(ids)}
    targets = np.array([lookup[x] for x in ref["neu_exc"]], dtype=np.int32)
    if len(set(targets)) != 21 or ref["stim_rate"] != 200 or ref["neu_slnc"] or ref["neu_exc2"]:
        raise ValueError("reference stimulus changed")
    report.update(
        neurons=len(ids),
        input_ids=ref["neu_exc"],
        indices=targets.tolist(),
        output="all CSV rows by index",
    )
    p = pq.ParquetFile(data / "2025_Connectivity_783.parquet")
    n = p.metadata.num_rows
    src = np.empty(n, dtype=np.int32)
    dst = np.empty_like(src)
    weights = np.empty(n)
    start = total = 0
    for batch in p.iter_batches(200000, use_threads=False):
        a, z, i, j, c, s, w = (batch.column(k).to_numpy() for k in range(7))
        if (
            min(i.min(), j.min()) < 0
            or max(i.max(), j.max()) >= len(ids)
            or not np.array_equal(ids[i], a)
            or not np.array_equal(ids[j], z)
            or not np.array_equal(c * s, w)
        ):
            raise ValueError(f"bad indices/weights at {start}")
        end = start + len(c)
        total += int(c.sum())
        src[start:end], dst[start:end], weights[start:end] = i, j, w * 0.000275
        start = end
    if start != n:
        raise ValueError("missing rows")
    report.update(edges=n, connectivity_sum=total, status="validated")
    save()

    b.prefs.codegen.target = "numpy"
    b.defaultclock.dt = 0.1 * b.ms
    dt = b.defaultclock.dt
    # Match the dynamics and stimulation of the pinned Brian2 CPU reference.
    cells = b.NeuronGroup(
        len(ids),
        """
        dv/dt = ((-52*mV - v) + g)/(20*ms) : volt (unless refractory)
        dg/dt = -g/(5*ms) : volt (unless refractory)
        lockout : second
    """,
        method="linear",
        threshold="v > -45*mV",
        reset="v = -52*mV; g = 0*mV",
        refractory="lockout",
    )
    cells.v = -52 * b.mV
    cells.lockout = 2.2 * b.ms
    cells.lockout[targets] = 0 * b.ms
    edges = b.Synapses(
        cells, cells, model="efficacy : volt", on_pre="g_post += efficacy", delay=1.8 * b.ms
    )
    edges.connect(i=src, j=dst)
    edges.efficacy[:] = weights * b.volt
    del src, dst, weights
    monitor = b.SpikeMonitor(cells)
    amp = 0.275 * 250 * b.mV
    sources = [b.PoissonInput(cells[int(i)], "v", 1, ref["stim_rate"] * b.Hz, amp) for i in targets]
    tape = b.SpikeGeneratorGroup(len(targets), np.empty(0, dtype=np.int32), [] * b.ms)
    drive = b.Synapses(tape, cells, on_pre="v_post += 68.75*mV")
    drive.connect(i=np.arange(len(targets)), j=targets)
    net = b.Network(cells, edges, monitor, tape, drive, *sources)
    b.seed(report["seed"])
    net.store()
    report.update(status="loaded", load_s=time.perf_counter() - START)
    save()

    def run(steps):
        if time.perf_counter() - START > 1800:
            report["status"] = "budget"
            save()
            raise TimeoutError("30 minute preflight budget")
        net.run(steps * dt, namespace={})

    def spikes(key):
        pairs = np.column_stack([np.asarray(monitor.i), np.rint(monitor.t[:] / dt)]).astype("<i4")
        pairs = pairs[np.lexsort((pairs[:, 1], pairs[:, 0]))]
        np.save(out / (key + ".npy"), pairs)
        report[key] = stats(pairs, targets)
        print(key, report[key], flush=True)
        return pairs

    def same(a, b_, key):
        size = min(len(a), len(b_))
        bad = np.flatnonzero(np.any(a[:size] != b_[:size], axis=1))
        if len(a) != len(b_) or bad.size:
            i = int(bad[0]) if bad.size else size
            report.update(
                status="diverged", check=key, first_pair=[a[i : i + 1].tolist(), b_[i : i + 1].tolist()]
            )
            for tick in range(10000):
                if not np.array_equal(a[a[:, 1] == tick], b_[b_[:, 1] == tick]):
                    report["first_tick"] = tick
                    break
            save()
            raise ValueError(key)
        report[key] = True

    def reset():
        net.restore(restore_random_state=True)
        # Explicitly clear the generator schedule, including the Python-side time bins.
        program(np.zeros((0, len(targets)), dtype=bool))
        for source in sources:
            source.active = True
        if len(monitor.i) or net.t != 0 * b.ms:
            raise ValueError("reset")

    def program(events):
        ticks, channels = np.nonzero(events)
        tape.set_spikes(channels, ticks * dt, sorted=True)

    def prepare(events):
        reset()
        for s in sources:
            s.active = False
        program(events)

    if preflight:
        # Regression: a nonempty scheduled tape used to survive a reset back to Poisson drive.
        run(500)
        first = spikes("first")
        prepare(np.random.default_rng(report["seed"]).random((500, len(targets))) < 0.02)
        run(500)
        scheduled = spikes("scheduled")
        if not len(first) or np.array_equal(first, scheduled):
            raise ValueError("preflight did not exercise both stimulation modes")
        reset()
        run(500)
        same(first, spikes("restored"), "tape_cleared")
        report["status"] = "preflight"
        save()
        print("PASS three-window reset check. Full AT-05 has not run.")
        return

    run(10000)
    reference = spikes("sugar200Hz")
    if not report["sugar200Hz"]["downstream"]:
        raise ValueError("silent reference")
    report.update(status="reference", cold_first_second_s=time.perf_counter() - START)
    save()
    reset()
    run(10000)
    same(reference, spikes("seeded_reference"), "rng_restored")
    report["status"] = "seed_reproduced"
    save()
    rng = np.random.default_rng(report["seed"])
    events = rng.random((10000, len(targets))) < 0.02
    np.save(out / "events.npy", events)
    prepare(events)
    run(10000)
    whole = spikes("whole")
    if not report["whole"]["downstream"] or not np.any(whole[:, 1] >= 9500):
        raise ValueError("inadequate stimulus")
    prepare(events)
    for _ in range(20):
        run(500)
    same(whole, spikes("windows"), "exact")
    report["status"] = "segmented"
    save()
    # Halfway, replace the future tape in the live network. Compare against a single run with the same change.
    changed = events.copy()
    changed[5000:] = rng.random((5000, len(targets))) < 0.005
    np.save(out / "changed.npy", changed)
    prepare(changed)
    run(10000)
    expected = spikes("switch_whole")
    prepare(events)
    run(5000)
    future = changed.copy()
    future[:5000] = False
    program(future)
    run(5000)
    actual = spikes("switch_live")
    same(expected, actual, "switch_exact")
    same(whole[whole[:, 1] < 5000], actual[actual[:, 1] < 5000], "same_prefix")
    report["status"] = "input_switched"
    save()
    if np.array_equal(actual, whole):
        raise ValueError("input switch ineffective")
    prepare(np.zeros_like(events))
    run(10000)
    if len(spikes("silence")):
        raise ValueError("episode leakage")
    prepare(events)
    run(10000)
    same(whole, spikes("after_reset"), "isolated")
    report["status"] = "continuity"
    save()
    prepare(rng.random((55000, len(targets))) < 0.02)
    for _ in range(10):
        run(500)
    samples = []
    process.cpu_percent()
    for idx in range(100):
        t = time.perf_counter()
        run(500)
        samples.append((time.perf_counter() - t) * 1000)
        if idx % 10 == 9:
            report.update(windows_ms=samples)
            save()
    report.update(
        windows_ms=samples,
        percentiles_ms=dict(zip(["p50", "p95", "p99"], np.percentile(samples, [50, 95, 99]))),
        mean_ms=np.mean(samples),
        effective_ratio=50 / np.mean(samples),
        cpu_percent_one_core=process.cpu_percent(),
        episode_brain_seconds=np.mean(samples) * 0.6,
        cpu_logical=psutil.cpu_count(),
    )
    report["status"] = "complete"
    save()
    try:
        verify(out)
    except Exception:
        report["status"] = "verification_failed"
        save()
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("data", type=Path, nargs="?")
    parser.add_argument("output", type=Path, nargs="?")
    parser.add_argument("--verify", type=Path)
    parser.add_argument("--preflight", action="store_true")
    args = parser.parse_args()
    if args.verify:
        if args.data or args.output or args.preflight:
            parser.error("--verify takes a single result directory")
        verify(args.verify)
    else:
        if not (args.data and args.output):
            parser.error("expected data and output directories")
        if any(path.resolve().is_relative_to(HERE.parent) for path in [args.data, args.output]):
            parser.error("keep research files outside the game repository")
        directory = args.output / datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S-%f")
        probe(args.data, directory, args.preflight)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, ImportError) as error:
        print(f"Probe failed: {error}", file=sys.stderr)
        sys.exit(3)
