"""A guest creature in this app's stadium: the Unitree R1 driven by an UNCHANGED portable UNITE brain.

    cd Training
    uv run python -m poolympic.r1_guest --policy <policy.onnx> [--seconds 30] [--replay trace.npz] [--json out.json]

A brain whose sidecar does not match the R1 contract on disk is refused (R14) and never stepped. The run then still
records the host-scene check, the golden parity and the observation half of ``--replay`` (no actions are computed).

What is this app's, and what is the brain's:

* **This app's:** the track world (``assets/scene_track8.xml``: ground plane, light, the event's prop cubes), the
  role-interface builder below (``RoleObs`` / ``RoleActionMap``; this repo had no 131-float builder) and the loop.
* **The brain's:** the ``.onnx`` + sidecar, read in place (never copied, never re-exported), and the R1 creature +
  contract read from ``<workspace>/PoPunkouterSoftware/docs/unite`` (R26/R27: read, never vendored into this repo).

The track is mounted without its eight athletes (their bodies, the thigh-pair contact excludes that name them,
their actuators and their keyframe; none of it exists on the R1) and without its ``<option>``; its
``<compiler angle="degree">`` is replaced by the radian mount compiler (R2/R3: the host's compiler wins, and the
remaining track geometry has no angles), and its ``ground`` plane is named ``floor`` as R3 asks of a host.
The creature's contract physics is applied and asserted after compile (R15). Nothing in the repo is edited:
the derived host lives in a temp dir for the length of one compile.

Scenario (same as PoBasketball/PoRobotTrain): stand ``--seconds`` at command 0 with a base velocity kick every
5 s. Fall = pelvis below 0.55 x home or |g_z| < 0.3 (R36).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import pathlib
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from collections.abc import Sequence
from dataclasses import dataclass

import mujoco
import numpy as np

TRAINING = pathlib.Path(__file__).resolve().parents[1]
ARENA = TRAINING / "assets" / "scene_track8.xml"
UNITE = TRAINING.parents[1] / "PoPunkouterSoftware" / "docs" / "unite"
CREATURE = "unitree_r1_a5"
CREATURE_DIR = UNITE / "creatures" / CREATURE
VERIFY = UNITE / "tools" / "verify_policy.py"
ROLE_SLOTS = (
    "joint_pos_rel",
    "joint_vel",
    "prev_action",
    "base_ang_vel",
    "projected_gravity",
    "velocity_commands",
    "gait_phase",
    "role_mask",
    "morphology_onehot",
)
PUSHES = ((0.0, 0.5), (0.5, 0.0), (0.0, -0.5), (-0.5, 0.0))
PUSH_EVERY_S = 5.0
SPAWN_XY = (0.0, 0.0)  # lane 3 of the track; the athletes are stripped and the prop cubes sit at x >= 50 m
INTEGRATORS = {0: "Euler", 1: "RK4", 2: "implicit", 3: "implicitfast"}
CONES = {0: "pyramidal", 1: "elliptic"}
SOLVERS = {0: "PGS", 1: "CG", 2: "Newton"}
JACOBIANS = {0: "dense", 1: "sparse", 2: "auto"}


class ContractMismatch(RuntimeError):
    """The policy does not match the contract it would drive (R14): refuse, never degrade."""


# ---------------------------------------------------------------- contract (read in place, R26)


def load_contract() -> dict:
    """The R1 contract, read in place from the UNITE working tree. Missing = stop (R28)."""
    p = CREATURE_DIR / "contract.json"
    if not p.is_file():
        raise SystemExit(f"no UNITE contract for {CREATURE} at {p}; stop and report (R28)")
    return json.loads(p.read_text(encoding="utf-8"))


# ---------------------------------------------------------------- the 131-float role interface (R6-R8)


def quat_to_mat(q: Sequence[float]) -> np.ndarray:
    w, x, y, z = (float(v) for v in q)
    n = math.sqrt(w * w + x * x + y * y + z * z)
    w, x, y, z = w / n, x / n, y / n, z / n
    return np.array(
        [
            [1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y)],
            [2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x)],
            [2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y)],
        ]
    )


def projected_gravity(quat: Sequence[float]) -> np.ndarray:
    """World (0, 0, -1) in the pelvis frame: R^T g."""
    return quat_to_mat(quat).T @ np.array([0.0, 0.0, -1.0])


@dataclass
class RoleState:
    """The sensor stream the observation is built from, in the contract's joint order."""

    q: np.ndarray
    dq: np.ndarray
    imu_quat: np.ndarray  # (w, x, y, z) pelvis in world
    gyro: np.ndarray  # free-joint angular velocity, already body frame

    @classmethod
    def from_mjdata(cls, d, qadr, vadr, root_q: int, root_v: int) -> RoleState:
        return cls(
            q=np.array(d.qpos[qadr], dtype=np.float64),
            dq=np.array(d.qvel[vadr], dtype=np.float64),
            imu_quat=np.array(d.qpos[root_q + 3 : root_q + 7], dtype=np.float64),
            gyro=np.array(d.qvel[root_v + 3 : root_v + 6], dtype=np.float64),
        )


