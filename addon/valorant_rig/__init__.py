"""Valorant input adapter for FortnitePorting's TastyImportContext."""
from math import radians
from pathlib import Path
import re

import bpy
from mathutils import Matrix, Vector
from .tasty_context import TastyImportContext
from .tasty_op import TASTY_PT_RigSettings

bl_info = {
    "name": "Valorant Rig", "author": "Valorant Porting V2 contributors, FortnitePorting",
    "version": (2, 0, 0), "blender": (4, 2, 0), "category": "Rigging",
}

BONE_MAP = {
    "root": "Root", "pelvis": "Pelvis",
    "spine_01": "Spine1", "spine_02": "Spine2",
    "spine_03": "Spine3", "spine_04": "Spine4",
    "neck_01": "Neck", "head": "Head", "C_jaw": "Jaw",
}
for side in ("L", "R"):
    s = side.lower()
    for fp, vp in {
        "clavicle": "Clavicle", "upperarm": "Shoulder",
        "lowerarm": "Elbow", "hand": "Hand", "thigh": "Hip",
        "calf": "Knee", "foot": "Foot", "ball": "Toe",
    }.items():
        BONE_MAP[f"{fp}_{s}"] = f"{side}_{vp}"
    for finger in ("thumb", "index", "middle", "ring", "pinky"):
        if finger != "thumb":
            BONE_MAP[f"{finger}_metacarpal_{s}"] = f"{side}_{finger.title()}0"
        for i in (1, 2, 3):
            BONE_MAP[f"{finger}_0{i}_{s}"] = f"{side}_{finger.title()}{i}"
    BONE_MAP[f"{side}_eye"] = f"{side}_Eyeball"
    for lid, vp in (("upper", "Up"), ("lower", "Bot")):
        BONE_MAP[f"{side}_eye_lid_{lid}_mid"] = f"{side}_Eyelid_{vp}_Mid"

FACE = re.compile("eye|brow|cheek|lip|chin|nose|nasal|tongue|teeth|jaw|lowerface|mouth|oral|zygo|forehead|nostril|facial|scar", re.I)


def load_widgets():
    # Preserve unrelated objects with matching names, including older VP widgets.
    widgets = {o.get("vp_fp_widget"): o for o in bpy.data.objects if o.get("vp_fp_widget")}
    folder = Path(__file__).parent / "data"
    legacy = bpy.app.version < (5, 0, 0)
    for path in ((folder / "legacy",) if legacy else (folder, folder / "legacy")):
        with bpy.data.libraries.load(str(path / "fortnite_porting_data.blend")) as (src, dst):
            names = [n for n in src.objects if n.startswith("CTRL_") and n not in widgets
                     and (legacy or path == folder or n == "CTRL_Pole")]
            dst.objects = names.copy()
        for name, obj in zip(names, dst.objects):
            obj["vp_fp_widget"] = name
            widgets[name] = obj
    if legacy:
        # The 4.x library has one shared pole widget for both arms and legs.
        widgets.setdefault("CTRL_Pole_Arm", widgets["CTRL_Pole"])
        widgets.setdefault("CTRL_Pole_Leg", widgets["CTRL_Pole"])
    return widgets


def prepare_hand_axes(bones, side):
    # The PSK's mirrored +/-X is Tasty's local Y. The optional PSK
    # reorientation already swaps X/Y but leaves the palm roll reversed.
    sign = 1 if side == "l" else -1
    for finger in ("index", "middle", "ring", "pinky", "thumb"):
        chain = [bones.get(f"{finger}_{i:02}_{side}") for i in (1, 2, 3)]
        if not all(chain):
            continue
        first, second, tip = chain
        direction = second.head - first.head
        reoriented = abs(first.y_axis.dot(direction)) > abs(first.x_axis.dot(direction))
        # Retain the authored bend of the last phalanx. The PSK importer's
        # generic leaf length extends well past the fingertip.
        tip_axis = tip.y_axis.copy() if reoriented else sign * tip.x_axis
        tip.tail = tip.head + tip_axis * min(tip.length, second.length, 0.04)
        meta = bones.get(f"{finger}_metacarpal_{side}")
        if meta:
            chain.insert(0, meta)
        for bone, child in zip(chain, chain[1:]):
            axis = -bone.z_axis
            bone.tail = child.head
            bone.align_roll(axis)
        tip.align_roll(second.z_axis)

    hand = bones[f"hand_{side}"]
    middle = bones.get(f"middle_01_{side}")
    if middle:
        hand.tail = middle.head
        hand.align_roll(middle.z_axis)


