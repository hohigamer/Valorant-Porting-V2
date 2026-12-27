"""Blender 5 material layout from FortnitePorting (GPL, see valorant_rig/LICENSE-FortnitePorting).

Graph source: data/fortnite_porting_materials.blend, renamed by tools/port_shaders.py.
Node helpers: processing/context/material_context.py and processing/material/utils.py.
Valorant exports use Value paths and different names for the same texture roles.
"""
from pathlib import Path
import re

import bpy

from . import principled


_REQUIRED = {
    "VP Material Build": ("Material Attributes", "AO", "Cavity", "Subsurface Scale"),
    "VP Base Material": ("Diffuse", "Normals", "SpecularMasks", "M", "MaskTexture", "Alpha",
                         "Normal Strength", "Emission", "Emission Color", "Emission Strength",
                         "FX Mask Alpha", "SwizzleRoughnessToGreen", "Use Emission Color"),
    "VP Skin": ("Skin Color", "Skin Boost"),
    "VP Hair": ("Hair Mask",),
    "VP Glass": ("Mask",),
    "VP Vector4": (),
}


def _valid_tree(tree, seen):
    if not tree:
        return False
    if tree in seen:
        return True
    seen.add(tree)
    for node in tree.nodes:
        if node.type == "UNDEFINED" or any(s.bl_idname == "NodeSocketUndefined"
                                          for sockets in (node.inputs, node.outputs) for s in sockets):
            return False
        if node.type == "GROUP" and not _valid_tree(node.node_tree, seen):
            return False
    return all(link.is_valid for link in tree.links)


def valid_material(material):
    tree = material.node_tree
    base = tree and tree.nodes.get("VP Base Material")
    if not base or not base.outputs or not base.outputs[0].is_linked:
        return False
    if base.outputs[0].type == "SHADER":
        if not principled.valid_group(base.node_tree):
            return False
    elif bpy.app.version < (5, 0, 0) or not all(base.inputs.get(k) for k in _REQUIRED["VP Base Material"]):
        return False
    return _valid_tree(tree, set())


def ensure_groups():
    # FPv4 material attributes are Bundle sockets. Never append them on Blender 4.
    if bpy.app.version < (5, 0, 0):
        return False
    groups = bpy.data.node_groups
    if not all(name in groups for name in _REQUIRED):
        path = Path(__file__).with_name("VP_Materials.blend")
        try:
            with bpy.data.libraries.load(str(path), link=False) as (src, dst):
                dst.node_groups = [name for name in src.node_groups if name not in groups]
        except (OSError, RuntimeError, ValueError):
            return False
    seen = set()
    for name, required in _REQUIRED.items():
        tree = groups.get(name)
        if not tree or tree.bl_idname != "ShaderNodeTree" or not _valid_tree(tree, seen):
            return False
        sockets = [s for s in tree.interface.items_tree if s.item_type == "SOCKET"]
        inputs = {s.name: s.socket_type for s in sockets if s.in_out == "INPUT"}
        if not set(required).issubset(inputs) or (name == "VP Vector4" and len(inputs) < 4):
            return False
        if name == "VP Base Material" and inputs["Diffuse"] != "NodeSocketColor":
            return False
        if name == "VP Material Build" and inputs["Material Attributes"] != "NodeSocketBundle":
            return False
        if not any(n.type == "GROUP_OUTPUT" and n.inputs and n.inputs[0].is_linked for n in tree.nodes):
            return False
    return True


def set_transparency(material, blended):
    # Blender 4.1 already has surface_render_method, but its EEVEE still renders with blend_method.
    if bpy.app.version >= (4, 2, 0):
        material.surface_render_method = "BLENDED" if blended else "DITHERED"
    else:
        material.blend_method = "BLEND" if blended else "CLIP"


def get_socket_pos(node, index):
    start_y = -100
    offset_y = -25
    return node.location.x, node.location.y + start_y + offset_y * index


