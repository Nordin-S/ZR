"""The Hub's surface materials (P8): the user's picks from BlenderKit and ambientCG, turned into the tiles zr/BakedGloss
repeats over the platform under its baked light.

Run: python3 -I art/hub/materials.py (-I, since platform.py here shadows the standard library; Pillow, numpy, Blender
on PATH). Keys come from the repo's .env (BLENDERKIT_API_KEY).

1. Downloads each pick into art/hub/cache/ (gitignored: BlenderKit's free licence lets us use the assets in zr but not
   hand the files on).
2. Bakes each BlenderKit material into one repeat of its base colour, roughness, metallic, emission and
   tangent-space normal, in a background Blender (this file again, under Blender, with Python in the downloaded
   .blend files disabled).
3. Packs every material into one slice of two sheets, 4 x 2 grids that Unity imports as texture arrays:
   HubSurfacesColor.png  RGB base colour (sRGB), A roughness
   HubSurfacesData.png   RG normal (tangent space, 0.5 = flat), B metallic, A emission (how much the material's
                         own lights glow; zr/BakedGloss gives them the Hub's colour)
"""

import json
import os
import subprocess
import sys
import urllib.request
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, "../.."))
CACHE = os.path.join(HERE, "cache")
HUB = os.path.join(REPO, "quest/Assets/Environments/Hub")
SIZE = 1024
UA = {"User-Agent": "zr-asset-fetch"}

# Slices in the order the shader indexes them. (slug, BlenderKit asset id, metres one repeat spans)
SURFACES = [
    ("glossy-black-metal", "a4c10b50-2498-42b2-9ded-368ba58bba83", 7.0),  # Glossy Black Metal
    ("hexagon-floor", "570c90ae-62b2-4539-b470-eb6e2f6d5b2f", 2.0),    # Hexagon Floor Tile, Klo Works
    ("scifi-panel-15", "383a0385-a2e7-4f23-b15f-96832c7f9ac1", 2.0),   # Sci-Fi Panel 15
    ("scifi-panel-16", "4a5576ae-d79b-4cfa-935d-a99d72f3b13c", 3.0),   # Sci-Fi Panel 16
    ("brushed-black", "e20f7e83-3e97-4caa-9429-b8b99708898a", 1.0),    # Brushed black metal
    # Black Opaque Glass in the unused Metal Grate's slot: the core's rings (2026-11-04, the user's pick).
    ("black-glass", "93a259ce-bdeb-48b9-b6b5-4e9d00df1c41", 1.0),
    ("scifi-vent-3", "4b100c24-a9a2-4207-b380-5aa1aa562a2b", 3.0),     # Sci-Fi Vent3, Free poly
    ("gloss-panels", "d339bb1f-b7f5-43cc-a115-be3e9cc6495b", 3.0),     # Sci-Fi Dark Gloss Panels
]
# ambientCG (CC0), for the wear layer that art/hub/detail.py builds.
WEAR = ["Fingerprints009", "SurfaceImperfections003"]


def env():
    keys = {}
    with open(os.path.join(REPO, ".env")) as f:
        for line in f:
            if "=" in line and not line.lstrip().startswith("#"):
                k, v = line.strip().split("=", 1)
                keys[k] = v
    return keys


def get(url, headers=None):
    return urllib.request.urlopen(urllib.request.Request(url, headers={**UA, **(headers or {})}), timeout=120)


def download():
    os.makedirs(CACHE, exist_ok=True)
    auth = {"Authorization": "Bearer " + env()["BLENDERKIT_API_KEY"]}
    for slug, asset, _ in SURFACES:
        path = os.path.join(CACHE, slug + ".blend")
        if os.path.exists(path):
            continue
        found = json.load(get(f"https://www.blenderkit.com/api/v1/search/?query=asset_base_id:{base_id(asset, auth)}", auth))
        files = {f["fileType"]: f for f in found["results"][0]["files"]}
        # The 1K version where there is one: the slices are 1K anyway. Procedural ones only come as the full file.
        f = files.get("resolution_1K") or files["blend"]
        link = json.load(get(f["downloadUrl"] + "?scene_uuid=00000000-0000-0000-0000-000000000000", auth))
        with open(path + ".part", "wb") as out:
            out.write(get(link["filePath"]).read())
        os.replace(path + ".part", path)
        print("downloaded", slug, f["fileType"])
    for asset in WEAR:
        folder = os.path.join(CACHE, asset)
        if os.path.isdir(folder):
            continue
        path = folder + ".zip"
        with open(path, "wb") as out:
            out.write(get(f"https://ambientcg.com/get?file={asset}_1K-JPG.zip").read())
        os.makedirs(folder)
        with zipfile.ZipFile(path) as z:
            for name in z.namelist():
                # Only the maps, flat, under names we choose: nothing from the archive picks a path.
                if name.lower().endswith((".jpg", ".png")) and "/" not in name and ".." not in name:
                    with open(os.path.join(folder, os.path.basename(name)), "wb") as out:
                        out.write(z.read(name))
        os.remove(path)
        print("downloaded", asset)


def base_id(asset, auth):
    return json.load(get(f"https://www.blenderkit.com/api/v1/assets/{asset}/", auth))["assetBaseId"]


