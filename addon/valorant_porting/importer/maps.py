"""Maps: the USD stage written by the app, cleaned up, with the materials resolved from Unreal."""
import json
import os
import time
from array import array

import bpy

from .. import materials
from ..utils import Log
from .assets import resolve_asset_path
from .options import _Context
from .part_materials import _set_colorspace
from .scene import _finalize, prepare_collection


# Materials the game uses on invisible gameplay geometry (blocking volumes, collision hulls).
HELPER_MATERIAL_HINTS = ("blockingvolume", "collision", "lightblocker", "invisiblewall", "playerclip",
                         # mask laid over the whole floor for Omen's ultimate map (MapMarkup/TargetingMeshes)
                         "omenfunland", "navmesh")
# The sky dome is an actor of the lighting level, not a level of its own: found by actor or material name
SKY_HINTS = ("skydome", "skysphere", "skybox", "m_sky_")
# Engine defaults: shipped maps only use them on hidden helpers (light blocker planes above the map)
ENGINE_PLACEHOLDER_MATERIALS = ("basicshapematerial", "worldgridmaterial", "defaultmaterial")


def _usd_import_options(filepath, parts=()):
    """usd_import arguments supported by the running Blender (4.1 lacks several of them)."""
    wanted = dict(
        filepath=filepath,
        # Unreal works in centimetres; Blender in metres
        scale=0.01,
        apply_unit_conversion_scale=False,
        import_visible_only=True,
        import_lights="NoLights" not in parts,
        import_materials="NoMaterials" not in parts,
        import_guide=False,
        import_proxy=False,
        import_render=True,
        create_collection=False,
        mtl_name_collision_mode="REFERENCE_EXISTING",
        import_usd_preview=True,
        set_material_blend=True,
    )
    available = bpy.ops.wm.usd_import.get_rna_type().properties.keys()
    return {key: value for key, value in wanted.items() if key in available}


def _is_helper_mesh(obj):
    names = [_base_name(slot.material.name).casefold() for slot in obj.material_slots if slot.material is not None]
    return bool(names) and all(name in ENGINE_PLACEHOLDER_MATERIALS
                               or any(hint in name for hint in HELPER_MATERIAL_HINTS) for name in names)


def _base_name(name):
    """Blender suffixes duplicate names with .001, .002..."""
    return name.rsplit(".", 1)[0] if name[-4:-3] == "." and name[-3:].isdigit() else name


def _upstream_image(socket):
    """Image texture node feeding `socket`, through any converter nodes."""
    stack = [link.from_node for link in socket.links]
    seen = set()
    while stack:
        node = stack.pop()
        if node in seen:
            continue
        seen.add(node)
        if node.type == "TEX_IMAGE":
            return node
        stack += [link.from_node for socket in node.inputs for link in socket.links]
    return None


def _load_map_image(ctx, relative_path, color):
    path = os.path.join(ctx.assets_root, resolve_asset_path(relative_path))
    if not os.path.exists(path):
        return None
    image = bpy.data.images.load(path, check_existing=True)
    if color:
        image.colorspace_settings.name = "sRGB"
    else:
        _set_colorspace(image)
    return image


