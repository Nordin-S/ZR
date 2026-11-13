"""The user's Tripo model of iris (tripo3d-iris-fbx02.zip, Tripo's download as is) made into the avatar's body (spec,
docs/avatar-feature, The body). Rerunnable:

    blender -b --factory-startup --python art/avatar/avatar.py -- build art/avatar/tripo3d-iris-fbx02.zip art/avatar/iris.blend
    blender -b --factory-startup --python art/avatar/avatar.py -- render art/avatar/iris.blend <dir>
    python3 art/avatar/avatar.py sheet <dir> art/avatar/Iris-front.jpg
    blender -b --factory-startup --python art/avatar/avatar.py -- export art/avatar/iris.blend

What Tripo gives, measured 2026-11-12: one connected mesh of 10.7k triangles, 1.0 m tall (+Z up, facing -Y, feet on
z = 0), rigged with a Mixamo skeleton (mixamorig:*, 65 bones, 4 a finger counting the tips, toes, no eyes; at most 4
weights a vertex) that bends cleanly when posed. Unity's Humanoid importer maps Mixamo's names by itself. Its UVs are
47 islands, none folded, texel density even (p05-p95 0.74-1.39 of the median), and its 4096 colour texture paints the
lines amber on a neutral grey. So unlike the first model's (55k triangles, 394 islands, uneven lines) everything is
kept and nothing is baked:

- Scaled to HEIGHT, the rig with it. Under the spec's 15k triangles already, so not decimated.
- iris-colour.png: the hologram's body (the user's call, 2026-11-13: its amber lines become light and its grey faint
  glass). The user's own paint over Tripo's texture at 2048 (2026-11-13: crisper, thinner lines, a darker body, a
  cleaner orb), so build keeps it as the source and only makes it from Tripo's, halved, when it is missing. Tripo's
  normal map isn't used: a hologram shows no surface detail that its colour texture doesn't already paint.
- iris-mask.png, on Tripo's UVs, from iris-colour.png: where the light runs, keyed on chroma (the lines are amber, the body grey, and
  Tripo's painted highlights white, so they drop out by themselves). R the lines, G the chest orb and its rings, B the
  eyes, split by where they are on the texture (ORB, EYES), since the shader drives the three apart (presence). A the
  lines blurred (GLOW), the glow a glint spreads round its line: a low mip of R, which it was, showed its pixels.

Export: Iris.fbx and the two textures to quest/Assets/Avatar/, for ZrAvatarImport (Humanoid) and zr/Avatar. A second
UV set carries, in x, how far each vertex is from the heart (the chest orb) along the body in metres, so the shader's
glints can run out from the heart along the lines as the orb's pulses run out along its traces (heart_distance).

Render: the mesh from four sides as clay with wireframe, test poses as clay (tearing), and a preview of the look
(Eevee: near-black glass, the mask lit amber); the sheet sets them beside the reference view. The look on the headset
is zr/Avatar's.
"""

import math
import os
import sys
import tempfile
import zipfile

HEIGHT = 1.7  # metres, the spec's (open question 2)
TRIANGLES = 15000
SIZE = 2048  # the mask, from Tripo's 4096 halved: the lines stay 4-5 px wide
CHROMA = 0.2  # max - min of a pixel: the body ~0.02, the lines ~0.5
GLOW = 6.0  # px at SIZE, the blur of the lines' glow (A); a line 3 px wide then peaks ~0.2, so it is lifted GLOW_GAIN
GLOW_GAIN = 3.0
# Where the orb (with its rings) and the eyes are on Tripo's 4096 texture, in pixels from the top left, and their
# radii. Measured 2026-11-12 from the texture's bright amber spots; in the user's paint (2026-11-13) the outer ring
# is ~190 px out.
ORB = ((1603, 2555), 200)
EYES = (((2472, 1888), (2473, 2049)), 30)
AMBER = (1.0, 0.62, 0.28)  # the orb's colour, zr's warm light

