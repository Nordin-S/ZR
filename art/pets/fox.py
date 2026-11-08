"""The user's Tripo fox (foxy.zip, Tripo's download as is) fixed for the companions spec's pet. Rerunnable:

    blender -b --factory-startup --python art/pets/fox.py -- fix art/pets/foxy.zip art/pets/fox.blend

Tripo's frame is kept: +X forward (the nose), +Z up, the feet on z = 0, metres, 1.0 m from nose to the tail's back.
Its auto-rig is dropped: 40 bones (the spec allows 25), many unnamed, the leg chains ending 4-6 cm under the feet,
and 4,066 of the 4,594 vertices weighted to the tail; the fox is re-rigged after these fixes. The fixes, the user's
list of 2026-11-08:

- The small extra tail: a cone pointing back out of the rump under the big tail's root (the 9 vertices Tripo's
  bone_33 drove). Cut at the rump and the hole filled.
- The big tail's chamfers: thin strips (median edge 0.7 mm, 4,564 faces under 3 mm across) between its flat facets,
  8,116 of the model's 9,236 triangles. Welding the tail's vertices within WELD leaves the facets meeting at clean
  edges; the holes the weld opens where the curl folds are filled.
- The back legs splay out ~33 degrees from the hip to the feet (y +-0.065 at the hip, +-0.17 at the feet; the front
  legs stand at +-0.07). Below the hip each slice of the leg is moved in by the splay at its height, so the legs
  stand straight under the hips with the feet where they were along the body and on the floor, and narrowed across
  by the slant's cosine so they come out no wider than they were along their own axis.

Then triangulated (the look is triangle facets with glowing edges), flat shaded, normals outward. Budget (spec, The
pet): <= 8k triangles, printed. Review renders, the fixed model by the concept:

    blender -b --factory-startup --python art/pets/fox.py -- render art/pets/foxy.zip art/pets/fox.blend <dir>
    python3 art/pets/fox.py sheet <dir> art/fox-concept.png

The rig, after the user's OK on the fixed model (2026-11-08), into the same file (a rig already there is replaced):

    blender -b --factory-startup --python art/pets/fox.py -- rig art/pets/fox.blend [<dir> for test poses]

25 bones, the spec's limit: hips, spine, chest, neck, head and an ear each, three per leg (thigh, shin and hind paw
from the hock; upper arm, forearm and front paw from the wrist) and six down the tail, named the same for every kind
of pet so clips map by name (spec, Kinds are swappable). The joints are read off the fixed model's side view on a
5 cm grid; the tail's follow its own centre line, Tripo's tail chain recentred in each cross-section, which rode high
in the lower curl. Weights are Blender's automatic (bone heat). Test poses render the rig bending each part.
"""

import os
import sys
import tempfile
import zipfile

TAIL_X = -0.06  # the tail is everything behind this
WELD = 0.006  # metres: the chamfer strips are under 3 mm across; the facets they separate are 2-6 cm
HIP_Z = 0.19  # the belly's height at the hips, where the back legs leave the body
HIP_Y = 0.065  # half the back legs' spacing at the hips, as the front legs'
SPLAY = 0.64  # the back legs' outward run per metre down from the hip (0.105 m over 0.165 m)
LEG_X = (-0.12, 0.2)  # the back legs' extent along the body
# The extra tail's cone, tip to the ring before the rump: the big tail is above it, and dips this low only further back.
EXTRA_TAIL = dict(x=(-0.08, 0.002), z=0.23, y=0.04)


def load(path):
    import bpy
    bpy.ops.wm.read_factory_settings(use_empty=True)
    folder = tempfile.mkdtemp(prefix="zr-fox-")
    with zipfile.ZipFile(path) as z:
        z.extractall(folder)
    fbx = next(os.path.join(r, f) for r, _, fs in os.walk(folder) for f in fs if f.lower().endswith(".fbx"))
    bpy.ops.import_scene.fbx(filepath=fbx)
    o = next(x for x in bpy.context.scene.objects if x.type == "MESH")
    o.parent = None
    for x in list(bpy.context.scene.objects):
        if x is not o:
            bpy.data.objects.remove(x)
    for a in list(bpy.data.armatures):
        bpy.data.armatures.remove(a)
    o.modifiers.clear()
    o.vertex_groups.clear()
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    return o


