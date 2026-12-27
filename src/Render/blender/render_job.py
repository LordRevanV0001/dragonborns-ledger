import bpy
import json
import math
import os
import struct
import sys
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:]
job_path = argv[0]
with open(job_path, "r", encoding="utf-8") as f:
    job = json.load(f)

force_cpu = job.get("forceCpu", False)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene

# Configure Cycles with GPU auto-detection (unless forced CPU)
scene.render.engine = "CYCLES"
cycles = scene.cycles
cycles.samples = 28
cycles.use_denoising = False

device_used = "CPU"
if not force_cpu:
    try:
        prefs = bpy.context.preferences.addons["cycles"].preferences
        for backend in ("HIP", "OPTIX", "CUDA", "ONEAPI"):
            try:
                prefs.compute_device_type = backend
                prefs.get_devices()
                gpus = [d for d in prefs.devices if d.type != "CPU"]
                if gpus:
                    for d in prefs.devices:
                        d.use = (d.type != "CPU")
                    cycles.device = "GPU"
                    device_used = f"GPU:{backend}:{gpus[0].name}"
                    break
            except Exception:
                continue
    except Exception:
        pass

if device_used == "CPU":
    cycles.device = "CPU"

# Color management & #44443f background
scene.view_settings.view_transform = "Standard"
scene.view_settings.look = "None"
world = bpy.data.worlds.new("StudioWorld")
scene.world = world
world.use_nodes = True
wnodes = world.node_tree.nodes
wlinks = world.node_tree.links
wnodes.clear()

out_w = wnodes.new("ShaderNodeOutputWorld")
mix_w = wnodes.new("ShaderNodeMixShader")
lp_w = wnodes.new("ShaderNodeLightPath")
bg_cam = wnodes.new("ShaderNodeBackground")
bg_lit = wnodes.new("ShaderNodeBackground")

# #44443f in linear space (~0.0578, 0.0578, 0.0497)
bg_cam.inputs["Color"].default_value = (0.0578, 0.0578, 0.0497, 1.0)
bg_cam.inputs["Strength"].default_value = 1.0
bg_lit.inputs["Color"].default_value = (0.24, 0.25, 0.28, 1.0)
bg_lit.inputs["Strength"].default_value = 1.15

wlinks.new(lp_w.outputs["Is Camera Ray"], mix_w.inputs["Fac"])
wlinks.new(bg_lit.outputs["Background"], mix_w.inputs[1])
wlinks.new(bg_cam.outputs["Background"], mix_w.inputs[2])
wlinks.new(mix_w.outputs["Shader"], out_w.inputs["Surface"])

img_cache = {}
def load_image(path, colorspace):
    if not path or not os.path.exists(path):
        return None
    key = (path, colorspace)
    if key in img_cache:
        return img_cache[key]
    im = bpy.data.images.load(path)
    im.colorspace_settings.name = colorspace
    im.alpha_mode = "CHANNEL_PACKED"
    img_cache[key] = im
    return im

root_empty = bpy.data.objects.new("ArmorRoot", None)
scene.collection.objects.link(root_empty)