HERE = os.path.dirname(os.path.abspath(__file__))
UNITY_DIR = os.path.join(HERE, "..", "..", "quest", "Assets", "Avatar")


def load(path):
    import bpy
    bpy.ops.wm.read_factory_settings(use_empty=True)
    folder = tempfile.mkdtemp(prefix="zr-iris-")
    with zipfile.ZipFile(path) as z:
        z.extractall(folder)
    files = [os.path.join(r, f) for r, _, fs in os.walk(folder) for f in fs]
    bpy.ops.import_scene.fbx(filepath=next(f for f in files if f.lower().endswith(".fbx")))
    rig = next(x for x in bpy.context.scene.objects if x.type == "ARMATURE")
    body = next(x for x in bpy.context.scene.objects if x.type == "MESH")
    colour = next(f for f in files if os.path.basename(f).startswith("tripo_rgb"))
    return rig, body, colour


def select(*objs, active=None):
    import bpy
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = active or objs[0]


def scale_to_height(rig, body):
    import bpy
    # FBX import may leave a rotation and scale on the objects: applied first, so the rest pose is in metres, +Z up.
    select(body)
    bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")
    for o in (rig, body):
        select(o)
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    k = HEIGHT / body.dimensions.z
    for o in (rig, body):
        o.scale = (k, k, k)
        select(o)
        bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    body.parent = rig
    return k


def uv_islands(bm):
    """The UV islands, each a list of (face index, wound counter-clockwise)."""
    uv = bm.loops.layers.uv.active
    parent = list(range(len(bm.faces)))

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a
    for e in bm.edges:
        if len(e.link_loops) != 2:
            continue
        l1, l2 = e.link_loops
        if (l1[uv].uv - l2.link_loop_next[uv].uv).length < 1e-6 and \
                (l1.link_loop_next[uv].uv - l2[uv].uv).length < 1e-6:
            parent[find(l1.face.index)] = find(l2.face.index)
    groups = {}
    for f in bm.faces:
        a = sum((l[uv].uv.x * l.link_loop_next[uv].uv.y - l.link_loop_next[uv].uv.x * l[uv].uv.y) for l in f.loops)
        groups.setdefault(find(f.index), []).append((f.index, a > 0))
    return list(groups.values())


def check(body):
    """Triangles, UV islands and faces folded over (winding against their island's majority)."""
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(body.data)
    tris = sum(len(f.verts) - 2 for f in bm.faces)
    groups = uv_islands(bm)
    bm.free()
    flipped = sum(min(sum(1 for _, up in g if up), sum(1 for _, up in g if not up)) for g in groups)
    return tris, len(groups), flipped


def blur(a, r):
    """A Gaussian of sigma ~r, by three box passes each way (numpy only: Blender's Python has no scipy)."""
    import numpy as np
    w = max(1, int(round(r * 1.2)))
    for axis in (0, 1):
        for _ in range(3):
            pad = [(w + 1, w) if i == axis else (0, 0) for i in range(2)]
            c = np.cumsum(np.pad(a, pad, mode="edge"), axis=axis)
            a = (np.take(c, np.arange(2 * w + 1, c.shape[axis]), axis=axis)
                 - np.take(c, np.arange(0, c.shape[axis] - 2 * w - 1), axis=axis)) / (2 * w + 1)
    return a


