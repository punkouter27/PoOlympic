"""Phase Z7 — multi-body meets: compose an 8-lane event scene where every lane can hold a different athlete body
(MATT, zombie, …) from the generated per-body robot MJCFs (assets/<body>.xml) and their default keyframes
(assets/scene_<body>.xml). Same scene layout as build_mjcf.compose_meet (lane prefixes L<k>_, lane collision bits +
crowd bits in event scenes, lane origins from the stadium venue, pedestals / shared beam / shaker platforms or floor /
props, cube pool), so an all-MATT lineup compiles to the identical model (checked by `--verify`).

Usage:  uv run python tools/compose_mixed.py pedestal8 matt,zombie,matt,zombie,matt,zombie,matt,zombie
        uv run python tools/compose_mixed.py --verify          (all-MATT pedestal8 == scene_pedestal8.xml)
        uv run python tools/compose_mixed.py track8 roster     (roster scene: MATT L<k>_ + zombie Z<k>_ in every lane)
        uv run python tools/compose_mixed.py --roster-all      (roster scenes for every event scene)
Roster scenes back the Unity menu: every lane holds every roster body of that scene (same lane collision bits, shared pedestal / props /
cubes); Unity's LaneLineup switches off the bodies not picked before MuJoCo compiles, leaving compose(scene, lineup) up to
name prefixes (checked by --verify).
Output: assets/scene_<scene>_<tag>.xml + <scene>_<tag>_layout.json   (tag = lineup, e.g. "mz" for alternating)
"""

from __future__ import annotations

import copy
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import mujoco
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import build_mjcf as B  # noqa: E402  (MATT profile: only the scene helpers / constants are used here)

ASSETS = ROOT / "assets"
ROSTER = ["matt", "zombie", "grandma", "kim", "tong", "grandpa"]  # = Unity MeetLineup.Roster (lower case)
# TONG unlocked Event 8 (2026-12-16, crawl_tong.onnx: tcrawl_sq2_v1 it 1199, 10/10 32.1-32.4 s, 100 % all fours)
# MAYA: brains trained 2026-12-24 (maya_rung0/2, crawl_maya, getup_maya) but still locked in RosterManifest until the
# Unity scenes and voices.json are rebuilt; prefix "Y" (M is MATT's) is reserved for its unlock
PREFIX_LETTER = {"matt": "L", "zombie": "Z", "grandma": "G", "kim": "K", "tong": "T", "grandpa": "P", "maya": "Y"}


def _shaker_floor16() -> dict:
    """5 Gust Gauntlet (16 athletes in two 2 x 4 blocks): 4.0 m x 5.0 m spring-mounted floor, scaled to 16 athletes (2.0 Hz)."""
    fl = B.shaker_floor()
    return {
        **fl,
        "mass": 16 * 150.0,
        "stiffness": 16 * 36300.0,
        "damping": 16 * 1160.0,
        "half": [2.0, 2.5],
        "pos": [float(fl["pos"][0]), -1.7, 0.0],
    }


def _pedestal_beam16() -> dict:
    """1 Iron Pedestal (16 athletes in 2 rows of 8 at x = 0 and x = -1.4): 2.4 m x 5.9 m shared beam."""
    bm = B.venue_box(1, "beam")
    return {"pos": [-0.7, float(bm["pos"][1]), 0.0], "half": [1.2, bm["half"][1]]}


def _turntable16_origins() -> list[tuple[float, float, float, float]]:
    """12 The 360 Turntable: inner ring of 8 (venue 12) + outer ring of 8 at r = 2.2 m staggered by 22.5 deg."""
    inner = B.venue_lane_origins(12, 3)
    cx = float(np.mean([o[0] for o in inner]))
    cy = float(np.mean([o[1] for o in inner]))
    outer = []
    for k in range(8):
        a = np.radians(90.0 - 45.0 * k - 22.5)
        outer.append((cx + 2.2 * float(np.cos(a)), cy + 2.2 * float(np.sin(a)), 0.0, 0.0))
    return [(float(o[0]), float(o[1]), float(o[2]), 0.0) for o in inner] + outer


def _rubble_props() -> list[dict]:
    """Event 15 Cross-Country Rubble: deterministic seeded mounds & slabs from poolympic.course_pcg across x = 3..26 m."""
    sys.path.insert(0, str(ROOT))
    from poolympic.course_pcg import generate_rubble_heightfield

    hf = generate_rubble_heightfield(8, 12, seed=42, roughness=0.95)
    props = []
    idx = 0
    for c in range(2, 10):
        x = 2.0 + c * 2.5
        for r in range(0, 8, 2):
            y = -4.2 + r * 1.2 + (0.45 if c % 2 else -0.25)
            h = float(0.035 + 0.065 * hf[r, c])
            props.append(
                {
                    "name": f"rubble_{idx:02d}",
                    "pos": [round(x, 3), round(y, 3), round(h * 0.5, 4)],
                    "size": [
                        round(0.45 + 0.25 * float(hf[r, c]), 3),
                        round(0.55 + 0.20 * float(hf[r, c]), 3),
                        round(h * 0.5, 4),
                    ],
                }
            )
            idx += 1
    return props


