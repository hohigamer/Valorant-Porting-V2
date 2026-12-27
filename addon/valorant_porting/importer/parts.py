"""Characters, weapons and props: mesh parts, their materials, attachments and the character rig."""
import os
import time
from math import radians

import bpy

from ..io_import_scene_unreal_psa_psk_400 import psaimport
from ..utils import Log
from .assets import ensure_shaders, import_mesh
from .maps import _run_map_import
from .options import ImportResult, _Context
from .part_materials import import_material
from .rig import _apply_tasty_rig, _is_tasty_rig
from .scene import _constrain, _finalize, prepare_collection
from .spray import _run_spray_import


def _import_part(ctx, part, mat_type):
    """Generator: imports one mesh part and builds its materials."""
    imported = import_mesh(ctx, part.get("MeshPath"))
    if imported is None:
        return None

    mesh = imported.children[0] if imported.type == "ARMATURE" and imported.children else imported
    if mat_type == "Prop":
        imported.location = (0.0, 0.0, 0.0)
    bpy.context.view_layer.objects.active = mesh
    ctx.result.meshes += 1

    if ctx.opts.build_materials:
        for key in ("Materials", "OverrideMaterials", "StyleMaterials"):
            for material in part.get(key) or []:
                index = material.get("SlotIndex")
                label = material.get("MaterialName") or "material"
                yield ctx.step(f"Material {label}")
                if index is None or index >= len(mesh.material_slots):
                    continue
                try:
                    import_material(ctx, mesh.material_slots[index], material, mat_type)
                except Exception as exc:
                    ctx.result.errors.append(f"{label}: {exc}")
                    Log.error(f"Material '{label}' failed: {exc}")

        # The first character slot is often the diffuse-only eye overlay.
        def surface_score(slot):
            tree = getattr(slot.material, "node_tree", None)
            base = tree and tree.nodes.get("VP Base Material")
            if not base:
                return (0, False)
            return (sum(s.is_linked for s in base.inputs if s.name in
                        ("Diffuse", "Normals", "SpecularMasks", "M", "Roughness", "Metallic")),
                    "hair" not in slot.material.name.casefold())

        if mesh.material_slots:
            mesh.active_material_index = max(range(len(mesh.material_slots)),
                                             key=lambda i: surface_score(mesh.material_slots[i]))
    return {"Attachments": part.get("Attatchments") or [], "Parent": imported, "Mesh": mesh, "Name": part.get("MeshName")}


