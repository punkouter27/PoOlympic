"""Render Grandpa.glb hero portrait + 14 animated expression/turntable frames via Blender 5.2 headless.

Outputs (docs/session_showcase/media/):
  grandpa_hero.png        (960x540 studio portrait, full body)
  grandpa_f00..f13.png    (540x540 orbit + live ARKit blendshape cycle)
"""

from __future__ import annotations

import math
import os

import bpy
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
GLB = os.path.join(ROOT, "Assets", "_Project", "Agents", "Characters", "Grandpa.glb")
OUT_DIR = os.path.join(HERE, "media")
os.makedirs(OUT_DIR, exist_ok=True)


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def add_light(name, ltype, loc, target, energy, color=(1, 1, 1), size=1.5):
    data = bpy.data.lights.new(name, type=ltype)
    data.energy = energy
    data.color = color
    if ltype == "AREA":
        data.size = size
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = Vector(loc)
    direction = Vector(target) - obj.location
    obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    return obj


def setup_studio(scene):
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 16
    scene.cycles.use_denoising = False
    scene.render.image_settings.file_format = "PNG"

    world = bpy.data.worlds.new("StudioWorld")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    bg.inputs[0].default_value = (0.11, 0.14, 0.20, 1.0)
    bg.inputs[1].default_value = 0.85

    # Soft studio floor disc
    bpy.ops.mesh.primitive_cylinder_add(vertices=48, radius=3.0, depth=0.04, location=(0.0, 0.0, -0.02))
    floor = bpy.context.active_object
    mat = bpy.data.materials.new("StudioFloor")
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (0.16, 0.20, 0.28, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.55
    floor.data.materials.append(mat)

    # 3-point warm/cool lighting
    add_light("Key", "AREA", (2.0, -2.5, 2.8), (0.0, 0.0, 1.0), energy=190.0, color=(1.0, 0.95, 0.88), size=1.8)
    add_light("Fill", "AREA", (-2.6, -1.8, 1.8), (0.0, 0.0, 0.95), energy=90.0, color=(0.76, 0.86, 1.0), size=2.2)
    add_light("Rim", "AREA", (0.2, 2.4, 2.4), (0.0, 0.0, 1.1), energy=130.0, color=(0.98, 0.84, 0.55), size=1.4)


def make_camera(scene, loc, target, lens=42.0):
    cdata = bpy.data.cameras.new("Cam")
    cdata.lens = lens
    cam = bpy.data.objects.new("Cam", cdata)
    scene.collection.objects.link(cam)
    cam.location = Vector(loc)
    direction = Vector(target) - cam.location
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    return cam


def set_shapes(meshes, weights):
    for m in meshes:
        if not m.data.shape_keys:
            continue
        kb = m.data.shape_keys.key_blocks
        for name in ("mouthSmile", "mouthFrown", "jawOpen", "browDown", "browUp", "eyeBlink"):
            if name in kb:
                kb[name].value = float(weights.get(name, 0.0))


def main():
    clear_scene()
    bpy.ops.import_scene.gltf(filepath=GLB)
    scene = bpy.context.scene
    setup_studio(scene)

    meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.data.shape_keys]
    print(f"[grandpa_render] imported meshes with shape keys: {[m.name for m in meshes]}")

    # 1. Hero full-body portrait (960x540) with clean head-to-toe margin
    scene.render.resolution_x = 960
    scene.render.resolution_y = 540
    set_shapes(meshes, {"mouthSmile": 0.90, "browUp": 0.30})
    cam = make_camera(scene, (1.05, -4.05, 1.08), (0.0, 0.0, 0.88), lens=38.0)
    hero_path = os.path.join(OUT_DIR, "grandpa_hero.png")
    scene.render.filepath = hero_path
    bpy.ops.render.render(write_still=True)
    print(f"[grandpa_render] wrote {hero_path}")

    # 2. 14 turntable + expression frames (540x540)
    scene.render.resolution_x = 540
    scene.render.resolution_y = 540
    expr_cycle = [
        {"mouthSmile": 0.0},                                         # Neutral
        {"mouthSmile": 0.65, "browUp": 0.25},                        # Happy build
        {"mouthSmile": 1.0, "jawOpen": 0.55, "browUp": 0.6},         # Celebrate!
        {"mouthSmile": 0.9, "jawOpen": 0.25, "browUp": 0.4},         # Warm grin
        {"eyeBlink": 1.0, "mouthSmile": 0.3},                        # Blink
        {"mouthFrown": 0.85, "browUp": 0.80},                        # Sad
        {"mouthFrown": 0.95, "browUp": 0.95, "jawOpen": 0.2},        # Deep Sad
        {"browDown": 0.85, "mouthFrown": 0.45},                      # Determined / Angry
        {"browDown": 1.0, "jawOpen": 0.45, "mouthFrown": 0.55},      # Fierce!
        {"mouthFrown": 0.75, "browUp": 0.65, "jawOpen": 0.85, "eyeBlink": 0.7},  # Hurt / Oof!
        {"browUp": 0.9, "jawOpen": 0.35},                            # Surprised
        {"mouthSmile": 0.8, "browUp": 0.2},                          # Cheerful
        {"mouthSmile": 1.0, "jawOpen": 0.65, "browUp": 0.55},        # Victory
        {"mouthSmile": 0.45},                                        # Ready
    ]
    target = Vector((0.0, 0.0, 1.46))
    dist = 1.45
    for i, weights in enumerate(expr_cycle):
        # Smooth gentle front-3/4 close-up sway so Grandpa's 6 facial expressions read clearly
        ang = math.radians(-18.0 + 36.0 * math.sin(2.0 * math.pi * i / len(expr_cycle)))
        cx = dist * math.sin(ang)
        cy = -dist * math.cos(ang)
        cz = 1.50 + 0.03 * math.cos(2.0 * math.pi * i / len(expr_cycle))
        cam.location = Vector((cx, cy, cz))
        cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
        cam.data.lens = 58.0
        set_shapes(meshes, weights)
        fpath = os.path.join(OUT_DIR, f"grandpa_f{i:02d}.png")
        scene.render.filepath = fpath
        bpy.ops.render.render(write_still=True)
    print(f"[grandpa_render] wrote 14 expression frames to {OUT_DIR}")


if __name__ == "__main__":
    main()
