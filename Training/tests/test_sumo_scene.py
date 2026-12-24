"""Event 12 Sumo Ring-Out: verify circular dohyo geometry, inward-facing ring origins, collision masks, and keyframe."""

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
SCENE_XML = ASSETS / "scene_sumo8_roster.xml"
LAYOUT_JSON = ASSETS / "sumo8_roster_layout.json"

VISUAL_GEOMS = {"sumo_rim", "sumo_center_ring"}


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


def test_sumo_dohyo_geometry_and_visual_geoms():
    assert SCENE_XML.exists()
    assert LAYOUT_JSON.exists()
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))

    dohyo_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "sumo_dohyo")
    ground_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "ground")
    assert dohyo_id >= 0
    assert ground_id >= 0

    assert m.geom_type[dohyo_id] == mujoco.mjtGeom.mjGEOM_CYLINDER
    assert float(m.geom_size[dohyo_id][0]) == pytest.approx(3.10, abs=1e-5)
    assert float(m.geom_size[dohyo_id][1]) == pytest.approx(0.50, abs=1e-5)
    assert float(m.geom_pos[dohyo_id][2] + m.geom_size[dohyo_id][1]) == pytest.approx(0.0, abs=1e-5)
    assert float(m.geom_pos[ground_id][2]) == pytest.approx(-1.00, abs=1e-5)

    for name in VISUAL_GEOMS:
        gid = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, name)
        assert gid >= 0, f"missing visual geom {name}"
        assert int(m.geom_contype[gid]) == 0
        assert int(m.geom_conaffinity[gid]) == 0


def test_sumo_ring_origins_face_inward_and_no_keyframe_contacts():
    layout = json.loads(LAYOUT_JSON.read_text())
    by_lane_origin = {}
    by_lane_yaw = {}
    for row in layout["lanes"]:
        lane = int(row["lane"])
        by_lane_origin[lane] = row["origin"]
        by_lane_yaw[lane] = float(row.get("yaw_deg", 0.0))

    assert sorted(by_lane_origin.keys()) == list(range(8))
    for k in range(8):
        ox, oy, oz = by_lane_origin[k]
        assert math.hypot(ox, oy) == pytest.approx(2.15, abs=1e-3)
        assert oz == pytest.approx(0.0, abs=1e-5)
        expected_yaw = float((k * 45 + 180) % 360)
        assert by_lane_yaw[k] == pytest.approx(expected_yaw, abs=1e-3)

    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    d = mujoco.MjData(m)
    key_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_KEY, "default")
    assert key_id >= 0
    np.copyto(d.qpos, m.key_qpos[key_id])
    mujoco.mj_kinematics(m, d)
    mujoco.mj_collision(m, d)

    by_lane = _athletes_by_lane(m)
    geom_to_lane = {g: lane for lane, gs in by_lane.items() for g in gs}
    inter_hits = []
    for c in d.contact[: d.ncon]:
        l1 = geom_to_lane.get(c.geom1)
        l2 = geom_to_lane.get(c.geom2)
        if l1 is not None and l2 is not None and l1 != l2:
            inter_hits.append((m.geom(c.geom1).name, m.geom(c.geom2).name))
    assert inter_hits == [], f"unexpected default-pose inter-lane contacts: {inter_hits[:10]}"


def test_sumo_collision_filters():
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    excl = _excluded(m)
    dohyo_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "sumo_dohyo")
    ground_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "ground")
    vis_ids = [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, n) for n in VISUAL_GEOMS]
    by_lane = _athletes_by_lane(m)
    assert sorted(by_lane.keys()) == list(range(8))

    for lane, geoms in by_lane.items():
        for a in geoms:
            assert _passes_filter(m, a, dohyo_id, excl), f"lane {lane} geom {m.geom(a).name} misses sumo_dohyo"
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