class RoleObs:
    """131 floats in ``roles.canonical_order``; zero where the creature has no joint for a role. All numbers
    (slot starts/sizes/scales, mask, morphology id, defaults, gait threshold) come from the contract."""

    def __init__(self, contract: dict, joint_names: Sequence[str]):
        self.roles = list(contract["roles"]["canonical_order"])
        self.mask = np.asarray(contract["roles"]["mask"], dtype=np.float64)
        slots = contract["observation"]["slots"]
        if tuple(s["name"] for s in slots) != ROLE_SLOTS:
            raise ContractMismatch(f"contract slots {[s['name'] for s in slots]} are not the role interface")
        self.slots = {s["name"]: (int(s["start"]), int(s["size"]), float(s["scale"])) for s in slots}
        self.n_obs = int(contract["observation"]["n_obs"])
        if contract["observation"].get("normalizer", {}).get("kind", "none") != "none":
            raise ContractMismatch("contract declares a normalizer; this runtime implements kind 'none' only")
        gait_rule = next(s["rule"] for s in slots if s["name"] == "gait_phase")
        m = re.search(r"\|command\|\s*<\s*([0-9.]+)", gait_rule)
        if not m:
            raise ContractMismatch(f"gait_phase rule has no command threshold: {gait_rule!r}")
        self.moving_threshold = float(m.group(1))
        self.onehot = np.zeros(int(contract["roles"]["morphology_onehot_size"]))
        self.onehot[int(contract["roles"]["morphology_id"])] = 1.0
        index = {n: i for i, n in enumerate(joint_names)}
        self.joint_of_role = np.full(len(self.roles), -1)
        self.default = np.zeros(len(self.roles))
        for j in contract["morphology"]["joints"]:
            if j.get("role") in self.roles and j["name"] in index:
                r = self.roles.index(j["role"])
                self.joint_of_role[r] = index[j["name"]]
                self.default[r] = float(j.get("default") or 0.0)
        self.live = (self.mask != 0) & (self.joint_of_role >= 0)

    def build(self, s: RoleState, prev_action, command=(0.0, 0.0, 0.0), phase: float = 0.0) -> np.ndarray:
        """``phase`` is the gait phase in cycles (t / period); only its fractional part matters."""
        n = len(self.roles)
        pos, vel, act = np.zeros(n), np.zeros(n), np.zeros(n)
        idx = self.joint_of_role[self.live]
        pos[self.live] = np.asarray(s.q, dtype=np.float64)[idx] - self.default[self.live]
        vel[self.live] = np.asarray(s.dq, dtype=np.float64)[idx]
        act[self.live] = np.asarray(prev_action, dtype=np.float64).reshape(-1)[:n][self.live]
        cmd = np.zeros(3)
        c = np.asarray(command, dtype=np.float64).reshape(-1)
        cmd[: min(3, c.size)] = c[:3]
        if float(np.linalg.norm(cmd)) >= self.moving_threshold:
            p = 2.0 * math.pi * (float(phase) % 1.0)
            gait = np.array([math.sin(p), math.cos(p)])
        else:
            gait = np.zeros(2)
        blocks = {
            "joint_pos_rel": pos,
            "joint_vel": vel,
            "prev_action": act,
            "base_ang_vel": np.asarray(s.gyro, dtype=np.float64).reshape(3),
            "projected_gravity": projected_gravity(s.imu_quat),
            "velocity_commands": cmd,
            "gait_phase": gait,
            "role_mask": self.mask,
            "morphology_onehot": self.onehot,
        }
        obs = np.zeros(self.n_obs, dtype=np.float32)
        for name, values in blocks.items():
            start, size, scale = self.slots[name]
            if len(values) != size:
                raise ContractMismatch(f"slot {name}: built {len(values)} values, contract says {size}")
            obs[start : start + size] = values * scale
        return obs


