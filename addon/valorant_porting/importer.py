"""Import pipeline: meshes, textures, materials and attachments.

`run_import` is a generator. It yields (fraction, text) between steps so the
main-thread timer can let Blender redraw (progress bar) while a big asset loads.
"""
import json
import importlib.util
import os
import re
import sys
import time
from array import array
from math import isfinite, radians
from pathlib import Path
from types import SimpleNamespace

import bpy
from mathutils import Matrix

from .io_import_scene_unreal_psa_psk_400 import pskimport, psaimport
from .utils import Log
from .spray_geometry import spray_plane_vertices
from . import materials

MATERIAL_LAYOUT = 8

DEFAULT_OPTIONS = dict(
    reorient_mode="AUTO",
    collection_mode="REUSE",
    import_textures=True,
    build_materials=True,
    rebuild_materials=False,
    bone_display="KEEP",
    bones_in_front=False,
    select_imported=True,
)


def options_from_scene(scene):
    values = dict(DEFAULT_OPTIONS)
    settings = getattr(scene, "valorant_porting", None) if scene else None
    if settings is not None:
        for key in values:
            values[key] = getattr(settings, key, values[key])
    return SimpleNamespace(**values)


class ImportResult:
    def __init__(self, name, asset_type):
        self.name = name
        self.asset_type = asset_type
        self.collection = ""
        self.meshes = 0
        self.motion = None
        self.materials_built = 0
        self.materials_reused = 0
        self.textures_loaded = 0
        self.missing_textures = []
        self.warnings = []
        self.errors = []
        self.seconds = 0.0

    @property
    def status(self):
        if self.meshes == 0 and not self.motion:
            return "ERROR" if self.errors else "WARN"
        if self.errors or self.warnings or self.missing_textures:
            return "WARN"
        return "OK"

    def summary(self):
        if self.motion:
            return self.motion
        parts = [f"{self.meshes} mesh(es)", f"{self.materials_built} material(s)"]
        if self.materials_reused:
            parts.append(f"{self.materials_reused} reused")
        if self.missing_textures:
            parts.append(f"{len(self.missing_textures)} missing texture(s)")
        if self.errors:
            parts.append(f"{len(self.errors)} error(s)")
        return ", ".join(parts) + f" in {self.seconds:.1f}s"


# --------------------------------------------------------------------- paths
def _relative_asset(path):
    # Paths come from a network message: never let one leave AssetsRoot.
    path = path.replace("\\", "/").lstrip("/")
    if ":" in path.split("/", 1)[0] or ".." in path.split("/"):
        raise ValueError(f"Asset path must stay inside AssetsRoot: {path}")
    return path


def resolve_asset_path(path):
    path = _relative_asset(path)
    # Unreal's "/Game/" and "/Engine/" are virtual mount points; on disk these assets
    # live under "ShooterGame/Content/" and "Engine/Content/".
    if path.startswith("Game/"):
        path = "ShooterGame/Content/" + path[len("Game/"):]
    elif path.startswith("Engine/") and not path.startswith("Engine/Content/"):
        path = "Engine/Content/" + path[len("Engine/"):]
    return path


# -------------------------------------------------------------------- shaders
def ensure_shaders():
    materials.ensure_groups()


# --------------------------------------------------------------------- meshes
def import_mesh(ctx, path):
    path = resolve_asset_path(path)
    base_path = os.path.join(ctx.assets_root, path.split(".")[0])

    # Recent CUE4Parse writes the highest LOD without suffix; older app builds used "_LOD0".
    candidates = [base_path, base_path + "_LOD0"]
    if not base_path.endswith("_Skelmesh"):
        candidates += [base_path + "_Skelmesh", base_path + "_Skelmesh_LOD0"]

    for mesh_path in candidates:
        # .pskx is also used for skeletal meshes with more than 65536 vertices
        for extension in (".psk", ".pskx"):
            if os.path.exists(mesh_path + extension):
                pskimport(mesh_path + extension, bReorientBones=ctx.reorient, fBoneScale=ctx.bone_scale,
                          bScaleDown=True, bToSRGB=False)
                return bpy.context.active_object

    ctx.result.warnings.append(f"Mesh not found: {path}")
    Log.warning(f"Mesh not found: {path} (looked under {ctx.assets_root})")
    return None


