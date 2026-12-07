"""tools/retarget_bvh.py: BVH parsing / forward kinematics, the axis change, and a short real walk retargeted onto
GRANDMA in the layout mjlab's tracking MotionLoader reads."""

import json
import sys
from pathlib import Path

import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import retarget_bvh as rb  # noqa: E402

FIXTURE = Path(__file__).parent / "data" / "cmu_137_29_walk_0.6s.bvh"
MOTION_KEYS = ("joint_pos", "joint_vel", "body_pos_w", "body_quat_w", "body_lin_vel_w", "body_ang_vel_w")

TWO_JOINTS = """HIERARCHY
ROOT Hips
{
  OFFSET 0 0 0
  CHANNELS 6 Xposition Yposition Zposition Zrotation Yrotation Xrotation
  JOINT Knee
  {
    OFFSET 1 0 0
    CHANNELS 3 Zrotation Yrotation Xrotation
    End Site
    {
      OFFSET 0 -2 0
    }
  }
}
MOTION
Frames: 2
Frame Time: 0.5
0 0 0 0 0 0 0 0 0
1 2 3 0 90 0 0 0 90
"""


def test_parse_and_fk_two_joints():
    b = rb.parse_bvh(TWO_JOINTS)
    assert b.names == ["Hips", "Knee", "Knee_End"]
    assert b.parents == [-1, 0, 1]
    assert b.motion.shape == (2, 9) and b.frame_time == 0.5
    pos, _ = rb.bvh_fk(b)
    np.testing.assert_allclose(pos[0], [[0, 0, 0], [1, 0, 0], [1, -2, 0]], atol=1e-9)
    # frame 1: root at (1,2,3) turned +90 deg about Y: x -> -z. Knee turns +90 deg about X: -y -> -z, then root: -z -> -x
    np.testing.assert_allclose(pos[1, 1], [1, 2, 2], atol=1e-9)
    np.testing.assert_allclose(pos[1, 2], [-1, 2, 2], atol=1e-9)


def test_axis_change_is_a_rotation_up_and_forward():
    assert np.isclose(np.linalg.det(rb.BVH_TO_MJ), 1.0)
    np.testing.assert_array_equal(rb.BVH_TO_MJ @ [0, 1, 0], [0, 0, 1])  # BVH up (y) -> MuJoCo up (z)
    np.testing.assert_array_equal(rb.BVH_TO_MJ @ [0, 0, 1], [1, 0, 0])  # BVH facing (z) -> athlete facing (x)
    np.testing.assert_array_equal(rb.BVH_TO_MJ @ [1, 0, 0], [0, 1, 0])  # actor's left (x) -> athlete's left (y)


@pytest.fixture(scope="module")
def walk(tmp_path_factory):
    m = rb.load_athlete("grandma")
    out = tmp_path_factory.mktemp("motion") / "walk.npz"
    assert rb.main([str(FIXTURE), "--body", "grandma", "--ground", "frame", "--out", str(out)]) == 0
    return m, np.load(out)


def test_motion_file_layout_matches_mjlab_loader(walk):
    m, z = walk
    n = z["joint_pos"].shape[0]
    assert int(z["fps"][0]) == rb.FPS and n == 30  # 72 frames at 120 fps span 0.59 s -> 30 at 50 Hz
    assert z["joint_pos"].shape == z["joint_vel"].shape == (n, m.njnt - 1)  # hinges, free joint excluded
    for k in ("body_pos_w", "body_lin_vel_w", "body_ang_vel_w"):
        assert z[k].shape == (n, m.nbody - 1, 3)
    assert z["body_quat_w"].shape == (n, m.nbody - 1, 4)
    assert all(np.isfinite(z[k]).all() for k in MOTION_KEYS)
    np.testing.assert_allclose(np.linalg.norm(z["body_quat_w"], axis=-1), 1.0, atol=1e-4)
    assert list(z["joint_names"]) == [m.joint(j).name for j in range(1, m.njnt)]
    assert list(z["body_names"])[0] == "pelvis"


def test_walk_retarget_quality(walk):
    m, z = walk
    q = json.loads(str(z["meta"]))["quality"]
    lo, hi = np.degrees(m.jnt_range[1:].T)
    deg = np.degrees(z["joint_pos"])
    assert (deg >= lo - 1e-3).all() and (deg <= hi + 1e-3).all()
    assert q["ik_error_cm_p95"] < 3.0
    assert q["floor_penetration_cm_max"] < 0.5
    assert q["stance_ankle_slide_mps_mean"] < 0.15
    assert 0.5 < q["root_speed_mps_mean"] < 1.5  # a normal walk, scaled to GRANDMA
    assert q["trunk_lean_deg_mean"] < 20.0