def _drop_props() -> list[dict]:
    """Event 16 The Platform Drop: stepped descent down 8 wide steps from an elevated launch deck + landing pad."""
    sys.path.insert(0, str(ROOT))
    from poolympic.course_pcg import generate_obstacles

    specs = generate_obstacles("drop", count=8, start_x=1.8, spacing=1.6, width_y=11.0, step_height=0.025)
    props = [{"name": "drop_start_deck", "pos": [-0.2, 0.0, 0.10], "size": [1.4, 5.5, 0.10]}]
    for s in specs:
        props.append(
            {"name": s.name, "pos": [round(v, 4) for v in s.center], "size": [round(v, 4) for v in s.half_size]}
        )
    props.append({"name": "drop_foam_pad", "pos": [16.8, 0.0, 0.02], "size": [2.8, 5.5, 0.02]})
    return props


def _drop_origins() -> list[tuple[float, float, float, float]]:
    """Event 16 start spots elevated onto the top platform deck (z = +0.20 m)."""
    raw = B.venue_lane_origins(16, 3)
    return [(float(o[0]), float(o[1]), 0.20, 0.0) for o in raw]


def _stairs_props() -> list[dict]:
    """Event 17 Stadium Stair Climb: 12 ascending steps (0.025 m risers) + summit platform."""
    sys.path.insert(0, str(ROOT))
    from poolympic.course_pcg import generate_obstacles

    specs = generate_obstacles("stairs", count=12, start_x=2.5, spacing=1.25, width_y=11.0, step_height=0.025)
    props = [
        {"name": s.name, "pos": [round(v, 4) for v in s.center], "size": [round(v, 4) for v in s.half_size]}
        for s in specs
    ]
    props.append({"name": "stair_summit", "pos": [19.2, 0.0, 0.15], "size": [2.0, 5.5, 0.15]})
    return props


def _hurdles_props() -> list[dict]:
    """Event 20 Low Hurdle Dash: 6 rows of 0.24 m hurdles across a 30 m sprint lane."""
    sys.path.insert(0, str(ROOT))
    from poolympic.course_pcg import generate_obstacles

    specs = generate_obstacles("hurdles", count=6, start_x=5.0, spacing=3.8, width_y=11.0, step_height=0.24)
    return [
        {"name": s.name, "pos": [round(v, 4) for v in s.center], "size": [round(v, 4) for v in s.half_size]}
        for s in specs
    ]


def _sandpit_props() -> list[dict]:
    """Event 21 The Sandpit Long Jump: flush takeoff board at x = 14 m + cushioned landing sandpit (x = 14.5..24.5 m)."""
    return [
        {"name": "takeoff_board", "pos": [14.0, 0.0, 0.015], "size": [0.22, 5.5, 0.015]},
        {"name": "sandpit_pad", "pos": [19.5, 0.0, 0.03], "size": [5.0, 5.5, 0.03]},
    ]


def _hourglass_props() -> list[dict]:
    """Event 5 The Hourglass Chokepoint: 6 low-friction 0.85 m walls funneling all 8 lanes (cy = -0.61) into a 1.60 m x 3.0 m throat."""
    import math

    cy = -0.61
    half_thick = 0.15
    entry_half = 5.10
    throat_half = 0.80
    half_z = 0.425
    z = 0.425
    friction = [0.15, 0.005, 0.0001]
    dx = 8.0
    dy = entry_half - throat_half  # 4.30
    mid_y = 0.5 * (entry_half + throat_half)  # 2.95
    theta_rad = math.atan2(dy, dx)
    q_pos = [round(math.cos(0.5 * theta_rad), 6), 0.0, 0.0, round(math.sin(0.5 * theta_rad), 6)]
    q_neg = [round(math.cos(0.5 * theta_rad), 6), 0.0, 0.0, round(-math.sin(0.5 * theta_rad), 6)]
    half_len = round(0.5 * math.hypot(dx, dy) + 0.05, 3)
    off_x = round(half_thick * math.sin(theta_rad), 4)
    off_y = round(half_thick * math.cos(theta_rad), 4)
    return [
        {
            "name": "funnel_w_in_pos",
            "pos": [round(8.0 + off_x, 4), round(cy + mid_y + off_y, 4), z],
            "size": [half_len, half_thick, half_z],
            "quat": q_neg,
            "friction": friction,
        },
        {
            "name": "funnel_w_in_neg",
            "pos": [round(8.0 + off_x, 4), round(cy - mid_y - off_y, 4), z],
            "size": [half_len, half_thick, half_z],
            "quat": q_pos,
            "friction": friction,
        },
        {
            "name": "funnel_w_throat_pos",
            "pos": [13.50, round(cy + throat_half + half_thick, 4), z],
            "size": [1.55, half_thick, half_z],
            "friction": friction,
        },
        {
            "name": "funnel_w_throat_neg",
            "pos": [13.50, round(cy - throat_half - half_thick, 4), z],
            "size": [1.55, half_thick, half_z],
            "friction": friction,
        },
        {
            "name": "funnel_w_out_pos",
            "pos": [round(19.0 - off_x, 4), round(cy + mid_y + off_y, 4), z],
            "size": [half_len, half_thick, half_z],
            "quat": q_pos,
            "friction": friction,
        },
        {
            "name": "funnel_w_out_neg",
            "pos": [round(19.0 - off_x, 4), round(cy - mid_y - off_y, 4), z],
            "size": [half_len, half_thick, half_z],
            "quat": q_neg,
            "friction": friction,
        },
    ]


def _seesaw_origins() -> list[tuple[float, float, float, float]]:
    """Event 10 The Seesaw Bridge: 4 West facing +x (yaw=0) and 4 East facing -x (yaw=180), symmetric about x=6.0 m."""
    return [
        (1.0, 0.60, 0.0, 0.0),
        (1.0, -0.60, 0.0, 0.0),
        (2.2, 0.56, 0.0, 0.0),
        (2.2, -0.56, 0.0, 0.0),
        (9.8, 0.56, 0.0, 180.0),
        (9.8, -0.56, 0.0, 180.0),
        (11.0, 0.60, 0.0, 180.0),
        (11.0, -0.60, 0.0, 180.0),
    ]


