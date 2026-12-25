"""Strict check of real imports, run in background Blender after WorkspaceChecks --audit export <folder>.

blender --background --factory-startup --python tests/blender/import_audit.py -- <folder> [render] [only=a,b] [shard=k/n]

Imports every payload of <folder>/index.json in an empty scene and checks that each part, slot,
material and texture is the one the payload asks for, that textures load with real pixels and
that attachments hang from existing bones. With "render", it also writes <id>.render.png.
"""
import json
import math
import sys
from collections import Counter
from pathlib import Path

import bpy
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
from valorant_porting import importer  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
folder = Path(args[0]).resolve()
render = "render" in args
flip = "flip" in args
only = next((a.split("=", 1)[1] for a in args if a.startswith("only=")), None)
# shard=k/n imports every n-th payload from the k-th, to run several Blenders side by side
shard = next((tuple(map(int, a.split("=", 1)[1].split("/"))) for a in args if a.startswith("shard=")), (0, 1))
entries = json.loads((folder / "index.json").read_text(encoding="utf-8-sig"))[shard[0]::shard[1]]
failures = []
unused = Counter()
flat = Counter()
textureless = Counter()
NO_DIFFUSE = ("transparent", "tritium", "glass", "lens", "notex", "hologram", "fog", "emissive", "_fx", "scope")


def fail(item, text):
    failures.append(f"{item} · {text}")
    print("FAIL", item, "·", text)


def run(payload):
    task = importer.run_import(payload, importer.options_from_scene(None))
    try:
        while True:
            next(task)
    except StopIteration as done:
        return done.value


def linked_image(socket):
    for link in socket.links:
        node = link.from_node
        if node.type == "TEX_IMAGE":
            return node.image
        for inp in node.inputs:
            if inp.is_linked and (image := linked_image(inp)) is not None:
                return image
    return None


def pixel_spread(image):
    copy = image.copy()
    try:
        copy.scale(32, 32)
        px = copy.pixels[:]
    finally:
        bpy.data.images.remove(copy)
    channels = [px[c::4] for c in range(3)]
    return max(max(ch) - min(ch) for ch in channels)


def diffuse_socket(material):
    nodes = material.node_tree.nodes
    base = nodes.get("VP Base Material")
    if base is not None:
        return base.inputs.get("Diffuse")
    bsdf = next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)
    return bsdf.inputs["Base Color"] if bsdf else None


def frame(objects, path, side=False):
    corners = [o.matrix_world @ Vector(c) for o in objects for c in o.bound_box]
    low = Vector((min(c[i] for c in corners) for i in range(3)))
    high = Vector((max(c[i] for c in corners) for i in range(3)))
    size = high - low
    center = (low + high) / 2
    # weapons lie along X: look at them from the side, whatever sticks out of them
    thin = 1 if side else min(range(3), key=lambda i: size[i])
    scene = bpy.context.scene
    cam = bpy.data.objects.new("AuditCam", bpy.data.cameras.new("AuditCam"))
    scene.collection.objects.link(cam)
    cam.data.type = "ORTHO"
    across = max(size[i] for i in range(2) if i != thin) if thin != 2 else max(size[0], size[1])
    cam.data.ortho_scale = max(across, (size[2] if thin != 2 else min(size[0], size[1])) * 16 / 9) * 1.08
    direction = Vector((0, 0, 0))
    direction[thin] = -1 if flip else 1
    cam.location = center + direction * (max(size) * 3 + 1)
    cam.rotation_euler = (-direction).to_track_quat("-Z", "Y").to_euler()
    cam.data.clip_end = max(size) * 10 + 10
    scene.camera = cam
    sun = bpy.data.objects.new("AuditSun", bpy.data.lights.new("AuditSun", "SUN"))
    sun.data.energy = 2
    sun.rotation_euler = cam.rotation_euler
    scene.collection.objects.link(sun)
    world = scene.world or bpy.data.worlds.new("AuditWorld")
    scene.world = world
    world.color = (0.35, 0.35, 0.38)
    if world.node_tree and (bg := world.node_tree.nodes.get("Background")):
        bg.inputs[0].default_value = (0.35, 0.35, 0.38, 1)
    scene.render.engine = next(e for e in ("BLENDER_EEVEE_NEXT", "BLENDER_EEVEE")
                               if e in {i.identifier for i in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items})
    scene.render.resolution_x, scene.render.resolution_y = 768, 432
    scene.render.film_transparent = False
    scene.view_settings.view_transform = "Standard"
    if hasattr(scene, "eevee"):
        scene.eevee.taa_render_samples = 16
    scene.render.filepath = str(path)
    bpy.ops.render.render(write_still=True)


