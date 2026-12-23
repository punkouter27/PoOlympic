"""GRANDPA athlete environments (2026-12-22) — KIM/TONG chain (kim_env.py / grandma_env.py, Froude-scaled)
on the GRANDPA body (poolympic/bodies.py: 1.70 m elder, 74 kg, lambda = 0.925, 75 % size-scaled torque,
full PD stiffness, full self-collision, slightly stooped soft-kneed stance, top speed 3.0 m/s).

Style: "steady elder" — gentle stoop (8 deg, matching default abdomen_flex), hip-width planted base, and
slightly shorter, smoother swing phase than MATT.

Use with POOLYMPIC_BODY=grandpa (grandma_env binds its scaling to his body).
"""

from __future__ import annotations

import mujoco
from mjlab.envs import ManagerBasedRlEnvCfg
from mjlab.envs import mdp as envs_mdp
from mjlab.managers import EventTermCfg, RewardTermCfg, TerminationTermCfg

from . import grandma_env as GE
from . import kim_env as KE
from . import mdp
from .matt_env import add_crowd_bumps, add_slope
from .sumo_env import sumo_arm_push, sumo_crouch_height, sumo_ring_out, sumo_wide_stance

ELDER_STOOP_DEG = 8.0
ELDER_STEP_MAX_AIR = 0.48  # s (MATT units): measured stride cadence
STEADY_BASE_WEIGHT = 0.4


def _default_stance_width() -> float:
    m = mujoco.MjModel.from_xml_path(str(GE.G.scene_xml))
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
    mujoco.mj_forward(m, d)
    return float(d.geom_xpos[m.geom("foot_l_geom0").id][1] - d.geom_xpos[m.geom("foot_r_geom0").id][1])


STANCE_WIDTH = _default_stance_width() if GE.G.name == "grandpa" else 0.0


def _elder(cfg: ManagerBasedRlEnvCfg) -> ManagerBasedRlEnvCfg:
    rw = cfg.rewards
    rw.pop("careful_steps", None)
    rw.pop("upright", None)
    rw["stoop"] = RewardTermCfg(
        func=mdp.torso_pitch_tracking, weight=0.8, params={"target_deg": ELDER_STOOP_DEG, "std_deg": 10.0}
    )
    if "air_time" in rw:
        rw["air_time"].params["threshold_max"] = ELDER_STEP_MAX_AIR * GE.TS
    rw["steady_base"] = RewardTermCfg(
        func=mdp.feet_width, weight=STEADY_BASE_WEIGHT, params={"target": STANCE_WIDTH, "std": 0.06 * GE.LAM}
    )
    return cfg


def _wrap(fn):
    def make(play: bool = False) -> ManagerBasedRlEnvCfg:
        return _elder(fn(play=play))

    make.__doc__ = f"GRANDPA: {fn.__name__} with the steady-elder style (8 deg stoop, planted base)."
    return make


grandpa_rung0_env_cfg = _wrap(KE.kim_rung0_tight_env_cfg)
grandpa_rung1_env_cfg = _wrap(GE.grandma_rung1_env_cfg)
grandpa_rung2_base_env_cfg = _wrap(GE.grandma_rung2_base_env_cfg)
grandpa_rung2_bands_env_cfg = _wrap(GE.grandma_rung2_bands_env_cfg)
grandpa_rung2_bands2_env_cfg = _wrap(KE.kim_rung2_bands2_env_cfg)


def grandpa_rung0_anchor_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """Tightened Rung 0 keeping pelvis and feet anchored inside the pedestal box after shoves."""
    cfg = grandpa_rung0_env_cfg(play=play)
    cfg.rewards["near_origin"].weight = 4.0
    cfg.rewards["feet_centred"] = RewardTermCfg(func=mdp.feet_centred, weight=1.5, params={"std": 0.3 * GE.LAM})
    return cfg


def grandpa_rung2_turn2_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """Bands2 + Event 12 spin-in-place share + running-turn band + extra yaw weight."""
    cfg = grandpa_rung2_bands2_env_cfg(play=play)
    ws, ss = GE.WS, GE.SS
    cmd = cfg.commands["athlete"]
    cmd = mdp.with_spin(cmd, 0.20, spin_wz=(2.0 * ws, 2.6 * ws), spin_v=0.1 * ss)
    cmd.bands = tuple(cmd.bands) + ((0.20, (0.4 * ss, 1.2 * ss), (0.0, 0.0), 2.6 * ws),)
    cfg.commands["athlete"] = cmd
    cfg.rewards["track_ang"].weight = 3.0
    return cfg


