"""Redesign concepts for the Hub's platform (P8, 2026-11-03): form studies toward TRON's architecture, path-traced from
the look views with the platform's materials and sky, for the user to pick a direction before it is built into
platform.py and baked.

    blender -b art/hub/hub.blend --python art/hub/concepts.py -- <a|b|c|all> <out dir> [samples] [scale]

Never saves hub.blend. What TRON's architecture asks for and the current platform lacks: calm monolithic volumes,
light that traces the form (edges, steps, seams) rather than lines laid on a flat floor, levels, framing, no clutter.
The walkable floor stays flat at z = 0 (ZrLocomotion keeps the user on it): a sunken map sits under glass.

  a  Terraces: the map three lit steps down in a well under a glass floor, light in the deck's seams leading to it,
     a raised outer ring for the windows, slim faceted monoliths leaning out to a floating halo roof, open to the sky.
  b  Infinity edge: no roof. A shallow lit map recess, the deck stepping down outward in lit tiers past a glass
     parapet, six blades rising to a floating ring of light.
  c  Cathedral: closest to the reference. The map two steps down under glass, heavy pillars leaning in to a closed
     ceiling with lit radial beams and a ring well holding the ceiling's map.
The user picked a hybrid (2026-11-03): b's deck stepping down past a glass parapet, under the closed ceiling, with
the core at its centre. It is built in platform.py, which kept the pillars and ceiling it had.
"""

import math
import sys

import bpy
from mathutils import Vector

REPO = "/home/naqstt/Work/repos/zr"
P = {"__name__": "platform"}
exec(open(f"{REPO}/art/hub/platform.py").read(), P)
L = {"__name__": "look"}
exec(open(f"{REPO}/art/hub/look.py").read(), L)
Builder, hp, corner, side_normal, inset, newell, centroid = (P[n] for n in (
    "Builder", "hp", "corner", "side_normal", "inset", "newell", "centroid"))
UP, DOWN = Vector((0, 0, 1)), Vector((0, 0, -1))

# Material slots per object (Builder face indices).
OBS, GAP, TI = 0, 1, 2      # PlatformDeck / PlatformCanopy
CY, AM = 0, 1               # PlatformGlow


def ring_strip(g, r, z, facing, width, mat=CY, t0=0.0, t1=1.0, sides=range(6)):
    """A glowing line round the hexagon of circumradius r: facing up, down, in (toward the centre) or out."""
    for k in sides:
        n = {"up": UP, "down": DOWN, "in": -side_normal(k), "out": side_normal(k)}[facing]
        a, b = hp(r, k, t0, z) + n * 0.002, hp(r, k, t1, z) + n * 0.002
        g.strip(a, b, n, width, mat)


def plates(b, r0, r1, rows, per_side, z=0.0, gap=0.02, depth=0.04):
    for k in range(6):
        for j in range(rows):
            ra, rb = r0 + (r1 - r0) * j / rows, r0 + (r1 - r0) * (j + 1) / rows
            for i in range(per_side):
                ta, tb = i / per_side, (i + 1) / per_side
                quad = [hp(ra, k, ta, z), hp(ra, k, tb, z), hp(rb, k, tb, z), hp(rb, k, ta, z)]
                b.prism(inset(quad, gap / 2), z - depth, OBS, bevel=0.006)
    b.loft([(r0, z - 0.03), (r1, z - 0.03)], GAP)


def seam_lights(g, r0, r1, z=-0.006, width=0.014, rings=()):
    """Light down in the seams between plates: along the six corner lines, and round any ring radii."""
    for k in range(6):
        g.strip(corner(k) * r0 + Vector((0, 0, z)), corner(k) * r1 + Vector((0, 0, z)), UP, width, CY)
    for r in rings:
        ring_strip(g, r, z, "up", width)


def well(b, g, r_map, z_map, r_top, steps):
    """The map sunk `steps` lit steps below the floor, each riser's top edge a line of light."""
    profile = [(r_map, z_map)]
    for i in range(1, steps + 1):
        r_prev = r_map + (r_top - r_map) * (i - 1) / steps
        r_i = r_map + (r_top - r_map) * i / steps
        z_i = z_map * (1 - i / steps)
        profile += [(r_prev, z_i), (r_i, z_i)]
        ring_strip(g, r_prev, z_i - 0.025, "in", 0.02)
    b.loft(profile, OBS)
    # The map's own frame: one crisp line where it meets the well.
    ring_strip(g, r_map - 0.03, z_map + 0.001, "up", 0.03)


def map_face(coll, mats, r, z, name="PlatformCenter", down=False):
    b = Builder()
    b.face([hp(r, k, 0, z) for k in range(6)], 0, DOWN if down else UP)
    obj = b.make(name, [mats["map"]], coll)
    uv = obj.data.uv_layers.new(name="UVMap")
    for loop in obj.data.loops:
        v = obj.data.vertices[loop.vertex_index].co
        uv.data[loop.index].uv = (v.x / (2 * r) + 0.5, v.y / (2 * r) + 0.5)
    return obj