all_pts = []
for idx, sh in enumerate(job["shapes"]):
    with open(sh["meshBin"], "rb") as bf:
        raw = bf.read()
    o = 0
    v_count, t_count, has_vc = struct.unpack_from("<III", raw, o)
    o += 12
    verts = []
    uvs = []
    vcs = []
    for _ in range(v_count):
        px, py, pz, u, v = struct.unpack_from("<fffff", raw, o)
        o += 20
        verts.append((px, py, pz))
        uvs.append((u, 1.0 - v))
        if has_vc:
            cr, cg, cb, ca = struct.unpack_from("<ffff", raw, o)
            o += 16
            vcs.append((cr, cg, cb, ca))
        if sh["kind"] != "EffectGlow" or len(job["shapes"]) == 1:
            all_pts.append((px, py, pz))
    tris = []
    for _ in range(t_count):
        i0, i1, i2 = struct.unpack_from("<III", raw, o)
        o += 12
        tris.append((i0, i1, i2))

    mesh = bpy.data.meshes.new(f"Mesh_{idx}")
    mesh.from_pydata(verts, [], tris)
    for poly in mesh.polygons:
        poly.use_smooth = True

    uv_layer = mesh.uv_layers.new(name="UVMap")
    for loop in mesh.loops:
        uv_layer.data[loop.index].uv = uvs[loop.vertex_index]

    if has_vc:
        ca_attr = mesh.color_attributes.new(name="VCol", type="FLOAT_COLOR", domain="POINT")
        for vi, vc in enumerate(vcs):
            ca_attr.data[vi].color = vc

    obj = bpy.data.objects.new(f"Shape_{idx}_{sh['name']}", mesh)
    obj.parent = root_empty
    scene.collection.objects.link(obj)

    mat = bpy.data.materials.new(name=f"Mat_{idx}")
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    nodes.clear()

    out_m = nodes.new("ShaderNodeOutputMaterial")
    kind = sh["kind"]

    if kind == "EffectGlow":
        em = nodes.new("ShaderNodeEmission")
        tr = nodes.new("ShaderNodeBsdfTransparent")
        mx = nodes.new("ShaderNodeMixShader")
        tex = nodes.new("ShaderNodeTexImage")
        tex.image = load_image(sh["diffusePng"], "sRGB")
        mul = nodes.new("ShaderNodeVectorMath")
        mul.operation = "MULTIPLY"
        ec = sh["emissiveColor"]
        mul.inputs[1].default_value = (ec[0], ec[1], ec[2])
        links.new(tex.outputs["Color"], mul.inputs[0])
        if has_vc:
            vc_node = nodes.new("ShaderNodeVertexColor")
            vc_node.layer_name = "VCol"
            mul_vc = nodes.new("ShaderNodeVectorMath")
            mul_vc.operation = "MULTIPLY"
            links.new(mul.outputs["Vector"], mul_vc.inputs[0])
            links.new(vc_node.outputs["Color"], mul_vc.inputs[1])
            links.new(mul_vc.outputs["Vector"], em.inputs["Color"])
            mul_a = nodes.new("ShaderNodeMath")
            mul_a.operation = "MULTIPLY"
            links.new(tex.outputs["Alpha"], mul_a.inputs[0])
            links.new(vc_node.outputs["Alpha"], mul_a.inputs[1])
            links.new(mul_a.outputs["Value"], mx.inputs["Fac"])
        else:
            links.new(mul.outputs["Vector"], em.inputs["Color"])
            links.new(tex.outputs["Alpha"], mx.inputs["Fac"])
        em.inputs["Strength"].default_value = max(1.0, sh["emissiveMult"] * 3.0)
        links.new(tr.outputs["BSDF"], mx.inputs[1])
        links.new(em.outputs["Emission"], mx.inputs[2])
        links.new(mx.outputs["Shader"], out_m.inputs["Surface"])
    else:
        bsdf = nodes.new("ShaderNodeBsdfPrincipled")
        tex_d = nodes.new("ShaderNodeTexImage")
        tex_d.image = load_image(sh["diffusePng"], "sRGB")

        if kind == "Skin":
            mul_s = nodes.new("ShaderNodeVectorMath")
            mul_s.operation = "MULTIPLY"
            mul_s.inputs[1].default_value = (1.12, 0.96, 0.86)
            links.new(tex_d.outputs["Color"], mul_s.inputs[0])
            links.new(mul_s.outputs["Vector"], bsdf.inputs["Base Color"])
            bsdf.inputs["Roughness"].default_value = 0.50
        else:
            links.new(tex_d.outputs["Color"], bsdf.inputs["Base Color"])

        if sh.get("normalPng") and not sh.get("isModelSpaceNormal", False) and kind != "Skin":
            tex_n = nodes.new("ShaderNodeTexImage")
            tex_n.image = load_image(sh["normalPng"], "Non-Color")
            nmap = nodes.new("ShaderNodeNormalMap")
            links.new(tex_n.outputs["Color"], nmap.inputs["Color"])
            links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])

            if kind == "Classic":
                # Specular in normal alpha -> roughness = 1 - 0.58 * alpha
                mul_r = nodes.new("ShaderNodeMath")
                mul_r.operation = "MULTIPLY"
                mul_r.inputs[1].default_value = -0.58
                add_r = nodes.new("ShaderNodeMath")
                add_r.operation = "ADD"
                add_r.inputs[1].default_value = 1.0
                links.new(tex_n.outputs["Alpha"], mul_r.inputs[0])
                links.new(mul_r.outputs["Value"], add_r.inputs[0])
                links.new(add_r.outputs["Value"], bsdf.inputs["Roughness"])
                if sh.get("isEnvMap", False):
                    bsdf.inputs["Metallic"].default_value = 0.42
        elif kind == "Classic":
            bsdf.inputs["Roughness"].default_value = 0.55

        if kind == "Pbr" and sh.get("rmaosPng"):
            tex_r = nodes.new("ShaderNodeTexImage")
            tex_r.image = load_image(sh["rmaosPng"], "Non-Color")
            sep = nodes.new("ShaderNodeSeparateColor")
            links.new(tex_r.outputs["Color"], sep.inputs["Color"])
            links.new(sep.outputs["Red"], bsdf.inputs["Roughness"])
            links.new(sep.outputs["Green"], bsdf.inputs["Metallic"])
            # Multiply AO (Blue) onto Base Color
            ao_mix = nodes.new("ShaderNodeMix")
            ao_mix.data_type = "RGBA"
            ao_mix.blend_type = "MULTIPLY"
            ao_mix.inputs["Factor"].default_value = 0.65
            links.new(tex_d.outputs["Color"], ao_mix.inputs["A"])
            comb_ao = nodes.new("ShaderNodeCombineColor")
            links.new(sep.outputs["Blue"], comb_ao.inputs["Red"])
            links.new(sep.outputs["Blue"], comb_ao.inputs["Green"])
            links.new(sep.outputs["Blue"], comb_ao.inputs["Blue"])
            links.new(comb_ao.outputs["Color"], ao_mix.inputs["B"])
            links.new(ao_mix.outputs["Result"], bsdf.inputs["Base Color"])

        if sh.get("glowPng"):
            tex_g = nodes.new("ShaderNodeTexImage")
            tex_g.image = load_image(sh["glowPng"], "sRGB")
            links.new(tex_g.outputs["Color"], bsdf.inputs["Emission Color"])
            bsdf.inputs["Emission Strength"].default_value = max(1.0, sh.get("emissiveMult", 1.0) * 2.0)

        cut = sh.get("alphaThreshold", -1)
        if cut >= 0:
            gt = nodes.new("ShaderNodeMath")
            gt.operation = "GREATER_THAN"
            gt.inputs[1].default_value = cut / 255.0
            links.new(tex_d.outputs["Alpha"], gt.inputs[0])
            links.new(gt.outputs["Value"], bsdf.inputs["Alpha"])

        links.new(bsdf.outputs["BSDF"], out_m.inputs["Surface"])

    obj.data.materials.append(mat)

