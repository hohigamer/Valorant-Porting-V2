"""Paths inside AssetsRoot, and the meshes and textures exported by the app."""
import os

import bpy

from .. import materials
from ..io_import_scene_unreal_psa_psk_400 import pskimport
from ..utils import Log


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


def ensure_shaders():
    materials.ensure_groups()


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
