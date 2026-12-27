"""Entry point of an import received from the app."""
import bpy

from .. import materials
from ..utils import Log
from .links import _linked_images, _watch_images, _watches
from .options import ImportResult
from .parts import _run_import


def run_import(payload, opts):
    data = payload.get("Data") or {}
    if data.get("Type") == "Animation":
        from .. import animation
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