def _run_import(payload, opts):
    started = time.time()
    data = payload.get("Data") or {}
    name = data.get("Name") or "Unnamed"
    mat_type = data.get("Type")
    parts = data.get("Parts") or []

    result = ImportResult(name, mat_type)
    ctx = _Context(payload, opts, result)
    ctx.total = 2 + sum(
        1 + sum(len(p.get(k) or []) for k in ("Materials", "OverrideMaterials", "StyleMaterials"))
        for p in parts)

    Log.information(f"Received import for {mat_type}: {name}")
    yield 0.0, f"Preparing {name}"

    if bpy.context.object is not None and bpy.context.object.mode != "OBJECT":
        try:
            bpy.ops.object.mode_set(mode="OBJECT")
        except RuntimeError:
            pass

    if mat_type == "Map":
        return (yield from _run_map_import(payload, opts, result, started))
    if mat_type == "Spray":
        return (yield from _run_spray_import(payload, opts, result, started))

    try:
        if mat_type != "Prop":
            ensure_shaders()
        collection = prepare_collection(name, opts.collection_mode)
        result.collection = collection.name
    except Exception as exc:
        result.errors.append(str(exc))
        Log.error(f"Could not prepare import: {exc}")
        result.seconds = time.time() - started
        return result

    imported_parts = []
    for index, part in enumerate(parts, start=1):
        yield ctx.step(f"Mesh {index}/{len(parts)}")
        try:
            imported = yield from _import_part(ctx, part, mat_type)
        except Exception as exc:
            result.errors.append(f"Part {index}: {exc}")
            Log.error(f"Part {index} failed: {exc}")
            continue
        if imported is not None:
            imported_parts.append(imported)

    yield ctx.step("Attaching parts")
    # Attachments name the part they hang, not the Blender object: the mesh file, and so the
    # object, has no LOD suffix, and an earlier import of the same mesh takes the plain name.
    by_part = {part["Name"]: part["Parent"] for part in imported_parts if part.get("Name")}
    for imported in imported_parts:
        parent_obj = imported["Parent"]
        for attachment in imported["Attachments"]:
            child_name = attachment.get("AttatchmentName")
            if child_name is None:
                continue
            child_obj = by_part.get(child_name)
            if child_obj is None:
                result.warnings.append(f"Attachment '{child_name}' not found")
                continue
            try:
                _constrain(child_obj, parent_obj, attachment.get("BoneName"),
                           attachment.get("Offset"), attachment.get("Rotation"))
            except Exception as exc:
                result.warnings.append(f"Attachment '{child_name}': {exc}")

        if collection not in parent_obj.users_collection:
            collection.objects.link(parent_obj)

    roots = [part["Parent"] for part in imported_parts]
    if mat_type == "Character":
        armatures = []
        seen_armatures = set()
        for root in roots:
            candidates = [root, *getattr(root, "children_recursive", ())]
            for candidate in candidates:
                if candidate.type == "ARMATURE" and candidate not in seen_armatures:
                    armatures.append(candidate)
                    seen_armatures.add(candidate)

        if ctx.payload_settings.get("ImportAnimations"):
            animation_folder = ctx.payload_settings.get("AnimationFolder") or ""
            if os.path.isdir(animation_folder):
                armature = armatures[0] if armatures else None
                if armature is not None:
                    yield ctx.step("Importing animations")
                    for filename in sorted(os.listdir(animation_folder)):
                        if not filename.lower().endswith(".psa"):
                            continue
                        try:
                            psaimport(os.path.join(animation_folder, filename),
                                      context=bpy.context, oArmature=armature,
                                      bFilenameAsPrefix=True, bActionsToTrack=True,
                                      bScaleDown=True)
                        except Exception as exc:
                            result.warnings.append(f"Animation '{filename}' failed: {exc}")
                else:
                    result.warnings.append("No imported character armature was available for animations")
            else:
                result.warnings.append("Animation folder not found")

        rig_setting = ctx.payload_settings.get("RigType", 0)
        is_tasty = _is_tasty_rig(rig_setting)
        rig_name = "Tasty" if is_tasty else "Normal"
        if is_tasty and not armatures:
            result.errors.append("Tasty rig could not be applied: the imported character has no armature")
        for armature in armatures:
            if is_tasty:
                try:
                    _apply_tasty_rig(armature)
                except Exception as exc:
                    result.errors.append(f"Tasty rig on '{armature.name}': {exc}")
                    Log.error(f"Tasty rig failed on '{armature.name}': {exc}")
                    try:
                        if bpy.context.object is not None and bpy.context.object.mode != "OBJECT":
                            bpy.ops.object.mode_set(mode="OBJECT")
                    except RuntimeError:
                        pass
                    continue
            armature["vp_character_rig"] = rig_name

        # The agent is the first exported part. Keep the transform on its parent
        # armature after rig generation, leaving mesh locals and tool rigs alone.
        if roots and roots[0].type == "ARMATURE":
            agent = roots[0]
            agent.location = (0.0, 0.0, 0.0)
            agent.rotation_mode = "XYZ"
            agent.rotation_euler = (0.0, 0.0, radians(-90))
            agent.scale = (0.81, 0.81, 0.81)
            bpy.context.view_layer.update()

    yield ctx.step("Finishing")
    try:
        _finalize(ctx, collection, roots)
    except Exception as exc:
        result.warnings.append(f"Post-import step failed: {exc}")
        Log.warning(f"Post-import step failed: {exc}")

    result.seconds = time.time() - started
    Log.information(f"Imported {name}: {result.summary()}")
    return result
