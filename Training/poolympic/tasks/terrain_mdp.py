"""Contract v7 terrain-scan tasks (2026-12-20; Events 15 Rubble, 16 Platform Drop, 17 Stair Climb, 21 Sandpit).

Every env holds N_BLOCKS mocap slabs (assets/terrain_block.xml). TerrainCourse (a command term listed BEFORE the
athlete command) generates a per-env multi-terrain curriculum on reset (staggered rubble slabs, ascending stairs,
step-up-and-drop bridges, and spaced obstacle blocks), leapfrogs cleared blocks ahead endlessly, steers the athlete's
yaw-rate command with the race lane-keeping law (contract.steer_yaw_rate), and outputs the contract v7 9x3 heading-frame
height scan (27 floats, exact match to contract.terrain_obs and Unity Contract.TerrainObs).
"""

from __future__ import annotations

import math
from dataclasses import dataclass

import mujoco
import torch
from mjlab.entity import EntityCfg
from mjlab.managers.command_manager import CommandTerm, CommandTermCfg

from .. import contract as C

BLOCK_XML = C.ROOT / "assets" / "terrain_block.xml"
BLOCK_HX, BLOCK_HY, BLOCK_HZ = 0.55, 0.90, 0.35  # terrain_block.xml half-sizes
N_BLOCKS = 6
BLOCK_NAMES = tuple(f"tblock{i}" for i in range(N_BLOCKS))
BLOCK_PASS = 0.9  # m behind the pelvis: block counts as cleared and leapfrogs ahead
# Index of the (dx=0.0, dy=0.0) centre cell in TERRAIN_GRID_X x TERRAIN_GRID_Y (row-major)
CENTRE_IDX = C.TERRAIN_GRID_X.index(0.0) * len(C.TERRAIN_GRID_Y) + C.TERRAIN_GRID_Y.index(0.0)


def terrain_block_entity_cfg(i: int) -> EntityCfg:
    return EntityCfg(
        spec_fn=lambda: mujoco.MjSpec.from_file(str(BLOCK_XML)),
        init_state=EntityCfg.InitialStateCfg(pos=(-20.0 - 2.0 * i, 0.0, -1.0)),
    )


