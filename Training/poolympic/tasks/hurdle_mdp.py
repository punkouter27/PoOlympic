"""Hurdle tasks (2026-12-11, Event 20 Low Hurdle Dash): an endless hurdle track on the flat training plane.

Every env holds N_HURDLES mocap hurdles (assets/hurdle.xml). HurdleCourse (a command term, listed BEFORE the athlete
command) places them ahead of the athlete on reset, moves a hurdle to the front once the athlete is HURDLE_PASS past
it ("cleared"), steers the athlete's yaw-rate command with the race lane-keeping law (contract.steer_yaw_rate: the
heats steer with it, so hurdles are met square-on as in the event) and outputs the contract v6 next-hurdle block
(contract.hurdle_obs: distance, top height). Hurdle tops follow a per-env level: +level_up per hurdle cleared,
-level_down per fall (the level settles where ~level_down / level_up hurdles are cleared per fall: 10 = ~90 %). mh_v2 raised
it once per clean 20 s episode: 0.06 -> 0.07 m in 60 iterations, ~500 iterations to the event's 0.30 m.
"""

from __future__ import annotations

import math
from dataclasses import dataclass

import mujoco
import torch
from mjlab.entity import EntityCfg
from mjlab.managers.command_manager import CommandTerm, CommandTermCfg
from mjlab.sensor import ContactMatch, ContactSensorCfg

from .. import contract as C

HURDLE_XML = C.ROOT / "assets" / "hurdle.xml"
HURDLE_HALF_H = 0.25  # hurdle.xml box half-height: top = mocap z + HURDLE_HALF_H
N_HURDLES = 2
HURDLE_NAMES = tuple(f"hurdle{i}" for i in range(N_HURDLES))
HURDLE_PASS = 1.0  # m behind the pelvis: the hurdle counts as cleared and moves to the front
EVENT_TOP = 0.30  # Event 20's hurdles (scene_hurdles8_roster.xml hurdle_XX: 0.30 m tall)


def hurdle_entity_cfg(i: int) -> EntityCfg:
    return EntityCfg(
        spec_fn=lambda: mujoco.MjSpec.from_file(str(HURDLE_XML)),
        init_state=EntityCfg.InitialStateCfg(pos=(-20.0 - 2.0 * i, 0.0, -1.0)),
    )


def hurdle_contact_sensors() -> tuple[ContactSensorCfg, ...]:
    """One per hurdle: any part of the athlete (pelvis subtree) touching it."""
    return tuple(
        ContactSensorCfg(
            name=f"{n}_contact",
            primary=ContactMatch(mode="subtree", pattern="pelvis", entity="robot"),
            secondary=ContactMatch(mode="body", pattern="hurdle", entity=n),
            fields=("found",),
            reduce="none",
            num_slots=1,
        )
        for n in HURDLE_NAMES
    )


