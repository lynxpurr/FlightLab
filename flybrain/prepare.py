"""Gate a new CPU build on the archived Brian2 spike trains before atomic activation."""

import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import sys
import time
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import psutil
from sparse import CPU, Graph, HERE, SOURCES, build, directory, probe
import adapter


def save(path, data):
    path.write_bytes((json.dumps(data, allow_nan=False, indent=2) + "\n").encode())


def exact(cpu, reference):
    checks = {}
    for drive, spikes in (("events", "whole"), ("changed", "switch_live")):
        events = np.load(reference / (drive + ".npy"), allow_pickle=False)
        expected = np.load(reference / (spikes + ".npy"), allow_pickle=False)
        for size in (10000, 500, 173):
            cpu.reset()
            got = np.concatenate(
                [cpu.advance(events[t : t + size]) for t in range(0, len(events), size)]
            )
            if not np.array_equal(got[np.lexsort((got[:, 1], got[:, 0]))], expected):
                raise ValueError(f"Brian2 mismatch at {drive}/{size}")
        checks[spikes] = len(expected)
    cpu.reset()
    if len(cpu.advance(np.zeros_like(events))) or cpu.touched:
        raise ValueError("state leakage")
    return checks


def burst(library):
    fake = SimpleNamespace(
        n=128,
        row=np.zeros(129, np.int32),
        dst=np.zeros(0, np.int32),
        w=np.zeros(0, np.float64),
        inputs=np.arange(128, dtype=np.int32),
    )
    with CPU(library, fake) as cpu:
        events = np.zeros((500, 128), bool)
        events[-1] = True
        if len(cpu.advance(events)) or not np.array_equal(
            cpu.advance(events), np.column_stack((fake.inputs, np.full(128, 500)))
        ):
            raise ValueError("Lost simultaneous or cross-window spikes")


def stress(cpu, gpu):
    process = psutil.Process()
    cases = []
    results = {}
    for hz in (50, 200, 600, 1000):
        cpu.reset()
        drive = np.random.default_rng(74126).random((55000, 21)) < hz / 10000
        ms = []
        pairs = []
        process.cpu_percent()
        for events in np.split(drive, 110):
            start = time.perf_counter()
            pairs.append(cpu.advance(events))
            ms.append((time.perf_counter() - start) * 1000)
        cpu_percent = process.cpu_percent()
        spikes = np.concatenate(pairs)
        cases.append((hz, drive, spikes))
        results[hz] = dict(
            spikes=len(spikes),
            peak=int(np.bincount(spikes[:, 1]).max()),
            touched=cpu.touched,
            ms=ms,
            process_cpu_percent=cpu_percent,
            peak_working_set=process.memory_info().peak_wset,
        )
        print("CPU", hz, len(spikes), cpu.touched, np.round(np.percentile(ms[10:], [50, 95, 99]), 3))
    validation = {"cpu": results}
    if gpu:
        from gpu_probe import measure

        validation["opencl"] = measure(cpu.graph, cases)
        for hz, row in validation["opencl"].items():
            print("GPU", hz, np.round(np.percentile(row["ms"][10:], [50, 95, 99]), 3))
    return validation


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("reference", type=Path)
    parser.add_argument("--opencl", action="store_true")
    args = parser.parse_args()
    probe.verify(args.reference)
    home = directory("FLIGHTLAB_BRAIN_HOME")
    folder = home / datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S-%f")
    folder.mkdir(parents=True)
    sources = {x: probe.digest(HERE / x) for x in SOURCES}
    compiler = build(folder)
    library = folder / "sparse.dll"
    burst(library)
    start = time.perf_counter()
    graph = Graph(directory("FLIGHTLAB_BRAIN_DATA"))
    with CPU(library, graph) as cpu:
        load_ms = (time.perf_counter() - start) * 1000
        reference = exact(cpu, args.reference)
        mapping = adapter.scan(cpu)
        save(folder / "mapping.json", mapping)
        validation = stress(cpu, args.opencl)
        validation.update(
            brian2=reference,
            load_ms=load_ms,
            reference=probe.digest(args.reference / "result.json"),
            chunks=[10000, 500, 173],
            burst=128,
            seed=74126,
            warmup=10,
        )
        save(folder / "validation.json", validation)
    if sources != {x: probe.digest(HERE / x) for x in SOURCES}:
        raise ValueError("Sources changed during preparation")
    model = dict(
        sources=sources,
        inputs=probe.FILES,
        upstream=probe.REV,
        compiler=compiler,
        python=sys.version.split()[0],
        numpy=np.__version__,
    )
    for name in ("sparse.dll", "mapping.json", "validation.json"):
        model[name] = probe.digest(folder / name)
    save(folder / "model.json", model)
    active = dict(
        build=folder.name, model=probe.digest(folder / "model.json"), mapping=model["mapping.json"]
    )
    tmp = folder / "activate.tmp"
    save(tmp, active)
    tmp.replace(home / "active.json")
    print("Activated", folder, active)


if __name__ == "__main__":
    main()
