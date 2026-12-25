"""Blender -b --factory-startup --python-exit-code 1 -P tests/blender/material_compat_smoke.py [-- installed-addon-parent]"""
from pathlib import Path
from types import SimpleNamespace
import sys
import tempfile

import bpy

root = Path(sys.argv[-1]) if "--" in sys.argv else Path(__file__).resolve().parents[2] / "addon"
sys.path.insert(0, str(root))
from valorant_porting import importer, materials


def build(name, textures, kind="Character", **params):
    data = dict(MaterialName=name, Textures=[dict(Name=k, Value=v) for k, v in textures], **params)
    slot = SimpleNamespace(material=None)
    importer.import_material(ctx, slot, data, kind)
    mat = slot.material
    assert materials._valid_tree(mat.node_tree, set())
    assert materials.decal_surface(data) or all("decal" not in n.label.lower() and "overlay" not in n.label.lower()
                                                for n in mat.node_tree.nodes)
    if kind == "Prop":
        return next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    assert materials.valid_material(mat)
    return mat.node_tree.nodes["VP Base Material"]


def check_principled(base):
    assert base.node_tree.name.startswith("VP_Shader")
    shader = next(n for n in base.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    for name in ("Base Color", "Normal", "Specular IOR Level", "Roughness", "Metallic",
                 "Emission Color", "Emission Strength", "Alpha", "Subsurface Weight"):
        assert shader.inputs[name].is_linked, name
    assert shader.outputs["BSDF"].is_linked


def render_swatches(samples, filename):
    # A valid link alone doesn't prove that a downstream mix keeps the base color.
    previous = bpy.context.window.scene
    scene = bpy.data.scenes.new("VP material test")
    bpy.context.window.scene = scene
    scene.world = bpy.data.worlds.new("VP test world")
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 2
    scene.cycles.use_denoising = False
    scene.world.use_nodes = True
    scene.world.node_tree.nodes.get("Background").inputs["Color"].default_value = (1., 1., 1., 1.)
    bpy.ops.object.camera_add(location=(0, 0, 5))
    scene.camera = bpy.context.object
    scene.camera.data.type = "ORTHO"
    scene.camera.data.ortho_scale = 6
    for i, mat in enumerate(samples):
        bpy.ops.mesh.primitive_plane_add(location=(2 * i - 2, 0, 0))
        bpy.context.object.data.materials.append(mat)
    scene.render.resolution_x = 48
    scene.render.resolution_y = 16
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.filepath = str(filename)
    bpy.ops.render.render(write_still=True)
    bpy.context.window.scene = previous
    result = bpy.data.images.load(str(filename))
    for i, mat in enumerate(samples):
        offset = (48 * 8 + 16 * i + 8) * 4
        r, g, b = result.pixels[offset:offset + 3]
        assert b > .15 and b > r, (mat.name, r, g, b)
    print("PASS rendered diffuse swatches", [mat.name for mat in samples])


print("Testing", bpy.app.version, materials.__file__)
ctx = importer._Context({}, importer.options_from_scene(None), importer.ImportResult("Test", "Character"))
with tempfile.TemporaryDirectory() as tmp:
    ctx.assets_root = tmp
    def texture(name, rgb):
        image = bpy.data.images.new(name, width=4, height=4, alpha=True)
        image.pixels[:] = [*rgb, 1.] * 16
        image.filepath_raw = str(Path(tmp) / (name + ".png"))
        image.file_format = "PNG"
        image.save()
        bpy.data.images.remove(image)

    texture("Blank_D", (0., 0., 0.))
    texture("Blue_BC", (.2, .3, .8))
    texture("Other_D", (.6, .3, .2))
    texture("T_Decal_D", (.1, .1, .1))
    texture("P_ORM", (.2, .4, .6))
    overlays = [(k, "Other_D") for k in ("Decal", "DecalColor", "Decal_D", "Decal_Color",
                                         "DecalColorTexture", "OverlayTexture", "SecondaryDiffuse")]
    candidates = overlays + [("Diffuse", "T_Decal_D"), ("TextureA", "Other_D"),
                             ("Diffuse", "Missing"), ("Diffuse", "Blank_D"), ("Base Color", "Blue_BC")]
    black = [dict(Name="BaseColor", Value=dict(R=0., G=0., B=0., A=1.))]
    samples = []
    for kind in ("Character", "Weapon", "Prop"):
        base = build(kind, candidates, kind, Vectors=black)
        samples.append(next(m for m in bpy.data.materials if m.node_tree == base.id_data))
        color = base.inputs["Base Color" if kind == "Prop" else "Diffuse"]
        tex = color.links[0].from_node
        assert tex.type == "TEX_IMAGE" and tex.image.filepath.endswith("Blue_BC.png"), kind
        assert tex.image.pixels[2] > .1
    assert not build("Empty", overlays + [("Diffuse", "Blank_D")]).inputs["Diffuse"].is_linked
    for suffix in ("D", "DF", "BC"):
        assert materials._texture_slot("texturea", f"/Game/T_{suffix}.T_{suffix}") == "Diffuse"
    assert materials._texture_slot("texturea", "/Game/T_Tag__DF_2.T_Tag__DF_2") == "Diffuse"
    # a sticker section with a decal material uses its own decal maps
    assert build("Cyberpunk_Decals_MI", [("Albedo", "T_Decal_D")]).inputs["Diffuse"].is_linked
    assert build("Rogue_Decals_MI", [("Decal Texture", "T_Decal_D")]).inputs["Diffuse"].is_linked
    assert materials._texture_slot("decalnm", "/Game/T_Decal_NM.T_Decal_NM", True) == "Normals"
    assert materials._texture_slot("decaltexture", "/Game/809_Decals.809_Decals", True) == "Diffuse"
    print("PASS decal, black, missing, secondary, tint and suffix selection")
    masked = [("Diffuse", "Blue_BC"), ("Opacity", "Other_D")]
    eyes = build("TP_Core_Eye_Inst", masked)
    assert bpy.data.materials["TP_Core_eyes"].node_tree == eyes.id_data
    if bpy.app.version >= (5, 0, 0):
        assert eyes.inputs[23].name == "Alpha"
    assert eyes.inputs["Alpha"].default_value == 0 and not eyes.inputs["Alpha"].is_linked
    eyes.inputs["Alpha"].default_value = 1
    assert build("TP_Core_Eye_Inst", masked).inputs["Alpha"].default_value == 0
    for name in ("TP_Core_Eyebrows", "TP_Core_Eyelashes", "TP_Core_Face", "TP_Core_Body"):
        assert build(name, masked).inputs["Alpha"].is_linked, name
    assert build("Other_eyes", masked, "Weapon").inputs["Alpha"].is_linked
    print("PASS eyes-only Alpha override on import and reuse")
    for suffix in ("DF", "NM", "M", "S"):
        texture("Slot_" + suffix, (.2, .4, .8))
    direct = build("DirectMaps", [("Diffuse", "Slot_DF")])
    direct_nodes = {n.label: n for n in direct.id_data.nodes if n.type == "TEX_IMAGE"}
    for role, suffix in (("d", "DF"), ("n", "NM"), ("m", "M"), ("s", "S")):
        node = direct_nodes["Slot_" + role]
        assert node.image.name == node.name == node.label
        assert Path(node.image.filepath).name == "Slot_" + suffix + ".png"
        node.image = node.image.copy()
        materials.name_texture(node)
        assert node.image.name == node.label == "Slot_001_" + role
        assert Path(node.image.filepath).name == "Slot_" + suffix + ".png"
    print("PASS texture names and original file paths")
    texture("Gradient_LUT", (.9, .2, .6))
    gradient = build("GradientChroma", [("Albedo", "Other_D"), ("Chroma Gradiant", "Gradient_LUT")],
                     Scalars=[dict(Name="Chroma_Variant", Value=2.)])
    lut = gradient.inputs["Diffuse"].links[0].from_node
    assert lut.type == "TEX_IMAGE" and lut.label == "Chroma Gradient" and lut.extension == "EXTEND", lut.name
    assert abs(lut.inputs[0].links[0].from_node.inputs[1].default_value - (1 - 2.5 / 4)) < 1e-6
    rgb = lambda r, g, b: dict(R=r, G=g, B=b, A=1.)
    masked = build("MaskChroma", [("Albedo", "Other_D")], Vectors=[
        dict(Name="Base Color", Value=rgb(.1, .1, .1)), dict(Name="Red Color", Value=rgb(1., 0., 0.)),
        dict(Name="Green Color", Value=rgb(0., 1., 0.)), dict(Name="Blue Color", Value=rgb(0., 0., 1.))])
    chain = masked.inputs["Diffuse"].links[0].from_node
    assert chain.type == "MIX" and chain.inputs[6].links[0].from_node.type == "MIX", chain.type
    assert tuple(chain.inputs[7].default_value)[:3] == (0., 0., 1.)
    assert not build("PlainChroma", [("Albedo", "Other_D")],
                     Scalars=[dict(Name="Chroma_Variant", Value=1.)]).inputs["Diffuse"].links[0].from_node.type == "MIX"
    print("PASS chroma gradient and RGB mask recolors")
    render_swatches(samples, Path(tmp) / "result.png")

    packed = build("Packed", [("Diffuse", "Blue_BC"), ("ORM", "P_ORM")])
    assert {"P_m", "P_s"} <= {n.image.name for n in packed.id_data.nodes if n.type == "TEX_IMAGE"}
    if bpy.app.version < (5, 0, 0):
        check_principled(packed)
        assert "VP Material Build" not in bpy.data.node_groups
        for name in ("Ambient Occlusion", "Roughness", "Metallic"):
            assert packed.inputs[name].is_linked
    else:
        assert packed.node_tree.name == "VP Base Material"
    textures = [("Diffuse", "Blue_BC")]
    for i, role in enumerate(("Normal", "Specular", "Metallic", "Roughness", "AO", "Emission", "Opacity", "Subsurface")):
        texture(f"Map{i}", (.5, .5, 1.))
        textures.append((role, f"Map{i}"))
    base = build("AllMaps", textures, Scalars=[dict(Name="EmissiveIntensity", Value=2.)])
    check_principled(base)
    for slot in materials.principled.CHANNELS:
        if slot not in ("Normal Strength", "Emission Strength"):
            assert base.inputs[slot].is_linked, slot
    assert base.inputs["Emission Strength"].default_value == 2.
    print("PASS packed ORM and independent Principled channels")
    if bpy.app.version >= (5, 0, 0):
        # Damage only the factory-session test copy.
        tree = bpy.data.node_groups["VP Base Material"]
        tree.interface.remove(tree.interface.items_tree["Normals"])
        check_principled(build("BrokenTemplate", [("Albedo", "Blue_BC")]))
        print("PASS incomplete 5.x template falls back to VP_Shader")
    print("PASS material compatibility", bpy.app.version)