class HurdleCourse(CommandTerm):
    cfg: "HurdleCourseCfg"

    def __init__(self, cfg: "HurdleCourseCfg", env):
        super().__init__(cfg, env)
        n, dev = self.num_envs, self.device
        self.robot = env.scene[cfg.entity_name]
        self.hurdles = [env.scene[h] for h in cfg.hurdle_names]
        k = len(self.hurdles)
        self.hx = torch.full((n, k), -100.0, device=dev)
        self.top = torch.zeros(n, k, device=dev)
        self.lane_y = torch.zeros(n, device=dev)
        start = cfg.level_start if cfg.level_init is None else cfg.level_init
        self.level = torch.full((n,), start, device=dev)
        self.pending = torch.ones(n, dtype=torch.bool, device=dev)
        self.cleared = torch.zeros(n, device=dev)  # this episode
        self.cleared_now = torch.zeros(n, device=dev)  # this tick
        self.block = torch.zeros(n, C.OBSTACLE_DIM, device=dev)
        self.block[:, 0] = C.HURDLE_RANGE
        self.metrics["level"] = torch.zeros(n, device=dev)
        self.metrics["cleared"] = torch.zeros(n, device=dev)

    @property
    def command(self) -> torch.Tensor:
        return self.block

    def _u(self, shape, lo_hi) -> torch.Tensor:
        return torch.empty(shape, device=self.device).uniform_(*lo_hi)

    def _tops(self, level: torch.Tensor) -> torch.Tensor:
        return level * self._u(level.shape, self.cfg.top_fraction)

    def _resample_command(self, env_ids: torch.Tensor) -> None:
        # reset path (resampling_time_range is effectively infinite): adapt the level, re-place on the next update
        term = getattr(self._env, "termination_manager", None)
        buf = getattr(term, "_terminated_buf", None) if term is not None else None
        fell = buf[env_ids] if buf is not None else torch.zeros(len(env_ids), dtype=torch.bool, device=self.device)
        lvl = self.level[env_ids] - self.cfg.level_down * fell.float()
        self.level[env_ids] = lvl.clamp(self.cfg.level_start, self.cfg.level_max)
        self.cleared[env_ids] = 0.0
        self.pending[env_ids] = True

    def _update_command(self, env_ids: torch.Tensor | None) -> None:
        del env_ids  # a pure function of the state + the course; every env is refreshed
        cfg, n = self.cfg, self.num_envs
        pos = self.robot.data.root_link_pos_w
        px, py = pos[:, 0], pos[:, 1]
        k = self.hx.shape[1]
        # fresh course after a reset: first hurdle first_at ahead, the rest spacing apart
        p = self.pending
        first = px + self._u((n,), cfg.first_at)
        fresh = [first]
        for _ in range(k - 1):
            fresh.append(fresh[-1] + self._u((n,), cfg.spacing))
        self.hx = torch.where(p[:, None], torch.stack(fresh, 1), self.hx)
        self.top = torch.where(p[:, None], self._tops(self.level[:, None].expand(n, k).contiguous()), self.top)
        self.lane_y = torch.where(p, py, self.lane_y)
        self.pending = torch.zeros_like(p)
        # leapfrog: a hurdle HURDLE_PASS behind the pelvis is cleared and goes to the front
        self.cleared_now = torch.zeros(n, device=self.device)
        for i in range(k):
            behind = self.hx[:, i] < px - HURDLE_PASS
            front = torch.maximum(self.hx.max(1).values, px + cfg.first_at[0])
            self.hx[:, i] = torch.where(behind, front + self._u((n,), cfg.spacing), self.hx[:, i])
            self.top[:, i] = torch.where(behind, self._tops(self.level), self.top[:, i])
            self.cleared_now += behind.float()
        self.cleared += self.cleared_now
        self.level = (self.level + self.cfg.level_up * self.cleared_now).clamp(max=self.cfg.level_max)
        # mocap poses (world frame; every world holds only its own hurdles)
        # (written directly: mjlab 1.6 Entity.write_mocap_pose indexes with an int mocap id and fails on the shape;
        # the quaternion stays the identity of the spec)
        mpos = self._env.sim.data.mocap_pos
        for i, ent in enumerate(self.hurdles):
            z = self.top[:, i] - HURDLE_HALF_H
            mpos[:, int(ent.indexing.mocap_id)] = torch.stack([self.hx[:, i], self.lane_y, z], -1)
        # lane keeping = contract.steer_yaw_rate (forward commands only in the hurdle tasks)
        ath = self._env.command_manager.get_term(cfg.athlete_command)
        target = torch.atan(-C.LANE_GAIN * (py - self.lane_y))
        err = torch.remainder(target - self.robot.data.heading_w + math.pi, 2 * math.pi) - math.pi
        ath.vel_command_b[:, 2] = torch.clamp(C.HEADING_GAIN * err, -C.STEER_WZ_LIMIT, C.STEER_WZ_LIMIT)
        # contract.hurdle_obs
        rel = self.hx - px[:, None]
        valid = (rel > -C.HURDLE_BEHIND) & (rel < C.HURDLE_RANGE)
        rel_v = torch.where(valid, rel, torch.full_like(rel, C.HURDLE_RANGE))
        d, idx = rel_v.min(1)
        h = torch.where(valid.any(1), self.top.gather(1, idx[:, None])[:, 0], torch.zeros_like(d))
        self.block = torch.stack([d, h], -1)

    def _update_metrics(self) -> None:
        self.metrics["level"][:] = self.level
        self.metrics["cleared"][:] = self.cleared


@dataclass(kw_only=True)
class HurdleCourseCfg(CommandTermCfg):
    resampling_time_range: tuple[float, float] = (1e9, 1e9)
    entity_name: str = "robot"
    athlete_command: str = "athlete"
    hurdle_names: tuple[str, ...] = HURDLE_NAMES
    first_at: tuple[float, float] = (2.0, 4.5)  # m ahead of the pelvis at reset
    spacing: tuple[float, float] = (2.8, 5.0)  # m between hurdles (the event: 3.8)
    top_fraction: tuple[float, float] = (0.75, 1.0)  # hurdle top = level x U(...)
    level_start: float = 0.06  # also the floor falls can lower the level to
    level_init: float | None = None  # first level (None = level_start): a resumed brain skips the climb it already made
    level_max: float = 0.34  # the event's 0.30 m inside the top band
    level_up: float = 0.003  # per hurdle cleared
    level_down: float = 0.03  # per fall

    def build(self, env):
        return HurdleCourse(self, env)


# ---- observation / rewards ----------------------------------------------------------------------------------
def obs_next_hurdle(env, command_name: str = "hurdles") -> torch.Tensor:
    return env.command_manager.get_command(command_name)


def hurdle_cleared(env, command_name: str = "hurdles") -> torch.Tensor:
    return env.command_manager.get_term(command_name).cleared_now


def hurdle_contact(env) -> torch.Tensor:
    hit = torch.zeros(env.num_envs, dtype=torch.bool, device=env.device)
    for n in HURDLE_NAMES:
        hit = hit | (env.scene[f"{n}_contact"].data.found > 0).reshape(env.num_envs, -1).any(-1)
    return hit.float()


def hurdle_stall(env, command_name: str = "athlete", min_ratio: float = 0.35) -> torch.Tensor:
    """Penalty in [0, 1] when forward body-frame speed falls below min_ratio of commanded vx.
    Eliminates the stand-still local minimum on small/cautious bodies (Tong, Grandma) where static upright/height
    rewards (~85/ep) previously out-paid risking a hurdle fall."""
    cmd_vx = env.command_manager.get_command(command_name)[:, 0].clamp(min=0.2)
    vx = env.scene["robot"].data.root_link_lin_vel_b[:, 0]
    ratio = torch.clamp(vx / (min_ratio * cmd_vx), 0.0, 1.0)
    return 1.0 - ratio
