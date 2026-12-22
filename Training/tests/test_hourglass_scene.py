"""Event 5 The Hourglass Chokepoint: verify generated MJCF walls, clearance, and crowd collision masks."""

from __future__ import annotations

import json
from itertools import permutations
from pathlib import Path

import mujoco
import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
SCENE_XML = ASSETS / "scene_hourglass8_roster.xml"
LAYOUT_JSON = ASSETS / "hourglass8_roster_layout.json"

EXPECTED_WALLS = {
    "funnel_w_in_pos",
    "funnel_w_in_neg",
    "funnel_w_throat_pos",
    "funnel_w_throat_neg",
    "funnel_w_out_pos",
    "funnel_w_out_neg",
}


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


def test_hourglass_walls_geometry_and_throat():
    assert SCENE_XML.exists()
    assert LAYOUT_JSON.exists()
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))

    walls = {m.geom(g).name: g for g in range(m.ngeom) if m.geom(g).name.startswith("funnel_w_")}
    assert set(walls.keys()) == EXPECTED_WALLS

    pos_id = walls["funnel_w_throat_pos"]
    neg_id = walls["funnel_w_throat_neg"]
    pos_y = float(m.geom_pos[pos_id][1])
    neg_y = float(m.geom_pos[neg_id][1])
    pos_half_t = float(m.geom_size[pos_id][1])
    neg_half_t = float(m.geom_size[neg_id][1])
    assert pos_half_t == pytest.approx(neg_half_t)

    clear_gap = (pos_y - neg_y) - (pos_half_t + neg_half_t)
    midpoint_y = 0.5 * (pos_y + neg_y)
    assert clear_gap == pytest.approx(1.60, abs=1e-4)
    assert midpoint_y == pytest.approx(-0.61, abs=1e-4)
    assert float(m.geom_size[pos_id][2]) * 2.0 == pytest.approx(0.85, abs=1e-4)

    # Confirm angled wing geoms use quat (not euler, which Unity's MjEngineTool.UnityEuler flips on Z)
    xml_text = SCENE_XML.read_text()
    for line in xml_text.splitlines():
        if 'name="funnel_w_' in line:
            assert "euler=" not in line, f"funnel geom must use quat, not euler: {line.strip()}"

    # Confirm true >< hourglass shape: wide at x≈4 and x≈23, narrow meeting the throat at x≈12 and x≈15
    d = mujoco.MjData(m)
    mujoco.mj_kinematics(m, d)

    def endpoints(name: str):
        gid = walls[name]
        pos = d.geom_xpos[gid]
        mat = d.geom_xmat[gid].reshape(3, 3)
        hx = float(m.geom_size[gid][0])
        return pos + mat[:, 0] * (-hx), pos + mat[:, 0] * hx

    in_pos_lo, in_pos_hi = endpoints("funnel_w_in_pos")
    in_neg_lo, in_neg_hi = endpoints("funnel_w_in_neg")
    out_pos_lo, out_pos_hi = endpoints("funnel_w_out_pos")
    out_neg_lo, out_neg_hi = endpoints("funnel_w_out_neg")

    assert float(in_pos_lo[1] - in_neg_lo[1]) > 9.5, "entry mouth (x≈4) must be wide"
    assert float(in_pos_hi[1] - in_neg_hi[1]) < 2.4, "entry funnel (x≈12) must narrow into throat"
    assert float(out_pos_lo[1] - out_neg_lo[1]) < 2.4, "exit funnel (x≈15) must start narrow at throat"
    assert float(out_pos_hi[1] - out_neg_hi[1]) > 9.5, "exit mouth (x≈23) must fan out wide"


def test_hourglass_default_keyframe_has_no_wall_contacts():
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    d = mujoco.MjData(m)
    key_id = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_KEY, "default")
    assert key_id >= 0
    np.copyto(d.qpos, m.key_qpos[key_id])
    mujoco.mj_kinematics(m, d)
    mujoco.mj_collision(m, d)

    wall_ids = {g for g in range(m.ngeom) if m.geom(g).name.startswith("funnel_w_")}
    athlete_geoms = set(g for gs in _athletes_by_lane(m).values() for g in gs)
    hits = [
        (m.geom(c.geom1).name, m.geom(c.geom2).name)
        for c in d.contact[: d.ncon]
        if (c.geom1 in wall_ids and c.geom2 in athlete_geoms)
        or (c.geom2 in wall_ids and c.geom1 in athlete_geoms)
    ]
    assert hits == [], f"unexpected default-pose wall contacts: {hits[:10]}"


def test_hourglass_wall_and_crowd_collision_filters():
    m = mujoco.MjModel.from_xml_path(str(SCENE_XML))
    excl = _excluded(m)
    wall_ids = [g for g in range(m.ngeom) if m.geom(g).name.startswith("funnel_w_")]
    by_lane = _athletes_by_lane(m)
    assert sorted(by_lane.keys()) == list(range(8))

    # Every athlete geom collides with every funnel wall
    for lane, geoms in by_lane.items():
        for a in geoms:
            for w in wall_ids:
                assert _passes_filter(m, a, w, excl), (
                    f"lane {lane} geom {m.geom(a).name} misses wall {m.geom(w).name}"
                )

    # Every athlete geom collides with every geom of every other lane's athletes (crowd contact enabled)
    for l1, l2 in permutations(sorted(by_lane.keys()), 2):
        for a in by_lane[l1]:
            for b in by_lane[l2]:
                assert _passes_filter(m, a, b, excl), (
                    f"lane {l1} geom {m.geom(a).name} misses lane {l2} geom {m.geom(b).name}"
                )
