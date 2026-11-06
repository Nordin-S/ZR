"""The wrist device (P6, the wrist hub): a cuff on the left wrist with the hologram emitter the hand menu rises from.
Built from code, like the Hub's platform, so it can be tweaked and rebuilt. The design follows the user's Tripo
model (tripov2/): an open cuff, a ringed emitter with a raised lens, ribs sweeping down the sides. Tripo's mesh
itself can't carry a sharp look (thin triangles, overlapping shells), so it is rebuilt here.

The look is the Hub's: dark glossy obsidian lit by glowing cyan lines. No textures: four flat materials (obsidian,
metal, glow, lens), so it stays sharp however close the wrist comes to the eyes, and costs no texture memory. Its
edges are chamfered rather than rounded: a chamfer is a few faces, and its hard highlight is what makes hard-surface
look machined at a low triangle count.

    blender -b --factory-startup --python art/wrist-device/device.py -- $PWD/quest/Assets/Resources/Wrist/wrist-device.fbx

The app loads it from there (ZrWristDevice); its materials are set in code, by name.

Blender +Y is along the forearm toward the hand, +Z out of the back of the wrist, +X across it. Metres.
"""

import math
import sys

import bmesh
import bpy
from mathutils import Vector

# The wrist inside: an ellipse 6.2 cm across and 4.6 cm thick, the band 5 mm thick around it.
WRIST_X, WRIST_Z = 0.031, 0.023
THICK = 0.005
# Half the band's width along the arm: wide on top under the emitter, narrow underneath where the wrist bends.
HALF_TOP, HALF_BOTTOM = 0.024, 0.012
CHAMFER = 0.0012
# The glow groove along each edge of the band: in from the chamfer, how wide and how deep.
GROOVE_IN, GROOVE_WIDE, GROOVE_DEEP = 0.0008, 0.0010, 0.0006
CROWN = 0.0008
# A cuff, not a ring: it opens under the wrist, so the gap is centred at the bottom (-90 degrees).
GAP = 70
STEPS = 40
# Each end steps in to a smaller cap: a chamfer, scaled about the band's middle, reaching out along the band.
END_SCALE, END_OUT = 0.6, 0.0025
# The edge grooves glow across the top, near the emitter, and over the last steps before each end; between
# they stay dark panel lines. Elevation around the wrist, 90 at the top.
EDGE_GLOW_FROM, END_GLOW = 15, 3
# The ribs: a raised metal strip each side, in from the edge groove. They track the band's taper, so they sweep
# out from under the emitter and converge down the wrist's sides.
RIB_GAP, RIB_WIDE, RIB_HIGH = 0.0012, 0.0024, 0.0014

# The emitter's housing: an eye, pointed across the wrist, half sizes across the wrist and along the arm. Its points
# reach down the wrist's sides and settle into the band, so it sweeps out of the band rather than sitting on it.
HOUSE_X, HOUSE_Y = 0.027, 0.021
# How much longer the housing reaches toward the hand (+Y) than back: the device points where the hand does.
HOUSE_POINT = 0.18
HOUSE_HIGH = 0.004
# Inside this radius the deck is flat, for the rings and the lens; out from it to the points it falls to just above
# the band.
DECK_FLAT, DECK_POINT = 0.0175, 0.0012
AROUND = 48

SHELL, METAL, GLOW, LENS = range(4)


