"""TONG — AccuRig FBX with UE5 mannequin bone names -> clean T-pose GLB for the physics-body pipeline
(Training/tools/extract_skeleton.py).

Run headless:
    "C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b -P SourceArt/Tong/convert_tong.py

Input : SourceArt/Tong/tong_source.fbx (user's file "RIGGEDUNREAL_Tong.fbx", 2026-12-06): a toddler, one skinned mesh
        (25k verts, 50k tris, 92 shape keys), AccuRig / Character Creator rig exported with UE5 names (root, pelvis,
        spine_01..05, neck_01..02, clavicle_l, thigh_l, ball_l, fingers) plus the CC_Base twist / share / face bones:
        118 bones. Armature scale 0.01 (cm), Z up, faces -Y. Bind pose = an "Open A" pose with bent knees; the
        "Armature|0_T-Pose" action is a clean T-pose. 1.109 m tall in the bind pose (1.13 m with straight legs).
Output: SourceArt/Tong/tong.glb        skinned mesh, T-pose rest, metres, 22 Mixamo bones (the names the body pipeline
                                       expects), glTF convention (+Y up, faces +Z, left = +X)
        SourceArt/Tong/convert_report.json

Same recipe as SourceArt/Zombie/convert_zombie.py (the same AccuRig family), with:
  * the UE5 names mapped onto the 22 Mixamo bones. The toddler's shoulders sit at 0.63 of his height (big head), so
    the 5-bone spine splits as Spine = spine_01, Spine1 = spine_02 + spine_03, Spine2 = spine_04 + spine_05 (the chest
    body then spans spine_04 -> shoulders, like the zombie's);
  * finger, toe, twist, share, rib and face weights merged into their limb / trunk bone, root and IK bones dropped;
  * left and mirrored right rest joints averaged (as convert_kim.py does: the A-pose rig is a few mm asymmetric).
No rescale: the file's own size is kept (like the zombie's), a size the 5 ms physics step already handles.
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
SRC = os.path.join(HERE, "tong_source.fbx")
OUT = os.path.normpath(os.path.join(HERE, "..", "..", "Assets", "_Project", "Agents", "Characters", "Tong.glb"))
ACTION = "Armature|0_T-Pose"

BONE_MAP = {
    "pelvis": "Hips",
    "spine_01": "Spine", "spine_02": "Spine1", "spine_04": "Spine2",
    "neck_01": "Neck", "head": "Head",
}
for s, S in (("l", "Left"), ("r", "Right")):
    BONE_MAP.update({
        f"clavicle_{s}": f"{S}Shoulder", f"upperarm_{s}": f"{S}Arm", f"lowerarm_{s}": f"{S}ForeArm",
        f"hand_{s}": f"{S}Hand", f"thigh_{s}": f"{S}UpLeg", f"calf_{s}": f"{S}Leg",
        f"foot_{s}": f"{S}Foot", f"ball_{s}": f"{S}ToeBase",
    })

# weights of these bones are merged into the mapped bone (before renaming); every other bone is removed
MERGE = {"cc_base_pelvis": "pelvis", "spine_03": "spine_02", "spine_05": "spine_04", "neck_02": "neck_01"}
for s in ("l", "r"):
    MERGE.update({
        f"cc_base_{s}_thightwist01": f"thigh_{s}", f"cc_base_{s}_thightwist02": f"thigh_{s}",
        f"cc_base_{s}_calftwist01": f"calf_{s}", f"cc_base_{s}_calftwist02": f"calf_{s}",
        f"cc_base_{s}_kneesharebone": f"calf_{s}",
        f"cc_base_{s}_upperarmtwist01": f"upperarm_{s}", f"cc_base_{s}_upperarmtwist02": f"upperarm_{s}",
        f"cc_base_{s}_forearmtwist01": f"lowerarm_{s}", f"cc_base_{s}_forearmtwist02": f"lowerarm_{s}",
        f"cc_base_{s}_elbowsharebone": f"lowerarm_{s}",
        f"cc_base_{s}_toebasesharebone": f"ball_{s}",
        f"cc_base_{s}_ribstwist": "spine_04", f"cc_base_{s}_breast": "spine_04",
    })
    for t in ("pinky", "ring", "mid", "index", "big"):
        MERGE[f"cc_base_{s}_{t}toe1"] = f"ball_{s}"
    for finger in ("thumb", "index", "middle", "ring", "pinky"):
        for seg in ("metacarpal", "01", "02", "03"):
            MERGE[f"{finger}_{seg}_{s}"] = f"hand_{s}"
for b in ("cc_base_facialbone", "cc_base_jawroot", "cc_base_tongue01", "cc_base_tongue02", "cc_base_tongue03",
          "cc_base_teeth01", "cc_base_teeth02", "cc_base_upperjaw", "cc_base_l_eye", "cc_base_r_eye"):
    MERGE[b] = "head"


def merge_groups(mesh, src, dst):
    gs, gd = mesh.vertex_groups.get(src), mesh.vertex_groups.get(dst)
    if gs is None:
        return 0
    if gd is None:
        gd = mesh.vertex_groups.new(name=dst)
    n = 0
    for v in mesh.data.vertices:
        for g in v.groups:
            if g.group == gs.index and g.weight > 0:
                gd.add([v.index], g.weight, "ADD")
                n += 1
    mesh.vertex_groups.remove(gs)
    return n


def straighten_legs(arm):
    """The T-pose keeps the toddler's bent knees. The physics body's zero pose must have straight legs (joint ranges are
    measured from straight - DESIGN §2): thigh and shin are turned vertical, the foot keeps its world orientation.
    Returns the rotations applied (deg)."""
    bpy.context.view_layer.update()
    down = (arm.matrix_world.to_3x3().inverted() @ Vector((0.0, 0.0, -1.0))).normalized()
    applied = {}

    def rotate_about_head(pb, rot):
        h = pb.head.copy()
        pb.matrix = Matrix.Translation(h) @ rot.to_matrix().to_4x4() @ Matrix.Translation(-h) @ pb.matrix
        bpy.context.view_layer.update()

    for s in ("l", "r"):
        P = arm.pose.bones
        thigh, calf, foot = P[f"thigh_{s}"], P[f"calf_{s}"], P[f"foot_{s}"]
        foot_rot = foot.matrix.to_3x3().copy()
        for seg, child in ((thigh, calf), (calf, foot)):
            rot = (child.head - seg.head).normalized().rotation_difference(down)
            applied[seg.name] = round(math.degrees(rot.angle), 2)
            rotate_about_head(seg, rot)
        h = foot.head.copy()
        foot.matrix = Matrix.Translation(h) @ foot_rot.to_4x4()
        bpy.context.view_layer.update()
    return applied


def symmetrize(arm) -> float:
    """Average left and mirrored right rest joints (character faces -y, left = +x in armature space); centre bones go
    to x = 0. Returns the largest correction (m, armature units x scale)."""
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    for b in eb:
        b.use_connect = False
    mir = Vector((-1.0, 1.0, 1.0))
    worst = 0.0
    # joint positions (heads) only: each tail moves with its head, so bone orientations (and rolls) are kept. UE-style
    # rigs point left and right tails in opposite directions, so averaging tails would scramble the orientations.
    def move_head(b, new):
        d = new - b.head
        b.head, b.tail = new, b.tail + d

    for b in list(eb):
        if b.name.endswith("_l") and b.name[:-2] + "_r" in eb:
            r = eb[b.name[:-2] + "_r"]
            avg = (b.head + (r.head * mir)) / 2
            worst = max(worst, (avg - b.head).length, (avg * mir - r.head).length)
            move_head(b, avg.copy())
            move_head(r, avg * mir)
        elif not b.name.endswith("_r"):
            p = b.head.copy()
            worst = max(worst, abs(p.x))
            p.x = 0.0
            move_head(b, p)
    bpy.ops.object.mode_set(mode="OBJECT")
    return worst * arm.scale.x


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    logging.disable(logging.CRITICAL)
    with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
        bpy.ops.import_scene.fbx(filepath=SRC)
    logging.disable(logging.NOTSET)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    mesh = next(o for o in bpy.data.objects if o.type == "MESH")
    report = {"source": "Tong/tong_source.fbx", "source_bones": len(arm.data.bones)}

    # 1. pose the T-pose, straighten the legs, bake as rest
    mesh.rotation_euler = (0.0, 0.0, 0.0)
    if arm.animation_data is None:
        arm.animation_data_create()
    arm.animation_data.action = bpy.data.actions[ACTION]
    bpy.context.scene.frame_set(0)
    bpy.context.view_layer.update()
    # read the T-pose into the pose bones, then drop the action (the pose is edited directly)
    snap = {pb.name: pb.matrix.copy() for pb in arm.pose.bones}
    arm.animation_data.action = None
    for pb in arm.pose.bones:  # parents first (pose.bones is in hierarchy order)
        pb.matrix = snap[pb.name]
        bpy.context.view_layer.update()
    report["leg_straightening_deg"] = straighten_legs(arm)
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
        pb.location = (0, 0, 0)
        pb.rotation_quaternion = (1, 0, 0, 0)
        pb.rotation_euler = (0, 0, 0)
        pb.scale = (1, 1, 1)

    # 2. merge twist/share/finger/toe/face weights, drop unmapped bones, symmetrize the rest skeleton
    merged = {src: merge_groups(mesh, src, dst) for src, dst in MERGE.items()}
    report["merged_vertex_weights"] = {k: v for k, v in merged.items() if v}
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones
    removed = [b.name for b in list(eb) if b.name not in BONE_MAP]
    for name in removed:
        eb.remove(eb[name])
    bpy.ops.object.mode_set(mode="OBJECT")
    report["removed_bones"] = len(removed)
    leftover = [g.name for g in mesh.vertex_groups if g.name not in BONE_MAP]
    for name in leftover:
        mesh.vertex_groups.remove(mesh.vertex_groups[name])
    report["dropped_unmapped_groups"] = leftover
    report["symmetrize_max_correction_m"] = round(symmetrize(arm), 5)
    m = mesh.modifiers.new("Armature", "ARMATURE")
    m.object = arm

    # 3. Mixamo names (bones + vertex groups), apply the armature transform (metres, Z up)
    for b in arm.data.bones:
        b.name = BONE_MAP[b.name]  # Blender renames the matching vertex groups too
    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    mesh.select_set(True)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    arm.name, mesh.name = "TongArmature", "tong_body"

    # 4. soles on z = 0, hips on x = y = 0
    bpy.context.view_layer.update()
    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    hips = arm.matrix_world @ arm.data.bones["Hips"].head_local
    shift = Vector((-hips.x, -hips.y, -min(zs)))
    for o in (arm, mesh):
        if o.parent is None:
            o.location += shift
    bpy.ops.object.select_all(action="DESELECT")
    arm.select_set(True)
    mesh.select_set(True)
    bpy.ops.object.transform_apply(location=True, rotation=False, scale=False)
    bpy.context.view_layer.update()

    # checks: unweighted vertices, height, L/R symmetry of the skeleton
    unweighted = sum(1 for v in mesh.data.vertices if not any(g.weight > 1e-4 for g in v.groups))
    zs = [(mesh.matrix_world @ v.co).z for v in mesh.data.vertices]
    heads = {b.name: arm.matrix_world @ b.head_local for b in arm.data.bones}

    def mirror_err(n):  # left side = +x (character faces -y), so the mirror of a left joint flips x
        l, r = heads[n], heads["Right" + n[4:]]
        return math.dist((l.x, l.y, l.z), (-r.x, r.y, r.z))

    mirror = max(mirror_err(n) for n in heads if n.startswith("Left"))
    report.update({"bones": len(arm.data.bones), "vertices": len(mesh.data.vertices),
                   "unweighted_vertices": unweighted, "height_m": round(max(zs) - min(zs), 4),
                   "min_z_m": round(min(zs), 4), "lr_mirror_error_m": round(mirror, 5),
                   "bone_heads": {n: [round(c, 4) for c in p] for n, p in heads.items()}})

    with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
        logging.disable(logging.CRITICAL)
        bpy.ops.object.select_all(action="DESELECT")
        arm.select_set(True)
        mesh.select_set(True)
        bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", use_selection=True, export_animations=False,
                                  export_cameras=False, export_lights=False, export_apply=False, export_skins=True,
                                  export_morph=False)
        logging.disable(logging.NOTSET)
    report["glb_bytes"] = os.path.getsize(OUT)
    with open(os.path.join(HERE, "convert_report.json"), "w") as f:
        json.dump(report, f, indent=1)
    print(json.dumps({k: v for k, v in report.items() if k not in ("bone_heads", "merged_vertex_weights")}, indent=1))


main()
