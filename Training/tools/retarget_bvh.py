"""Retarget a BVH clip onto a PoOlympic athlete and write an mjlab motion-tracking file (.npz).

The source can be any BVH with the CMU / RGB MoCap joint names (Hips, LeftUpLeg, LeftLeg, LeftFoot, LeftToeBase, Spine1,
LeftArm, LeftForeArm, LeftHand and the Right* mirror). It is a kinematic retarget, no physics and no training:

  1. BVH forward kinematics (Y-up) -> MuJoCo world (Z-up, facing +x), resampled to the 50 Hz control rate.
  2. Each athlete bone takes the actor's joint rotation (relative to the actor's rest pose) applied to the athlete's own
     rest direction and length. Different proportions and rest poses (CMU's splayed legs, a T-pose) drop out.
  3. Damped least-squares IK on the athlete's hinge joints, clamped to the joint ranges; the pelvis pose is the actor's.
  4. One constant height shift puts the feet on the floor. Velocities by central differences.

The output has the keys mjlab's `tasks/tracking/mdp/commands.py::MotionLoader` reads (fps, joint_pos, joint_vel,
body_pos_w, body_quat_w [wxyz], body_lin_vel_w, body_ang_vel_w) plus qpos, names and the source/quality metadata.

Usage: uv run python tools/retarget_bvh.py clip.bvh --body grandma --out assets/motions/name.npz [--start 2 --end 12]
       [--video out.gif]
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import dataclass
from pathlib import Path

import mujoco
import numpy as np
from scipy.spatial.transform import Rotation, Slerp

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from poolympic import bodies  # noqa: E402

FPS = 50  # control rate: timestep 0.005 x DECIMATION 4
# BVH (x, y, z) Y-up, actor faces +z  ->  MuJoCo (x, y, z) Z-up, athlete faces +x. A cyclic permutation: no mirror.
BVH_TO_MJ = np.array([[0.0, 0.0, 1.0], [1.0, 0.0, 0.0], [0.0, 1.0, 0.0]])

# Target points (athlete body origins or sites). Long bones copy the actor's bone DIRECTION and keep the athlete's
# length; the rigid trunk (torso + chest + head: one abdomen joint) copies a hip/shoulder frame; feet copy their pitch
# relative to the actor's own flat foot. Nothing depends on the BVH rest pose (CMU's is splayed-legged).
LIMBS: list[tuple[str, str, str, str]] = [  # athlete parent -> child : actor joint -> joint
    ("thigh_l", "shin_l", "LeftUpLeg", "LeftLeg"),
    ("shin_l", "foot_l", "LeftLeg", "LeftFoot"),
    ("thigh_r", "shin_r", "RightUpLeg", "RightLeg"),
    ("shin_r", "foot_r", "RightLeg", "RightFoot"),
    ("upper_arm_l", "forearm_l", "LeftArm", "LeftForeArm"),
    ("forearm_l", "wrist_l", "LeftForeArm", "LeftHand"),
    ("upper_arm_r", "forearm_r", "RightArm", "RightForeArm"),
    ("forearm_r", "wrist_r", "RightForeArm", "RightHand"),
]
FEET = (("foot_l", "toe_l", "LeftFoot", "LeftToeBase"), ("foot_r", "toe_r", "RightFoot", "RightToeBase"))
TRUNK = ("chest", "head", "upper_arm_l", "upper_arm_r")
REST_POINTS = ("pelvis", "torso", "thigh_l", "thigh_r", "shin_l", "shin_r", "foot_l", "foot_r", "toe_l", "toe_r",
               "chest", "head", "upper_arm_l", "upper_arm_r", "forearm_l", "forearm_r", "wrist_l", "wrist_r")  # fmt: skip
# IK weight per target point (body origin or site)
WEIGHTS = {
    "shin_l": 0.3, "foot_l": 2.0, "toe_l": 1.0, "shin_r": 0.3, "foot_r": 2.0, "toe_r": 1.0,
    "chest": 1.5, "head": 1.0, "upper_arm_l": 1.0, "upper_arm_r": 1.0,
    "forearm_l": 0.8, "wrist_l": 0.6, "forearm_r": 0.8, "wrist_r": 0.6,
}  # fmt: skip
# Joints no target pins down (foot roll, toes) get a weak pull to 0: ~10 degrees costs like ~1 cm of target error.
REGULARISE = {"ankle_inv_l": 0.005, "ankle_inv_r": 0.005, "toe_l": 0.005, "toe_r": 0.005}
FOOT_BODIES = ("foot_l", "toe_l", "foot_r", "toe_r")


# ---- BVH --------------------------------------------------------------------------------------------------------------
@dataclass
class Bvh:
    names: list[str]
    parents: list[int]
    offsets: np.ndarray  # (J, 3)
    channels: list[list[str]]
    frame_time: float
    motion: np.ndarray  # (T, total channels)

    def index(self, name: str) -> int:
        return self.names.index(name)


def parse_bvh(text: str) -> Bvh:
    tok = text.split()
    names: list[str] = []
    parents: list[int] = []
    offsets: list[list[float]] = []
    channels: list[list[str]] = []
    stack: list[int] = []
    i = 0
    while tok[i] != "MOTION":
        t = tok[i]
        if t in ("ROOT", "JOINT", "End"):
            name = tok[i + 1] if t != "End" else f"{names[stack[-1]]}_End"
            names.append(name)
            parents.append(stack[-1] if stack else -1)
            offsets.append([0.0, 0.0, 0.0])
            channels.append([])
            i += 2
        elif t == "{":
            stack.append(len(names) - 1)
            i += 1
        elif t == "}":
            stack.pop()
            i += 1
        elif t == "OFFSET":
            offsets[stack[-1]] = [float(v) for v in tok[i + 1 : i + 4]]
            i += 4
        elif t == "CHANNELS":
            n = int(tok[i + 1])
            channels[stack[-1]] = tok[i + 2 : i + 2 + n]
            i += 2 + n
        else:
            i += 1
    n_frames = int(tok[tok.index("Frames:", i) + 1])
    j = tok.index("Time:", i)
    frame_time = float(tok[j + 1])
    n_ch = sum(len(c) for c in channels)
    motion = np.asarray(tok[j + 2 : j + 2 + n_frames * n_ch], dtype=np.float64).reshape(n_frames, n_ch)
    return Bvh(names, parents, np.asarray(offsets), channels, frame_time, motion)


def bvh_fk(b: Bvh) -> tuple[np.ndarray, np.ndarray]:
    """World positions (T, J, 3) and rotations (T, J, 3, 3) in BVH coordinates. R = product of the channel rotations
    in channel order (intrinsic), applied to child offsets."""
    n = b.motion.shape[0]
    pos = np.zeros((n, len(b.names), 3))
    rot = np.zeros((n, len(b.names), 3, 3))
    col = 0
    for j, ch in enumerate(b.channels):
        vals = b.motion[:, col : col + len(ch)]
        col += len(ch)
        rch = [(k, c[0]) for k, c in enumerate(ch) if c.endswith("rotation")]
        pch = {c[0]: k for k, c in enumerate(ch) if c.endswith("position")}
        r_local = (
            Rotation.from_euler("".join(a for _, a in rch), vals[:, [k for k, _ in rch]], degrees=True).as_matrix()
            if rch
            else np.broadcast_to(np.eye(3), (n, 3, 3))
        )
        t_local = b.offsets[j] + (vals[:, [pch["X"], pch["Y"], pch["Z"]]] if pch else 0.0)
        p = b.parents[j]
        if p < 0:
            rot[:, j], pos[:, j] = r_local, t_local
        else:
            rot[:, j] = rot[:, p] @ r_local
            pos[:, j] = pos[:, p] + np.einsum("tij,tj->ti", rot[:, p], np.broadcast_to(t_local, (n, 3)))
    return pos, rot


def resample(pos: np.ndarray, rot: np.ndarray, dt_in: float, fps: int) -> tuple[np.ndarray, np.ndarray]:
    n = pos.shape[0]
    t_in = np.arange(n) * dt_in
    t_out = np.arange(0.0, t_in[-1] + 1e-9, 1.0 / fps)
    k = np.clip(np.searchsorted(t_in, t_out, side="right") - 1, 0, n - 2)
    a = ((t_out - t_in[k]) / dt_in)[:, None, None]
    pos_o = pos[k] * (1 - a) + pos[k + 1] * a
    rot_o = np.empty((len(t_out),) + rot.shape[1:])
    for j in range(rot.shape[1]):
        rot_o[:, j] = Slerp(t_in, Rotation.from_matrix(rot[:, j]))(t_out).as_matrix()
    return pos_o, rot_o


# ---- athlete ----------------------------------------------------------------------------------------------------------
def load_athlete(body: str) -> mujoco.MjModel:
    """The athlete MJCF plus a floor, a light and wrist sites at the far end of each forearm capsule."""
    spec = mujoco.MjSpec.from_file(str(bodies.BODIES[body].robot_xml))
    probe = spec.compile()
    d = mujoco.MjData(probe)
    mujoco.mj_kinematics(probe, d)
    for side in ("l", "r"):
        b = probe.body(f"forearm_{side}").id
        g = next(g for g in range(probe.ngeom) if probe.geom_bodyid[g] == b)
        axis = d.geom_xmat[g].reshape(3, 3)[:, 2] * (probe.geom_size[g, 1] + probe.geom_size[g, 0])
        ends = [d.geom_xpos[g] + axis, d.geom_xpos[g] - axis]
        far = max(ends, key=lambda e: np.linalg.norm(e - d.xpos[b]))
        local = d.xmat[b].reshape(3, 3).T @ (far - d.xpos[b])
        spec.body(f"forearm_{side}").add_site(name=f"wrist_{side}", pos=local, size=[0.02, 0, 0])
    spec.worldbody.add_geom(name="floor", type=mujoco.mjtGeom.mjGEOM_PLANE, size=[0, 0, 0.05], rgba=[0.5, 0.55, 0.6, 1])
    spec.worldbody.add_light(pos=[0, 0, 4], dir=[0, 0, -1], diffuse=[0.8, 0.8, 0.8])
    return spec.compile()


def _point(m: mujoco.MjModel, d: mujoco.MjData, name: str) -> tuple[int, np.ndarray]:
    """(body id, world position) of a target: a body origin, or a site."""
    sid = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_SITE, name)
    if sid >= 0:
        return int(m.site_bodyid[sid]), d.site_xpos[sid].copy()
    b = m.body(name).id
    return b, d.xpos[b].copy()


def _actor_stance(ankle: np.ndarray, fps: int) -> np.ndarray:
    """Planted = ankle (metres, scaled) under 0.25 m/s horizontally and within 4 cm of its lowest height (5th pct)."""
    speed = np.linalg.norm(np.gradient(ankle[:, :2], 1.0 / fps, axis=0), axis=1)
    return (speed < 0.25) & (ankle[:, 2] < np.percentile(ankle[:, 2], 5) + 0.04)


def _leg(rest: dict[str, np.ndarray], side: str) -> float:
    """Athlete hip -> knee -> ankle length."""
    return float(
        np.linalg.norm(rest[f"shin_{side}"] - rest[f"thigh_{side}"])
        + np.linalg.norm(rest[f"foot_{side}"] - rest[f"shin_{side}"])
    )


def _unit(v: np.ndarray) -> np.ndarray:
    return v / np.linalg.norm(v, axis=-1, keepdims=True)


def _frame(up: np.ndarray, left: np.ndarray) -> np.ndarray:
    """Rotation(s) with columns (forward, left, up): up kept, left orthogonalised."""
    z = _unit(up)
    y = _unit(left - np.sum(left * z, axis=-1, keepdims=True) * z)
    return np.stack([np.cross(y, z), y, z], axis=-1)


def _targets(
    b: Bvh, pos: np.ndarray, p_pel: np.ndarray, r_pel: np.ndarray, rest: dict[str, np.ndarray], scale: float
) -> dict[str, np.ndarray]:
    """World target per point, (T, 3). `pos` is the actor in MuJoCo axes (any translation), `rest` the athlete at
    qpos0, `scale` metres per actor unit."""
    a = {name: pos[:, b.index(name)] for name in b.names}
    tgt = {k: p_pel + np.einsum("tij,j->ti", r_pel, rest[k] - rest["pelvis"]) for k in ("thigh_l", "thigh_r", "torso")}

    # trunk: hip/shoulder frame of the actor, applied to the athlete's rest trunk relative to the same frame
    def trunk_frame(hl, hr, sl, sr):
        return _frame(0.5 * (sl + sr) - 0.5 * (hl + hr), sl - sr)

    f_actor = trunk_frame(a["LeftUpLeg"], a["RightUpLeg"], a["LeftArm"], a["RightArm"])
    f_rest = trunk_frame(rest["thigh_l"], rest["thigh_r"], rest["upper_arm_l"], rest["upper_arm_r"])
    for k in TRUNK:
        tgt[k] = tgt["torso"] + np.einsum("tij,j->ti", f_actor, f_rest.T @ (rest[k] - rest["torso"]))

    for parent, child, j0, j1 in LIMBS:
        tgt[child] = tgt[parent] + _unit(a[j1] - a[j0]) * np.linalg.norm(rest[child] - rest[parent])
    # ankles: the actor's hip -> ankle offset scaled by that leg's own length ratio, so a longer actor leg does not leave
    # the athlete's foot short of the floor (directions alone do; CMU 137's right leg is 2.5 % longer). The knee target
    # above still sets the knee's direction.
    for side, hip, foot in (("l", "LeftUpLeg", "LeftFoot"), ("r", "RightUpLeg", "RightFoot")):
        s = _leg(rest, side) / sum(np.linalg.norm(b.offsets[b.index(j)]) for j in (hip.replace("UpLeg", "Leg"), foot))
        tgt[f"foot_{side}"] = tgt[f"thigh_{side}"] + s * (a[foot] - a[hip])
    # level the legs: each ankle's stance height (5th percentile) moves to the two sides' mean, one constant per side.
    # The actor's gait is not symmetric (pelvic drop differs by side): left as is, one foot never lands.
    stance = {k: np.percentile(tgt[k][:, 2], 5) for k in ("foot_l", "foot_r")}
    for k, z in stance.items():
        tgt[k] = tgt[k] + np.array([0.0, 0.0, np.mean(list(stance.values())) - z])

    # feet: yaw from the actor's ankle->toe line; pitch = athlete rest pitch + (actor pitch - actor's flat-foot pitch),
    # the flat-foot pitch being the median over frames where that toe is on the actor's floor
    toe_z = np.stack([a["LeftToeBase"][:, 2], a["RightToeBase"][:, 2]])
    floor = np.percentile(toe_z.min(axis=0), 5)
    for k, (ankle, toe, j0, j1) in enumerate(FEET):
        v = a[j1] - a[j0]
        yaw = np.arctan2(v[:, 1], v[:, 0])
        pitch = np.arctan2(-v[:, 2], np.linalg.norm(v[:, :2], axis=1))
        on_floor = toe_z[k] < floor + 0.02 / scale
        flat = np.median(pitch[on_floor]) if on_floor.any() else 0.0
        g = rest[toe] - rest[ankle]
        th = np.arctan2(-g[2], np.linalg.norm(g[:2])) + pitch - flat
        d = np.stack([np.cos(th) * np.cos(yaw), np.cos(th) * np.sin(yaw), -np.sin(th)], axis=1)
        tgt[toe] = tgt[ankle] + d * np.linalg.norm(g)
    return tgt


@dataclass
class Retarget:
    qpos: np.ndarray  # (T, nq)
    targets: dict[str, np.ndarray]  # name -> (T, 3), after the height shift
    errors: dict[str, np.ndarray]  # name -> (T,) metres
    limit_hits: dict[str, float]  # joint -> fraction of frames at a range end
    scale: float
    height_shift: float  # mean z shift applied to the pelvis (constant for ground="clip")
    actor_stance: np.ndarray  # (T, 2) bool, left/right: the ACTOR's foot is planted (low and nearly still)


def retarget(
    b: Bvh, m: mujoco.MjModel, start: float = 0.0, end: float | None = None, fps: int = FPS, ground: str = "clip"
) -> Retarget:
    """ground="clip": one height shift for the whole clip (keeps flight phases: runs, jumps). ground="frame": every
    frame's lowest foot point to z = 0 (walks and other clips with a foot always down)."""
    pos_b, rot_b = bvh_fk(b)
    pos_b, rot_b = resample(pos_b, rot_b, b.frame_time, fps)
    i0, i1 = int(round(start * fps)), None if end is None else int(round(end * fps)) + 1
    pos_b, rot_b = pos_b[i0:i1], rot_b[i0:i1]
    n = pos_b.shape[0]
    pos = pos_b @ BVH_TO_MJ.T
    rot = BVH_TO_MJ @ rot_b @ BVH_TO_MJ.T

    d = mujoco.MjData(m)
    mujoco.mj_kinematics(m, d)
    rest = {name: _point(m, d, name)[1] for name in REST_POINTS}
    leg_actor = np.mean(
        [np.linalg.norm(b.offsets[b.index(j)]) for j in ("LeftLeg", "LeftFoot", "RightLeg", "RightFoot")]
    )
    scale = 0.5 * (_leg(rest, "l") + _leg(rest, "r")) / (2 * leg_actor)

    # pelvis: the actor's hip-joint midpoint (scaled) and Hips rotation; heading and start normalised to +x at the origin
    r_pel = rot[:, b.index("Hips")]
    p_pel = scale * 0.5 * (pos[:, b.index("LeftUpLeg")] + pos[:, b.index("RightUpLeg")])
    fwd = r_pel[: max(1, fps // 2), :, 0].mean(axis=0)
    yaw = Rotation.from_euler("z", -np.arctan2(fwd[1], fwd[0])).as_matrix()
    r_pel = yaw @ r_pel
    # the actor's constant pelvis roll is a leg-length difference (CMU 137: right leg 2.5 % longer), not style: on the
    # athlete's equal legs it floats one foot. Remove the clip's median roll about each frame's forward axis.
    bias = np.median(np.arcsin(np.clip(r_pel[:, 2, 1], -1, 1)))
    r_pel = Rotation.from_rotvec(-bias * r_pel[:, :, 0]).as_matrix() @ r_pel
    p_pel = p_pel @ yaw.T
    p_pel[:, :2] -= p_pel[0, :2]

    pos = pos @ yaw.T
    tgt = _targets(b, pos, p_pel, r_pel, rest, scale)
    stance = np.stack([_actor_stance(pos[:, b.index(j)] * scale, fps) for j in ("LeftFoot", "RightFoot")], axis=1)

    qpos = np.zeros((n, m.nq))
    hinge_q = np.arange(7, m.nq)
    lo, hi = m.jnt_range[1:, 0], m.jnt_range[1:, 1]
    q = m.qpos0[7:].copy()
    jacp = np.zeros((3, m.nv))
    reg = np.zeros(len(q))
    for name, w in REGULARISE.items():
        reg[m.joint(name).id - 1] = w
    errors = {k: np.zeros(n) for k in WEIGHTS}
    for t in range(n):
        d.qpos[:3] = p_pel[t]
        d.qpos[3:7] = Rotation.from_matrix(r_pel[t]).as_quat(scalar_first=True)
        for _ in range(25 if t == 0 else 6):
            d.qpos[hinge_q] = q
            mujoco.mj_kinematics(m, d)
            mujoco.mj_comPos(m, d)
            rows, res = [], []
            for name, w in WEIGHTS.items():
                bid, p = _point(m, d, name)
                mujoco.mj_jac(m, d, jacp, None, p, bid)
                rows.append(np.sqrt(w) * jacp[:, 6:])
                res.append(np.sqrt(w) * (tgt[name][t] - p))
            jac, r = np.vstack(rows), np.concatenate(res)
            dq = np.linalg.solve(jac.T @ jac + np.diag(1e-3 + reg), jac.T @ r - reg * q)
            q = np.clip(q + dq, lo, hi)
        d.qpos[hinge_q] = q
        mujoco.mj_kinematics(m, d)
        for name in WEIGHTS:
            errors[name][t] = np.linalg.norm(tgt[name][t] - _point(m, d, name)[1])
        qpos[t] = d.qpos

    # feet on the floor: per frame, or the median over frames of the lowest foot point goes to z = 0
    lowest = np.array([_lowest_foot_point(m, d, qpos[t]) for t in range(n)])
    shift = -lowest if ground == "frame" else np.full(n, -float(np.median(lowest)))
    qpos[:, 2] += shift
    for k in tgt:
        tgt[k] = tgt[k] + shift[:, None] * np.array([0.0, 0.0, 1.0])
    at_end = (np.isclose(qpos[:, hinge_q], lo, atol=1e-6) | np.isclose(qpos[:, hinge_q], hi, atol=1e-6)).mean(axis=0)
    hits = {m.joint(j + 1).name: float(f) for j, f in enumerate(at_end) if f > 0}
    return Retarget(qpos, tgt, errors, hits, float(scale), float(shift.mean()), stance)


_CORNERS = np.array(np.meshgrid([-1, 1], [-1, 1], [-1, 1])).reshape(3, -1).T


def _foot_geoms(m: mujoco.MjModel, sides: str) -> list[int]:
    return [g for g in range(m.ngeom) if (nm := m.body(m.geom_bodyid[g]).name) in FOOT_BODIES and nm[-1] in sides]


def _corner_world(m: mujoco.MjModel, d: mujoco.MjData, qpos: np.ndarray, g: int, c: int) -> np.ndarray:
    d.qpos[:] = qpos
    mujoco.mj_kinematics(m, d)
    return d.geom_xpos[g] + d.geom_xmat[g].reshape(3, 3) @ (_CORNERS[c] * m.geom_size[g])


def _lowest_corner(m: mujoco.MjModel, d: mujoco.MjData, qpos: np.ndarray, sides: str = "lr") -> tuple[int, int, float]:
    """(geom, corner index, z) of the lowest box corner of the foot and toe geoms."""
    d.qpos[:] = qpos
    mujoco.mj_kinematics(m, d)
    best = (-1, -1, np.inf)
    for g in _foot_geoms(m, sides):
        z = (d.geom_xpos[g] + (_CORNERS * m.geom_size[g]) @ d.geom_xmat[g].reshape(3, 3).T)[:, 2]
        if z.min() < best[2]:
            best = (g, int(z.argmin()), float(z.min()))
    return best


def _lowest_foot_point(m: mujoco.MjModel, d: mujoco.MjData, qpos: np.ndarray, sides: str = "lr") -> float:
    return _lowest_corner(m, d, qpos, sides)[2]


# ---- motion file ------------------------------------------------------------------------------------------------------
def motion_arrays(m: mujoco.MjModel, qpos: np.ndarray, fps: int = FPS) -> dict[str, np.ndarray]:
    """mjlab MotionLoader layout: bodies are the athlete's (world excluded), joints its hinges, quats wxyz."""
    n, dt = qpos.shape[0], 1.0 / fps
    d = mujoco.MjData(m)
    body_pos = np.zeros((n, m.nbody - 1, 3))
    body_quat = np.zeros((n, m.nbody - 1, 4))
    for t in range(n):
        d.qpos[:] = qpos[t]
        mujoco.mj_kinematics(m, d)
        body_pos[t], body_quat[t] = d.xpos[1:], d.xquat[1:]
    qvel = np.zeros((n, m.nv))
    for t in range(n):
        a, c = max(t - 1, 0), min(t + 1, n - 1)
        mujoco.mj_differentiatePos(m, qvel[t], (c - a) * dt, qpos[a], qpos[c])
    lin_vel = np.gradient(body_pos, dt, axis=0)
    ang_vel = np.zeros_like(body_pos)
    for k in range(m.nbody - 1):
        r = Rotation.from_quat(body_quat[:, k], scalar_first=True)
        a, c = np.r_[0, np.arange(n - 1)], np.r_[np.arange(1, n), n - 1]
        ang_vel[:, k] = (r[c] * r[a].inv()).as_rotvec() / ((c - a) * dt)[:, None]
    f32 = np.float32
    return {
        "fps": np.array([fps]),
        "joint_pos": qpos[:, 7:].astype(f32),
        "joint_vel": qvel[:, 6:].astype(f32),
        "body_pos_w": body_pos.astype(f32),
        "body_quat_w": body_quat.astype(f32),
        "body_lin_vel_w": lin_vel.astype(f32),
        "body_ang_vel_w": ang_vel.astype(f32),
        "qpos": qpos.astype(f32),
        "joint_names": np.array([m.joint(j).name for j in range(1, m.njnt)]),
        "body_names": np.array([m.body(k).name for k in range(1, m.nbody)]),
    }


def quality(m: mujoco.MjModel, r: Retarget, fps: int = FPS) -> dict:
    """Numbers to judge a clip before anyone trains on it."""
    d = mujoco.MjData(m)
    n = r.qpos.shape[0]
    low = np.array([[_lowest_foot_point(m, d, r.qpos[t], s) for s in "lr"] for t in range(n)])  # (T, 2)
    ankle = np.zeros((n, 2, 2))
    for t in range(n):
        d.qpos[:] = r.qpos[t]
        mujoco.mj_kinematics(m, d)
        ankle[t] = [d.xpos[m.body("foot_l").id, :2], d.xpos[m.body("foot_r").id, :2]]
    slide = np.linalg.norm(np.gradient(ankle, 1.0 / fps, axis=0), axis=-1)  # (T, 2) athlete ankle xy speed
    st = r.actor_stance
    root_v = np.linalg.norm(np.gradient(r.qpos[:, :2], 1.0 / fps, axis=0), axis=-1)
    err = np.stack(list(r.errors.values()), axis=1)
    return {
        "frames": int(n),
        "seconds": round(n / fps, 2),
        "scale": round(r.scale, 4),
        "height_shift_m": round(r.height_shift, 4),
        "ik_error_cm_mean": round(float(err.mean()) * 100, 2),
        "ik_error_cm_p95": round(float(np.percentile(err, 95)) * 100, 2),
        "ik_error_cm_worst_point": max(((k, round(float(np.percentile(v, 95)) * 100, 2)) for k, v in r.errors.items()),
                                       key=lambda kv: kv[1]),
        "joint_limit_frames": {k: round(v, 3) for k, v in sorted(r.limit_hits.items(), key=lambda kv: -kv[1])[:6]},
        "floor_penetration_cm_max": round(float(-low.min()) * 100, 2),
        "both_feet_airborne_frac": round(float((low.min(axis=1) > 0.03).mean()), 3),
        "actor_stance_frac": [round(float(x), 3) for x in st.mean(axis=0)],
        # while the actor's foot is planted: does the athlete's foot stay put and on the floor?
        "stance_ankle_slide_mps_mean": round(float(slide[st].mean()), 3) if st.any() else None,
        "stance_ankle_slide_mps_p95": round(float(np.percentile(slide[st], 95)), 3) if st.any() else None,
        "stance_foot_lift_cm_mean": round(float(low[st].mean()) * 100, 2) if st.any() else None,
        "stance_foot_lift_cm_p95": round(float(np.percentile(low[st], 95)) * 100, 2) if st.any() else None,
        "swing_foot_clearance_cm_median": round(float(np.median(low[~st])) * 100, 2) if (~st).any() else None,
        "root_speed_mps_mean": round(float(root_v.mean()), 3),
        "pelvis_height_m_mean": round(float(r.qpos[:, 2].mean()), 3),
        "trunk_lean_deg_mean": round(float(np.degrees(_trunk_lean(m, r.qpos)).mean()), 1),
    }  # fmt: skip


def _trunk_lean(m: mujoco.MjModel, qpos: np.ndarray) -> np.ndarray:
    """Angle of the pelvis -> head line from vertical, per frame."""
    d = mujoco.MjData(m)
    out = np.zeros(qpos.shape[0])
    for t in range(qpos.shape[0]):
        d.qpos[:] = qpos[t]
        mujoco.mj_kinematics(m, d)
        v = d.xpos[m.body("head").id] - d.xpos[m.body("pelvis").id]
        out[t] = np.arccos(np.clip(v[2] / np.linalg.norm(v), -1, 1))
    return out


def render(m: mujoco.MjModel, qpos: np.ndarray, path: Path, fps: int = FPS, every: int = 2) -> None:
    import imageio.v3 as iio

    d = mujoco.MjData(m)
    cam = mujoco.MjvCamera()
    cam.distance, cam.elevation, cam.azimuth = 2.6, -12.0, 120.0
    frames = []
    with mujoco.Renderer(m, 360, 480) as rend:
        for t in range(0, qpos.shape[0], every):
            d.qpos[:] = qpos[t]
            mujoco.mj_forward(m, d)
            cam.lookat[:] = [qpos[t, 0], qpos[t, 1], 0.6]
            rend.update_scene(d, cam)
            frames.append(rend.render())
    iio.imwrite(path, np.stack(frames), duration=1000 * every / fps, loop=0)


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("bvh", type=Path)
    ap.add_argument("--body", default="grandma", choices=sorted(bodies.BODIES))
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--start", type=float, default=0.0, help="seconds into the clip")
    ap.add_argument("--end", type=float, default=None, help="seconds into the clip")
    ap.add_argument("--ground", choices=("clip", "frame"), default="clip", help="see retarget(); 'frame' for walks")
    ap.add_argument("--source", default="", help="provenance note stored in the file (dataset, take, licence)")
    ap.add_argument("--video", type=Path, default=None, help="optional GIF of the retargeted motion")
    a = ap.parse_args(argv)

    m = load_athlete(a.body)
    r = retarget(parse_bvh(a.bvh.read_text()), m, a.start, a.end, ground=a.ground)
    arrays = motion_arrays(m, r.qpos)
    q = quality(m, r)
    meta = {"body": a.body, "bvh": a.bvh.name, "start": a.start, "end": a.end, "ground": a.ground, "source": a.source}
    meta["quality"] = q
    a.out.parent.mkdir(parents=True, exist_ok=True)
    np.savez_compressed(a.out, meta=np.array(json.dumps(meta)), **arrays)
    print(json.dumps(meta, indent=1))
    if a.video:
        render(m, r.qpos, a.video)
        print(f"video: {a.video}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
