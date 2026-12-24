"""Sumo ringcraft probe (CPU MuJoCo, contract v3): evaluates crouch height, wide stance,
forearm extension (`tsuppari` push), ring-out rate, and shove survival across seeds.

Usage: uv run --no-sync python tools/sumo_probe.py <brain.onnx> [--seeds 10] [--seconds 12] [--out file.json]
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path

import mujoco
import numpy as np
import onnxruntime as ort

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from poolympic import contract as C  # noqa: E402

RING_RADIUS = 3.10
SHOVE_TIMES = (2.5, 5.0, 7.5, 10.0)


def _quat_to_yaw(q: np.ndarray) -> float:
    w, x, y, z = q
    return math.atan2(2.0 * (w * z + x * y), 1.0 - 2.0 * (y * y + z * z))


def _quat_rot_inv(q: np.ndarray, v: np.ndarray) -> np.ndarray:
    w, x, y, z = q
    qv = np.array([x, y, z], dtype=np.float64)
    uv = np.cross(qv, v)
    uuv = np.cross(qv, uv)
    return v + 2.0 * (-w * uv + uuv)


def _wrap_angle(a: float) -> float:
    return (a + math.pi) % (2.0 * math.pi) - math.pi


def episode(onnx: str, seed: int, seconds: float) -> dict:
    rng = np.random.default_rng(seed)
    m = mujoco.MjModel.from_xml_path(str(C.SCENE_XML))
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
    ath = C.Athlete.bind(m)
    rq, rv = ath.root_qposadr, ath.root_dofadr

    torso_id = m.body("torso").id
    foot_l_id = m.body("foot_l").id
    foot_r_id = m.body("foot_r").id
    arm_l_id = m.body("forearm_l").id
    arm_r_id = m.body("forearm_r").id

    sess = ort.InferenceSession(onnx, providers=["CPUExecutionProvider"])
    dt = m.opt.timestep * C.DECIMATION
    last = np.zeros(C.NUM_ACTIONS, dtype=np.float64)
    next_shove_idx = 0

    crouches: list[float] = []
    stances: list[float] = []
    reaches: list[float] = []
    max_r = 0.0
    fell = False
    ring_out = False

    n_ticks = int(seconds / dt)
    for tick in range(n_ticks):
        t = tick * dt
        while next_shove_idx < len(SHOVE_TIMES) and t >= SHOVE_TIMES[next_shove_idx]:
            d.qvel[rv + 0] += float(rng.uniform(-1.0, 1.0))
            d.qvel[rv + 1] += float(rng.uniform(-1.0, 1.0))
            next_shove_idx += 1

        px, py, pz = float(d.qpos[rq]), float(d.qpos[rq + 1]), float(d.qpos[rq + 2])
        q = d.qpos[rq + 3 : rq + 7].astype(np.float64)
        radius = math.hypot(px, py)
        max_r = max(max_r, radius)

        if radius > 1.5:
            to_center = math.atan2(-py, -px)
            err = _wrap_angle(to_center - _quat_to_yaw(q))
            wz = float(np.clip(2.0 * err, -2.0, 2.0))
            cmd = np.array([0.8, 0.0, wz], dtype=np.float64)
        else:
            phase = t % 3.0
            cmd = np.array([0.9, 0.0, 0.0], dtype=np.float64) if phase < 2.0 else np.zeros(3, dtype=np.float64)

        obs = C.build_obs(ath, d.qpos, d.qvel, cmd, 0.0, last)
        ctrl, act = sess.run(None, {"obs": obs[None]})
        d.ctrl[ath.actuator_ids] = ctrl[0]
        last = act[0].astype(np.float64)

        for _ in range(C.DECIMATION):
            mujoco.mj_step(m, d)

        px, py, pz = float(d.qpos[rq]), float(d.qpos[rq + 1]), float(d.qpos[rq + 2])
        q = d.qpos[rq + 3 : rq + 7].astype(np.float64)
        radius = math.hypot(px, py)
        max_r = max(max_r, radius)
        tilt = math.degrees(math.acos(max(-1.0, min(1.0, float(d.xmat[torso_id][8])))))

        if pz < 0.45 or tilt > 60.0:
            fell = True
            break
        if radius > RING_RADIUS:
            ring_out = True
            break

        pelvis_p = np.array([px, py, pz], dtype=np.float64)
        crouches.append(pz)
        rel_feet = _quat_rot_inv(q, d.xpos[foot_l_id] - d.xpos[foot_r_id])
        stances.append(abs(float(rel_feet[1])))
        if cmd[0] > 0.3:
            fl_x = float(_quat_rot_inv(q, d.xpos[arm_l_id] - pelvis_p)[0])
            fr_x = float(_quat_rot_inv(q, d.xpos[arm_r_id] - pelvis_p)[0])
            reaches.append(0.5 * (fl_x + fr_x))

    return {
        "seed": seed,
        "survived": not fell and not ring_out,
        "fell": fell,
        "ring_out": ring_out,
        "max_radius_m": round(max_r, 3),
        "crouch_m": round(float(np.mean(crouches)), 3) if crouches else None,
        "stance_m": round(float(np.mean(stances)), 3) if stances else None,
        "reach_m": round(float(np.mean(reaches)), 3) if reaches else None,
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("onnx")
    ap.add_argument("--seeds", type=int, default=10)
    ap.add_argument("--seconds", type=float, default=12.0)
    ap.add_argument("--out")
    a = ap.parse_args()

    rows = [episode(a.onnx, 4000 + s, a.seconds) for s in range(a.seeds)]
    surv = sum(1 for r in rows if r["survived"])
    falls = sum(1 for r in rows if r["fell"])
    outs = sum(1 for r in rows if r["ring_out"])
    crouch = (
        float(np.mean([r["crouch_m"] for r in rows if r["crouch_m"] is not None]))
        if any(r["crouch_m"] is not None for r in rows)
        else float("nan")
    )
    stance = (
        float(np.mean([r["stance_m"] for r in rows if r["stance_m"] is not None]))
        if any(r["stance_m"] is not None for r in rows)
        else float("nan")
    )
    reach = (
        float(np.mean([r["reach_m"] for r in rows if r["reach_m"] is not None]))
        if any(r["reach_m"] is not None for r in rows)
        else float("nan")
    )
    max_r = float(np.mean([r["max_radius_m"] for r in rows]))

    name = Path(a.onnx).name
    print(
        f"{name}: survived {surv}/{a.seeds} (falls {falls}, ring_outs {outs}) | "
        f"crouch {crouch:.2f} m (tgt 0.78) | stance {stance:.2f} m (tgt 0.44) | "
        f"reach {reach:.2f} m (tgt 0.18) | max_r {max_r:.2f} m"
    )
    if a.out:
        Path(a.out).write_text(
            json.dumps(
                {
                    "brain": name,
                    "survived": surv,
                    "seeds": a.seeds,
                    "falls": falls,
                    "ring_outs": outs,
                    "crouch_m": round(crouch, 3),
                    "stance_m": round(stance, 3),
                    "reach_m": round(reach, 3),
                    "max_radius_m": round(max_r, 3),
                    "episodes": rows,
                },
                indent=1,
            ),
            encoding="utf-8",
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
