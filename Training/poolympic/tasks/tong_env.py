"""TONG athlete environments (2026-12-06) — KIM's chain (kim_env.py: GRANDMA's recipes, Froude-scaled, on the process
body) on the TONG body (poolympic/bodies.py: toddler, 1.13 m, 20 kg, λ = 0.616, 85 % of the size-scaled torque, full
self-collision, top speed 2.5 m/s). His personality, "wobbly but determined toddler" (Claude's pick; user: "train
RIGGEDUNREAL_Tong.fbx as a new agent to the roster"), is the body itself (big forward-leaning trunk on short legs)
plus two light style terms:
  * toddler steps: short and quick (swing time rewarded only up to 0.40 s x √λ; KIM 0.45, MATT 0.6),
  * a wide base: feet kept at his default stance width (hip_abd 6°: wider than his 0.13 m hip spacing).

Use with POOLYMPIC_BODY=tong (grandma_env then binds its scaling to his body).
"""

from __future__ import annotations

import mujoco
from mjlab.envs import ManagerBasedRlEnvCfg
from mjlab.managers.reward_manager import RewardTermCfg

from . import grandma_env as GE
from . import kim_env as KE
from . import mdp

TODDLER_STEP_MAX_AIR = 0.40  # s (MATT units): swing time that still earns the air-time reward
WIDE_BASE_WEIGHT = 0.3  # GRANDMA's steady_stance is 0.5; lighter here: a style term, not a task


def _default_stance_width() -> float:
    """Lateral distance between the two foot boxes at the 'default' keyframe (his wide toddler stance)."""
    m = mujoco.MjModel.from_xml_path(str(GE.G.scene_xml))
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
    mujoco.mj_forward(m, d)
    return float(d.geom_xpos[m.geom("foot_l_geom0").id][1] - d.geom_xpos[m.geom("foot_r_geom0").id][1])


STANCE_WIDTH = _default_stance_width() if GE.G.name == "tong" else 0.0


def _toddler(cfg: ManagerBasedRlEnvCfg) -> ManagerBasedRlEnvCfg:
    rw = cfg.rewards
    rw.pop("careful_steps", None)
    if "air_time" in rw:
        rw["air_time"].params["threshold_max"] = TODDLER_STEP_MAX_AIR * GE.TS
    rw["wide_base"] = RewardTermCfg(
        func=mdp.feet_width, weight=WIDE_BASE_WEIGHT, params={"target": STANCE_WIDTH, "std": 0.06 * GE.LAM}
    )
    return cfg


def _wrap(fn):
    def make(play: bool = False) -> ManagerBasedRlEnvCfg:
        return _toddler(fn(play=play))

    make.__doc__ = f"TONG: {fn.__name__} with the toddler style (short quick steps, wide base)."
    return make


# Rung 0 = KIM's tightened Rung 0 (k0_v2: the stay-near-the-start reward that fixed her recovery steps) from the start
tong_rung0_env_cfg = _wrap(KE.kim_rung0_tight_env_cfg)
tong_rung1_env_cfg = _wrap(GE.grandma_rung1_env_cfg)
# Rung 2 = the chain that took KIM to 10/10 in one night: base -> bands -> bands2 (fast side-step band)
tong_rung2_base_env_cfg = _wrap(GE.grandma_rung2_base_env_cfg)
tong_rung2_bands_env_cfg = _wrap(GE.grandma_rung2_bands_env_cfg)
tong_rung2_bands2_env_cfg = _wrap(KE.kim_rung2_bands2_env_cfg)
