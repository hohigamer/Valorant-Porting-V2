"""Import local-space motion onto an existing PSK armature, without importing another mesh."""
import gzip
import math
import struct
from pathlib import Path

import bpy
from mathutils import Matrix, Quaternion, Vector

_TRANSFORM = struct.Struct("<10f")


def selected_rig():
    def resolve(obj):
        if not obj:
            return None
        return obj if obj.type == "ARMATURE" else obj.find_armature()

    active = bpy.context.active_object
    rig = resolve(active) if active and active.select_get() else None
    if not rig:
        choices = {arm for obj in bpy.context.selected_objects if (arm := resolve(obj))}
        if len(choices) != 1:
            raise ValueError("Select one character armature or its bound mesh in Blender, then retry.")
        rig = choices.pop()
    if rig.mode == "EDIT":
        raise ValueError("Leave Edit Mode before importing an animation.")
    if rig.animation_data and rig.animation_data.use_tweak_mode:
        raise ValueError("Leave NLA Tweak Mode before importing an animation.")
    return rig


def read_clip(root, relative):
    folder = (Path(root) / "Animations").resolve()
    file = (Path(root) / relative).resolve()
    if file.parent != folder or file.suffix != ".vpanim":
        raise ValueError("Expected an animation in the exported Animations folder.")
    with gzip.open(file, "rb") as stream:
        magic, count, frames, fps = struct.unpack("<4sIIf", stream.read(16))
        if magic != b"VPA1" or not 0 < count <= 4096 or not 0 < frames <= 100000 or not 0 < fps <= 1000:
            raise ValueError("Invalid animation header.")
        if count * frames > 10000000:
            raise ValueError("Animation exceeds the sample limit.")
        bones = []
        for i in range(count):
            length, = struct.unpack("<H", stream.read(2))
            name = stream.read(length).decode("utf8")
            parent, tracked = struct.unpack("<i?", stream.read(5))
            if not -1 <= parent < i:
                raise ValueError("Invalid animation hierarchy.")
            rest = _TRANSFORM.unpack(stream.read(_TRANSFORM.size))
            keys = stream.read(frames * _TRANSFORM.size) if tracked else None
            if tracked and len(keys) != frames * _TRANSFORM.size:
                raise ValueError("Incomplete animation tracks.")
            bones.append((name, parent, rest, keys))
        if stream.read(1):
            raise ValueError("Extra animation data.")
    return frames, fps, bones


def curves_for(action, rig):
    if bpy.app.version >= (4, 4, 0):
        slot = action.slots.new("OBJECT", rig.name)
        strip = action.layers.new("Motion").strips.new(type="KEYFRAME")
        return strip.channelbags.new(slot).fcurves, slot
    return action.fcurves, None


def write_keys(curves, pb, times, values):
    # Keep successive rotations in the same quaternion hemisphere.
    previous = None
    for _, q, _ in values:
        if previous is not None and previous.dot(q) < 0:
            q.negate()
        previous = q
    for col, prop in enumerate(("location", "rotation_quaternion", "scale")):
        for axis in range(len(values[0][col])):
            path = pb.path_from_id(prop)
            curve = curves.new(path, index=axis)
            points = curve.keyframe_points
            pairs = [(t, row[col][axis]) for t, row in zip(times, values)]
            if not all(math.isfinite(v) for _, v in pairs):
                raise ValueError("Non-finite animation value on " + pb.name)
            points.add(len(pairs))
            points.foreach_set("co", [x for pair in pairs for x in pair])
            for point in points:
                point.interpolation = "LINEAR"
            curve.update()


def local_keys(bone, rest, parent_rotation, keys):
    # Blender rest axes include PSK reorientation and Tasty's edited roll.
    # Express the UE local delta in this particular bone's rest coordinate system.
    rest_rotation = Quaternion(rest[3:7])
    source_to_bone = bone.matrix_local.to_quaternion().inverted() @ parent_rotation
    end = (source_to_bone @ rest_rotation).inverted()
    origin = Vector(rest[:3])
    for raw in _TRANSFORM.iter_unpack(keys):
        loc = source_to_bone @ (Vector(raw[:3]) - origin)
        rot = (source_to_bone @ Quaternion(raw[3:7]) @ end).normalized()
        scale = Vector(tuple(raw[i] / rest[i] if abs(rest[i]) > 1e-7 else 1 for i in (7, 8, 9)))
        yield loc, rot, scale


