"""Tests for RL pipeline efficiency optimizations (zero-alloc gravity, fast watch_gate)."""

from __future__ import annotations

import importlib.util
from pathlib import Path
from types import SimpleNamespace

import torch

from poolympic.tasks import mdp


def test_zero_alloc_projected_gravity_matches_quat_rotate_inv():
    torch.manual_seed(42)
    q = torch.randn(1024, 4, dtype=torch.float64)
    q = q / q.norm(dim=-1, keepdim=True)
    qp = torch.zeros(1024, 7, dtype=torch.float64)
    qp[:, 3:7] = q
    qv = torch.zeros(1024, 6, dtype=torch.float64)

    # Minimal mock env hitting mdp.obs_projected_gravity directly
    idx = SimpleNamespace(q_free=slice(0, 7), v_free=slice(0, 6))
    env = SimpleNamespace(_poolympic_idx=idx, sim=SimpleNamespace(data=SimpleNamespace(qpos=qp, qvel=qv)))

    fast = mdp.obs_projected_gravity(env)
    g = torch.zeros(1024, 3, dtype=torch.float64)
    g[:, 2] = -1.0
    ref = mdp._quat_rotate_inv(q, g)
    assert torch.max(torch.abs(fast - ref)).item() < 1e-12


def test_watch_gate_stability_and_early_stop(tmp_path):
    spec = importlib.util.spec_from_file_location(
        "watch_gate", Path(__file__).resolve().parents[1] / "tools" / "watch_gate.py"
    )
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)

    run_dir = tmp_path / "runs" / "exp" / "2026_test"
    run_dir.mkdir(parents=True)
    ckpt = run_dir / "model_100.pt"
    ckpt.write_bytes(b"checkpoint-bytes")
    mod.wait_until_stable(ckpt, poll_sec=0.05, settle_checks=2)

    stop = mod.signal_early_stop(run_dir, "gates passed at it 100")
    assert stop.exists()
    assert "gates passed" in stop.read_text(encoding="utf-8")