def make_mask(colour, out):
    """R lines, G orb and rings, B eyes: each the pixels amber enough, by where they are; A the lines' glow; at
    SIZE."""
    import numpy as np
    from PIL import Image
    a = np.asarray(Image.open(colour).convert("RGB"), dtype=np.float32) / 255
    n = a.shape[0]
    s = n / 4096  # ORB and EYES are in 4096's pixels
    t = np.clip((a.max(2) - a.min(2) - CHROMA + 0.06) / 0.12, 0, 1)
    amber = t * t * (3 - 2 * t) * (a[:, :, 0] > a[:, :, 2])  # warm only: no cool tint passes
    y, x = np.mgrid[0:n, 0:n].astype(np.float32)

    def near(c, r):
        return (x - c[0] * s) ** 2 + (y - c[1] * s) ** 2 < (r * s) ** 2
    orb = near(*ORB)
    eye = near(EYES[0][0], EYES[1]) | near(EYES[0][1], EYES[1])
    # The orb's and eyes' hot centres are near white, too pale for the amber key: there anything bright counts too.
    b = np.clip((a.max(2) - 0.55) / 0.2, 0, 1)
    hot = np.maximum(amber, b * b * (3 - 2 * b))
    m = np.stack([amber * ~orb * ~eye, hot * orb, hot * eye], axis=2)
    k = n // SIZE
    m = m.reshape(SIZE, k, SIZE, k, 3).mean(axis=(1, 3))
    glow = np.clip(blur(m[:, :, 0], GLOW) * GLOW_GAIN, 0, 1)
    m = np.concatenate([m, glow[:, :, None]], axis=2)
    Image.fromarray((m * 255 + 0.5).astype(np.uint8), "RGBA").save(out)
    return [float((m[:, :, c] > 0.5).mean()) for c in range(3)]


def node(tree, kind, **kw):
    n = tree.nodes.new(kind)
    for k, v in kw.items():
        setattr(n, k, v)
    return n


def preview_material(mask, colour):
    """The look roughly, for review renders only (glass with the colour texture's light): zr/Avatar is the look."""
    import bpy
    m = bpy.data.materials.new("iris-preview")
    m.use_nodes = True
    t = m.node_tree
    t.nodes.clear()
    L = t.links.new
    bsdf = node(t, "ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (0.012, 0.012, 0.016, 1)
    bsdf.inputs["Roughness"].default_value = 0.12
    bsdf.inputs["Coat Weight"].default_value = 1.0
    bsdf.inputs["Coat Roughness"].default_value = 0.03
    mt = node(t, "ShaderNodeTexImage", image=mask)
    sep = node(t, "ShaderNodeSeparateColor")
    L(mt.outputs["Color"], sep.inputs[0])
    s1 = node(t, "ShaderNodeMath", operation="ADD")
    L(sep.outputs[0], s1.inputs[0])
    L(sep.outputs[1], s1.inputs[1])
    s2 = node(t, "ShaderNodeMath", operation="ADD")
    L(s1.outputs[0], s2.inputs[0])
    L(sep.outputs[2], s2.inputs[1])
    ct = node(t, "ShaderNodeTexImage", image=colour)
    L(ct.outputs["Color"], bsdf.inputs["Emission Color"])
    glow = node(t, "ShaderNodeMath", operation="MULTIPLY")
    L(s2.outputs[0], glow.inputs[0])
    glow.inputs[1].default_value = 2.0
    L(glow.outputs[0], bsdf.inputs["Emission Strength"])
    out = node(t, "ShaderNodeOutputMaterial")
    L(bsdf.outputs[0], out.inputs["Surface"])
    return m


def build(zip_path, out):
    import bpy
    rig, body, colour = load(zip_path)
    k = scale_to_height(rig, body)
    body.name, rig.name = "iris", "iris-rig"
    tris, n, flipped = check(body)
    assert tris <= TRIANGLES, f"{tris} triangles, the spec allows {TRIANGLES}: decimate first"
    folder = os.path.dirname(os.path.abspath(out))
    mask_path, colour_path = os.path.join(folder, "iris-mask.png"), os.path.join(folder, "iris-colour.png")
    if not os.path.exists(colour_path):
        from PIL import Image
        Image.open(colour).convert("RGB").resize((SIZE, SIZE), Image.LANCZOS).save(colour_path)
    share = make_mask(colour_path, mask_path)
    mask, col = bpy.data.images.load(mask_path), bpy.data.images.load(colour_path)
    mask.colorspace_settings.name = "Non-Color"
    body.data.materials.clear()
    body.data.materials.append(preview_material(mask, col))
    for p in body.data.polygons:
        p.use_smooth = True
    for img in [i for i in bpy.data.images if i not in (mask, col)]:
        bpy.data.images.remove(img)  # Tripo's own textures, from the temp folder
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(out), relative_remap=True)
    print(f"iris: scaled x{k:.3f} to {body.dimensions.z:.3f} m; {tris} triangles (spec <= {TRIANGLES}); "
          f"{n} UV islands, {flipped} faces folded; {len(rig.data.bones)} bones; mask covers lines {share[0]:.1%}, "
          f"orb {share[1]:.2%}, eyes {share[2]:.3%} of the texture")


