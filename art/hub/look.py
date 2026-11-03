"""The Hub path-traced from the look views (`dev.sh look blender`): what the platform's geometry and materials make in
Cycles, with reflections and light the headset can only approximate. Next to the editor's and the Quest's captures it
tells apart a design problem (this render misses the reference too) from a Quest approximation problem (only the
bake and zr/BakedGloss miss it).

    blender -b art/hub/hub.blend --python art/hub/look.py -- <views file> <out dir> [samples]

Never saves hub.blend: the platform is rebuilt with its real materials in memory only (build(), then surfaces() on
each baked object, the state bake() starts from).
"""

import fnmatch
import math
import sys

import bpy
from mathutils import Vector

REPO = "/home/naqstt/Work/repos/zr"
PIXELS_PER_DEGREE = 16.5  # ZrLook.PixelsPerDegree: the Quest 2's sharpness
ASPECT = 16 / 9


def views(path):
    out = []
    for raw in open(path):
        f = raw.split("#")[0].split()
        if len(f) >= 7:
            out.append((f[0], *map(float, f[1:7])))
    return out


def gpu():
    prefs = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA"):
        try:
            prefs.compute_device_type = kind
        except TypeError:
            continue
        prefs.get_devices()
        devices = [d for d in prefs.devices if d.type == kind]
        if devices:
            for d in prefs.devices:
                d.use = d.type == kind
            return kind
    return "CPU"


def render(sc, views_file, out, samples=256, scale=1.0, view="Standard"):
    """Renders each view of `views_file` from scene `sc` into <out>/<view>.png; `scale` shrinks the headset's
    sharpness for quick studies."""
    device = gpu()
    sc.cycles.device = "GPU" if device != "CPU" else "CPU"
    sc.cycles.samples = samples
    sc.cycles.use_denoising = True
    # Standard: no tone mapping, as on the Quest (no post-processing), so what is brighter than white clips the same
    # way. AgX for form studies, where clipped strips would hide the shapes.
    sc.view_settings.view_transform = view
    sc.view_settings.look = "None"
    sc.view_settings.exposure = 0
    cam_data = bpy.data.cameras.get("Look") or bpy.data.cameras.new("Look")
    cam_data.sensor_fit = "VERTICAL"
    cam_data.clip_start = 0.05
    cam = bpy.data.objects.get("Look") or bpy.data.objects.new("Look", cam_data)
    if cam.name not in sc.collection.objects:
        sc.collection.objects.link(cam)
    sc.camera = cam
    for name, x, y, z, yaw, pitch, fov in views(views_file):
        # Unity (x, y, z) is Blender (x, z, y): the FBX export's axis change, then Unity's 180 degree turn of the
        # platform. Unity's yaw turns from +z toward +x and positive pitch looks down.
        cam.location = (x, z, y)
        yw, pt = math.radians(yaw), math.radians(pitch)
        forward = Vector((math.sin(yw) * math.cos(pt), math.cos(yw) * math.cos(pt), -math.sin(pt)))
        cam.rotation_euler = forward.to_track_quat("-Z", "Y").to_euler()
        cam_data.angle_y = math.radians(fov)
        h = round(fov * PIXELS_PER_DEGREE * scale)
        sc.render.resolution_y = h
        sc.render.resolution_x = round(h * ASPECT)
        sc.render.resolution_percentage = 100
        sc.render.image_settings.file_format = "PNG"
        sc.render.filepath = f"{out}/{name}.png"
        bpy.ops.render.render(write_still=True)
        print(f"zr look: {name} rendered on {device}", flush=True)


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    views_file, out = args[0], args[1]
    samples = int(args[2]) if len(args) > 2 else 256
    platform = {"__name__": "platform"}
    exec(open(f"{REPO}/art/hub/platform.py").read(), platform)
    platform["build"]()
    for pattern, _, _ in platform["BAKED"]:
        for obj in bpy.data.objects:
            if fnmatch.fnmatchcase(obj.name, pattern):
                platform["surfaces"](obj)
    sc = bpy.data.scenes["Platform"]
    bpy.context.window.scene = sc
    render(sc, views_file, out, samples)


if __name__ == "__main__":
    main()
