"""GRANDPA — RIGGED_GRANDPA.blend -> clean T-pose GLB for the physics-body pipeline (Training/tools/extract_skeleton.py).

Run headless:
    "C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b -P SourceArt/Grandpa/convert_grandpa.py

Input : RIGGED_GRANDPA.blend (repo root): 24,765 verts, 23 bones (Root + 22 body bones), packed 4K PBR textures,
        1.1035 m raw height, ~-25 deg yaw twist in the raw scan.
Output: Assets/_Project/Agents/Characters/Grandpa.glb (skinned mesh, T-pose rest, 1.70 m tall, 22 Mixamo bones,
        glTF +Y up / +Z forward / +X left)
        SourceArt/Grandpa/convert_report.json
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
SRC = os.path.join(ROOT, "RIGGED_GRANDPA.blend")
OUT = os.path.join(ROOT, "Assets", "_Project", "Agents", "Characters", "Grandpa.glb")
REPORT = os.path.join(HERE, "convert_report.json")
HEIGHT_M = 1.70

BONE_MAP = {
    "Hips": "Hips",
    "Spine": "Spine",
    "Spine1": "Spine1",
    "Chest": "Spine2",
    "Neck": "Neck",
    "Head": "Head",
    "Clavicle.L": "LeftShoulder",
    "UpperArm.L": "LeftArm",
    "LowerArm.L": "LeftForeArm",
    "Hand.L": "LeftHand",
    "Clavicle.R": "RightShoulder",
    "UpperArm.R": "RightArm",
    "LowerArm.R": "RightForeArm",
    "Hand.R": "RightHand",
    "Thigh.L": "LeftUpLeg",
    "Shin.L": "LeftLeg",
    "Foot.L": "LeftFoot",
    "Toe.L": "LeftToeBase",
    "Thigh.R": "RightUpLeg",
    "Shin.R": "RightLeg",
    "Foot.R": "RightFoot",
    "Toe.R": "RightToeBase",
}


def rotate_bone_to_dir(arm, pb_name: str, child_name: str, target_dir: Vector) -> float:
    bpy.context.view_layer.update()
    P = arm.pose.bones
    pb = P[pb_name]
    child = P[child_name]
    cur = (child.head - pb.head).normalized()
    tgt = target_dir.normalized()
    rot = cur.rotation_difference(tgt)
    h = pb.head.copy()
    pb.matrix = Matrix.Translation(h) @ rot.to_matrix().to_4x4() @ Matrix.Translation(-h) @ pb.matrix
    bpy.context.view_layer.update()
    return round(math.degrees(rot.angle), 2)


def pose_t_pose_and_straight_legs(arm) -> dict:
    """Straighten arms horizontally into a clean T-pose (+X left, -X right) and legs vertically (-Z), keeping feet flat."""
    applied = {}
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="POSE")
    for pb in arm.pose.bones:
        pb.rotation_mode = "QUATERNION"

    # Straighten arms to ±X in armature local space (character faces -Y, left = +X)
    for side, sign in (("L", 1.0), ("R", -1.0)):
        arm_dir = Vector((sign, 0.0, 0.0))
        applied[f"UpperArm.{side}"] = rotate_bone_to_dir(arm, f"UpperArm.{side}", f"LowerArm.{side}", arm_dir)
        applied[f"LowerArm.{side}"] = rotate_bone_to_dir(arm, f"LowerArm.{side}", f"Hand.{side}", arm_dir)

    # Straighten legs vertically down (-Z), preserving flat foot world orientation
    down = Vector((0.0, 0.0, -1.0))
    for side in ("L", "R"):
        foot = arm.pose.bones[f"Foot.{side}"]
        foot_rot = foot.matrix.to_3x3().copy()
        applied[f"Thigh.{side}"] = rotate_bone_to_dir(arm, f"Thigh.{side}", f"Shin.{side}", down)
        applied[f"Shin.{side}"] = rotate_bone_to_dir(arm, f"Shin.{side}", f"Foot.{side}", down)
        h = foot.head.copy()
        foot.matrix = Matrix.Translation(h) @ foot_rot.to_4x4()
        bpy.context.view_layer.update()
        # Align foot forward direction cleanly to -Y in horizontal plane
        toe = arm.pose.bones[f"Toe.{side}"]
        fwd = toe.tail - foot.head
        fwd.z = 0.0
        if fwd.length > 1e-4:
            rot_f = fwd.normalized().rotation_difference(Vector((0.0, -1.0, 0.0)))
            foot.matrix = Matrix.Translation(h) @ rot_f.to_matrix().to_4x4() @ Matrix.Translation(-h) @ foot.matrix
            bpy.context.view_layer.update()
            applied[f"Foot.{side}_yaw"] = round(math.degrees(rot_f.angle), 2)

    bpy.ops.object.mode_set(mode="OBJECT")
    return applied


def symmetrize(arm) -> float:
    """Mirror average left/right rest bone heads across X = 0 (character faces -Y, left = +X)."""
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    for b in eb:
        b.use_connect = False
    mir = Vector((-1.0, 1.0, 1.0))
    worst = 0.0

    def move_head(b, new_head):
        d = new_head - b.head
        b.head, b.tail = new_head, b.tail + d

    for b in list(eb):
        if b.name.endswith(".L") and b.name[:-2] + ".R" in eb:
            r = eb[b.name[:-2] + ".R"]
            avg = (b.head + (r.head * mir)) * 0.5
            worst = max(worst, (avg - b.head).length, (avg * mir - r.head).length)
            move_head(b, avg.copy())
            move_head(r, avg * mir)
            # Keep tails mirrored as well for clean T-pose / vertical bone axes
            tavg = (b.tail + (r.tail * mir)) * 0.5
            b.tail = tavg.copy()
            r.tail = tavg * mir
        elif not b.name.endswith(".R"):
            p = b.head.copy()
            worst = max(worst, abs(p.x))
            p.x = 0.0
            move_head(b, p)
            b.tail.x = 0.0
    bpy.ops.object.mode_set(mode="OBJECT")
    return worst


def main():
    bpy.ops.wm.open_mainfile(filepath=SRC)
    arm = bpy.data.objects["Grandpa_Rig"]
    mesh = bpy.data.objects["Grandpa"]
    report = {"source": "RIGGED_GRANDPA.blend", "source_bones": len(arm.data.bones)}

    # 1. Compute raw shoulder/hip yaw angle and align character to face -Y (left = +X)
    b = arm.data.bones
    d_hip = b["Thigh.L"].head_local - b["Thigh.R"].head_local
    d_arm = b["UpperArm.L"].head_local - b["UpperArm.R"].head_local
    yaw_hip = math.degrees(math.atan2(d_hip.y, d_hip.x))
    yaw_arm = math.degrees(math.atan2(d_arm.y, d_arm.x))
    fix_yaw_deg = -0.5 * (yaw_hip + yaw_arm)  # ~+24.75 deg
    report["yaw_correction_deg"] = round(fix_yaw_deg, 2)

    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    mesh.select_set(True)
    bpy.context.view_layer.objects.active = arm
    arm.rotation_euler = (0.0, 0.0, math.radians(fix_yaw_deg))
    if mesh.parent != arm:
        mesh.rotation_euler = (0.0, 0.0, math.radians(fix_yaw_deg))
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    bpy.context.view_layer.update()

    # 2. Pose arms into horizontal T-pose and legs vertically straight; bake into rest pose
    report["pose_adjustments_deg"] = pose_t_pose_and_straight_legs(arm)

    if mesh.data.shape_keys:
        mesh.shape_key_clear()
    bpy.context.view_layer.objects.active = mesh
    mod = next(m for m in mesh.modifiers if m.type == "ARMATURE")
    bpy.ops.object.modifier_apply(modifier=mod.name)

    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="POSE")
    bpy.ops.pose.select_all(action="SELECT")
    bpy.ops.pose.armature_apply(selected=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    for pb in arm.pose.bones:
        pb.location = (0.0, 0.0, 0.0)
        pb.rotation_quaternion = (1.0, 0.0, 0.0, 0.0)
        pb.rotation_euler = (0.0, 0.0, 0.0)
        pb.scale = (1.0, 1.0, 1.0)

    # 3. Remove Root bone (unparent Hips), symmetrize L/R bone joints, re-attach Armature modifier
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    if "Hips" in eb:
        eb["Hips"].parent = None
    if "Root" in eb:
        eb.remove(eb["Root"])
    bpy.ops.object.mode_set(mode="OBJECT")
    if "Root" in mesh.vertex_groups:
        mesh.vertex_groups.remove(mesh.vertex_groups["Root"])

    report["symmetrize_max_correction_m"] = round(symmetrize(arm), 5)

    # Rename bones + vertex groups to Mixamo names (the Armature modifier was removed above, so rename vertex groups explicitly)
    mixamo_names = set(BONE_MAP.values())
    for bone in arm.data.bones:
        if bone.name not in BONE_MAP:
            raise RuntimeError(f"Unexpected bone '{bone.name}'")
        bone.name = BONE_MAP[bone.name]
    for vg in list(mesh.vertex_groups):
        if vg.name in BONE_MAP:
            vg.name = BONE_MAP[vg.name]
        elif vg.name not in mixamo_names:
            mesh.vertex_groups.remove(vg)

    new_mod = mesh.modifiers.new("Armature", "ARMATURE")
    new_mod.object = arm

    # 4. Uniformly scale to HEIGHT_M (1.70 m), place soles on z = 0, hips at x = y = 0
    bpy.context.view_layer.update()
    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    raw_h = max(zs) - min(zs)
    s_factor = HEIGHT_M / raw_h
    report["raw_height_m"] = round(raw_h, 4)
    report["scale_factor"] = round(s_factor, 5)

    arm.scale = (s_factor, s_factor, s_factor)
    if mesh.parent != arm:
        mesh.scale = (s_factor, s_factor, s_factor)
    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    mesh.select_set(True)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    bpy.context.view_layer.update()

    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    hips = arm.matrix_world @ arm.data.bones["Hips"].head_local
    shift = Vector((-hips.x, -hips.y, -min(zs)))
    arm.location += shift
    if mesh.parent != arm:
        mesh.location += shift
    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    mesh.select_set(True)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.transform_apply(location=True, rotation=False, scale=False)
    bpy.context.view_layer.update()

    arm.name = "GrandpaArmature"
    mesh.name = "grandpa_body"

    # 5. Checks
    unweighted = sum(1 for v in mesh.data.vertices if not any(g.weight > 1e-4 for g in v.groups))
    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    heads = {bn.name: arm.matrix_world @ bn.head_local for bn in arm.data.bones}

    def mirror_err(n):
        l, r = heads[n], heads["Right" + n[4:]]
        return math.dist((l.x, l.y, l.z), (-r.x, r.y, r.z))

    mirror = max(mirror_err(n) for n in heads if n.startswith("Left"))
    height_m = max(zs) - min(zs)
    report.update({
        "bones": len(arm.data.bones),
        "vertices": len(mesh.data.vertices),
        "unweighted_vertices": unweighted,
        "height_m": round(height_m, 4),
        "min_z_m": round(min(zs), 4),
        "lr_mirror_error_m": round(mirror, 5),
        "bone_heads": {n: [round(c, 4) for c in p] for n, p in heads.items()},
    })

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
            export_image_format="JPEG",
            export_animations=False,
            export_cameras=False,
            export_lights=False,
            export_apply=False,
            export_skins=True,
            export_morph=False,
        )
        logging.disable(logging.NOTSET)

    report["glb_bytes"] = os.path.getsize(OUT)
    os.makedirs(HERE, exist_ok=True)
    with open(REPORT, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=1)
    print(json.dumps({k: v for k, v in report.items() if k != "bone_heads"}, indent=1))

    assert len(arm.data.bones) == 22, f"expected 22 bones, got {len(arm.data.bones)}"
    assert unweighted == 0, f"found {unweighted} unweighted vertices"
    assert 1.68 <= height_m <= 1.72, f"height {height_m:.4f} outside [1.68, 1.72]"
    assert mirror < 0.005, f"L/R mirror error too large: {mirror:.5f} m"


if __name__ == "__main__":
    main()
