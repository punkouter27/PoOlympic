"""Event 10 The Seesaw Bridge: verify hinged plank geometry, collision masks, default keyframe, and tilt dynamics."""

from __future__ import annotations

import json
import math
from itertools import permutations
from pathlib import Path

import mujoco
import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
SCENE_XML = ASSETS / "scene_seesaw8_roster.xml"
LAYOUT_JSON = ASSETS / "seesaw8_roster_layout.json"

VISUAL_GEOMS = {"seesaw_zone_west", "seesaw_zone_east", "seesaw_center_stripe"}


def _passes_filter(m: mujoco.MjModel, a: int, b: int, excl: set[tuple[int, int]]) -> bool:
    ok = bool((m.geom_contype[a] & m.geom_conaffinity[b]) or (m.geom_contype[b] & m.geom_conaffinity[a]))
    return ok and tuple(sorted((int(m.geom_bodyid[a]), int(m.geom_bodyid[b])))) not in excl


def _excluded(m: mujoco.MjModel) -> set[tuple[int, int]]:
    return {tuple(sorted((int(sig) >> 16, int(sig) & 0xFFFF))) for sig in m.exclude_signature}


def _athletes_by_lane(m: mujoco.MjModel) -> dict[int, list[int]]:
    layout = json.loads(LAYOUT_JSON.read_text())
    out: dict[int, list[int]] = {}
    for row in layout["lanes"]:
        lane = int(row["lane"])
        prefix = row["prefix"]
        pelvis_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_BODY, f"{prefix}pelvis")
        assert pelvis_id >= 0, f"missing pelvis body for {prefix}"
        geoms = [g for g in range(m.ngeom) if m.body_rootid[m.geom_bodyid[g]] == pelvis_id]
        assert geoms, f"no geoms for {prefix}"
        out.setdefault(lane, []).extend(geoms)
    return out


def test_seesaw_geometry_and_hinge_joint():
    assert SCENE_XML.exists()
    assert LAYOUT_JSON.exists()
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))

    plank_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_BODY, "seesaw_plank")
    deck_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_deck")
    hinge_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, "seesaw_hinge")
    deck_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_deck")
    fulcrum_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_fulcrum")
    ground_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "ground")

    assert plank_id >= 0
    assert hinge_id >= 0
    assert deck_id >= 0
    assert fulcrum_id >= 0
    assert ground_id >= 0

    assert m.jnt_type[hinge_id] == mujoco.mjtJoint.mjJNT_HINGE
    np.testing.assert_allclose(m.jnt_axis[hinge_id], [0.0, 1.0, 0.0], atol=1e-6)
    assert bool(m.jnt_limited[hinge_id])
    lo, hi = m.jnt_range[hinge_id]
    assert math.degrees(lo) == pytest.approx(-6.5, abs=1e-4)
    assert math.degrees(hi) == pytest.approx(6.5, abs=1e-4)
    assert float(m.jnt_stiffness[hinge_id]) > 0.0
    assert float(m.dof_damping[m.jnt_dofadr[hinge_id]]) > 0.0

    # Deck 12.0 x 2.10 x 0.18 m, top at z = 0.0, ground at z = -1.30 m
    np.testing.assert_allclose(m.geom_size[deck_id], [6.0, 1.05, 0.09], atol=1e-5)
    assert float(m.body_pos[plank_id][2] + m.geom_size[deck_id][2]) == pytest.approx(0.0, abs=1e-5)
    assert float(m.geom_pos[ground_id][2]) == pytest.approx(-1.30, abs=1e-5)

    # Fulcrum top sits at z = -0.30, clearing the -0.18 underside of the level deck
    fulcrum_top = float(m.geom_pos[fulcrum_id][2] + m.geom_size[fulcrum_id][2])
    deck_bottom = float(m.body_pos[plank_id][2] - m.geom_size[deck_id][2])
    assert fulcrum_top < deck_bottom - 0.05

    # Visual-only child geoms exist with zero collision mask
    for name in VISUAL_GEOMS:
        gid = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, name)
        assert gid >= 0, f"missing visual geom {name}"
        assert int(m.geom_bodyid[gid]) == plank_id
        assert int(m.geom_contype[gid]) == 0
        assert int(m.geom_conaffinity[gid]) == 0


