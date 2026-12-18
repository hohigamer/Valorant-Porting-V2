"""Run in background Blender after WorkspaceChecks --props."""
import json
import sys
import tempfile
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
from valorant_porting import importer

for name in ("Crate_6_KingdomStackedA", "Plant_3_FernA", "Foliage_2_MapleLeafWallSmall", "Tree_2_ArborvitaeA"):
    payload = json.loads((Path(tempfile.gettempdir()) / f"vp-test-{name}.json").read_text(encoding="utf-8-sig"))
    opts = importer.options_from_scene(None)
    task = importer.run_import(payload, opts)
    try:
        while True:
            next(task)
    except StopIteration as done:
        result = done.value
    assert not result.errors and not result.warnings, (result.errors, result.warnings)
    obj = next(o for o in bpy.data.collections[result.collection].objects if o.type == "MESH")
    assert obj.location.length < 1e-5
    assert 0.05 < max(obj.dimensions) < 100, obj.dimensions
    mats = payload["Data"]["Parts"][0]["Materials"]
    assert len(mats) == len(obj.material_slots)
    for entry in mats:
        mat = obj.material_slots[entry["SlotIndex"]].material
        assert mat.get("vp_prop") and mat.name.startswith(entry["MaterialName"])
        bsdf = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
        for socket in ("Base Color", "Alpha", "Normal"):
            assert bsdf.inputs[socket].is_linked, socket
        if any(t["Name"] == "MRA" for t in entry["Textures"]):
            assert bsdf.inputs["Roughness"].is_linked and bsdf.inputs["Metallic"].is_linked
            assert any(n.label == "Ambient occlusion" for n in mat.node_tree.nodes)
        if not name.startswith("Crate"):
            source = bsdf.inputs["Alpha"].links[0].from_node
            if source.type == "MATH":
                source = source.inputs[0].links[0].from_node
            alpha = source.image.pixels[:][3::4]
            assert min(alpha) == 0 and max(alpha) == 1
    print("PASS", name, len(mats), "slots", tuple(obj.dimensions))
