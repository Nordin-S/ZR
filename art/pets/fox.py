"""The user's Tripo fox (foxy.zip, Tripo's download as is) fixed for the companions spec's pet. Rerunnable:

    blender -b --factory-startup --python art/pets/fox.py -- fix art/pets/foxy.zip art/pets/fox.blend

Tripo's frame is kept: +X forward (the nose), +Z up, the feet on z = 0, metres, 1.0 m from nose to the tail's back.
Its auto-rig is dropped: 40 bones (the spec allows 29), many unnamed, the leg chains ending 4-6 cm under the feet,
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

29 bones, the spec's limit: hips, spine, chest, neck, head and an ear each, four per leg (thigh, shin, the hind paw from
the hock to the ball of the foot and its toes; upper arm, forearm, the front paw from the wrist to the ball and its
toes) and six down the tail, named the same for every kind of pet so clips map by name (spec, Kinds are swappable).
The toes are their own bone so they lie flat on the floor while the paw above them tilts: as one bone from wrist or
hock to the toes' tip, a sitting fox's hind toes pointed 4.5 cm into the floor. The joints are read off the fixed model's side view on a
5 cm grid; the tail's follow its own centre line, Tripo's tail chain recentred in each cross-section, which rode high
in the lower curl. Weights are Blender's automatic (bone heat). Test poses render the rig bending each part.

The clips (spec, Animation), baked into the same file as one action each, after the rig. Most are the dog motion
capture retargeted (art/pets/mocap.py: where to get it, and how), from its folder of BVH takes; the rest are made by
hand (CLIPS, below). A list of names bakes only those:

    blender -b --factory-startup --python art/pets/fox.py -- mocap art/pets/fox.blend <bvh dir> [<dir> [walk,...]]
    blender -b --factory-startup --python art/pets/fox.py -- clips art/pets/fox.blend [<dir> [sleep,...]]
    blender -b --factory-startup --python art/pets/fox.py -- frames art/pets/fox.blend <dir> [walk,...]
    python3 art/pets/fox.py clip-sheet <dir>

With a dir, every other frame of each clip is rendered side on and from above (frames renders the clips already
baked), and clip-sheet makes a GIF per clip and view and one sheet. Each clip prints how far its legs reach for their
feet (1.00 straight).
"""

import math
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
# Per leg: the shoulder or hip, elbow or knee, wrist or hock, the ball of the foot (where the toes bend, read off the
# paws' side view) and the toes' tip.
FRONT = dict(y=0.068, joints=[(0.31, 0.22), (0.265, 0.135), (0.33, 0.06), (0.35, 0.016), (0.39, 0.008)],
             names=("upperarm", "forearm", "frontpaw", "fronttoes"), parent="chest")
HIND = dict(y=0.065, joints=[(0.05, 0.21), (0.035, 0.13), (-0.03, 0.155), (-0.045, 0.035), (-0.005, 0.009)],
            names=("thigh", "shin", "hindpaw", "hindtoes"), parent="hips")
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
        # Every bone's X axis across the body (to the fox's right), so X bends it in the side view, Z sideways and
        # Y twists it, the same for each bone: +X turns the tip from forward towards up.
        d = b.tail - b.head
        b.align_roll(Vector((-d.z, 0, d.x)))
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
    print(f"fox: rig {len(arm.bones)} bones (budget 29)")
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
# bone's own axes: +x turns its tip from forward towards up, z sideways, y twists it along its length.)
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


# The clips made by hand (spec, Animation), the ones the dog motion capture has no take for: asleep, the accents and the
# layers (art/pets/mocap.py and mocap() below make the rest: standing, walking, trotting, sitting, lying and the moves
# between them). Named the same for every kind of pet. Each is a function of time giving a pose: the hips
# moved (dx, dz metres in the fox's frame), bones turned (x, y, z degrees, as the test poses) and each foot placed
# (dx, dz metres from where it stands, and the paw's angle in degrees: the line from the toes up to the wrist or hock
# turned about the toes, + towards the back: a front paw lies flat at about +25, a hind one at +80). Feet are solved by IK, so they stay planted where a clip puts them while
# the body moves, then baked to plain bone keys; a foot given as None is posed by its bones' rotations instead.
FPS = 30
# The lowest a knee and an elbow may be (metres, their joint's centre): the leg's own thickness round it.
KNEE_ABOVE = {"hind": 0.05, "front": 0.025}
EASE = 5
FOLD_NEAR = 0.03  # m: hip to hock (or shoulder to wrist) under which its direction leans to the fold's
FOLDED = (0.3, 0.6)  # hip to hock (or shoulder to wrist) over the leg's length: folded below, open above
KNEE_OUT, KNEE_SHORT = math.pi / 2, 0.03  # it swings out fully (to the side) once it would be this far under
# leg: (upper, lower, paw, toes)
LEGS = {f"{leg}.{side}": tuple(f"{n}.{side}" for n in d["names"])
        for leg, d in (("front", FRONT), ("hind", HIND)) for side in "LR"}
# The tail's bones' directions at rest in the side view, degrees from forward towards up, unwrapped down the chain
# (it curls back over itself); clips() checks them against the rig.
TAIL_REST = (-168.7, -177.5, -228.1, -315.8, -357.3, -390.5)