def _seesaw_props() -> list[dict]:
    """Static fulcrum pier centered under the seesaw hinge with clearance for ±8 deg tilt."""
    return [
        {"name": "seesaw_fulcrum", "pos": [6.0, 0.0, -0.80], "size": [0.35, 1.15, 0.50]},
    ]


def _seesaw_plank() -> dict:
    """Hinged rigid plank (12.0 m x 2.10 m x 0.18 m, top at z=0) rotating about the Y axis at x=6.0 m."""
    length, width, height = 12.0, 2.10, 0.18
    mass = 240.0
    ixx = mass * (width * width + height * height) / 12.0
    iyy = mass * (length * length + height * height) / 12.0
    izz = mass * (length * length + width * width) / 12.0
    return {
        "name": "seesaw_plank",
        "joint": "seesaw_hinge",
        "pos": [6.0, 0.0, -0.09],
        "half": [length * 0.5, width * 0.5, height * 0.5],
        "mass": mass,
        "diaginertia": [round(ixx, 4), round(iyy, 4), round(izz, 4)],
        "range": [-6.5, 6.5],
        "stiffness": 48000.0,
        "damping": 9500.0,
        "visuals": [
            {"name": "seesaw_zone_west", "pos": [-5.1, 0.0, 0.002], "size": [0.90, 1.055, 0.091]},
            {"name": "seesaw_zone_east", "pos": [5.1, 0.0, 0.002], "size": [0.90, 1.055, 0.091]},
            {"name": "seesaw_center_stripe", "pos": [0.0, 0.0, 0.002], "size": [0.14, 1.058, 0.092]},
        ],
    }


def _sumo_origins() -> list[tuple[float, float, float, float]]:
    """Event 12 Sumo Ring-Out: 8 spots on a 2.15 m ring around (0, 0), all facing straight inward."""
    import math

    out = []
    for k in range(8):
        ang = math.radians(k * 45.0)
        yaw = float((k * 45 + 180) % 360)
        out.append((round(2.15 * math.cos(ang), 4), round(2.15 * math.sin(ang), 4), 0.0, yaw))
    return out


def _sumo_props() -> list[dict]:
    """Circular dohyo platform (r=3.10 m, top at z=0, ground at z=-1.00) plus visual-only rim and center core ring."""
    return [
        {"name": "sumo_dohyo", "type": "cylinder", "pos": [0.0, 0.0, -0.50], "size": [3.10, 0.50]},
        {
            "name": "sumo_rim",
            "type": "cylinder",
            "pos": [0.0, 0.0, -0.50],
            "size": [3.16, 0.495],
            "contype": "0",
            "conaffinity": "0",
        },
        {
            "name": "sumo_center_ring",
            "type": "cylinder",
            "pos": [0.0, 0.0, -0.002],
            "size": [1.15, 0.005],
            "contype": "0",
            "conaffinity": "0",
        },
    ]


def _tug_origins() -> list[tuple[float, float, float, float]]:
    """Event 16 4v4 Tug-of-War: 4 Team Blue (West, facing -x) and 4 Team Red (East, facing +x), staggered along Y."""
    return [
        (-2.6, 0.55, 0.0, 180.0),
        (-3.7, -0.55, 0.0, 180.0),
        (-4.8, 0.55, 0.0, 180.0),
        (-5.9, -0.55, 0.0, 180.0),
        (2.6, 0.55, 0.0, 0.0),
        (3.7, -0.55, 0.0, 0.0),
        (4.8, 0.55, 0.0, 0.0),
        (5.9, -0.55, 0.0, 0.0),
    ]


def _tug_props() -> list[dict]:
    """Visual court markers for Event 16 4v4 Tug-of-War (all non-colliding so PrimalNoSlip feet grip clean ground)."""
    return [
        {
            "name": "tug_zone_blue",
            "pos": [-4.8, 0.0, 0.003],
            "size": [2.20, 1.55, 0.003],
            "contype": "0",
            "conaffinity": "0",
        },
        {
            "name": "tug_zone_red",
            "pos": [4.8, 0.0, 0.003],
            "size": [2.20, 1.55, 0.003],
            "contype": "0",
            "conaffinity": "0",
        },
        {
            "name": "tug_line_blue",
            "pos": [-2.6, 0.0, 0.006],
            "size": [0.06, 1.65, 0.005],
            "contype": "0",
            "conaffinity": "0",
        },
        {
            "name": "tug_line_red",
            "pos": [2.6, 0.0, 0.006],
            "size": [0.06, 1.65, 0.005],
            "contype": "0",
            "conaffinity": "0",
        },
        {
            "name": "tug_center_line",
            "pos": [0.0, 0.0, 0.007],
            "size": [0.08, 1.75, 0.006],
            "contype": "0",
            "conaffinity": "0",
        },
        {
            "name": "tug_post_n",
            "type": "cylinder",
            "pos": [0.0, 1.75, 0.70],
            "size": [0.10, 0.70],
            "contype": str(B.ALL_BITS),
            "conaffinity": str(B.ALL_BITS),
        },
        {
            "name": "tug_post_s",
            "type": "cylinder",
            "pos": [0.0, -1.75, 0.70],
            "size": [0.10, 0.70],
            "contype": str(B.ALL_BITS),
            "conaffinity": str(B.ALL_BITS),
        },
    ]


