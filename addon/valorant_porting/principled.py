"""VP material fallback for Blender 4.x and unavailable FPv4 bundle sockets."""
import bpy


CHANNELS = {
    "Diffuse": (.8, .8, .8, 1),
    "Normals": (.5, .5, 1, 1),
    "Normal Strength": 1.,
    "Specular IOR Level": .5,
    "Metallic": 0.,
    "Roughness": .5,
    "Ambient Occlusion": 1.,
    "Emission": (0, 0, 0, 1),
    "Emission Strength": 1.,
    "Subsurface Weight": 0.,
    "Alpha": 1.,
}


def valid_group(group):
    if not group or group.get("vp_principled") != 1:
        return False
    sockets = {s.name: s.socket_type for s in group.interface.items_tree if s.item_type == "SOCKET"}
    shader = next((n for n in group.nodes if n.type == "BSDF_PRINCIPLED"), None)
    required = ("Base Color", "Normal", "Metallic", "Roughness", "Specular IOR Level",
                "Emission Color", "Emission Strength", "Subsurface Weight", "Alpha")
    return (shader is not None and all(shader.inputs.get(k) and shader.inputs[k].is_linked for k in required)
            and sockets.get("BSDF") == "NodeSocketShader"
            and all(sockets.get(k) == _type(v) for k, v in CHANNELS.items())
            and all(link.is_valid for link in group.links)
            and any(n.type == "GROUP_OUTPUT" and n.inputs.get("BSDF") and n.inputs["BSDF"].is_linked
                    for n in group.nodes))


def _shader_group():
    for group in bpy.data.node_groups:
        if valid_group(group):
            return group

    group = bpy.data.node_groups.new("VP_Shader", "ShaderNodeTree")
    for name, default in CHANNELS.items():
        socket = group.interface.new_socket(name=name, in_out="INPUT", socket_type=_type(default))
        socket.default_value = default
    group.interface.new_socket(name="BSDF", in_out="OUTPUT", socket_type="NodeSocketShader")

    def node(kind, x, y):
        n = group.nodes.new(kind)
        n.location = x, y
        return n

    link = group.links.new
    source = node("NodeGroupInput", -1000, 0).outputs
    shader = node("ShaderNodeBsdfPrincipled", 0, 0)
    output = node("NodeGroupOutput", 340, 0)
    link(shader.outputs["BSDF"], output.inputs["BSDF"])
    ao = node("ShaderNodeMixRGB", -300, 320)
    ao.label = "Ambient occlusion"
    ao.blend_type = "MULTIPLY"
    ao.inputs[0].default_value = 1
    link(source["Diffuse"], ao.inputs[1])
    link(source["Ambient Occlusion"], ao.inputs[2])
    link(ao.outputs[0], shader.inputs["Base Color"])

    # Unreal stores tangent normals with the DirectX green channel convention.
    split = node("ShaderNodeSeparateColor", -800, -360)
    link(source["Normals"], split.inputs[0])
    invert = node("ShaderNodeMath", -610, -440)
    invert.operation = "SUBTRACT"
    invert.inputs[0].default_value = 1
    link(split.outputs[1], invert.inputs[1])
    rgb = node("ShaderNodeCombineColor", -420, -360)
    for i in range(3):
        link(invert.outputs[0] if i == 1 else split.outputs[i], rgb.inputs[i])
    normal = node("ShaderNodeNormalMap", -220, -360)
    link(rgb.outputs[0], normal.inputs["Color"])
    link(source["Normal Strength"], normal.inputs["Strength"])
    link(normal.outputs["Normal"], shader.inputs["Normal"])

    for name in ("Specular IOR Level", "Roughness", "Metallic", "Emission Strength", "Alpha", "Subsurface Weight"):
        link(source[name], shader.inputs[name])
    link(source["Emission"], shader.inputs["Emission Color"])
    group["vp_principled"] = 1
    return group


def _type(default):
    return "NodeSocketColor" if isinstance(default, tuple) else "NodeSocketFloat"


def build(material, textures, scalars, vectors, create_texture):
    nodes = material.node_tree.nodes
    link = material.node_tree.links.new
    base = nodes.new("ShaderNodeGroup")
    base.node_tree = _shader_group()
    base.name = base.label = "VP Base Material"
    base.location = -180, 0
    base.width = 240
    output = nodes.new("ShaderNodeOutputMaterial")
    output.location = 160, 0
    link(base.outputs["BSDF"], output.inputs["Surface"])
    for slot, value in scalars.items():
        if slot in CHANNELS and isinstance(CHANNELS[slot], float):
            base.inputs[slot].default_value = value
    for slot, color in vectors.items():
        if slot in ("Diffuse", "Emission") and any(color[:3]):
            base.inputs[slot].default_value = color

    packed = {}
    alpha = None
    for index, param in enumerate(textures):
        slot = param["slot"]
        if slot in ("MaskTexture", "Hair Mask"):
            slot = "Alpha"
        elif slot == "GlassDiffuse":
            slot = "Diffuse"
        if slot not in CHANNELS and slot not in ("SpecularMasks", "M"):
            continue
        if slot in CHANNELS and base.inputs[slot].is_linked:
            continue
        tex = create_texture(nodes, param["Name"], param["image"], slot in ("Diffuse", "Emission"), slot)
        tex.location = -850, 150 - 120 * index
        if slot in ("SpecularMasks", "M"):
            split = nodes.new("ShaderNodeSeparateColor")
            split.location = -530, tex.location.y
            split.hide = True
            link(tex.outputs["Color"], split.inputs[0])
            if slot == "M":
                packed.setdefault("Ambient Occlusion", split.outputs[0])
            else:
                # Standard S = specular, metallic, roughness. SRM swaps G and B.
                rough = 1 if param["encoding"] == "srm" else 2
                packed.setdefault("Specular IOR Level", split.outputs[0])
                packed.setdefault("Metallic", split.outputs[3 - rough])
                packed.setdefault("Roughness", split.outputs[rough])
        else:
            link(tex.outputs["Color"], base.inputs[slot])
            if slot == "Diffuse" and param["use_alpha"]:
                alpha = tex.outputs["Alpha"]
    for name, socket in packed.items():
        if not base.inputs[name].is_linked:
            link(socket, base.inputs[name])
    if alpha and not base.inputs["Alpha"].is_linked:
        link(alpha, base.inputs["Alpha"])
    nodes.active = base
