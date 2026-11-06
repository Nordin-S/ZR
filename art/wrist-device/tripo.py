"""The user's Tripo wrist device (tripov3/, kept out of git) made ready for the headset, in place of device.py's.
Two steps, with the user's modelling between them:

    blender -b --factory-startup --python art/wrist-device/tripo.py -- blend art/wrist-device/tripov3/wd-tripov3.zip \\
        art/wrist-device/tripov3/wrist-device.blend

puts Tripo's model into device.py's frame, so ZrWristDevice places either the same way: +Y along the arm, +Z out of
the back of the wrist (the lens's facing), +X across, metres, the origin at the hole's centre. The round hole is
squashed to the 6.2 x 4.6 cm wrist device.py fits, along the lens's axis so the lens stays round, then SIZE larger
all round (the user's eye: it looked small on the wrist). A wire cylinder shows the wrist to model around.

The user then fixes the mesh by hand in that file (they cut the inner wall and closed the band's ends, 2026-11-06:
9,914 triangles to 7,372). Then

    blender -b --factory-startup --python art/wrist-device/tripo.py -- export art/wrist-device/tripov3/wd-tripov3.zip \\
        art/wrist-device/tripov3/wrist-device.blend $PWD/quest/Assets/Resources/Wrist

writes wrist-device.fbx and wrist-device-color.png there (ZrWristDevice loads them). New faces have no place in
Tripo's packed UV atlas, so the edited mesh is unwrapped afresh and each texel takes the colour of the nearest point
on Tripo's surface (framed again from the zip, so saving over the .blend can't spoil the source). Faces further than
REACH from it, the closed ends, come out black. Nearest point, not Blender's ray bake: the bake follows normals, and
with some edited faces facing in it left whole panels black (tried, 2026-11-06). zr/Device draws both sides, so those
faces need no fixing for the headset. One 1k texture (the user's call), with a glow mask (Tripo's bright cyan) in
alpha for zr/Device's emission.
"""

import os
import sys
import tempfile
import zipfile

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

WRIST_X, WRIST_Z = 0.031, 0.023  # device.py's: half the hole across and up, metres
SIZE = 1.075
TEXTURE = 1024
REACH = 0.0015  # metres: an edited face this close to Tripo's surface takes its colour
MARGIN = 4  # texels each UV island is grown by, so mip levels don't blend the black background in


