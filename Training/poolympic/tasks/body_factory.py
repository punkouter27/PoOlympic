"""Unified parametric BodyProfile factory (RL Pipeline Cleanup B).

Replaces duplicated module-level globals across matt_env / grandma_env / kim_env / zombie_env with a
clean, lazy-cached, data-driven body recipe registry so multi-body sweeps and new athletes require
only a declarative BodyStyle entry instead of a 250-line copy-pasted env module.
"""

from __future__ import annotations

from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path

import mujoco

from .. import bodies


@dataclass(frozen=True)
class BodyStyle:
    name: str
    stoop_deg: float | None = None
    stance_width: float | None = None
    foot_max_h: float | None = None
    arms_forward: bool = False
    quick_step_max_air: float = 0.60


BODY_STYLES: dict[str, BodyStyle] = {
    "matt": BodyStyle(name="matt"),
    "mattbio": BodyStyle(name="mattbio"),
    "grandma": BodyStyle(name="grandma", stoop_deg=10.0, stance_width=0.26, foot_max_h=0.09),
    "kim": BodyStyle(name="kim", quick_step_max_air=0.45),
    "tong": BodyStyle(name="tong", quick_step_max_air=0.40),  # toddler steps (tasks/tong_env.py)
    "zombie": BodyStyle(name="zombie", stoop_deg=20.0, stance_width=0.22, foot_max_h=0.05, arms_forward=True),
}


@lru_cache(maxsize=16)
def cached_scene_root_z(scene_xml: str | Path) -> float:
    """Lazy-cached standing pelvis height from a scene XML's 'default' keyframe (avoids import-time MjModel loads)."""
    return float(mujoco.MjModel.from_xml_path(str(scene_xml)).key("default").qpos[2])


def froude_scales(body_name: str) -> dict[str, float]:
    """Returns (length_scale, speed_scale, time_scale, angular_rate_scale) for any registered athlete body."""
    b = bodies.BODIES[body_name]
    return {
        "length_scale": float(b.length_scale),
        "speed_scale": float(b.speed_scale),
        "time_scale": float(b.time_scale),
        "angular_rate_scale": float(1.0 / b.time_scale),
    }


def style_of(body_name: str) -> BodyStyle:
    """Returns declarative movement personality rewards for any body (defaults to neutral athletic stance)."""
    return BODY_STYLES.get(body_name, BodyStyle(name=body_name))
