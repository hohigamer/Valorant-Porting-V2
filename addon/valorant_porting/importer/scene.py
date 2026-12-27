"""Target collection, attachment constraints and the selection left after an import."""
import bpy
from mathutils import Matrix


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
