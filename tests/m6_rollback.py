"""Windows M6 drill. Run from a Git checkout with a private, pre-provisioned .venv."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def inventory(folder):
    digest = hashlib.sha256()
    count = 0
    for path in sorted(folder.rglob("*")):
        if not path.is_file() or "__pycache__" in path.parts or path.suffix == ".pyc":
            continue
        digest.update(path.relative_to(folder).as_posix().encode() + b"\0")
        with path.open("rb") as stream:
            digest.update(hashlib.file_digest(stream, "sha256").digest())
        count += 1
    if not count:
        raise ValueError(f"Empty inventory {folder}")
    return dict(files=count, sha256=digest.hexdigest())


def prepare(base, revision):
    if ROOT in base.parents or base == ROOT:
        raise ValueError("Choose a private directory outside the repository")
    src = base / "source"
    src.mkdir()
    sha = subprocess.check_output(["git", "rev-parse", "--verify", "--end-of-options", revision + "^{commit}"],
                                  cwd=ROOT, text=True).strip()
    archive = base / "source.zip"
    subprocess.run(["git", "archive", "--format=zip", "-o", archive, sha], cwd=ROOT, check=True)
    with zipfile.ZipFile(archive) as files:
        files.extractall(src)
    if (src / ".local").exists():
        raise ValueError("Unexpected local configuration in archive")
    profile = base / "profile"
    profile.mkdir()
    local = Path(os.environ["LOCALAPPDATA"])
    tools = Path("FlightLab/tools")
    paths = {"python": Path(sys.base_prefix), "chrono": local / "ProjectChrono/pychrono-10"}
    if (ROOT / ".local").is_dir():
        paths["settings"] = ROOT / ".local"
    for name in ["sdk-10.0.405", "engine-4.8"]:
        paths[name] = local / tools / name
        shutil.copytree(paths[name], profile / tools / name)
    python = base / ".venv/Scripts/python.exe"
    if not python.is_file():
        raise ValueError("Install the locked dependencies in the private .venv first")
    config = {}
    for name in ["home", "data", "python", "b1"]:
        key = "FLIGHTLAB_BRAIN_" + name.upper()
        config[key] = os.environ.get(key) or (ROOT / f".local/brain-{name}.txt").read_text("utf-8-sig").strip()
    old_python = Path(config["FLIGHTLAB_BRAIN_PYTHON"])
    if python.samefile(old_python):
        raise ValueError("Use a separate Python environment")
    paths["original-env"] = old_python.parent.parent if old_python.parent.name.lower() == "scripts" else old_python.parent
    paths["original-b1"] = Path(config.pop("FLIGHTLAB_BRAIN_B1"))
    for name in ["valid", "invalid"]:
        folder = base / name
        folder.mkdir()
        for file in ["frozen.json", "model.json", "mapping.json", "weights.json"]:
            shutil.copyfile(paths["original-b1"] / file, folder / file)
    with (base / "invalid/weights.json").open("ab") as stream:
        stream.write(b" ")
    env = {k: v for k, v in os.environ.items() if not k.startswith("FLIGHTLAB_")
           and k not in {"PYTHONPATH", "VIRTUAL_ENV", "PYTHONHOME"}}
    env.update(LOCALAPPDATA=str(profile), DOTNET_CLI_USE_MSBUILD_SERVER="0", MSBUILDDISABLENODEREUSE="1",
               UseSharedCompilation="false")
    config["FLIGHTLAB_BRAIN_PYTHON"] = str(python)
    evidence = dict(commit=sha, os=platform.platform(), python=sys.version, commands=[], processes={})
    evidence["before"] = {key: inventory(path) for key, path in paths.items()}
    print("Prepared", sha, flush=True)
    return src, env, config, paths, evidence


def drill(base, revision):
    src, env, brain, paths, receipt = prepare(base, revision)
    report = base / "receipt.json"

    def save():
        report.write_text(json.dumps(receipt, indent=2), "utf-8")

    def run(*args, settings=None, failure=None, expect=()):
        name = f"{len(receipt['commands']):02}.log"
        print(name, *args, flush=True)
        with (base / name).open("wb") as stream:
            result = subprocess.run(list(args), cwd=src, env=env | (settings or {}), stdout=stream,
                                    stderr=subprocess.STDOUT, timeout=900)
        output = (base / name).read_text("utf-8", errors="replace")
        receipt["commands"].append(dict(argv=list(args), log=name, code=result.returncode, failure=failure))
        save()
        if (failure and (not result.returncode or failure not in output)) or (not failure and result.returncode):
            raise RuntimeError(f"Unexpected result in {name}")
        for marker in expect:
            if marker not in output:
                raise ValueError(f"{marker} missing from {name}")
        return output

    def idle(stage):
        probe = (
            "$ErrorActionPreference='Stop'; "
            "$workers=@(Get-CimInstance Win32_Process | Where-Object { "
            "$_.Name -match '^(pythonw?|Godot.*)\\.exe$' -and $_.CommandLine -and "
            "$_.CommandLine.Contains($env:M6_SOURCE,[StringComparison]::OrdinalIgnoreCase) }); "
            "$workers.Count"
        )
        count = int(subprocess.check_output(["pwsh", "-NoProfile", "-Command", probe],
                                            env=env | dict(M6_SOURCE=str(src)), text=True))
        receipt["processes"][stage] = count
        save()
        if count:
            raise RuntimeError(f"Workers remaining after {stage}")

    def ordinary(stage):
        if (src / ".local").exists():
            raise RuntimeError("Unexpected local settings")
        for arg in ["check", "smoke", "trials", "level native", "check-chrono", "smoke-compare",
                    "trials compare", "level both"]:
            output = run("run.cmd", *arg.split())
            if arg.startswith("level "):
                batch, = (Path(line.strip()) for line in output.splitlines() if "reports" in line and "flybrain" in line)
                relative = batch.resolve().relative_to(src) if batch.is_absolute() else batch
                run("run.cmd", "level-replay", str(relative), expect=["Verified " + ("72" if arg == "level native" else "144")])
        idle(stage)

    try:
        run(sys.executable, "-I", "-B", "setup.py", expect=["Already installed: sdk", "Already installed: engine"])
        run(brain["FLIGHTLAB_BRAIN_PYTHON"], "-I", "-B", "-c",
            "import importlib.metadata as m,sys,pathlib; print(sys.version); "
            "packages=sorted(x.name.lower()+'=='+x.version for x in m.distributions()); print(packages); "
            "sys.exit(packages != sorted(pathlib.Path('flybrain/requirements.lock').read_text().splitlines()))")
        ordinary("before")
        run("FlyBrain.cmd", "check", "--backend", "mock", "--chrono")
        run("FlyBrain.cmd", "smoke")
        smoke = ["FlyBrain.cmd", "smoke", "--backend", "b1"]
        run(*smoke, settings=brain, failure="Set FLIGHTLAB_BRAIN_B1")
        run(*smoke, settings=brain | dict(FLIGHTLAB_BRAIN_B1=str(base / "invalid")), failure="Invalid B1 artifact weights")
        idle("rejected")
        run(*smoke, settings=brain | dict(FLIGHTLAB_BRAIN_B1=str(base / "valid")),
            expect=["full CPU responses and committed aircraft controls", "B1 fresh mixed flight",
                    "B1 four axes in mixed flight", "full pause holds reply", "full replay freezes neural state",
                    "full manual branch discards pending action"])
        idle("b1")
        ordinary("after")
    finally:
        receipt["after"] = {key: inventory(path) for key, path in paths.items()}
        save()
    if receipt["before"] != receipt["after"]:
        raise RuntimeError("Installed files or local settings changed")
    receipt["passed"] = True
    save()
    print("M6 passed", report)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dest", type=Path, required=True)
    parser.add_argument("--revision", required=True)
    args = parser.parse_args()
    drill(args.dest.resolve(), args.revision)