def _tug_rig() -> dict:
    """Sliding center carriage with dual capstan wrapping drums (MuJoCo 4.2.0 capstan friction + tensionref='mean')."""
    return {
        "name": "tug_knot",
        "joint": "tug_slide",
        "range": [-4.8, 4.8],
        "mass": 14.0,
        "diaginertia": [2.0, 2.0, 2.0],
        "damping": 24.0,
        "capstan_x": 0.85,
        "capstan_z": 0.85,
        "capstan_r": 0.10,
        "capstan_mu": 0.22,
        "stiffness": 260.0,
        "tendon_damping": 22.0,
        "width": 0.020,
    }


SCENES = {  # scene -> the build_mjcf.compose_meet arguments of that event scene (callables: read from the venues)
    "meet8": dict(),  # G6 testbed (Testbed_Rung1): 1.22 m lanes, no venue, lane isolation
    "pedestal8": dict(event=1, pedestal_h=B.PEDESTAL_H, beam=lambda: B.venue_box(1, "beam"), crowd=True),
    "track8": dict(event=22, park_offset=(0.0, -30.0, 0.0), crowd=True),
    "crawl8": dict(
        event=8, park_offset=(0.0, -30.0, 0.0), crowd=True
    ),  # all 5 roster bodies crawl (crawl_tong.onnx added 2026-12-16)
    "turntable8": dict(event=12, crowd=True),
    "crab8": dict(event=10, yaw=90.0, park_offset=(0.0, -30.0, 0.0), props=B.crab_rails, crowd=True),
    "shaker8": dict(event=5, park_offset=(0.0, -30.0, 0.0), shaker=B.shaker_floor, crowd=True),
    "slalom8": dict(event=11, park_offset=(0.0, -30.0, 0.0), props=B.slalom_poles, crowd=True),
    # 16-athlete crowd scenes (2026-11-12): 2 rows of 8 (row 1 = venue lanes 0-7, row 2 shifted back by row_offset)
    "pedestal16": dict(
        event=1, lanes=16, row_offset=(-1.4, 0.0, 0.0), pedestal_h=B.PEDESTAL_H, beam=_pedestal_beam16, crowd=True
    ),
    "shaker16": dict(
        event=5,
        lanes=16,
        row_offset=(0.0, -2.6, 0.0),
        park_offset=(0.0, -30.0, 0.0),
        shaker=_shaker_floor16,
        crowd=True,
    ),
    "crawl16": dict(event=8, lanes=16, row_offset=(-2.2, 0.0, 0.0), park_offset=(0.0, -30.0, 0.0), crowd=True),
    "track16": dict(event=22, lanes=16, row_offset=(-2.4, 0.0, 0.0), park_offset=(0.0, -30.0, 0.0), crowd=True),
    "inverted16": dict(event=22, lanes=16, row_offset=(2.4, 0.0, 0.0), park_offset=(0.0, -30.0, 0.0), crowd=True),
    "crab16": dict(
        event=10,
        lanes=16,
        yaw=90.0,
        row_offset=(0.0, 2.0, 0.0),
        park_offset=(0.0, -30.0, 0.0),
        props=B.crab_rails,
        crowd=True,
    ),
    "slalom16": dict(
        event=11, lanes=16, row_offset=(-2.0, 0.0, 0.0), park_offset=(0.0, -30.0, 0.0), props=B.slalom_poles, crowd=True
    ),
    "turntable16": dict(lanes=16, origins=_turntable16_origins, crowd=True),
    # The 5 newly built retained catalog events (15, 16, 17, 20, 21 — powered by course_pcg & landing pads)
    "rubble8": dict(event=15, park_offset=(0.0, -30.0, 0.0), props=_rubble_props, crowd=True),
    "drop8": dict(origins=_drop_origins, park_offset=(0.0, -30.0, 0.0), props=_drop_props, crowd=True),
    "stairs8": dict(event=17, park_offset=(0.0, -30.0, 0.0), props=_stairs_props, crowd=True),
    "hurdles8": dict(event=20, park_offset=(0.0, -30.0, 0.0), props=_hurdles_props, crowd=True),
    "sandpit8": dict(event=21, park_offset=(0.0, -30.0, 0.0), props=_sandpit_props, crowd=True),
    "hourglass8": dict(event=22, park_offset=(0.0, -30.0, 0.0), props=_hourglass_props, crowd=True),
    "seesaw8": dict(
        origins=_seesaw_origins,
        drop=1.30,
        park_offset=(0.0, -30.0, 0.0),
        props=_seesaw_props,
        seesaw=_seesaw_plank,
        crowd=True,
    ),
    "sumo8": dict(
        origins=_sumo_origins,
        drop=1.00,
        park_offset=(0.0, -30.0, 0.0),
        props=_sumo_props,
        crowd=True,
    ),
    "tug8": dict(
        origins=_tug_origins,
        park_offset=(0.0, -30.0, 0.0),
        props=_tug_props,
        tug=_tug_rig,
        crowd=True,
    ),
}


def lanes_of(scene: str) -> int:
    """Athlete lanes of a scene: 8, or its "lanes" entry (the 16-athlete scenes)."""
    return int(SCENES[scene].get("lanes", 8))