def load(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    folder = tempfile.mkdtemp(prefix="zr-tripo-")
    with zipfile.ZipFile(path) as z:
        z.extractall(folder)
    fbx = next(os.path.join(r, f) for r, _, fs in os.walk(folder) for f in fs if f.endswith(".fbx"))
    image = next(os.path.join(r, f) for r, _, fs in os.walk(folder) for f in fs if f.lower().endswith((".jpg", ".png")))
    bpy.ops.import_scene.fbx(filepath=fbx)
    o = next(x for x in bpy.context.scene.objects if x.type == "MESH")
    for x in list(bpy.context.scene.objects):
        if x != o:
            bpy.data.objects.remove(x)
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    return o, image


def hole(tree, lo, hi, axis):
    """The hole's centre and size across the two other axes: where rays along `axis` pass through."""
    u, v = [i for i in range(3) if i != axis]
    free = []
    n = 60
    for i in range(n):
        for j in range(n):
            p = Vector((0, 0, 0))
            p[axis] = lo[axis] - 1
            p[u] = lo[u] + (hi[u] - lo[u]) * (i + 0.5) / n
            p[v] = lo[v] + (hi[v] - lo[v]) * (j + 0.5) / n
            d = Vector((0, 0, 0))
            d[axis] = 1
            margin = 0.08 * (hi[u] - lo[u])
            inside = lo[u] + margin < p[u] < hi[u] - margin and lo[v] + margin < p[v] < hi[v] - margin
            if inside and tree.ray_cast(p, d)[0] is None:
                free.append((p[u], p[v]))
    us, vs = [p[0] for p in free], [p[1] for p in free]
    c = Vector((0, 0, 0))
    c[u], c[v] = (min(us) + max(us)) / 2, (min(vs) + max(vs)) / 2
    return c, max(us) - min(us), max(vs) - min(vs), u, v


def frame(o):
    """Turn, centre and squash the mesh into device.py's frame."""
    bm = bmesh.new()
    bm.from_mesh(o.data)
    lo = Vector([min(v.co[i] for v in bm.verts) for i in range(3)])
    hi = Vector([max(v.co[i] for v in bm.verts) for i in range(3)])
    # The band's narrowest extent runs along the arm.
    axis = min(range(3), key=lambda i: hi[i] - lo[i])
    c, _, _, u, v = hole(BVHTree.FromBMesh(bm), lo, hi, axis)
    # The lens: the faces on the outermost cap, facing out; their area-weighted normal is "up".
    along = Vector((0, 0, 0))
    along[axis] = 1
    out = max(bm.faces, key=lambda f: (f.calc_center_median() - c).length - abs((f.calc_center_median() - c)[axis]))
    toward = (out.calc_center_median() - c)
    toward[axis] = 0
    lens = [f for f in bm.faces if abs(f.normal.dot(toward.normalized())) > 0.9
            and (f.calc_center_median() - c).dot(toward.normalized()) > 0.9 * toward.length]
    n = sum((f.normal * f.calc_area() * (1 if f.normal.dot(toward) > 0 else -1) for f in lens), Vector())
    n[axis] = 0
    up = n.normalized()
    across = along.cross(up)  # +X, so that X, Y (along), Z (up) is right-handed
    bm.transform(Matrix((across, along, up)).to_4x4() @ Matrix.Translation(-c))
    # The hole again in the new frame, then squash it to device.py's wrist.
    lo = Vector([min(v.co[i] for v in bm.verts) for i in range(3)])
    hi = Vector([max(v.co[i] for v in bm.verts) for i in range(3)])
    c, wide, high, _, _ = hole(BVHTree.FromBMesh(bm), lo, hi, 1)
    sx = 2 * WRIST_X / wide
    bm.transform(Matrix.Diagonal((sx * SIZE, sx * SIZE, 2 * WRIST_Z / high * SIZE, 1)) @ Matrix.Translation(-c))
    bm.normal_update()
    return bm


def source(zip_path):
    """Tripo's surface in the frame: triangles' corners (n, 3, 3), their UVs (n, 3, 2), and its texture (h, w, 4)."""
    o, image = load(zip_path)
    bm = frame(o)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    uv = bm.loops.layers.uv.active
    xyz = np.array([[loop.vert.co[:] for loop in f.loops] for f in bm.faces])
    uvs = np.array([[loop[uv].uv[:] for loop in f.loops] for f in bm.faces])
    img = bpy.data.images.load(image)
    w, h = img.size
    return xyz, uvs, np.array(img.pixels[:], dtype=np.float32).reshape(h, w, 4)


def blend(zip_path, out):
    o, image = load(zip_path)
    bm = frame(o)
    bm.to_mesh(o.data)
    bm.free()
    o.name = o.data.name = "wrist-device"
    mat = bpy.data.materials.new("wrist-textured")
    mat.use_nodes = True
    tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
    tex.image = bpy.data.images.load(image)
    tex.image.pack()
    mat.node_tree.links.new(tex.outputs["Color"], mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"])
    o.data.materials.clear()
    o.data.materials.append(mat)
    bpy.ops.mesh.primitive_cylinder_add(vertices=48, radius=1, depth=0.25, rotation=(1.5708, 0, 0))
    wrist = bpy.context.active_object
    wrist.name = "wrist (reference)"
    wrist.scale = (WRIST_X, WRIST_Z, 1)
    wrist.display_type = "WIRE"
    wrist.hide_select = True
    s = bpy.context.scene.unit_settings
    s.system, s.length_unit = "METRIC", "CENTIMETERS"
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(out))
    print(f"tripo: {out}")


def unwrap(o):
    """A fresh UV map for the edited mesh, the only one; returns its triangles' corners and UVs, as source()."""
    me = o.data
    me.uv_layers.new(name="UVMap-new")
    me.uv_layers.active = me.uv_layers["UVMap-new"]
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=1.15, island_margin=0.004, area_weight=0.0, scale_to_bounds=True)
    bpy.ops.object.mode_set(mode="OBJECT")
    # By name: a layer reference goes stale across mode switches.
    for layer in [u.name for u in me.uv_layers if u.name != "UVMap-new"]:
        me.uv_layers.remove(me.uv_layers[layer])
    me.uv_layers["UVMap-new"].name = "UVMap"
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.transform(o.matrix_world)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    uv = bm.loops.layers.uv.active
    xyz = np.array([[loop.vert.co[:] for loop in f.loops] for f in bm.faces])
    uvs = np.array([[loop[uv].uv[:] for loop in f.loops] for f in bm.faces])
    bm.free()
    return xyz, uvs


