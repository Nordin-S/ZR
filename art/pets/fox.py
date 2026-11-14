"""The pet fox (companions spec, The pet): the user's second Tripo fox (art/pets/fox2.blend, 2026-11-14), a furry
model whose texture (fox-colour.jpg) paints its light, rigged and animated here. Rerunnable:

    blender -b --factory-startup --python art/pets/fox.py -- take art/pets/fox2.blend art/pets/fox.blend

takes its mesh into the frame the rest assumes: +X forward (the nose), +Z up, the feet on z = 0, metres, 1.0 m from
nose to the tail's tip, its material and UVs kept. 7,072 triangles (budget 8k): one body and 455 loose fur cards. The
first fox (foxy.zip, 2026-11-08) was a faceted low-poly model fixed up here; the user found it, and how it moved,
short of what they wanted, and this one replaced it.

The rig, into the same file (a rig already there is replaced):

    blender -b --factory-startup --python art/pets/fox.py -- rig art/pets/fox.blend [<dir> for test poses]

29 bones, the spec's limit: hips, spine, chest, neck, head and an ear each, four per leg (thigh, shin, the hind paw from
the hock to the ball of the foot and its toes; upper arm, forearm, the front paw from the wrist to the ball and its
toes) and six down the tail, named the same for every kind of pet so clips map by name (spec, Kinds are swappable).
The toes are their own bone so they lie flat on the floor while the paw above them tilts: as one bone from wrist or
hock to the toes' tip, a sitting fox's hind toes pointed 4.5 cm into the floor. The joints are read off the model's side view on a
5 cm grid; the tail's follow its own centre line, recentred in each cross-section. Weights are Blender's automatic
(bone heat) for the body; each fur card takes those of the body's vertex nearest it, as bone heat leaves loose parts
unweighted or to whatever bone is nearest in a straight line. Test poses render the rig bending each part.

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

To the headset (then zr -> Import Pet Fox in the editor):

    blender -b --factory-startup --python art/pets/fox.py -- export art/pets/fox.blend
"""

import math
import os
import sys


def take(source, out):
    import math

    import bpy
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(source))
    o = next(x for x in bpy.data.objects if x.type == "MESH")
    for x in [x for x in bpy.data.objects if x is not o]:
        bpy.data.objects.remove(x)
    # Tripo's frame is Y up facing -Y; turned to this file's, +X forward and Z up.
    o.rotation_euler = (math.pi / 2, 0, math.pi / 2)
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    o.name = o.data.name = "fox"
    o.data.uv_layers[0].name = "uv"
    image = next(n.image for n in o.active_material.node_tree.nodes if n.type == "TEX_IMAGE")
    image.filepath = "//" + COLOUR
    o.data.calc_loop_triangles()
    print(f"fox: {len(o.data.loop_triangles)} triangles (budget 8000), {tuple(round(x, 3) for x in o.dimensions)} m")
    s = bpy.context.scene.unit_settings
    s.system, s.length_unit = "METRIC", "CENTIMETERS"
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(out), relative_remap=False)
    print(f"fox: {out}")


COLOUR = "fox-colour.jpg"  # the texture, next to the .blend: Tripo's 4096 px base colour as it came


# The fox's joints in its frame (x forward, z up, metres), read off the side view; legs at +-y, left is +y.
SPINE = [("hips", (-0.06, 0.375), (0.06, 0.375)), ("spine", (0.06, 0.375), (0.18, 0.38)),
         ("chest", (0.18, 0.38), (0.30, 0.40)), ("neck", (0.30, 0.40), (0.37, 0.50)),
         ("head", (0.37, 0.50), (0.50, 0.475))]
# Per leg: the shoulder or hip, elbow or knee, wrist or hock, the ball of the foot (where the toes bend, read off the
# paws' side view) and the toes' tip.
FRONT = dict(y=0.038, joints=[(0.31, 0.33), (0.27, 0.235), (0.295, 0.05), (0.315, 0.016), (0.36, 0.005)],
             names=("upperarm", "forearm", "frontpaw", "fronttoes"), parent="chest")
HIND = dict(y=0.044, joints=[(-0.025, 0.335), (0.03, 0.26), (-0.05, 0.165), (-0.04, 0.02), (0.0125, 0.006)],
            names=("thigh", "shin", "hindpaw", "hindtoes"), parent="hips")