VIEWS = {  # direction to the camera, centre, width (metres); the body faces -Y
    "front": ((0, -1, 0), (0, 0, 0.86), 1.9),
    "side": ((1, 0, 0), (0, 0, 0.86), 1.9),
    "back": ((0, 1, 0), (0, 0, 0.86), 1.9),
    "three-quarter": ((0.57, -0.82, 0.1), (0, 0, 0.86), 1.9),
    "head": ((0.34, -0.94, 0.05), (0, -0.03, 1.55), 0.36),
    "chest": ((0, -1, 0), (0, 0, 1.25), 0.5),
    "hand": ((0, -1, 0), (0.3, 0, 0.8), 0.25),
    "feet": ((0.34, -0.9, 0.3), (0, -0.03, 0.08), 0.5),
}
BIG = ("front", "side", "back", "three-quarter")

# Test poses for the clay renders that check the skinning for tearing: each a list of (bone, world axis, degrees),
# turned about the bone's head in order, parents first (world axes, since Mixamo's bones' own are rolled every way).
# The body faces -Y, its left is +X. The concept's pose (a hand raised forward, open), a fist, a knee raised high, the
# head and torso turned.
POSES = {
    "reach": [("RightArm", "X", -75), ("RightForeArm", "X", -35), ("LeftForeArm", "X", -60), ("Spine1", "Z", 10)],
    "fist": [("LeftForeArm", "X", -90)] + [(f"LeftHand{f}{i}", "X", -80) for f in ("Index", "Middle", "Ring", "Pinky")
                                           for i in (1, 2, 3)] + [("LeftHandThumb2", "X", -40), ("LeftHandThumb3", "X", -40)],
    "knee": [("LeftUpLeg", "X", -95), ("LeftLeg", "X", 110), ("RightArm", "Y", -40)],
    "turn": [("Spine1", "Z", 15), ("Spine2", "Z", 15), ("Neck", "Z", 15), ("Head", "Z", 30), ("Head", "X", -15)],
}


def pose(rig, name):
    import bpy
    import mathutils
    for b in rig.pose.bones:
        b.matrix_basis = mathutils.Matrix.Identity(4)
    bpy.context.view_layer.update()
    for bone, axis, deg in POSES.get(name, []):
        b = rig.pose.bones["mixamorig:" + bone]
        h = b.head.copy()
        r = mathutils.Matrix.Rotation(math.radians(deg), 4, axis)
        b.matrix = mathutils.Matrix.Translation(h) @ r @ mathutils.Matrix.Translation(-h) @ b.matrix
        bpy.context.view_layer.update()


def camera(sc, view, wide):
    import mathutils
    d, c, w = VIEWS[view]
    cam = sc.camera
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = w
    d = mathutils.Vector(d).normalized()
    cam.location = mathutils.Vector(c) + d * 4
    cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
    sc.render.resolution_x, sc.render.resolution_y = (700, 1000) if wide else (800, 800)