def two_rows_origins(origins: list[np.ndarray], lanes: int, row_offset: tuple[float, float, float]) -> list[np.ndarray]:
    """2 rows of 8: lanes 0..7 keep the venue's 8 spots, lanes 8..15 sit behind them shifted by `row_offset`."""
    if lanes == len(origins):
        return origins
    assert lanes == 2 * len(origins), f"expected {2 * len(origins)} lanes for 2 rows, got {lanes}"
    shift = np.asarray(row_offset, float)
    return list(origins) + [np.asarray(o, float) + shift for o in origins]


# 16-athlete crowd scenes. shift_bits + crowd_bits spend 3 bits per lane (upper k, legs 8 + k, crowd 16 + k): 8 lanes
# fill 24 of the 32 contype / conaffinity bits. wide_bits spends 1 per lane and 1 shared bit, with the same contacts:
#   athlete k owns bit k (bits 0-15 = ALL_BITS: ground, props and cubes meet every part of every athlete, as before)
#   and has every OTHER athlete's bit in its conaffinity -> any part meets any part of another athlete (crowd),
#   never a part of itself; its leg geoms (asset bits 256 / 256) also carry WIDE_LEG both ways -> leg meets leg
#   inside one athlete, as in its training scene. Upper-body geoms (asset bits 1 / 0) get nothing more.
WIDE_LANES = 16
WIDE_LEG = 1 << 16
WIDE_ALL = (1 << WIDE_LANES) - 1


def wide_bits(ct: int, ca: int, lane: int) -> tuple[int, int]:
    """Asset (lane-0) collision bits -> athlete `lane` of a 16-athlete crowd scene."""
    assert (ct, ca) in ((1, 0), (256, 256)), f"unknown asset collision bits {ct} / {ca}"
    assert 0 <= lane < WIDE_LANES
    own, leg = 1 << lane, WIDE_LEG if ct == 256 else 0
    return own | leg, (WIDE_ALL & ~own) | leg


def shift_bits(v: int, k: int) -> int:
    """Lane-0 collision bits -> lane k: upper-body byte (bit 0) and leg byte (bit 8) both move by k."""
    return ((v & 0xFF) << k) | (((v >> 8) & 0xFF) << (k + 8))


def body_parts(body: str):
    """(pelvis element, actuator elements, contact excludes, athlete default qpos) of a generated robot MJCF."""
    robot = ET.parse(ASSETS / f"{body}.xml").getroot()
    pelvis = robot.find("worldbody/body")
    acts = list(robot.find("actuator"))
    excl = list(robot.find("contact")) if robot.find("contact") is not None else []
    scene = mujoco.MjModel.from_xml_path(str(ASSETS / f"scene_{body}.xml"))
    root = scene.joint("root").id
    last = [j for j in range(scene.njnt) if not scene.joint(j).name.startswith("cube")][-1]
    nq = scene.jnt_qposadr[last] + 1 - scene.jnt_qposadr[root]
    qdef = scene.key("default").qpos[scene.jnt_qposadr[root] : scene.jnt_qposadr[root] + nq].copy()
    return pelvis, acts, excl, qdef


def roster_of(scene: str) -> list[str]:
    """Bodies every lane of the scene's roster scene holds (the bodies that have a brain for its event)."""
    return list(SCENES[scene].get("roster", ROSTER))


def athlete_prefix(lane: int, body: str, roster: bool) -> str:
    """L<k>_ for MATT and for any body in a one-body-per-lane scene; <B><k>_ (Z<k>_, G<k>_, P<k>_ …) for the other
    roster bodies."""
    return B.lane_prefix(lane) if not roster or body == "matt" else f"{PREFIX_LETTER[body]}{lane}_"


def _quat_mul(a: np.ndarray, b: np.ndarray) -> np.ndarray:
    w1, x1, y1, z1 = a
    w2, x2, y2, z2 = b
    return np.array(
        [
            w1 * w2 - x1 * x2 - y1 * y2 - z1 * z2,
            w1 * x2 + x1 * w2 + y1 * z2 - z1 * y2,
            w1 * y2 - x1 * z2 + y1 * w2 + z1 * x2,
            w1 * z2 + x1 * y2 - y1 * x2 + z1 * w2,
        ]
    )