class TerrainCourse(CommandTerm):
    cfg: "TerrainCourseCfg"

    def __init__(self, cfg: "TerrainCourseCfg", env):
        super().__init__(cfg, env)
        n, dev = self.num_envs, self.device
        self.robot = env.scene[cfg.entity_name]
        self.blocks = [env.scene[b] for b in cfg.block_names]
        k = len(self.blocks)
        self.bx = torch.full((n, k), -100.0, device=dev)
        self.by = torch.zeros(n, k, device=dev)
        self.top = torch.zeros(n, k, device=dev)
        self.lane_y = torch.zeros(n, device=dev)
        self.mode = torch.zeros(n, dtype=torch.long, device=dev)  # 0=rubble, 1=stairs, 2=drop, 3=blocks
        start = cfg.level_start if cfg.level_init is None else cfg.level_init
        self.level = torch.full((n,), start, device=dev)
        self.pending = torch.ones(n, dtype=torch.bool, device=dev)
        self.cleared = torch.zeros(n, device=dev)
        self.cleared_now = torch.zeros(n, device=dev)
        # Precomputed heading-frame grid offsets (27,)
        gx = torch.tensor(C.TERRAIN_GRID_X, device=dev, dtype=torch.float32)
        gy = torch.tensor(C.TERRAIN_GRID_Y, device=dev, dtype=torch.float32)
        dx, dy = torch.meshgrid(gx, gy, indexing="ij")
        self._dx = dx.reshape(-1)  # (27,)
        self._dy = dy.reshape(-1)  # (27,)
        self.block = torch.zeros(n, C.TERRAIN_DIM, device=dev)
        self.metrics["level"] = torch.zeros(n, device=dev)
        self.metrics["cleared"] = torch.zeros(n, device=dev)

    @property
    def command(self) -> torch.Tensor:
        return self.block

    def _u(self, shape, lo_hi) -> torch.Tensor:
        return torch.empty(shape, device=self.device).uniform_(*lo_hi)

    def _build_course(self, px: torch.Tensor, py: torch.Tensor, level: torch.Tensor, mode: torch.Tensor):
        """Generate (bx, by, top) of shape (n, k) for every env according to its terrain mode."""
        n, k, dev = px.shape[0], self.bx.shape[1], self.device
        idx = torch.arange(k, device=dev, dtype=torch.float32)[None, :]  # (1, k)
        first = px + self._u((n,), self.cfg.first_at)
        step_x = 2.0 * BLOCK_HX  # 1.10 m contiguous step pitch

        # Mode 0: staggered rubble slabs (lateral offset + varied height)
        r_sp = self._u((n, k), (1.5, 2.5))
        r_sp[:, 0] = 0.0
        r_bx = first[:, None] + torch.cumsum(r_sp, dim=1)
        r_by = py[:, None] + self._u((n, k), (-0.55, 0.55))
        r_top = (level[:, None] * self._u((n, k), (0.35, 1.0))).clamp(max=2.0 * BLOCK_HZ - 0.02)

        # Mode 1: ascending stairs (6 contiguous steps rising by step_h each)
        sh = (level * 0.45).clamp(0.03, 0.11)  # at level 0.25 -> 11 cm/step, top 66 cm
        s_bx = first[:, None] + idx * step_x
        s_by = py[:, None].expand(n, k)
        s_top = (sh[:, None] * (idx + 1.0)).clamp(max=2.0 * BLOCK_HZ - 0.02)

        # Mode 2: step-up & descending drop bridge (1, 2, 3, 2, 1, 0.4 x step_h)
        profile = torch.tensor([1.0, 2.0, 3.0, 2.0, 1.0, 0.4], device=dev, dtype=torch.float32)[:k][None, :]
        d_bx = first[:, None] + idx * step_x
        d_by = py[:, None].expand(n, k)
        d_top = (sh[:, None] * profile).clamp(max=2.0 * BLOCK_HZ - 0.02)

        # Mode 3: spaced centered obstacle blocks (hurdle / takeoff board style)
        b_sp = self._u((n, k), (2.4, 3.8))
        b_sp[:, 0] = 0.0
        b_bx = first[:, None] + torch.cumsum(b_sp, dim=1)
        b_by = py[:, None].expand(n, k)
        b_top = (level[:, None] * self._u((n, k), self.cfg.top_fraction)).clamp(max=2.0 * BLOCK_HZ - 0.02)

        m1 = (mode == 1)[:, None]
        m2 = (mode == 2)[:, None]
        m3 = (mode == 3)[:, None]
        bx = torch.where(m1, s_bx, torch.where(m2, d_bx, torch.where(m3, b_bx, r_bx)))
        by = torch.where(m1, s_by, torch.where(m2, d_by, torch.where(m3, b_by, r_by)))
        top = torch.where(m1, s_top, torch.where(m2, d_top, torch.where(m3, b_top, r_top)))
        return bx, by, top

    def _resample_command(self, env_ids: torch.Tensor) -> None:
        term = getattr(self._env, "termination_manager", None)
        buf = getattr(term, "_terminated_buf", None) if term is not None else None
        fell = buf[env_ids] if buf is not None else torch.zeros(len(env_ids), dtype=torch.bool, device=self.device)
        lvl = self.level[env_ids] - self.cfg.level_down * fell.float()
        self.level[env_ids] = lvl.clamp(self.cfg.level_start, self.cfg.level_max)
        # Sample terrain mode: 35 % rubble, 25 % stairs, 20 % drop, 20 % spaced blocks
        u = torch.rand(len(env_ids), device=self.device)
        m = torch.where(u < 0.35, 0, torch.where(u < 0.60, 1, torch.where(u < 0.80, 2, 3)))
        self.mode[env_ids] = m
        self.cleared[env_ids] = 0.0
        self.pending[env_ids] = True

    def _update_command(self, env_ids: torch.Tensor | None) -> None:
        del env_ids
        cfg, n = self.cfg, self.num_envs
        pos = self.robot.data.root_link_pos_w
        px, py, pz = pos[:, 0], pos[:, 1], pos[:, 2]
        k = self.bx.shape[1]

        # Fresh course after reset
        p = self.pending
        if p.any():
            nbx, nby, ntop = self._build_course(px, py, self.level, self.mode)
            self.bx = torch.where(p[:, None], nbx, self.bx)
            self.by = torch.where(p[:, None], nby, self.by)
            self.top = torch.where(p[:, None], ntop, self.top)
            self.lane_y = torch.where(p, py, self.lane_y)
            self.pending = torch.zeros_like(p)

        # Leapfrog blocks once cleared (for rubble & spaced blocks; stairs/drops leapfrog as a whole flight once cleared)
        self.cleared_now = torch.zeros(n, device=self.device)
        contiguous = (self.mode == 1) | (self.mode == 2)
        for i in range(k):
            behind = (self.bx[:, i] < px - BLOCK_PASS) & (~contiguous)
            front = torch.maximum(self.bx.max(1).values, px + cfg.first_at[0])
            sp = torch.where(self.mode == 3, self._u((n,), (2.4, 3.8)), self._u((n,), (1.5, 2.5)))
            lat = torch.where(self.mode == 0, self._u((n,), (-0.55, 0.55)), torch.zeros(n, device=self.device))
            new_top = (self.level * self._u((n,), cfg.top_fraction)).clamp(max=2.0 * BLOCK_HZ - 0.02)
            self.bx[:, i] = torch.where(behind, front + sp, self.bx[:, i])
            self.by[:, i] = torch.where(behind, self.lane_y + lat, self.by[:, i])
            self.top[:, i] = torch.where(behind, new_top, self.top[:, i])
            self.cleared_now += behind.float()

        # Contiguous flights (stairs/drops): award +1 per flight step passed and rebuild flight ahead once all passed
        flight_done = contiguous & (self.bx.max(1).values < px - BLOCK_PASS)
        if flight_done.any():
            nbx, nby, ntop = self._build_course(px, self.lane_y, self.level, self.mode)
            self.bx = torch.where(flight_done[:, None], nbx, self.bx)
            self.by = torch.where(flight_done[:, None], nby, self.by)
            self.top = torch.where(flight_done[:, None], ntop, self.top)
            self.cleared_now += flight_done.float() * float(k)

        self.cleared += self.cleared_now
        self.level = (self.level + cfg.level_up * self.cleared_now).clamp(max=cfg.level_max)

        # Write mocap poses (world frame)
        mpos = self._env.sim.data.mocap_pos
        for i, ent in enumerate(self.blocks):
            z = self.top[:, i] - BLOCK_HZ
            mpos[:, int(ent.indexing.mocap_id)] = torch.stack([self.bx[:, i], self.by[:, i], z], -1)

        # Lane keeping = contract.steer_yaw_rate
        ath = self._env.command_manager.get_term(cfg.athlete_command)
        target = torch.atan(-C.LANE_GAIN * (py - self.lane_y))
        yaw = self.robot.data.heading_w
        err = torch.remainder(target - yaw + math.pi, 2 * math.pi) - math.pi
        ath.vel_command_b[:, 2] = torch.clamp(C.HEADING_GAIN * err, -C.STEER_WZ_LIMIT, C.STEER_WZ_LIMIT)

        # Contract v7 exact 9x3 heading-frame height scan: clip(max(0, box_top) - pz, +-TERRAIN_CLIP)
        c, s = torch.cos(yaw)[:, None], torch.sin(yaw)[:, None]  # (n, 1)
        wx = px[:, None] + c * self._dx[None, :] - s * self._dy[None, :]  # (n, 27)
        wy = py[:, None] + s * self._dx[None, :] + c * self._dy[None, :]  # (n, 27)
        inside = (torch.abs(wx[:, :, None] - self.bx[:, None, :]) <= BLOCK_HX) & (
            torch.abs(wy[:, :, None] - self.by[:, None, :]) <= BLOCK_HY
        )  # (n, 27, k)
        tops = torch.where(inside, self.top[:, None, :], torch.zeros(1, device=self.device))
        surf = tops.max(dim=-1).values.clamp(min=0.0)  # (n, 27)
        self.block = (surf - pz[:, None]).clamp(-C.TERRAIN_CLIP, C.TERRAIN_CLIP)

    def _update_metrics(self) -> None:
        self.metrics["level"][:] = self.level
        self.metrics["cleared"][:] = self.cleared