def triangles(bm):
    return sum(len(f.verts) - 2 for f in bm.faces)


def open_edges(bm):
    return sum(1 for e in bm.edges if not e.is_manifold)


def cut_extra_tail(bm):
    import bmesh
    e = EXTRA_TAIL
    cone = [v for v in bm.verts if e["x"][0] < v.co.x < e["x"][1] and v.co.z < e["z"] and abs(v.co.y) < e["y"]]
    ring = {x for v in cone for f in v.link_faces for x in f.verts} - set(cone)
    bmesh.ops.delete(bm, geom=cone, context="VERTS")
    # Only the cut's rim: the tail has open edges of its own until it's welded.
    rim = [x for x in bm.edges if x.is_boundary and all(v in ring for v in x.verts)]
    lid = bmesh.ops.holes_fill(bm, edges=rim, sides=0)["faces"]
    # A fan from the rim's centre sits flush; a beauty fill of the ring folded into a crease.
    bmesh.ops.poke(bm, faces=lid)
    print(f"fox: extra tail cut, {len(cone)} vertices")


def weld_tail(bm):
    import bmesh
    before = triangles(bm)
    tail = [v for v in bm.verts if v.co.x < TAIL_X]
    bmesh.ops.remove_doubles(bm, verts=tail, dist=WELD)
    bmesh.ops.dissolve_degenerate(bm, edges=bm.edges[:], dist=WELD / 2)
    # Faces the weld folded onto each other (an edge with 3+ faces): drop the extras, then fill what's open.
    for _ in range(3):
        crowded = [e for e in bm.edges if len(e.link_faces) > 2]
        if not crowded:
            break
        # Of each crowded edge's faces, the smallest go: they're what's left of a strip.
        doomed = set()
        for e in crowded:
            fs = sorted(e.link_faces, key=lambda f: f.calc_area())
            doomed.update(fs[:len(fs) - 2])
        bmesh.ops.delete(bm, geom=list(doomed), context="FACES_ONLY")
        loose = [v for v in bm.verts if not v.link_faces]
        bmesh.ops.delete(bm, geom=loose, context="VERTS")
    bmesh.ops.holes_fill(bm, edges=[e for e in bm.edges if e.is_boundary], sides=0)
    bmesh.ops.delete(bm, geom=[e for e in bm.edges if not e.link_faces], context="EDGES")
    print(f"fox: tail welded, {before} triangles to {triangles(bm)}, {open_edges(bm)} open edges left")


def straighten_back_legs(bm):
    from mathutils import Vector
    cos = 1 / (1 + SPLAY * SPLAY) ** 0.5
    moved = 0
    for v in bm.verts:
        x, y, z = v.co
        if not (LEG_X[0] < x < LEG_X[1]) or z >= HIP_Z or abs(y) < 0.01:
            continue
        side = 1 if y > 0 else -1
        depth = HIP_Z - z
        centre = HIP_Y + SPLAY * depth  # the leg's centre line at this height, as Tripo made it
        # Narrow only within the leg; up at the hip the slice is the body's flank, so ease it in over 4 cm.
        k = min(depth / 0.04, 1)
        width = 1 - (1 - cos) * k
        v.co = Vector((x, side * (HIP_Y + (abs(y) - centre) * width), z))
        moved += 1
    print(f"fox: back legs straightened, {moved} vertices")


def fix(zip_path, out):
    import bmesh
    import bpy
    o = load(zip_path)
    bm = bmesh.new()
    bm.from_mesh(o.data)
    print(f"fox: Tripo's mesh {triangles(bm)} triangles, {open_edges(bm)} open edges")
    cut_extra_tail(bm)
    weld_tail(bm)
    straighten_back_legs(bm)
    bmesh.ops.triangulate(bm, faces=bm.faces[:], quad_method="BEAUTY", ngon_method="BEAUTY")
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    for f in bm.faces:
        f.smooth = False
    bm.to_mesh(o.data)
    o.data.update()
    if o.data.has_custom_normals:  # Tripo's smooth normals would round off the facets
        bpy.ops.mesh.customdata_custom_splitnormals_clear()
    o.name = o.data.name = "fox"
    n = triangles(bm)
    dims = tuple(round(x, 3) for x in o.dimensions)
    print(f"fox: {n} triangles (budget 8000), {open_edges(bm)} open edges, {dims} m")
    bm.free()
    s = bpy.context.scene.unit_settings
    s.system, s.length_unit = "METRIC", "CENTIMETERS"
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(out))
    print(f"fox: {out}")