def compose(scene: str, lineup: list) -> tuple[str, dict]:
    """lineup: one body per lane, or a list of bodies per lane (roster scene)."""
    sc = SCENES[scene]
    ped_h, crowd = sc.get("pedestal_h", 0.0), sc.get("crowd", False)
    shaker = sc["shaker"]() if callable(sc.get("shaker")) else sc.get("shaker")
    beam = sc["beam"]() if "beam" in sc else None
    seesaw = sc["seesaw"]() if callable(sc.get("seesaw")) else sc.get("seesaw")
    tug = sc["tug"]() if callable(sc.get("tug")) else sc.get("tug")
    props = sc["props"]() if "props" in sc else []
    park_offset = np.asarray(sc.get("park_offset", (0.0, 0.0, 0.0)), float)
    if "origins" in sc:
        raw_origins = sc["origins"]() if callable(sc["origins"]) else sc["origins"]
        origins = [np.asarray(o[:3], float) for o in raw_origins]
        yaws = [float(o[3]) if len(o) > 3 else 0.0 for o in raw_origins]
    elif "event" in sc:
        origins = two_rows_origins(
            B.venue_lane_origins(sc["event"], 3, sc.get("yaw", 0.0)),
            len(lineup),
            sc.get("row_offset", (-2.2, 0.0, 0.0)),
        )
        yaws = [0.0] * len(lineup)
    else:
        origins = [B.lane_origin(k) for k in range(len(lineup))]
        yaws = [0.0] * len(lineup)
    root = ET.Element("mujoco", {"model": f"{scene}_mixed"})
    B.option_block(root)
    wb = ET.SubElement(root, "worldbody")
    ET.SubElement(wb, "light", {"name": "sun", "pos": "0 0 5", "dir": "0 0 -1", "directional": "true"})
    ground = {
        "name": "ground",
        "type": "plane",
        "size": "0 0 0.05",
        "contype": str(B.ALL_BITS),
        "conaffinity": str(B.ALL_BITS),
        "condim": "3",
        "friction": B.vec(B.GROUND_FRICTION),
    }
    drop = sc.get("drop", 0.0) or ped_h or (shaker["h"] if shaker else 0.0)
    if drop:
        ground["pos"] = B.vec([0, 0, -drop])
    ET.SubElement(wb, "geom", ground)
    for pr in props:
        attrs = {
            "name": pr["name"],
            "type": pr.get("type", "box"),
            "pos": B.vec(pr["pos"]),
            "size": B.vec(pr["size"]),
            "contype": str(pr.get("contype", B.ALL_BITS)),
            "conaffinity": str(pr.get("conaffinity", B.ALL_BITS)),
            "condim": "3",
            "friction": B.vec(pr["friction"]) if "friction" in pr else B.vec(B.GROUND_FRICTION),
        }
        if "quat" in pr:
            attrs["quat"] = B.vec(pr["quat"])
        if "euler" in pr:
            attrs["euler"] = B.vec(pr["euler"])
        ET.SubElement(wb, "geom", attrs)
    contact = ET.Element("contact")
    tendon = ET.Element("tendon")
    actuator = ET.Element("actuator")
    lanes = []
    wide = len(lineup) > B.N_LANES  # more athletes than the 3-bits-per-lane scheme holds
    assert not wide or crowd, "more than 8 lanes: crowd scenes only (wide_bits)"
    key_qpos = B.stage_shared(wb, ped_h, shaker, beam)  # = build_mjcf.compose_meet's stage (shared beam / floor)
    if seesaw:
        sb = ET.SubElement(wb, "body", {"name": seesaw["name"], "pos": B.vec(seesaw["pos"])})
        ET.SubElement(
            sb,
            "inertial",
            {"pos": "0 0 0", "mass": B.f(seesaw["mass"]), "diaginertia": B.vec(seesaw["diaginertia"])},
        )
        ET.SubElement(
            sb,
            "joint",
            {
                "name": seesaw["joint"],
                "type": "hinge",
                "pos": "0 0 0",
                "axis": "0 1 0",
                "limited": "true",
                "range": B.vec(seesaw["range"]),
                "stiffness": B.f(seesaw["stiffness"]),
                "damping": B.f(seesaw["damping"]),
            },
        )
        ET.SubElement(
            sb,
            "geom",
            {
                "name": "seesaw_deck",
                "type": "box",
                "pos": "0 0 0",
                "size": B.vec(seesaw["half"]),
                "contype": str(B.ALL_BITS),
                "conaffinity": str(B.ALL_BITS),
                "condim": "3",
                "friction": B.vec(B.GROUND_FRICTION),
            },
        )
        for vis in seesaw.get("visuals", []):
            ET.SubElement(
                sb,
                "geom",
                {
                    "name": vis["name"],
                    "type": "box",
                    "pos": B.vec(vis["pos"]),
                    "size": B.vec(vis["size"]),
                    "contype": "0",
                    "conaffinity": "0",
                },
            )
        key_qpos.append(np.zeros(1))
    if tug:
        cx = float(tug["capstan_x"])
        cz = float(tug["capstan_z"])
        cr = float(tug["capstan_r"])
        tb = ET.SubElement(wb, "body", {"name": tug["name"], "pos": "0 0 0"})
        ET.SubElement(
            tb,
            "inertial",
            {"pos": "0 0 0", "mass": B.f(tug["mass"]), "diaginertia": B.vec(tug["diaginertia"])},
        )
        ET.SubElement(
            tb,
            "joint",
            {
                "name": tug["joint"],
                "type": "slide",
                "pos": "0 0 0",
                "axis": "1 0 0",
                "limited": "true",
                "range": B.vec(tug["range"]),
                "damping": B.f(tug["damping"]),
            },
        )
        ET.SubElement(
            tb,
            "geom",
            {
                "name": "tug_drum",
                "type": "cylinder",
                "pos": B.vec([0.0, 0.0, cz]),
                "size": B.vec([0.16, 0.48]),
                "contype": str(B.ALL_BITS),
                "conaffinity": str(B.ALL_BITS),
            },
        )
        ET.SubElement(
            tb,
            "geom",
            {
                "name": "tug_capstan_w",
                "type": "cylinder",
                "pos": B.vec([-cx, 0.0, cz]),
                "size": B.vec([cr, 0.45]),
                "contype": "0",
                "conaffinity": "0",
            },
        )
        ET.SubElement(
            tb,
            "geom",
            {
                "name": "tug_capstan_e",
                "type": "cylinder",
                "pos": B.vec([cx, 0.0, cz]),
                "size": B.vec([cr, 0.45]),
                "contype": "0",
                "conaffinity": "0",
            },
        )
        ET.SubElement(
            tb,
            "geom",
            {
                "name": "tug_flag_pole",
                "type": "cylinder",
                "pos": B.vec([0.0, 0.0, 1.55]),
                "size": B.vec([0.03, 0.70]),
                "contype": "0",
                "conaffinity": "0",
            },
        )
        ET.SubElement(
            tb,
            "geom",
            {
                "name": "tug_flag_ribbon",
                "type": "box",
                "pos": B.vec([0.0, 0.0, 2.05]),
                "size": B.vec([0.05, 0.28, 0.22]),
                "contype": "0",
                "conaffinity": "0",
            },
        )
        ET.SubElement(tb, "site", {"name": "tug_knot_c", "pos": B.vec([0.0, 0.0, cz]), "size": "0.04"})
        ET.SubElement(tb, "site", {"name": "tug_side_wn", "pos": B.vec([-cx, cr + 0.08, cz]), "size": "0.02"})
        ET.SubElement(tb, "site", {"name": "tug_side_ws", "pos": B.vec([-cx, -(cr + 0.08), cz]), "size": "0.02"})
        ET.SubElement(tb, "site", {"name": "tug_side_en", "pos": B.vec([cx, cr + 0.08, cz]), "size": "0.02"})
        ET.SubElement(tb, "site", {"name": "tug_side_es", "pos": B.vec([cx, -(cr + 0.08), cz]), "size": "0.02"})
        key_qpos.append(np.zeros(1))
    for k, bodies in enumerate(lineup):
        roster = not isinstance(bodies, str)  # roster scene: every roster body in this lane
        bodies = list(bodies) if roster else [bodies]
        p, o, yaw = B.lane_prefix(k), np.asarray(origins[k], float), yaws[k]
        key_qpos += B.stage_lane(wb, p, o, ped_h, shaker, beam)
        qz = np.array([np.cos(np.radians(yaw) / 2.0), 0.0, 0.0, np.sin(np.radians(yaw) / 2.0)])
        for body in bodies:
            p = athlete_prefix(k, body, roster)
            pelvis, acts, excl, qdef = body_parts(body)
            pelvis = copy.deepcopy(pelvis)
            for el in pelvis.iter():
                if "name" in el.attrib:
                    el.set("name", p + el.get("name"))
                if el.tag == "geom":
                    if wide:  # roster bodies of one lane share its bit: never collide
                        ct, ca = wide_bits(int(el.get("contype")), int(el.get("conaffinity")), k)
                    else:
                        ct, ca = shift_bits(int(el.get("contype")), k), shift_bits(int(el.get("conaffinity")), k)
                        if crowd:  # roster bodies of one lane share its crowd bit: never collide
                            ct, ca = B.crowd_bits(ct, ca, k)
                    el.set("contype", str(ct))
                    el.set("conaffinity", str(ca))
            pelvis.set("pos", B.vec(np.array([float(x) for x in pelvis.get("pos").split()]) + o))
            if tug:
                import math

                anchor_body = pelvis.find(f".//body[@name='{p}chest']")
                if anchor_body is None:
                    anchor_body = pelvis.find(f".//body[@name='{p}torso']")
                if anchor_body is None:
                    anchor_body = pelvis
                ET.SubElement(anchor_body, "site", {"name": f"{p}tug_anchor", "pos": "0 0 0.05", "size": "0.03"})
                side_ew = "w" if float(o[0]) < 0.0 else "e"
                side_ns = "n" if float(o[1]) >= 0.0 else "s"
                rest_len = (
                    math.hypot(abs(float(o[0])) - float(tug["capstan_x"]), abs(float(o[1])))
                    + float(tug["capstan_x"])
                    + 0.30
                )
                sp = ET.SubElement(
                    tendon,
                    "spatial",
                    {
                        "name": f"{p}tug_rope",
                        "limited": "true",
                        "range": f"0 {B.f(rest_len)}",
                        "stiffness": B.f(tug["stiffness"]),
                        "damping": B.f(tug["tendon_damping"]),
                        "width": B.f(tug["width"]),
                        "tensionref": "mean",
                    },
                )
                ET.SubElement(sp, "site", {"site": f"{p}tug_anchor"})
                ET.SubElement(
                    sp,
                    "geom",
                    {
                        "geom": f"tug_capstan_{side_ew}",
                        "sidesite": f"tug_side_{side_ew}{side_ns}",
                        "capstan": B.f(tug["capstan_mu"]),
                    },
                )
                ET.SubElement(sp, "site", {"site": "tug_knot_c"})
            wb.append(pelvis)
            for e in excl:
                ET.SubElement(contact, "exclude", {"body1": p + e.get("body1"), "body2": p + e.get("body2")})
            for a in acts:
                a = copy.deepcopy(a)
                a.set("name", p + a.get("name"))
                a.set("joint", p + a.get("joint"))
                actuator.append(a)
            q = qdef.copy()
            q[0:3] += o
            if abs(yaw) > 1e-6:
                q[3:7] = _quat_mul(qz, q[3:7])
            key_qpos.append(q)
            row = {"lane": k, "prefix": p, "body": body, "origin": o.tolist(), "cubes": [2 * k, 2 * k + 1]}
            if abs(yaw) > 1e-6:
                row["yaw_deg"] = yaw
            lanes.append(row)
    inertia = B.CUBE_MASS * (2 * B.CUBE_HALF) ** 2 / 6.0
    n_cubes = max(B.N_CUBES_MEET, 2 * len(lineup))  # 2 per lane
    for i in range(n_cubes):
        park = B.cube_park_pos(i) - [0, 0, drop] + park_offset
        cb = ET.SubElement(wb, "body", {"name": f"cube{i}", "pos": B.vec(park)})
        ET.SubElement(cb, "inertial", {"pos": "0 0 0", "mass": B.f(B.CUBE_MASS), "diaginertia": B.vec([inertia] * 3)})
        ET.SubElement(cb, "freejoint", {"name": f"cube{i}_free"})
        ET.SubElement(
            cb,
            "geom",
            {
                "name": f"cube{i}_geom",
                "type": "box",
                "size": B.vec([B.CUBE_HALF] * 3),
                "contype": str(B.ALL_BITS),
                "conaffinity": str(B.ALL_BITS),
                "condim": "3",
                "friction": f"{B.f(B.CUBE_FRICTION)} 0.005 0.0001",
            },
        )
        key_qpos.append(np.concatenate([park, [1, 0, 0, 0]]))
    if len(tendon) > 0:
        root.append(tendon)
    root.append(contact)
    root.append(actuator)
    kf = ET.SubElement(root, "keyframe")
    ET.SubElement(kf, "key", {"name": "default", "qpos": B.vec(np.concatenate(key_qpos))})
    layout = {
        "n_lanes": len(lineup),
        "lane_width": B.LANE_WIDTH,
        "n_cubes": n_cubes,
        "lanes": lanes,
        "pedestal_h": ped_h,
        "crowd": crowd,
        "lineup": lineup,
        "note": "lane k: names prefixed L<k>_, athlete body per lane (assets/<body>.xml), pelvis shifted by origin",
    }
    B.stage_layout(layout, shaker, beam)
    if seesaw:
        layout["seesaw"] = seesaw
    if tug:
        layout["tug"] = tug
    if props:
        layout["props"] = [
            {"name": pr["name"], "pos": np.asarray(pr["pos"], float).tolist(), "size": list(pr["size"])} for pr in props
        ]
    return B.indent(root), layout


