"""iris's motion capture (avatar spec, The body, Animation): stretches of CMU Motion Capture Database takes (BVH, the
cgspeed conversion; free to use, not to resell) made into one FBX with a take per clip, for Unity's Humanoid
retargeting to play on her. Unity bakes the root's travel and turn into the pose and blends each loop's end into its
start (ZrAvatarImport), so nothing here retargets or loops: it only cuts, scales and exports. Rerunnable:

    blender -b --factory-startup --python art/avatar/mocap.py -- <folder of CMU .bvh files> [out.fbx]

The BVHs come from the CMU mirror at github.com/una-dinosauria/cmu-mocap (data/<subject>/<take>.bvh). Each clip was
picked by its stick figure over time and its root's travel per second (2026-11-13).
"""

import os
import sys

HEIGHT = 1.7  # metres: the takes scaled to iris's height, so the root's height matches hers
FPS = 30  # the takes are 120 fps; every fourth frame is plenty for an idle
# name: (take, start s, end s)
CLIPS = {
    # 82_08 "stand still": calm standing, a slight sway, arms relaxed at the sides (1-7.5 s: before it walks off).
    "idle": ("82_08", 1.0, 7.5),
}
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "quest", "Assets", "Avatar", "Clips.fbx")


def main(folder, out=OUT):
    import bpy
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    sc.render.fps = FPS
    rig = None
    for name, (take, start, end) in CLIPS.items():
        before = set(bpy.data.objects)
        bpy.ops.import_anim.bvh(filepath=os.path.join(folder, take + ".bvh"), global_scale=1.0, frame_start=0,
                                use_fps_scale=True, update_scene_fps=False, update_scene_duration=False,
                                rotate_mode="NATIVE", axis_forward="-Z", axis_up="Y")
        new = next(o for o in bpy.data.objects if o not in before)
        action = new.animation_data.action
        action.name = name
        # Only this stretch: the FBX export bakes an action over its manual frame range.
        action.use_frame_range = True
        action.frame_start, action.frame_end = start * FPS, end * FPS
        if rig is None:
            rig = new
            rig.name = "cmu"
        else:
            rig.animation_data.action = None
            rig.animation_data_create()
            track = rig.animation_data.nla_tracks.new()
            track.strips.new(name, 0, action)
            bpy.data.objects.remove(new)
    # Scaled to her height: the rest skeleton's head above its toes.
    bones = rig.data.bones
    tall = (rig.matrix_world @ bones["Head"].tail_local).z - min((rig.matrix_world @ b.head_local).z for b in bones)
    k = HEIGHT / tall
    rig.scale = [s * k for s in rig.scale]
    bpy.ops.object.select_all(action="DESELECT")
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    bpy.ops.export_scene.fbx(filepath=os.path.abspath(out), use_selection=True, object_types={"ARMATURE"},
                             apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                             add_leaf_bones=False, bake_anim=True, bake_anim_use_all_actions=True,
                             bake_anim_use_nla_strips=False, bake_anim_force_startend_keying=True,
                             bake_anim_simplify_factor=0)
    print(f"mocap: {', '.join(CLIPS)} from CMU, scaled x{k:.4f} to {HEIGHT} m, into {os.path.normpath(out)}")


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:]
    main(*args)