# The fox's joints in its frame (x forward, z up, metres), read off the side view; legs at +-y, left is +y.
SPINE = [("hips", (0.05, 0.25), (0.15, 0.24)), ("spine", (0.15, 0.24), (0.24, 0.245)),
         ("chest", (0.24, 0.245), (0.31, 0.26)), ("neck", (0.31, 0.26), (0.37, 0.34)),
         ("head", (0.37, 0.34), (0.50, 0.31))]
FRONT = dict(y=0.068, joints=[(0.31, 0.22), (0.265, 0.135), (0.34, 0.035), (0.39, 0.008)],
             names=("upperarm", "forearm", "frontpaw"), parent="chest")
HIND = dict(y=0.065, joints=[(0.05, 0.21), (0.035, 0.13), (-0.03, 0.155), (-0.01, 0.01)],
            names=("thigh", "shin", "hindpaw"), parent="hips")
EAR_BASE = (0.36, 0.045, 0.40)
# Tripo's tail chain (x, z), root to tip, which the tail's joints are recentred from.
TAIL_CHAIN = [(-0.01, 0.300), (-0.050, 0.309), (-0.160, 0.273), (-0.278, 0.257), (-0.384, 0.277), (-0.435, 0.352),
              (-0.412, 0.422), (-0.353, 0.470), (-0.270, 0.497), (-0.196, 0.501), (-0.125, 0.485), (-0.062, 0.442),
              (-0.012, 0.405)]
TAIL_BONES = 6


def tail_joints(mesh):
    """TAIL_BONES + 1 joints along the tail, evenly spaced, each the middle of the tail's cross-section there."""
    from mathutils import Vector
    chain = [Vector((x, 0, z)) for x, z in TAIL_CHAIN]
    tail = [v.co for v in mesh.vertices if v.co.x < TAIL_X or v.co.z > 0.33 and v.co.x < 0.05]

    def centred(p, t):
        near = [v for v in tail if abs((v - p).dot(t)) < 0.012 and (v - p).length < 0.11]
        if len(near) < 4:
            return p
        side = t.cross(Vector((0, 1, 0))).normalized()  # across the tail, in its plane
        d = [(v - p).dot(side) for v in near]
        return p + side * (min(d) + max(d)) / 2

    pts = []
    for i, p in enumerate(chain):
        t = (chain[min(i + 1, len(chain) - 1)] - chain[max(i - 1, 0)]).normalized()
        pts.append(centred(p, t) if 0 < i < len(chain) - 1 else p)
    lengths = [0]
    for a, b in zip(pts, pts[1:]):
        lengths.append(lengths[-1] + (b - a).length)
    out = []
    for k in range(TAIL_BONES + 1):
        s = lengths[-1] * k / TAIL_BONES
        j = max(i for i in range(len(lengths)) if lengths[i] <= s + 1e-9)
        j = min(j, len(pts) - 2)
        f = (s - lengths[j]) / max(lengths[j + 1] - lengths[j], 1e-9)
        out.append(pts[j].lerp(pts[j + 1], f))
    return out


