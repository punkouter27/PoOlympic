"""MAYA — RIGGED_MAYA.glb -> clean T-pose GLB for the physics-body pipeline (Training/tools/extract_skeleton.py).

Run headless:
    "C:/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b -P SourceArt/Maya/convert_maya.py

Input : SourceArt/Maya/RIGGED_MAYA.glb (user's rigged character, 2026-12-23: one skinned mesh, 18,042 verts, 20 bones
        named hips / spine / chest / neck / head / upper_arm.L ... / thigh.L ..., A-pose rest, 1.0 m tall with the
        root at mid-height, faces -Y in Blender, one Walk action, 1024 px base colour).
Output: Assets/_Project/Agents/Characters/Maya.glb (skinned mesh, T-pose rest, 1.68 m tall, 20 Mixamo bones,
        glTF +Y up / +Z forward / +X left)
        SourceArt/Maya/convert_report.json

Steps:
 1. Import, drop the Walk action and reset the pose.
 2. Average left and mirrored right rest joints (the rig is ~5 mm asymmetric); centre bones on x = 0.
 3. Pose arms horizontal into a T-pose (+X left, -X right) and legs straight down under the hip joints
    (feet keep their orientation); bake the pose as the rest pose.
 4. Split chest into Spine1 (lower half) + a new Spine2 (upper half, carrying the neck and the arms):
    weights blended over SPLIT_BAND around the middle of the bone.
 5. Drop root, Mixamo names, uniform scale to HEIGHT_M, soles on z = 0, hips on x = y = 0.
"""

import contextlib
import io
import json
import logging
import math
import os

import bpy
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__)) if "__file__" in globals() else os.getcwd()
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
SRC = os.path.join(HERE, "RIGGED_MAYA.glb")
OUT = os.path.join(ROOT, "Assets", "_Project", "Agents", "Characters", "Maya.glb")
REPORT = os.path.join(HERE, "convert_report.json")
HEIGHT_M = 1.68
SPLIT_BAND = 0.02  # m (source scale): Spine1 <-> Spine2 weight blend half-width

BONE_MAP = {
    "hips": "Hips",
    "spine": "Spine",
    "chest": "Spine1",
    "neck": "Neck",
    "head": "Head",
}
for s, S in (("L", "Left"), ("R", "Right")):
    BONE_MAP.update(
        {
            f"upper_arm.{s}": f"{S}Arm",
            f"forearm.{s}": f"{S}ForeArm",
            f"hand.{s}": f"{S}Hand",
            f"thigh.{s}": f"{S}UpLeg",
            f"shin.{s}": f"{S}Leg",
            f"foot.{s}": f"{S}Foot",
            f"toe.{s}": f"{S}ToeBase",
        }
    )


def symmetrize(arm) -> float:
    """Average left/mirrored right rest joints; returns the largest correction (m)."""
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    for b in eb:
        b.use_connect = False
    worst = 0.0
    mir = Vector((-1.0, 1.0, 1.0))
    for b in list(eb):
        if b.name.endswith(".L"):
            r = eb[b.name[:-2] + ".R"]
            for end in ("head", "tail"):
                l_, r_ = getattr(b, end).copy(), getattr(r, end).copy()
                avg = (l_ + r_ * mir) / 2
                worst = max(worst, (l_ - avg).length)
                setattr(b, end, avg)
                setattr(r, end, avg * mir)
        elif not b.name.endswith(".R"):
            b.head.x = b.tail.x = 0.0
    bpy.ops.object.mode_set(mode="OBJECT")
    return worst


def _rotate_bone_to_dir(arm, pb_name: str, child_name: str, target_dir: Vector) -> float:
    bpy.context.view_layer.update()
    P = arm.pose.bones
    pb, child = P[pb_name], P[child_name]
    cur = (child.head - pb.head).normalized()
    rot = cur.rotation_difference(target_dir.normalized())
    h = pb.head.copy()
    pb.matrix = Matrix.Translation(h) @ rot.to_matrix().to_4x4() @ Matrix.Translation(-h) @ pb.matrix
    bpy.context.view_layer.update()
    return round(math.degrees(rot.angle), 2)


