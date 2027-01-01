"""Build and load the M1.5 CPU backend. All generated artifacts stay in the research directory."""

import ast
import csv
import ctypes as ct
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

import numpy as np
import pyarrow.parquet as pq

import probe

HERE = Path(__file__).resolve().parent
SOURCES = (
    "sparse.cpp",
    "sparse.py",
    "adapter.py",
    "full.py",
    "prepare.py",
    "gpu_probe.py",
    "probe.py",
    "requirements.lock",
)


def directory(key):
    if not os.environ.get(key):
        raise ValueError(f"Set {key} to an external research directory")
    path = Path(os.environ[key]).resolve()
    if path.is_relative_to(HERE.parent):
        raise ValueError("Keep assets outside the game repository")
    return path


def build(folder):
    """Use an installed x64 toolchain. Never install or modify system tools."""
    root = Path(os.environ["ProgramFiles(x86)"])
    vswhere = root / "Microsoft Visual Studio/Installer/vswhere.exe"
    installation = subprocess.check_output(
        [
            vswhere,
            "-latest",
            "-products",
            "*",
            "-requires",
            "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
            "-property",
            "installationPath",
            "-utf8",
        ],
        encoding="utf8",
    ).strip()
    if not installation:
        raise RuntimeError("MSVC x64 C++ Build Tools required")
    tools = Path(installation) / "VC"
    version = (tools / "Auxiliary/Build/Microsoft.VCToolsVersion.default.txt").read_text().strip()
    vc = tools / "Tools/MSVC" / version
    kit = root / "Windows Kits/10"
    sdk = max(
        (p.name for p in (kit / "Lib").glob("10.*") if (p / "um/x64/kernel32.lib").exists()),
        key=lambda s: tuple(map(int, s.split("."))),
    )
    inc, libs = kit / "Include" / sdk, kit / "Lib" / sdk
    with TemporaryDirectory(dir=folder, prefix="build-") as work:
        env = os.environ.copy()
        env["INCLUDE"] = ";".join(map(str, [vc / "include", inc / "ucrt", inc / "um", inc / "shared"]))
        env["LIB"] = ";".join(map(str, [vc / "lib/x64", libs / "ucrt/x64", libs / "um/x64"]))
        env["TMP"] = env["TEMP"] = work
        subprocess.run(
            [
                vc / "bin/Hostx64/x64/cl.exe",
                "/nologo",
                "/O2",
                "/fp:precise",
                "/EHsc",
                "/std:c++17",
                "/MT",
                "/LD",
                "/W4",
                "/WX",
                HERE / "sparse.cpp",
                "/Fe:sparse.dll",
            ],
            cwd=work,
            env=env,
            check=True,
        )
        (Path(work) / "sparse.dll").rename(folder / "sparse.dll")
    return {"msvc": version, "sdk": sdk, "platform": "win-x64", "fp": "precise"}


class Graph:
    def __init__(self, data):
        probe.validate(data)
        tree = ast.parse((data / "benchmark.py").read_bytes())
        sugar = next(
            ast.literal_eval(n.value)["sugar"]
            for n in tree.body
            if isinstance(n, ast.Assign) and getattr(n.targets[0], "id", "") == "EXPERIMENTS"
        )
        with (data / "2025_Completeness_783.csv").open(encoding="utf8") as f:
            self.ids = np.array([int(row[""]) for row in csv.DictReader(f)], dtype=np.int64)
        self.n = len(self.ids)
        lookup = {int(v): i for i, v in enumerate(self.ids)}
        self.inputs = np.array([lookup[v] for v in sugar["neu_exc"]], dtype=np.int32)
        table = pq.ParquetFile(data / "2025_Connectivity_783.parquet")
        n = table.metadata.num_rows
        if len(lookup) != self.n or self.n != 138639 or n != 15091983 or len(set(self.inputs)) != 21:
            raise ValueError("Wrong v783 dimensions")
        degree = np.zeros(self.n, dtype=np.int32)
        self.dst = np.empty(n, dtype=np.int32)
        self.w = np.empty(n, dtype=np.float64)
        start = previous = 0
        for batch in table.iter_batches(
            200000,
            columns=["Presynaptic_Index", "Postsynaptic_Index", "Excitatory x Connectivity"],
            use_threads=False,
        ):
            i, j, x = [col.to_numpy() for col in batch.columns]
            if (
                i[0] < previous
                or np.any(i[1:] < i[:-1])
                or i[-1] >= self.n
                or j.min() < 0
                or j.max() >= self.n
            ):
                raise ValueError("Invalid CSR order or target")
            degree += np.bincount(i, minlength=self.n).astype(np.int32)
            previous = i[-1]
            end = start + len(i)
            self.dst[start:end] = j
            self.w[start:end] = x * 0.000275
            start = end
        self.row = np.concatenate([[0], np.cumsum(degree)]).astype(np.int32)
        if self.row[-1] != n or start != n:
            raise ValueError("Incomplete v783")
        for a in (self.row, self.dst, self.w, self.inputs):
            a.flags.writeable = False


class CPU:
    def __init__(self, library, graph):
        self.graph = graph
        lib = self.lib = ct.CDLL(str(library.resolve()))
        p, i = ct.c_void_p, ct.c_int
        lib.create_network.argtypes = [i, i, p, p, p, i, p]
        lib.create_network.restype = p
        lib.destroy_network.argtypes = [p]
        lib.reset_network.argtypes = [p]
        lib.destroy_network.restype = lib.reset_network.restype = None
        lib.advance_network.argtypes = [p, i, i, p, ct.POINTER(p), ct.POINTER(i)]
        lib.advance_network.restype = i
        self.net = lib.create_network(
            graph.n,
            len(graph.dst),
            graph.row.ctypes.data,
            graph.dst.ctypes.data,
            graph.w.ctypes.data,
            len(graph.inputs),
            graph.inputs.ctypes.data,
        )
        if not self.net:
            raise ValueError("Invalid sparse network")
        self.tick = self.touched = 0

    def reset(self):
        if not self.net:
            raise RuntimeError("Closed network")
        self.lib.reset_network(self.net)
        self.tick = self.touched = 0

    def advance(self, events):
        if events.dtype != np.bool_ or events.ndim != 2 or events.shape[1] != len(self.graph.inputs):
            raise ValueError("Expected boolean drive by internal tick and input")
        if not self.net or not 1 <= len(events) <= 10000:
            raise ValueError("Closed network or invalid step count")
        events = np.ascontiguousarray(events)
        ptr, active = ct.c_void_p(), ct.c_int()
        count = self.lib.advance_network(
            self.net, self.tick, len(events), events.ctypes.data, ct.byref(ptr), ct.byref(active)
        )
        if count < 0:
            self.close()
            raise RuntimeError(f"CPU failed at {self.tick} ({count})")
        self.touched = active.value
        self.tick += len(events)
        if not count:
            return np.empty((0, 2), np.int32)
        return (
            np.ctypeslib.as_array((ct.c_int * (count * 2)).from_address(ptr.value))
            .reshape(-1, 2)
            .copy()
        )

    def close(self):
        if self.net:
            self.lib.destroy_network(self.net)
            self.net = None

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.close()
