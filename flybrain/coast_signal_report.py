"""Read-only recomputation of CT-09 layer differences from collected counts."""
from contextlib import nullcontext
import hashlib
import math
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from coast_audit import encode
import coast_signal_fit as fitting
import coast_signals as signals
import coast_model as model
from coast_graphs import encode as canonical
from full import require
from sparse import HERE

STAGES = ("Raw", "Clipped", "Applied")
COUNTS = ("VsB0", "VsPulse")


def command(counts, weights, direct=False):
    if direct:
        # CT-05 P accumulates the nine terms in order in C#. Python 3.12
        # sum() used by the frozen neural decoder may round differently.
        raw = 0.
        for i in range(9):
            raw += (counts[2*i] - counts[2*i+1]) / 8 * weights[i]
    else:
        raw = model.decode(counts, weights)[2]
    require(math.isfinite(raw), "nonfinite command")
    clipped = min(1., max(-1., raw))
    applied, = struct.unpack("<f", struct.pack("<f", clipped))
    return dict(Raw=raw, Clipped=clipped, Applied=applied)


def empty():
    return dict(Windows=0, Silent=0, **{k: 0 for k in (*COUNTS, *STAGES)},
                Channels={k: [0]*18 for k in COUNTS}, MaxAbs={k: 0. for k in STAGES})


def difference(counts, original, pulses, value, baseline):
    diff = {k: [i for i in range(18) if counts[i] != ref[i]]
            for k, ref in zip(COUNTS, (original, pulses))}
    diff.update({k: abs(value[k] - baseline[k]) for k in STAGES})
    return diff


def add(bucket, counts, delta):
    bucket["Windows"] += 1
    bucket["Silent"] += int(not any(counts))
    for key in COUNTS:
        bucket[key] += int(bool(delta[key]))
        for channel in delta[key]:
            bucket["Channels"][key][channel] += 1
    for key in STAGES:
        bucket[key] += int(delta[key] != 0)
        bucket["MaxAbs"][key] = max(delta[key], bucket["MaxAbs"][key])


def first_at(first, delta, seq):
    for key, changed in delta.items():
        if changed and first[key] is None:
            first[key] = dict(Sequence=seq, Tick=6*seq, ApplyTick=6*seq+1)


def trial(row, folder, data, fit, totals, emit):
    name = row["Id"]["Folder"]
    phase = fit["Phase"].copy()
    fits = fit["Fits"]
    first = {k: dict.fromkeys((*COUNTS, *STAGES)) for k in totals}
    for seq, (values, reply) in enumerate(signals.inputs(folder, row)):
        pulse = encode(values, fit["Scales"], phase)
        for features in data.values():
            signals.confirm(features[seq], pulse, seq)
        signals.reproduce(data["B0"][seq], reply, fits["B0"]["weights"])
        counts = {k: records[seq]["counts"] for k, records in data.items()}
        counts["P"] = pulse
        commands = {}
        stratum = "Active" if any(pulse) else "Zero"
        for arm, groups in totals.items():
            c = counts[arm.removesuffix("R")]
            weights = fits.get(arm, fits["B0"])["weights"]
            value = commands[arm] = command(c, weights, arm == "P")
            delta = difference(c, counts["B0"], pulse, value, commands["B0"])
            for group in ("All", stratum):
                add(groups[group], c, delta)
            first_at(first[arm], delta, seq)
        emit(dict(Folder=name, Sequence=seq, Tick=6*seq, Counts=counts, Commands=commands))
    return dict(Folder=name, Windows=signals.length(row), First=first)


def validate_groups(totals, size):
    for groups in totals.values():
        require(groups["All"]["Windows"] == size, "wrong diagnostic denominator")
        for key in ("Windows", "Silent", *COUNTS, *STAGES):
            require(groups["All"][key] == groups["Active"][key] + groups["Zero"][key],
                    "stratum mismatch")
        for row in groups.values():
            n = row["Windows"]
            row["SilentFraction"] = row["Silent"] / n if n else None


def diagnostic(spec, original, collection, fit, emit):
    index = fitting.index_for(spec, collection, fit["Commitment"])
    start = spec["Splits"]["Train"][0] + spec["Splits"]["Validation"][0]
    arms = ["B0", *spec["Comparisons"]]
    totals, results, sizes = {}, [], {}
    blind = model.plan()["Blind"]["Seed"]
    for i, (split, folder, row) in enumerate(signals.evidence(original, spec, True), start):
        ident = row["Id"]
        kind = "blind" if blind <= ident["Seed"] < blind+4 else "public"
        key = ident["Solver"] + "-" + kind
        if key not in totals:
            totals[key] = {arm: {group: empty() for group in ("All", "Active", "Zero")} for arm in arms}
            sizes[key] = 0
        data = {label: fitting.features(collection, label, records[i], split, row)
                for label, records in index.items()}
        result = trial(row, folder, data, fit, totals[key], emit)
        sizes[key] += result["Windows"]
        results.append(dict(Group=key, **result))
    require(set(totals) == {s+"-"+k for s in spec["Engines"] for k in ("blind", "public")}
            and all(sum(r["Group"] == k for r in results) == 20 for k in totals)
            and sum(sizes.values()) == spec["Splits"]["Diagnostic"][1], "diagnostic matrix")
    for key, count in sizes.items():
        validate_groups(totals[key], count)
    return totals, results


def run(action, original, direct, commitment, collection, fit_dir, out):
    require(action in ("report", "verify"), "unknown diagnostic operation")
    require(not any(out.is_relative_to(p) for p in (HERE.parent, original, direct.parent, collection, fit_dir)),
            "use a separate report directory")
    verify = action == "verify"
    fit = fitting.freeze(original, direct, commitment, collection, fit_dir, True)
    spec = signals.plan()
    if not verify:
        out.mkdir(exist_ok=False)
    windows = out / "windows.jsonl"
    digest = hashlib.sha256()
    with (nullcontext(None) if verify else windows.open("xb")) as log:
        def emit(row):
            raw = canonical(row).encode("ascii")
            digest.update(raw)
            if log is not None:
                log.write(raw)

        totals, episodes = diagnostic(spec, original, collection, fit, emit)
    require(model.digest(windows) == digest.hexdigest().upper(), "changed per-window evidence")
    report = dict(Plan=signals.EXPECTED, Commitment=commitment, Fit=model.digest(fit_dir / "fit.json"),
                  Index=model.digest(collection / "index.json"), Program=model.digest(Path(__file__)),
                  Windows=model.digest(windows), Groups=totals, Episodes=episodes)
    summary = out / "summary.json"
    if not verify:
        signals.write_json(summary, report)
    require(summary.read_bytes() == canonical(report).encode("ascii"), "CT-09 report drift")
    print("PASS CT-09", action, len(episodes), "episodes", sum(r["Windows"] for r in episodes),
          "windows", model.digest(summary))


if __name__ == "__main__":
    action, original, direct, commitment, collection, fit, report = sys.argv[1:]
    run(action, Path(original).resolve(), Path(direct).resolve(), commitment, Path(collection).resolve(),
        Path(fit).resolve(), Path(report).resolve())
