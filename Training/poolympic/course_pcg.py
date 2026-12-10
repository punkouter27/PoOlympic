"""Items #11 & #18 (Seeded MuJoCo <hfield> & Procedural Course PCG Kernel — Python Parity Mirror):

Bit-compatible mirror of Unity's `ProceduralCourseKernel.cs` so Cross-Country Rubble (Event 15),
Platform Drop (Event 16), Stadium Stair Climb (Event 17), and Low Hurdle Dash (Event 20) share
identical seeded terrain & obstacles across Python mjlab training and Unity runtime.
"""

from __future__ import annotations

import math
from dataclasses import dataclass

import numpy as np


@dataclass(frozen=True)
class ObstacleSpec:
    name: str
    center: tuple[float, float, float]
    half_size: tuple[float, float, float]


def _smoothstep(e0: float, e1: float, x: float) -> float:
    t = max(0.0, min(1.0, (x - e0) / (e1 - e0)))
    return t * t * (3.0 - 2.0 * t)


def generate_rubble_heightfield(
    rows: int = 24,
    cols: int = 64,
    seed: int = 42,
    roughness: float = 1.0,
    flat_start_frac: float = 0.12,
    flat_end_frac: float = 0.10,
) -> np.ndarray:
    """Deterministic [0, 1] float32 heightfield (rows x cols) matching `ProceduralCourseKernel.GenerateRubbleHeightfield`."""
    rows = max(4, int(rows))
    cols = max(4, int(cols))
    p1 = ((seed * 1103515245 + 12345) & 0x7FFFFFFF) / float(0x7FFFFFFF) * math.pi * 2.0
    p2 = ((seed * 214013 + 2531011) & 0x7FFFFFFF) / float(0x7FFFFFFF) * math.pi * 2.0
    p3 = ((seed * 48271 + 997) & 0x7FFFFFFF) / float(0x7FFFFFFF) * math.pi * 2.0

    out = np.zeros((rows, cols), dtype=np.float32)
    for r in range(rows):
        v = r / float(rows - 1)
        for c in range(cols):
            u = c / float(cols - 1)
            mask = 1.0
            if u < flat_start_frac:
                mask = _smoothstep(0.0, flat_start_frac, u)
            elif u > 1.0 - flat_end_frac:
                mask = _smoothstep(1.0, 1.0 - flat_end_frac, u)
            h = (
                0.50 * math.sin(u * 16.0 + p1) * math.cos(v * 9.0 + p2)
                + 0.32 * math.sin(u * 33.0 - v * 21.0 + p2)
                + 0.18 * math.cos(u * 57.0 + v * 41.0 + p3)
            )
            norm = (0.5 + 0.5 * h) * roughness * mask
            out[r, c] = np.float32(max(0.0, min(1.0, norm)))
    return out


def generate_obstacles(
    kind: str,
    count: int = 12,
    start_x: float = 4.0,
    spacing: float = 2.2,
    width_y: float = 12.0,
    step_height: float = 0.18,
) -> list[ObstacleSpec]:
    """Parametric obstacle specs matching Unity `ProceduralCourseKernel.GenerateObstacles`."""
    specs: list[ObstacleSpec] = []
    if kind == "stairs":
        for i in range(count):
            h = (i + 1) * step_height
            specs.append(
                ObstacleSpec(
                    f"step_{i:02d}", (start_x + i * spacing, 0.0, h * 0.5), (spacing * 0.5, width_y * 0.5, h * 0.5)
                )
            )
    elif kind == "drop":
        for i in range(count):
            h = max(step_height, (count - i) * step_height)
            specs.append(
                ObstacleSpec(
                    f"drop_{i:02d}", (start_x + i * spacing, 0.0, h * 0.5), (spacing * 0.5, width_y * 0.5, h * 0.5)
                )
            )
    elif kind == "hurdles":
        hz = max(0.15, step_height * 0.5)
        for i in range(count):
            specs.append(ObstacleSpec(f"hurdle_{i:02d}", (start_x + i * spacing, 0.0, hz), (0.04, width_y * 0.5, hz)))
    else:
        raise ValueError(f"Unknown PCG course kind: {kind}")
    return specs


def obstacles_to_mjcf(obstacles: list[ObstacleSpec]) -> str:
    """Formats obstacle specs into MuJoCo <geom> elements."""
    lines = []
    for o in obstacles:
        cx, cy, cz = o.center
        hx, hy, hz = o.half_size
        lines.append(
            f'<geom name="{o.name}" type="box" pos="{cx:.3f} {cy:.3f} {cz:.3f}" '
            f'size="{hx:.3f} {hy:.3f} {hz:.3f}" rgba="0.78 0.32 0.22 1"/>'
        )
    return "\n".join(lines)