def zero(v):
    return None if v is None else {} if isinstance(v, dict) else tuple(0 for _ in v) if isinstance(v, tuple) else 0


def lerp(a, b, f):
    if a is None or b is None:
        return a if f < 0.5 else b
    if isinstance(a, dict):
        return {k: lerp(a.get(k, zero(b.get(k))), b.get(k, zero(a.get(k))), f) for k in set(a) | set(b)}
    if isinstance(a, tuple):
        return tuple(lerp(x, y, f) for x, y in zip(a, b))
    return a + (b - a) * f


def add(*ps):
    """Poses summed, part by part: a base pose and the motion on top of it."""
    def two(a, b):
        if a is None or b is None:
            return None
        if isinstance(a, dict):
            return {k: two(a[k], b[k]) if k in a and k in b else a.get(k, b.get(k)) for k in set(a) | set(b)}
        if isinstance(a, tuple):
            return tuple(x + y for x, y in zip(a, b))
        return a + b
    out = {}
    for p in ps:
        out = two(out, p)
    return out


def keys(t, ks):
    """The pose at t from (time, pose) keys, eased in and out between them, held past the ends."""
    if t <= ks[0][0]:
        return ks[0][1]
    for (t0, p0), (t1, p1) in zip(ks, ks[1:]):
        if t <= t1:
            f = (t - t0) / (t1 - t0)
            return lerp(p0, p1, f * f * (3 - 2 * f))
    return ks[-1][1]


def wave(t, period, phase=0):
    import math
    return math.sin(2 * math.pi * (t / period + phase))


def tail_sway(t, period, amp, lag=0.08, lift=0):
    """Side to side, each bone a little behind the one before, so it travels down the tail."""
    return {f"tail.{k}": (lift, 0, amp * (0.6 + 0.1 * k) * wave(t, period, -lag * k)) for k in range(1, TAIL_BONES + 1)}


def tail_line(*angles, side=(0,) * TAIL_BONES, pitch=0):
    """The tail laid out by each bone's direction in the side view (-180 straight back, -135 back and down), with
    sideways turns, under hips pitched by pitch: rotations relative to each bone's parent, so it blends from rest."""
    rot, before = {}, 0
    for k, (a, rest) in enumerate(zip(angles, TAIL_REST)):
        change = a - pitch - rest
        rot[f"tail.{k + 1}"] = (change - before, 0, side[k])
        before = change
    return rot


def breathe(t, period=3.2, depth=1.0):
    return {"hips": (0, 0.0015 * depth * wave(t, period)),
            "rot": {"chest": (0.8 * depth * wave(t, period, 0.1), 0, 0), "neck": (-0.5 * depth * wave(t, period), 0, 0)}}


# Held poses the clips are made of.
# Asleep, curled up: the body bent round to the left, the head down on the floor looking back along the left side, the
# ears back, the tail wrapped forward round the left to the nose; the legs tucked under by their bones, as the body
# bends out of their plane.
TUCK = {"upperarm": (-35, 0, 0), "forearm": (-125, 0, 0), "frontpaw": (60, 0, 0),
        "thigh": (70, 0, 0), "shin": (-95, 0, 0), "hindpaw": (100, 0, 0)}
SLEEP = {"hips": (0, -0.15), "feet": {leg: None for leg in LEGS},
         "rot": {"spine": (0, 0, 25), "chest": (0, 0, 25), "neck": (-35, 0, 55), "head": (-20, 0, 30),
                 "ear.L": (-30, 0, 0), "ear.R": (-30, 0, 0),
                 **{f"{b}.{side}": r for b, r in TUCK.items() for side in "LR"},
                 **tail_line(-160, -180, -180, -180, -180, -180, side=(0, 30, 45, 50, 50, 45))}}
BOW = {"hips": (-0.01, -0.02), "feet": {"front.L": (0.07, 0, 25), "front.R": (0.07, 0, 25)},
       "rot": {"hips": (-16, 0, 0), "spine": (-4, 0, 0), "chest": (-6, 0, 0), "neck": (22, 0, 0), "head": (5, 0, 0),
               "ear.L": (10, 0, 0), "ear.R": (10, 0, 0), "tail.1": (-15, 0, 0)}}
EARS_PERK = {"rot": {"ear.L": (14, 0, -6), "ear.R": (14, 0, 6)}}
EARS_FLAT = {"rot": {"ear.L": (-55, 0, 15), "ear.R": (-55, 0, -15)}}


def sleep(t):
    return add(SLEEP, breathe(t, 5, 1.6))


def look_around(t):
    left = {"rot": {"neck": (4, 0, 35), "head": (2, 0, 25), "ear.L": (10, 0, 0), "ear.R": (10, 0, 0)}}
    right = {"rot": {"neck": (4, 0, -35), "head": (2, 0, -25), "ear.L": (10, 0, 0), "ear.R": (10, 0, 0)}}
    up = {"rot": {"neck": (18, 0, 5), "head": (12, 0, 5), "ear.L": (15, 0, -5), "ear.R": (15, 0, 5)}}
    return add(breathe(t), keys(t, [(0, {}), (0.5, left), (1.4, left), (2.0, right), (2.9, right), (3.4, up),
                                    (3.8, up), (4.4, {})]))


def ears_perk(t):
    return EARS_PERK


def ears_flat(t):
    return EARS_FLAT