def create_texture_node(nodes, name, image, srgb, slot):
    node = nodes.new(type="ShaderNodeTexImage")
    node.image = image
    node.image.alpha_mode = 'CHANNEL_PACKED'
    space = "sRGB" if srgb else "Non-Color"
    if image.colorspace_settings.name != space:
        if image.source == "GENERATED" and image.is_dirty:
            image.pack()
        image.colorspace_settings.name = space
    node.interpolation = "Smart"
    node.label = name
    node.width = 250
    node.hide = True
    name_texture(node, slot)
    return node


def create_scalar_node(nodes, name, value):
    node = nodes.new(type="ShaderNodeValue")
    node.outputs[0].default_value = value
    node.label = name
    node.width = 250
    return node


def create_vector_node(nodes, name, value):
    node = nodes.new(type="ShaderNodeGroup")
    node.node_tree = bpy.data.node_groups.get("VP Vector4")
    node.inputs[0].default_value = value["R"]
    node.inputs[1].default_value = value["G"]
    node.inputs[2].default_value = value["B"]
    node.inputs[3].default_value = value["A"]
    node.label = name
    node.width = 250
    return node


def create_color_node(nodes, name, value):
    node = nodes.new(type="ShaderNodeRGB")
    node.outputs[0].default_value = (value["R"], value["G"], value["B"], value["A"])
    node.label = name
    node.width = 250
    return node


def _key(name):
    return "".join(c for c in name.casefold() if c.isalnum())


# FortnitePorting DefaultMappings plus Valorant parameter spellings.
_TEXTURES = {
    "Diffuse": ("albedo", "diffuse", "diffusea", "d", "df", "bc", "basecolor", "basecolormap",
                "basecolortexture", "diffusetexture", "diffusemap", "albedotexture", "albedomap",
                "diffusetexturewithalphamask"),
    "Normals": ("normal", "normals", "normalmap", "normaltexture", "bakednormal", "n", "nm"),
    "SpecularMasks": ("specularmasks", "specularmask", "smask", "inputs", "s", "srm", "mrae", "mrs", "mra", "orm",
                      "metallicroughnesstexture", "bakepackedmaps"),
    "Specular IOR Level": ("specular", "specularmap", "speculariorlevel"),
    "Roughness": ("roughness", "roughnessmap"),
    "Metallic": ("metallic", "metalness", "metallicmap"),
    "Ambient Occlusion": ("ao", "ambientocclusion", "ambientocclusionmap"),
    "Subsurface Weight": ("subsurface", "subsurfaceweight", "subsurfacemask"),
    "M": ("m", "mask", "mmask", "aem"),
    "FX Mask": ("fxmask", "fx", "skinfxmask", "techartmask", "inputfx"),
    "Emission": ("emission", "emissive", "emissivecolor", "emissivetexture", "emissivemap"),
    "Alpha": ("alpha", "alphamask", "opacity", "opacitymask", "opacitytexture"),
    "MaskTexture": ("masktexture", "messhairmask"),
    "Hair Mask": ("hairmask", "strandtexture"),
    "Strands Normal": ("strandsnormal",),
    "AnisotropicTangentWeight": ("anisotropictangentweight",),
    "GlassDiffuse": ("glassdiffuse",),
}
_TEXTURE_SLOTS = {alias: slot for slot, aliases in _TEXTURES.items() for alias in aliases}
_SCALARS = {
    "normalintensity": "Normal Strength", "emissiveintensity": "Emission Strength",
    "emissivebrightness": "Emission Strength", "emissivemult": "Emission Strength",
    "daymult": "Emission Strength", "roughmin": "Roughness Min", "roughmax": "Roughness Max",
    "specroughnessmin": "Roughness Min", "specroughnessmax": "Roughness Max",
    "metalmaskpowerintensity": "MetalMaskPower", "skinintensity": "Skin Boost",
}
_COLORS = {
    "tintcolor": "Background Diffuse", "basecolorfactor": "Background Diffuse",
    "emissive": "Emission Multiplier", "emissivemultiplier": "Emission Multiplier",
    "emissivetint": "Emission Multiplier", "emissivecolor": "Emission Color",
    "skinboostcolorandexponent": "Skin Color", "skintint": "Skin Color",
    "skinundercolor": "Skin Color",
}
_ALPHA = {"FX Mask": "FX Mask Alpha",
          "AnisotropicTangentWeight": "AnisotropicTangentWeight Alpha", "GlassDiffuse": "Mask"}
