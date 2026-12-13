"""Exercise each A1 axis with synthetic observations, independently of flight scoring."""

import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import adapter
from full import load


def main():
    identity, mapping, cpu = load()
    seeds = [75271, 75272, 75273]
    tests = []
    with cpu:
        for strength in adapter.STRENGTHS:
            for j, name in enumerate(adapter.NAMES):
                # One signed input at full scale. Use body rate for yaw so roll receives no heading signal.
                obs = [0.0] * 12
                obs[10] = obs[11] = 0.128
                axis = j // 2
                sign = 1 - 2 * (j % 2)
                obs[[0, 5, 7, 1][axis]] = [40, -0.35, 1.0, 10][axis] * sign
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
                tests.append(
                    dict(name=name, obs=obs, strength=strength, correct=correct, trials=trials)
                )
    print(json.dumps(dict(profile=identity, seeds=seeds, seconds=1, rows=tests), allow_nan=False))


if __name__ == "__main__":
    main()
