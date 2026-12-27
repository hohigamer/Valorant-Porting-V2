"""Sprays: a plane sized to the PNG, with a transparent material."""
import os
import time

import bpy

from ..spray_geometry import spray_plane_vertices
from ..utils import Log
from .assets import resolve_asset_path
from .options import _Context
from .part_materials import _use_blended_surface
from .scene import _finalize, prepare_collection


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