class RoleActionMap:
    """28 raw role actions -> joint targets: clip(default + a * action_scale, soft_lo, soft_hi) (R7).
    ``a`` itself is not clipped; masked roles and unmapped joints are PD-held at their contract default."""

    def __init__(self, contract: dict, joint_names: Sequence[str]):
        roles = list(contract["roles"]["canonical_order"])
        mask = np.asarray(contract["roles"]["mask"])
        factor = float(contract["action"]["soft_limit_factor"])
        index = {n: i for i, n in enumerate(joint_names)}
        nj = len(joint_names)
        self.n_action = int(contract["action"]["n_action"])
        if self.n_action != len(roles):
            raise ContractMismatch(f"action.n_action {self.n_action} != {len(roles)} roles")
        self.default, self.scale = np.zeros(nj), np.zeros(nj)
        self.lo, self.hi = np.zeros(nj), np.zeros(nj)
        self.role_idx, self.joint_idx = [], []
        for j in contract["morphology"]["joints"]:
            i = index.get(j["name"])
            if i is None:
                continue
            self.default[i] = float(j.get("default") or 0.0)
            self.scale[i] = float(j["action_scale"])
            lo, hi = (float(x) for x in j["range"])
            mid, half = 0.5 * (lo + hi), 0.5 * (hi - lo) * factor
            self.lo[i], self.hi[i] = mid - half, mid + half
            r = roles.index(j["role"]) if j.get("role") in roles else -1
            if r >= 0 and mask[r] != 0:
                self.role_idx.append(r)
                self.joint_idx.append(i)
        self.role_idx, self.joint_idx = np.array(self.role_idx), np.array(self.joint_idx)

    def targets(self, action) -> np.ndarray:
        a = np.asarray(action, dtype=np.float64).reshape(-1)
        if a.size != self.n_action:
            raise ContractMismatch(f"action has {a.size} values, the role interface wants {self.n_action}")
        q = self.default.copy()
        j = self.joint_idx
        q[j] = np.clip(self.default[j] + a[self.role_idx] * self.scale[j], self.lo[j], self.hi[j])
        return q


# ---------------------------------------------------------------- the brain (R10/R13/R14)


