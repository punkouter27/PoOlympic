"""Unit tests for the local video-to-dance pipeline (Training/tools/video_to_dance.py)."""

from __future__ import annotations

import json
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "Training" / "tools"))

import video_to_dance as v2d  # noqa: E402


def test_quat_normalization_and_two_vectors():
    q = v2d.normalize_quat(np.array([0.0, 2.0, 0.0, 2.0]))
    assert abs(np.linalg.norm(q) - 1.0) < 1e-6
    assert q[3] >= 0.0

    qid = v2d.quat_from_two_vectors([0, 1, 0], [0, 1, 0])
    assert np.allclose(qid, [0, 0, 0, 1], atol=1e-6)

    q90 = v2d.quat_from_two_vectors([1, 0, 0], [0, 1, 0])
    assert abs(np.linalg.norm(q90) - 1.0) < 1e-6
    assert abs(q90[2] - np.sqrt(0.5)) < 1e-5


def test_smooth_trajectories_reduces_jitter():
    rng = np.random.default_rng(7)
    t = np.linspace(0, 2 * np.pi, 30)
    clean = np.sin(t)[:, None]
    noisy = clean + rng.normal(0, 0.15, size=clean.shape)
    smoothed = v2d.smooth_trajectories(noisy, window=7, poly=2)
    assert smoothed.shape == noisy.shape
    assert np.mean((smoothed - clean) ** 2) < np.mean((noisy - clean) ** 2)


def test_solve_landmarks_to_clip_schema():
    # Minimal synthetic 10-frame T-pose sequence facing camera (33, 3)
    lms = np.zeros((10, 33, 3), dtype=np.float64)
    lms[:, 0] = [0.0, -0.7, 0.0]  # nose
    lms[:, 11] = [0.2, -0.45, 0.0]  # L shoulder
    lms[:, 12] = [-0.2, -0.45, 0.0]
    lms[:, 13] = [0.45, -0.45, 0.0]
    lms[:, 14] = [-0.45, -0.45, 0.0]
    lms[:, 15] = [0.7, -0.45, 0.0]
    lms[:, 16] = [-0.7, -0.45, 0.0]
    lms[:, 23] = [0.12, 0.0, 0.0]
    lms[:, 24] = [-0.12, 0.0, 0.0]
    lms[:, 25] = [0.12, 0.4, 0.0]
    lms[:, 26] = [-0.12, 0.4, 0.0]
    lms[:, 27] = [0.12, 0.8, 0.0]
    lms[:, 28] = [-0.12, 0.8, 0.0]
    lms[:, 31] = [0.12, 0.85, -0.15]
    lms[:, 32] = [-0.12, 0.85, -0.15]

    clip = v2d.solve_landmarks_to_clip(lms, name="test_lm", fps=30.0)
    assert clip["name"] == "test_lm"
    assert clip["loop"] is True
    assert len(clip["frames"]) == 10
    assert len(clip["frames"][0]["bones"]) == len(v2d.MIXAMO_BONES)
    assert -0.06 <= clip["frames"][0]["hipY"] <= 0.08


def test_smpl_body_pose_to_clip():
    body_pose = np.zeros((12, 21, 3), dtype=np.float64)
    body_pose[:, 15, 2] = 0.5  # arm raise
    clip = v2d.smpl_body_pose_to_clip(body_pose, name="test_smpl", fps=30.0)
    assert clip["name"] == "test_smpl"
    assert len(clip["frames"]) == 12
    assert any(b["bone"] == "LeftArm" for b in clip["frames"][0]["bones"])


def test_victory_groove_artifacts_exist_and_valid():
    jp = ROOT / "Assets" / "_Project" / "Data" / "Resources" / "VictoryDances" / "victory_groove.json"
    fp = ROOT / "Assets" / "_Project" / "Animations" / "VictoryDances" / "victory_groove.fbx"
    assert jp.exists(), f"Missing {jp}"
    clip = json.loads(jp.read_text(encoding="utf-8"))
    assert clip["name"] == "victory_groove"
    assert len(clip["frames"]) >= 30
    assert len(clip["frames"][0]["bones"]) == len(v2d.MIXAMO_BONES)
    assert fp.exists(), f"Missing FBX: {fp}"
    head = fp.read_bytes()[:200]
    if head.startswith(b"version https://git-lfs.github.com/spec/v1"):
        size_line = next(
            (ln for ln in head.decode("ascii", errors="ignore").splitlines() if ln.startswith("size ")), ""
        )
        declared_size = int(size_line.split()[1]) if size_line else 0
        assert declared_size > 10_000, f"Tiny LFS FBX pointer ({declared_size} B): {fp}"
    else:
        assert fp.stat().st_size > 10_000, f"Missing or tiny FBX: {fp}"
