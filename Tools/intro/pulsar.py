# The studio intro: a pulsar on black, "AstroSphere Studios" in Accuratist. Blender 5.3 (Eevee), run by build.sh:
#   flatpak run org.blender.Blender -b --python pulsar.py -- OUT_DIR [--preview]
# A neutron star with a glow, dipole field lines and two beams from its magnetic poles that turn round the
# tilted spin axis; each time the near beam sweeps past the camera the picture flashes (the pulse).
import math
import random
import sys

import bpy
import bmesh
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
out_dir = args[0]
preview = "--preview" in args
here = __file__.rsplit("/", 1)[0]
font_path = here + "/../../KotH.Game/Menu/Fonts/Accuratist.otf"

FPS, SECONDS = 60, 8.0
FRAMES = int(FPS * SECONDS)
SPIN = 0.9375                   # turns a second: a pulse every 1.07 s
TILT = math.radians(60)         # magnetic axis to spin axis
MISS = math.radians(6)          # the near beam passes the camera this close
PULSE_AT = 2.4                  # seconds: a pulse as the name appears
BOLD = 0.012                    # text outline offset, per unit of text size
TEXT_IN, FADE_IN, FADE_OUT = (2.35, 2.85), (0.0, 0.6), (7.2, 8.0)

random.seed(7)
scene = bpy.context.scene
for o in list(bpy.data.objects):
    bpy.data.objects.remove(o)

scene.render.engine = "BLENDER_EEVEE"
scene.render.fps = FPS
scene.frame_start, scene.frame_end = 1, FRAMES
scene.render.resolution_x, scene.render.resolution_y = (960, 540) if preview else (2560, 1440)
scene.render.resolution_percentage = 100
scene.eevee.taa_render_samples = 16 if preview else 32
scene.render.use_motion_blur = not preview
scene.render.motion_blur_shutter = 0.5
scene.render.film_transparent = False
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGB"
scene.render.image_settings.color_depth = "8"
scene.render.dither_intensity = 1.0
scene.view_settings.view_transform = "AgX"
scene.render.filepath = out_dir + "/"


def smooth(t):
    t = min(1.0, max(0.0, t))
    return t * t * (3 - 2 * t)


def ramp(t, span):
    return smooth((t - span[0]) / (span[1] - span[0]))


def glow_material(name, color, strength, facing_power=0.0, along=None):
    """Additive emission (emission over full transparency), brightest where the surface faces the camera
    when facing_power > 0, fading along local Z over `along` units when given."""
    m = bpy.data.materials.new(name)
    m.surface_render_method = "BLENDED"
    m.use_backface_culling = False
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    emit = nt.nodes.new("ShaderNodeEmission")
    emit.inputs["Color"].default_value = (*color, 1)
    clear = nt.nodes.new("ShaderNodeBsdfTransparent")
    add = nt.nodes.new("ShaderNodeAddShader")
    nt.links.new(emit.outputs[0], add.inputs[0])
    nt.links.new(clear.outputs[0], add.inputs[1])
    nt.links.new(add.outputs[0], out.inputs["Surface"])
    level = nt.nodes.new("ShaderNodeValue")
    level.name = "Level"
    level.outputs[0].default_value = strength
    factor = level.outputs[0]
    if facing_power > 0:
        weight = nt.nodes.new("ShaderNodeLayerWeight")
        weight.inputs["Blend"].default_value = 0.5
        inv = nt.nodes.new("ShaderNodeMath")
        inv.operation = "SUBTRACT"
        inv.inputs[0].default_value = 1.0
        nt.links.new(weight.outputs["Facing"], inv.inputs[1])
        pw = nt.nodes.new("ShaderNodeMath")
        pw.operation = "POWER"
        pw.inputs[1].default_value = facing_power
        nt.links.new(inv.outputs[0], pw.inputs[0])
        mul = nt.nodes.new("ShaderNodeMath")
        mul.operation = "MULTIPLY"
        nt.links.new(factor, mul.inputs[0])
        nt.links.new(pw.outputs[0], mul.inputs[1])
        factor = mul.outputs[0]
    if along:
        coord = nt.nodes.new("ShaderNodeTexCoord")
        sep = nt.nodes.new("ShaderNodeSeparateXYZ")
        nt.links.new(coord.outputs["Object"], sep.inputs[0])
        fade = nt.nodes.new("ShaderNodeMapRange")
        fade.inputs["From Min"].default_value = 0.0
        fade.inputs["From Max"].default_value = along
        fade.inputs["To Min"].default_value = 1.0
        fade.inputs["To Max"].default_value = 0.0
        nt.links.new(sep.outputs["Z"], fade.inputs["Value"])
        pw = nt.nodes.new("ShaderNodeMath")
        pw.operation = "POWER"
        pw.inputs[1].default_value = 2.2
        nt.links.new(fade.outputs[0], pw.inputs[0])
        mul = nt.nodes.new("ShaderNodeMath")
        mul.operation = "MULTIPLY"
        nt.links.new(factor, mul.inputs[0])
        nt.links.new(pw.outputs[0], mul.inputs[1])
        factor = mul.outputs[0]
    nt.links.new(factor, emit.inputs["Strength"])
    return m


