"""Render a 2048x1024 physical Nishita outdoor sky HDRI (OpenEXR half-float ZIP) for PoOlympics.

Run headless with Blender 5.2:
    "C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b -P SourceArt/Stadium/render_sky_hdri.py
"""

import math
import os
import bpy

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
OUT_DIR = os.path.join(ROOT, "Assets", "_Project", "Environments", "Textures")
OUT_PATH = os.path.join(OUT_DIR, "Sky_Stadium_HDRI.exr")


def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 16
    scene.cycles.use_denoising = False
    scene.render.resolution_x = 2048
    scene.render.resolution_y = 1024
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "OPEN_EXR"
    scene.render.image_settings.color_depth = "16"
    scene.render.image_settings.exr_codec = "ZIP"
    scene.view_settings.view_transform = "Raw"
    scene.view_settings.look = "None"
    scene.view_settings.exposure = 0.0

    # Equirectangular panoramic camera at origin looking toward +Y
    cam_data = bpy.data.cameras.new("HdriCam")
    cam_data.type = "PANO"
    if hasattr(cam_data, "panorama_type"):
        cam_data.panorama_type = "EQUIRECTANGULAR"
    elif hasattr(cam_data, "cycles"):
        cam_data.cycles.panorama_type = "EQUIRECTANGULAR"
    cam = bpy.data.objects.new("HdriCam", cam_data)
    scene.collection.objects.link(cam)
    cam.location = (0.0, 0.0, 0.0)
    cam.rotation_euler = (math.pi * 0.5, 0.0, 0.0)
    scene.camera = cam

    # Physical Nishita outdoor sky + subtle high-altitude cirrus cloud wisps
    world = bpy.data.worlds.new("StadiumSkyWorld")
    scene.world = world
    world.use_nodes = True
    nt = world.node_tree
    nt.nodes.clear()

    out = nt.nodes.new("ShaderNodeOutputWorld")
    bg = nt.nodes.new("ShaderNodeBackground")
    bg.inputs["Strength"].default_value = 0.45

    sky = nt.nodes.new("ShaderNodeTexSky")
    sky.sky_type = "MULTIPLE_SCATTERING"
    sky.sun_disc = True
    sky.sun_elevation = math.radians(45.0)
    sky.sun_rotation = math.radians(35.0)
    sky.air_density = 1.1
    if hasattr(sky, "aerosol_density"):
        sky.aerosol_density = 0.8
    elif hasattr(sky, "dust_density"):
        sky.dust_density = 0.8
    if hasattr(sky, "ozone_density"):
        sky.ozone_density = 1.2

    tex_coord = nt.nodes.new("ShaderNodeTexCoord")
    sep_xyz = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tex_coord.outputs["Generated"], sep_xyz.inputs["Vector"])

    # Height mask so cirrus only lives above Z > 0.08
    height_map = nt.nodes.new("ShaderNodeMapRange")
    height_map.clamp = True
    height_map.inputs["From Min"].default_value = 0.08
    height_map.inputs["From Max"].default_value = 0.35
    height_map.inputs["To Min"].default_value = 0.0
    height_map.inputs["To Max"].default_value = 1.0
    nt.links.new(sep_xyz.outputs["Z"], height_map.inputs["Value"])

    mapping = nt.nodes.new("ShaderNodeMapping")
    mapping.inputs["Scale"].default_value = (1.6, 1.6, 9.0)
    nt.links.new(tex_coord.outputs["Generated"], mapping.inputs["Vector"])

    noise = nt.nodes.new("ShaderNodeTexNoise")
    noise.inputs["Scale"].default_value = 3.2
    noise.inputs["Detail"].default_value = 6.0
    noise.inputs["Roughness"].default_value = 0.58
    nt.links.new(mapping.outputs["Vector"], noise.inputs["Vector"])

    cloud_ramp = nt.nodes.new("ShaderNodeMapRange")
    cloud_ramp.clamp = True
    cloud_ramp.inputs["From Min"].default_value = 0.58
    cloud_ramp.inputs["From Max"].default_value = 0.85
    cloud_ramp.inputs["To Min"].default_value = 0.0
    cloud_ramp.inputs["To Max"].default_value = 0.28
    nt.links.new(noise.outputs["Fac"], cloud_ramp.inputs["Value"])

    mask_mul = nt.nodes.new("ShaderNodeMath")
    mask_mul.operation = "MULTIPLY"
    nt.links.new(height_map.outputs["Result"], mask_mul.inputs[0])
    nt.links.new(cloud_ramp.outputs["Result"], mask_mul.inputs[1])

    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = "RGBA"
    mix.inputs["B"].default_value = (2.6, 2.55, 2.48, 1.0)
    nt.links.new(mask_mul.outputs["Value"], mix.inputs["Factor"])
    nt.links.new(sky.outputs["Color"], mix.inputs["A"])

    nt.links.new(mix.outputs["Result"], bg.inputs["Color"])
    nt.links.new(bg.outputs["Background"], out.inputs["Surface"])

    scene.render.filepath = OUT_PATH
    bpy.ops.render.render(write_still=True)
    print(f"[hdri] rendered {OUT_PATH} ({os.path.getsize(OUT_PATH)} bytes)")


if __name__ == "__main__":
    main()
