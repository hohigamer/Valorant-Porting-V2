"""Linked textures: images reloaded when the app writes them again."""
import os

import bpy

from .. import materials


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
