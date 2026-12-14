"""Unit tests for procedural course PCG and dynamic-batch ONNX export."""

from __future__ import annotations

import mujoco
import numpy as np
import onnxruntime as ort

from poolympic import contract as C
from poolympic.course_pcg import generate_obstacles, generate_rubble_heightfield, obstacles_to_mjcf
from poolympic.policy_export import ExportedPolicy, export, make_mlp


def test_course_pcg_heightfield_and_obstacles_are_deterministic():
    h1 = generate_rubble_heightfield(16, 32, seed=77, roughness=0.9)
    h2 = generate_rubble_heightfield(16, 32, seed=77, roughness=0.9)
    assert h1.shape == (16, 32)
    assert np.array_equal(h1, h2)
    assert h1.min() >= 0.0 and h1.max() <= 1.0
    assert h1[0, 0] == 0.0

    hurdles = generate_obstacles("hurdles", count=4, start_x=5.0, spacing=3.0, width_y=10.0, step_height=0.30)
    assert len(hurdles) == 4
    snippet = obstacles_to_mjcf(hurdles)
    m = mujoco.MjModel.from_xml_string(f"<mujoco><worldbody>{snippet}</worldbody></mujoco>")
    assert m.ngeom == 4


def test_dynamic_batch_onnx_export_matches_batch_one(tmp_path):
    mlp = make_mlp(C.OBS_DIM, C.NUM_ACTIONS)
    pol = ExportedPolicy(
        mlp,
        np.zeros(C.OBS_DIM),
        np.ones(C.OBS_DIM),
        np.zeros(C.NUM_ACTIONS),
        np.full(C.NUM_ACTIONS, -1.0),
        np.full(C.NUM_ACTIONS, 1.0),
    )
    meta = {
        "poolympic.name": "test_dyn",
        "poolympic.contract_version": "3",
        "poolympic.fingerprint_sha256": "deadbeef",
        "poolympic.mujoco_version": mujoco.__version__,
        "poolympic.timestep": "0.005",
        "poolympic.decimation": "4",
        "poolympic.actuators": "[]",
    }
    out = export(pol, tmp_path / "dyn.onnx", meta, dynamic_batch=True)
    sess = ort.InferenceSession(str(out), providers=["CPUExecutionProvider"])
    rng = np.random.default_rng(123)
    obs8 = rng.normal(0, 1, (8, C.OBS_DIM)).astype(np.float32)
    ctrl8, act8 = sess.run(None, {"obs": obs8})
    assert ctrl8.shape == (8, C.NUM_ACTIONS)
    assert act8.shape == (8, C.NUM_ACTIONS)
    for i in range(8):
        c1, a1 = sess.run(None, {"obs": obs8[i : i + 1]})
        assert np.allclose(ctrl8[i], c1[0], atol=1e-5)
        assert np.allclose(act8[i], a1[0], atol=1e-5)


def test_onnx_to_checkpoint_grows_a_smaller_critic_with_zero_inputs():
    # 2026-12-13: hurdle brains ship without a critic; a rung2 critic (84 inputs) goes under a v6 template (86 / 94)
    import importlib.util
    from pathlib import Path

    import numpy as np
    import pytest

    path = Path(__file__).resolve().parents[1] / "tools" / "onnx_to_checkpoint.py"
    spec = importlib.util.spec_from_file_location("onnx_to_checkpoint", path)
    tool = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tool)
    rng = np.random.default_rng(0)
    w = {"mlp.0.weight": rng.normal(size=(8, 5)), "mean": rng.normal(size=(1, 5)), "std": rng.uniform(1, 2, (1, 5))}
    g = tool._grow(w, 7)
    assert g["mlp.0.weight"].shape == (8, 7) and not g["mlp.0.weight"][:, 5:].any()
    assert g["mean"][0, 5:].tolist() == [0.0, 0.0] and g["std"][0, 5:] - tool.EPS == pytest.approx([1.0, 1.0])
    x = rng.normal(size=7)
    first = lambda v: v["mlp.0.weight"] @ ((x[: v["mean"].shape[1]] - v["mean"][0]) / v["std"][0])  # noqa: E731
    assert first(g) == pytest.approx(first(w))  # the new inputs change nothing until PPO moves their weights
    assert tool._grow(w, 5) is w