_VECTOR_NAMES = ("position", "scale", "rotation", "coordinate", "offset", "tiling", "pivot", "center", "uvs")


def _suffix(path):
    # the role ends the name, before any copy number such as _DF_2
    parts = [part for part in Path(path).stem.lower().split("_") if part and not part.isdigit()]
    return parts[-1] if parts else ""


def _name_with_suffix(block, collection, stem, suffix):
    # Keep Blender's duplicate number before the role, even for long UE names.
    for number in range(len(collection) + 1):
        tail = (f"_{number:03}" if number else "") + "_" + suffix
        name = stem.encode("utf8")[:63-len(tail)].decode("utf8", "ignore") + tail
        if collection.get(name) in (None, block):
            block.name = name
            return


def name_character_material(material, data):
    name = data["MaterialName"]
    textures = data.get("Textures") or []
    diffuse = next((Path(p["Value"]).stem for p in textures if p.get("Value") and
                    _texture_slot(_key(p.get("Name") or ""), p["Value"], decal_surface(data)) == "Diffuse"), "")
    hints = "_".join((name, data.get("ParentName") or "", diffuse)).lower()
    parts = re.split(r"[^a-z0-9]+", hints)
    roles = {"eyelash": "lashes", "eyelashes": "lashes", "eyebrow": "brows",
             "eyebrows": "brows", "eye": "eyes", "eyeoverlay": "eyes", "eyes": "eyes",
             "hair": "hair", "face": "face", "head": "head", "teeth": "teeth",
             "mouth": "mouth", "gloves": "gloves", "arms": "arms", "clothes": "clothes",
             "accessory": "accessory", "body": "body"}
    role = next((roles[token] for token in parts if token in roles), None)
    if not role and any(_key(p.get("Name") or "") in ("hairmask", "strandtexture") for p in textures):
        role = "hair"
    if not role and diffuse and not set(parts).intersection(("decal", "glass", "vfx")):
        role = "body"
    if role:
        stem = re.sub(r"_(?:inst|mi|instance)$", "", name, flags=re.I)
        prefix, _, last = stem.rpartition("_")
        if prefix and roles.get(last.lower()) == role:
            stem = prefix
        _name_with_suffix(material, bpy.data.materials, stem, role)


def name_texture(node, slot=None):
    """Name the Blender image and node without changing its on-disk source."""
    image = node.image
    role = node.get("vp_texture_role") if slot is None else {
        "Diffuse": "d", "GlassDiffuse": "d", "Normals": "n", "SpecularMasks": "s",
        "Specular IOR Level": "s", "M": "m", "Metallic": "m", "Roughness": "r",
        "Ambient Occlusion": "ao", "Emission": "e", "Alpha": "a",
    }.get(slot)
    if not role:
        return
    if image.get("vp_role"):
        stem = Path(image["vp_source"].filepath or image["vp_source"].name).stem
    elif image.filepath:
        stem = Path(image.filepath).stem
    else:
        return
    prefix, _, last = stem.rpartition("_")
    if prefix and (last.lower() == role or last.lower() in (
            "df", "d", "bc", "nm", "n", "s", "m", "orm", "mra", "mrae", "mrs", "albedo", "normal", "diffuse")):
        stem = prefix
    node["vp_texture_role"] = role
    _name_with_suffix(image, bpy.data.images, stem, role)
    node.name = node.label = image.name


_OVERLAY_WORDS = ("decal", "overlay", "secondary", "backgrounddiffuse", "bgdiffuse")