def _apply_map_material(ctx, material, entry):
    """Swaps in the textures of the surface layer and multiplies the colour tint into the diffuse."""
    tree = material.node_tree if material.use_nodes else None
    bsdf = next((n for n in tree.nodes if n.type == "BSDF_PRINCIPLED"), None) if tree else None
    if bsdf is None:
        return False

    base_color = bsdf.inputs["Base Color"]
    diffuse_node = _upstream_image(base_color)
    targets = [(diffuse_node, entry.get("Diffuse"), True)]
    for node in tree.nodes:
        if node.type == "NORMAL_MAP":
            targets.append((_upstream_image(node.inputs["Color"]), entry.get("Normal"), False))
        elif node.type in {"SEPARATE_COLOR", "SEPRGB"}:
            targets.append((_upstream_image(node.inputs[0]), entry.get("MRA"), False))
    for node, path, color in targets:
        if node is None or not path or (node.image and _base_name(node.image.name) == os.path.basename(path)):
            continue
        image = _load_map_image(ctx, path, color)
        if image is not None:
            node.image = image

    tint = entry.get("Tint")
    if tint:
        rgba = (tint[0], tint[1], tint[2], 1.0)
        mix = _multiply_base_color(tree, base_color, diffuse_node, "VP Tint", 120)
        if mix is not None:
            mix.inputs[7].default_value = rgba
        elif not base_color.is_linked:
            base_color.default_value = rgba

    if entry.get("VertexColor") and tree.nodes.get("VP Vertex Color") is None:
        mix = _multiply_base_color(tree, base_color, diffuse_node, "VP Vertex Color", 360)
        if mix is not None:
            paint = tree.nodes.new("ShaderNodeAttribute")
            paint.attribute_type = "GEOMETRY"
            paint.attribute_name = VERTEX_PAINT
            paint.location = (mix.location.x - 220, mix.location.y - 220)
            tree.links.new(paint.outputs["Color"], mix.inputs[7])
            material["vp_vertex_color"] = True

    glow = entry.get("VertexEmissive")
    emission = bsdf.inputs["Emission Color"] if "Emission Color" in bsdf.inputs else None
    if glow and emission is not None and tree.nodes.get("VP Vertex Emissive") is None:
        # The glow only shows where the red channel of the vertex paint is painted (radianite spots)
        paint = tree.nodes.new("ShaderNodeAttribute")
        paint.attribute_type = "GEOMETRY"
        paint.attribute_name = VERTEX_PAINT
        paint.location = (bsdf.location.x - 600, bsdf.location.y - 500)
        channels = tree.nodes.new("ShaderNodeSeparateColor")
        channels.location = (bsdf.location.x - 400, bsdf.location.y - 500)
        mask = tree.nodes.new("ShaderNodeMix")
        mask.name = mask.label = "VP Vertex Emissive"
        mask.data_type = "RGBA"
        mask.location = (bsdf.location.x - 200, bsdf.location.y - 500)
        mask.inputs[6].default_value = (0.0, 0.0, 0.0, 1.0)
        mask.inputs[7].default_value = (glow[0], glow[1], glow[2], 1.0)
        # Light strokes of paint (most of the vine) stay dark: only the painted spots glow
        sharpen = tree.nodes.new("ShaderNodeMath")
        sharpen.operation = "POWER"
        sharpen.inputs[1].default_value = 4.0
        sharpen.location = (bsdf.location.x - 300, bsdf.location.y - 650)
        tree.links.new(paint.outputs["Color"], channels.inputs[0])
        tree.links.new(channels.outputs[0], sharpen.inputs[0])
        tree.links.new(sharpen.outputs[0], mask.inputs[0])
        tree.links.new(mask.outputs[2], emission)
        bsdf.inputs["Emission Strength"].default_value = 1.0
        material["vp_vertex_color"] = True

    alpha = bsdf.inputs["Alpha"]
    if entry.get("Masked") and diffuse_node is not None and not alpha.is_linked:
        # Unreal clips masked materials at the opacity mask clip value (1/3)
        clip = tree.nodes.new("ShaderNodeMath")
        clip.name = clip.label = "VP Opacity Mask"
        clip.operation = "GREATER_THAN"
        clip.inputs[1].default_value = 0.3333
        clip.location = (diffuse_node.location.x + 300, diffuse_node.location.y - 200)
        tree.links.new(diffuse_node.outputs["Alpha"], clip.inputs[0])
        tree.links.new(clip.outputs[0], alpha)
        materials.set_transparency(material, blended=False)
    return True


def _multiply_base_color(tree, base_color, diffuse_node, name, offset):
    """Mix node (multiply) inserted in front of the base colour; returns it, or None without a texture."""
    mix = tree.nodes.get(name)
    if mix is not None or diffuse_node is None or not base_color.is_linked:
        return mix
    mix = tree.nodes.new("ShaderNodeMix")
    mix.name = mix.label = name
    mix.data_type = "RGBA"
    mix.blend_type = "MULTIPLY"
    mix.inputs[0].default_value = 1.0
    mix.location = (diffuse_node.location.x + 300, diffuse_node.location.y + offset)
    # the colour sockets of a Mix node share their names with the float ones: use indices
    tree.links.new(base_color.links[0].from_socket, mix.inputs[6])
    tree.links.new(mix.outputs[2], base_color)
    return mix


# Colour attribute written by the app from the vertex paint of each placed mesh (alpha drives two-layer materials)
VERTEX_PAINT = "VP_Paint"


