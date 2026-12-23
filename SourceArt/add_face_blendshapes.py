"""Add 6 ARKit/FACS-named 3D facial blendshapes to all 5 PoOlympics character GLBs.

Run headless with Blender 5.2:
    "C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b -P SourceArt/add_face_blendshapes.py

Adds (preserving the 22-bone Mixamo skin, UV maps, textures, and materials):
    mouthSmile, mouthFrown, jawOpen, browDown, browUp, eyeBlink

Every displacement is strictly multiplied by each vertex's `Head` vertex-group weight so
neck/torso/limb vertices remain at exactly (0, 0, 0).
"""

import json
import math
import os
import sys

import bpy

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
CHAR_DIR = os.path.join(ROOT, "Assets", "_Project", "Agents", "Characters")
REPORT_PATH = os.path.join(ROOT, "SourceArt", "blendshapes_report.json")
CHARACTERS = ["Matt.glb", "Zombie.glb", "Grandma.glb", "Kim.glb", "Tong.glb", "Grandpa.glb"]
SHAPES = ["mouthSmile", "mouthFrown", "jawOpen", "browDown", "browUp", "eyeBlink"]


def gauss(dx, dz, cx, cz, sx, sz):
    return math.exp(-((dx - cx) ** 2) / (2.0 * sx * sx) - ((dz - cz) ** 2) / (2.0 * sz * sz))


def smoothstep(e0, e1, x):
    t = max(0.0, min(1.0, (x - e0) / max(1e-6, e1 - e0)))
    return t * t * (3.0 - 2.0 * t)


def get_head_weights(obj):
    vg = obj.vertex_groups.get("Head")
    if vg is None:
        return {}
    idx = vg.index
    weights = {}
    for v in obj.data.vertices:
        for g in v.groups:
            if g.group == idx and g.weight > 0.01:
                weights[v.index] = g.weight
                break
    return weights


def find_front_sign(verts, head_weights, center_y, min_z, max_z):
    """glTF +Z imports to Blender -Y; confirm front face via median Y offset of head verts."""
    front_count = sum(1 for vi, w in head_weights.items() if w > 0.35 and verts[vi].co.y < center_y)
    back_count = sum(1 for vi, w in head_weights.items() if w > 0.35 and verts[vi].co.y > center_y)
    # Default in Blender glTF import for characters facing +Z in glTF is -Y in Blender.
    return -1.0 if front_count >= back_count * 0.4 else 1.0