def tail_wag(t):
    return {"rot": {"tail.1": (-25, 0, 0), **tail_sway(t, 0.6, 18, lag=0.12)}}


def play_bow(t):
    bounce = {"hips": (0, 0.012 * max(0, wave(t, 0.5))), "rot": tail_sway(t, 0.5, 14, lag=0.12)}
    return add(keys(t, [(0, {}), (0.35, BOW), (1.9, BOW), (2.4, {})]),
               keys(t, [(0, {}), (0.35, {}), (0.5, bounce), (1.75, bounce), (1.9, {})]))


def stretch(t):
    reach = add(BOW, {"hips": (-0.02, -0.02), "feet": {"front.L": (0.02, 0, 0), "front.R": (0.02, 0, 0)},
                      "rot": {"neck": (-10, 0, 0), "head": (15, 0, 0), "ear.L": (-20, 0, 0), "ear.R": (-20, 0, 0)}})
    forward = {"hips": (0.05, -0.01), "rot": {"hips": (-4, 0, 0), "neck": (10, 0, 0), "head": (-5, 0, 0)},
               "feet": {"hind.R": (-0.12, 0.03, -40)}}
    return keys(t, [(0, {}), (0.6, reach), (1.5, reach), (2.1, forward), (2.7, forward), (3.4, {})])


# name: (seconds, loops, pose at t)
CLIPS = {"sleep": (5.0, True, sleep),
         "look_around": (4.4, False, look_around), "ears_perk": (1.0, True, ears_perk),
         "ears_flat": (1.0, True, ears_flat), "tail_wag": (0.6, True, tail_wag), "play_bow": (2.4, False, play_bow),
         "stretch": (3.4, False, stretch)}


def clips(blend, out=None, only=None):
    """Bakes CLIPS into fox.blend, one action each (the clips there are replaced); with out, renders their frames."""
    import math

    import bpy
    from mathutils import Matrix, Vector
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    scene = bpy.context.scene
    scene.render.fps = FPS
    a = bpy.data.objects["fox-rig"]
    for act in list(bpy.data.actions):
        if act.name in (only.split(",") if only else CLIPS):
            bpy.data.actions.remove(act)
    a.animation_data_create()
    pbs = a.pose.bones
    rest = {b.name: b.matrix_local.copy() for b in a.data.bones}
    angles = [math.degrees(math.atan2(rest[f"tail.{k}"].col[1][2], rest[f"tail.{k}"].col[1][0]))
              for k in range(1, TAIL_BONES + 1)]
    for want, got in zip(TAIL_REST, angles):
        if abs((want - got + 180) % 360 - 180) > 1:
            raise SystemExit(f"fox: TAIL_REST is out of date with the rig: {[round(x, 1) for x in angles]}")

    targets = leg_ik(a)

    def apply(p):
        for pb in pbs:
            pb.rotation_mode = "ZXY"  # sideways first, then the bend, so a sideways turn stays sideways when bent
            x, y, z = p.get("rot", {}).get(pb.name, (0, 0, 0))
            pb.rotation_euler = (math.radians(x), math.radians(y), math.radians(z))
            pb.location = (0, 0, 0)
        dx, dz = p.get("hips", (0, 0))
        pbs["hips"].location = rest["hips"].to_3x3().inverted() @ Vector((dx, 0, dz))
        for leg, g in targets.items():
            f = p.get("feet", {}).get(leg, (0, 0, 0))
            for c in g.cons:
                c.influence = 0 if f is None else 1
            if f is None:
                continue
            dx, dz, angle = f
            t = g.rest_toe + Vector((dx, 0, dz))
            # + turns the line from the toes to the joint towards the back: about -Y, up turns to -X. The paw turns
            # as one, its toes as at rest.
            turn = Matrix.Rotation(math.radians(-angle), 3, "Y")
            g.joint.location = t + turn @ (g.rest_joint - g.rest_toe)
            g.ball.location = t + turn @ (g.rest_ball - g.rest_toe)
            g.toe.location = t
        bpy.context.view_layer.update()

    report = []
    for name, (seconds, loops, fn) in CLIPS.items():
        if only and name not in only.split(","):
            continue
        frames = round(seconds * FPS)
        samples, worst = [], {}
        for f in range(frames + 1):
            apply(fn(0 if loops and f == frames else f / FPS))
            reach(a, targets, worst)
            samples.append(sample(a))
        bake(a, targets, name, samples, loops)
        report.append(f"fox: clip {name}: {frames} frames{' looped' if loops else ''}; IK reach at most: {reaches(worst)}")
    leg_ik_done(a)
    print("\n".join(report))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(blend))
    print(f"fox: {blend}")
    if out:
        clip_frames(a, out, only)


