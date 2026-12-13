"""Launch FlightLab's independent PyChrono coast scene or check it without graphics."""

import argparse
import csv
import json
from pathlib import Path
from datetime import datetime

from physics import Scene, RUNWAYS

COLUMNS = (
    "time_s",
    "phase",
    "x_m",
    "height_m",
    "z_m",
    "airspeed_mps",
    "vertical_mps",
    "pitch_deg",
    "bank_deg",
    "alpha_deg",
    "lift_N",
    "drag_N",
    "thrust_N",
    "wheel_contacts",
)


def simulate(s, hz):
    s.reset()
    rows = []
    phases = []
    for step in range(106 * hz):
        s.step(1 / hz)
        change = not phases or s.phase != phases[-1]
        if change:
            phases.append(s.phase)
        if step % (hz // 20) == 0 or change or s.complete or s.failure:
            rows.append(s.values())
        if s.complete or s.failure:
            break
    x, start, end = RUNWAYS[-1]
    checks = {
        "phases": phases
        == ["roll", "climb", "coast", "approach", "flare", "brake", "stop"],
        "airborne": s.airborne and 93 < s.top < 100 and any(r[-1] == 0 for r in rows),
        "turn": 5 < s.max_bank < 25 and abs(s.p.x - x) < 2,
        "landing": start < s.touch_z < end and 0 < s.sink < 2,
        "stopped": s.complete
        and not s.failure
        and s.contacts == 3
        and s.speed < 0.1
        and s.touch_z < s.p.z < end,
        "clock": abs(s.system.GetChTime() - s.t) < 1e-6,
    }
    result = dict(
        hz=hz,
        time_s=s.t,
        peak_height_m=s.top,
        max_bank_deg=s.max_bank,
        touchdown_z_m=s.touch_z,
        sink_mps=s.sink,
        stop_z_m=s.p.z,
        failure=s.failure,
        checks=checks,
    )
    print(
        f"{hz} Hz: {s.t:.2f} s, max height {s.top:.2f} m, sink {s.sink:.3f} m/s, "
        f"stop {s.p.z:.2f} m, {'PASS' if all(checks.values()) else 'FAIL'}"
    )
    return result, rows


def check():
    out = (
        Path(__file__).resolve().parents[1]
        / "reports"
        / datetime.now().strftime("chrono-%Y%m%d-%H%M%S-%f")
    )
    out.mkdir(parents=True, exist_ok=True)
    s = Scene()
    results = []
    for hz in (120, 240, 480):
        result, rows = simulate(s, hz)
        results.append(result)
        if hz == 240:
            with (out / "telemetry.csv").open(
                "w", encoding="utf-8-sig", newline=""
            ) as file:
                writer = csv.writer(file)
                writer.writerow(COLUMNS)
                writer.writerows(rows)
    spread = max(r["stop_z_m"] for r in results) - min(r["stop_z_m"] for r in results)
    passed = all(all(r["checks"].values()) for r in results) and spread < 2
    report = dict(passed=passed, stop_spread_m=spread, runs=results)
    (out / "summary.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"Stop spread: {spread:.3f} m. Report: {out}")
    if not passed:
        raise RuntimeError("Flight validation failed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument(
        "--check", action="store_true", help="Verify 120, 240 and 480 Hz flights"
    )
    mode.add_argument("--capture", action="store_true", help="Save six frames and exit")
    mode.add_argument("--frames", type=int, default=0, help="Close after N frames")
    args = parser.parse_args()
    if args.check:
        check()
    else:
        from viewer import show

        show(args.frames, args.capture)
