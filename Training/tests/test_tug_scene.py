"""Tests for Event 16 4v4 Tug-of-War MJCF using MuJoCo 4.2.0 primalnoslip + capstan spatial tendons."""

from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import mujoco
import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
sys.path.insert(0, str(ROOT / "tools"))
import compose_mixed  # noqa: E402


def test_mujoco_420_installed_and_roster_tug_scene_loads():
    assert mujoco.__version__ == "4.2.0"
    xml_path = ASSETS / "scene_tug8_roster.xml"
    assert xml_path.exists(), f"Missing {xml_path}"

    tree = ET.parse(xml_path)
    root = tree.getroot()
    tendons = root.findall("tendon/spatial")
    assert len(tendons) == 8 * len(compose_mixed.ROSTER)
    for t in tendons:
        assert t.get("limited") == "true"
        assert t.get("tensionref") == "mean"
        geom_el = t.find("geom")
        assert geom_el is not None
        assert float(geom_el.get("capstan")) > 0.0

    m = mujoco.MjModel.from_xml_path(str(xml_path))
    assert m.opt.enableflags & mujoco.mjtEnableBit.mjENBL_PRIMALNOSLIP
    assert m.ntendon == len(tendons)
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
    mujoco.mj_forward(m, d)
    assert np.isfinite(d.qpos).all()
    assert np.isfinite(d.ten_length).all()


def test_tug_asymmetric_pull_slides_knot_toward_stronger_team():
    xml, _ = compose_mixed.compose("tug8", ["matt"] * 8)
    m = mujoco.MjModel.from_xml_string(xml)
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
    assert m.ntendon == 8
    assert m.opt.enableflags & mujoco.mjtEnableBit.mjENBL_PRIMALNOSLIP

    j = m.joint("tug_slide").id
    qadr = int(m.jnt_qposadr[j])
    blue_ids = [m.body(f"L{k}_chest").id for k in range(4)]
    red_ids = [m.body(f"L{k}_chest").id for k in range(4, 8)]

    for _ in range(180):
        d.xfrc_applied[:] = 0.0
        for bid in blue_ids:
            d.xfrc_applied[bid, 0] = -120.0
        for bid in red_ids:
            d.xfrc_applied[bid, 0] = 360.0
        mujoco.mj_step(m, d)

    assert np.isfinite(d.qpos).all()
    assert np.isfinite(d.ten_length).all()
    assert d.qpos[qadr] > 0.15, f"Expected East (Red) pull to slide tug_knot > +0.15 m, got {d.qpos[qadr]:.4f}"