def sha256(path: pathlib.Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def sidecar_problems(policy: pathlib.Path, contract: dict) -> tuple[list[str], dict]:
    """Empty list = this contract may drive this brain. A foreign brain (R13) needs the interface hash only."""
    sc_path = policy.with_suffix(".json")
    if not sc_path.is_file():
        return [f"{policy.name} has no sidecar {sc_path.name} (R10)"], {}
    sc = json.loads(sc_path.read_text(encoding="utf-8"))
    foreign = bool(sc.get("creature")) and sc["creature"] != contract["creature"]
    keys = ("interface_sha256",) if foreign else ("interface_sha256", "morphology_sha256", "physics_sha256")
    problems = [
        f"sidecar {k} {str(sc.get(k))[:16]} != contract {contract['hashes'][k][:16]}"
        for k in keys
        if sc.get(k) != contract["hashes"][k]
    ]
    if sc.get("policy_sha256") != sha256(policy):
        problems.append("sidecar policy_sha256 does not match the onnx")
    for k, want in (("n_obs", contract["observation"]["n_obs"]), ("n_action", contract["action"]["n_action"])):
        if int(sc.get(k, -1)) != int(want):
            problems.append(f"sidecar {k} {sc.get(k)} != contract {want}")
    return problems, sc


class Brain:
    """onnxruntime on CPU, refused unless its sidecar matches the contract (R14)."""

    def __init__(self, policy: pathlib.Path, contract: dict):
        import onnxruntime as ort

        problems, sc = sidecar_problems(policy, contract)
        if problems:
            raise ContractMismatch("policy incompatible: " + "; ".join(problems))
        self.sess = ort.InferenceSession(str(policy), providers=["CPUExecutionProvider"])
        inp, out = self.sess.get_inputs()[0], self.sess.get_outputs()[0]
        self.input_name = inp.name
        io = (int(inp.shape[-1]), int(out.shape[-1]))
        want = (int(contract["observation"]["n_obs"]), int(contract["action"]["n_action"]))
        if io != want:
            raise ContractMismatch(f"policy io {io[0]}->{io[1]} is not the role interface {want[0]}->{want[1]}")
        self.sidecar = sc
        self.trained_for = sc.get("creature")
        self.foreign = bool(self.trained_for) and self.trained_for != contract["creature"]
        self.gait_period_s = float(sc.get("gait_period_s") or 0.8)

    def act(self, obs) -> np.ndarray:
        x = np.asarray(obs, dtype=np.float32).reshape(1, -1)
        return np.asarray(self.sess.run(None, {self.input_name: x})[0], dtype=np.float32).reshape(-1)


# ---------------------------------------------------------------- host scene


def guest_arena(tmp: pathlib.Path) -> tuple[pathlib.Path, dict]:
    """This app's track minus everything that belongs to its athletes, its <option> and its keyframe."""
    root = ET.parse(ARENA).getroot()
    world = root.find("worldbody")
    removed_bodies = [b.get("name") for b in world.findall("body") if re.match(r"L\d+_", b.get("name", ""))]
    for b in list(world.findall("body")):
        if b.get("name") in removed_bodies:
            world.remove(b)
    kept_bodies = {b.get("name") for b in world.iter("body")}
    kept_joints = {j.get("name") for j in world.iter("joint")} | {j.get("name") for j in world.iter("freejoint")}
    stripped = {"athletes": removed_bodies, "contact": 0, "actuator": 0, "other": []}
    for section in list(root):
        if section.tag in ("option", "keyframe", "compiler"):
            root.remove(section)
            stripped["other"].append(section.tag)
        elif section.tag == "contact":
            for e in list(section):
                if {e.get("body1"), e.get("body2")} - kept_bodies - {None}:
                    section.remove(e)
                    stripped["contact"] += 1
        elif section.tag in ("actuator", "sensor", "tendon", "equality"):
            for e in list(section):
                refs = {e.get(k) for k in ("joint", "joint1", "joint2", "body", "body1", "body2")} - {None}
                if refs - kept_joints - kept_bodies:
                    section.remove(e)
                    if section.tag == "actuator":
                        stripped["actuator"] += 1
                    else:
                        stripped["other"].append(f"{section.tag}/{e.tag}")
        if section.tag in ("contact", "actuator", "sensor", "tendon", "equality") and len(section) == 0:
            root.remove(section)
    for g in world.findall("geom"):
        if g.get("name") == "ground":
            g.set("name", "floor")
    out = tmp / "track_guest.xml"
    ET.ElementTree(root).write(out, encoding="unicode")
    return out, stripped


def host_xml(contract: dict, arena: pathlib.Path, creature: pathlib.Path, key: str) -> str:
    o = contract["physics"]["option"]
    return f"""<mujoco model="track_with_{CREATURE}">
  <compiler angle="radian" autolimits="true"/>
  <include file="{arena.as_posix()}"/>
  <include file="{creature.as_posix()}"/>
  <option timestep="{o["timestep"]:g}" integrator="{INTEGRATORS[int(o["integrator"])]}" cone="{CONES[int(o["cone"])]}"
    solver="{SOLVERS[int(o["solver"])]}" jacobian="{JACOBIANS[int(o["jacobian"])]}" iterations="{int(o["iterations"])}"
    ls_iterations="{int(o["ls_iterations"])}" impratio="{o["impratio"]:g}" tolerance="{o["tolerance"]:g}"
    gravity="{" ".join(f"{g:g}" for g in o["gravity"])}"/>
{key}</mujoco>
"""


def r1_home(contract: dict) -> list[float]:
    """The creature's qpos at its contract defaults, spawned at SPAWN_XY on the floor."""
    joints = {j["name"]: j for j in contract["morphology"]["joints"]}
    root_z = float(contract["morphology"]["bodies"][contract["morphology"]["root_body"]]["pos"][2])
    free = [SPAWN_XY[0], SPAWN_XY[1], root_z, 1.0, 0.0, 0.0, 0.0]
    out = []
    for n in contract["morphology"]["qpos_names"]:
        m = re.fullmatch(r".+\[(\d)\]", n)
        out.append(free[int(m.group(1))] if m else float(joints[n].get("default") or 0.0))
    return out


def build_model(contract: dict) -> tuple[mujoco.MjModel, dict]:
    with tempfile.TemporaryDirectory() as td:
        tmp = pathlib.Path(td)
        arena, stripped = guest_arena(tmp)
        creature = CREATURE_DIR / "creature.xml"
        xml = tmp / "host.xml"
        xml.write_text(host_xml(contract, arena, creature, ""), encoding="utf-8")
        m0 = mujoco.MjModel.from_xml_path(str(xml))
        # keyframe: the props at their own qpos0, the R1 at its contract defaults
        fj = mujoco.mj_name2id(m0, mujoco.mjtObj.mjOBJ_JOINT, contract["morphology"]["qpos_names"][0][:-3])
        qpos = np.array(m0.qpos0, dtype=np.float64)
        home = r1_home(contract)
        qpos[m0.jnt_qposadr[fj] : m0.jnt_qposadr[fj] + len(home)] = home
        key = f'  <keyframe><key name="home" qpos="{" ".join(f"{v:.9g}" for v in qpos)}"/></keyframe>\n'
        xml.write_text(host_xml(contract, arena, creature, key), encoding="utf-8")
        m = mujoco.MjModel.from_xml_path(str(xml))
    return m, stripped


def assert_physics(m: mujoco.MjModel, contract: dict) -> None:
    """R15: the contract's solver settings and body masses survived the include."""
    o = contract["physics"]["option"]
    got = {
        "timestep": m.opt.timestep,
        "integrator": m.opt.integrator,
        "cone": m.opt.cone,
        "solver": m.opt.solver,
        "jacobian": m.opt.jacobian,
        "iterations": m.opt.iterations,
        "ls_iterations": m.opt.ls_iterations,
        "impratio": m.opt.impratio,
        "tolerance": m.opt.tolerance,
    }
    for k, v in got.items():
        if abs(float(v) - float(o[k])) > 1e-12:
            raise SystemExit(f"R15: model {k} = {v}, contract says {o[k]}")
    if list(m.opt.gravity) != list(o["gravity"]):
        raise SystemExit(f"R15: model gravity {list(m.opt.gravity)}, contract says {o['gravity']}")
    phys = contract["physics"]
    if abs(phys["timestep"] * phys["decimation"] - phys["control_dt"]) > 1e-12:
        raise SystemExit("R19: timestep x decimation != control_dt")
    for name, b in contract["morphology"]["bodies"].items():
        bid = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_BODY, name)
        if bid < 0 or abs(float(m.body_mass[bid]) - float(b["mass"])) > 1e-6:
            raise SystemExit(f"R15: body {name} mass {m.body_mass[bid] if bid >= 0 else None} != contract {b['mass']}")