def transfer(src, dst):
    """The texture for dst's UVs: each texel the colour at the nearest point on src, black beyond REACH."""
    sxyz, suvs, simg = src
    sh, sw = simg.shape[:2]
    tree = BVHTree.FromPolygons([tuple(t) for t in sxyz.reshape(-1, 3)], [(3 * i, 3 * i + 1, 3 * i + 2)
                                for i in range(len(sxyz))])
    img = np.zeros((TEXTURE, TEXTURE, 4), np.float32)
    img[..., 3] = 1
    filled = np.zeros((TEXTURE, TEXTURE), bool)
    far = 0
    for xyz, uv in zip(*dst):
        uv = uv * TEXTURE
        (x0, y0), (x1, y1) = np.floor(uv.min(0)).astype(int), np.ceil(uv.max(0)).astype(int)
        xs, ys = np.meshgrid(np.arange(max(x0, 0), min(x1, TEXTURE)), np.arange(max(y0, 0), min(y1, TEXTURE)))
        p = np.stack([xs.ravel() + 0.5, ys.ravel() + 0.5], 1)
        m = np.array([uv[1] - uv[0], uv[2] - uv[0]]).T
        if abs(np.linalg.det(m)) < 1e-12:
            continue
        vw = np.linalg.solve(m, (p - uv[0]).T).T
        k = np.column_stack([1 - vw.sum(1), vw])
        inside = (k >= -1e-4).all(1)
        for (px, py), w in zip(p[inside].astype(int), k[inside]):
            filled[py, px] = True
            at, _, i, dist = tree.find_nearest(Vector(w @ xyz))
            if at is None or dist > REACH:
                far += 1
                continue
            # The nearest point's UV, by its barycentric weights in Tripo's triangle.
            a, b, c = sxyz[i]
            v0, v1, v2 = b - a, c - a, np.array(at[:]) - a
            d00, d01, d11, d20, d21 = v0 @ v0, v0 @ v1, v1 @ v1, v2 @ v0, v2 @ v1
            den = d00 * d11 - d01 * d01 or 1e-20
            bv, bw = (d11 * d20 - d01 * d21) / den, (d00 * d21 - d01 * d20) / den
            su = (1 - bv - bw) * suvs[i][0] + bv * suvs[i][1] + bw * suvs[i][2]
            sx, sy = np.clip(su[0] * sw, 0, sw - 1.001), np.clip(su[1] * sh, 0, sh - 1.001)
            ix, iy, fx, fy = int(sx), int(sy), sx % 1, sy % 1
            img[py, px, :3] = ((simg[iy, ix] * (1 - fx) + simg[iy, ix + 1] * fx) * (1 - fy)
                               + (simg[iy + 1, ix] * (1 - fx) + simg[iy + 1, ix + 1] * fx) * fy)[:3]
    for _ in range(MARGIN):
        grown, g = img.copy(), filled.copy()
        for dy, dx in ((0, 1), (0, -1), (1, 0), (-1, 0)):
            take = np.roll(filled, (dy, dx), (0, 1)) & ~g
            grown[take] = np.roll(img, (dy, dx), (0, 1))[take]
            g |= take
        img, filled = grown, g
    print(f"tripo: {int(filled.sum())} texels used, {far} black (beyond REACH)")
    return img


def glow(img):
    """The glow mask in alpha: Tripo's bright cyan."""
    r, g, b = img[..., 0], img[..., 1], img[..., 2]

    def smooth(e0, e1, x):
        t = np.clip((x - e0) / (e1 - e0), 0, 1)
        return t * t * (3 - 2 * t)

    img[..., 3] = smooth(0.10, 0.30, np.minimum(g, b) - r) * smooth(0.25, 0.55, np.maximum(g, b))
    print(f"tripo: {float((img[..., 3] > 0.5).mean()) * 100:.1f}% glows")


def export(zip_path, edited, out):
    src = source(zip_path)
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(edited))
    o = bpy.data.objects["wrist-device"]
    for x in list(bpy.data.objects):
        if x is not o:
            bpy.data.objects.remove(x)
    img = transfer(src, unwrap(o))
    glow(img)
    tex = bpy.data.images.new("wrist-device-color", TEXTURE, TEXTURE, alpha=True)
    tex.pixels[:] = img.ravel()
    tex.filepath_raw = os.path.join(out, "wrist-device-color.png")
    tex.file_format = "PNG"
    tex.save()
    o.data.materials.clear()
    o.data.materials.append(bpy.data.materials.new("wrist-textured"))
    o.data.calc_loop_triangles()
    dims = tuple(round(x * 100, 1) for x in o.dimensions)
    print(f"tripo: {len(o.data.loop_triangles)} triangles, {dims} cm")
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    bpy.ops.export_scene.fbx(filepath=os.path.join(out, "wrist-device.fbx"), use_selection=True,
                             apply_scale_options="FBX_SCALE_ALL", bake_space_transform=True, axis_forward="-Z",
                             axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="FACE", use_tspace=False,
                             path_mode="STRIP")


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:]
    {"blend": blend, "export": export}[args[0]](*args[1:])