def render(blend, folder):
    import bpy
    import mathutils
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    os.makedirs(folder, exist_ok=True)
    sc = bpy.context.scene
    body, rig = bpy.data.objects["iris"], bpy.data.objects["iris-rig"]
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    sc.collection.objects.link(cam)
    sc.camera = cam
    # Clay and wireframe: the mesh, at rest and in the test poses.
    sc.render.engine = "BLENDER_WORKBENCH"
    sh = sc.display.shading
    sh.light, sh.color_type, sh.single_color = "STUDIO", "SINGLE", (0.6, 0.6, 0.6)
    sh.show_object_outline = False
    wire = body.modifiers.new("wire", "WIREFRAME")
    wire.thickness, wire.use_replace = 0.0006, False
    for view in VIEWS:
        camera(sc, view, view in BIG)
        sc.render.filepath = os.path.join(folder, f"clay-{view}.png")
        bpy.ops.render.render(write_still=True)
    body.modifiers.remove(wire)
    for name in POSES:
        pose(rig, name)
        for view in ("front", "three-quarter"):
            camera(sc, view, True)
            sc.render.filepath = os.path.join(folder, f"pose-{name}-{view}.png")
            bpy.ops.render.render(write_still=True)
    pose(rig, None)
    # The look, roughly: a dark room with cool light to reflect.
    sc.render.engine = "BLENDER_EEVEE"
    w = bpy.data.worlds.new("room")
    w.use_nodes = True
    w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.004, 0.012, 0.016, 1)
    sc.world = w
    for name, loc, col, power in (("cyan-left", (-2.5, -1.5, 2.2), (0.3, 0.85, 1.0), 300),
                                  ("cyan-right", (2.5, -0.5, 1.4), (0.3, 0.85, 1.0), 200),
                                  ("rim", (0.5, 2.5, 2.5), (0.6, 0.8, 1.0), 250)):
        light = bpy.data.objects.new(name, bpy.data.lights.new(name, "AREA"))
        light.data.color, light.data.energy, light.data.size = col, power, 2.0
        light.location = loc
        light.rotation_euler = (mathutils.Vector((0, 0, 1)) - mathutils.Vector(loc)).to_track_quat("-Z", "Y").to_euler()
        sc.collection.objects.link(light)
    sc.view_settings.view_transform = "AgX"
    for view in VIEWS:
        camera(sc, view, view in BIG)
        sc.render.filepath = os.path.join(folder, f"look-{view}.png")
        bpy.ops.render.render(write_still=True)


