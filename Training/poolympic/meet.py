"""C6 / G6 — the 8-lane meet: lane table, lane-local <-> meet mapping.

The meet scene (assets/scene_meet8.xml) holds 8 copies of the training athlete, each with its own collision bits.
Gate G6: every lane must behave like the same athlete running alone. Plans, disturbances and references are all
written in lane-local (solo-scene) terms; entering the meet maps them by
    root -> L<k>_root,  <hinge> -> L<k>_<hinge>,  cube<i>_free -> cube<cubes[i]>_free,  free-joint xyz += origin(k)
(C# mirror: PolicyRunner.ToLane / AthleteBinding). Solo = the identity lane (prefix "", origin 0, cubes 0..3).
"""

from __future__ import annotations

import json
from dataclasses import dataclass, replace
from pathlib import Path

import numpy as np

from . import contract as C
from .reference import Disturbance

MEET_XML = C.ROOT / "assets" / "scene_meet8.xml"
LAYOUT_JSON = C.ROOT / "assets" / "meet8_layout.json"


@dataclass(frozen=True)
class Lane:
    lane: int
    prefix: str
    origin: np.ndarray
    cubes: tuple[int, ...]

    def joint(self, solo_name: str) -> str | None:
        """Meet joint name for a solo-scene joint name (None: a solo cube slot this lane does not own)."""
        if solo_name.startswith("cube"):
            i = int(solo_name[4 : -len("_free")])
            return f"cube{self.cubes[i]}_free" if i < len(self.cubes) else None
        return self.prefix + solo_name

    def disturbance(self, dist: Disturbance) -> Disturbance:
        target = self.joint(dist.target)
        if target is None:
            raise ValueError(f"lane {self.lane} owns no slot for {dist.target}")
        if dist.kind == "cube":
            q = list(dist.qpos)
            q[0:3] = (np.asarray(q[0:3]) + self.origin).tolist()
            return replace(dist, target=target, qpos=q)
        return replace(dist, target=target)


SOLO = Lane(-1, "", np.zeros(3), (0, 1, 2, 3))


def load_layout(layout_json: Path = LAYOUT_JSON) -> list[Lane]:
    lay = json.loads(Path(layout_json).read_text())
    return [Lane(l["lane"], l["prefix"], np.asarray(l["origin"], float), tuple(l["cubes"])) for l in lay["lanes"]]