def key_level(material, value, frame):
    node = material.node_tree.nodes["Level"]
    node.outputs[0].default_value = value
    node.outputs[0].keyframe_insert("default_value", frame=frame)


def mesh_object(name, bm, material, parent=None):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    scene.collection.objects.link(ob)
    ob.data.materials.append(material)
    ob.parent = parent
    return ob


def empty(name, parent=None):
    ob = bpy.data.objects.new(name, None)
    scene.collection.objects.link(ob)
    ob.parent = parent
    return ob


# The world: near black with a faint blue-violet haze.
world = bpy.data.worlds.new("Space")
scene.world = world
wt = world.node_tree
bg = wt.nodes["Background"]
noise = wt.nodes.new("ShaderNodeTexNoise")
noise.inputs["Scale"].default_value = 1.6
noise.inputs["Detail"].default_value = 8.0
coord = wt.nodes.new("ShaderNodeTexCoord")
wt.links.new(coord.outputs["Generated"], noise.inputs["Vector"])
haze = wt.nodes.new("ShaderNodeValToRGB")
haze.color_ramp.elements[0].position = 0.45
haze.color_ramp.elements[0].color = (0, 0, 0, 1)
haze.color_ramp.elements[1].position = 0.85
haze.color_ramp.elements[1].color = (0.0035, 0.003, 0.009, 1)
wt.links.new(noise.outputs["Fac"], haze.inputs["Fac"])
wt.links.new(haze.outputs["Color"], bg.inputs["Color"])
bg.inputs["Strength"].default_value = 1.0

# Background stars: small glowing points on a far sphere.
bm = bmesh.new()
for _ in range(900):
    d = Vector((random.gauss(0, 1), random.gauss(0, 1), random.gauss(0, 1))).normalized()
    if d.y < -0.2:
        d.y = -d.y
    size = 0.04 + 0.12 * random.random() ** 4
    bmesh.ops.create_icosphere(bm, subdivisions=1, radius=size, matrix=Matrix.Translation(d * 70))
stars = mesh_object("Stars", bm, glow_material("StarDots", (0.85, 0.9, 1.0), 3.0))

# The spin frame (axis tilted so the near beam passes MISS from the camera) and the magnetic frame in it.
camera_from, camera_to = Vector((0.4, -21.0, 1.8)), Vector((0.0, -16.5, 1.3))
target = Vector((0, 0, -1.9))
to_camera = (camera_from.lerp(camera_to, 0.4) - Vector()).normalized()
axis = Vector((0, 0, 1))
side = axis.cross(to_camera).normalized()
lean = (TILT - MISS) - axis.angle(to_camera)
axis = (Matrix.Rotation(-lean, 3, side) @ axis).normalized()
align = axis.to_track_quat("Z", "Y").to_matrix()

spin = empty("Spin")
spin.rotation_mode = "QUATERNION"
magnet = empty("Magnet", spin)
magnet.rotation_mode = "XYZ"
magnet.rotation_euler = (TILT, 0, 0)


def spin_matrix(phase):
    return align @ Matrix.Rotation(phase, 3, "Z")


def beam_dir(phase):
    return (spin_matrix(phase) @ (Matrix.Rotation(TILT, 3, "X") @ Vector((0, 0, 1)))).normalized()


def camera_at(t):
    return camera_from.lerp(camera_to, smooth(t / SECONDS))


# The phase that brings the beam closest to the camera at PULSE_AT.
best = min(range(3600), key=lambda k: beam_dir(k / 3600 * 2 * math.pi).angle(camera_at(PULSE_AT).normalized()))
phase0 = best / 3600 * 2 * math.pi - 2 * math.pi * SPIN * PULSE_AT

# The star, its glow, the beams and the field lines.
bm = bmesh.new()
bmesh.ops.create_uvsphere(bm, u_segments=48, v_segments=24, radius=0.3)
core_mat = glow_material("Core", (0.7, 0.82, 1.0), 25.0)
core = mesh_object("Core", bm, core_mat, spin)
bm = bmesh.new()
bmesh.ops.create_uvsphere(bm, u_segments=64, v_segments=32, radius=1.3)
halo_mat = glow_material("Halo", (0.3, 0.5, 1.0), 1.5, facing_power=6.0)
halo = mesh_object("Halo", bm, halo_mat)

beam_mat = glow_material("Beam", (0.3, 0.55, 1.0), 3.0, facing_power=4.0, along=34.0)
for sign in (1, -1):
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=False, segments=96, radius1=0.04, radius2=1.2, depth=34.0,
                          matrix=Matrix.Translation((0, 0, 17.0)))
    ob = mesh_object("Beam" + ("N" if sign > 0 else "S"), bm, beam_mat, magnet)
    if sign < 0:
        ob.rotation_euler = (math.pi, 0, 0)

