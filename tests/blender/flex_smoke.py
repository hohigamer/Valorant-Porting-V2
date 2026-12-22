"""Run in background Blender after WorkspaceChecks --flex."""
import json
import sys
import tempfile
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
from valorant_porting import importer

payloads = sorted(Path(tempfile.gettempdir()).glob("vp-test-flex-*.json"))
assert payloads, "run WorkspaceChecks --flex first"
for path in payloads:
    payload = json.loads(path.read_text(encoding="utf-8-sig"))
    task = importer.run_import(payload, importer.options_from_scene(None))
    try:
        while True:
            next(task)
    except StopIteration as done:
        result = done.value
    assert not result.errors, result.errors
    meshes = [o for o in bpy.data.collections[result.collection].all_objects if o.type == "MESH"]
    assert len(meshes) >= len(payload["Data"]["Parts"]), (len(meshes), len(payload["Data"]["Parts"]))
    for obj in meshes:
        assert 0.01 < max(obj.dimensions) < 100, (obj.name, tuple(obj.dimensions))
        assert obj.material_slots and all(slot.material for slot in obj.material_slots), obj.name
    print("PASS", payload["Data"]["Name"], len(meshes), "meshes", result.warnings or "")