def glass_floor(glass, b, r):
    """Walkable glass over a sunken map, framed in brushed metal."""
    glass.face([hp(r, k, 0, -0.002) for k in range(6)], 0, UP)
    b.loft([(r, 0.004), (r + 0.08, 0.004)], TI)


def parapet(glass, b, g, r, z, h=1.0):
    for k in range(6):
        a, c = hp(r, k, 0, z), hp(r, k, 1, z)
        glass.face([a, c, c + UP * h, a + UP * h], 1, -side_normal(k))
        top_a, top_c = a + UP * (h + 0.02), c + UP * (h + 0.02)
        b.box(top_a, top_c, UP, 0.04, side_normal(k), 0.06, TI)
    ring_strip(g, r, z + h + 0.041, "up", 0.012)


def monolith(b, g, k, r0, z0, r1, z1, d, w, flat, seams=(0.0,), shrink=0.6):
    """A faceted column at corner k from radius r0 at z0 to r1 at z1: a five-sided section with a flat face toward the
    centre carrying lines of light at offsets `seams` (fractions of the flat face's half width)."""
    def section(r, z, s):
        c, u = corner(k) * r + Vector((0, 0, z)), corner(k)
        v = Vector((-u.y, u.x, 0))
        pts = [(d, 0), (0.2 * d, w), (-d, flat / 2), (-d, -flat / 2), (0.2 * d, -w)]
        return [c + u * (pu * s) + v * (pv * s) for pu, pv in pts]

    low, high = section(r0, z0, 1.0), section(r1, z1, shrink)
    b.frustum(low, high, OBS)
    n = newell([low[2], low[3], high[3], high[2]]).normalized()
    for f in seams:
        a = low[2].lerp(low[3], 0.5 + f / 2)
        c = high[2].lerp(high[3], 0.5 + f / 2)
        g.strip(a + n * 0.003, c + n * 0.003, n, 0.03, CY)


def halo(b, g, r_in, r_out, z, t, lines=()):
    """A floating hexagonal ring: underside, inner edge, top, outer fascia; lit along its inner edge."""
    b.loft([(r_out, z), (r_in, z), (r_in, z + t), (r_out, z + t), (r_out, z)], OBS)
    ring_strip(g, r_in, z + 0.03, "in", 0.03)
    for r in lines:
        ring_strip(g, r, z - 0.001, "down", 0.03)


def concept_a(mats, coll):
    deck, canopy, g, glass = Builder(), Builder(), Builder(), Builder()
    r_map, r_top = 2.6, 3.5
    map_face(coll, mats, r_map, -0.75 + 0.001)
    well(deck, g, r_map, -0.75, r_top, 3)
    glass_floor(glass, deck, r_top)
    plates(deck, r_top + 0.08, 7.0, 3, 3)
    seam_lights(g, r_top + 0.3, 7.0)
    # The step up to the outer ring, where the windows stand: its riser lit, its outer edge the platform's horizon.
    h, r_edge = 0.25, 9.6
    deck.loft([(7.0, 0), (7.0, h - 0.03), (r_edge, h - 0.03), (r_edge, -0.8)], OBS)
    plates(deck, 7.0, r_edge, 1, 4, z=h)
    ring_strip(g, 7.0, h - 0.025, "in", 0.025)
    ring_strip(g, r_edge, h - 0.08, "out", 0.03)
    parapet(glass, deck, g, 9.4, h)
    for k in range(6):
        monolith(canopy, g, k, 9.0, h, 9.7, 6.6, 0.45, 0.42, 0.14)
    halo(canopy, g, 6.2, 10.2, 6.6, 0.4, lines=(6.7, 8.6))
    # The map's echo floating in the oculus.
    for r in (2.7, 2.2):
        ring_strip(g, r, 6.9, "down", 0.04)
    return deck, canopy, g, glass


def concept_b(mats, coll):
    deck, canopy, g, glass = Builder(), Builder(), Builder(), Builder()
    r_map = 3.0
    map_face(coll, mats, r_map, -0.1 + 0.001)
    well(deck, g, r_map, -0.1, 3.3, 2)
    plates(deck, 3.3, 7.2, 2, 4)
    seam_lights(g, 3.5, 7.2, rings=(5.25,))
    # The edge steps down outward, each riser lit: the deck reads as floating over the city.
    radii, drop = [7.2, 8.0, 8.8, 9.6], 0.3
    # Each riser down, then the tread out to the next one; the last goes down to the platform's underside.
    walk = []
    for i, r in enumerate(radii):
        z = -drop * i
        walk += [(r, z), (r, z - drop if i + 1 < len(radii) else -2.4)]
        ring_strip(g, r, z - 0.025, "out", 0.025)
    deck.loft(walk, OBS)
    parapet(glass, deck, g, 7.15, 0.0)
    for k in range(6):
        monolith(canopy, g, k, 9.2, -0.9, 7.9, 7.0, 0.08, 0.6, 0.5, seams=(-0.6, 0.6), shrink=0.35)
    halo(canopy, g, 7.4, 8.3, 7.0, 0.14, lines=(7.85,))
    return deck, canopy, g, glass


