"""Tests for PoOlympic SuperMimic differentiable world model + SHAC trainer (Unity / mjlab native)."""

from __future__ import annotations

from pathlib import Path

import mujoco
import numpy as np
import onnxruntime as ort
import pytest
import torch

from poolympic import bodies
from poolympic import contract as C
from poolympic import world_model as WM
from poolympic.policy_export import ExportedPolicy, export, make_mlp


def test_athlete_world_model_shac_bptt_and_persistence(tmp_path: Path) -> None:
    S, A, NS, R, F = WM.collect_mujoco_transitions("matt", episodes=2, steps_per_ep=25, seed=4)
    assert S.shape[1] == C.OBS_DIM and A.shape[1] == C.NUM_ACTIONS

    trainer = WM.PoOlympicSHACTrainer(body_name="matt", device="cpu", hidden=(64, 64), horizon=4)
    wm_stats = trainer.fit_world_model(S, A, NS, R, F, epochs=15, batch_size=32, seed=4)
    assert wm_stats["wm_loss_end"] < wm_stats["wm_loss_start"]
    assert np.isfinite(wm_stats["wm_one_step_mse"])

    # Differentiable rollout propagates analytic gradients to actor and maintains monotonic soft survival.
    actor = WM.RslCompatibleActor(hidden=(64, 64))
    actor.fit_normalizer(torch.from_numpy(S))
    roll = WM.imagine_rollout_diff(trainer.world_model, lambda s, _t: actor(s), torch.from_numpy(S[:6]), horizon=4)
    assert roll["states"].shape == (4, 6, C.OBS_DIM)
    assert torch.all((roll["survival"] >= 0.0) & (roll["survival"] <= 1.0))
    assert torch.all(roll["survival"][1:] <= roll["survival"][:-1] + 1e-6)
    loss = -WM.shac_imagined_return(
        roll["rewards"], roll["survival"], roll["final_survival"], torch.zeros(6)
    ).mean()
    loss.backward()
    assert sum(float(p.grad.abs().sum()) for p in actor.mlp.parameters() if p.grad is not None) > 0.0

    # Save / reload world model & enforce body mismatch guard.
    wm_path = trainer.save(tmp_path / "world_model_matt.pt")
    t2 = WM.PoOlympicSHACTrainer(body_name="matt", device="cpu", hidden=(64, 64), horizon=4)
    t2.load(wm_path)
    with torch.no_grad():
        o1 = trainer.world_model(torch.from_numpy(S[:4]), torch.from_numpy(A[:4]))
        o2 = t2.world_model(torch.from_numpy(S[:4]), torch.from_numpy(A[:4]))
    for a1, a2 in zip(o1, o2, strict=True):
        assert torch.allclose(a1, a2, atol=1e-6)

    t_wrong = WM.PoOlympicSHACTrainer(body_name="grandma", device="cpu", hidden=(64, 64), horizon=4)
    with pytest.raises(ValueError, match="body"):
        t_wrong.load(wm_path)


def test_shac_motion_tracking_and_rsl_onnx_export(tmp_path: Path) -> None:
    motion_npz = C.ROOT / "assets" / "motions" / "grandma_cmu137_29_normal_walk.npz"
    if not motion_npz.is_file():
        pytest.skip("grandma motion clip not present")

    obs_w, act_w = WM.build_motion_tracking_windows("grandma", motion_npz, horizon=4)
    assert obs_w.shape[1:] == (4, C.OBS_DIM)
    assert act_w.shape[1:] == (4, C.NUM_ACTIONS)

    S, A, NS, R, F = WM.collect_mujoco_transitions("grandma", episodes=2, steps_per_ep=20, seed=1)
    trainer = WM.PoOlympicSHACTrainer(body_name="grandma", device="cpu", hidden=(64, 64), horizon=3)
    trainer.fit_world_model(S, A, NS, R, F, epochs=10, batch_size=32, seed=1)

    actor = WM.RslCompatibleActor()  # standard 512-256-128 hidden matching tools/export_brain.py
    actor.fit_normalizer(torch.from_numpy(obs_w[:64].reshape(-1, C.OBS_DIM)))
    w_before = actor.mlp[0].weight.detach().clone()
    stats = trainer.train_actor_shac(
        actor,
        S,
        ref_windows=obs_w[:64],
        act_windows=act_w[:64],
        epochs=6,
        batch_size=32,
        seed=2,
    )
    assert all(np.isfinite(v) for v in stats.values())
    assert not torch.allclose(actor.mlp[0].weight.detach(), w_before)

    # Round-trip through rsl_rl checkpoint schema -> ExportedPolicy -> ONNX Runtime.
    ckpt_path = tmp_path / "model_0.pt"
    torch.save(actor.to_rsl_checkpoint(trainer.critic, iteration=0), str(ckpt_path))
    sd = torch.load(str(ckpt_path), map_location="cpu", weights_only=False)["actor_state_dict"]
    mlp = make_mlp(C.OBS_DIM)
    mlp.load_state_dict({k[len("mlp.") :]: v for k, v in sd.items() if k.startswith("mlp.")})

    b = bodies.BODIES["grandma"]
    ath = C.Athlete.bind(mujoco.MjModel.from_xml_path(str(b.scene_xml)))
    pol = ExportedPolicy(
        mlp,
        sd["obs_normalizer._mean"][0].numpy(),
        sd["obs_normalizer._std"][0].numpy() + WM.RSL_NORM_EPS,
        ath.default_pos,
        ath.range_lo,
        ath.range_hi,
        clip_obs=None,
    ).eval()
    onnx_path = export(pol, tmp_path / "grandma_shac.onnx", {"poolympic.name": "grandma_shac"})
    sess = ort.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    ctrl, act_raw = sess.run(None, {"obs": obs_w[0, :1]})
    assert ctrl.shape == (1, C.NUM_ACTIONS) and act_raw.shape == (1, C.NUM_ACTIONS)
    assert np.all(np.isfinite(ctrl)) and np.all(np.isfinite(act_raw))
