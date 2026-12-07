"""Item #8 (Softbody — MuJoCo 3.11 Native <flexcomp> Presets):

Reusable MJCF <flexcomp> XML macros for physically simulated softbodies and elastic shells that run natively
inside MuJoCo 3.11 (Desktop / Android / WebGL) AND MuJoCo Warp, maintaining 100% Python<->Unity RL parity
with zero PhysX involvement.
"""

from __future__ import annotations


def foam_landing_mat_xml(
    name: str = "foam_mat",
    pos: tuple[float, float, float] = (12.0, 0.0, 0.35),
    count: tuple[int, int, int] = (5, 5, 2),
    spacing: tuple[float, float, float] = (0.45, 0.45, 0.20),
    young: float = 2.5e4,
    poisson: float = 0.25,
    damping: float = 0.08,
) -> str:
    """3D tetrahedral FEM foam landing mat (Event 16 Platform Drop / Event 21 Sandpit Long Jump)."""
    px, py, pz = pos
    cx, cy, cz = count
    sx, sy, sz = spacing
    return (
        f'<flexcomp name="{name}" type="grid" count="{cx} {cy} {cz}" '
        f'spacing="{sx:.3f} {sy:.3f} {sz:.3f}" pos="{px:.3f} {py:.3f} {pz:.3f}" '
        f'dim="3" mass="18" rgba="0.22 0.62 0.88 1">\n'
        f'  <contact selfcollide="none" internal="false" contype="1" conaffinity="1"/>\n'
        f'  <elasticity young="{young:.1f}" poisson="{poisson:.3f}" damping="{damping:.3f}"/>\n'
        f'</flexcomp>'
    )


def soft_bumper_cube_xml(
    name: str = "soft_cube",
    pos: tuple[float, float, float] = (3.0, 0.0, 0.5),
    spacing: float = 0.22,
    young: float = 4.0e4,
) -> str:
    """Deformable 3D foam cube for Sumo Ring / Gust Gauntlet / MjCubePool softbody variants."""
    px, py, pz = pos
    return (
        f'<flexcomp name="{name}" type="grid" count="3 3 3" '
        f'spacing="{spacing:.3f} {spacing:.3f} {spacing:.3f}" pos="{px:.3f} {py:.3f} {pz:.3f}" '
        f'dim="3" mass="2.5" rgba="0.92 0.45 0.18 1">\n'
        f'  <contact selfcollide="none" internal="false" contype="1" conaffinity="1"/>\n'
        f'  <elasticity young="{young:.1f}" poisson="0.28" damping="0.06"/>\n'
        f'</flexcomp>'
    )


def elastic_banner_cloth_xml(
    name: str = "finish_cloth",
    pos: tuple[float, float, float] = (30.0, 0.0, 1.15),
    count: tuple[int, int] = (2, 10),
    spacing: tuple[float, float] = (0.18, 0.45),
) -> str:
    """2D elastic cloth shell inside MuJoCo (pinned at top corners for physical interaction)."""
    px, py, pz = pos
    cx, cy = count
    sx, sy = spacing
    return (
        f'<flexcomp name="{name}" type="grid" count="{cx} {cy} 1" '
        f'spacing="{sx:.3f} {sy:.3f} 0.05" pos="{px:.3f} {py:.3f} {pz:.3f}" '
        f'dim="2" mass="0.35" rgba="0.95 0.20 0.20 1">\n'
        f'  <contact selfcollide="none" contype="1" conaffinity="1"/>\n'
        f'  <edge equality="true" damping="0.04"/>\n'
        f'  <pin id="0 {cy - 1}"/>\n'
        f'</flexcomp>'
    )
