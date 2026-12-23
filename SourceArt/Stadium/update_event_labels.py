"""Update baked floor label meshes in SourceArt/Stadium/stadium.blend and re-export Stadium.glb.

Run headless via Blender 5.2:
    blender.exe --background SourceArt/Stadium/stadium.blend --python SourceArt/Stadium/update_event_labels.py
"""

from __future__ import annotations

import json
import os
import struct
import sys

import bmesh
import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
GLB_OUT = os.path.normpath(
    os.path.join(HERE, "..", "..", "Assets", "_Project", "Environments", "Art", "Stadium", "Stadium.glb")
)

UPDATES = {
    "E05_Label": ("05 HOURGLASS CHOKEPOINT", 0.48),
    "E10_Label": ("10 THE SEESAW BRIDGE", 0.55),
    "E12_Label": ("12 SUMO RING-OUT", 0.55),
    "E16_Label": ("16 4v4 TUG-OF-WAR", 0.52),
    "E22_Label": ("CHAMPIONSHIP STRAIGHT", 0.55),
}


def anchor_snapshot() -> dict[str, list[float]]:
    return {
        o.name: [round(v, 6) for row in o.matrix_world for v in row]
        for o in bpy.data.objects
        if o.type == "EMPTY"
    }


def ensure_uvs_and_vcol(obj: bpy.types.Object) -> None:
    me = obj.data
    bm = bmesh.new()
    bm.from_mesh(me)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    uv_main = bm.loops.layers.uv.get("UVMap") or bm.loops.layers.uv.new("UVMap")
    uv_lm = bm.loops.layers.uv.get("UVLightmap") or bm.loops.layers.uv.new("UVLightmap")
    col = bm.loops.layers.color.get("Col") or bm.loops.layers.color.new("Col")
    for f in bm.faces:
        for lp in f.loops:
            v = lp.vert.co
            lp[uv_main].uv = (v.x * 0.5, v.y * 0.5)
            lp[uv_lm].uv = (v.x * 0.1 + 0.5, v.y * 0.1 + 0.5)
            lp[col] = (1.0, 1.0, 1.0, 1.0)
    bm.to_mesh(me)
    bm.free()
    me.update()


def replace_label(obj_name: str, text: str, font_size: float) -> None:
    old = bpy.data.objects.get(obj_name)
    if old is None:
        raise RuntimeError(f"Expected label object '{obj_name}' not found in stadium.blend")

    loc = old.location.copy()
    rot = old.rotation_euler.copy()
    scale = old.scale.copy()
    mat = old.data.materials[0] if old.data and old.data.materials else bpy.data.materials.get("Line_White")
    cols = list(old.users_collection) or [bpy.data.collections.get("Venues") or bpy.context.scene.collection]

    bpy.data.objects.remove(old, do_unlink=True)

    cu = bpy.data.curves.new(obj_name + "_curve", "FONT")
    cu.body = text
    cu.size = font_size
    cu.align_x = "LEFT"
    tmp = bpy.data.objects.new(obj_name + "_tmp", cu)
    bpy.context.scene.collection.objects.link(tmp)
    tmp.location = loc
    tmp.rotation_euler = rot
    tmp.scale = scale

    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(tmp.evaluated_get(dg))
    me.name = obj_name
    ob = bpy.data.objects.new(obj_name, me)
    ob.matrix_world = tmp.matrix_world.copy()
    bpy.data.objects.remove(tmp, do_unlink=True)
    bpy.data.curves.remove(cu)

    if mat is not None:
        me.materials.append(mat)
    for col in cols:
        col.objects.link(ob)

    # Apply transforms and ensure matching UV / vertex color layers
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    ensure_uvs_and_vcol(ob)
    print(f"[update_event_labels] replaced {obj_name} -> '{text}' (size={font_size}, verts={len(me.vertices)})")


def export_stadium(path: str) -> None:
    bpy.ops.export_scene.gltf(
        filepath=path,
        collection="Stadium",
        export_format="GLB",
        export_tangents=True,
        export_texcoords=True,
        export_normals=True,
        export_image_format="JPEG",
        export_cameras=False,
        export_lights=False,
        export_animations=False,
        export_extras=False,
        export_apply=True,
        export_yup=True,
        export_materials="EXPORT",
        export_vertex_color="ACTIVE",
        export_all_vertex_colors=False,
    )
    b = open(path, "rb").read()
    n = struct.unpack_from("<I", b, 12)[0]
    j, rest = json.loads(b[20 : 20 + n]), b[20 + n :]
    j["scenes"][0]["name"] = "Scene"
    js = json.dumps(j, separators=(",", ":")).encode()
    js += b" " * ((4 - len(js) % 4) % 4)
    open(path, "wb").write(
        struct.pack("<III", 0x46546C67, 2, 20 + len(js) + len(rest))
        + struct.pack("<I", len(js))
        + b"JSON"
        + js
        + rest
    )
    print(f"[update_event_labels] exported {path} ({os.path.getsize(path):,} bytes)")


def relink_local_textures() -> int:
    tex_dir = os.path.join(HERE, "textures")
    fixed = 0
    for img in bpy.data.images:
        if img.packed_file is not None or img.size[0] > 0:
            continue
        if not img.filepath:
            continue
        candidate = os.path.join(tex_dir, os.path.basename(img.filepath.replace("\\", "/")))
        if os.path.isfile(candidate):
            img.filepath = candidate
            img.reload()
            if img.size[0] > 0:
                fixed += 1
            else:
                raise RuntimeError(f"Failed to reload texture '{img.name}' from '{candidate}'")
    print(f"[update_event_labels] relinked {fixed} texture(s) from {tex_dir}")
    return fixed


def main() -> int:
    before = anchor_snapshot()
    relink_local_textures()
    for name, (text, size) in UPDATES.items():
        if bpy.data.objects.get(name) is not None:
            replace_label(name, text, size)
    after = anchor_snapshot()
    if before != after:
        raise RuntimeError("EMPTY anchors moved while updating event labels!")
    bpy.ops.wm.save_mainfile()
    export_stadium(GLB_OUT)
    print(f"[update_event_labels] OK: {len(after)} anchors unchanged")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
