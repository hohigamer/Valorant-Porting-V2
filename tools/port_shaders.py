"""Extract the FortnitePorting shader graphs without rebuilding nodes.
Run from the repo root with Blender 5.x -b --factory-startup -P tools/port_shaders.py -- <FortnitePorting checkout>.
"""
from pathlib import Path
import re
import sys

import bpy

source = Path(sys.argv[-1]) / "plugins/Blender/fortnite_porting/data/fortnite_porting_materials.blend"
target = Path(__file__).resolve().parents[1] / "addon/valorant_porting/VP_Materials.blend"
roots = ["FPv4 " + name for name in ("Material Build", "Base Material", "Skin", "Hair", "Glass", "Vector4")]
with bpy.data.libraries.load(str(source), link=False) as (library, loaded):
    assert set(roots) <= set(library.node_groups)
    loaded.node_groups = roots.copy()


def vp_name(name):
    return re.sub(r"\bFP(?:v\d+)?\b", "VP", name, flags=re.I)


def visit(tree):
    if tree in groups:
        return
    groups.add(tree)
    tree.name = vp_name(tree.name)
    for node in tree.nodes:
        node.name = vp_name(node.name)
        node.label = vp_name(node.label)
        if node.type == "TEX_IMAGE" and node.image:
            assert node.image.packed_file, node.image.name
            node.image.filepath_raw = "//" + node.image.name
        if node.type == "GROUP":
            visit(node.node_tree)


groups = set()
for tree in loaded.node_groups:
    visit(tree)
for tree in groups:
    assert not any(n.type == "UNDEFINED" for n in tree.nodes)
    print(tree.name, len(tree.nodes), len(tree.links))
bpy.data.libraries.write(str(target), groups, fake_user=True, compress=True)