def bake():
    """Under Blender: each material on a plane whose UVs span one repeat, its inputs baked through an emission (the
    colour as authored, unlit) and its normal as Cycles shades it. Saved as .npy beside the .blend, linear."""
    import bpy
    import numpy as np

    sc = bpy.context.scene
    sc.render.engine = "CYCLES"
    sc.cycles.samples = 4
    sc.render.bake.margin = 0
    for o in list(sc.objects):
        bpy.data.objects.remove(o)
    bpy.ops.mesh.primitive_plane_add(size=2)
    plane = bpy.context.active_object
    img = bpy.data.images.new("bake", SIZE, SIZE, float_buffer=True)

    def run(kind):
        bpy.ops.object.bake(type=kind, normal_space="TANGENT")
        px = np.empty(SIZE * SIZE * 4, np.float32)
        img.pixels.foreach_get(px)
        return px.reshape(SIZE, SIZE, 4)[::-1, :, :3]  # Blender's rows start at the bottom

    for slug, _, _ in SURFACES:
        with bpy.data.libraries.load(os.path.join(CACHE, slug + ".blend"), link=False) as (src, dst):
            dst.materials = list(src.materials[:1])
        m = dst.materials[0]
        plane.data.materials.clear()
        plane.data.materials.append(m)
        nt = m.node_tree
        out = next(n for n in nt.nodes if n.type == "OUTPUT_MATERIAL" and n.is_active_output)
        bsdf = out.inputs["Surface"].links[0].from_node
        target = nt.nodes.new("ShaderNodeTexImage")
        target.image = img
        nt.nodes.active = target
        maps = {"normal": run("NORMAL")}
        emit = nt.nodes.new("ShaderNodeEmission")
        nt.links.new(emit.outputs["Emission"], out.inputs["Surface"])
        for name, socket in [("base", "Base Color"), ("rough", "Roughness"), ("metal", "Metallic"), ("alpha", "Alpha"),
                             ("emit", "Emission Color")]:
            s = bsdf.inputs[socket]
            for link in list(emit.inputs["Color"].links):
                nt.links.remove(link)
            if s.links:
                nt.links.new(s.links[0].from_socket, emit.inputs["Color"])
            else:
                v = s.default_value
                emit.inputs["Color"].default_value = tuple(v) if hasattr(v, "__len__") else (v, v, v, 1)
            maps[name] = run("EMIT")
        # A material that doesn't glow often leaves a white emission colour at strength 0.
        strength = bsdf.inputs["Emission Strength"]
        if not strength.links and strength.default_value == 0:
            maps["emit"][:] = 0
        np.savez(os.path.join(CACHE, slug + ".npz"), **maps)
        print("baked", slug)


def pack():
    import numpy as np
    from PIL import Image

    cols, rows = 4, 2
    # The empty slice: mid grey, rough, flat, dull.
    color = np.tile(np.array([0.2, 0.2, 0.2, 1], np.float32), (rows * SIZE, cols * SIZE, 1))
    data = np.tile(np.array([0.5, 0.5, 0, 0], np.float32), (rows * SIZE, cols * SIZE, 1))
    lum = np.array([0.2126, 0.7152, 0.0722], np.float32)
    for i, (slug, _, _) in enumerate(SURFACES):
        m = np.load(os.path.join(CACHE, slug + ".npz"))
        # Holes in a cut-out (the vent's slots) read as dark, rough and dull rather than as metal.
        solid = m["alpha"][..., :1]
        base = m["base"] * solid
        rough = 1 - (1 - np.clip(m["rough"][..., 0], 0, 1)) * solid[..., 0]
        metal = m["metal"][..., 0] * solid[..., 0]
        emit = np.clip(m["emit"] @ lum, 0, 1) * solid[..., 0]
        r, c = divmod(i, cols)
        at = np.s_[r * SIZE:(r + 1) * SIZE, c * SIZE:(c + 1) * SIZE]
        # sRGB-encoded, as Unity reads a colour texture; alpha stays linear.
        srgb = np.where(base <= 0.0031308, base * 12.92, 1.055 * np.power(np.clip(base, 0.0031308, None), 1 / 2.4) - 0.055)
        color[at] = np.dstack([srgb, rough])
        data[at] = np.dstack([m["normal"][..., 0], m["normal"][..., 1], metal, emit])
        print(f"{slug}: base {base.mean():.3f}, rough {rough.mean():.2f}, metallic {metal.mean():.2f}, "
              f"emissive {(emit > 0.1).mean() * 100:.0f}% of the tile")
    for name, sheet in [("HubSurfacesColor", color), ("HubSurfacesData", data)]:
        Image.fromarray(np.uint8(np.clip(sheet, 0, 1) * 255 + 0.5), "RGBA").save(os.path.join(HUB, name + ".png"))
    print("packed")


if __name__ == "__main__":
    if "bpy" in sys.modules:
        bake()
    else:
        download()
        # -Y: the downloaded files run no Python of their own.
        subprocess.run(["blender", "-b", "-Y", "--factory-startup", "-P", os.path.abspath(__file__)], check=True)
        pack()