def _blend_layer(ctx, tree, layer, x, y):
    """Texture nodes of one layer: returns (colour, metallic, roughness, normal) output sockets or values."""
    nodes, links = tree.nodes, tree.links

    def image_node(path, color, offset):
        image = _load_map_image(ctx, path, color) if path else None
        if image is None:
            return None
        node = nodes.new("ShaderNodeTexImage")
        node.image = image
        node.location = (x, y - offset)
        return node

    color = (0.8, 0.8, 0.8, 1.0)
    diffuse = image_node(layer.get("Diffuse"), True, 0)
    if diffuse is not None:
        color = diffuse.outputs["Color"]
    tint = layer.get("Tint")
    if tint:
        mix = nodes.new("ShaderNodeMix")
        mix.data_type = "RGBA"
        mix.blend_type = "MULTIPLY"
        mix.inputs[0].default_value = 1.0
        mix.inputs[7].default_value = (tint[0], tint[1], tint[2], 1.0)
        mix.location = (x + 300, y)
        if isinstance(color, tuple):
            mix.inputs[6].default_value = color
        else:
            links.new(color, mix.inputs[6])
        color = mix.outputs[2]

    # MRA: R metallic, G roughness, B ambient occlusion. "Blend To Flat MRA" layers have none.
    metallic, roughness = 0.0, 0.8
    mra = image_node(layer.get("MRA"), False, 300)
    if mra is not None:
        split = nodes.new("ShaderNodeSeparateColor")
        split.location = (x + 300, y - 300)
        links.new(mra.outputs["Color"], split.inputs[0])
        metallic, roughness = split.outputs[0], split.outputs[1]

    normal_map = nodes.new("ShaderNodeNormalMap")
    normal_map.location = (x + 300, y - 600)
    normal = image_node(layer.get("Normal"), False, 600)
    if normal is not None:
        links.new(normal.outputs["Color"], normal_map.inputs["Color"])
    return color, metallic, roughness, normal_map.outputs["Normal"]


def _build_blend_material(ctx, material, entry):
    """BaseEnv_Blend_MAT_V4: layer A and layer B mixed by the vertex paint alpha of the placed mesh."""
    material.use_nodes = True
    tree = material.node_tree
    nodes, links = tree.nodes, tree.links
    nodes.clear()
    output = nodes.new("ShaderNodeOutputMaterial")
    output.location = (1500, 0)
    bsdf = nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (1200, 0)
    links.new(bsdf.outputs["BSDF"], output.inputs["Surface"])

    layer_a = _blend_layer(ctx, tree, entry, -900, 600)
    layer_b = _blend_layer(ctx, tree, entry["LayerB"], -900, -400)

    # Weight of layer B: the vertex alpha ("Reverse Layer Blend": its complement), sharpened like the
    # height mask of the Unreal material (a higher Mask Blend Power gives a crisper edge)
    paint = nodes.new("ShaderNodeAttribute")
    paint.attribute_type = "GEOMETRY"
    paint.attribute_name = VERTEX_PAINT
    paint.location = (-500, 1000)
    weight = paint.outputs["Alpha"]
    if entry.get("Reverse"):
        invert = nodes.new("ShaderNodeMath")
        invert.operation = "SUBTRACT"
        invert.inputs[0].default_value = 1.0
        invert.location = (-300, 1000)
        links.new(weight, invert.inputs[1])
        weight = invert.outputs[0]
    half_width = min(max(2.0 / max(entry.get("BlendPower") or 4.0, 0.01), 0.05), 0.5)
    sharpen = nodes.new("ShaderNodeMapRange")
    sharpen.clamp = True
    sharpen.inputs["From Min"].default_value = 0.5 - half_width
    sharpen.inputs["From Max"].default_value = 0.5 + half_width
    sharpen.location = (-100, 1000)
    links.new(weight, sharpen.inputs["Value"])
    weight = sharpen.outputs["Result"]

    def mix(data_type, a, b, target, y):
        node = nodes.new("ShaderNodeMix")
        node.data_type = data_type
        node.location = (800, y)
        links.new(weight, node.inputs[0])
        # inputs: 2/3 float, 4/5 vector, 6/7 colour; outputs: 0 float, 1 vector, 2 colour
        first, second, result = {"FLOAT": (2, 3, 0), "VECTOR": (4, 5, 1), "RGBA": (6, 7, 2)}[data_type]
        for socket, value in ((node.inputs[first], a), (node.inputs[second], b)):
            if isinstance(value, (float, tuple)):
                socket.default_value = value
            else:
                links.new(value, socket)
        links.new(node.outputs[result], target)

    mix("RGBA", layer_a[0], layer_b[0], bsdf.inputs["Base Color"], 400)
    mix("FLOAT", layer_a[1], layer_b[1], bsdf.inputs["Metallic"], 150)
    mix("FLOAT", layer_a[2], layer_b[2], bsdf.inputs["Roughness"], -100)
    normalize = nodes.new("ShaderNodeVectorMath")
    normalize.operation = "NORMALIZE"
    normalize.location = (1000, -400)
    links.new(normalize.outputs["Vector"], bsdf.inputs["Normal"])
    mix("VECTOR", layer_a[3], layer_b[3], normalize.inputs[0], -400)
    material["vp_blend"] = True
    return True