# ---------------------------------------------------------------- run, replay, verify


def host_report(m: mujoco.MjModel, stripped: dict, c: dict) -> dict:
    floor = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "floor")
    return {
        "scene": "Training/assets/scene_track8.xml (athletes, their contact excludes/actuators/keyframe, <option> "
        "stripped; ground named floor) + UNITE unitree_r1_a5 creature",
        "stripped_from_arena": {
            "athlete_bodies": len(stripped["athletes"]),
            "contact_excludes": stripped["contact"],
            "actuators": stripped["actuator"],
            "sections": stripped["other"],
        },
        "physics_asserted_R15": True,
        "contract": {
            "source": "UNITE working tree (read in place)",
            "morphology_sha256_16": c["hashes"]["morphology_sha256"][:16],
            "physics_sha256_16": c["hashes"]["physics_sha256"][:16],
            "interface_sha256_16": c["hashes"]["interface_sha256"][:16],
            "mujoco": c["physics"]["mujoco"],
        },
        "mujoco": mujoco.__version__,
        "robot_mass_kg": round(float(m.body_subtreemass[mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_BODY, "pelvis")]), 3),
        "floor": {"friction": [float(x) for x in m.geom_friction[floor]], "condim": int(m.geom_condim[floor])},
    }


def run(policy: pathlib.Path, seconds: float, c: dict, m: mujoco.MjModel) -> dict:
    nn = Brain(policy, c)  # R14: refuses before anything moves
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, 0)
    mujoco.mj_forward(m, d)
    names = [j["name"] for j in c["morphology"]["joints"]]
    obs_b, act_m = RoleObs(c, names), RoleActionMap(c, names)
    jid = [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, n) for n in names]
    qadr, vadr = m.jnt_qposadr[jid], m.jnt_dofadr[jid]
    fj = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, c["morphology"]["qpos_names"][0][:-3])
    rq, rv = int(m.jnt_qposadr[fj]), int(m.jnt_dofadr[fj])
    act_ids = [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_ACTUATOR, j["actuator"]) for j in c["morphology"]["joints"]]
    dec, dt = int(c["physics"]["decimation"]), float(c["physics"]["control_dt"])
    home_z = float(d.qpos[rq + 2])
    xy0 = d.qpos[rq : rq + 2].copy()
    prev = np.zeros(act_m.n_action, np.float32)
    cmd = (0.0, 0.0, 0.0)
    falls, fallen, worst_tilt = 0, False, 0.0
    every = int(round(PUSH_EVERY_S / dt))
    for k in range(int(round(seconds / dt))):
        if k > 0 and k % every == 0:
            dv = PUSHES[(k // every - 1) % len(PUSHES)]
            d.qvel[rv] += dv[0]
            d.qvel[rv + 1] += dv[1]
        state = RoleState.from_mjdata(d, qadr, vadr, rq, rv)
        a = nn.act(obs_b.build(state, prev, cmd, k * dt / nn.gait_period_s))
        d.ctrl[act_ids] = act_m.targets(a)
        for _ in range(dec):
            mujoco.mj_step(m, d)
        prev = a  # raw policy output, not clipped (slot rule)
        g = projected_gravity(d.qpos[rq + 3 : rq + 7])
        worst_tilt = max(worst_tilt, float(np.degrees(np.arccos(np.clip(-g[2], -1.0, 1.0)))))
        down = d.qpos[rq + 2] < 0.55 * home_z or abs(g[2]) < 0.3
        falls += int(down and not fallen)
        fallen = bool(down)
    return {
        "trained_for": nn.trained_for,
        "foreign": nn.foreign,
        "seconds": seconds,
        "pushes_mps": [list(p) for p in PUSHES],
        "falls": falls,
        "standing_at_end": not fallen,
        "height_start_end": [round(home_z, 3), round(float(d.qpos[rq + 2]), 3)],
        "worst_tilt_deg": round(worst_tilt, 2),
        "drift_m": round(float(np.linalg.norm(d.qpos[rq : rq + 2] - xy0)), 3),
    }


def replay(policy: pathlib.Path, trace: pathlib.Path, c: dict) -> dict:
    """Same recorded sensor stream -> same 131 floats -> same 28 actions, in this app's code.
    A refused brain (R14) is never run: then only the observation half is compared."""
    try:
        nn: Brain | None = Brain(policy, c)
        refused = None
    except ContractMismatch as exc:
        nn, refused = None, str(exc)
    sc_path = policy.with_suffix(".json")
    sc = json.loads(sc_path.read_text(encoding="utf-8")) if sc_path.is_file() else {}
    period = nn.gait_period_s if nn else float(sc.get("gait_period_s") or 0.8)
    z = np.load(trace)
    names = [str(n) for n in z["joint_names"]]
    b = RoleObs(c, names)
    obs_err, act_err = 0.0, (0.0 if nn else None)
    for i in range(z["obs"].shape[0]):
        s = RoleState(q=z["q"][i], dq=z["dq"][i], imu_quat=z["quat"][i], gyro=z["gyro"][i])
        obs = b.build(s, z["prev"][i], (0.0, 0.0, 0.0), float(z["t"][i]) / period)
        obs_err = max(obs_err, float(np.abs(obs - z["obs"][i]).max()))
        if nn:
            act_err = max(act_err, float(np.abs(nn.act(obs) - z["act"][i]).max()))
    out = {
        "trace": str(trace),
        "replayed_steps": int(z["obs"].shape[0]),
        "max_obs_diff": obs_err,
        "obs_identical_to_1e-5": bool(obs_err <= 1e-5),
        "max_action_diff": act_err,
    }
    if nn:
        out["identical_to_1e-5"] = bool(obs_err <= 1e-5 and act_err <= 1e-5)
    else:
        out["actions_not_compared"] = f"brain refused (R14), not run: {refused}"
    return out


def golden_max_diff(contract: dict | None = None) -> float:
    """Reproduce the creature's golden_role_obs.npz; returns the worst absolute deviation."""
    c = contract or load_contract()
    z = np.load(CREATURE_DIR / "golden_role_obs.npz")
    if str(z["interface_sha256_16"][0]) != c["hashes"]["interface_sha256_16"]:
        raise ContractMismatch("golden was written against another interface")
    names = [j["name"] for j in c["morphology"]["joints"]]
    b = RoleObs(c, names)
    worst = 0.0
    for i in range(z["obs"].shape[0]):
        pos, vel = json.loads(str(z["joint_pos_json"][i])), json.loads(str(z["joint_vel_json"][i]))
        s = RoleState(
            q=np.array([pos[n] for n in names]),
            dq=np.array([vel[n] for n in names]),
            imu_quat=np.asarray(z["pelvis_quat"][i], dtype=np.float64),
            gyro=np.asarray(z["pelvis_angvel"][i], dtype=np.float64),
        )
        got = b.build(s, z["prev_action"][i], z["command"][i], float(z["gait_phase"][i]))
        worst = max(worst, float(np.abs(got - z["obs"][i]).max()))
    return worst


def verify_portable(policy: pathlib.Path) -> dict:
    r = subprocess.run(
        [sys.executable, str(VERIFY), str(policy), "--creature", CREATURE, "--verify-sidecar", "--require-portable"],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return {"exit": r.returncode, "output": (r.stdout + r.stderr).strip().splitlines()[-6:]}


def main() -> int:
    ap = argparse.ArgumentParser(description="Drive the UNITE R1 in this app's stadium with an unchanged brain")
    ap.add_argument("--policy", required=True, type=pathlib.Path)
    ap.add_argument("--seconds", type=float, default=30.0)
    ap.add_argument("--replay", type=pathlib.Path, help="trace.npz recorded by another app")
    ap.add_argument("--json", type=pathlib.Path)
    a = ap.parse_args()
    c = load_contract()
    m, stripped = build_model(c)
    assert_physics(m, c)
    res: dict = {
        "app": "PoOlympic",
        "runtime": "Training/poolympic/r1_guest.py (RoleObs, RoleActionMap, Brain) + mujoco + onnxruntime CPU",
        "policy": str(a.policy),
        "policy_sha256": sha256(a.policy),
        **host_report(m, stripped, c),
    }
    try:
        res.update(run(a.policy, a.seconds, c, m))
    except ContractMismatch as exc:
        _, sc = sidecar_problems(a.policy, c)
        res["refused"] = f"REFUSED (R14): {exc}"
        res["hashes"] = {
            k: {"sidecar": sc.get(k), "contract": c["hashes"][k]}
            for k in ("interface_sha256", "morphology_sha256", "physics_sha256")
        }
        res["trained_for"] = sc.get("creature")
        res["foreign"] = bool(sc.get("creature")) and sc["creature"] != c["creature"]
    if a.replay:
        res["replay"] = replay(a.policy, a.replay, c)
    res["golden_max_diff"] = golden_max_diff(c)
    res["golden_identical_to_1e-5"] = res["golden_max_diff"] <= 1e-5
    res["verify_portable"] = verify_portable(a.policy)
    print(json.dumps(res, indent=2))
    if a.json:
        a.json.parent.mkdir(parents=True, exist_ok=True)
        a.json.write_text(json.dumps(res, indent=2) + "\n", encoding="utf-8")
    if "refused" in res:
        return 1
    return 0 if res["falls"] == 0 and res.get("replay", {}).get("identical_to_1e-5", True) else 1


if __name__ == "__main__":
    raise SystemExit(main())
