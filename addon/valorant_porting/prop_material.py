"""Bind environment material parameters to a Principled surface, per PSK section."""
import os
import re

import bpy

from . import materials


def key(name):
    return re.sub("[^a-z0-9]", "", name.casefold())


def build(ctx, slot, data, resolve):
    material = bpy.data.materials.new(data["MaterialName"])
    material.use_nodes = True
    material.use_backface_culling = False
    tree = material.node_tree
    tree.nodes.clear()
    link = tree.links.new

    def node(kind, x, y):
        result = tree.nodes.new("ShaderNode" + kind)
        result.location = (x, y)
        return result

    shader = node("BsdfPrincipled", 300, 300)
    output = node("OutputMaterial", 620, 300)
    link(shader.outputs["BSDF"], output.inputs["Surface"])
    slot.material = material
    ctx.result.materials_built += 1
    params = {}
    diffuse_paths = []
    surface = materials.decal_surface(data)
    for item in materials.ordered_textures(data.get("Textures") or []):
        name, path = key(item.get("Name") or ""), item.get("Value")
        if not path or materials._overlay(name, path, surface):
            continue
        if materials._texture_slot(name, path, surface) == "Diffuse":
            diffuse_paths.append(path)
        else:
            params.setdefault(name, path)
    colors = {key(t["Name"]): t["Value"] for t in data.get("Vectors") or []}
    tint = next((colors[k] for k in ("diffusecolor", "basecolor", "layeratint", "tint", "color") if k in colors), {})
    rgba = tuple(tint.get(c, 1.0) for c in "RGB") + (1.0,)
    shader.inputs["Base Color"].default_value = rgba
    if not ctx.opts.import_textures:
        return

    def texture(names, y, color=False, source=None):
        role = "diffuse" if source else next((k for k in names if k in params), None)
        if not role:
            return None
        path = resolve((source or params[role]).split(".")[0])
        filename = os.path.join(ctx.assets_root, path + ".png")
        if not os.path.isfile(filename):
            ctx.result.warnings.append("Missing prop texture " + path)
            return None
        try:
            image = bpy.data.images.load(filename, check_existing=True)
        except (RuntimeError, OSError):
            ctx.result.warnings.append("Unreadable prop texture " + path)
            return None
        if not all(image.size) or (color and not materials.has_rgb(image)):
            return None
        space = "sRGB" if color else "Non-Color"
        if image.colorspace_settings.name != space:
            if image.users:
                image = image.copy()
            image.colorspace_settings.name = space
        ctx.result.textures_loaded += 1
        tex = node("TexImage", -1160, y)
        tex.image = image
        tex.label = role
        return tex

    diffuse = None
    for path in diffuse_paths:
        diffuse = texture((), 650, True, path)
        if diffuse:
            break
    opacity = texture(("opacitymask", "opacity", "alpha", "alphamask", "cutout", "mask"), 320)
    packed = texture(("orm", "orma", "mra", "mrae", "mraa", "mrab", "metallicroughnessao"), -20)
    normal = texture(("normal", "normals", "normalmap", "nm", "textureanormal", "texturebnormal"), -370)
    base = diffuse.outputs["Color"] if diffuse else None
    if base and any(rgba[:3]) and rgba != (1., 1., 1., 1.):
        multiply = node("MixRGB", -740, 650)
        multiply.blend_type = "MULTIPLY"
        multiply.inputs[0].default_value = 1
        multiply.inputs[2].default_value = rgba
        link(base, multiply.inputs[1])
        base = multiply.outputs[0]

    if packed:
        split = node("SeparateColor", -770, -20)
        link(packed.outputs["Color"], split.inputs[0])
        metal, ao = (2, 0) if packed.label.startswith("orm") else (0, 2)
        link(split.outputs[metal], shader.inputs["Metallic"])
        link(split.outputs[1], shader.inputs["Roughness"])
    if packed and materials.has_rgb(packed.image, ao):
        multiply = node("MixRGB", -260, 610)
        multiply.label = "Ambient occlusion"
        multiply.blend_type = "MULTIPLY"
        multiply.inputs[0].default_value = 1
        multiply.inputs[1].default_value = rgba
        if base:
            link(base, multiply.inputs[1])
        link(split.outputs[ao], multiply.inputs[2])
        base = multiply.outputs[0]
    if base:
        link(base, shader.inputs["Base Color"])
    if normal:
        # UE tangent normals use DirectX Y, Blender expects OpenGL Y.
        channels = node("SeparateColor", -780, -420)
        link(normal.outputs["Color"], channels.inputs[0])
        invert = node("Math", -580, -490)
        invert.operation = "SUBTRACT"
        invert.inputs[0].default_value = 1
        link(channels.outputs[1], invert.inputs[1])
        rgb = node("CombineColor", -360, -420)
        for i in range(3):
            link(invert.outputs[0] if i == 1 else channels.outputs[i], rgb.inputs[i])
        tangent = node("NormalMap", -110, -400)
        link(rgb.outputs[0], tangent.inputs["Color"])
        link(tangent.outputs[0], shader.inputs["Normal"])
    if opacity or diffuse:
        alpha = opacity.outputs["Color"] if opacity else diffuse.outputs["Alpha"]
        mode = (data.get("BlendMode") or "").lower()
        if "translucent" in mode:
            materials.set_transparency(material, blended=True)
        else:
            clip = node("Math", -280, 280)
            clip.operation = "GREATER_THAN"
            clip.inputs[1].default_value = 0.333
            link(alpha, clip.inputs[0])
            alpha = clip.outputs[0]
            materials.set_transparency(material, blended=False)
        link(alpha, shader.inputs["Alpha"])
    material["vp_prop"] = True
