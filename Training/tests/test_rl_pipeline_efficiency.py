"""Tests for RL pipeline efficiency optimizations (zero-alloc gravity, body factory, distillation, fast watch_gate)."""

from __future__ import annotations

import importlib.util
from pathlib import Path
from types import SimpleNamespace

import torch

from poolympic.policy_export import COMPACT_HIDDEN, HIDDEN, distill_student, make_mlp
from poolympic.tasks import mdp
from poolympic.tasks.body_factory import BODY_STYLES, froude_scales, style_of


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


def test_body_factory_provides_froude_scales_and_styles():
    for name in ("matt", "grandma", "kim", "zombie"):
        sc = froude_scales(name)
        assert sc["length_scale"] > 0
        assert abs(sc["time_scale"] * sc["angular_rate_scale"] - 1.0) < 1e-9
        st = style_of(name)
        assert st.name == name
    assert BODY_STYLES["grandma"].stoop_deg == 10.0
    assert BODY_STYLES["zombie"].arms_forward is True
    assert BODY_STYLES["kim"].quick_step_max_air < 0.5


def test_distill_student_shrinks_model_and_matches_teacher():
    torch.manual_seed(7)
    teacher = make_mlp(84, 23, hidden=HIDDEN).eval()
    obs = torch.randn(256, 84)
    with torch.no_grad():
        target = teacher(obs)

    student = distill_student(teacher, obs, student_hidden=COMPACT_HIDDEN, steps=80, lr=5e-3)
    t_params = sum(p.numel() for p in teacher.parameters())
    s_params = sum(p.numel() for p in student.parameters())
    assert s_params < t_params * 0.45

    with torch.no_grad():
        mse = torch.mean((student(obs) - target) ** 2).item()
    assert mse < 0.02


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
