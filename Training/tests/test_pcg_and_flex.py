"""Unit tests for MuJoCo <flexcomp> softbody presets, procedural course PCG, and dynamic-batch ONNX export."""

from __future__ import annotations

import mujoco
import numpy as np
import onnxruntime as ort

from poolympic import contract as C
from poolympic.course_pcg import generate_obstacles, generate_rubble_heightfield, obstacles_to_mjcf
from poolympic.flex_presets import elastic_banner_cloth_xml, foam_landing_mat_xml, soft_bumper_cube_xml
from poolympic.policy_export import ExportedPolicy, export, make_mlp


def test_flexcomp_presets_compile_and_step_in_mujoco():
    xml = f"""
    <mujoco model="flex_test">
      <option timestep="0.005" gravity="0 0 -9.81"/>
      <worldbody>
        <geom name="ground" type="plane" size="20 20 0.1"/>
        {foam_landing_mat_xml()}
        {soft_bumper_cube_xml()}
        {elastic_banner_cloth_xml()}
      </worldbody>
    </mujoco>
    """
    m = mujoco.MjModel.from_xml_string(xml)
    d = mujoco.MjData(m)
    assert m.nflex == 3
    for _ in range(10):
        mujoco.mj_step(m, d)
    assert np.all(np.isfinite(d.flexvert_xpos))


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