def tag_of(lineup: list) -> str:
    if not isinstance(lineup[0], str):
        return "roster"
    return "".join(b[0] for b in lineup) if len(set(lineup)) > 1 else lineup[0]


def verify() -> int:
    """Every all-MATT composition must compile to the model of the existing scene_<scene>.xml (per-lane fingerprints,
    world props, keyframe, sizes)."""
    from poolympic.fingerprint import canonical_bytes, fingerprint

    ok_all = True
    for scene in SCENES:
        if not (ASSETS / f"scene_{scene}.xml").exists():  # composed-only scene (no base scene_<scene>.xml)
            continue
        xml, _ = compose(scene, ["matt"] * 8)
        a = mujoco.MjModel.from_xml_string(xml)
        b = mujoco.MjModel.from_xml_path(str(ASSETS / f"scene_{scene}.xml"))
        same = all(
            canonical_bytes(fingerprint(a, f"L{k}_", f"cube{2 * k}"))
            == canonical_bytes(fingerprint(b, f"L{k}_", f"cube{2 * k}"))
            for k in range(8)
        )
        same &= np.array_equal(a.key("default").qpos, b.key("default").qpos) and (a.nq, a.nu, a.ngeom) == (
            b.nq,
            b.nu,
            b.ngeom,
        )
        world = lambda m: sorted(
            (m.geom(g).name, tuple(np.round(m.geom_pos[g], 9)), tuple(np.round(m.geom_size[g], 9)))
            for g in range(m.ngeom)
            if m.geom_bodyid[g] == 0
        )
        same &= world(a) == world(b)
        print(f"all-MATT compose == scene_{scene}.xml:", "PASS" if same else "FAIL")
        ok_all &= same
    return 0 if ok_all else 1


