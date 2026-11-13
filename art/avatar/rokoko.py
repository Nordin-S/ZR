"""iris's motion-captured takes (avatar spec, The body, Animation): the Rokoko free mocap pack takes she plays, copied
out of the pack's zip into quest/Assets/Avatar/Clips/Rokoko/ as they are. ZrAvatarImport cuts each into her clips (which
seconds of which take) and retargets them to her as Humanoid; no Blender pass, as Unity reads both of the pack's
skeletons (Mixamo's and HumanIK's) as they come. Chosen 2026-11-13, after the user found the Quaternius idle poor too:
natural, unhurried capture of a person standing, unlike the game packs' poses.

The pack (Rokoko_Free_Mocap_FBX_263.zip, free from rokoko.com with an account; royalty-free in projects, not to be
redistributed as a pack) stays out of the repo (art/avatar/, untracked); only these takes go in.

    python3 -I art/avatar/rokoko.py <Rokoko_Free_Mocap_FBX_263.zip>
"""
import os
import sys
import zipfile

REPO = "/home/naqstt/Work/repos/zr"
OUT = REPO + "/quest/Assets/Avatar/Clips/Rokoko"
TAKES = [
    "Rokoko Studio (Mocap)/IdlesMocapPack_noFACE/Regular_Light_mixamo.fbx",
    "Rokoko Studio (Mocap)/IdlesMocapPack_noFACE/Light_mixamo.fbx",
    "Rokoko Studio (Mocap)/RokokoTVContest_MocapAssets/ClassicTV_Shots/Mixamo/Shrugging_mixamo.fbx",
    "Rokoko Studio Legacy Mocap (older)/Movement/Idle_LookingAround_HUMANIK_769.fbx",
    "Rokoko Studio Legacy Mocap (older)/Movement/Idle_LookingAround02_HUMANIK_769.fbx",
    "Rokoko Studio Legacy Mocap (older)/Movement/Idle_Pointing_HUMANIK_769.fbx",
    "Rokoko Studio Legacy Mocap (older)/Movement/Idle_Conversation_Loop_HUMANIK_769_segment-2.fbx",
]

if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    with zipfile.ZipFile(sys.argv[1]) as z:
        for take in TAKES:
            with z.open(take) as src, open(os.path.join(OUT, os.path.basename(take)), "wb") as dst:
                dst.write(src.read())
    print(f"rokoko: {len(TAKES)} takes into {OUT}")