@dataclass(kw_only=True)
class TerrainCourseCfg(CommandTermCfg):
    resampling_time_range: tuple[float, float] = (1e9, 1e9)
    entity_name: str = "robot"
    athlete_command: str = "athlete"
    block_names: tuple[str, ...] = BLOCK_NAMES
    first_at: tuple[float, float] = (1.8, 3.4)
    top_fraction: tuple[float, float] = (0.65, 1.0)
    level_start: float = 0.04
    level_init: float | None = None
    level_max: float = 0.30
    level_up: float = 0.0025
    level_down: float = 0.025

    def build(self, env):
        return TerrainCourse(self, env)


# ---- observation / rewards ----------------------------------------------------------------------------------
def obs_terrain_scan(env, command_name: str = "terrain") -> torch.Tensor:
    return env.command_manager.get_command(command_name)


def terrain_cleared(env, command_name: str = "terrain") -> torch.Tensor:
    return env.command_manager.get_term(command_name).cleared_now


def terrain_height_tracking(env, target: float, std: float, command_name: str = "terrain") -> torch.Tensor:
    """Pelvis height above the local terrain surface directly underfoot (-scan[centre_idx])."""
    scan = env.command_manager.get_command(command_name)
    h_above_ground = -scan[:, CENTRE_IDX]
    return torch.exp(-(((h_above_ground - target) / std) ** 2))
