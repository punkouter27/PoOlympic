"""Headless Blender 5.2 script: bake a PoOlympic VictoryDances/*.json clip onto Matt.glb's Mixamo
armature and export a Unity-compatible FBX under Assets/_Project/Animations/VictoryDances/.

Usage:
  blender --background --python-exit-code 1 --python Training/tools/retarget_dance_blender.py -- \
    --json Assets/_Project/Data/Resources/VictoryDances/victory_groove.json \
    --fbx Assets/_Project/Animations/VictoryDances/victory_groove.fbx
"""

from __future__ import annotations

import argparse
import json
import os
import sys

import bpy
from mathutils import Quaternion, Vector


def parse_args():
    argv = sys.argv
    if "--" in argv:
        argv = argv[argv.index("--") + 1 :]
    else:
        argv = []
    ap = argparse.ArgumentParser()
    ap.add_argument("--json", required=True, help="Path to VictoryDances/<name>.json")
    ap.add_argument("--fbx", required=True, help="Output FBX path")
    ap.add_argument(
        "--glb",
        default=os.path.join(
            os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))),
            "Assets",
            "_Project",
            "Agents",
            "Characters",
            "Matt.glb",
        ),
        help="Reference Mixamo GLB character",
    )
    return ap.parse_args(argv)


def main():
    args = parse_args()
    with open(args.json, "r", encoding="utf-8") as f:
        clip = json.load(f)

    frames = clip.get("frames", [])
    fps = float(clip.get("fps", 30.0))
    clip_name = clip.get("name", "victory_dance")
    if not frames:
        raise RuntimeError(f"No frames found in {args.json}")

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=os.path.abspath(args.glb))

    arm = next((o for o in bpy.data.objects if o.type == "ARMATURE"), None)
    if arm is None:
        raise RuntimeError(f"No armature found in {args.glb}")

    scene = bpy.context.scene
    scene.render.fps = max(1, int(round(fps)))
    scene.frame_start = 1
    scene.frame_end = len(frames)

    arm.animation_data_create()
    action = bpy.data.actions.new(name=clip_name)
    arm.animation_data.action = action

    # Unity (+X fwd, +Y up, +Z left) -> Blender glTF import (+X right, +Y back, +Z up)
    # Apply the canonical delta in each bone's world-rest frame safely via matrix basis
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="POSE")

    pose_bones = arm.pose.bones
    rest_world_rot = {}
    rest_hip_loc = None
    for pb in pose_bones:
        pb.rotation_mode = "QUATERNION"
        rest_world_rot[pb.name] = (arm.matrix_world @ pb.matrix).to_quaternion()
        if pb.name == "Hips":
            rest_hip_loc = pb.location.copy()

    # Axis conversion matrix from Unity (X fwd, Y up, Z left) to Blender (Z up)
    # Rotate delta vectors consistently into Blender world coordinates: (x, y, z)_u -> (x, z, y)_b
    def unity_q_to_blender(qx, qy, qz, qw):
        q = Quaternion((qw, qx, qz, qy))
        if q.magnitude > 1e-6:
            q.normalize()
        return q

    for fi, fr in enumerate(frames, start=1):
        scene.frame_set(fi)
        if "Hips" in pose_bones and rest_hip_loc is not None:
            hip_pb = pose_bones["Hips"]
            hip_y = float(fr.get("hipY", 0.0))
            hip_pb.location = rest_hip_loc + Vector((0.0, hip_y, 0.0))
            hip_pb.keyframe_insert(data_path="location", frame=fi)

        for entry in fr.get("bones", []):
            bname = entry.get("bone", "")
            if bname not in pose_bones:
                continue
            pb = pose_bones[bname]
            dq = unity_q_to_blender(
                float(entry.get("x", 0.0)),
                float(entry.get("y", 0.0)),
                float(entry.get("z", 0.0)),
                float(entry.get("w", 1.0)),
            )
            # Apply delta cleanly in bone local space around rest pose
            pb.rotation_quaternion = dq
            pb.keyframe_insert(data_path="rotation_quaternion", frame=fi)

    bpy.ops.object.mode_set(mode="OBJECT")

    out_fbx = os.path.abspath(args.fbx)
    os.makedirs(os.path.dirname(out_fbx), exist_ok=True)
    bpy.ops.export_scene.fbx(
        filepath=out_fbx,
        use_selection=False,
        object_types={"ARMATURE", "MESH"},
        bake_anim=True,
        bake_anim_use_all_actions=False,
        bake_anim_use_nla_strips=False,
        bake_anim_force_startend_keying=True,
        add_leaf_bones=False,
    )
    print(f"[retarget_dance_blender] Exported {len(frames)} frames -> {out_fbx}")


if __name__ == "__main__":
    main()