def rig(blend, poses=None):
    import bpy
    from mathutils import Vector
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    o = bpy.data.objects["fox"]
    for x in [x for x in bpy.data.objects if x.type == "ARMATURE"]:
        bpy.data.objects.remove(x)
    o.parent = None
    o.modifiers.clear()
    o.vertex_groups.clear()
    arm = bpy.data.armatures.new("fox-rig")
    a = bpy.data.objects.new("fox-rig", arm)
    bpy.context.scene.collection.objects.link(a)
    bpy.context.view_layer.objects.active = a
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.edit_bones

    def bone(name, head, tail, parent=None, connect=False):
        b = eb.new(name)
        b.head, b.tail = Vector(head), Vector(tail)
        b.roll = 0
        if parent:
            b.parent = eb[parent]
            b.use_connect = connect
        return b

    for i, (name, h, t) in enumerate(SPINE):
        bone(name, (h[0], 0, h[1]), (t[0], 0, t[1]), SPINE[i - 1][0] if i else None, connect=i > 1)
    for side, sy in (("L", 1), ("R", -1)):
        for leg in (FRONT, HIND):
            js = [(x, sy * leg["y"], z) for x, z in leg["joints"]]
            for k, name in enumerate(leg["names"]):
                bone(f"{name}.{side}", js[k], js[k + 1], f"{leg['names'][k - 1]}.{side}" if k else leg["parent"], k > 0)
        ears = [v.co for v in o.data.vertices if v.co.z > 0.42 and v.co.x > 0.25 and sy * v.co.y > 0]
        tip = max(ears, key=lambda v: v.z)
        bone(f"ear.{side}", (EAR_BASE[0], sy * EAR_BASE[1], EAR_BASE[2]), tip, "head")
    js = tail_joints(o.data)
    for k in range(TAIL_BONES):
        bone(f"tail.{k + 1}", js[k], js[k + 1], f"tail.{k}" if k else "hips", k > 0)
    bpy.ops.object.mode_set(mode="OBJECT")
    print(f"fox: rig {len(arm.bones)} bones (budget 25)")
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    a.select_set(True)
    bpy.context.view_layer.objects.active = a
    bpy.ops.object.parent_set(type="ARMATURE_AUTO")
    unweighted = sum(1 for v in o.data.vertices if not any(g.weight > 0.01 for g in v.groups))
    print(f"fox: automatic weights, {unweighted} of {len(o.data.vertices)} vertices left unweighted")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(blend))
    print(f"fox: {blend}")
    if poses:
        test_poses(a, o, poses)


# Each test pose bends one part, so a bad weight shows as a tear or a part dragged along. (bone, x, y, z degrees in the
# bone's own axes: x bends it up or down, z sideways, y twists it along its length.)
POSES = {
    "rest": [],
    "crouch": [("thigh.L", 35, 0, 0), ("thigh.R", 35, 0, 0), ("shin.L", -50, 0, 0), ("shin.R", -50, 0, 0),
               ("hindpaw.L", 30, 0, 0), ("hindpaw.R", 30, 0, 0), ("upperarm.L", -30, 0, 0),
               ("upperarm.R", -30, 0, 0), ("forearm.L", 45, 0, 0), ("forearm.R", 45, 0, 0)],
    "look": [("neck", 0, 0, 30), ("head", -20, 0, 25), ("ear.L", 30, 0, 0), ("ear.R", 0, 0, -30)],
    "tail": [("tail.1", 15, 0, 25), ("tail.2", 10, 0, 20), ("tail.3", 10, 0, 20), ("tail.4", 0, 0, 20),
             ("tail.5", 0, 0, 15), ("tail.6", 0, 0, 15)],
    "stride": [("upperarm.L", -35, 0, 0), ("forearm.L", 50, 0, 0), ("frontpaw.L", -40, 0, 0), ("upperarm.R", 25, 0, 0),
               ("thigh.L", 30, 0, 0), ("thigh.R", -25, 0, 0), ("shin.R", 30, 0, 0)],
}


def test_poses(a, o, out):
    import math

    import bpy
    os.makedirs(out, exist_ok=True)
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_WORKBENCH"
    sh = scene.display.shading
    sh.light, sh.color_type = "STUDIO", "SINGLE"
    scene.render.resolution_x, scene.render.resolution_y = 900, 640
    a.show_in_front = True
    for name, rot in POSES.items():
        for pb in a.pose.bones:
            pb.rotation_mode = "XYZ"
            pb.rotation_euler = (0, 0, 0)
        for b, x, y, z in rot:
            a.pose.bones[b].rotation_euler = tuple(math.radians(v) for v in (x, y, z))
        for view, d in (("side", (0.15, -1, 0.2)), ("front", (1, -0.6, 0.35))):
            cam = camera(scene, d, (0.0, 0, 0.26), 1.25)
            scene.render.filepath = os.path.join(out, f"pose-{name}-{view}.png")
            bpy.ops.render.render(write_still=True)
            bpy.data.objects.remove(cam)