def _paint_key(mesh):
    """Fingerprint of the vertex paint, so meshes painted differently are not merged."""
    attribute = mesh.color_attributes.get(VERTEX_PAINT)
    if attribute is None:
        return None
    values = array("f", [0.0]) * (len(attribute.data) * 4)
    attribute.data.foreach_get("color", values)
    return hash(values.tobytes())


def _ensure_vertex_paint(objects):
    """Meshes without paint get Unreal's default (white, alpha 1): blend materials show their layer B and
    vertex-coloured ones their plain texture."""
    added = 0
    for mesh in {obj.data for obj in objects if obj.type == "MESH" and obj.data is not None}:
        if VERTEX_PAINT in mesh.color_attributes or not any(
                m is not None and (m.get("vp_blend") or m.get("vp_vertex_color")) for m in mesh.materials):
            continue
        attribute = mesh.color_attributes.new(VERTEX_PAINT, "FLOAT_COLOR", "POINT")
        opacity = mesh.attributes.get("displayOpacity")
        values = array("f", [1.0]) * (len(attribute.data) * 4)
        if opacity is not None and opacity.domain == "POINT" and opacity.data_type == "FLOAT":
            # the mesh's own vertex colours, when it has some
            alphas = array("f", [0.0]) * len(opacity.data)
            opacity.data.foreach_get("value", alphas)
            values[3::4] = alphas
        attribute.data.foreach_set("color", values)
        added += 1
    return added


def _apply_map_materials(ctx, data, objects):
    """Materials resolved by the app from the Unreal parameters (tints, surface layer of blend materials)."""
    manifest_path = data.get("MapMaterials")
    path = os.path.join(ctx.assets_root, resolve_asset_path(manifest_path)) if manifest_path else ""
    if not path or not os.path.exists(path):
        return 0
    with open(path, encoding="utf-8") as handle:
        manifest = json.load(handle)

    materials = {slot.material for obj in objects if obj.type == "MESH"
                 for slot in obj.material_slots if slot.material is not None}
    applied = 0
    for material in materials:
        entry = manifest.get(_base_name(material.name))
        if entry is None:
            continue
        try:
            if entry.get("LayerB"):
                applied += _build_blend_material(ctx, material, entry)
            else:
                applied += _apply_map_material(ctx, material, entry)
        except Exception as exc:  # one odd material must not stop the map
            Log.warning(f"Could not adjust material {material.name}: {exc}")

    # Environment textures keep a height map (or other data) in their alpha. With straight alpha Blender
    # darkens the colour wherever that alpha is low (blotchy walls, dark floors): keep the channels apart.
    # Masked and translucent materials still read the Alpha output.
    for material in materials:
        if material.node_tree is None:
            continue
        for node in material.node_tree.nodes:
            if node.type == "TEX_IMAGE" and node.image is not None and node.image.alpha_mode != "CHANNEL_PACKED":
                node.image.alpha_mode = "CHANNEL_PACKED"
    return applied


def _is_sky(obj):
    names = [obj.parent.name if obj.parent else ""]
    names += [slot.material.name for slot in obj.material_slots if slot.material is not None]
    return any(hint in name.casefold() for name in names for hint in SKY_HINTS)


def _share_mesh_data(objects):
    """USD import gives every placed copy its own mesh; point identical copies at one datablock."""
    shared = {}
    replaced = 0
    for obj in objects:
        mesh = obj.data
        if obj.type != "MESH" or mesh is None:
            continue
        base = mesh.name.rsplit(".", 1)[0] if mesh.name[-4:-3] == "." and mesh.name[-3:].isdigit() else mesh.name
        key = (base, len(mesh.vertices), len(mesh.polygons), tuple(m.name if m else "" for m in mesh.materials),
               _paint_key(mesh))
        first = shared.setdefault(key, mesh)
        if first is not mesh:
            obj.data = first
            replaced += 1
    # one batch: removing datablocks one by one remaps every ID each time (minutes on a big map)
    orphans = [m for m in bpy.data.meshes if m.users == 0]
    if orphans:
        bpy.data.batch_remove(orphans)
    return replaced