def test_seesaw_default_keyframe_and_facing():
    layout = json.loads(LAYOUT_JSON.read_text())
    seen_yaw = {}
    for row in layout["lanes"]:
        lane = int(row["lane"])
        yaw = float(row.get("yaw_deg", 0.0))
        seen_yaw[lane] = yaw
    assert sorted(seen_yaw.keys()) == list(range(8))
    for k in range(4):
        assert seen_yaw[k] == pytest.approx(0.0, abs=1e-4)
    for k in range(4, 8):
        assert seen_yaw[k] == pytest.approx(180.0, abs=1e-4)

    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    d = mujoco.MjData(m)
    key_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_KEY, "default")
    assert key_id >= 0
    np.copyto(d.qpos, m.key_qpos[key_id])
    mujoco.mj_kinematics(m, d)
    mujoco.mj_collision(m, d)

    hinge_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, "seesaw_hinge")
    assert float(d.qpos[m.jnt_qposadr[hinge_id]]) == pytest.approx(0.0, abs=1e-6)

    fulcrum_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_fulcrum")
    by_lane = _athletes_by_lane(m)
    geom_to_lane = {g: lane for lane, gs in by_lane.items() for g in gs}

    bad_contacts = []
    for c in d.contact[: d.ncon]:
        if c.geom1 == fulcrum_id or c.geom2 == fulcrum_id:
            bad_contacts.append(("fulcrum", m.geom(c.geom1).name, m.geom(c.geom2).name))
        l1 = geom_to_lane.get(c.geom1)
        l2 = geom_to_lane.get(c.geom2)
        if l1 is not None and l2 is not None and l1 != l2:
            bad_contacts.append(("inter-lane", m.geom(c.geom1).name, m.geom(c.geom2).name))
    assert bad_contacts == [], f"unexpected default-pose contacts: {bad_contacts[:10]}"


def test_seesaw_collision_filters():
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    excl = _excluded(m)
    deck_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_deck")
    ground_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "ground")
    vis_ids = [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, n) for n in VISUAL_GEOMS]
    by_lane = _athletes_by_lane(m)
    assert sorted(by_lane.keys()) == list(range(8))

    for lane, geoms in by_lane.items():
        for a in geoms:
            assert _passes_filter(m, a, deck_id, excl), f"lane {lane} geom {m.geom(a).name} misses seesaw_deck"
            assert _passes_filter(m, a, ground_id, excl), f"lane {lane} geom {m.geom(a).name} misses ground"
            for v in vis_ids:
                assert not _passes_filter(m, a, v, excl), (
                    f"lane {lane} geom {m.geom(a).name} hits visual {m.geom(v).name}"
                )

    for l1, l2 in permutations(sorted(by_lane.keys()), 2):
        for a in by_lane[l1]:
            for b in by_lane[l2]:
                assert _passes_filter(m, a, b, excl), (
                    f"lane {l1} geom {m.geom(a).name} misses lane {l2} geom {m.geom(b).name}"
                )


def test_seesaw_tilts_smoothly_under_end_load():
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    d = mujoco.MjData(m)
    key_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_KEY, "default")
    np.copyto(d.qpos, m.key_qpos[key_id])

    plank_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_BODY, "seesaw_plank")
    deck_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_deck")
    hinge_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, "seesaw_hinge")
    fulcrum_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "seesaw_fulcrum")
    qadr = int(m.jnt_qposadr[hinge_id])

    # Apply pure Y-axis torque equivalent to ~600 N downward at +5.0 m end (tau_y = +3000 N*m)
    for _ in range(600):
        d.xfrc_applied[plank_id, 4] = 3000.0
        mujoco.mj_step(m, d)
        assert np.all(np.isfinite(d.qpos[qadr : qadr + 1]))
        assert np.all(np.isfinite(d.qvel))
        for c in d.contact[: d.ncon]:
            assert {c.geom1, c.geom2} != {deck_id, fulcrum_id}, "plank collided with fulcrum"

    tilt_deg = abs(math.degrees(float(d.qpos[qadr])))
    assert 2.0 < tilt_deg <= 6.8, f"expected smooth seesaw tilt in (2, 6.8] deg, got {tilt_deg:.2f}"