EAR_BASE = (0.385, 0.04, 0.56)
EAR = dict(x=0.3, z=0.56)  # an ear's vertices are above z and ahead of x; its tip is the highest
# The tail's line (x, z), root to tip, which its joints are recentred from; its vertices are those behind TAIL_X.
TAIL_CHAIN = [(-0.06, 0.39), (-0.10, 0.355), (-0.15, 0.31), (-0.25, 0.277), (-0.35, 0.25), (-0.45, 0.225), (-0.497, 0.2)]
TAIL_X = -0.085
TAIL_BONES = 6


def tail_joints(mesh):
    """TAIL_BONES + 1 joints along the tail, evenly spaced, each the middle of the tail's cross-section there."""
    from mathutils import Vector
    chain = [Vector((x, 0, z)) for x, z in TAIL_CHAIN]
    tail = [v.co for v in mesh.vertices if v.co.x < TAIL_X]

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
        ears = [v.co for v in o.data.vertices if v.co.z > EAR["z"] and v.co.x > EAR["x"] and sy * v.co.y > 0]
        tip = max(ears, key=lambda v: v.z)
        bone(f"ear.{side}", (EAR_BASE[0], sy * EAR_BASE[1], EAR_BASE[2]), tip, "head")
    js = tail_joints(o.data)
    for k in range(TAIL_BONES):
        bone(f"tail.{k + 1}", js[k], js[k + 1], f"tail.{k}" if k else "hips", k > 0)
    bpy.ops.object.mode_set(mode="OBJECT")
    print(f"fox: rig {len(arm.bones)} bones (budget 29)")
    # Bone heat finds no solution on Tripo's mesh (its body isn't closed), so it weights a closed copy, the body
    # remeshed in voxels, and each vertex takes the weights of the copy's nearest.
    proxy = o.copy()
    proxy.data = o.data.copy()
    bpy.context.scene.collection.objects.link(proxy)
    remesh = proxy.modifiers.new("remesh", "REMESH")
    remesh.mode, remesh.voxel_size = "VOXEL", PROXY_VOXEL
    bpy.ops.object.select_all(action="DESELECT")
    bpy.context.view_layer.objects.active = proxy
    proxy.select_set(True)
    bpy.ops.object.modifier_apply(modifier="remesh")
    a.select_set(True)
    bpy.context.view_layer.objects.active = a
    bpy.ops.object.parent_set(type="ARMATURE_AUTO")
    weights_from(proxy, o)
    bpy.data.objects.remove(proxy)
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    a.select_set(True)
    bpy.context.view_layer.objects.active = a
    bpy.ops.object.parent_set(type="ARMATURE_NAME")
    cards_weighted(o)
    unweighted = sum(1 for v in o.data.vertices if not any(g.weight > 0.01 for g in v.groups))
    print(f"fox: automatic weights, {unweighted} of {len(o.data.vertices)} vertices left unweighted")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(blend))
    print(f"fox: {blend}")
    if poses:
        test_poses(a, o, poses)


PROXY_VOXEL = 0.01  # m: closes the body's gaps; at 6 mm (30k vertices) bone heat failed again


def weights_from(proxy, o):
    """Each of o's vertices weighted as proxy's vertex nearest it."""
    from mathutils.kdtree import KDTree
    pv = proxy.data.vertices
    tree = KDTree(len(pv))
    for v in pv:
        tree.insert(v.co, v.index)
    tree.balance()
    names = {g.index: g.name for g in proxy.vertex_groups}
    for v in o.data.vertices:
        near = pv[tree.find(v.co)[1]]
        for g in near.groups:
            name = names[g.group]
            group = o.vertex_groups.get(name) or o.vertex_groups.new(name=name)
            group.add([v.index], g.weight, "REPLACE")