def sheet(folder, reference):
    from PIL import Image
    small = ["head", "chest", "hand", "feet"]
    c = Image.open(reference).convert("RGB")
    c = c.resize((int(c.width * 1000 / c.height), 1000))
    for kind in ("look", "clay"):
        row = [Image.open(os.path.join(folder, f"{kind}-{v}.png")).convert("RGB") for v in BIG]
        tiles = [Image.open(os.path.join(folder, f"{kind}-{v}.png")).convert("RGB").resize((500, 500)) for v in small]
        s = Image.new("RGB", (c.width + 700 * 4 + 1000, 1000), (40, 40, 40))
        s.paste(c, (0, 0))
        x = c.width
        for im in row:
            s.paste(im, (x, 0))
            x += 700
        for i, t in enumerate(tiles):
            s.paste(t, (x + (i % 2) * 500, (i // 2) * 500))
        s.save(os.path.join(folder, f"sheet-{kind}.png"))
    poses = [Image.open(os.path.join(folder, f"pose-{p}-{v}.png")).convert("RGB")
             for p in POSES for v in ("front", "three-quarter")]
    s = Image.new("RGB", (350 * len(poses), 500))
    for i, im in enumerate(poses):
        s.paste(im.resize((350, 500)), (350 * i, 0))
    s.save(os.path.join(folder, "sheet-poses.png"))
    print(f"sheets in {folder}")


def heart_distance(body, rig):
    """uv1.x of each vertex: how far it is from the heart along the body, in metres. Along the skeleton (the shortest
    path through its joints from the heart, on Spine2 level with the orb, to where the vertex lies along its bones,
    averaged by its weights), so a glint running out to a hand goes up the shoulder and down the arm rather than
    across the gap to the hip; on the chest, round the orb, the straight distance to it where that is more."""
    import heapq

    import mathutils
    me = body.data
    uv = me.uv_layers.active
    # The orb's centre on the body: the point whose UVs are nearest the orb's place on the texture.
    target = mathutils.Vector((ORB[0][0] / 4096, 1 - ORB[0][1] / 4096))
    best = min(me.loops, key=lambda lp: (uv.data[lp.index].uv - target).length)
    orb = me.vertices[best.vertex_index].co.copy()
    bones = rig.data.bones
    heart_bone = bones["mixamorig:Spine2"]
    graph = {}

    def edge(a, b, d):
        graph.setdefault(a, []).append((b, d))
        graph.setdefault(b, []).append((a, d))
    for b in bones:
        edge(("h", b.name), ("t", b.name), b.length)
        if b.parent:
            p = b.parent
            near = min((("h", p.name), p.head_local), (("t", p.name), p.tail_local), key=lambda x: (x[1] - b.head_local).length)
            edge(("h", b.name), near[0], (near[1] - b.head_local).length)
    h, t = heart_bone.head_local, heart_bone.tail_local
    fx = max(0.0, min(1.0, (orb - h).dot(t - h) / (t - h).length_squared))
    edge("heart", ("h", heart_bone.name), fx * heart_bone.length)
    edge("heart", ("t", heart_bone.name), (1 - fx) * heart_bone.length)
    dist = {"heart": 0.0}
    queue = [(0.0, "heart")]
    while queue:
        d, n = heapq.heappop(queue)
        if d > dist.get(n, 1e9):
            continue
        for m, w in graph[n]:
            if d + w < dist.get(m, 1e9):
                dist[m] = d + w
                heapq.heappush(queue, (d + w, m))
    groups = {g.index: g.name for g in body.vertex_groups}
    per_vertex = []
    for v in me.vertices:
        total, acc = 0.0, 0.0
        for g in v.groups:
            b = bones.get(groups[g.group])
            if b is None or g.weight <= 0 or b.length < 1e-6:
                continue
            f = max(0.0, min(1.0, (v.co - b.head_local).dot(b.tail_local - b.head_local) / b.length ** 2))
            along = min(dist[("h", b.name)] + f * b.length, dist[("t", b.name)] + (1 - f) * b.length)
            if b == heart_bone:
                along = abs(f - fx) * b.length
            acc += g.weight * along
            total += g.weight
        per_vertex.append(max(acc / total if total else 0.0, (v.co - orb).length))
    layer = me.uv_layers.get("heart") or me.uv_layers.new(name="heart")
    me.uv_layers.active = me.uv_layers[0]
    for lp in me.loops:
        layer.data[lp.index].uv = (per_vertex[lp.vertex_index], 0)
    far = max(per_vertex)
    print(f"iris: heart at {tuple(round(c, 3) for c in orb)}, the body reaches {far:.2f} m from it along itself")


def export(blend, out=UNITY_DIR):
    import shutil

    import bpy
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(blend))
    body, rig = bpy.data.objects["iris"], bpy.data.objects["iris-rig"]
    os.makedirs(out, exist_ok=True)
    heart_distance(body, rig)
    for name, dest in (("iris-mask.png", "IrisMask.png"), ("iris-colour.png", "IrisColour.png")):
        shutil.copyfile(os.path.join(os.path.dirname(os.path.abspath(blend)), name), os.path.join(out, dest))
    select(body, rig)
    path = os.path.join(out, "Iris.fbx")
    # Facing Unity's +Z: Blender's FBX export turns its -Y, where iris faces, into Unity's +Z.
    bpy.ops.export_scene.fbx(filepath=os.path.abspath(path), use_selection=True, object_types={"ARMATURE", "MESH"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             mesh_smooth_type="OFF", add_leaf_bones=False, primary_bone_axis="Y",
                             secondary_bone_axis="X", armature_nodetype="NULL", bake_anim=False,
                             path_mode="STRIP", embed_textures=False)
    print(f"iris: {os.path.normpath(path)} and its textures")


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    {"build": build, "render": render, "sheet": sheet, "export": export}[args[0]](*args[1:])