def band(bm):
    """The band: one machined cross-section swept around the wrist, from one side of the gap to the other."""

    def profile(w):
        e = w - CHAMFER
        g = e - GROOVE_IN
        r = g - GROOVE_WIDE - RIB_GAP
        right = [(w, CHAMFER), (w, THICK - CHAMFER), (e, THICK), (g, THICK), (g, THICK - GROOVE_DEEP),
                 (g - GROOVE_WIDE, THICK - GROOVE_DEEP), (g - GROOVE_WIDE, THICK),
                 (r, THICK), (r - CHAMFER / 2, THICK + RIB_HIGH), (r - RIB_WIDE + CHAMFER / 2, THICK + RIB_HIGH),
                 (r - RIB_WIDE, THICK), (0, THICK + CROWN)]
        left = [(-u, v) for u, v in reversed(right[:-1])]
        return [(-e, 0), (e, 0)] + right + left

    # Faces of the loop above (right side, then its mirror): the edge grooves' floors, and the ribs' sides and tops.
    groove = {6, 19}
    rib = {9, 10, 11, 14, 15, 16}

    def frame(t):
        p = Vector((WRIST_X * math.cos(t), 0, WRIST_Z * math.sin(t)))
        n = Vector((math.cos(t) / WRIST_X, 0, math.sin(t) / WRIST_Z)).normalized()
        along = Vector((-WRIST_X * math.sin(t), 0, WRIST_Z * math.cos(t))).normalized()
        return p, n, along

    def ring(p, n, pts):
        return [bm.verts.new((p.x + v * n.x, u, p.z + v * n.z)) for u, v in pts]

    t0, t1 = math.radians(-90 + GAP / 2), math.radians(270 - GAP / 2)
    rings, widths = [], []
    for i in range(STEPS + 1):
        t = t0 + (t1 - t0) * i / STEPS
        p, n, _ = frame(t)
        w = HALF_BOTTOM + (HALF_TOP - HALF_BOTTOM) * ((1 + math.sin(t)) / 2) ** 1.5
        rings.append(ring(p, n, profile(w)))
        widths.append(w)
    # The end caps' rings, out past each end.
    ends = []
    for t, i, out in ((t0, 0, -1), (t1, STEPS, 1)):
        p, n, along = frame(t)
        pts = [(u * END_SCALE, THICK / 2 + (v - THICK / 2) * END_SCALE) for u, v in profile(widths[i])]
        ends.append(ring(p + along * out * END_OUT, n, pts))
    m = len(rings[0])

    def strip(a, b, lit):
        for j in range(m):
            f = bm.faces.new((a[j], b[j], b[(j + 1) % m], a[(j + 1) % m]))
            f.material_index = METAL if j in rib else GLOW if j in groove and lit else SHELL

    for i in range(STEPS):
        t = t0 + (t1 - t0) * (i + 0.5) / STEPS
        up = math.degrees(math.atan2(math.sin(t), abs(math.cos(t))))
        strip(rings[i], rings[i + 1], up >= EDGE_GLOW_FROM or i < END_GLOW or i >= STEPS - END_GLOW)
    strip(ends[0], rings[0], True)
    strip(rings[-1], ends[1], True)
    for e in ends:
        bm.faces.new(e).material_index = SHELL


def band_top(x):
    """Height of the band's outer surface at a point across the top of the wrist."""
    ax, az = WRIST_X + THICK, WRIST_Z + THICK
    return az * math.sqrt(max(0.0, 1 - (x / ax) ** 2))


def housing(bm):
    """The emitter: rings from the housing's foot in to the lens's centre, all with AROUND points, so it is quads
    throughout and the lens's outline is as round as the housing's. A wide glow ring set into the deck, dark steps
    rising inside it, and the lens raised on a metal rim."""
    top0 = WRIST_Z + THICK

    def inside(x, y):
        # Two parabolas meeting at the points: half as tall again toward the hand (+Y).
        h = HOUSE_Y * (1 - (x / HOUSE_X) ** 2)
        return h > 0 and (-h <= y <= h * (1 + HOUSE_POINT * (1 - (x / HOUSE_X) ** 2)))

    def outline(k, s):
        # Every ring's point k lies on the same ray from the centre, so the rings nest and their faces never fold.
        p = 2 * math.pi * k / AROUND
        d = Vector((math.cos(p), math.sin(p), 0))
        lo, hi = 0.0, HOUSE_X
        for _ in range(40):
            mid = (lo + hi) / 2
            lo, hi = (mid, hi) if inside(*(d * mid).xy) else (lo, mid)
        return d * lo * s

    def circle(r):
        return lambda k: Vector((r * math.cos(2 * math.pi * k / AROUND), r * math.sin(2 * math.pi * k / AROUND), 0))

    def deck(x):
        s = min(1.0, max(0.0, (abs(x) - DECK_FLAT) / (HOUSE_X - DECK_FLAT)))
        s = s * s * (3 - 2 * s)
        flat = top0 + HOUSE_HIGH
        return flat + (band_top(x) + DECK_POINT - flat) * s

    # Each ring: (point on it for index k, height above the deck, or None for the foot, which sinks into the band,
    # and the material of the faces from it to the next ring).
    rings = [
        (lambda k: outline(k, 1.0), None, SHELL),
        (lambda k: outline(k, 1.0), -0.0012, SHELL),
        (lambda k: outline(k, 0.955), 0, SHELL),
        (lambda k: outline(k, 0.93).lerp(circle(0.0172)(k), 0.5), 0, SHELL),
        (circle(0.0172), 0, SHELL),
        (circle(0.0169), -0.0004, GLOW),
        (circle(0.0157), -0.0004, SHELL),
        (circle(0.0154), 0.0010, SHELL),
        (circle(0.0142), 0.0010, SHELL),
        (circle(0.0139), 0.0018, SHELL),
        (circle(0.0122), 0.0018, METAL),
        (circle(0.0122), 0.0046, METAL),
        (circle(0.0114), 0.0054, METAL),
        (circle(0.0108), 0.0054, GLOW),
        (circle(0.0102), 0.0054, LENS),
        (circle(0.0070), 0.0059, LENS),
        # Inside the dark lens a thin ring glows: the emitter's aperture.
        (circle(0.0040), 0.0061, GLOW),
        (circle(0.0034), 0.0061, LENS),
    ]
    verts = []
    for at, dz, _ in rings:
        row = []
        for k in range(AROUND):
            p = at(k)
            z = band_top(p.x) - 0.0015 if dz is None else deck(p.x) + dz
            row.append(bm.verts.new((p.x, p.y, z)))
        verts.append(row)
    for i in range(len(rings) - 1):
        a, b = verts[i], verts[i + 1]
        for k in range(AROUND):
            bm.faces.new((a[k], a[(k + 1) % AROUND], b[(k + 1) % AROUND], b[k])).material_index = rings[i][2]
    centre = bm.verts.new((0, 0, deck(0) + 0.0062))
    last = verts[-1]
    for k in range(AROUND):
        bm.faces.new((last[k], last[(k + 1) % AROUND], centre)).material_index = LENS


