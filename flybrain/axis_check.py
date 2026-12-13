"""Exercise each A1 axis with synthetic observations, independently of flight scoring."""

import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import adapter
from full import load


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--sweep", action="store_true", help="Sweep signed drives at fixed 600 Hz with paired seeds"
    )
    print(json.dumps(measure(parser.parse_args().sweep), allow_nan=False))


def measure(sweep):
    identity, mapping, cpu = load()
    seeds = [75301, 75302, 75303, 75304, 75305] if sweep else [75271, 75272, 75273]
    cases = (
        [(600, f) for f in (0, 0.05, 0.10, 0.25, 0.50, 0.75, 1)]
        if sweep
        else [(s, 1) for s in adapter.STRENGTHS]
    )
    tests = []
    with cpu:
        for strength, fraction in cases:
            for j, name in enumerate(adapter.NAMES):
                # One signed input. Use body rate for yaw so roll receives no heading signal.
                if fraction == 0 and j > 0:  # one common neutral trial per seed
                    continue
                obs = [0.0] * 12
                obs[10] = obs[11] = 0.128
                axis = j // 2
                sign = 1 - 2 * (j % 2)
                obs[[0, 5, 7, 1][axis]] = [40, -0.35, 1.0, 10][axis] * sign * fraction
                trials = []
                for seed in seeds:
                    rng = np.random.default_rng(seed)
                    cpu.reset()
                    rows = [adapter.step(cpu, mapping, rng, obs, strength) for _ in range(20)]
                    trials.append(
                        dict(
                            seed=seed,
                            count=np.sum([x["counts"] for x in rows], axis=0).tolist(),
                            actions=np.sum([x["u"] for x in rows], axis=0).tolist(),
                            digests=[x["spikes_sha256"] for x in rows],
                        )
                    )
                correct = sum(t["actions"][axis] * sign > 0 for t in trials)
                sample = dict(name=name, obs=obs, strength=strength, correct=correct, trials=trials)
                if sweep:
                    sample["fraction"] = fraction
                    sample["rates"] = rows[0]["rates"]
                    if fraction == 0:
                        sample.update(name="neutral", correct=None)
                tests.append(sample)
    return dict(profile=identity, seeds=seeds, seconds=1, rows=tests)


if __name__ == "__main__":
    main()
