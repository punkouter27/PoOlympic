"""Stage 2 dedicated Sumo RL task for MATT (warm-started from matt_rung2, exact 84-dim contract-v3 obs).

Teaches genuine sumo ringcraft on top of omnidirectional locomotion:
  - low-CG crouch height (`sumo_crouch_height`)
  - wide lateral foot stance (`sumo_wide_stance`)
  - forward forearm extension for `tsuppari` shoves (`sumo_arm_push`)
  - ring-out boundary termination (`sumo_ring_out`)
  - stronger frequent crowd bumps & velocity gusts simulating 8-way contact
"""

from __future__ import annotations

import torch
from mjlab.envs import ManagerBasedRlEnvCfg
from mjlab.envs import mdp as envs_mdp
from mjlab.managers import EventTermCfg, RewardTermCfg, TerminationTermCfg

from . import mdp
from .matt_env import add_crowd_bumps, matt_rung2_sym5_env_cfg


def _body_pos_w(env, body_name: str) -> torch.Tensor:
    return env.scene["robot"].data.body_link_pos_w[:, mdp._body_id(env, body_name)]


def sumo_crouch_height(env, target: float = 0.78, std: float = 0.10) -> torch.Tensor:
    """Reward keeping the pelvis at a lower-CG sumo crouch height (MATT standing ~0.955 m)."""
    _, qp, _ = mdp._root(env)
    return torch.exp(-(((qp[:, 2] - target) / std) ** 2))


def sumo_wide_stance(env, target_width: float = 0.44, std: float = 0.12) -> torch.Tensor:
    """Reward a wide planted lateral foot separation in the pelvis local Y frame."""
    _, qp, _ = mdp._root(env)
    fl = _body_pos_w(env, "foot_l")
    fr = _body_pos_w(env, "foot_r")
    rel = mdp._quat_rotate_inv(qp[:, 3:7], fl - fr)
    width = rel[:, 1].abs()
    return torch.exp(-(((width - target_width) / std) ** 2))


def sumo_arm_push(env, min_vx: float = 0.3, reach_target: float = 0.18, std: float = 0.14) -> torch.Tensor:
    """When commanded forward (`vx > min_vx`), reward extending both forearms ahead of the pelvis."""
    _, qp, _ = mdp._root(env)
    pelvis_p = qp[:, :3]
    q = qp[:, 3:7]
    fl_x = mdp._quat_rotate_inv(q, _body_pos_w(env, "forearm_l") - pelvis_p)[:, 0]
    fr_x = mdp._quat_rotate_inv(q, _body_pos_w(env, "forearm_r") - pelvis_p)[:, 0]
    # Smooth bonus rising once each forearm pushes forward past reach_target
    push_l = torch.exp(-(torch.relu(reach_target - fl_x) / std) ** 2)
    push_r = torch.exp(-(torch.relu(reach_target - fr_x) / std) ** 2)
    cmd_vx = env.command_manager.get_command("athlete")[:, 0]
    active = (cmd_vx > min_vx).to(fl_x.dtype)
    return active * 0.5 * (push_l + push_r)


def sumo_ring_out(env, radius: float = 3.10) -> torch.Tensor:
    """Terminate when horizontal distance from env origin exceeds the dohyo radius."""
    _, qp, _ = mdp._root(env)
    delta = qp[:, :2] - env.scene.env_origins[:, :2]
    return torch.linalg.norm(delta, dim=-1) > radius


def matt_sumo_env_cfg(play: bool = False) -> ManagerBasedRlEnvCfg:
    """MATT Sumo policy: contract-v3 84-dim obs, warm-startable from matt_rung2 (exports to sumo_matt.onnx)."""
    cfg = matt_rung2_sym5_env_cfg(play=play)
    cmd = cfg.commands["athlete"]
    cmd.ranges = mdp.AthleteCommandCfg.Ranges(
        lin_vel_x=(-1.2, 2.0),
        lin_vel_y=(-1.1, 1.1),
        ang_vel_z=(-2.6, 2.6),
        heading=None,
    )
    cmd.max_lateral_accel = 3.5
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
        func=sumo_crouch_height, weight=2.5, params={"target": 0.78, "std": 0.10}
    )
    rw["sumo_wide_stance"] = RewardTermCfg(
        func=sumo_wide_stance, weight=1.5, params={"target_width": 0.44, "std": 0.12}
    )
    rw["sumo_arm_push"] = RewardTermCfg(
        func=sumo_arm_push, weight=1.2, params={"min_vx": 0.3, "reach_target": 0.18, "std": 0.14}
    )

    cfg.terminations["sumo_ring_out"] = TerminationTermCfg(func=sumo_ring_out, params={"radius": 3.10})

    if not play:
        cfg.scene.num_envs = 4096
        cfg.events["push_robot"] = EventTermCfg(
            func=envs_mdp.push_by_setting_velocity,
            mode="interval",
            interval_range_s=(2.0, 3.5),
            params={"velocity_range": {"x": (-1.0, 1.0), "y": (-1.0, 1.0)}},
        )
        add_crowd_bumps(cfg, mass_scale=1.0, force=420.0, cooldown_s=(0.8, 2.2), play=False)
    return cfg