def cards_weighted(o):
    """Each loose fur card weighted as the body's vertex nearest its middle."""
    from mathutils import Vector
    from mathutils.kdtree import KDTree
    me = o.data
    links = [[] for _ in me.vertices]
    for e in me.edges:
        a, b = e.vertices
        links[a].append(b)
        links[b].append(a)
    island, parts = [-1] * len(me.vertices), []
    for v in range(len(me.vertices)):
        if island[v] >= 0:
            continue
        island[v], stack, part = len(parts), [v], []
        while stack:
            x = stack.pop()
            part.append(x)
            for y in links[x]:
                if island[y] < 0:
                    island[y] = len(parts)
                    stack.append(y)
        parts.append(part)
    body = max(parts, key=len)
    tree = KDTree(len(body))
    for v in body:
        tree.insert(me.vertices[v].co, v)
    tree.balance()
    for part in parts:
        if part is body:
            continue
        mid = sum((me.vertices[v].co for v in part), Vector()) / len(part)
        near = me.vertices[tree.find(mid)[1]]
        for g in o.vertex_groups:
            g.remove(part)
        for g in near.groups:
            o.vertex_groups[g.group].add(part, g.weight, "REPLACE")
    print(f"fox: {len(parts) - 1} fur cards weighted as the body next to them")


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
            cam = camera(scene, d, (0.0, 0, 0.32), 1.25)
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
TAIL_REST = (-153.3, -141.3, -160.0, -162.7, -160.3, -160.5)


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
# Asleep, curled up (the hips lowered 0.22 m, from 0.375): the body bent round to the left, the head down on the floor looking back along the left side, the
# ears back, the tail wrapped forward round the left to the nose; the legs tucked under by their bones, as the body
# bends out of their plane.
TUCK = {"upperarm": (-35, 0, 0), "forearm": (-125, 0, 0), "frontpaw": (60, 0, 0),
        "thigh": (70, 0, 0), "shin": (-95, 0, 0), "hindpaw": (100, 0, 0)}
SLEEP = {"hips": (0, -0.22), "feet": {leg: None for leg in LEGS},
         "rot": {"spine": (0, 0, 25), "chest": (0, 0, 25), "neck": (-35, 0, 55), "head": (-20, 0, 30),
                 "ear.L": (30, 0, 0), "ear.R": (30, 0, 0),
                 **{f"{b}.{side}": r for b, r in TUCK.items() for side in "LR"},
                 **tail_line(-160, -180, -180, -180, -180, -180, side=(0, 30, 45, 50, 50, 45))}}
BOW = {"hips": (-0.01, -0.02), "feet": {"front.L": (0.07, 0, 25), "front.R": (0.07, 0, 25)},
       "rot": {"hips": (-16, 0, 0), "spine": (-4, 0, 0), "chest": (-6, 0, 0), "neck": (22, 0, 0), "head": (5, 0, 0),
               "ear.L": (-10, 0, 0), "ear.R": (-10, 0, 0), "tail.1": (-15, 0, 0)}}
# The ears' turns: + lays them back (this fox's stand upright; the first fox's leaned forward, and its signs were the
# other way round).
EARS_PERK = {"rot": {"ear.L": (-14, 0, -6), "ear.R": (-14, 0, 6)}}
EARS_FLAT = {"rot": {"ear.L": (55, 0, 15), "ear.R": (55, 0, -15)}}


def sleep(t):
    return add(SLEEP, breathe(t, 5, 1.6))


def look_around(t):
    left = {"rot": {"neck": (4, 0, 35), "head": (2, 0, 25), "ear.L": (-10, 0, 0), "ear.R": (-10, 0, 0)}}
    right = {"rot": {"neck": (4, 0, -35), "head": (2, 0, -25), "ear.L": (-10, 0, 0), "ear.R": (-10, 0, 0)}}
    up = {"rot": {"neck": (18, 0, 5), "head": (12, 0, 5), "ear.L": (-15, 0, -5), "ear.R": (-15, 0, 5)}}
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
                      "rot": {"neck": (-10, 0, 0), "head": (15, 0, 0), "ear.L": (20, 0, 0), "ear.R": (20, 0, 0)}})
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
    chain = list(mc.TORSO) + [f"tail.{k}" for k in range(1, TAIL_BONES + 1)]
    radius = tail_radius(a, bpy.data.objects["fox"])
    sources = {}

    def source(take_name):
        """The rig and body for the take's source, the dog's capture or Quaternius's fox, each from its own rest."""
        quaternius = take_name.startswith("Q_")
        if quaternius not in sources:
            rig = mc.Rig(folder, mc.QREF if quaternius else mc.REF, np.array(rest["hips"].translation), roots, joints,
                         balls, toes, TAIL_BONES)
            print(f"fox: {'quaternius' if quaternius else 'mocap'} scale {rig.scale:.3f}, time x{rig.speedup:.3f}, legs "
                  + ", ".join(f"{leg} {s:.3f}" for leg, s in rig.limb_scale.items()))
            body = mc.Body(rig, {b: np.array(m) for b, m in rest.items()},
                           {b.name: b.parent.name if b.parent else None for b in bones}, LEGS,
                           {b.name: b.length for b in bones}, radius, chain)
            sources[quaternius] = rig, body
        return sources[quaternius]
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
        take = takes.get(take_name) or takes.setdefault(take_name, mc.Take(mc.take_path(folder, take_name)))
        rig, body = source(take_name)
        take.still = mc.STILL.get(name, mc.Take.still)
        loops = kind != "once"
        moving = kind in ("stride", "cycle")
        if moving:
            if kind == "cycle":
                period, (start, length, err) = t1 - t0, (t0, t1 - t0, 0)
            else:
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
        nod = mc.NOD.get(name, mc.HEAD_NOD)
        poses = [mc.Pose(take, start + i * step, frame(start + i * step), r, nod) for i in range(frames + 1)]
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
        speed = mc.lock(poses, 1 / FPS, loops, moving, {leg: toes[leg][2] for leg in LEGS})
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
        speed = f", {speed:.3f} m/s, stride {period / rig.speedup:.2f} s" if moving else ""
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
            cam = camera(scene, d, (0, 0, 0.3), 1.35, ortho)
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