def concept_c(mats, coll):
    deck, canopy, g, glass = Builder(), Builder(), Builder(), Builder()
    r_map, r_top = 3.0, 3.6
    map_face(coll, mats, r_map, -0.4 + 0.001)
    well(deck, g, r_map, -0.4, r_top, 2)
    glass_floor(glass, deck, r_top)
    plates(deck, r_top + 0.08, 7.0, 3, 3)
    seam_lights(g, r_top + 0.3, 7.0)
    h, r_edge = 0.15, 9.8
    deck.loft([(7.0, 0), (7.0, h - 0.03), (r_edge, h - 0.03), (r_edge, -0.8)], OBS)
    plates(deck, 7.0, r_edge, 1, 4, z=h)
    ring_strip(g, 7.0, h - 0.025, "in", 0.025)
    ring_strip(g, 7.0, h - 0.025, "in", 0.025, mat=AM, t0=0.44, t1=0.56)
    parapet(glass, deck, g, 9.5, h)
    zc = 6.2
    for k in range(6):
        monolith(canopy, g, k, 9.3, h, 8.1, zc, 0.8, 1.0, 0.6, seams=(-0.75, 0.75), shrink=0.75)
    # The ceiling: one dark plane from the pillars to a ring well, lit radial beams under it.
    canopy.loft([(9.9, zc), (3.4, zc), (3.4, 7.6), (3.4 + 0.01, 7.6)], OBS)
    canopy.loft([(9.9, zc + 0.6), (9.9, zc)], OBS)
    ring_strip(g, 3.4, zc + 0.03, "in", 0.03)
    ring_strip(g, 3.4, 7.3, "in", 0.02)
    ring_strip(g, 8.0, zc - 0.001, "down", 0.03)
    for k in range(6):
        a, c = corner(k) * 3.6 + Vector((0, 0, zc - 0.15)), corner(k) * 8.4 + Vector((0, 0, zc - 0.15))
        canopy.box(a, c, UP, 0.3, Vector((-corner(k).y, corner(k).x, 0)), 0.25, OBS)
        g.strip(a + Vector((0, 0, -0.151)), c + Vector((0, 0, -0.151)), DOWN, 0.03, CY)
    map_face(coll, mats, 3.4, 7.6, name="PlatformCeilingMap", down=True)
    return deck, canopy, g, glass


CONCEPTS = {"a": concept_a, "b": concept_b, "c": concept_c}


def build(which):
    sc = P["scene"]()
    bpy.context.window.scene = sc
    for o in list(sc.collection.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    mats = P["materials"]()
    # The floor's map texture is gone from platform.py with the core; a plain glow stands in for it.
    mats["map"] = P["material"]("ConceptMap", lambda nt: P["emission"](nt, P["CYAN"], 0.4).outputs["Emission"])
    # The bake rolls the strips' light off below white (KNEE); a path-traced render clips it to white instead, which
    # hides their colour, so they glow less here.
    for m in ("cyan", "amber"):
        mats[m].node_tree.nodes["Emission"].inputs["Strength"].default_value = 1.6
    glass_mat = P["material"]("ConceptGlass", lambda nt: glass_bsdf(nt))
    coll = sc.collection
    deck, canopy, g, glass = CONCEPTS[which](mats, coll)
    deck.make("PlatformDeck", [mats["obsidian"], mats["gap"], mats["titanium"]], coll)
    canopy.make("PlatformCanopy", [mats["obsidian"], mats["gap"], mats["titanium"]], coll)
    g.make("PlatformGlow", [mats["cyan"], mats["amber"]], coll)
    if glass.faces:
        glass.make("PlatformGlass", [glass_mat, mats["railglass"]], coll)
    for name in ("PlatformDeck", "PlatformCanopy"):
        P["surfaces"](bpy.data.objects[name])
    return sc


def glass_bsdf(nt):
    # Faint, as the headset would blend it: Cycles' transmissive glass mirrors the sky over the whole well.
    p = P["principled"](nt, (0.02, 0.05, 0.07), 0.05)
    p.inputs["Alpha"].default_value = 0.12
    return p.outputs["BSDF"]


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    which, out = args[0], args[1]
    samples = int(args[2]) if len(args) > 2 else 64
    scale = float(args[3]) if len(args) > 3 else 0.6
    views = f"{REPO}/quest/Assets/Environments/Hub/Look.txt"
    for c in (CONCEPTS if which == "all" else [which]):
        sc = build(c)
        polys = sum(len(o.data.polygons) for o in sc.collection.objects if o.type == "MESH")
        print(f"zr concept {c}: {polys} faces", flush=True)
        L["render"](sc, views, f"{out}/{c}", samples, scale, view="AgX")


main()
