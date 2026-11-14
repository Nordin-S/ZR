"""Quaternius's fox (Ultimate Animated Animal Pack, CC0: art/pets/quaternius/, the user's download, 2026-11-14) as takes
for art/pets/mocap.py: each of its actions sampled into the joints the dog motion capture gives, by the dog's names,
so fox.py `mocap` retargets them onto the pet as it does the dog's. Its clips are hand keyed for a fox, where the dog
capture is a dog; the user picked its walk over the captured one and its sniffing, eating and leaping, which the
capture has none of. Run from Blender on the pack's Fox.blend (in its Blends zip):

    blender -b <Blends/Fox.blend> --python art/pets/quaternius.py -- <the dog's BVH folder>

writes Q_<action>.npz into that folder, beside the dog's takes, for mocap.CLIPS to name.

The pack's fox faces -Y with Z up, 5.6 units from nose to tail; the capture's frame is Y up, centimetres. Scaled so its
hips stand HIPS m up, a red fox's (where the dog's are 0.47), so the retarget neither speeds its clips up nor slows
them, as it does the dog's by the two animals' heights.
"""

import os
import sys

HIPS = 0.38
# Keyed on the spot, a planted paw sliding back under the body: moved on at that speed, as the capture's dog moves, so
# the retarget finds its paws planted and the clip's speed.
IN_PLACE = ("Walk", "Gallop")
TOES = ("LeftHand_end", "RightHand_end", "LeftFoot_end", "RightFoot_end")
# The dog's joint: the pack's bone and which end of it (its rotation is the bone's either way).
JOINTS = {"Hips": ("Back", "head"), "Spine": ("Torso", "head"), "Spine1": ("Torso2", "head"),
          "Neck": ("Neck2", "head"), "Head": ("Head", "head")}
for side, s in (("Left", "L"), ("Right", "R")):
    JOINTS.update({f"{side}Arm": (f"FrontUpperLeg.{s}", "head"), f"{side}Hand": (f"FrontLowerLeg.{s}", "tail"),
                   f"{side}Hand_end": (f"FF.{s}", "tail"), f"{side}UpLeg": (f"BackLeg.{s}", "head"),
                   f"{side}Foot": (f"BackUpperLeg.{s}", "tail"), f"{side}Foot_end": (f"FFB.{s}", "tail")})


def main(out):
    import bpy
    import numpy as np
    scene = bpy.context.scene
    a = next(o for o in scene.objects if o.type == "ARMATURE")
    a.animation_data.action = None
    for pb in a.pose.bones:
        pb.matrix_basis.identity()
    bpy.context.view_layer.update()
    k = HIPS / (a.matrix_world @ a.pose.bones["Back"].head).z
    # Blender's Z up to the capture's Y up: x stays, y is z, z is -y.
    to = np.array([[1.0, 0, 0], [0, 0, 1], [0, -1, 0]])
    for act in bpy.data.actions:
        a.animation_data.action = act
        f0, f1 = (int(round(x)) for x in act.frame_range)
        rot = {j: [] for j in JOINTS}
        pos = {j: [] for j in JOINTS}
        for f in range(f0, f1 + 1):
            scene.frame_set(f)
            for j, (bone, end) in JOINTS.items():
                pb = a.pose.bones[bone]
                m = a.matrix_world @ pb.matrix
                r = np.array(m.to_3x3().normalized())
                p = np.array(a.matrix_world @ (pb.head if end == "head" else pb.tail))
                rot[j].append(to @ r)
                pos[j].append(to @ p * k * 100)  # centimetres, as the capture's
        if act.name in IN_PLACE:
            # Facing -Y in the capture's frame is +Z (y is z, z is -y): the paw lowest each frame, its speed along it.
            toes = np.array([pos[t] for t in TOES])  # (4, n, 3)
            low = np.argmin(toes[:, :, 1], axis=0)
            v = np.gradient(toes[:, :, 2], axis=1) * scene.render.fps
            speed = -float(np.median(v[low, np.arange(len(low))]))
            for j in JOINTS:
                for i, p in enumerate(pos[j]):
                    p[2] += speed * i / scene.render.fps
            print(f"quaternius: {act.name} keyed on the spot, moved on at {speed / 100:.3f} m/s")
        path = os.path.join(out, f"Q_{act.name}.npz")
        np.savez(path, dt=1 / scene.render.fps, **{f"{j}.rot": np.array(rot[j]) for j in JOINTS},
                 **{f"{j}.pos": np.array(pos[j]) for j in JOINTS})
        print(f"quaternius: {path}, {f1 - f0 + 1} frames")


if __name__ == "__main__":
    main(sys.argv[sys.argv.index("--") + 1])