def import_texture(ctx, path):
    if path.lower().endswith((".png", ".hdr")):
        path = path[:-4]
    if "." in path:
        base, name = path.rsplit(".", 1)
    else:
        base, name = path, os.path.basename(path)

    for image_name in (name, name + ".png", name + ".hdr"):
        if (existing := bpy.data.images.get(image_name)) is not None:
            return existing

    raw_path = _relative_asset(base)
    translated_path = resolve_asset_path(base)

    for candidate in (translated_path, raw_path):
        for extension in (".png", ".hdr"):
            texture_path = os.path.join(ctx.assets_root, candidate + extension)
            if os.path.exists(texture_path):
                ctx.result.textures_loaded += 1
                return bpy.data.images.load(texture_path, check_existing=True)

    if name not in ctx.result.missing_textures:
        ctx.result.missing_textures.append(name)
    Log.warning(f"Texture not found: {name}")
    return None


# ------------------------------------------------------------------ materials


def _set_colorspace(image):
    for name in ("Linear Rec.709", "Non-Color"):
        try:
            image.colorspace_settings.name = name
            return
        except TypeError:
            continue


def _use_blended_surface(material):
    materials.set_transparency(material, blended=True)


def _apply_eye_alpha(material):
    # Use the final character slot suffix, not a substring like "eye" in eyebrows.
    if not re.search(r"_eyes(?:\.\d+)?$", material.name, re.IGNORECASE):
        return
    tree = material.node_tree
    base = tree.nodes.get("VP Base Material")
    # Alpha is input 23 on the bundled group, but has a different index on VP_Shader.
    alpha = base.inputs.get("Alpha") if base else None
    if alpha is None:
        return
    # An incoming opacity map would override the socket's default value.
    for link in list(alpha.links):
        tree.links.remove(link)
    alpha.default_value = 0.0
    _use_blended_surface(material)


def _hidden_at_rest(material_data):
    """Weapon skins hide parts, such as stickers in a chroma, with an empty transparent material.
    Effect shells that only appear when the weapon is equipped (an effect material whose _Appear
    is 0 and that has no color map) would otherwise cover the whole model."""
    parent = (material_data.get("ParentName") or "").casefold()
    textures = material_data.get("Textures") or []
    if "cheap_transparent" in parent and not textures:
        return True
    name = parent + (material_data.get("MaterialName") or "").casefold()
    return ("vfx" in name
            and any(s.get("Name", "").strip("_").casefold() == "appear" and s.get("Value") == 0
                    for s in material_data.get("Scalars") or [])
            and not any(w in (t.get("Name") or "").casefold() for t in textures for w in ("albedo", "diffuse")))