def mocap(blend, folder, out=None, only=None):
    """Bakes the clips cut from the dog motion capture (art/pets/mocap.py CLIPS) into fox.blend, one action each, from
    the folder of its BVH takes; with out, renders their frames as clips() does."""
    import math

    import bpy
    import numpy as np
    from mathutils import Matrix, Vector
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    import mocap as mc
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    bpy.context.scene.render.fps = FPS
    a = bpy.data.objects["fox-rig"]
    pbs, bones = a.pose.bones, a.data.bones
    rest = {b.name: b.matrix_local.copy() for b in bones}
    rest_rot = {b: np.array(rest[b].to_3x3()) for b in rest}
    roots = {leg: np.array(bones[b[0]].head_local) for leg, b in LEGS.items()}
    joints = {leg: np.array(bones[b[2]].head_local) for leg, b in LEGS.items()}
    balls = {leg: np.array(bones[b[3]].head_local) for leg, b in LEGS.items()}
    toes = {leg: np.array(bones[b[3]].tail_local) for leg, b in LEGS.items()}
    rig = mc.Rig(folder, np.array(rest["hips"].translation), roots, joints, balls, toes, TAIL_BONES)
    print(f"fox: mocap scale {rig.scale:.3f}, time x{rig.speedup:.3f}, legs "
          + ", ".join(f"{leg} {s:.3f}" for leg, s in rig.limb_scale.items()))
    chain = list(mc.TORSO) + [f"tail.{k}" for k in range(1, TAIL_BONES + 1)]
    body = mc.Body(rig, {b: np.array(m) for b, m in rest.items()},
                   {b.name: b.parent.name if b.parent else None for b in bones}, LEGS,
                   {b.name: b.length for b in bones}, tail_radius(a, bpy.data.objects["fox"]), chain)
    targets = leg_ik(a)

    def solve(p, leans=None):
        """The pose without the legs, each leg's reach, and the knee's swing and the fold's lean (by `leans`, or as
        this frame alone needs) it needs."""
        pose = {b: Matrix(m.tolist()) for b, m in body.pose(p).items()}
        geo, swing, need = {}, {}, {}
        # Each leg bent to reach its wrist or hock (two-bone IK, solved here: Blender's put a sitting fox's knee on
        # the floor). The knee or elbow bends the way the leg's does at rest, in the leg's plane; where that would take
        # it under the floor (KNEE_ABOVE), it swings out to the side, as a sitting animal's knees do: this fox's hock
        # is above its hip when it sits. The hinge goes with it, so the headset's IK bends there too.
        for leg, (upper, lower, *_) in LEGS.items():
            par = bones[upper].parent.name
            hip = (pose[par] @ rest[par].inverted() @ rest[upper]).translation
            l1, l2 = bones[upper].length, bones[lower].length
            d = Vector(p.feet[leg][0].tolist()) - hip
            hind = leg.startswith("hind")
            # Folded tight the hock (or wrist) is within a centimetre of the hip, where the line to it swings round
            # with each millimetre and the knee with it (folded, the knee is on that line): there it leans to where a
            # folded leg's knee goes, the thigh forward and a little up as a sitting fox's, the elbow back and down.
            # Eased over the clip: where the hock is behind the hip the opening leg's knee must go back to it.
            fold = Vector((1, 0, 0.3) if hind else (-0.6, 0, -1)).normalized()
            need[leg] = max(FOLD_NEAR - d.length, 0)
            # Turned along the arc between: adding the two went through nothing where they were opposed.
            w = (need[leg] if leans is None else leans[leg]) / FOLD_NEAR
            u = d.normalized().slerp(fold, w * w * (3 - 2 * w)) if d.length > 1e-6 else fold
            # The knee goes forward, the elbow back, square to the line from the hip to the hock, as at rest: across
            # the leg's side to side axis while the leg is open. Folded, that line is 1 cm long and, sitting, points
            # up, which turned that knee backward and flipped it about; there it goes forward of the body (and down,
            # as when the hock is behind the hip at its height), the elbow back (and down, as when it lies with its
            # paws out ahead).
            side = u.cross(Vector((0, 1, 0))).normalized() * (1 if hind else -1)
            pref = Vector((1, 0, -0.5)) if hind else Vector((-1, 0, -0.5))
            folded = min(max((d.length / (l1 + l2) - FOLDED[0]) / (FOLDED[1] - FOLDED[0]), 0), 1)
            ahead = side.lerp((pref - u * pref.dot(u)).normalized(), 1 - folded * folded * (3 - 2 * folded))
            ahead = (ahead - u * ahead.dot(u)).normalized()
            out = Vector((0, 1 if leg.endswith(".L") else -1, 0))
            out = (out - u * out.dot(u)).normalized()
            dist = min(max(d.length, abs(l1 - l2) + 1e-4), (l1 + l2) * 0.999)
            a = (l1 * l1 - l2 * l2 + dist * dist) / (2 * dist)
            centre, h = hip + u * a, math.sqrt(max(l1 * l1 - a * a, 0))
            # The hock on that line, so the leg stays whole as it leans; it is off the mocap's by the lean, folded.
            geo[leg] = (hip, hip + u * dist, centre, ahead * h, out * h)
            short = min(max((KNEE_ABOVE["hind" if hind else "front"] - (centre + ahead * h).z) / KNEE_SHORT, 0), 1)
            swing[leg] = KNEE_OUT * short * short * (3 - 2 * short)
        return pose, geo, swing, need

    def put(p, pose, geo, swing):
        for leg, (upper, lower, *_) in LEGS.items():
            hip, foot, centre, ahead, out = geo[leg]
            knee = centre + ahead * math.cos(swing[leg]) + out * math.sin(swing[leg])
            bend = (knee - hip).cross(foot - knee)
            for b, at, to in ((upper, hip, knee), (lower, knee, foot)):
                rest_bend = (rest[upper].to_3x3() @ Vector((0, 1, 0))).cross(rest[lower].to_3x3() @ Vector((0, 1, 0)))
                was = axes(rest[b].to_3x3() @ Vector((0, 1, 0)), rest_bend)
                m = (axes(to - at, bend if bend.length > 1e-9 else rest_bend) @ was.transposed()).to_4x4() @ rest[b]
                m.translation = at
                pose[b] = m
        for pb in pbs:
            pb.rotation_mode = "QUATERNION"
            if pb.name in pose:
                parent = bones[pb.name].parent
                basis = (rest[pb.name].inverted() @ pose[pb.name] if parent is None else
                         (rest[parent.name].inverted() @ rest[pb.name]).inverted() @ pose[parent.name].inverted()
                         @ pose[pb.name])
                loc, q, _ = basis.decompose()
                pb.rotation_quaternion, pb.location = q, loc if parent is None else (0, 0, 0)
            else:
                pb.rotation_quaternion, pb.location = (1, 0, 0, 0), (0, 0, 0)
        for leg, g in targets.items():
            for c in g.cons:
                c.influence = 0 if c is g.ik else 1
            for e, at in zip((g.joint, g.ball, g.toe), p.feet[leg]):
                e.location = at.tolist()
        bpy.context.view_layer.update()

    takes, report = {}, []
    for name, (take_name, t0, t1, kind) in mc.CLIPS.items():
        if only and name not in only.split(","):
            continue
        take = takes.get(take_name) or takes.setdefault(take_name, mc.Take(os.path.join(folder, take_name + ".bvh")))
        take.still = mc.STILL.get(name, mc.Take.still)
        loops = kind != "once"
        if kind == "stride":
            period = mc.stride_period(take, t0, t1)
            start, length, err = mc.loop_cut(take, t0, t1, period)
            # Its frame moves with it: the hips' and heading's average over a stride, so what's left is the body's
            # sway about where it is going.
            frame = take.follow(take.j["Hips"][1], period)
            r = rig.use("hips")
        else:
            start, length, err = mc.loop_cut(take, t0, t1) if loops else (t0, t1 - t0, 0)
            # Between the hind paws as they are, smoothed so a paw shuffling doesn't jolt the body.
            frame = take.follow(take.hind(), 0.4)
            r = rig.use("hind")
        frames = max(2, round(length / rig.speedup * FPS))
        step = length / frames
        poses = [mc.Pose(take, start + i * step, frame(start + i * step), r) for i in range(frames + 1)]
        if loops:
            # Ends meet: what is left between the last frame and the first is spread over the loop.
            last, first = poses[-1], poses[0]
            for i, p in enumerate(poses):
                u = i / frames
                for b in p.turn:
                    p.turn[b] = mc.frac(first.turn[b] @ last.turn[b].T, u) @ p.turn[b]
                p.hips = p.hips + (first.hips - last.hips) * u
                for leg in p.limb:
                    p.limb[leg] = tuple(x + (y - z) * u for x, y, z in zip(p.limb[leg], first.limb[leg], last.limb[leg]))
            poses = poses[:-1]
        for p in poses:
            body.place(p)
        speed = mc.lock(poses, 1 / FPS, loops, kind == "stride", {leg: toes[leg][2] for leg in LEGS})
        for p in poses:
            body.fit(p)
        poses = mc.settle(poses, loops)
        if loops:
            poses.append(poses[0])
        samples, worst = [], {}
        for p in poses[:-1] if loops else poses:
            body.clamp(p)
        leans = ease([solve(p)[3] for p in poses], loops)
        solved = [solve(p, lean) for p, lean in zip(poses, leans)]
        swings = ease([s[2] for s in solved], loops)
        for p, (pose, geo, *_), swing in zip(poses, solved, swings):
            put(p, pose, geo, swing)
            reach(a, targets, worst)
            samples.append(sample(a))
        bake(a, targets, name, samples, loops)
        speed = f", {speed:.3f} m/s, stride {period / rig.speedup:.2f} s" if kind == "stride" else ""
        report.append(f"fox: mocap {name} ({take_name} {start:.2f}+{length:.2f} s, seam {err:.3f}): {frames} frames"
                      f"{' looped' if loops else ''}{speed}; IK reach at most: {reaches(worst)}")
    leg_ik_done(a)
    print("\n".join(report))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(blend))
    print(f"fox: {blend}")
    if out:
        clip_frames(a, out, only)