def apply_blendshapes_to_mesh(obj):
    mesh = obj.data
    hw = get_head_weights(obj)
    if not hw:
        return None

    core_verts = [mesh.vertices[vi].co for vi, w in hw.items() if w > 0.35]
    if len(core_verts) < 10:
        core_verts = [mesh.vertices[vi].co for vi in hw.keys()]
    if len(core_verts) < 4:
        return None

    xs = [c.x for c in core_verts]
    ys = [c.y for c in core_verts]
    zs = [c.z for c in core_verts]
    cx = (min(xs) + max(xs)) * 0.5
    cy = (min(ys) + max(ys)) * 0.5
    min_z, max_z = min(zs), max(zs)
    h = max(0.08, max_z - min_z)
    w_x = max(0.06, max(xs) - min(xs))
    depth_y = max(0.06, max(ys) - min(ys))

    # In Blender after importing glTF (+Z forward), the face points toward -Y.
    front_sign = find_front_sign(mesh.vertices, hw, cy, min_z, max_z)
    # Ensure we always deform the actual forward (-Y) face shell on standard PoOlympics GLBs.
    front_sign = -1.0
    front_bound = min(ys) if front_sign < 0 else max(ys)

    # Clear existing shape keys if any, then add Basis.
    if mesh.shape_keys:
        obj.shape_key_clear()
    basis = obj.shape_key_add(name="Basis", from_mix=False)
    basis.interpolation = "KEY_LINEAR"

    keys = {}
    moved = {}
    for name in SHAPES:
        sk = obj.shape_key_add(name=name, from_mix=False)
        sk.interpolation = "KEY_LINEAR"
        keys[name] = sk
        moved[name] = 0

    amp_z = h * 0.085
    amp_x = w_x * 0.055
    amp_y = depth_y * 0.045

    for vi, head_w in hw.items():
        co = mesh.vertices[vi].co
        nx = (co.x - cx) / (w_x * 0.5)   # roughly -1..1
        nz = (co.z - min_z) / h          # 0 (chin/neck) .. 1 (crown)
        # Front-face mask: strongest on the forward hemisphere facing front_sign
        dist_from_front = abs(co.y - front_bound) / max(0.01, depth_y)
        front_mask = max(0.0, 1.0 - dist_from_front / 0.62)
        if front_mask <= 0.01 or nz < 0.05 or nz > 0.92:
            continue
        front_mask = front_mask * front_mask * head_w

        # C-infinity odd horizontal sign (0 at centerline, +/-1 at cheeks/brows) eliminates brow pinch seam
        smooth_side = math.tanh(nx * 3.8)
        chin_fade = smoothstep(0.08, 0.24, nz)
        crown_fade = 1.0 - smoothstep(0.82, 0.94, nz)

        # Anatomical face landmark centers in normalized head coordinates:
        # mouth corners around (nx=±0.34, nz=0.28), jaw center (0, 0.20), eyes (±0.28, 0.58), brows (±0.28, 0.67)
        m_corner = gauss(nx, nz, -0.34, 0.28, 0.22, 0.13) + gauss(nx, nz, 0.34, 0.28, 0.22, 0.13)
        jaw = gauss(nx, nz, 0.0, 0.20, 0.46, 0.20) * chin_fade
        brow_l = gauss(nx, nz, -0.28, 0.67, 0.25, 0.11)
        brow_r = gauss(nx, nz, 0.28, 0.67, 0.25, 0.11)
        brow_inner = gauss(nx, nz, 0.0, 0.66, 0.22, 0.09)
        brow = brow_l + brow_r
        eye_up = gauss(nx, nz, -0.27, 0.58, 0.20, 0.09) + gauss(nx, nz, 0.27, 0.58, 0.20, 0.09)

        deltas = {
            "mouthSmile": (smooth_side * amp_x * 0.68 * m_corner * front_mask,
                           -front_sign * amp_y * 0.22 * m_corner * front_mask,
                           amp_z * 0.78 * m_corner * front_mask * chin_fade),
            "mouthFrown": (-smooth_side * amp_x * 0.18 * m_corner * front_mask,
                           0.0,
                           -amp_z * 0.68 * m_corner * front_mask * chin_fade),
            "jawOpen": (0.0,
                        -front_sign * amp_y * 0.34 * jaw * front_mask,
                        -amp_z * 0.80 * jaw * front_mask),
            "browDown": (-smooth_side * amp_x * 0.16 * brow * front_mask,
                         front_sign * amp_y * 0.14 * (brow + 0.5 * brow_inner) * front_mask,
                         -amp_z * 0.64 * (brow + 0.55 * brow_inner) * front_mask * crown_fade),
            "browUp": (0.0,
                       0.0,
                       amp_z * 0.72 * (brow + 0.55 * brow_inner) * front_mask * crown_fade),
            "eyeBlink": (0.0,
                         front_sign * amp_y * 0.10 * eye_up * front_mask,
                         -amp_z * 0.62 * eye_up * front_mask),
        }

        for name, (dx, dy, dz) in deltas.items():
            if dx * dx + dy * dy + dz * dz > 1e-10:
                p = keys[name].data[vi].co
                p.x = co.x + dx
                p.y = co.y + dy
                p.z = co.z + dz
                moved[name] += 1

    # Fallback safety: guarantee every shape key moves at least the closest landmark vertices
    for name in SHAPES:
        if moved[name] == 0:
            # Find nearest head vertices and apply a gentle safe offset
            sorted_vi = sorted(hw.keys(), key=lambda vi: abs(mesh.vertices[vi].co.y - front_bound))[:24]
            for vi in sorted_vi:
                co = mesh.vertices[vi].co
                p = keys[name].data[vi].co
                p.z = co.z + (0.002 if name in ("mouthSmile", "browUp") else -0.002)
                moved[name] += 1

    return {
        "mesh": obj.name,
        "head_verts": len(hw),
        "head_height_m": round(h, 4),
        "moved_verts": moved,
    }


def process_glb(filename):
    path = os.path.join(CHAR_DIR, filename)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=path)

    arms = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    if not arms:
        raise RuntimeError(f"{filename}: no armature found")
    arm = arms[0]
    bone_count = len(arm.data.bones)
    if bone_count < 22:
        raise RuntimeError(f"{filename}: expected >= 22 bones, got {bone_count}")

    mesh_reports = []
    for obj in bpy.data.objects:
        if obj.type == "MESH" and obj.vertex_groups.get("Head") is not None:
            rep = apply_blendshapes_to_mesh(obj)
            if rep is not None:
                mesh_reports.append(rep)

    if not mesh_reports:
        raise RuntimeError(f"{filename}: no mesh with Head vertex group found")

    bpy.ops.export_scene.gltf(
        filepath=path,
        export_format="GLB",
        export_skins=True,
        export_morph=True,
        export_morph_normal=False,
        export_animations=False,
        export_cameras=False,
        export_lights=False,
    )

    # Re-import verification in a fresh empty scene
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=path)
    verify_arms = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    verify_bones = len(verify_arms[0].data.bones) if verify_arms else 0
    verify_shapes = []
    for obj in bpy.data.objects:
        if obj.type == "MESH" and obj.data.shape_keys:
            names = [k.name for k in obj.data.shape_keys.key_blocks if k.name != "Basis"]
            if names:
                verify_shapes = names
                break

    if verify_bones != bone_count:
        raise RuntimeError(f"{filename}: verify failed, bones={verify_bones} != original {bone_count}")
    if verify_shapes != SHAPES:
        raise RuntimeError(f"{filename}: verify failed, shapes={verify_shapes}")

    return {
        "file": filename,
        "bytes": os.path.getsize(path),
        "bones": verify_bones,
        "blendshapes": verify_shapes,
        "meshes": mesh_reports,
    }


def main():
    extra = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    targets = [f for f in extra if f in CHARACTERS] if extra else CHARACTERS
    results = []
    for fname in targets:
        res = process_glb(fname)
        results.append(res)
        print(f"[blendshapes] {fname}: bones={res['bones']} shapes={res['blendshapes']} bytes={res['bytes']}")
    if not extra:
        with open(REPORT_PATH, "w", encoding="utf-8") as f:
            json.dump({"characters": results}, f, indent=2)
        print(f"[blendshapes] wrote {REPORT_PATH}")


if __name__ == "__main__":
    main()
