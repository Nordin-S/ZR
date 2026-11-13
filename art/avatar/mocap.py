"""iris's walk (avatar spec, The body, Animation), from Quaternius' Universal Animation Library (CC0; the free
Standard set, opengameart.org/content/universal-animation-library): quest/Assets/Avatar/Clips/UAL1.fbx with a take per
clip, for Unity's Humanoid retargeting to play on her. Unity bakes the root's travel and turn into the pose
(ZrAvatarImport), so nothing here retargets or loops: it only picks, names and exports.

Her standing clips come from Rokoko's mocap instead (art/avatar/rokoko.py): the library's idles and gestures read as a
game's (a wide stance, clenched fists), and the user found its idle poor (2026-11-13). The free mocap has no plain walk,
so this one stays. The pack's own Unity FBX reads wrong in Unity (its takes play as a T-pose), so the clips go through
Blender, as the avatar does, from its Unreal FBX (its glTF has Rigify's bone names). Rerunnable:

    blender -b --factory-startup --python art/avatar/mocap.py -- <AL_Standard.fbx> [out folder]
"""

import os
import sys

# Her name for a clip: (pack, the pack's name).
CLIPS = {
    "walk": (1, "Walk_Formal_Loop"),
}
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "quest", "Assets", "Avatar", "Clips")


def export(pack, path, out):
    import bpy
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path)
    rig = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    for o in list(bpy.data.objects):
        if o is not rig:
            bpy.data.objects.remove(o)
    theirs = {a.name.split("|")[-1]: a for a in bpy.data.actions}
    keep = set()
    for name, (p, their) in CLIPS.items():
        if p == pack:
            theirs[their].name = name
            keep.add(theirs[their])
    for action in list(bpy.data.actions):
        if action not in keep:
            bpy.data.actions.remove(action)
    rig.animation_data_create()
    for track in list(rig.animation_data.nla_tracks):
        rig.animation_data.nla_tracks.remove(track)
    rig.animation_data.action = None
    # The bones at rest (Quaternius' T-pose), not left in the last pose imported: Unity builds the clips' Humanoid
    # avatar from the file's pose, and from any other the clips read as nonsense on her.
    for bone in rig.pose.bones:
        bone.matrix_basis.identity()
    rig.name = f"ual{pack}"
    bpy.ops.object.select_all(action="DESELECT")
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    os.makedirs(out, exist_ok=True)
    fbx = os.path.join(out, f"UAL{pack}.fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, object_types={"ARMATURE"},
                             apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                             add_leaf_bones=False, bake_anim=True, bake_anim_use_all_actions=True,
                             bake_anim_use_nla_strips=False, bake_anim_force_startend_keying=True,
                             bake_anim_simplify_factor=0)
    return f"{fbx}: {', '.join(sorted(a.name for a in keep))}"


def main(ual1, out=OUT):
    print("mocap: " + os.path.normpath(export(1, ual1, os.path.abspath(out))))


if __name__ == "__main__":
    main(*sys.argv[sys.argv.index("--") + 1:])