def ease(swings, loops):
    """Each leg's knee swing (or fold lean) over a clip, never less than a frame needs but eased in and out over EASE
    frames each side: the swing grows over a frame or two as the hips drop, which jumped the knee 4 cm sideways
    between frames, and the lean goes as the leg opens."""
    n = len(swings) - 1 if loops else len(swings)  # a loop's last frame is its first again
    k = EASE

    def at(series, i):
        return series[i % n] if loops else series[min(max(i, 0), n - 1)]

    out = []
    for leg in swings[0]:
        raw = [s[leg] for s in swings[:n]]
        most = [max(at(raw, j) for j in range(i - k, i + k + 1)) for i in range(n)]
        out.append([sum(at(most, j) for j in range(i - k, i + k + 1)) / (2 * k + 1) for i in range(n)])
    eased = [{leg: out[x][i] for x, leg in enumerate(swings[0])} for i in range(n)]
    return eased + eased[:1] if loops else eased


def axes(along, hinge):
    """An orthonormal frame (columns) with its Y along `along` and its X along `hinge`, as far as it is across it."""
    from mathutils import Matrix
    y = along.normalized()
    x = (hinge - y * hinge.dot(y)).normalized()
    return Matrix((x, y, x.cross(y))).transposed()


def tail_radius(a, o):
    """Per tail bone, the tail's thickness round it: the furthest of the vertices weighted most to it from the bone
    (the 80th percentile left the brush 5 cm in the floor where it lay on it)."""
    import numpy as np
    out = {}
    names = {g.index: g.name for g in o.vertex_groups}
    for k in range(1, TAIL_BONES + 1):
        b = a.data.bones[f"tail.{k}"]
        near = [v.co for v in o.data.vertices
                if v.groups and names[max(v.groups, key=lambda g: g.weight).group] == b.name]
        h, t = b.head_local, b.tail_local
        d = [(c - h.lerp(t, min(max((c - h).dot(t - h) / (t - h).length_squared, 0), 1))).length for c in near]
        out[b.name] = float(max(d)) if d else 0.03
    return out