def materials():
    def principled(name, color, metallic, roughness, emission=None, strength=0.0):
        m = bpy.data.materials.new(name)
        m.use_nodes = True
        b = m.node_tree.nodes["Principled BSDF"]
        b.inputs["Base Color"].default_value = (*color, 1)
        b.inputs["Metallic"].default_value = metallic
        b.inputs["Roughness"].default_value = roughness
        if emission:
            b.inputs["Emission Color"].default_value = (*emission, 1)
            b.inputs["Emission Strength"].default_value = strength
        return m

    return [
        principled("wrist-obsidian", (0.010, 0.012, 0.016), 0.0, 0.16),
        principled("wrist-metal", (0.32, 0.34, 0.37), 1.0, 0.28),
        principled("wrist-glow", (0.0, 0.0, 0.0), 0.0, 0.5, (0.10, 0.85, 1.0), 2.5),
        principled("wrist-lens", (0.003, 0.010, 0.016), 0.0, 0.03, (0.02, 0.18, 0.26), 0.15),
    ]


def build():
    bm = bmesh.new()
    band(bm)
    housing(bm)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new("wrist-device")
    bm.to_mesh(mesh)
    bm.free()
    o = bpy.data.objects.new("wrist-device", mesh)
    bpy.context.scene.collection.objects.link(o)
    for m in materials():
        mesh.materials.append(m)
    # The cuff's end caps are its only n-gons: flat faces, so shade them flat; smoothed, their triangulation shows.
    for p in mesh.polygons:
        p.use_smooth = len(p.vertices) <= 4
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    # Chamfers meet their faces at 45 degrees and more: hard edges there, smooth along the curves.
    bpy.ops.object.shade_auto_smooth(angle=math.radians(35))
    # Flat faces keep flat normals and the chamfers take the bend, as machined parts shade.
    o.modifiers.new("weighted", "WEIGHTED_NORMAL").keep_sharp = True
    return o


def export(o, path):
    for x in bpy.context.scene.objects:
        x.select_set(x == o)
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, apply_scale_options="FBX_SCALE_ALL",
                             bake_space_transform=True, axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True,
                             mesh_smooth_type="FACE", use_tspace=False, path_mode="STRIP")


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    bpy.ops.wm.read_factory_settings(use_empty=True)
    o = build()
    depsgraph = bpy.context.evaluated_depsgraph_get()
    m = o.evaluated_get(depsgraph).to_mesh()
    m.calc_loop_triangles()
    print(f"wrist device: {len(m.loop_triangles)} triangles, {tuple(round(d * 100, 1) for d in o.dimensions)} cm")
    if args:
        export(o, args[0])


if __name__ == "__main__":
    main()