def _import_map(ctx, data, collection):
    """Generator: imports the USD stage of a whole map into `collection`."""
    map_path = data.get("MapPath") or ""
    stage = os.path.join(ctx.assets_root, resolve_asset_path(map_path))
    if not map_path or not os.path.exists(stage):
        raise FileNotFoundError(f"Map stage not found: {stage}")
    if not hasattr(bpy.ops.wm, "usd_import"):
        raise RuntimeError("This Blender build has no USD importer")

    yield 0.05, "Importing the map (this can take a minute)"
    before = set(bpy.data.objects)
    parts = data.get("MapParts") or []
    result = bpy.ops.wm.usd_import(**_usd_import_options(stage, parts))
    if "FINISHED" not in result:
        raise RuntimeError(f"USD import did not finish ({', '.join(result)})")
    imported = [obj for obj in bpy.data.objects if obj not in before]

    yield 0.8, "Cleaning up"
    # The importer fills the active collection (set by prepare_collection); anything that landed in
    # the scene root instead is moved. Instancer prototypes keep their own hidden collection.
    # (obj.users_collection scans every collection: far too slow for ~20k objects.)
    scene_root = bpy.context.scene.collection
    fresh = set(imported)
    for obj in [obj for obj in scene_root.objects if obj in fresh]:
        if obj.name not in collection.objects:
            collection.objects.link(obj)
        scene_root.objects.unlink(obj)

    # Background scenery is opt-in: without it the sky dome goes too (its level holds the lights).
    keep_sky = "Background" in (data.get("MapParts") or [])
    helpers = [obj for obj in imported if obj.type == "MESH" and _is_helper_mesh(obj)]
    skies = [obj for obj in imported if obj.type == "MESH" and _is_sky(obj)]
    removed = set([] if "KeepHelpers" in parts else helpers)
    if not keep_sky:
        removed.update(skies)
    if "NoLights" in parts:
        removed.update(obj for obj in imported if obj.type == "LIGHT")
    if "NoFoliage" in parts:
        removed.update(obj for obj in imported if any(token in obj.name.casefold()
                       for token in ("foliage", "grass_", "bush_", "tree_", "plant_")))
    # Filtered before removing: Blender 5 changes the hash of a removed object, so it would no longer match.
    imported = [obj for obj in imported if obj not in removed]
    kept_skies = [obj for obj in skies if obj not in removed]
    if removed:
        bpy.data.batch_remove(removed)

    # The sky dome is a closed mesh around the whole level: left as is, it shadows the sun.
    for obj in kept_skies:
        if hasattr(obj, "visible_shadow"):
            obj.visible_shadow = False
        elif hasattr(obj, "cycles_visibility"):
            obj.cycles_visibility.shadow = False

    yield 0.85, "Fixing materials"
    adjusted = 0 if "NoMaterials" in parts else _apply_map_materials(ctx, data, imported)

    yield 0.9, "Sharing duplicate meshes"
    shared = _share_mesh_data(imported)
    _ensure_vertex_paint(imported)

    ctx.result.meshes = sum(1 for obj in imported if obj.type in {"MESH", "POINTCLOUD"})
    ctx.result.materials_built = len({slot.material for obj in imported if obj.type == "MESH"
                                      for slot in obj.material_slots if slot.material is not None})
    Log.information(f"Map: removed {len(helpers)} collision helper(s){'' if keep_sky else f' and {len(skies)} sky mesh(es)'}, "
                    f"adjusted {adjusted} material(s), shared {shared} duplicate mesh(es)")
    return [obj for obj in imported if obj.parent is None]


def _run_map_import(payload, opts, result, started):
    ctx = _Context(payload, opts, result)
    data = payload.get("Data") or {}
    roots = []
    try:
        collection = prepare_collection(result.name, opts.collection_mode)
        result.collection = collection.name
        roots = yield from _import_map(ctx, data, collection)
    except Exception as exc:
        result.errors.append(str(exc))
        Log.error(f"Map import failed: {exc}")
        result.seconds = time.time() - started
        return result

    yield 0.97, "Finishing"
    try:
        _finalize(ctx, collection, roots[:1])
    except Exception as exc:
        result.warnings.append(f"Post-import step failed: {exc}")

    result.seconds = time.time() - started
    Log.information(f"Imported {result.name}: {result.summary()}")
    return result