def leg_ik(a):
    """IK on each leg: the shin or forearm reaches for the hock or wrist, the paw points at the ball of the foot and
    the toes at their tip. The targets are empties in the fox's frame (the rig's object sits at the origin). Per leg:
    joint, ball, toe (the empties), cons (the constraints), ik, rest_joint, rest_ball, rest_toe and length (the leg's
    reach)."""
    from types import SimpleNamespace

    import bpy
    scene, pbs, bones = bpy.context.scene, a.pose.bones, a.data.bones
    targets = {}
    for leg, (upper, lower, paw, toes) in LEGS.items():
        joint, ball, toe = (bpy.data.objects.new(f"{n}-{leg}", None) for n in ("ik", "ball", "toe"))
        for e in (joint, ball, toe):
            scene.collection.objects.link(e)
        ik = pbs[lower].constraints.new("IK")
        ik.target, ik.chain_count, ik.use_tail = joint, 2, True
        cons = [ik]
        for b, at in ((paw, ball), (toes, toe)):
            tr = pbs[b].constraints.new("DAMPED_TRACK")
            tr.target, tr.track_axis = at, "TRACK_Y"
            cons.append(tr)
        for b in (upper, lower):
            pbs[b].lock_ik_y = pbs[b].lock_ik_z = True  # bends in the leg's own plane only
        targets[leg] = SimpleNamespace(joint=joint, ball=ball, toe=toe, cons=cons, ik=ik,
                                       rest_joint=bones[paw].head_local.copy(), rest_ball=bones[toes].head_local.copy(),
                                       rest_toe=bones[toes].tail_local.copy(),
                                       length=bones[upper].length + bones[lower].length)
    return targets


def leg_ik_done(a):
    import bpy
    for pb in a.pose.bones:
        for c in list(pb.constraints):
            pb.constraints.remove(c)
        pb.lock_ik_y = pb.lock_ik_z = False
        pb.rotation_mode = "QUATERNION"
        pb.rotation_quaternion, pb.location = (1, 0, 0, 0), (0, 0, 0)
    for leg in LEGS:
        for e in (f"ik-{leg}", f"ball-{leg}", f"toe-{leg}"):
            bpy.data.objects.remove(bpy.data.objects[e])


def reach(a, targets, worst):
    """How far each leg reaches for its joint, 1.00 straight; the most so far kept in worst."""
    for leg, g in targets.items():
        if any(c.influence for c in g.cons):
            d = (g.joint.location - a.matrix_world @ a.pose.bones[LEGS[leg][0]].head).length / g.length
            worst[leg] = max(worst.get(leg, 0), d)


def reaches(worst):
    return ", ".join(f"{leg} {d:.2f}" for leg, d in sorted(worst.items())) or "none"


def sample(a):
    """The pose as it stands, constraints included: each bone's matrix in its own space."""
    return {pb.name: a.convert_space(pose_bone=pb, matrix=pb.matrix, from_space="POSE", to_space="LOCAL")
            for pb in a.pose.bones}


def bake(a, targets, name, samples, loops):
    """The samples as an action, one key a frame: rotations, and the hips' location."""
    import bpy
    pbs = a.pose.bones
    for g in targets.values():
        for c in g.cons:
            c.mute = True
    old = bpy.data.actions.get(name)
    if old:
        bpy.data.actions.remove(old)
    act = bpy.data.actions.new(name)
    act.use_fake_user = True
    act.use_cyclic = loops
    a.animation_data_create()
    a.animation_data.action = act
    last = {}
    for f, s in enumerate(samples):
        for pb in pbs:
            loc, q, _ = s[pb.name].decompose()
            if pb.name in last:
                q.make_compatible(last[pb.name])
            last[pb.name] = q
            pb.rotation_mode = "QUATERNION"
            pb.rotation_quaternion = q
            pb.keyframe_insert("rotation_quaternion", frame=f)
            if pb.name == "hips":
                pb.location = loc
                pb.keyframe_insert("location", frame=f)
    for g in targets.values():
        for c in g.cons:
            c.mute = False
    a.animation_data.action = None


