"""Bake the mechanical switch with Blender 4.3. Run from the glass directory."""

import bpy, math, os
from mathutils import Vector

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.samples = 48
scene.cycles.use_denoising = False
scene.render.film_transparent = True
scene.render.resolution_x = scene.render.resolution_y = 680
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"
scene.world = bpy.data.worlds.new("Warm studio")
scene.world.color = (0.3, 0.19, 0.12)


def material(name, rgb, metal, rough):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    p = m.node_tree.nodes.get("Principled BSDF")
    for k, v in [
        ("Base Color", (*rgb, 1)),
        ("Metallic", metal),
        ("Roughness", rough),
        ("Coat Weight", 0.36),
    ]:
        p.inputs[k].default_value = v
    return m


metal = material("Titanium", (0.3, 0.24, 0.19), 0.9, 0.19)
resin = material("Porcelain", (0.91, 0.82, 0.68), 0.16, 0.26)
black = material("Carbon", (0.009, 0.012, 0.015), 0.45, 0.29)
lime = material("Acid", (0.32, 1, 0.018), 0.22, 0.16)


def mold(name, w, h, a, b, d, mat, r):
    verts = []
    for z, s in [(a, 1), (b, d)]:
        for i in range(4):
            sign = [(1, 1), (-1, 1), (-1, -1), (1, -1)][i]
            for j in range(12):
                angle = (i + j / 11) * math.pi / 2
                verts.append(
                    (
                        ((w - r) * sign[0] + r * math.cos(angle)) * s,
                        ((h - r) * sign[1] + r * math.sin(angle)) * s,
                        z,
                    )
                )
    faces = [list(range(47, -1, -1)), list(range(48, 96))]
    for i in range(48):
        n = (i + 1) % 48
        faces.append([i, n, n + 48, i + 48])
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(verts, [], faces)
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    scene.collection.objects.link(obj)
    obj.data.materials.append(mat)
    mod = obj.modifiers.new("Fillet", "BEVEL")
    mod.width = min(0.068, (b - a) * 0.38)
    mod.segments = 8
    obj.modifiers.new("Weighted normals", "WEIGHTED_NORMAL")


mold("Base", 1, 0.99, 0, 0.16, 1, black, 0.24)
mold("Polished collar", 1, 0.99, 0.13, 0.22, 1, metal, 0.24)
mold("Switch", 0.87, 0.86, 0.22, 0.31, 1, lime, 0.18)
mold("Key", 0.988, 0.97, 0.31, 0.87, 0.85, resin, 0.218)
bpy.ops.object.text_add(location=(0, 0.01, 0.871))
obj = bpy.context.object
obj.data.body = "F8"
obj.data.align_x = "CENTER"
obj.data.align_y = "CENTER"
obj.data.font = bpy.data.fonts.load(os.path.abspath("assets/Inter-Bold.ttf"))
obj.data.size = 1.012
obj.data.extrude = 0.003
obj.data.materials.append(black)


def aim(o):
    o.rotation_euler = (
        (Vector((0, 0, 0.44)) - o.location).to_track_quat("-Z", "Y").to_euler()
    )


for pos, pow, size, color in [
    ((-3, -2, 6), 440, 4, (1, 0.92, 0.82)),
    ((2, 3, 3), 340, 2, (1, 0.63, 0.37)),
    ((4, -2, 2), 140, 3, (0.75, 0.86, 1)),
]:
    bpy.ops.object.light_add(type="AREA", location=pos)
    obj = bpy.context.object
    obj.data.energy = pow
    obj.data.size = size
    obj.data.color = color
    aim(obj)
bpy.ops.object.camera_add(location=(2, -3.8, 9))
cam = bpy.context.object
aim(cam)
cam.data.lens = 109
scene.camera = cam
scene.render.filepath = os.path.abspath("cache/keycap.png")
bpy.ops.file.pack_all()
bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath("cache/keycap.blend"))
bpy.ops.render.render(write_still=True)