def grandpa_rung2_flight_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """Aerial-phase sprint / jump fine-tune on top of GRANDPA's Bands2 base (Events 13 & 21)."""
    cfg = grandpa_rung2_bands2_env_cfg(play=play)
    ss, ws, ts = GE.SS, GE.WS, GE.TS
    cfg.commands["athlete"].bands = (
        (0.50, (2.5 * ss, GE.GRANDMA_VX_TOP * ss), (0.0, 0.0), 0.6 * ws),
        (0.10, (-0.5 * ss, 0.5 * ss), (0.7 * ss, 1.1 * ss), 0.0),
    )
    cfg.rewards["flight"] = RewardTermCfg(
        func=mdp.flight_phase, weight=0.5, params={"command_name": "athlete", "speed_threshold": 2.2 * ss}
    )
    cfg.rewards["flight_landing"] = RewardTermCfg(
        func=mdp.flight_landing,
        weight=4.0,
        params={"command_name": "athlete", "speed_threshold": 2.2 * ss, "min_s": 0.04 * ts, "cap_s": 0.12 * ts},
    )
    return cfg


def grandpa_slope15_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """Rung 4 15-degree Alpine Ramp climb policy (climb-focused commands without flat-ground sprint bands)."""
    cfg = grandpa_rung2_turn2_env_cfg(play=play)
    cmd = cfg.commands["athlete"]
    cmd.bands = ()
    cmd.rel_standing_envs = 0.02
    cfg.rewards["track_lin"].weight = 4.0
    cfg.rewards["track_ang"].weight = 1.0
    if "track_ang_coarse" in cfg.rewards:
        cfg.rewards["track_ang_coarse"].weight = 0.5
    cfg = add_slope(cfg, 15, climb=True, top=0.3)
    cfg.scene.num_envs = 4096 if not play else cfg.scene.num_envs
    return cfg


def grandpa_sumo_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """Event 12 Sumo Ring-Out policy (contract-v3 84-dim obs, warm-startable from grandpa_rung2)."""
    cfg = grandpa_rung2_turn2_env_cfg(play=play)
    ss, ws, lam = GE.SS, GE.WS, GE.LAM
    cmd = cfg.commands["athlete"]
    cmd.ranges = mdp.AthleteCommandCfg.Ranges(
        lin_vel_x=(-1.2 * ss, 2.0 * ss),
        lin_vel_y=(-1.1 * ss, 1.1 * ss),
        ang_vel_z=(-2.6 * ws, 2.6 * ws),
        heading=None,
    )
    cmd.max_lateral_accel = 3.5 * ss
    cmd.rel_standing_envs = 0.20
    cmd.sprint_fraction = 0.0
    cmd.crab_fraction = 0.0
    cmd.bands = ()
    if cfg.curriculum:
        cfg.curriculum.pop("command_vel", None)

    rw = cfg.rewards
    rw.pop("base_height", None)
    rw.pop("height", None)
    rw["sumo_crouch_height"] = RewardTermCfg(
        func=sumo_crouch_height, weight=2.5, params={"target": 0.78 * lam, "std": 0.10 * lam}
    )
    rw["sumo_wide_stance"] = RewardTermCfg(
        func=sumo_wide_stance, weight=1.5, params={"target_width": 0.44 * lam, "std": 0.12 * lam}
    )
    rw["sumo_arm_push"] = RewardTermCfg(
        func=sumo_arm_push, weight=1.2, params={"min_vx": 0.3 * ss, "reach_target": 0.18 * lam, "std": 0.14 * lam}
    )
    cfg.terminations["sumo_ring_out"] = TerminationTermCfg(func=sumo_ring_out, params={"radius": 3.10})

    if not play:
        cfg.scene.num_envs = 4096
        cfg.events["push_robot"] = EventTermCfg(
            func=envs_mdp.push_by_setting_velocity,
            mode="interval",
            interval_range_s=(2.0, 3.5),
            params={"velocity_range": {"x": (-1.0 * ss, 1.0 * ss), "y": (-1.0 * ss, 1.0 * ss)}},
        )
        add_crowd_bumps(cfg, mass_scale=GE.G.mass_scale, force=420.0, cooldown_s=(0.8, 2.2), play=False)
    return cfg