def decal_surface(data):
    """Stickers are often their own mesh section with a decal material: its decal maps are its own."""
    name = _key(data.get("MaterialName") or "")
    return any(word in name for word in _OVERLAY_WORDS)


def _overlay(key, path, surface=False):
    # on a sticker surface "Decal Texture" and "Decal NM" are its own diffuse and normal maps
    if surface:
        key, stem = key.replace("decal", ""), ""
    else:
        stem = _key(Path(path).stem)
    return any(word in key or word in stem for word in _OVERLAY_WORDS)


def _texture_slot(key, path, surface=False):
    if surface:
        key = key.replace("decal", "")
    if not path or _overlay(key, path, surface) or "detail" in key:
        return None
    # the coin buddies' sticker only has its season logo, white on black
    if surface and key in ("texture", "seasonlogo"):
        return "Diffuse"
    if key in _TEXTURE_SLOTS:
        if _TEXTURE_SLOTS[key] == "Diffuse" and "detail" in Path(path).stem.casefold():
            return None
        return _TEXTURE_SLOTS[key]
    # Inherited material instances can use arbitrary names like TextureA.
    suffix = _suffix(path)
    if suffix in ("d", "df", "bc", "albedo", "diffuse", "basecolor"):
        if "detail" in Path(path).stem.casefold() or re.search("diffuse|albedo|color|normal|mask|opacity|rough|metal|emiss|specular", key):
            return None
        return "Diffuse"
    return _TEXTURE_SLOTS.get(suffix) if suffix in ("s", "n", "nm", "m", "mrae", "mrs", "mra", "orm", "aem") else None


