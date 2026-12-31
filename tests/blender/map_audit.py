"""Real map import through USD, run in background Blender after WorkspaceChecks --audit map <folder> <name>.

blender --background --factory-startup --python-exit-code 1 --python tests/blender/map_audit.py -- <folder>/<name>.json

Imports the exported map in an empty scene and checks that it reports no error, that meshes, lights and
materials arrive, that the materials manifest is applied (image textures with real pixels on most meshes)
and that collision helpers and the sky dome are left out, as the default parts ask.
"""
import json
import sys
import time
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
from valorant_porting import importer  # noqa: E402
from valorant_porting.importer import maps  # noqa: E402

payload_path = Path(sys.argv[sys.argv.index("--") + 1]).resolve()
payload = json.loads(payload_path.read_text(encoding="utf-8-sig"))
failures = []


def check(ok, text):
    print("PASS" if ok else "FAIL", text)
    if not ok:
        failures.append(text)


bpy.ops.wm.read_factory_settings(use_empty=True)
started = time.time()
task = importer.run_import(payload, importer.options_from_scene(None))
try:
    while True:
        next(task)
except StopIteration as done:
    result = done.value
seconds = time.time() - started

check(not result.errors, f"no import error {result.errors}")
collection = bpy.data.collections.get(result.collection or "")
check(collection is not None, "the map has its collection")
objects = list(collection.all_objects) if collection else []
meshes = [o for o in objects if o.type == "MESH"]
lights = [o for o in objects if o.type == "LIGHT"]
check(len(meshes) >= 100, f"{len(meshes)} meshes imported")
check(len(lights) > 0, f"{len(lights)} lights imported")
check(not any(maps._is_helper_mesh(o) for o in meshes), "collision helpers left out")
check(not any(maps._is_sky(o) for o in meshes), "sky dome left out")


def textured(material):
    return material and material.node_tree and any(
        n.type == "TEX_IMAGE" and n.image is not None and n.image.size[0] > 0 for n in material.node_tree.nodes)


materials = {slot.material for o in meshes for slot in o.material_slots if slot.material}
check(len(materials) > 0, f"{len(materials)} materials built")
dressed = sum(1 for o in meshes if any(textured(slot.material) for slot in o.material_slots))
check(dressed >= len(meshes) * 0.5, f"{dressed}/{len(meshes)} meshes have a loaded image texture")
manifest = json.loads(Path(payload["AssetsRoot"], payload["Data"]["MapMaterials"]).read_text(encoding="utf-8"))
listed = [m for m in materials if maps._base_name(m.name) in manifest]
check(len(listed) >= len(materials) * 0.5, f"{len(listed)}/{len(materials)} materials resolved by the app")
# The last cleanup steps: alpha kept apart from colour, duplicate meshes sharing their data.
unpacked = {n.image.name for m in materials if m.node_tree for n in m.node_tree.nodes
            if n.type == "TEX_IMAGE" and n.image is not None and n.image.alpha_mode != "CHANNEL_PACKED"}
check(not unpacked, f"every map texture keeps its alpha apart ({len(unpacked)} do not)")
check(len({o.data for o in meshes}) < len(meshes), f"{len({o.data for o in meshes})} mesh data shared by {len(meshes)} meshes")
images = [i for i in bpy.data.images if i.source == "FILE"]
broken = [i.name for i in images if i.size[0] == 0]
check(not broken, f"{len(images)} images load ({len(broken)} without pixels: {broken[:5]})")
print(f"Map {payload['Data'].get('Name')} on Blender {bpy.app.version_string}: {len(meshes)} meshes, "
      f"{len(lights)} lights, {len(materials)} materials in {seconds:.0f} s")
print(f"{len(failures)} failures")
if failures:
    sys.exit(1)