def clip_frames(a, out, only=None):
    """Every other frame of each clip, side on and from the front-left above, clay with its edges and the floor."""
    import bpy
    scene = bpy.context.scene
    o = bpy.data.objects["fox"]
    scene.render.engine = "BLENDER_WORKBENCH"
    sh = scene.display.shading
    sh.light, sh.color_type = "STUDIO", "MATERIAL"
    scene.render.resolution_x, scene.render.resolution_y = 480, 360
    grey, ink, floor_m = (bpy.data.materials.new(n) for n in ("clay", "ink", "floor"))
    grey.diffuse_color, ink.diffuse_color, floor_m.diffuse_color = (0.72,) * 3 + (1,), (0.04,) * 3 + (1,), (0.3, 0.33, 0.4, 1)
    o.data.materials.clear()
    o.data.materials.append(grey)
    w = o.copy()
    w.data = o.data.copy()
    w.data.materials.clear()
    w.data.materials.append(ink)
    scene.collection.objects.link(w)
    wire = w.modifiers.new("wire", "WIREFRAME")
    wire.use_even_offset = wire.use_relative_offset = False
    wire.thickness = 0.0016
    bpy.ops.mesh.primitive_plane_add(size=4, location=(0, 0, -0.001))
    bpy.context.object.data.materials.append(floor_m)
    for act in bpy.data.actions:
        name = act.name
        if only and name not in only.split(","):
            continue
        a.animation_data.action = act
        os.makedirs(os.path.join(out, name), exist_ok=True)
        for view, d, ortho in (("side", (0, -1, 0.1), True), ("above", (0.7, -0.7, 1.0), True)):
            cam = camera(scene, d, (0, 0, 0.2), 1.35, ortho)
            for f in range(0, round(act.frame_range[1]) + 1, 2):
                scene.frame_set(f)
                scene.render.filepath = os.path.join(out, name, f"{view}-{f:03d}.png")
                bpy.ops.render.render(write_still=True)
            bpy.data.objects.remove(cam)


def frames(blend, out, only=None):
    """Renders the clips already in fox.blend, as clips() and mocap() do with a dir."""
    import bpy
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    clip_frames(bpy.data.objects["fox-rig"], out, only)