def has_rgb(image, channel=None):
    """Reject empty/solid black placeholders, never infer black from a dark corner."""
    if not image or not all(image.size) or not len(image.pixels):
        return False
    # Avoid copying a whole image in the usual non-black case.
    count = len(image.pixels) // 4
    for pixel in (0, count // 3, count // 2 + image.size[0] // 2, count - 1):
        rgb = image.pixels[pixel * 4:pixel * 4 + 3]
        if (any(rgb) if channel is None else rgb[channel]):
            return True
    import numpy as np
    pixels = np.empty(len(image.pixels), dtype=np.float32)
    image.pixels.foreach_get(pixels)
    return bool((pixels.reshape(-1, 4)[:, :3] if channel is None else pixels[channel::4]).any())


def ordered_textures(textures):
    return sorted(textures, key=lambda p: _key(p.get("Name") or "") not in _TEXTURE_SLOTS)


def _unpack(source, kind, outputs):
    """Translate Valorant channels into FP Base Material's two RGB inputs."""
    import numpy as np
    if source.colorspace_settings.name != "Non-Color":
        if source.source == "GENERATED" and source.is_dirty:
            source.pack()
        source.colorspace_settings.name = "Non-Color"
    if source.alpha_mode != 'CHANNEL_PACKED':
        source.alpha_mode = 'CHANNEL_PACKED'
    w, h = source.size
    pixels = np.empty(w * h * 4, dtype=np.float32)
    source.pixels.foreach_get(pixels)
    r, g, b, _ = pixels.reshape(-1, 4).T
    result = np.empty_like(pixels)
    spec, metal, rough, alpha = result.reshape(-1, 4).T
    alpha.fill(1)
    for role, image in outputs:
        if role == "S":
            metal[:] = b if kind == "orm" else r
            rough[:] = b if kind == "mrae" else g
            # 3P_Character_Mat_V5 derives specular from inverse roughness.
            spec[:] = b if kind == "mrs" else (1 - rough) * .75
        else:
            # Character green combines shadows below .54 and glow above it.
            spec[:] = np.minimum(g + .46, 1) if kind == "mrae" else (r if kind == "orm" else b)
            if not spec.any():
                spec.fill(1)  # Unused packed AO is neutral.
            metal.fill(.5)
            rough.fill(0)
        if tuple(image.size) != (w, h):
            image.scale(w, h)
        image.pixels.foreach_set(result)
        image.update()
        image.pack()


def refresh_packed(source):
    by_kind = {}
    for image in bpy.data.images:
        if image.get("vp_source") == source:
            by_kind.setdefault(image["vp_encoding"], []).append((image["vp_role"], image))
    for kind, outputs in by_kind.items():
        _unpack(source, kind, outputs)


def _texture_inputs(textures, load_image, surface=False):
    loaded = []
    occupied = set()
    packed = []
    for param in ordered_textures(textures):
        label, path = param.get("Name"), param.get("Value")
        if not label or not path:
            continue
        key = _key(label)
        slot = _texture_slot(key, path, surface)
        if _overlay(key, path, surface) or (slot == "Diffuse" and slot in occupied):
            continue
        try:
            image = load_image(path)
        except (OSError, RuntimeError):
            continue
        if image is None or not all(image.size):
            continue
        if slot in ("Diffuse", "GlassDiffuse", "Ambient Occlusion") and not has_rgb(image):
            continue
        if slot == "M" and not has_rgb(image, 0):
            continue
        suffix = _suffix(path)
        encoding = suffix if suffix in ("mrae", "mra", "mrs", "orm", "s", "srm") else key
        if slot == "SpecularMasks" and encoding in ("mrae", "mra", "mrs", "orm") and all(image.size):
            packed.append((image, encoding))
            continue
        occupied.add(slot)
        loaded.append(dict(param, image=image, slot=slot, encoding=encoding,
                           use_alpha=key in ("diffusetexturewithalphamask", "glassdiffuse")))

    # Always prefer an actual S or M map to a derived one.
    for source, kind in packed:
        outputs = {}
        for role, slot in (("S", "SpecularMasks"), ("M", "M")):
            if slot in occupied or (role == "M" and kind == "mrs"):
                continue
            name = Path(source.filepath or source.name).stem.rsplit("_", 1)[0] + "_" + role
            image = bpy.data.images.new(name, *source.size, is_data=True)
            image["vp_source"] = source
            image["vp_encoding"] = kind
            image["vp_role"] = role
            outputs[role] = image
            occupied.add(slot)
            loaded.append(dict(Name=role, Value=name, image=image, slot=slot, encoding=role.lower()))
        if outputs:
            _unpack(source, kind, outputs.items())
    return loaded


def _group(nodes, name, x):
    node = nodes.new("ShaderNodeGroup")
    node.node_tree = bpy.data.node_groups[name]
    node.name = name
    node.location = (x, 0)
    return node


def build_material(material, data, load_image):
    """Resolve the same sources before choosing the FPv4 or Principled path."""
    textures = _texture_inputs(data.get("Textures") or [], load_image, decal_surface(data))
    scalars = data.get("Scalars") or []
    vectors = data.get("Vectors") or []
    keys = {_key(p.get("Name") or "") for p in textures + scalars + vectors}
    parent = (data.get("ParentName") or data["MaterialName"]).casefold()
    modules = []
    if "hairmask" in keys or "strandtexture" in keys:
        modules.append("VP Hair")
    if "glass" in parent or "glassdiffuse" in keys:
        modules.append("VP Glass")
        if hasattr(material, "show_transparent_back"):
            material.show_transparent_back = False
    masked = any(s in (data.get("BlendMode") or "").lower() for s in ("masked", "translucent"))
    for param in textures:
        if param["slot"] == "Diffuse" and masked:
            param["use_alpha"] = True
    if "VP Glass" in modules or any(t["slot"] == "Alpha" or t.get("use_alpha") for t in textures):
        set_transparency(material, blended=True)
    if keys.intersection(("skinboostcolorandexponent", "skintint", "skincolor", "skinundercolor")):
        modules.append("VP Skin")
    modules.append("VP Base Material")

    # FPv4 has a packed S input, but no independent PBR map sockets.
    scalar_values = {}
    for item in scalars:
        key = _key(item.get("Name") or "")
        slot = _SCALARS.get(key, _TEXTURE_SLOTS.get(key, item.get("Name")))
        if item.get("Value") is not None:
            scalar_values.setdefault(slot, item["Value"])
    separate = {"Specular IOR Level", "Metallic", "Roughness", "Ambient Occlusion", "Subsurface Weight"}
    if not ensure_groups() or separate.intersection(scalar_values) or any(t["slot"] in separate for t in textures):
        colors = {}
        for item in vectors:
            key = _key(item.get("Name") or "")
            value = item.get("Value") or {}
            if key in ("diffuse", "diffusecolor", "albedo", "basecolor", "emissive", "emission", "emissivecolor"):
                colors.setdefault("Emission" if key.startswith("emiss") else "Diffuse",
                                  tuple(value.get(k, 0.) for k in "RGB") + (1.,))
        principled.build(material, textures, scalar_values, colors, create_texture_node)
        base = material.node_tree.nodes["VP Base Material"]
    else:
        base = _build_layered(material, modules, textures, scalars, vectors)
    # Both layouts take the albedo on a "Diffuse" input: features read from there are shared.
    _chroma_recolor(material.node_tree.nodes, material.node_tree.links, base, data, textures)
    material.node_tree.nodes.active = base


def _build_layered(material, modules, textures, scalars, vectors):
    """FPv4 layout: module groups chained into VP Material Build. Returns the VP Base Material node."""
    nodes, links = material.node_tree.nodes, material.node_tree.links
    output = nodes.new("ShaderNodeOutputMaterial")
    output.location = (200, 0)
    build = _group(nodes, "VP Material Build", 0)
    build.inputs["AO"].default_value = float(any(t["slot"] == "M" for t in textures))
    for slot in ("Cavity", "Subsurface Scale"):
        build.inputs[slot].default_value = 0.0
    links.new(build.outputs[0], output.inputs[0])

    previous = build
    targets = {}
    for i, name in enumerate(modules):
        node = _group(nodes, name, -200 - i * 500)
        links.new(node.outputs[0], previous.inputs[0])
        previous = node
        for socket in node.inputs:
            if socket.type not in ("BUNDLE", "SHADER"):
                targets[_key(socket.name)] = (node, socket)
    base = previous

    # Keep unmatched source parameters editable, in Fortnite's three side frames.
    frame_x = 500
    for kind, items, step in (("Textures", textures, 50), ("Scalars", scalars, 100), ("Vectors", vectors, 175)):
        frame = None
        unused_y = 0
        for param in items:
            label = param.get("Name")
            value = param.get("Value")
            if not label or value is None:
                continue
            key = _key(label)
            if kind == "Textures":
                image = param["image"]
                slot = param["slot"]
                srgb = param.get("sRGB", slot in ("Diffuse", "Background Diffuse", "Emission", "GlassDiffuse"))
                source = create_texture_node(nodes, label, image, srgb, slot)
            elif kind == "Scalars":
                slot = _SCALARS.get(key, label)
                source = create_scalar_node(nodes, label, value)
            else:
                slot = _COLORS.get(key, label)
                color = {k: value.get(k, 1.0 if k == "A" else 0.0) for k in "RGBA"}
                if _key(slot) in ("backgrounddiffuse", "diffuse") and not any(color[k] for k in "RGB"):
                    continue
                is_vector = any(n in key for n in _VECTOR_NAMES) or min(color.values()) < 0
                source = (create_vector_node if is_vector else create_color_node)(nodes, label, color)

            target, socket = targets.get(_key(slot or ""), (None, None))
            if (socket is None or socket.is_linked
                    or (kind != "Textures" and (kind == "Scalars") != (socket.type in ("VALUE", "INT", "BOOLEAN")))):
                if frame is None:
                    frame = nodes.new("NodeFrame")
                    frame.label = "Unused " + kind
                source.location = frame_x, unused_y
                source.parent = frame
                unused_y -= step
                continue

            x, y = get_socket_pos(target, target.inputs.find(socket.name))
            source.location = x - 300, y
            source.hide = True
            links.new(source.outputs[0], socket)
            if source.type == "TEX_IMAGE":
                alpha = _ALPHA.get(slot)
                if slot == "Diffuse" and param["use_alpha"] and not any(t["slot"] == "Alpha" for t in textures):
                    alpha = "Alpha"
                if alpha and target.inputs.get(alpha) and not target.inputs[alpha].is_linked:
                    links.new(source.outputs[1], target.inputs[alpha])
                if param["encoding"] == "srm":
                    base.inputs["SwizzleRoughnessToGreen"].default_value = 1
            elif socket.name == "Emission Color":
                base.inputs["Use Emission Color"].default_value = True
            elif kind == "Vectors" and socket.name == "Skin Color":
                target.inputs["Skin Boost"].default_value = color["A"]
        if frame is not None:
            frame_x += 400
    return base


def _chroma_recolor(nodes, links, base, data, textures):
    """Chroma shaders tint a neutral albedo: a grayscale one through one row of a gradient texture,
    an RGB mask with one color per channel over a base color."""
    socket = base.inputs.get("Diffuse")
    if socket is None or not socket.is_linked:
        return
    albedo_node = socket.links[0].from_node
    albedo = socket.links[0].from_socket
    scalars = {_key(p.get("Name") or ""): p.get("Value") for p in data.get("Scalars") or []}
    colors = {_key(p.get("Name") or ""): p.get("Value") or {} for p in data.get("Vectors") or []}
    lut = next((t["image"] for t in textures if _key(t.get("Name") or "") in ("chromagradiant", "chromagradient")), None)
    x, y = albedo_node.location
    added = []

    def new(kind):
        node = nodes.new(kind)
        node.hide = True
        added.append(node)
        return node

    if lut is not None and isinstance(scalars.get("chromavariant"), (int, float)) and lut.size[1] > 1:
        # the albedo's gray picks the column and the chroma the row, the first one being gray. The
        # game reads the gradient as data, which keeps the chromas as bright as in their icons.
        gray = new("ShaderNodeRGBToBW")
        links.new(albedo, gray.inputs[0])
        uv = new("ShaderNodeCombineXYZ")
        links.new(gray.outputs[0], uv.inputs[0])
        rows = lut.size[1]
        uv.inputs[1].default_value = 1 - (min(max(int(scalars["chromavariant"]), 0), rows - 1) + .5) / rows
        gradient = create_texture_node(nodes, "Chroma Gradient", lut, False, None)
        gradient.interpolation = "Linear"
        gradient.extension = "EXTEND"
        added.append(gradient)
        links.new(uv.outputs[0], gradient.inputs[0])
        albedo = gradient.outputs[0]
    elif {"basecolor", "redcolor", "greencolor", "bluecolor"} <= colors.keys():
        split = new("ShaderNodeSeparateColor")
        links.new(albedo, split.inputs[0])
        result = None
        for channel, name in enumerate(("redcolor", "greencolor", "bluecolor")):
            mix = new("ShaderNodeMix")
            mix.data_type = "RGBA"
            links.new(split.outputs[channel], mix.inputs[0])
            if result is None:
                mix.inputs[6].default_value = tuple(colors["basecolor"].get(k, 0.) for k in "RGB") + (1.,)
            else:
                links.new(result, mix.inputs[6])
            mix.inputs[7].default_value = tuple(colors[name].get(k, 0.) for k in "RGB") + (1.,)
            result = mix.outputs[2]
        albedo = result
    else:
        return
    links.new(albedo, socket)
    # the texture moves left of the nodes that now tint it
    albedo_node.location = x - 200 * len(added), y
    for i, node in enumerate(added):
        node.location = x - 200 * (len(added) - 1 - i), y - 30 * (i % 2)