def verify_roster() -> int:
    """Every athlete of every roster scene == the same body in that lane of a one-body-per-lane composition
    (per-lane fingerprint incl. its cube slot): switching the other bodies off leaves exactly compose(scene, lineup)."""
    from poolympic.fingerprint import canonical_bytes, fingerprint

    ok_all = True
    for scene in SCENES:
        n = lanes_of(scene)
        xml, _ = compose(scene, [roster_of(scene)] * n)
        r = mujoco.MjModel.from_xml_string(xml)
        for body in roster_of(scene):
            m = mujoco.MjModel.from_xml_string(compose(scene, [[body]] * n)[0])  # same prefixes, one body per lane
            same = all(
                canonical_bytes(fingerprint(r, athlete_prefix(k, body, True), f"cube{2 * k}"))
                == canonical_bytes(fingerprint(m, athlete_prefix(k, body, True), f"cube{2 * k}"))
                for k in range(n)
            )
            print(f"roster {scene} {body}:", "PASS" if same else "FAIL")
            ok_all &= same
    return 0 if ok_all else 1


def main(argv: list[str]) -> int:
    if argv and argv[0] == "--verify":
        return verify() | verify_roster()
    if argv and argv[0] == "--roster-all":
        return max(main([sc, "roster"]) for sc in SCENES if roster_of(sc))
    scene = argv[0]
    lineup = [roster_of(scene)] * lanes_of(scene) if argv[1] == "roster" else argv[1].split(",")
    assert len(lineup) == lanes_of(scene), f"{lanes_of(scene)} lanes"
    xml, layout = compose(scene, lineup)
    tag = tag_of(lineup)
    header = f"<!-- GENERATED by Training/tools/compose_mixed.py ({scene}, lineup {tag_of(lineup) if tag_of(lineup) == 'roster' else ','.join(lineup)}). Do not edit. -->\n"
    out = ASSETS / f"scene_{scene}_{tag}.xml"
    out.write_text(header + xml + "\n")
    (ASSETS / f"{scene}_{tag}_layout.json").write_text(json.dumps(layout, indent=1) + "\n")
    m = mujoco.MjModel.from_xml_path(str(out))
    print(f"{out.name}: nq={m.nq} nu={m.nu} ngeom={m.ngeom}  lineup {tag}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