def clip_sheet(out):
    """Per clip a GIF of each view at 15 fps, and one sheet with six frames of each clip side on. System Python (PIL)."""
    from PIL import Image, ImageDraw
    rows = []
    for name in sorted(os.listdir(out)):
        folder = os.path.join(out, name)
        if not os.path.isdir(folder):
            continue
        for view in ("side", "above"):
            frames = [Image.open(os.path.join(folder, f)).convert("RGB")
                      for f in sorted(os.listdir(folder)) if f.startswith(view + "-")]
            frames[0].save(os.path.join(out, f"{name}-{view}.gif"), save_all=True, append_images=frames[1:],
                           duration=1000 * 2 // FPS, loop=0)
            if view == "side":
                pick = [frames[round(i * (len(frames) - 1) / 5)] for i in range(6)]
                row = Image.new("RGB", (pick[0].width * 6 // 2, pick[0].height // 2))
                for i, im in enumerate(pick):
                    row.paste(im.resize((im.width // 2, im.height // 2)), (i * im.width // 2, 0))
                ImageDraw.Draw(row).text((8, 6), name, fill=(255, 220, 0))
                rows.append(row)
    s = Image.new("RGB", (rows[0].width, sum(r.height for r in rows)))
    for i, r in enumerate(rows):
        s.paste(r, (0, i * r.height))
    s.save(os.path.join(out, "clips.png"))
    print(f"fox: {os.path.join(out, 'clips.png')} and a GIF per clip and view")


# The export to the headset (zr/Fox, quest/Assets/Pets/Fox/): the mesh, the rig and every clip as a take, the fox
# facing Unity's +Z. Two UV sets carry what the shader draws from, as it has no textures:
#   uv0  the corner's barycentric coordinates (1,0), (0,1) or (0,0), so the shader knows how far a pixel is from each
#        edge of its triangle;
#   uv1  x: where on the fox the vertex is, 0 at the nose to 1 at the tail's tip along the spine and tail (legs from
#        where they join, a little further on towards the paws), for the colour running orange to violet; y: which of
#        the triangle's edges glow, bits 1, 2, 4 for the edges opposite corners 0, 1, 2, and 8 if it is an eye. An edge
#        glows if it is a crease of more than EDGE_ANGLE degrees: flatter ones run across near-flat parts, and the
#        concept's lines are the body's folds.
# Normals are smooth, so the glow round the body (the shader's aura) grows out along them without cracks; the facets'
# flat normals the shader works out per pixel.
EDGE_ANGLE = 20
EYE = (0.45, 0.369)  # x, z: the recess above the snout on either side of the head; the eye is the surface there
EYE_RADIUS = 0.018
WIDTH = 0.81  # the fox narrowed across, mesh and rig: the user's call in the Hub (2026-11-08), it looked too wide
UNITY_DIR = "quest/Assets/Pets/Fox"


def along(o, a):
    """uv1.x per vertex: from its bone weights, each bone's span of the nose-to-tail line, projected."""
    from mathutils import Vector
    bones = a.data.bones
    path = [bones["head"].tail_local, bones["head"].head_local, bones["neck"].head_local, bones["chest"].head_local,
            bones["spine"].head_local, bones["hips"].head_local] + \
           [bones[f"tail.{k}"].head_local for k in range(1, TAIL_BONES + 1)] + [bones[f"tail.{TAIL_BONES}"].tail_local]
    lengths = [0.0]
    for p, q in zip(path, path[1:]):
        lengths.append(lengths[-1] + (q - p).length)
    at = {tuple(round(c, 5) for c in p): s / lengths[-1] for p, s in zip(path, lengths)}

    def t_of(p):
        return at[tuple(round(c, 5) for c in p)]

    span = {}
    for b in bones:
        if b.name in ("hips",) or b.name.split(".")[0] in ("head", "neck", "chest", "spine", "tail"):
            span[b.name] = (t_of(b.head_local), t_of(b.tail_local))
    for side in "LR":
        span[f"ear.{side}"] = (span["head"][0] * 0.8, span["head"][0] * 0.8)
        for leg, root in ((FRONT, "chest"), (HIND, "hips")):
            start = sum(span[root]) / 2 if root == "chest" else span["hips"][0]
            for k, name in enumerate(leg["names"]):
                n = len(leg["names"])
                span[f"{name}.{side}"] = (start + 0.15 * k / n, start + 0.15 * (k + 1) / n)
    groups = {g.index: g.name for g in o.vertex_groups}
    out = []
    for v in o.data.vertices:
        total, t = 0.0, 0.0
        for g in v.groups:
            name = groups[g.group]
            if name not in span or g.weight <= 0:
                continue
            b = bones[name]
            d = b.tail_local - b.head_local
            f = max(0.0, min(1.0, (v.co - b.head_local).dot(d) / d.length_squared))
            t0, t1 = span[name]
            t += g.weight * (t0 + (t1 - t0) * f)
            total += g.weight
        out.append(t / total if total else 0.0)
    return out


def export(blend, out=UNITY_DIR):
    import math

    import bmesh
    import bpy
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    o, a = bpy.data.objects["fox"], bpy.data.objects["fox-rig"]
    t = along(o, a)
    me = o.data
    for uv in list(me.uv_layers):
        me.uv_layers.remove(uv)
    bary, glow = me.uv_layers.new(name="bary"), me.uv_layers.new(name="glow")
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.edges.ensure_lookup_table()
    glowing = {e.index for e in bm.edges
               if len(e.link_faces) != 2 or math.degrees(e.calc_face_angle()) > EDGE_ANGLE}
    bm.free()
    edge_of = {tuple(sorted(e.vertices)): e.index for e in me.edges}
    eyes = []
    for sy in (1, -1):
        near = [v for v in me.vertices if abs(v.co.x - EYE[0]) < 0.012 and abs(v.co.z - EYE[1]) < 0.012 and sy * v.co.y > 0]
        eyes.append(max(near, key=lambda v: sy * v.co.y).co.copy())
    eye_faces = 0
    for p in me.polygons:
        vs, ls = list(p.vertices), list(p.loop_indices)
        mask = 0
        for i in range(3):  # the edge opposite corner i joins the other two
            if edge_of[tuple(sorted((vs[(i + 1) % 3], vs[(i + 2) % 3])))] in glowing:
                mask |= 1 << i
        if any((p.center - e).length < EYE_RADIUS for e in eyes):
            mask |= 8
            eye_faces += 1
        p.use_smooth = True
        for i, li in enumerate(ls):
            bary.data[li].uv = ((1, 0), (0, 1), (0, 0))[i]
            glow.data[li].uv = (t[vs[i]], mask)
    print(f"fox: {len(glowing)} of {len(me.edges)} edges glow (creases over {EDGE_ANGLE} degrees); "
          f"eyes {eye_faces} triangles at {[tuple(round(c, 3) for c in e) for e in eyes]}")
    # Narrowed in the rest pose itself, not by a scale on the exported fox: under an uneven scale a bone turned
    # sideways (the head, asleep) would be squashed along its length.
    bpy.ops.object.select_all(action="DESELECT")
    a.scale = (1, WIDTH, 1)
    a.select_set(True)
    bpy.context.view_layer.objects.active = a
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    o.select_set(True)
    a.select_set(False)
    bpy.context.view_layer.objects.active = o
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    # Facing Unity's +Z: Blender's FBX export turns its -Y into Unity's +Z, and the fox faces +X.
    a.rotation_euler = (0, 0, -math.pi / 2)
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    a.select_set(True)
    os.makedirs(out, exist_ok=True)
    path = os.path.join(out, "Fox.fbx")
    bpy.ops.export_scene.fbx(filepath=os.path.abspath(path), use_selection=True, object_types={"ARMATURE", "MESH"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             mesh_smooth_type="OFF", add_leaf_bones=False, primary_bone_axis="Y",
                             secondary_bone_axis="X", armature_nodetype="NULL", bake_anim=True,
                             bake_anim_use_all_actions=True, bake_anim_use_nla_strips=False,
                             bake_anim_force_startend_keying=True, bake_anim_simplify_factor=0,
                             path_mode="STRIP", embed_textures=False)
    print(f"fox: {path}, clips {', '.join(x.name for x in bpy.data.actions)}")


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
    {"fix": fix, "rig": rig, "render": render, "sheet": sheet, "clips": clips, "mocap": mocap, "frames": frames, "clip-sheet": clip_sheet,
     "export": export}[args[0]](*args[1:])