# The export to the headset (zr/Fox, quest/Assets/Pets/Fox/): the mesh with its UVs, the rig and every clip as a take,
# the fox facing Unity's +Z; its texture, made TEXTURE px (Tripo's 4096 is 64 MB in the headset's memory as it came,
# 5 MB at this size compressed); and its light, as iris's (art/avatar/avatar.py): uv1.x how far the vertex is from
# HEART, metres, for the glints running out along it, and FoxMask.png from the user's mask of its glowing lines
# (fox-mask.png, 2026-11-14, painted over the 2048 px texture): R the lines, A them blurred GLOW px, the glow round them.
TEXTURE = 2048
HEART = (0.25, 0, 0.36)  # the chest's middle
MASK = "fox-mask.png"
GLOW = 12
UNITY_DIR = "quest/Assets/Pets/Fox"


def export(blend, out=UNITY_DIR):
    import math

    import bpy
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    o, a = bpy.data.objects["fox"], bpy.data.objects["fox-rig"]
    for p in o.data.polygons:
        p.use_smooth = True
    from mathutils import Vector
    heart = o.data.uv_layers.new(name="heart")
    for loop in o.data.loops:
        heart.data[loop.index].uv = ((o.data.vertices[loop.vertex_index].co - Vector(HEART)).length, 0)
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
    image = bpy.data.images.load(os.path.join(os.path.dirname(os.path.abspath(blend)), COLOUR))
    image.scale(TEXTURE, TEXTURE)
    colour = os.path.abspath(os.path.join(out, "FoxColour.jpg"))
    image.filepath_raw, image.file_format = colour, "JPEG"
    bpy.context.scene.render.image_settings.quality = 92
    image.save(quality=92)
    print(f"fox: {colour}")
    mask_image(os.path.join(os.path.dirname(os.path.abspath(blend)), MASK), os.path.join(out, "FoxMask.png"))


def mask_image(source, path):
    import bpy
    import numpy as np
    image = bpy.data.images.load(os.path.abspath(source))
    w, h = image.size
    px = np.array(image.pixels[:], dtype=np.float32).reshape(h, w, 4)
    lines = px[..., 0]

    def blur(x, r):  # three box blurs, close to a Gaussian, edges held
        for axis in (0, 1):
            for _ in range(3):
                pad = np.concatenate([np.repeat(x.take([0], axis), r + 1, axis), x, np.repeat(x.take([-1], axis), r, axis)],
                                     axis)
                c = np.cumsum(pad, axis)
                x = (c.take(range(2 * r + 1, c.shape[axis]), axis) - c.take(range(0, c.shape[axis] - 2 * r - 1), axis)) / (2 * r + 1)
        return x

    out = np.zeros_like(px)
    out[..., 0] = lines
    out[..., 3] = np.clip(blur(lines, GLOW // 3) * 1.5, 0, 1)
    packed = bpy.data.images.new("FoxMask", w, h, alpha=True, float_buffer=False)
    packed.colorspace_settings.name = "Non-Color"
    packed.pixels[:] = out.ravel()
    packed.filepath_raw, packed.file_format = os.path.abspath(path), "PNG"
    packed.save()
    print(f"fox: {os.path.abspath(path)}")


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


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    {"take": take, "rig": rig, "clips": clips, "mocap": mocap, "frames": frames, "clip-sheet": clip_sheet,
     "export": export}[args[0]](*args[1:])
