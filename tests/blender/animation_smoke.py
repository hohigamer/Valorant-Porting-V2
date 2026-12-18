"""Run in background Blender after WorkspaceChecks --animations. Uses a skeleton only."""
import json
import sys
import tempfile
from pathlib import Path

import bpy
from mathutils import Matrix

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
import valorant_rig
from valorant_porting import animation, importer

def fixture(mode):
    return json.loads((Path(tempfile.gettempdir()) / ("vp-check-" + mode + ".json")).read_text(encoding="utf8"))

def run(payload):
    task = importer.run_import(payload, importer.options_from_scene(None))
    try:
        while True:
            next(task)
    except StopIteration as stop:
        return stop.value

def read(payload):
    return animation.read_clip(payload["AssetsRoot"], payload["Data"]["AnimationPath"])

full, pose = fixture("full"), fixture("pose")
frames, fps, tracks = read(full)
n, _, single = read(pose)
assert n == 1 and frames > 50 and len(tracks) == len(single)
for (_, _, _, track), (_, _, _, key) in zip(tracks, single):
    if track:
        assert track[50*40:51*40] == key
print("PASS pose contains only the exact source frame")
bpy.ops.object.select_all(action="DESELECT")
assert "Select" in run(full).errors[0]
print("PASS no selection")
root = Path(full["AssetsRoot"]) / "ShooterGame/Content/Characters/Wushu/S0/3P/Models"
psk = next(root.glob("TP_Wushu_S0_Skelmesh.psk*"))
importer.pskimport(str(psk), bImportmesh=False, bReorientBones=True, bScaleDown=True)
rig = next(o for o in bpy.data.objects if o.type == "ARMATURE")
bpy.context.view_layer.objects.active = rig
rig.select_set(True)
scene = bpy.context.scene
scene.render.fps = round(fps)
scene.render.fps_base = 1
joints = ("Head", "Pelvis", "L_Hand", "R_Hand", "L_Foot", "R_Foot")
def positions():
    return {name: rig.pose.bones[name].head.copy() for name in joints}
def test(tasty):
    if tasty:
        rig.animation_data.action = None
        for pb in rig.pose.bones:
            pb.matrix_basis = Matrix.Identity(4)
        valorant_rig.apply_rig(rig)
    result = run(full)
    assert result.status == "OK", result.errors
    action = rig.animation_data.action
    assert action["vp_source_frames"] == frames
    start = positions()
    scene.frame_set(scene.frame_start + 50)
    expected = positions()
    assert max((expected[k]-start[k]).length for k in joints) > .0001
    scene.frame_set(23)
    result = run(pose)
    assert result.status == "OK", result.errors
    assert action.use_fake_user and rig.animation_data.action != action
    assert tuple(rig.animation_data.action.frame_range) == (23, 23)
    assert max((positions()[k]-expected[k]).length for k in joints) < .001
    if tasty:
        for side in "lr":
            for limb in ("hand", "foot"):
                assert (rig.pose.bones[f"ik_{limb}_{side}"].head - expected[side.upper()+"_"+limb.title()]).length < .005
        for side in "lr":
            rig["use_ik_hand_"+side] = 1.
            rig["use_ik_leg_"+side] = 1.
        rig.update_tag()
        bpy.context.view_layer.update()
        print("IK switch errors", {k:(expected[k]-positions()[k]).length for k in joints})
        for side in "lr":
            rig["use_ik_hand_"+side] = 0.
            rig["use_ik_leg_"+side] = 0.
        rig.update_tag()
        bpy.context.view_layer.update()
    print("PASS", "Tasty" if tasty else "Normal", result.summary())
    return expected

normal = test(False)
tasty = test(True)
print("differences", {k:(normal[k]-tasty[k]).length for k in joints})
assert max((normal[k]-tasty[k]).length for k in joints)<.015
print("PASS FK alignment")