def t_pose_arms(arm) -> dict:
    """Straighten both arms horizontally along +X (left) / -X (right), shoulders to hands."""
    applied = {}
    for s, sign in (("L", 1.0), ("R", -1.0)):
        arm_dir = Vector((sign, 0.0, 0.0))
        applied[f"upper_arm.{s}"] = _rotate_bone_to_dir(arm, f"upper_arm.{s}", f"forearm.{s}", arm_dir)
        applied[f"forearm.{s}"] = _rotate_bone_to_dir(arm, f"forearm.{s}", f"hand.{s}", arm_dir)
    return applied


def vertical_legs(arm) -> dict:
    """Pose thigh and shin straight down from the hip joint, feet keep their world orientation. Returns deg applied."""
    bpy.context.view_layer.update()
    down = (arm.matrix_world.to_3x3().inverted() @ Vector((0.0, 0.0, -1.0))).normalized()
    applied = {}
    P = arm.pose.bones
    for s in ("L", "R"):
        thigh, calf, foot = P[f"thigh.{s}"], P[f"shin.{s}"], P[f"foot.{s}"]
        foot_rot = foot.matrix.to_3x3().copy()
        for seg, child in ((thigh, calf), (calf, foot)):
            rot = (child.head - seg.head).normalized().rotation_difference(down)
            applied[seg.name] = round(math.degrees(rot.angle), 2)
            h = seg.head.copy()
            seg.matrix = Matrix.Translation(h) @ rot.to_matrix().to_4x4() @ Matrix.Translation(-h) @ seg.matrix
            bpy.context.view_layer.update()
        h = foot.head.copy()
        foot.matrix = Matrix.Translation(h) @ foot_rot.to_4x4()
        bpy.context.view_layer.update()
    return applied