# Recenter ArmorRoot to bounding-box center
xs = [p[0] for p in all_pts]
ys = [p[1] for p in all_pts]
zs = [p[2] for p in all_pts]
cx, cy, cz = (min(xs)+max(xs))*0.5, (min(ys)+max(ys))*0.5, (min(zs)+max(zs))*0.5
half_z = max(0.5, (max(zs)-min(zs))*0.5)
half_xy = max(0.5, max(max(xs)-min(xs), max(ys)-min(ys))*0.5)
radius = max(half_z, half_xy)

for child in root_empty.children:
    child.location = Vector((-cx, -cy, -cz))

# Orthographic camera looking along +Y (from y = -dist towards origin, matching our C# orthographic framing!)
cam_data = bpy.data.cameras.new("ArmorCam")
cam_data.type = "ORTHO"
w = job["width"]
h = job["height"]
aspect = w / float(h)
ortho_h = half_z / 0.435
ortho_w = half_xy / 0.435
if aspect >= 1.0:
    req_height = max(ortho_h, ortho_w / aspect)
    cam_data.ortho_scale = req_height * aspect
else:
    req_width = max(ortho_w, ortho_h * aspect)
    cam_data.ortho_scale = req_width / aspect

cam_data.clip_start = 0.1
cam_data.clip_end = radius * 20.0 + 500.0
cam_obj = bpy.data.objects.new("ArmorCam", cam_data)
scene.collection.objects.link(cam_obj)
cam_obj.location = Vector((0.0, -(radius * 4.0 + 50.0), 0.0))
cam_obj.rotation_euler = (math.pi * 0.5, 0.0, 0.0)
scene.camera = cam_obj

# 4-point directional lights matching our C# renderer
sun_specs = [
    ("Key",  (0.50, -0.75, 0.62),  (1.0, 0.96, 0.90), 4.2),
    ("Fill", (-0.85, -0.45, 0.25), (0.85, 0.92, 1.0), 1.6),
    ("RimL", (-0.42, 0.78, 0.52),  (0.92, 0.96, 1.0), 3.6),
    ("RimR", (0.75, 0.60, 0.35),   (1.0, 0.95, 0.88), 2.3),
]
for lname, ldir, lcol, lstr in sun_specs:
    ldata = bpy.data.lights.new(name=lname, type="SUN")
    ldata.color = lcol
    ldata.energy = lstr
    ldata.angle = math.radians(12.0)
    lobj = bpy.data.objects.new(name=lname, object_data=ldata)
    scene.collection.objects.link(lobj)
    direction = Vector(ldir).normalized()
    lobj.rotation_euler = direction.to_track_quat("Z", "Y").to_euler()

scene.render.resolution_x = w
scene.render.resolution_y = h
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = "JPEG"
scene.render.image_settings.quality = 92

for view in job["views"]:
    root_empty.rotation_euler = (0.0, 0.0, view["angle"])
    scene.render.filepath = view["outputJpeg"]
    bpy.ops.render.render(write_still=True)

with open(job["metaOut"], "w", encoding="utf-8") as mf:
    json.dump({"device": device_used}, mf)
