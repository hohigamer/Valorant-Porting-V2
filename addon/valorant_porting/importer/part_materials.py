"""Materials of imported characters, weapons and props, built from the exported parameters."""
import re
from pathlib import Path

import bpy

from .. import materials
from .assets import _relative_asset, import_texture, resolve_asset_path


MATERIAL_LAYOUT = 8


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
        from .. import prop_material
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