for entry in entries:
    item = entry["Id"]
    if only and not any(part in item for part in only.split(",")):
        continue
    bpy.ops.wm.read_factory_settings(use_empty=True)
    payload = json.loads(Path(entry["Payload"]).read_text(encoding="utf-8-sig"))
    try:
        result = run(payload)
    except Exception as exc:
        fail(item, f"import raised {exc!r}")
        continue
    for text in result.errors + result.warnings:
        fail(item, "reported: " + text)
    for name in result.missing_textures:
        fail(item, "missing texture " + name)
    collection = bpy.data.collections.get(result.collection or "")
    if collection is None:
        fail(item, "no collection")
        continue
    meshes = [o for o in collection.all_objects if o.type == "MESH"]
    parts = payload["Data"]["Parts"]
    if len(meshes) < len(parts):
        fail(item, f"{len(meshes)} meshes for {len(parts)} parts")
    for part in parts:
        stem = part["MeshName"].rsplit("_LOD0", 1)[0]
        # the file keeps the case of the package path, which is not always the mesh name's
        key = stem.casefold()
        obj = next((o for o in meshes if o.name.casefold().startswith(key) or o.data.name.casefold().startswith(key)
                    or (o.parent and o.parent.name.casefold().startswith(key))), None)
        if obj is None:
            fail(item, f"no object for {stem} among {[o.name for o in meshes]}")
            continue
        if not obj.data.uv_layers:
            fail(item, f"{stem} has no UV map")
        if not len(obj.data.vertices) or any(not math.isfinite(v) for v in obj.dimensions) or max(obj.dimensions) < 1e-4:
            fail(item, f"{stem} has broken geometry {tuple(obj.dimensions)}")
        expected = entry["Expected"].get(part["MeshName"], {})
        if len(obj.material_slots) != len(expected):
            fail(item, f"{stem} has {len(obj.material_slots)} slots, the export {len(expected)}")
        for index, name in expected.items():
            index = int(index)
            if index >= len(obj.material_slots):
                continue
            material = obj.material_slots[index].material
            if material is None or material.get("vp_source_material") != name:
                fail(item, f"{stem} slot {index} is {material and material.get('vp_source_material', material.name)}, expected {name}")
                continue
            for node in material.node_tree.nodes:
                if node.type == "FRAME" and node.label == "Unused Textures":
                    for child in material.node_tree.nodes:
                        if child.parent == node and child.type == "TEX_IMAGE":
                            unused[child.label or child.name] += 1
            source = next((m for key in ("StyleMaterials", "OverrideMaterials", "Materials") for m in reversed(part.get(key) or [])
                           if m.get("SlotIndex") == index), {})
            if not source.get("Textures"):
                textureless[name] += 1
                continue
            if importer._hidden_at_rest(source):
                continue
            socket = diffuse_socket(material)
            image = linked_image(socket) if socket else None
            if image is None:
                if not any(word in name.lower() for word in NO_DIFFUSE):
                    fail(item, f"{stem} slot {index} {name} has no diffuse texture")
                continue
            if not image.has_data and image.size[0] == 0:
                fail(item, f"{name} diffuse {image.name} did not load")
            elif pixel_spread(image) < 0.02:
                flat[name] += 1
    for obj in collection.all_objects:
        for constraint in obj.constraints:
            if constraint.type != "CHILD_OF":
                continue
            target = constraint.target
            if target is None:
                fail(item, f"{obj.name} attachment has no target")
            elif constraint.subtarget and target.type == "ARMATURE" and constraint.subtarget not in target.data.bones:
                fail(item, f"{obj.name} hangs from missing bone {constraint.subtarget}")
    if render:
        try:
            frame(meshes, folder / f"{item}.render.png", side=item.startswith("Weapon"))
        except Exception as exc:
            fail(item, f"render failed {exc!r}")
    print("DONE", item, len(meshes), "meshes")

print("UNUSED TEXTURE PARAMETERS", dict(unused.most_common(40)))
print("UNIFORM DIFFUSE", dict(flat.most_common(40)))
print("TEXTURELESS MATERIALS", dict(textureless.most_common(60)))
print(f"{len(failures)} failures")
sys.exit(1 if failures else 0)
