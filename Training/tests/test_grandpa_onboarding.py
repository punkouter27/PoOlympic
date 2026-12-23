"""Onboarding verification tests for GRANDPA (MJCF, contract fingerprint, prefix, RL task registry)."""

from __future__ import annotations

import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path

import mujoco
import numpy as np
import pytest

from poolympic import bodies
from poolympic.fingerprint import canonical_bytes, fingerprint

ROOT = Path(__file__).resolve().parents[1]
REPO = ROOT.parent
sys.path.insert(0, str(ROOT / "tools"))
import compose_mixed  # noqa: E402


def test_grandpa_mjcf_loads_cleanly_with_no_default_self_collisions():
    body = bodies.BODIES["grandpa"]
    assert body.scene_xml.exists(), f"Missing {body.scene_xml}"
    m = mujoco.MjModel.from_xml_path(str(body.scene_xml))
    assert m.nu == 23
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
    mujoco.mj_forward(m, d)
    assert np.isfinite(d.qpos).all()
    assert np.isfinite(d.qvel).all()

    # Zero inter-geom self-collisions at default keyframe
    self_hits = []
    for c in d.contact[: d.ncon]:
        b1, b2 = int(m.geom_bodyid[c.geom1]), int(m.geom_bodyid[c.geom2])
        if b1 != 0 and b2 != 0:
            self_hits.append((m.geom(c.geom1).name, m.geom(c.geom2).name, float(c.dist)))
    assert not self_hits, f"Self-collisions at default keyframe: {self_hits}"

    # Verify standing skin height ~1.70 m
    skel = json.loads(body.skeleton_json.read_text(encoding="utf-8"))
    assert skel["num_joints"] == 22
    assert skel["height_with_hair_m"] == pytest.approx(1.70, abs=0.03)


def test_grandpa_contract_fingerprint_and_prefix():
    body = bodies.BODIES["grandpa"]
    unity_contract = REPO / "Assets" / "_Project" / "RL_Models" / "contract_grandpa.json"
    assert unity_contract.exists(), f"Missing {unity_contract}"
    data = json.loads(unity_contract.read_text(encoding="utf-8"))
    assert data["body"] == "grandpa"
    assert data["obs_dim"] == 84
    assert data["num_actions"] == 23

    m = mujoco.MjModel.from_xml_path(str(body.scene_xml))
    sha = hashlib.sha256(canonical_bytes(fingerprint(m))).hexdigest()
    assert data["fingerprint_sha256"] == sha

    assert compose_mixed.athlete_prefix(3, "grandpa", True) == "P3_"
    assert compose_mixed.athlete_prefix(3, "grandma", True) == "G3_"
    assert compose_mixed.athlete_prefix(3, "grandpa", False) == "L3_"


def test_grandpa_tasks_register_in_isolated_process():
    expected = {
        "PoOlympic-Grandpa-Rung0-Stand",
        "PoOlympic-Grandpa-Rung0-Anchor",
        "PoOlympic-Grandpa-Rung1-Run",
        "PoOlympic-Grandpa-Rung2-Omni-Base",
        "PoOlympic-Grandpa-Rung2-Omni-Bands",
        "PoOlympic-Grandpa-Rung2-Omni-Bands2",
        "PoOlympic-Grandpa-Rung2-Omni-Turn2",
        "PoOlympic-Grandpa-Rung2-Flight",
        "PoOlympic-Grandpa-Crawl2",
        "PoOlympic-Grandpa-Crawl3",
        "PoOlympic-Grandpa-Getup",
        "PoOlympic-Grandpa-Getup-Prone",
        "PoOlympic-Grandpa-Rung4-Slope15",
        "PoOlympic-Grandpa-Sumo",
    }
    env = os.environ.copy()
    env["POOLYMPIC_BODY"] = "grandpa"
    code = (
        "from mjlab.tasks.registry import list_tasks; "
        "import json; "
        "print(json.dumps(sorted(t for t in list_tasks() if 'Grandpa' in t)))"
    )
    proc = subprocess.run(
        [sys.executable, "-c", code],
        cwd=str(ROOT),
        env=env,
        capture_output=True,
        text=True,
        check=True,
    )
    found = set(json.loads(proc.stdout.strip().splitlines()[-1]))
    missing = expected - found
    assert not missing, f"Missing registered Grandpa tasks: {sorted(missing)} (found: {sorted(found)})"
