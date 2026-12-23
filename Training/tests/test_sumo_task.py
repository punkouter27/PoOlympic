"""Unit tests for Stage 2 PoOlympic-Matt-Sumo RL task config and custom reward/termination math."""

from __future__ import annotations

import inspect
from types import SimpleNamespace

import pytest
import torch
from mjlab.envs import mdp as envs_mdp
from mjlab.tasks.registry import list_tasks, load_env_cfg, load_rl_cfg

from poolympic.tasks import sumo_env as S


class _MockRobot:
    def __init__(self, body_pos: dict[str, torch.Tensor]):
        names = list(body_pos.keys())
        self._ids = {n: i for i, n in enumerate(names)}
        self.data = SimpleNamespace(body_link_pos_w=torch.stack([body_pos[n] for n in names], dim=1))

    def find_bodies(self, name: str):
        return ([self._ids[name]], [name])


class _MockEnv:
    def __init__(self, qp: torch.Tensor, body_pos: dict[str, torch.Tensor], cmd: torch.Tensor, origins: torch.Tensor):
        ix = SimpleNamespace(q_free=slice(0, 7), v_free=slice(0, 6))
        self._poolympic_idx = ix
        self._poolympic_body_ids = {}
        self.sim = SimpleNamespace(data=SimpleNamespace(qpos=qp, qvel=torch.zeros((qp.shape[0], 6))))
        self.scene = {"robot": _MockRobot(body_pos)}
        self.scene_obj = SimpleNamespace(env_origins=origins)
        self.command_manager = SimpleNamespace(get_command=lambda name: cmd)

    @property
    def scene(self):
        return self._scene_map

    @scene.setter
    def scene(self, val):
        self._scene_map = _SceneProxy(val)


class _SceneProxy(dict):
    env_origins: torch.Tensor


def _make_env(qp: torch.Tensor, body_pos: dict[str, torch.Tensor], cmd: torch.Tensor, origins: torch.Tensor):
    env = _MockEnv(qp, body_pos, cmd, origins)
    env.scene.env_origins = origins
    return env


def test_sumo_tasks_registered_and_contract_v3_preserved():
    tasks = set(list_tasks())
    assert "PoOlympic-Matt-Sumo" in tasks
    assert "PoOlympic-Matt-Sumo-Fast" in tasks

    cfg = load_env_cfg("PoOlympic-Matt-Sumo")
    assert set(("sumo_crouch_height", "sumo_wide_stance", "sumo_arm_push")).issubset(cfg.rewards.keys())
    assert "base_height" not in cfg.rewards
    assert "height" not in cfg.rewards
    assert cfg.scene.num_envs == 4096
    assert load_rl_cfg("PoOlympic-Matt-Sumo").algorithm.entropy_coef == pytest.approx(0.001)
    assert "sumo_ring_out" in cfg.terminations
    assert set(("bump_chest", "bump_forearm_l", "bump_forearm_r")).issubset(cfg.events.keys())

    push_ev = cfg.events["push_robot"]
    assert push_ev.func is envs_mdp.push_by_setting_velocity
    sig_params = inspect.signature(push_ev.func).parameters
    assert set(push_ev.params.keys()).issubset(sig_params.keys())

    # Contract v3 actor obs terms match matt_rung2_sym5 exactly (no extra obs block -> clean warm start)
    from poolympic.tasks.matt_env import matt_rung2_sym5_env_cfg

    base_cfg = matt_rung2_sym5_env_cfg()
    assert list(cfg.observations["actor"].terms.keys()) == list(base_cfg.observations["actor"].terms.keys())


def test_sumo_reward_and_termination_math():
    # Two envs: env 0 in ideal crouch/wide/push inside ring, env 1 upright/narrow/hands-back outside ring
    qp = torch.tensor(
        [
            [0.5, 0.0, 0.78, 1.0, 0.0, 0.0, 0.0],
            [3.4, 0.0, 0.98, 1.0, 0.0, 0.0, 0.0],
        ],
        dtype=torch.float32,
    )
    body_pos = {
        "foot_l": torch.tensor([[0.5, 0.22, 0.05], [3.4, 0.08, 0.05]]),
        "foot_r": torch.tensor([[0.5, -0.22, 0.05], [3.4, -0.08, 0.05]]),
        "forearm_l": torch.tensor([[0.75, 0.18, 0.85], [3.20, 0.18, 0.95]]),
        "forearm_r": torch.tensor([[0.75, -0.18, 0.85], [3.20, -0.18, 0.95]]),
    }
    cmd = torch.tensor([[1.2, 0.0, 0.0], [1.2, 0.0, 0.0]])
    origins = torch.zeros((2, 3))
    env = _make_env(qp, body_pos, cmd, origins)

    crouch = S.sumo_crouch_height(env)
    wide = S.sumo_wide_stance(env)
    push = S.sumo_arm_push(env)
    out = S.sumo_ring_out(env, radius=3.10)

    assert torch.isfinite(crouch).all()
    assert crouch[0].item() == pytest.approx(1.0, abs=1e-4)
    assert crouch[0] > crouch[1]

    assert torch.isfinite(wide).all()
    assert wide[0].item() == pytest.approx(1.0, abs=1e-4)
    assert wide[0] > wide[1]

    assert torch.isfinite(push).all()
    assert push[0].item() == pytest.approx(1.0, abs=1e-4)
    assert push[0] > push[1]

    assert out.tolist() == [False, True]