def bake_pose_as_rest(arm, mesh):
    bpy.context.view_layer.objects.active = mesh
    mod = next(m for m in mesh.modifiers if m.type == "ARMATURE")
    bpy.ops.object.modifier_apply(modifier=mod.name)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="POSE")
    bpy.ops.pose.armature_apply(selected=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    m = mesh.modifiers.new("Armature", "ARMATURE")
    m.object = arm


def split_chest(arm, mesh) -> int:
    """chest (renamed Spine1 by BONE_MAP later) keeps the lower half; a new Spine2 takes the upper half, the neck and
    the arms. Returns the number of vertices that received Spine2 weight."""
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    chest = eb["chest"]
    mid, top = (chest.head + chest.tail) / 2, chest.tail.copy()
    kids = [c for c in chest.children]
    up = eb.new("Spine2")
    up.head, up.tail, up.roll, up.parent = mid, top, chest.roll, chest
    chest.tail = mid
    for c in kids:
        c.parent = up
    mid_z = (arm.matrix_world @ mid).z
    bpy.ops.object.mode_set(mode="OBJECT")
    lo, hi = mesh.vertex_groups["chest"], mesh.vertex_groups.new(name="Spine2")
    n = 0
    for v in mesh.data.vertices:
        w = next((g.weight for g in v.groups if g.group == lo.index), 0.0)
        if w <= 0.0:
            continue
        t = min(1.0, max(0.0, ((mesh.matrix_world @ v.co).z - mid_z + SPLIT_BAND) / (2 * SPLIT_BAND)))
        t = t * t * (3 - 2 * t)
        if t > 0.0:
            hi.add([v.index], w * t, "REPLACE")
            lo.add([v.index], w * (1 - t), "REPLACE")
            n += 1
    return n


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=SRC)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    mesh = next(o for o in bpy.data.objects if o.type == "MESH" and any(m.type == "ARMATURE" for m in o.modifiers))
    report = {"source": "SourceArt/Maya/RIGGED_MAYA.glb", "actions_dropped": [a.name for a in bpy.data.actions]}

    # helper objects the importer makes (bone custom shapes): drop them
    for pb in arm.pose.bones:
        pb.custom_shape = None
    for o in list(bpy.data.objects):
        if o not in (arm, mesh):
            bpy.data.objects.remove(o, do_unlink=True)
    for a in list(bpy.data.actions):
        bpy.data.actions.remove(a)
    if arm.animation_data:
        arm.animation_data_clear()
    for pb in arm.pose.bones:
        pb.location, pb.rotation_quaternion, pb.rotation_euler, pb.scale = (0, 0, 0), (1, 0, 0, 0), (0, 0, 0), (1, 1, 1)
    bpy.context.view_layer.update()

    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    report["source_height_m"] = round(max(zs) - min(zs), 4)
    report["source_bones"] = len(arm.data.bones)

    report["symmetrize_max_shift_m"] = round(symmetrize(arm), 4)
    report["t_pose_arms_deg"] = t_pose_arms(arm)
    report["leg_straightening_deg"] = vertical_legs(arm)
    bake_pose_as_rest(arm, mesh)
    report["spine2_vertices"] = split_chest(arm, mesh)

    # drop root, Mixamo names (Blender renames the matching vertex groups too)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    if "hips" in eb:
        eb["hips"].parent = None
    if "root" in eb:
        eb.remove(eb["root"])
    bpy.ops.object.mode_set(mode="OBJECT")
    for vg in list(mesh.vertex_groups):
        if vg.name == "root":
            mesh.vertex_groups.remove(vg)
    for b in arm.data.bones:
        if b.name in BONE_MAP:
            b.name = BONE_MAP[b.name]

    # metres at HEIGHT_M, soles on z = 0, hips on x = y = 0
    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    scale = HEIGHT_M / (max(zs) - min(zs))
    hips = arm.matrix_world @ arm.data.bones["Hips"].head_local
    arm.matrix_world = Matrix.Scale(scale, 4) @ Matrix.Translation((-hips.x, -hips.y, -min(zs))) @ arm.matrix_world
    bpy.context.view_layer.update()
    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    mesh.select_set(True)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    arm.name, mesh.name = "MayaArmature", "maya_body"
    mesh.data.name = "Maya"

    dg = bpy.context.evaluated_depsgraph_get()
    ev = mesh.evaluated_get(dg)
    zs = [(ev.matrix_world @ v.co).z for v in ev.data.vertices]
    heads = {b.name: arm.matrix_world @ b.head_local for b in arm.data.bones}
    mirror = max(
        math.dist((h.x, h.y, h.z), (-heads["Right" + n[4:]].x, heads["Right" + n[4:]].y, heads["Right" + n[4:]].z))
        for n, h in heads.items()
        if n.startswith("Left")
    )
    report.update(
        {
            "scale": scale,
            "bones": len(arm.data.bones),
            "bone_names": sorted(heads),
            "vertices": len(mesh.data.vertices),
            "unweighted_vertices": sum(1 for v in mesh.data.vertices if not any(g.weight > 1e-4 for g in v.groups)),
            "height_m": round(max(zs) - min(zs), 4),
            "min_z_m": round(min(zs), 4),
            "lr_mirror_error_m": round(mirror, 5),
            "bone_heads": {n: [round(c, 4) for c in p] for n, p in heads.items()},
        }
    )

    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
        logging.disable(logging.CRITICAL)
        bpy.ops.object.select_all(action="DESELECT")
        arm.select_set(True)
        mesh.select_set(True)
        bpy.ops.export_scene.gltf(
            filepath=OUT,
            export_format="GLB",
            use_selection=True,
            export_animations=False,
            export_cameras=False,
            export_lights=False,
            export_apply=False,
            export_skins=True,
            export_morph=False,
        )
        logging.disable(logging.NOTSET)

    report["glb_bytes"] = os.path.getsize(OUT)
    with open(REPORT, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=1)
    print(json.dumps({k: v for k, v in report.items() if k not in ("bone_heads", "bone_names")}, indent=1))

    assert len(arm.data.bones) == 20, f"expected 20 bones, got {len(arm.data.bones)}"
    assert report["unweighted_vertices"] == 0, f"found {report['unweighted_vertices']} unweighted vertices"
    assert 1.67 <= report["height_m"] <= 1.69, f"height {report['height_m']:.4f} outside [1.67, 1.69]"
    assert mirror < 0.005, f"L/R mirror error too large: {mirror:.5f} m"


if __name__ == "__main__":
    main()