# Review renders. Clay with wireframe (Workbench, orthographic) of Tripo's model and the fixed one from four sides, and
# a preview of the look framed like the concept: Eevee, the facets an emissive orange to magenta, the edges brighter.
# The preview is for the silhouette and proportions; the look itself is made for the headset after rigging.
VIEWS = {  # direction to the camera, then the view's centre and width in metres
    "side": ((0, -1, 0), (0, 0, 0.265), 1.15),
    "front": ((1, 0, 0), (0, 0, 0.25), 0.62),
    "back": ((-1, 0, 0), (0, 0, 0.25), 0.62),
    "top": ((0, 0, 1), (0, 0, 0), 1.15),
}
FACET = ((0.50, (1.00, 0.42, 0.12)), (0.10, (1.00, 0.32, 0.30)), (-0.15, (0.95, 0.25, 0.75)),
         (-0.50, (0.75, 0.25, 1.00)))  # x along the body (nose at +0.5) to colour, after the concept


def camera(scene, direction, centre, width, ortho=True, distance=3):
    import bpy
    from mathutils import Vector
    cam = bpy.data.cameras.new("camera")
    cam.type = "ORTHO" if ortho else "PERSP"
    cam.ortho_scale = width
    cam.clip_end = 20
    o = bpy.data.objects.new("camera", cam)
    scene.collection.objects.link(o)
    scene.camera = o
    d = Vector(direction).normalized()
    o.location = Vector(centre) + d * distance
    o.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
    return o


def clay(o, scene, out, prefix):
    import bpy
    scene.render.engine = "BLENDER_WORKBENCH"
    sh = scene.display.shading
    sh.light, sh.color_type = "STUDIO", "MATERIAL"
    scene.render.resolution_x = scene.render.resolution_y = 900
    grey, ink = bpy.data.materials.new("clay"), bpy.data.materials.new("ink")
    grey.diffuse_color, ink.diffuse_color = (0.72, 0.72, 0.72, 1), (0.04, 0.04, 0.04, 1)
    o.data.materials.clear()
    o.data.materials.append(grey)
    w = o.copy()
    w.data = o.data.copy()
    w.data.materials.clear()
    w.data.materials.append(ink)
    scene.collection.objects.link(w)
    wire = w.modifiers.new("wire", "WIREFRAME")
    wire.use_even_offset = wire.use_relative_offset = False
    for name, (d, c, width) in VIEWS.items():
        wire.thickness = width * 0.0012
        cam = camera(scene, d, c, width)
        scene.render.filepath = os.path.join(out, f"{prefix}-{name}.png")
        bpy.ops.render.render(write_still=True)
        bpy.data.objects.remove(cam)
    bpy.data.objects.remove(w)


def preview(o, scene, out):
    import bpy
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x, scene.render.resolution_y = 1446, 912  # the concept's aspect, at twice its size
    scene.render.film_transparent = False
    world = bpy.data.worlds.new("night")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.012, 0.010, 0.045, 1)
    scene.world = world
    scene.view_settings.view_transform = "Standard"

    def glow(name, strength, alpha):
        m = bpy.data.materials.new(name)
        m.use_nodes = True
        nt = m.node_tree
        nt.nodes.clear()
        pos = nt.nodes.new("ShaderNodeNewGeometry")
        sep = nt.nodes.new("ShaderNodeSeparateXYZ")
        ramp = nt.nodes.new("ShaderNodeValToRGB")
        rng = nt.nodes.new("ShaderNodeMapRange")
        rng.inputs["From Min"].default_value, rng.inputs["From Max"].default_value = -0.5, 0.5
        els = ramp.color_ramp.elements
        for i, (x, rgb) in enumerate(sorted(FACET)):
            e = els[i] if i < len(els) else els.new(0)
            e.position, e.color = x + 0.5, (*rgb, 1)
        em = nt.nodes.new("ShaderNodeEmission")
        em.inputs["Strength"].default_value = strength
        tr = nt.nodes.new("ShaderNodeBsdfTransparent")
        mix = nt.nodes.new("ShaderNodeMixShader")
        mix.inputs["Fac"].default_value = alpha
        outp = nt.nodes.new("ShaderNodeOutputMaterial")
        nt.links.new(pos.outputs["Position"], sep.inputs[0])
        nt.links.new(sep.outputs["X"], rng.inputs["Value"])
        nt.links.new(rng.outputs["Result"], ramp.inputs["Fac"])
        nt.links.new(ramp.outputs["Color"], em.inputs["Color"])
        nt.links.new(tr.outputs[0], mix.inputs[1])
        nt.links.new(em.outputs[0], mix.inputs[2])
        nt.links.new(mix.outputs[0], outp.inputs["Surface"])
        m.surface_render_method = "BLENDED"
        m.use_backface_culling = False
        return m

    o.data.materials.clear()
    # Opaque here, so only the near side's edges show, as in the concept; on the headset that's the shader's job.
    o.data.materials.append(glow("facets", 0.3, 1.0))
    w = o.copy()
    w.data = o.data.copy()
    w.data.materials.clear()
    w.data.materials.append(glow("edges", 1.2, 1.0))
    scene.collection.objects.link(w)
    wire = w.modifiers.new("wire", "WIREFRAME")
    wire.thickness, wire.use_even_offset, wire.use_relative_offset = 0.0022, False, False
    # Framed like the concept: side on, head to the right, a little from the front and above.
    cam = camera(scene, (0.18, -1, 0.12), (-0.02, 0, 0.27), 0, ortho=False, distance=1.75)
    cam.data.lens = 50
    scene.render.filepath = os.path.join(out, "after-look.png")
    bpy.ops.render.render(write_still=True)