def _apply_hidden(material, material_data):
    if not _hidden_at_rest(material_data):
        return
    tree = material.node_tree
    shader = tree.nodes.get("VP Base Material") or next((n for n in tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
    alpha = shader.inputs.get("Alpha") if shader else None
    if alpha is None:
        return
    for link in list(alpha.links):
        tree.links.remove(link)
    alpha.default_value = 0.0
    _use_blended_surface(material)


def import_material(ctx, target_slot, material_data, mat_type):
    if mat_type == "Prop":
        from . import prop_material
        return prop_material.build(ctx, target_slot, material_data, resolve_asset_path)
    material_name = material_data.get("MaterialName")
    if not material_name:
        return

    existing = bpy.data.materials.get(material_name)
    # Blender 5.0+ always reports use_nodes=True and pre-fills new materials, so we
    # keep our own marker to know a material was fully built by this addon.
    def matches(mat):
        return (mat.get("vp_built") and mat.get("vp_source_material") == material_name
                and mat.get("vp_material_layout") == MATERIAL_LAYOUT
                and materials.valid_material(mat))

    # Do not reuse previous shader layouts, including legacy materials in saved scenes.
    if existing is None or not matches(existing):
        existing = next((m for m in bpy.data.materials if matches(m)), None)
    reusable = existing is not None
    if reusable and not ctx.opts.rebuild_materials:
        if mat_type == "Character":
            _apply_eye_alpha(existing)
        target_slot.material = existing
        ctx.result.materials_reused += 1
        return

    target_material = target_slot.material
    if existing is not None and ctx.opts.rebuild_materials:
        target_material = existing
        target_slot.material = existing
    elif target_material is None or (target_material.get("vp_built") and not reusable):
        target_material = bpy.data.materials.new(material_name)
        target_slot.material = target_material
    elif target_material.name.casefold() != material_name.casefold():
        target_material = target_material.copy()
        target_material.name = material_name
        target_slot.material = target_material

    target_material.use_nodes = True
    nodes = target_material.node_tree.nodes
    links = target_material.node_tree.links
    nodes.clear()
    links.clear()

    parent_name = material_data.get("ParentName") or material_name
    if "eye" in parent_name.casefold() or "eye" in material_name.casefold():
        _use_blended_surface(target_material)

    def load_image(path):
        return import_texture(ctx, path) if ctx.opts.import_textures else None

    material_data = _with_sibling_maps(ctx, material_data)
    materials.build_material(target_material, material_data, load_image)
    _apply_hidden(target_material, material_data)
    if mat_type == "Character":
        materials.name_character_material(target_material, material_data)
        _apply_eye_alpha(target_material)
    target_material["vp_built"] = True
    target_material["vp_material_layout"] = MATERIAL_LAYOUT
    target_material["vp_source_material"] = material_name
    ctx.result.materials_built += 1


# ----------------------------------------------------------------- collections
def _remove_collection_contents(collection):
    for obj in list(collection.all_objects):
        data = obj.data
        bpy.data.objects.remove(obj, do_unlink=True)
        if data is not None and data.users == 0:
            for block in (bpy.data.meshes, bpy.data.armatures):
                if data.name in block and block[data.name] is data:
                    block.remove(data)


def _find_layer_collection(layer, name):
    if layer.name == name:
        return layer
    for child in layer.children:
        found = _find_layer_collection(child, name)
        if found is not None:
            return found
    return None


def prepare_collection(name, mode):
    scene_collection = bpy.context.scene.collection
    existing = bpy.data.collections.get(name)

    if existing is not None and mode == "REPLACE":
        _remove_collection_contents(existing)
        bpy.data.collections.remove(existing)
        existing = None

    if existing is not None and mode == "REUSE":
        collection = existing
        if collection.users == 0:  # orphaned collection, bring it back into the scene
            scene_collection.children.link(collection)
    else:
        collection = bpy.data.collections.new(name)  # Blender adds .001 on clashes
        scene_collection.children.link(collection)

    layer_collection = _find_layer_collection(bpy.context.view_layer.layer_collection, collection.name)
    if layer_collection is not None:
        bpy.context.view_layer.active_layer_collection = layer_collection
    return collection


def _constrain(child, parent, bone, loc, rot):
    if parent is None:
        return
    constraint = child.constraints.new("CHILD_OF")
    constraint.target = parent
    if bone is not None:
        constraint.subtarget = bone
    child.rotation_mode = "XYZ"
    constraint.inverse_matrix = Matrix()
    if loc is not None:
        child.location = (0.01 * loc["X"], 0.01 * loc["Y"], 0.01 * loc["Z"])
    if rot is not None:
        child.rotation_euler = (rot["Pitch"], rot["Yaw"], rot["Roll"])


# --------------------------------------------------------------------- driver
def _with_sibling_maps(ctx, data):
    textures = list(data.get("Textures") or [])
    if not ctx.opts.import_textures or not ctx.assets_root:
        return data
    slots = {}
    for item in materials.ordered_textures(textures):
        path = item.get("Value") or ""
        role = materials._texture_slot(materials._key(item.get("Name") or ""), path, materials.decal_surface(data))
        slots.setdefault(role, path)
    diffuse = Path(slots.get("Diffuse", ""))
    stem, _, suffix = diffuse.stem.rpartition("_")
    if not stem or suffix.lower() not in ("d", "df", "bc"):
        return data
    for role, endings in (("Normals", ("N", "NM")), ("M", ("M",)), ("SpecularMasks", ("S", "MRAE", "MRA", "MRS", "ORM"))):
        if role in slots:
            continue
        for ending in endings:
            path = diffuse.with_name(stem + "_" + ending).as_posix()
            if any((Path(ctx.assets_root) / (candidate + ".png")).is_file()
                   for candidate in (resolve_asset_path(path), _relative_asset(path))):
                textures.append(dict(Name=ending, Value=path))
                break
    return dict(data, Textures=textures)


def _import_part(ctx, part, mat_type):
    """Generator: imports one mesh part and builds its materials."""
    imported = import_mesh(ctx, part.get("MeshPath"))
    if imported is None:
        return None

    mesh = imported.children[0] if imported.type == "ARMATURE" and imported.children else imported
    if mat_type == "Prop":
        imported.location = (0.0, 0.0, 0.0)
    bpy.context.view_layer.objects.active = mesh
    ctx.result.meshes += 1

    if ctx.opts.build_materials:
        for key in ("Materials", "OverrideMaterials", "StyleMaterials"):
            for material in part.get(key) or []:
                index = material.get("SlotIndex")
                label = material.get("MaterialName") or "material"
                yield ctx.step(f"Material {label}")
                if index is None or index >= len(mesh.material_slots):
                    continue
                try:
                    import_material(ctx, mesh.material_slots[index], material, mat_type)
                except Exception as exc:
                    ctx.result.errors.append(f"{label}: {exc}")
                    Log.error(f"Material '{label}' failed: {exc}")

        # The first character slot is often the diffuse-only eye overlay.
        def surface_score(slot):
            tree = getattr(slot.material, "node_tree", None)
            base = tree and tree.nodes.get("VP Base Material")
            if not base:
                return (0, False)
            return (sum(s.is_linked for s in base.inputs if s.name in
                        ("Diffuse", "Normals", "SpecularMasks", "M", "Roughness", "Metallic")),
                    "hair" not in slot.material.name.casefold())

        if mesh.material_slots:
            mesh.active_material_index = max(range(len(mesh.material_slots)),
                                             key=lambda i: surface_score(mesh.material_slots[i]))
    return {"Attachments": part.get("Attatchments") or [], "Parent": imported, "Mesh": mesh, "Name": part.get("MeshName")}


def _is_tasty_rig(value):
    return value == 1 or (isinstance(value, str) and value.casefold() == "tasty")


def _bone_scale(settings, asset_type):
    # The Tasty rig derives its controls from the original bone tails, so it keeps them.
    if asset_type == "Character" and _is_tasty_rig(settings.get("RigType", 0)):
        return 1.0
    try:
        percent = float(settings.get("BoneSize", 100))
    except (TypeError, ValueError):
        return 1.0
    return min(max(percent, 10.0), 500.0) / 100.0 if isfinite(percent) else 1.0


def _apply_tasty_rig(armature):
    module_name = f"{__package__}.valorant_rig"
    addon_dir = Path(__file__).resolve().parent
    candidates = (addon_dir / "valorant_rig", addon_dir.parent / "valorant_rig")
    rig_dir = next((path for path in candidates if (path / "__init__.py").is_file()), None)
    if rig_dir is None:
        raise FileNotFoundError("The bundled Tasty rig files are missing.")

    # Blender keeps the nested package alive across extension reloads.
    # Refresh both the adapter and its builder when either file changes.
    revision = tuple((p, p.stat().st_mtime_ns) for p in sorted(rig_dir.glob("*.py")))
    module = sys.modules.get(module_name)
    if getattr(module, "_loaded_revision", None) != revision:
        for key in tuple(sys.modules):
            if key.startswith(module_name + "."):
                sys.modules.pop(key)
        spec = importlib.util.spec_from_file_location(
            module_name,
            rig_dir / "__init__.py",
            submodule_search_locations=[str(rig_dir)])
        if spec is None or spec.loader is None:
            raise ImportError(f"Could not load the Tasty rig from {rig_dir}.")
        module = importlib.util.module_from_spec(spec)
        sys.modules[module_name] = module
        try:
            spec.loader.exec_module(module)
            module._loaded_revision = revision
        except Exception:
            sys.modules.pop(module_name, None)
            raise

    module.apply_rig(armature)


def _finalize(ctx, collection, roots):
    opts = ctx.opts

    if opts.bone_display != "KEEP" or opts.bones_in_front:
        for obj in collection.all_objects:
            if obj.type != "ARMATURE":
                continue
            if opts.bone_display != "KEEP":
                obj.data.display_type = opts.bone_display
            if opts.bones_in_front:
                obj.show_in_front = True

    if opts.select_imported and roots:
        for obj in bpy.context.view_layer.objects:
            obj.select_set(False)
        for obj in collection.all_objects:
            try:
                obj.select_set(True)
            except RuntimeError:
                pass  # object not in this view layer
        bpy.context.view_layer.objects.active = roots[0]


def _load_spray_image(ctx, data):
    relative_path = resolve_asset_path(data.get("SprayPath") or "")
    if not ctx.assets_root or not relative_path:
        raise ValueError("Spray import requires AssetsRoot and SprayPath.")

    assets_root = os.path.abspath(ctx.assets_root)
    image_path = os.path.abspath(os.path.join(assets_root, relative_path))
    if os.path.normcase(os.path.commonpath((assets_root, image_path))) != os.path.normcase(assets_root):
        raise ValueError("SprayPath must point inside AssetsRoot.")
    if not os.path.isfile(image_path):
        raise FileNotFoundError(f"Spray PNG not found: {image_path}")

    image = bpy.data.images.load(image_path, check_existing=True)
    width, height = image.size
    if width <= 0 or height <= 0:
        raise ValueError(f"Spray PNG has invalid dimensions: {image_path}")
    return relative_path, image


def _create_spray_plane(data, relative_path, image, collection):
    name = data.get("Name") or "Spray"
    mesh = bpy.data.meshes.new(f"{name} Plane")
    width, height = image.size
    mesh.from_pydata(spray_plane_vertices(width, height), [], [(0, 1, 2, 3)])
    mesh.update()
    uv_layer = mesh.uv_layers.new(name="UVMap")
    uv_coords = ((0, 0), (1, 0), (1, 1), (0, 1))
    for loop in mesh.loops:
        uv_layer.data[loop.index].uv = uv_coords[loop.vertex_index]

    material = bpy.data.materials.new(f"{name} Spray")
    material.use_nodes = True
    nodes = material.node_tree.nodes
    nodes.clear()
    output = nodes.new("ShaderNodeOutputMaterial")
    shader = nodes.new("ShaderNodeBsdfPrincipled")
    texture = nodes.new("ShaderNodeTexImage")
    texture.image = image
    texture.location = (-400, 0)
    shader.location = (-100, 0)
    output.location = (200, 0)
    material.node_tree.links.new(texture.outputs["Color"], shader.inputs["Base Color"])
    material.node_tree.links.new(texture.outputs["Alpha"], shader.inputs["Alpha"])
    material.node_tree.links.new(shader.outputs["BSDF"], output.inputs["Surface"])
    _use_blended_surface(material)
    material["vp_spray"] = True

    mesh.materials.append(material)
    obj = bpy.data.objects.new(f"{name} Spray", mesh)
    collection.objects.link(obj)
    obj["vp_spray_texture"] = relative_path
    return obj


def _run_spray_import(payload, opts, result, started):
    data = payload.get("Data") or {}
    name = data.get("Name") or "Spray"
    ctx = _Context(payload, opts, result)
    yield 0.1, "Loading spray PNG"

    try:
        relative_path, image = _load_spray_image(ctx, data)
        collection = prepare_collection(name, opts.collection_mode)
        result.collection = collection.name
        obj = _create_spray_plane(data, relative_path, image, collection)
        result.meshes = 1
        result.materials_built = 1
        _finalize(ctx, collection, [obj])
    except Exception as exc:
        result.errors.append(str(exc))
        Log.error(f"Spray import failed: {exc}")

    result.seconds = time.time() - started
    Log.information(f"Imported {name}: {result.summary()}")
    yield 0.99, "Finished spray import"
    return result


# ----------------------------------------------------------------------- maps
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
    if removed:
        bpy.data.batch_remove(removed)
    removed_set = set(removed)
    imported = [obj for obj in imported if obj not in removed_set]

    # The sky dome is a closed mesh around the whole level: left as is, it shadows the sun.
    for obj in [obj for obj in skies if obj not in removed_set]:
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


class _Context:
    def __init__(self, payload, opts, result):
        self.assets_root = payload.get("AssetsRoot") or ""
        settings = payload.get("Settings") or {}
        mode = opts.reorient_mode
        self.reorient = bool(settings.get("ReorientBones")) if mode == "AUTO" else mode == "ON"
        self.payload_settings = settings
        self.bone_scale = _bone_scale(settings, (payload.get("Data") or {}).get("Type"))
        self.opts = opts
        self.result = result
        self.total = 1
        self.done = 0

    def step(self, text):
        self.done += 1
        return min(self.done / max(self.total, 1), 0.99), text


def _linked_images(collection):
    for obj in collection.all_objects:
        for slot in obj.material_slots:
            tree = getattr(slot.material, "node_tree", None)
            if tree:
                for node in tree.nodes:
                    if node.type == "TEX_IMAGE" and node.image:
                        yield node


# Keep watches in memory only. Opening a .blend file cannot enable a watch.
_watches = {}


def _watch_images(collection, root):
    root = os.path.realpath(root)
    for node in _linked_images(collection):
        image = node.image.get("vp_source", node.image)
        if image.source != "FILE" or image.packed_file or image.is_dirty:
            continue
        path = os.path.realpath(bpy.path.abspath(image.filepath))
        try:
            if os.path.commonpath((root, path)) == root:
                _watches[image.as_pointer()] = (image, path, os.stat(path).st_mtime_ns)
        except (OSError, ValueError):
            continue


def refresh_links():
    for key, (image, path, modified) in list(_watches.items()):
        try:
            if (not image.users or image.packed_file or image.is_dirty or
                    os.path.realpath(bpy.path.abspath(image.filepath)) != path):
                del _watches[key]
                continue
            current = os.stat(path).st_mtime_ns
            if current != modified:
                image.reload()
                materials.refresh_packed(image)
                _watches[key] = (image, path, current)
        except (RuntimeError, ReferenceError, OSError):
            del _watches[key]
    return 3.0


def run_import(payload, opts):
    data = payload.get("Data") or {}
    if data.get("Type") == "Animation":
        from . import animation
        result = ImportResult(data.get("Name", "Animation"), "Animation")
        try:
            yield from animation.apply(payload, result)
        except Exception as exc:
            result.errors.append(str(exc))
            Log.error(f"Animation import failed: {exc}")
        return result
    settings = payload.get("Settings") or {}
    key = settings.get("LinkKey")
    if key and settings.get("RefreshLinked"):
        target = next((c for c in bpy.context.scene.collection.children_recursive
                       if c.get("vp_link") == key), None)
        if target:
            result = ImportResult(target.name, payload["Data"].get("Type"))
            result.collection = target.name
            _watch_images(target, payload.get("AssetsRoot") or "")
            sources = (n.image.get("vp_source", n.image) for n in _linked_images(target))
            images = {image for image in sources if image.as_pointer() in _watches}
            yield 0.5, "Refreshing linked textures"
            for image in images:
                if image.source == "FILE" and not image.packed_file and not image.is_dirty:
                    image.reload()
                    materials.refresh_packed(image)
            result.meshes = sum(o.type == "MESH" for o in target.all_objects)
            if not images:
                result.errors.append("No linked textures found")
            return result
        opts.collection_mode = "UNIQUE"

    if settings.get("DraftGeometry") or settings.get("TextureLimit"):
        opts.collection_mode = "UNIQUE"
    if settings.get("GeometryOnly"):
        opts.build_materials = opts.import_textures = False
    result = yield from _run_import(payload, opts)
    collection = bpy.data.collections.get(result.collection) if result.collection else None
    if not result.errors and not result.meshes:
        result.errors.append("No mesh imported")
    if collection and not result.errors:
        if key and settings.get("RefreshLinked"):
            collection["vp_link"] = key
            _watch_images(collection, payload["AssetsRoot"])
        if settings.get("DraftGeometry"):
            for obj in collection.all_objects:
                if obj.type == "MESH" and not obj.modifiers.get("VP Draft") and len(obj.data.polygons) > 500:
                    modifier = obj.modifiers.new("VP Draft", "DECIMATE")
                    modifier.ratio = 0.5
                    modifier.show_render = False
        limit = settings.get("TextureLimit")
        if limit in (512, 1024, 2048):
            copies = {}
            local_materials = {}
            for obj in collection.all_objects:
                for slot in obj.material_slots:
                    mat = slot.material
                    if mat and mat.users > 1:
                        if mat not in local_materials:
                            local_materials[mat] = mat.copy()
                        slot.link = "OBJECT"
                        slot.material = local_materials[mat]
            for node in _linked_images(collection):
                image = node.image
                if max(image.size) <= limit or image.is_dirty:
                    continue
                if image not in copies:
                    scaled = image.copy()
                    ratio = limit / max(image.size)
                    scaled.scale(*(max(1, round(v * ratio)) for v in image.size))
                    scaled.pack()
                    copies[image] = scaled
                node.image = copies[image]
                # Blender appends .001 to copies, which would hide the texture role.
                if node.get("vp_texture_role"):
                    materials.name_texture(node)
    return result


def _run_import(payload, opts):
    started = time.time()
    data = payload.get("Data") or {}
    name = data.get("Name") or "Unnamed"
    mat_type = data.get("Type")
    parts = data.get("Parts") or []

    result = ImportResult(name, mat_type)
    ctx = _Context(payload, opts, result)
    ctx.total = 2 + sum(
        1 + sum(len(p.get(k) or []) for k in ("Materials", "OverrideMaterials", "StyleMaterials"))
        for p in parts)

    Log.information(f"Received import for {mat_type}: {name}")
    yield 0.0, f"Preparing {name}"

    if bpy.context.object is not None and bpy.context.object.mode != "OBJECT":
        try:
            bpy.ops.object.mode_set(mode="OBJECT")
        except RuntimeError:
            pass

    if mat_type == "Map":
        return (yield from _run_map_import(payload, opts, result, started))
    if mat_type == "Spray":
        return (yield from _run_spray_import(payload, opts, result, started))

    try:
        if mat_type != "Prop":
            ensure_shaders()
        collection = prepare_collection(name, opts.collection_mode)
        result.collection = collection.name
    except Exception as exc:
        result.errors.append(str(exc))
        Log.error(f"Could not prepare import: {exc}")
        result.seconds = time.time() - started
        return result

    imported_parts = []
    for index, part in enumerate(parts, start=1):
        yield ctx.step(f"Mesh {index}/{len(parts)}")
        try:
            imported = yield from _import_part(ctx, part, mat_type)
        except Exception as exc:
            result.errors.append(f"Part {index}: {exc}")
            Log.error(f"Part {index} failed: {exc}")
            continue
        if imported is not None:
            imported_parts.append(imported)

    yield ctx.step("Attaching parts")
    # Attachments name the part they hang, not the Blender object: the mesh file, and so the
    # object, has no LOD suffix, and an earlier import of the same mesh takes the plain name.
    by_part = {part["Name"]: part["Parent"] for part in imported_parts if part.get("Name")}
    for imported in imported_parts:
        parent_obj = imported["Parent"]
        for attachment in imported["Attachments"]:
            child_name = attachment.get("AttatchmentName")
            if child_name is None:
                continue
            child_obj = by_part.get(child_name)
            if child_obj is None:
                result.warnings.append(f"Attachment '{child_name}' not found")
                continue
            try:
                _constrain(child_obj, parent_obj, attachment.get("BoneName"),
                           attachment.get("Offset"), attachment.get("Rotation"))
            except Exception as exc:
                result.warnings.append(f"Attachment '{child_name}': {exc}")

        if collection not in parent_obj.users_collection:
            collection.objects.link(parent_obj)

    roots = [part["Parent"] for part in imported_parts]
    if mat_type == "Character":
        armatures = []
        seen_armatures = set()
        for root in roots:
            candidates = [root, *getattr(root, "children_recursive", ())]
            for candidate in candidates:
                if candidate.type == "ARMATURE" and candidate not in seen_armatures:
                    armatures.append(candidate)
                    seen_armatures.add(candidate)

        if ctx.payload_settings.get("ImportAnimations"):
            animation_folder = ctx.payload_settings.get("AnimationFolder") or ""
            if os.path.isdir(animation_folder):
                armature = armatures[0] if armatures else None
                if armature is not None:
                    yield ctx.step("Importing animations")
                    for filename in sorted(os.listdir(animation_folder)):
                        if not filename.lower().endswith(".psa"):
                            continue
                        try:
                            psaimport(os.path.join(animation_folder, filename),
                                      context=bpy.context, oArmature=armature,
                                      bFilenameAsPrefix=True, bActionsToTrack=True,
                                      bScaleDown=True)
                        except Exception as exc:
                            result.warnings.append(f"Animation '{filename}' failed: {exc}")
                else:
                    result.warnings.append("No imported character armature was available for animations")
            else:
                result.warnings.append("Animation folder not found")

        rig_setting = ctx.payload_settings.get("RigType", 0)
        is_tasty = _is_tasty_rig(rig_setting)
        rig_name = "Tasty" if is_tasty else "Normal"
        if is_tasty and not armatures:
            result.errors.append("Tasty rig could not be applied: the imported character has no armature")
        for armature in armatures:
            if is_tasty:
                try:
                    _apply_tasty_rig(armature)
                except Exception as exc:
                    result.errors.append(f"Tasty rig on '{armature.name}': {exc}")
                    Log.error(f"Tasty rig failed on '{armature.name}': {exc}")
                    try:
                        if bpy.context.object is not None and bpy.context.object.mode != "OBJECT":
                            bpy.ops.object.mode_set(mode="OBJECT")
                    except RuntimeError:
                        pass
                    continue
            armature["vp_character_rig"] = rig_name

        # The agent is the first exported part. Keep the transform on its parent
        # armature after rig generation, leaving mesh locals and tool rigs alone.
        if roots and roots[0].type == "ARMATURE":
            agent = roots[0]
            agent.location = (0.0, 0.0, 0.0)
            agent.rotation_mode = "XYZ"
            agent.rotation_euler = (0.0, 0.0, radians(-90))
            agent.scale = (0.81, 0.81, 0.81)
            bpy.context.view_layer.update()

    yield ctx.step("Finishing")
    try:
        _finalize(ctx, collection, roots)
    except Exception as exc:
        result.warnings.append(f"Post-import step failed: {exc}")
        Log.warning(f"Post-import step failed: {exc}")

    result.seconds = time.time() - started
    Log.information(f"Imported {name}: {result.summary()}")
    return result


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
