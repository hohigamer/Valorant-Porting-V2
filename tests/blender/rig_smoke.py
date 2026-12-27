"""Headless Tasty checks. Optionally pass a local PSK after -- to inspect its skeleton."""
import sys
from pathlib import Path

import bpy
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
import valorant_rig as rig


def make_armature():
    if "--" in sys.argv:
        from valorant_porting.io_import_scene_unreal_psa_psk_400 import pskimport
        pskimport(sys.argv[sys.argv.index("--") + 1], bImportmesh=False,
                  bReorientBones=True, bScaleDown=True)
        return next(obj for obj in bpy.data.objects if obj.type == "ARMATURE")
    data = bpy.data.armatures.new("Fixture")
    obj = bpy.data.objects.new("Fixture", data)
    bpy.context.collection.objects.link(obj)
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    bones = data.edit_bones

    def add(name, parent, loc):
        bone = bones.new(name)
        bone.head = loc
        bone.tail = Vector(loc) + Vector((0, 0, 0.05))
        bone.parent = bones.get(parent)

    add("Root", "", (0, 0, 0.03))
    bones["Root"].roll = 0.4
    parent = "Root"
    for i, name in enumerate(("Splitter", "Pelvis", "Spine1", "Spine2", "Spine3", "Spine4", "Neck", "Head")):
        add(name, parent, (0, 0, 0.8 + i * 0.12))
        parent = name
    for side, sign in [("L_", 1), ("R_", -1)]:
        parent = "Spine4"
        for i, name in enumerate(("Clavicle", "Shoulder", "Elbow", "Hand")):
            add(side+name, parent, (sign*(0.1+i*0.18), 0.05 if i == 2 else 0, 1.43))
            parent = side+name
        parent = "Pelvis"
        for i, name in enumerate(("Hip", "Knee", "Foot", "Toe")):
            add(side+name, parent, (sign*0.1, (0, -0.07, 0, -0.14)[i], (0.85, 0.48, 0.08, 0.02)[i]))
            parent = side+name
    add("Skeleton_Helper", "Root", (0, 0, 0.5))
    bpy.ops.object.mode_set(mode="OBJECT")
    return obj


arm = make_armature()
bpy.context.view_layer.objects.active = arm
bpy.ops.object.mode_set(mode="EDIT")
edit = arm.data.edit_bones
for i in range(60):
    name = ("Eyebrow", "Eyelid", "Cheek", "Nose", "UpperLip", "OralInner", "Nasal", "Zygo")[i % 8]
    bone = edit.new(f"Fixture_{name}_{i}")
    bone.parent = edit["Head"]
    bone.head = edit["Head"].head + Vector((i / 1000, 0, 0))
    bone.tail = bone.head + Vector((0, 0.005, 0))
bpy.ops.object.mode_set(mode="OBJECT")
before = {b.name: (b.parent.name if b.parent else None, b.use_deform) for b in arm.data.bones}
rig.apply_rig(arm)
bpy.context.view_layer.update()
assert arm.data.get("is_tasty")
count = len(arm.animation_data.drivers)
rig.apply_rig(arm)
assert len(arm.animation_data.drivers) == count
for name, original in before.items():
    bone = arm.data.bones[name]
    assert original == (bone.parent.name if bone.parent else None, bone.use_deform), name
    if name.startswith("Fixture_"):
        assert "Face" in bone.collections and arm.pose.bones[name].custom_shape, name
root = arm.pose.bones["Root"]
shape = root.custom_shape
assert shape.name == "CTRL_Root" and not root.use_custom_shape_bone_size
scale = root.custom_shape_scale_xyz.x
coords = [root.bone.matrix_local @ (root.custom_shape_rotation_euler.to_matrix() @ (v.co * scale)
          + root.custom_shape_translation) for v in shape.data.vertices]
error = max(abs(v.z) for v in coords)
assert error < 1e-5, error
for name in ("Pelvis", "Spine1", "Spine2", "Spine3", "Spine4", "Neck", "Head"):
    pose = arm.pose.bones.get(name)
    if pose:
        assert pose.custom_shape.name.startswith("CTRL_Spine")
        assert abs(pose.y_axis.z) > 0.9999, name
for side in "LR":
    for finger in ("Thumb", "Index", "Middle", "Ring", "Pinky"):
        prefix = f"{side}_{finger}"
        if prefix + "3" not in arm.data.bones:
            continue
        control = arm.pose.bones[f"{finger.lower()}_control_{side.lower()}"]
        assert control.custom_shape.name.startswith("CTRL_Finger_Rotation")
        for i in (1, 2):
            segment = arm.data.bones[prefix + str(i)]
            child = arm.data.bones[prefix + str(i+1)]
            assert (segment.tail_local - child.head_local).length < 1e-5
        assert arm.data.bones[prefix + "3"].length < 0.04001
    for lid in ("Up", "Bot"):
        bone = arm.data.bones.get(f"{side}_Eyelid_{lid}_Mid")
        if bone:
            assert bone.length < 0.05