def render(zip_path, blend, out):
    import bpy
    os.makedirs(out, exist_ok=True)
    o = load(zip_path)
    clay(o, bpy.context.scene, out, "before")
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    o = bpy.data.objects["fox"]
    clay(o, bpy.context.scene, out, "after")
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    o = bpy.data.objects["fox"]
    preview(o, bpy.context.scene, out)


def sheet(out, concept):
    """One image: the concept by the preview, then before / after in clay per view, each pair cropped to one box so
    they compare at the same scale. System Python (PIL)."""
    from PIL import Image, ImageChops, ImageDraw, ImageFilter
    col = 720

    def model(im):  # where the model is: anything off the background
        diff = ImageChops.difference(im, Image.new("RGB", im.size, im.getpixel((0, 0)))).convert("L")
        return diff.point(lambda v: 255 if v > 24 else 0).getbbox()

    look = Image.open(os.path.join(out, "after-look.png")).convert("RGB")
    # The textures' glow, approximated: the edges bled softly into the dark.
    look = ImageChops.add(look, look.filter(ImageFilter.GaussianBlur(12)).point(lambda c: max(0, c - 60) * 0.7))
    rows = [[(Image.open(concept).convert("RGB"), "concept (art/fox-concept.png)"), (look, "fixed: look preview")]]
    for v in VIEWS:
        pair = [Image.open(os.path.join(out, f"{s}-{v}.png")).convert("RGB") for s in ("before", "after")]
        boxes = [model(im) for im in pair]
        m = round(0.04 * pair[0].width)
        box = (max(min(b[0] for b in boxes) - m, 0), max(min(b[1] for b in boxes) - m, 0),
               min(max(b[2] for b in boxes) + m, pair[0].width), min(max(b[3] for b in boxes) + m, pair[0].height))
        rows.append([(im.crop(box), f"{s}: {v}") for im, s in zip(pair, ("before (Tripo)", "after"))])
    tiles = []
    for row in rows:
        imgs = []
        for im, label in row:
            scale = min(col / im.width, col / im.height)
            im = im.resize((round(im.width * scale), round(im.height * scale)))
            ImageDraw.Draw(im).text((12, 10), label, fill=(255, 255, 255))
            imgs.append(im)
        h = max(i.height for i in imgs)
        tile = Image.new("RGB", (col * 2, h), (0, 0, 0))
        for i, im in enumerate(imgs):
            tile.paste(im, (i * col + (col - im.width) // 2, (h - im.height) // 2))
        tiles.append(tile)
    s = Image.new("RGB", (col * 2, sum(t.height for t in tiles)))
    y = 0
    for t in tiles:
        s.paste(t, (0, y))
        y += t.height
    path = os.path.join(out, "sheet.png")
    s.save(path)
    print(f"fox: {path}")


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    {"fix": fix, "rig": rig, "render": render, "sheet": sheet}[args[0]](*args[1:])
