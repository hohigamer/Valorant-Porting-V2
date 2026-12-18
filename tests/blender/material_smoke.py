"""Blender --background --factory-startup --python-exit-code 1 -P tests/blender/material_smoke.py [-- <FortnitePorting checkout>]"""
from pathlib import Path
from types import SimpleNamespace
import sys
import tempfile

import bpy

if bpy.app.version < (5, 0, 0):
    # Blender 4.x builds every material with VP_Shader; material_compat_smoke covers it.
    print("material_smoke: skipped, the VP material groups need Blender 5.0 or later")
    sys.exit(0)

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
from valorant_porting import importer

importer.ensure_shaders()
groups = list(bpy.data.node_groups)
assert all("FPv" not in g.name and all("FPv" not in n.name + n.label for n in g.nodes) for g in groups)


def signature(tree):
    nodes = list(tree.nodes)
    return (
        [(n.bl_idname, tuple(n.location), n.width, n.hide) for n in nodes],
        [(nodes.index(link.from_node), link.from_socket.identifier,
          nodes.index(link.to_node), link.to_socket.identifier) for link in tree.links],
        [(i.name, i.in_out, i.socket_type) for i in tree.interface.items_tree if i.item_type == "SOCKET"],
    )


if "--" in sys.argv:
    library = Path(sys.argv[-1]) / "plugins/Blender/fortnite_porting/data/fortnite_porting_materials.blend"
    with bpy.data.libraries.load(str(library)) as (src, dst):
        dst.node_groups = [name for name in src.node_groups if name.replace("FPv4 ", "VP ") in bpy.data.node_groups]
    assert len(dst.node_groups) == len(groups)
    for source in dst.node_groups:
        group = bpy.data.node_groups[source.name.replace("FPv4 ", "VP ")]
        assert signature(group) == signature(source), group.name
    print("PASS original node types, coordinates, interfaces and links", len(groups))

opts = importer.options_from_scene(None)
ctx = importer._Context({}, opts, importer.ImportResult("Test", "Character"))
slot = SimpleNamespace(material=None)
for name in ("Albedo", "Normal", "MRAE", "Extra", "Strand Texture", "OverlayTexture"):
    image = bpy.data.images.new(name, width=4, height=4)
    image.pixels[:] = [.4, .5, .6, 1] * 16


def build(name, textures, scalars=(), vectors=(), kind="Character"):
    data = dict(MaterialName=name, Textures=[dict(Name=n, Value=n) for n in textures],
                Scalars=list(scalars), Vectors=list(vectors))
    slot.material = None
    importer.import_material(ctx, slot, data, kind)
    tree = slot.material.node_tree
    assert all(l.is_valid for l in tree.links)
    assert tree.nodes["VP Material Build"].outputs[0].links[0].to_node.type == "OUTPUT_MATERIAL"
    return tree.nodes


body = build("Agent_Inst", ["Albedo", "MRAE", "Normal", "Extra"], [dict(Name="Normal Intensity", Value=0.8)])
assert slot.material.name == "Agent_body"
base = body["VP Base Material"]
assert tuple(base.location) == (-200, 0)
assert base.outputs[0].links[0].to_node == body["VP Material Build"]
for label, slot_name in (("Albedo", "Diffuse"), ("Normal", "Normals"), ("S", "SpecularMasks"), ("M", "M")):
    node = base.inputs[slot_name].links[0].from_node
    assert node.label == (f"MRAE_{label.lower()}" if label in ("S", "M") else label)
    assert node.width == 250 and node.hide
    assert tuple(node.location) == (-500, -100 - 25 * base.inputs.find(slot_name))
    assert node.image.colorspace_settings.name == ("sRGB" if label == "Albedo" else "Non-Color")
assert next(n for n in body if n.label == "Extra").parent.label == "Unused Textures"
assert base.inputs["Normal Strength"].is_linked
slot.material.use_fake_user = True
source = bpy.data.images["MRAE"]
source.pixels[:] = [.2, .3, .6, 1] * 16
importer.materials.refresh_packed(source)
def check_maps(base):
    for socket, expected in (("SpecularMasks", (.3, .2, .6)), ("M", (.76, .5, 0))):
        image = base.inputs[socket].links[0].from_node.image
        assert image.packed_file and image.colorspace_settings.name == "Non-Color"
        assert all(abs(a-b) < .01 for a,b in zip(image.pixels[:3], expected)), image.pixels[:3]
check_maps(base)
with tempfile.TemporaryDirectory() as tmp:
    ctx.assets_root = tmp
    for role in ("DF", "NM", "M", "S"):
        source.save_render(str(Path(tmp) / ("Test_" + role + ".png")))
    direct = build("Direct", ["Test_DF.png"])["VP Base Material"]
    for role, socket in (("DF","Diffuse"), ("NM","Normals"), ("S","SpecularMasks"), ("M","M")):
        node = direct.inputs[socket].links[0].from_node
        assert node.label == node.image.name == "Test_" + role[0].lower()
        assert Path(node.image.filepath).name == "Test_" + role + ".png"
    ctx.assets_root = ""
assert build("Hair", ["Albedo", "Strand Texture"])["VP Hair"].inputs["Hair Mask"].is_linked
assert slot.material.name.endswith("_hair")
eye = build("Eye", ["OverlayTexture", "Albedo"])["VP Base Material"]
assert not eye.inputs["MaskTexture"].is_linked and eye.inputs["Diffuse"].links[0].from_node.label == "Albedo"
assert build("Skin", ["Albedo"], vectors=[dict(Name="SkinTint", Value={"R": 1, "A": .5})])["VP Skin"].inputs["Skin Color"].is_linked
assert build("Glass", ["Albedo"], kind="Weapon")["VP Glass"].inputs[0].is_linked
old = bpy.data.materials.new("Old")
old["vp_built"] = True
build("Old", ["Albedo"])
replacement = slot.material
build("Old", ["Albedo"])
assert slot.material == replacement and replacement != old and not old.get("vp_material_layout")
slot.material.use_fake_user = True
with tempfile.TemporaryDirectory() as tmp:
    scene = str(Path(tmp) / "material.blend")
    name = slot.material.name
    bpy.ops.wm.save_as_mainfile(filepath=scene, copy=True)
    bpy.ops.wm.open_mainfile(filepath=scene)
    check_maps(bpy.data.materials["Agent_body"].node_tree.nodes["VP Base Material"])
    assert bpy.data.materials[name].node_tree.nodes["VP Base Material"].inputs["Diffuse"].is_linked
print("PASS material connections, layout, cache upgrade and file round trip")