def prepare_rest_axes(data):
    # Match the master skeleton's local axes using Blender edit-bone operations.
    bpy.ops.object.mode_set(mode="EDIT")
    bones = data.edit_bones
    root = bones["root"]
    length = root.length
    root.head = (0, 0, 0)
    root.tail = (0, 0, length)
    root.roll = 0
    # CTRL_Spine lies in local XZ. Use the Tasty torso frame (+Y up,
    # +X forward) even when PSK chose a child off the vertical chain.
    for name in ("pelvis", "spine_01", "spine_02", "spine_03", "spine_04", "neck_01", "head"):
        bone = bones.get(name)
        if bone:
            bone.tail = bone.head + Vector((0, 0, bone.length))
            bone.align_roll(Vector((-1, 0, 0)))
    for s in ("l", "r"):
        prepare_hand_axes(bones, s)
        for parent, child, axis in (
            ("upperarm", "lowerarm", (0, 0, 1 if s == "l" else -1)),
            ("lowerarm", "hand", (0, 0, 1 if s == "l" else -1)),
            ("thigh", "calf", (-1, 0, 0)),
            ("calf", "foot", (-1, 0, 0)),
            ("foot", "ball", (0, 0, 1) if s == "l" else (-1, 0, 0)),
        ):
            bone = bones[f"{parent}_{s}"]
            bone.tail = bones[f"{child}_{s}"].head
            bone.align_roll(Vector(axis))
    bpy.ops.object.mode_set(mode="OBJECT")


def group_face_details(data):
    face = data.collections["Face"]
    # Keep eye targets, lids, jaw and the main expression handles visible.
    primary = re.compile(
        r"M_(?:UpperLip|LowerLip|Chin|Nose)|"
        r"[LR]_(?:Brow_(?:In|Mid|Out)_01|CheekUp_Mid|LipCorner|"
        r"(?:Upper|Lower)Lip_Mid_01|Eyelid_(?:Up|Bot)_Mid|Eyeball|ScarMid)"
    )
    detail = [b for b in face.bones if b.name.startswith(("M_", "L_", "R_", "Up_", "Bot_"))
              and not primary.fullmatch(b.name)]
    if detail:
        group = (data.collections.new("Face Details", parent=face) if bpy.app.version >= (4, 1, 0)
                 else data.collections.new("Face Details"))
        for bone in detail:
            group.assign(bone)
            face.unassign(bone)
        group.is_visible = False


def apply_rig(armature):
    data = armature.data
    if data.get("is_tasty") or armature.get("vp_tasty_rig_applied"):
        return
    required = {"Root", "Pelvis", "Head", "Neck", "Spine1"}
    required.update(f"{s}_{part}" for s in "LR" for part in
                    ("Shoulder", "Elbow", "Hand", "Hip", "Knee", "Foot", "Toe"))
    missing = required.difference(data.bones.keys())
    if missing:
        raise ValueError("Missing Valorant bones: " + ", ".join(sorted(missing)))
    aliases = {k: v for k, v in BONE_MAP.items() if v in data.bones}
    for bone in data.bones:
        match = re.fullmatch(r"([LR])_(Shoulder|Elbow|Hip|Knee)_(?:Twst|Twist)(\d+)", bone.name)
        if match:
            side, part, index = match.groups()
            limb = {"Shoulder": "upperarm", "Elbow": "lowerarm", "Hip": "thigh", "Knee": "calf"}[part]
            aliases[f"{limb}_twist_{int(index):02}_{side.lower()}"] = bone.name
    if set(aliases).intersection(data.bones.keys()):
        raise ValueError("Conflicting Tasty bone names on armature")
    widgets = load_widgets()
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    bpy.ops.object.select_all(action="DESELECT")
    bpy.context.view_layer.objects.active = armature
    armature.select_set(True)
    for group in list(data.collections):
        if group.name in {"Layer 1", "Unused bones", "No children"}:
            data.collections.remove(group)
    for name, original in aliases.items():
        data.bones[original].name = name
    # Saved PSKs can face +X. Build in Fortnite's -Y space, then restore it.
    lateral = data.bones["upperarm_l"].head_local - data.bones["upperarm_r"].head_local
    basis = Matrix.Rotation(radians(-90 if lateral.y > 0 else 90), 4, "Z") if abs(lateral.y) > abs(lateral.x) else Matrix.Identity(4)
    data.transform(basis)
    try:
        prepare_rest_axes(data)
        faces = {b.name for b in data.bones["head"].children_recursive if FACE.search(b.name)}
        context = TastyImportContext()
        context.scale = 0.01  # PSK importer already uses bScaleDown=True
        context.options = {"UseDynamicBoneShape": True}
        context.create_tasty_rig(armature, faces, widgets)
    finally:
        if armature.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        data.transform(basis.inverted())
        for name, original in aliases.items():
            data.bones[name].name = original
    group_face_details(data)
    data["is_tasty"] = True
    armature["vp_tasty_revision"] = 2
    armature["vp_tasty_rig_applied"] = True
    armature.show_in_front = True
    bpy.context.view_layer.update()


class ValorantRigApply(bpy.types.Operator):
    bl_idname = "valorant_rig.apply"
    bl_label = "Apply Valorant Tasty Rig"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return context.object and context.object.type == "ARMATURE"

    def execute(self, context):
        apply_rig(context.object)
        return {"FINISHED"}


class VP_PT_TastySettings(TASTY_PT_RigSettings):
    bl_idname = "VP_PT_tasty_settings"
    bl_category = "Valorant"


def register():
    bpy.utils.register_class(ValorantRigApply)
    bpy.utils.register_class(VP_PT_TastySettings)


def unregister():
    bpy.utils.unregister_class(VP_PT_TastySettings)
    bpy.utils.unregister_class(ValorantRigApply)