for pose in arm.pose.bones:
    for constraint in pose.constraints:
        target = getattr(constraint, "subtarget", "")
        assert not target or target in arm.data.bones, (pose.name, target)
assert not arm.data.collections["Extra"].is_visible
assert {"Base", "Rig", "Face", "Twist", "Dynamic", "Deform"} <= set(arm.data.collections.keys())
for driver in arm.animation_data.drivers:
    assert driver.driver.is_valid, driver.data_path
for side in ("L", "R"):
    for limb, joint in (("hand", "Elbow"), ("leg", "Knee")):
        key = f"use_ik_{limb}_{side.lower()}"
        joint_bone = arm.pose.bones[f"{side}_{joint}"]
        for ik, pole in ((0.0, True), (1.0, False), (1.0, True)):
            arm[key] = ik
            arm["use_pole_targets"] = pole
            arm.update_tag()
            bpy.context.view_layer.update()
            assert joint_bone.constraints["IK w/ Pole"].influence == ik * pole
            assert joint_bone.constraints["IK w/o Pole"].influence == ik * (not pole)
print(f"PASS Tasty - {len(before)} bones preserved, ground error {error:.2g}, {count} drivers")


if "--" not in sys.argv:
    from math import pi
    from unittest.mock import patch
    from valorant_porting import importer

    def create_fixture(ctx, path):
        parent = make_armature()
        mesh = bpy.data.objects.new("Child", bpy.data.meshes.new("Child"))
        bpy.context.collection.objects.link(mesh)
        mesh.parent = parent
        return parent

    def views():
        return [(space.shading.type, tuple(space.region_3d.view_location),
                 space.region_3d.view_distance, tuple(space.region_3d.view_rotation))
                for screen in bpy.data.screens for area in screen.areas
                for space in area.spaces if space.type == "VIEW_3D" and space.region_3d]

    initial = views()
    assert initial, "No viewport available for the view preservation test"
    for kind, mode in (("Character", "Normal"), ("Character", "Tasty"), ("Prop", "Normal"), ("Weapon", "Normal")):
        payload = dict(Data=dict(Name=kind + mode, Type=kind, Parts=[dict(MeshPath="Fixture")]),
                       Settings=dict(RigType=mode), AssetsRoot="")
        with patch.object(importer.parts, "import_mesh", create_fixture):
            task = importer.run_import(payload, importer.options_from_scene(None))
            try:
                while True:
                    next(task)
            except StopIteration as done:
                assert not done.value.errors, done.value.errors
        root = bpy.context.view_layer.objects.active
        assert root.type == "ARMATURE" and root.location.length == 0
        assert views() == initial
        if kind == "Character":
            assert root["vp_character_rig"] == mode
            assert root.rotation_mode == "XYZ"
            assert (Vector(root.rotation_euler) - Vector((0, 0, -pi/2))).length < 1e-6
            assert (root.scale - Vector((.81,) * 3)).length < 1e-6
            child = next(obj for obj in root.children if obj.type == "MESH")
            assert child.matrix_basis.is_identity
            assert (child.matrix_world @ Vector((1, 0, 0)) - Vector((0, -.81, 0))).length < 1e-5
        else:
            assert root.matrix_basis.is_identity
        print("PASS parent transforms and preserved viewport", kind, mode)

    # Bone size: the importer scales bone length, except for Tasty characters whose rig relies on it.
    assert importer._bone_scale({}, "Weapon") == 1
    assert importer._bone_scale({"BoneSize": 200}, "Weapon") == 2
    assert importer._bone_scale({"BoneSize": 200, "RigType": 1}, "Prop") == 2
    assert importer._bone_scale({"BoneSize": 200, "RigType": "Tasty"}, "Character") == 1
    assert importer._bone_scale({"BoneSize": "big"}, "Weapon") == 1
    assert importer._bone_scale({"BoneSize": 1e9}, "Weapon") == 5

    import struct
    import tempfile
    from valorant_porting.io_import_scene_unreal_psa_psk_400 import pskimport

    def chunk(name, size, items):
        return struct.pack("20s3i", name, 0, size, len(items)) + b"".join(items)

    bones = [struct.pack("64s3i7f16x", name.encode(), 0, 0, parent, 0, 0, 0, 1, *pos)
             for name, parent, pos in (("root", 0, (0, 0, 0)), ("a", 0, (0, 0, 20)), ("b", 1, (0, 0, 20)))]
    psk = Path(tempfile.mkdtemp()) / "Bones.psk"
    psk.write_bytes(chunk(b"ACTRHEAD", 0, []) + chunk(b"REFSKELT", 120, bones))
    lengths = []
    for scale in (1.0, 2.0):
        assert pskimport(str(psk), bImportmesh=False, fBoneScale=scale) is not False
        armature = bpy.context.view_layer.objects.active
        lengths.append([bone.length for bone in armature.data.bones])
    assert all(abs(big - 2 * small) < 1e-5 for small, big in zip(*lengths)), lengths
    print("PASS bone size", lengths[0][0], "->", lengths[1][0])