def align_controls(rig, channels, frames):
    """Bake matching IK targets and poles alongside FK, without changing the evaluated FK pose."""
    bones = rig.data.bones
    chains = []
    for side in ("l", "r"):
        for limb, upper, middle in (("hand", "Shoulder", "Elbow"), ("foot", "Hip", "Knee")):
            ctrl = f"ik_{limb}_{side}"
            fk = f"fk_{limb}_{side}"
            pole = f"ik_{limb}_pole_{side}"
            names = (side.upper()+"_"+upper, side.upper()+"_"+middle, fk, ctrl, pole)
            if fk in channels and all(name in bones for name in names):
                chains.append(names)
    output = {name: [] for chain in chains for name in chain[3:]}
    rest = {b.name: b.matrix_local.copy() for b in bones}
    inverse = {n: m.inverted_safe() for n, m in rest.items()}
    for frame in range(frames):
        cache = {}

        def world(name):
            if name not in cache:
                parent = bones[name].parent
                m = rest[name]
                if parent:
                    m = world(parent.name) @ inverse[parent.name] @ m
                if name in channels:
                    m = m @ Matrix.LocRotScale(*channels[name][frame])
                cache[name] = m
            return cache[name]

        def basis(name, pose):
            parent = bones[name].parent
            if parent:
                pose = rest[parent.name] @ world(parent.name).inverted_safe() @ pose
            return (inverse[name] @ pose).decompose()

        for first, second, fk, ctrl, pole in chains:
            target = world(fk)
            output[ctrl].append(basis(ctrl, target @ inverse[fk] @ rest[ctrl]))
            a, b, c = world(first).translation, world(second).translation, target.translation
            axis = (c - a).normalized()
            bend = b - a - axis * (b - a).dot(axis)
            if bend.length < .0001:
                bend = rest[pole].translation - rest[second].translation
            pole_pose = world(pole).copy()
            pole_pose.translation = b + bend.normalized() * max(.25, (c - a).length)
            output[pole].append(basis(pole, pole_pose))
    channels.update(output)


def apply(payload, result):
    rig = selected_rig()
    data = payload["Data"]
    single = data.get("PoseFrame") is not None
    frames, fps, bones = read_clip(payload["AssetsRoot"], data["AnimationPath"])
    if single and frames != 1:
        raise ValueError("Pose must contain exactly one frame.")
    tasty = bool(rig.data.get("is_tasty") or rig.get("vp_tasty_rig_applied"))
    lookup = {b.name.casefold(): b for b in rig.data.bones}
    aliases = {f"{s}_{part}": f"fk_{part.lower()}_{s.lower()}" for s in "LR" for part in ("Hand", "Foot")}
    world_rest = []
    channels = {}
    yield .1, "Matching rest poses"
    for i, (name, parent, rest, keys) in enumerate(bones):
        parent_q = world_rest[parent] if parent >= 0 else Quaternion()
        world_rest.append(parent_q @ Quaternion(rest[3:7]))
        if keys is None:
            continue
        target = aliases.get(name, name) if tasty else name
        bone = lookup.get(target.casefold())
        if bone is None:
            continue
        channels[bone.name] = list(local_keys(bone, rest, parent_q, keys))
        if i % 64 == 0:
            yield .1 + .32*i/len(bones), "Retargeting " + name
    if not channels or not any(n.casefold() not in {"skeleton", "root", "camera_01"} for n in channels):
        raise ValueError("This clip has no matching character tracks on the selected armature.")
    if tasty:
        yield .45, "Aligning Tasty hand, foot and pole controls"
        align_controls(rig, channels, frames)

    scene = bpy.context.scene
    first = scene.frame_current if single else scene.frame_start
    step = scene.render.fps / scene.render.fps_base / fps
    times = [first + i*step for i in range(frames)]
    label = data["Name"] + (f' · Pose {data["PoseFrame"]}' if single else "")
    action = bpy.data.actions.new(label)
    try:
        curves, slot = curves_for(action, rig)
        for i, (name, values) in enumerate(channels.items()):
            write_keys(curves, rig.pose.bones[name], times, values)
            if i % 48 == 0:
                yield .5 + .45*i/len(channels), "Writing " + name
        action["vp_source_fps"] = fps
        action["vp_source_frames"] = frames
        if single:
            action["vp_pose_frame"] = data["PoseFrame"]
        anim = rig.animation_data_create()
        old = anim.action
        if old:
            old.use_fake_user = True
        anim.action = action
        if slot:
            anim.action_slot = slot
        for name in channels:
            rig.pose.bones[name].rotation_mode = "QUATERNION"
        if tasty:
            for limb in ("hand", "leg", "fingers"):
                for side in ("l", "r"):
                    rig[f"use_ik_{limb}_{side}"] = 0.0
            rig.update_tag()
        if not single:
            scene.frame_end = max(scene.frame_end, math.ceil(times[-1]))
        scene.frame_set(first)
        bpy.context.view_layer.update()
        result.motion = f"{frames} frame(s) on {rig.name}" + (" · Tasty FK" if tasty else " · FK")
    except Exception:
        if not action.users:
            bpy.data.actions.remove(action)
        raise
