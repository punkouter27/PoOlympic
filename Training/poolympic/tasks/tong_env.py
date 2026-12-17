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


def tong_rung0_anchor_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """t0 fine-tune (2026-12-06, from t0_v1 it 500: 0 falls, every shove recovered in <= 0.2 s, but recovery steps end
    0.40-0.61 m from the start against his 0.31 m foot box = 0.5 m x λ; 1/10). KIM's k0_v2 lesson again, harder: the
    stay-near-the-start reward three times as heavy as k0_v2's (1.5 -> 4.5), same kernel. it 1000 was no better (0/10,
    0.31-0.56 m), and near_origin watches the pelvis while the gate measures the feet: the feet themselves are also
    rewarded for staying on their spot (mdp.feet_centred, MATT's pedestal term, kernel 0.3 m x λ)."""
    cfg = tong_rung0_env_cfg(play=play)
    cfg.rewards["near_origin"].weight = 4.5
    cfg.rewards["feet_centred"] = RewardTermCfg(func=mdp.feet_centred, weight=1.5, params={"std": 0.3 * GE.LAM})
    return cfg


def tong_rung0_anchor2_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """Plan B for the foot box (if t0a_v1 does not converge): the anchor recipe + MATT's pedestal termination, the episode
    ends when a foot / toe box centre leaves a 0.40 m square around the start (his feet start 0.11 m either side of it:
    ~ the gate's 0.31 m allowance). Losing the rest of the episode is a far stronger signal than a reward kernel."""
    from mjlab.managers.termination_manager import TerminationTermCfg

    cfg = tong_rung0_anchor_env_cfg(play=play)
    if not play:
        cfg.terminations["off_spot"] = TerminationTermCfg(func=mdp.feet_off_pedestal, params={"half": 0.40})
    return cfg


def tong_rung2_bands2_spin_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """t2_v3 (2026-12-07, from the Bands run t2_v2: at it 400 side-steps, turns and stops pass and only 3 backward
    sprint segments are 0.003-0.02 m/s over the bar, but the turntable fails 10/10 at 2.44 / 2.52 s against 3.0 s x √λ =
    2.36 s: no band asks for a fast spin in place). KIM's Bands2 + the Event 12 spin share (mdp.with_spin): 20 % of the
    resamples spin in place at |wz| 2.0-2.6 x WS (2.55-3.31 rad/s; the gate commands 2.5 x WS), either way, |v| <= 0.1."""
    cfg = tong_rung2_bands2_env_cfg(play=play)
    ws, ss = GE.WS, GE.SS
    cfg.commands["athlete"] = mdp.with_spin(
        cfg.commands["athlete"], 0.20, spin_wz=(2.0 * ws, 2.6 * ws), spin_v=0.1 * ss
    )
    return cfg


def tong_rung2_spinturn_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """t2_v4 (2026-12-07, from t2_v3 it 400: 7/10, 0 falls, turntable 2.08 s both ways). Every yaw miss since t2_v2
    it 1199 is a RUNNING turn (G1 'turn' segments vx 0.6-1.15 m/s with |wz| 1.7-2.5 rad/s: stride yaw error 0.6+ against
    ~0.04-0.1 elsewhere); the spin share trains turns at |v| <= 0.1 only. + a band of hard running turns: 20 % of the
    resamples at vx 0.4-1.2 m/s, |wz| up to 2.6 x WS (the lateral-acceleration cap still applies)."""
    cfg = tong_rung2_bands2_spin_env_cfg(play=play)
    cmd = cfg.commands["athlete"]
    cmd.bands = tuple(cmd.bands) + ((0.20, (0.4, 1.2), (0.0, 0.0), 2.6 * GE.WS),)
    return cfg


def tong_rung0_anchor3_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """t0c (2026-12-07, from t0b_v1 it 200: G1 6/10, 0 falls). The misses are recovery steps that leave the 0.31 m gate
    foot box; Anchor2 ended an episode only past 0.40 m. Tightened to 0.33 m, just outside the gate box."""
    cfg = tong_rung0_anchor2_env_cfg(play=play)
    if "off_spot" in cfg.terminations:
        cfg.terminations["off_spot"].params["half"] = 0.33
    return cfg


def tong_rung2_turn2_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """t2_v5 (2026-12-07, from t2_v4 it 200: G1 8/10, every linear segment passes). The two misses are hard running
    turns (vx 0.9-1.15 m/s, |wz| 1.7-2.5 rad/s, stride yaw error ~0.64); 400 its of the running-turn band alone did not
    move them. + yaw tracking weighted 3 instead of 2 so the turn rate counts as much as the speed."""
    cfg = tong_rung2_spinturn_env_cfg(play=play)
    cfg.rewards["track_ang"].weight = 3.0
    return cfg


def tong_rung2_flight_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """tflight (Events 13 & 21, Steeplechase Jog / Sandpit Long Jump): KIM's kflight_v1 recipe on TONG's Rung 2 base,
    Froude-scaled to his body (vx top 2.5 m/s). Warm start: deployed tong_rung2 (t2_v5 it 200)."""
    cfg = tong_rung2_bands2_env_cfg(play=play)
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