field_mat = glow_material("Field", (0.25, 0.45, 1.0), 1.2)
for shell in (0.9, 1.5, 2.3):
    for k in range(8):
        phi = k / 8 * 2 * math.pi + shell
        curve = bpy.data.curves.new("Line", "CURVE")
        curve.dimensions = "3D"
        curve.bevel_depth = 0.004 + 0.002 * shell
        curve.bevel_resolution = 2
        theta0 = math.asin(math.sqrt(0.3 / shell))
        pts = []
        for i in range(81):
            th = theta0 + (math.pi - 2 * theta0) * i / 80
            r = shell * math.sin(th) ** 2
            pts.append((r * math.sin(th) * math.cos(phi), r * math.sin(th) * math.sin(phi), r * math.cos(th)))
        spline = curve.splines.new("POLY")
        spline.points.add(len(pts) - 1)
        for p, q in zip(spline.points, pts):
            p.co = (*q, 1)
        ob = bpy.data.objects.new("Line", curve)
        scene.collection.objects.link(ob)
        ob.data.materials.append(field_mat)
        ob.parent = magnet

# Camera with the name fixed in front of it.
cam_data = bpy.data.cameras.new("Camera")
cam_data.lens = 35
camera = bpy.data.objects.new("Camera", cam_data)
scene.collection.objects.link(camera)
scene.camera = camera
aim = empty("Aim")
aim.location = target
track = camera.constraints.new("TRACK_TO")
track.target = aim
track.track_axis = "TRACK_NEGATIVE_Z"
track.up_axis = "UP_Y"

font = bpy.data.fonts.load(font_path)
text_mat = glow_material("Name", (0.96, 0.97, 1.0), 0.0)
# Accuratist has no bold: the outline grown by Offset, 1.2 % of the size (Luca's pick, 04.12.).
for body, size, y, spacing in (("AstroSphere", 0.27, -0.40, 1.0), ("Studios", 0.1, -0.63, 1.6)):
    data = bpy.data.curves.new(body, "FONT")
    data.body = body
    data.font = font
    data.size = size
    data.align_x = "CENTER"
    data.align_y = "CENTER"
    data.space_character = spacing
    data.extrude = 0.0
    data.offset = BOLD * size
    ob = bpy.data.objects.new(body, data)
    scene.collection.objects.link(ob)
    ob.data.materials.append(text_mat)
    ob.parent = camera
    ob.location = (0, y, -3.0)

# Keys for every frame: spin, camera, pulse flash, the name and the fade from and to black.
for f in range(1, FRAMES + 1):
    t = (f - 1) / FPS
    phase = phase0 + 2 * math.pi * SPIN * t
    spin.rotation_quaternion = spin_matrix(phase).to_quaternion()
    spin.keyframe_insert("rotation_quaternion", frame=f)
    camera.location = camera_at(t)
    camera.keyframe_insert("location", frame=f)
    miss = beam_dir(phase).angle(camera.location.normalized())
    flash = math.exp(-((miss - MISS) / math.radians(9)) ** 2)
    key_level(halo_mat, 1.5 + 20.0 * flash, f)
    key_level(core_mat, 25.0 + 60.0 * flash, f)
    name = ramp(t, TEXT_IN)
    key_level(text_mat, 2.6 * name + 2.0 * name * flash, f)
    scene.view_settings.exposure = -10.0 * (1 - ramp(t, FADE_IN)) - 10.0 * ramp(t, FADE_OUT)
    scene.view_settings.keyframe_insert("exposure", frame=f)
for action in bpy.data.actions:
    for layer in getattr(action, "layers", []):
        for strip in layer.strips:
            for bag in strip.channelbags:
                for fc in bag.fcurves:
                    for kp in fc.keyframe_points:
                        kp.interpolation = "LINEAR"

# Compositor: a wide fog glow plus a bloom.
tree = bpy.data.node_groups.new("Glow", "CompositorNodeTree")
scene.compositing_node_group = tree
tree.interface.new_socket("Image", in_out="OUTPUT", socket_type="NodeSocketColor")
layers = tree.nodes.new("CompositorNodeRLayers")
fog = tree.nodes.new("CompositorNodeGlare")
fog.inputs["Type"].default_value = "Fog Glow"
fog.inputs["Quality"].default_value = "High"
fog.inputs["Threshold"].default_value = 1.5
fog.inputs["Strength"].default_value = 0.25
fog.inputs["Size"].default_value = 0.7
bloom = tree.nodes.new("CompositorNodeGlare")
bloom.inputs["Type"].default_value = "Bloom"
bloom.inputs["Quality"].default_value = "High"
bloom.inputs["Threshold"].default_value = 1.0
bloom.inputs["Strength"].default_value = 0.3
bloom.inputs["Size"].default_value = 0.6
output = tree.nodes.new("NodeGroupOutput")
tree.links.new(layers.outputs["Image"], fog.inputs["Image"])
tree.links.new(fog.outputs[0], bloom.inputs["Image"])
tree.links.new(bloom.outputs[0], output.inputs[0])

frames = [int(a) for a in args if a.isdigit()]
if frames:
    for f in frames:
        scene.frame_set(f)
        scene.render.filepath = f"{out_dir}/{f:04d}.png"
        bpy.ops.render.render(write_still=True)
else:
    bpy.ops.render.render(animation=True)
