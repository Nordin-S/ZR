"""The Hub's platform (P8): a hexagonal command deck, built from code so it can be tweaked and rebuilt. Its centre is
the core (2026-11-03, after the user's reference image): a glass orb of amber circuitry floating over a round well of
machined rings, Claude's presence in the Hub. The deck runs out to a honeycomb force field between the pillars and
steps down outward under it.

Run inside hub.blend (blender-mcp or the Python console):
    exec(open("/path/to/art/hub/platform.py").read()); build()
then bake() and export(). Or headless, all three and a save (`./dev.sh hub-bake [draft] [Object=size]...`):
    blender -b art/hub/hub.blend --python art/hub/platform.py -- [draft] [PlatformDeck=4096]
A draft bake (a quarter of each texture's size, 64 samples) takes a minute or two instead of ~20, for tuning the look
with `./dev.sh look`; never commit one. Everything lands in the `Platform` scene, which uses the Hub's sky as its world so the bake
is lit like the skybox the headset shows.

Blender +Y is the user's forward in Unity, +Z is up. The hexagon has corners at 0, 60, ... degrees, so a flat side
faces the user and pillars (next step) stand at the corners, out of the forward view.
"""

import fnmatch
import math
import random

import bmesh
import bpy
from mathutils import Vector

REPO = "/home/naqstt/Work/repos/zr"
TEXTURES = REPO + "/art/hub/textures"
UNITY = REPO + "/quest/Assets/Environments/Hub"

# The centre: a round ledge (radius) down into the core's well; the deck's tiles morph from its circle out to the
# hexagon (circumradius R_B). Past it the deck steps down outward in lit tiers, under the force field.
R_LEDGE = 3.2
LIP = 0.14        # the ledge's brushed lip, on the tiles
LIP_Z = 0.012
WELL_Z = -0.35
R_B = 8.42
TIERS = [R_B, 9.0, 9.6, 10.2]
TIER_DROP = 0.3
EDGE_Z = -1.3     # the slab's outer face goes down to here, from the last tier
GAP = 0.02        # between tiles
TILE_T = 0.04
BEVEL = 0.006
BASE_Z = -0.025   # floor of the gaps between tiles
TILE_ROWS, TILE_SIDE = 4, 6   # rows from the ledge to the deck's edge, tiles along each side

PILLAR_FOOT = -2 * TIER_DROP   # the pillars rise from the second tier

# Pillars stand on the corners; the roof's eave beam joins their tops and its slopes rise to a closed centre.
PILLAR_OUT = 9.05
EAVE_IN, EAVE_OUT = 8.1, 9.25
EAVE_LOW, EAVE_HIGH, EAVE_TOP = 6.0, 6.35, 6.7
R_CEILING = 3.4
CEILING_Z = 7.4

CYAN = (0.25, 0.85, 1.0)
AMBER = (1.0, 0.45, 0.08)

# The panorama the headset shows (art/hub/sky.py: the planet below, the sun over its rim), so the bake is lit by the
# sky that is seen. Turned by SKY_TURN about +Z to match Unity: zr/SkyGrade at 180 degrees puts the image's seam, where
# sky.py puts the planet, straight ahead (+Y here, +z in Unity), and the sun ahead to the right.
SKY = UNITY + "/HubSkySpace.png"
SKY_TURN = 90


def corner(k):
    a = math.radians(60 * (k % 6))
    return Vector((math.cos(a), math.sin(a), 0))


def hp(r, k, t, z=0.0):
    """A point on the hexagon of circumradius r, on side k (corner k to k+1) at fraction t."""
    p = corner(k).lerp(corner(k + 1), t) * r
    p.z = z
    return p


def side_normal(k):
    a = math.radians(60 * k + 30)
    return Vector((math.cos(a), math.sin(a), 0))


def newell(pts):
    n = Vector()
    for i, a in enumerate(pts):
        b = pts[(i + 1) % len(pts)]
        n.x += (a.y - b.y) * (a.z + b.z)
        n.y += (a.z - b.z) * (a.x + b.x)
        n.z += (a.x - b.x) * (a.y + b.y)
    return n


def centroid(pts):
    return sum(pts, Vector()) / len(pts)


def inset(poly, d):
    """A convex polygon in the XY plane shrunk by d on every edge."""
    n = len(poly)
    ccw = newell(poly).z > 0
    lines = []
    for i in range(n):
        a, b = poly[i], poly[(i + 1) % n]
        e = (b - a).normalized()
        inward = Vector((-e.y, e.x, 0)) if ccw else Vector((e.y, -e.x, 0))
        lines.append((a + inward * d, e))
    out = []
    for i in range(n):
        (p1, d1), (p2, d2) = lines[i - 1], lines[i]
        den = d1.x * d2.y - d1.y * d2.x
        t = ((p2.x - p1.x) * d2.y - (p2.y - p1.y) * d2.x) / den
        q = p1 + d1 * t
        q.z = poly[i].z
        out.append(q)
    return out


class Builder:
    """Faces and their materials; every face is turned to agree with a hint direction, so normals never need
    recalculating on these open meshes."""

    def __init__(self):
        self.verts, self.faces, self.mats = [], [], []
        # Faces in different groups don't share edges, so each group unwraps as its own UV islands: a hexagonal ring
        # left whole would pack with its empty middle.
        self.groups = []
        self.group = 0
        self.uvs = []
        # Every glowing strip, for the glow baked round it: (a, b, normal, width, mat, reach).
        self.strips = []

    def face(self, pts, mat, hint, uv=None):
        pts = [p.copy() for p in pts]
        uv = list(uv) if uv else [(0, 0)] * len(pts)
        if newell(pts).dot(hint) < 0:
            pts.reverse()
            uv.reverse()
        self.uvs += uv
        base = len(self.verts)
        self.verts += pts
        self.faces.append(list(range(base, base + len(pts))))
        self.mats.append(mat)
        self.groups.append(self.group)

    def loft(self, profile, mat, sides=range(6), t0=0.0, t1=1.0):
        """A hexagonal ring swept along a (radius, z) profile. Walk the profile so the visible side is on the left:
        inner to outer across a top, downward on an outside face."""
        mats = mat if isinstance(mat, list) else [mat] * (len(profile) - 1)
        for k in sides:
            self.group += 1
            for i in range(len(profile) - 1):
                (r0, z0), (r1, z1) = profile[i], profile[i + 1]
                n2 = (-(z1 - z0), r1 - r0)
                hint = side_normal(k) * n2[0] + Vector((0, 0, n2[1]))
                self.face([hp(r0, k, t0, z0), hp(r0, k, t1, z0), hp(r1, k, t1, z1), hp(r1, k, t0, z1)], mats[i], hint)

    def prism(self, top, z_bottom, mat, bevel=0.0):
        """A slab under a convex top polygon, its top edge chamfered; no bottom face."""
        self.group += 1
        c = centroid(top) + Vector((0, 0, -0.5 * (top[0].z - z_bottom)))
        up = Vector((0, 0, 1))
        upper = inset(top, bevel) if bevel else top
        mid = [p + Vector((0, 0, -bevel)) for p in top]
        low = [Vector((p.x, p.y, z_bottom)) for p in top]
        self.face(upper, mat, up)
        n = len(top)
        for i in range(n):
            j = (i + 1) % n
            if bevel:
                quad = [upper[i], upper[j], mid[j], mid[i]]
                self.face(quad, mat, centroid(quad) - c)
            quad = [mid[i], mid[j], low[j], low[i]]
            self.face(quad, mat, centroid(quad) - c)

    def box(self, a, b, ax1, w1, ax2, w2, mat, faces=None):
        """A beam from a to b with a w1 x w2 cross-section along ax1, ax2."""
        self.group += 1
        c = (a + b) / 2
        h1, h2 = ax1.normalized() * w1 / 2, ax2.normalized() * w2 / 2
        corners = [h1 + h2, -h1 + h2, -h1 - h2, h1 - h2]
        ends = [[a + q for q in corners], [b + q for q in corners]]
        for i in range(4):
            j = (i + 1) % 4
            quad = [ends[0][i], ends[0][j], ends[1][j], ends[1][i]]
            self.face(quad, mat, centroid(quad) - c)
        for e in ends:
            self.face(e, mat, centroid(e) - c)

    def frustum(self, low, high, mat):
        """A block from a convex polygon to another above it with as many corners; no bottom face."""
        self.group += 1
        c = centroid(low + high)
        self.face(high, mat, centroid(high) - c)
        for i in range(len(low)):
            j = (i + 1) % len(low)
            quad = [low[i], low[j], high[j], high[i]]
            self.face(quad, mat, centroid(quad) - c)

    def slab(self, poly, z0, z1, mat, bevel=0.0):
        """A closed block under a convex polygon from z0 up to z1, its top edge chamfered."""
        self.prism([Vector((p.x, p.y, z1)) for p in poly], z0, mat, bevel)
        self.face([Vector((p.x, p.y, z0)) for p in poly], mat, Vector((0, 0, -1)))

    def plate(self, quad, normal, depth, mat, bevel=0.0):
        """A panel whose face `quad` looks along `normal`, `depth` thick behind it, its face edges chamfered."""
        self.group += 1
        n = normal.normalized()
        u = (quad[1] - quad[0]).normalized()
        v = n.cross(u)
        o = quad[0]
        flat = [Vector(((p - o).dot(u), (p - o).dot(v), 0)) for p in quad]
        face = [o + u * q.x + v * q.y for q in inset(flat, bevel)] if bevel else quad
        mid = [p - n * bevel for p in quad]
        back = [p - n * depth for p in quad]
        c = centroid(quad) - n * depth / 2
        self.face(face, mat, n)
        for i in range(len(quad)):
            j = (i + 1) % len(quad)
            if bevel:
                ring = [face[i], face[j], mid[j], mid[i]]
                self.face(ring, mat, centroid(ring) - c)
            side = [mid[i], mid[j], back[j], back[i]]
            self.face(side, mat, centroid(side) - c)

    def strip(self, a, b, normal, width, mat, reach=0.06):
        """A flat glowing strip from a to b, facing `normal`; the glow baked round it (bake_glow) spreads further the
        larger `reach` is."""
        side = (b - a).cross(normal).normalized() * width / 2
        self.face([a - side, b - side, b + side, a + side], mat, normal)
        self.strips.append((a.copy(), b.copy(), normal.copy(), width, mat, reach))

    def make(self, name, materials, collection):
        mesh = bpy.data.meshes.new(name)
        mesh.from_pydata([tuple(v) for v in self.verts], [], self.faces)
        for m in materials:
            mesh.materials.append(m)
        for poly, m in zip(mesh.polygons, self.mats):
            poly.material_index = m
            poly.use_smooth = False
        if any(u != (0, 0) for u in self.uvs):
            layer = mesh.uv_layers.new(name="UVMap")
            for loop in mesh.loops:
                layer.data[loop.index].uv = self.uvs[loop.vertex_index]
        groups = mesh.attributes.new("group", "INT", "FACE")
        groups.data.foreach_set("value", self.groups)
        bm = bmesh.new()
        bm.from_mesh(mesh)
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
        layer = bm.faces.layers.int["group"]
        seams = [e for e in bm.edges if len({f[layer] for f in e.link_faces}) > 1]
        bmesh.ops.split_edges(bm, edges=seams)
        if name in {n for n, _, _ in BAKED}:
            # The bake's light catches a rounded edge; a sharp one makes every part read as a cardboard box.
            sharp = [e for e in bm.edges if e.is_manifold and e.calc_face_angle(0) > math.radians(60)]
            bmesh.ops.bevel(bm, geom=sharp, offset=0.008, segments=1, affect="EDGES", clamp_overlap=True)
        bm.to_mesh(mesh)
        bm.free()
        obj = bpy.data.objects.new(name, mesh)
        collection.objects.link(obj)
        return obj


# --- textures ---------------------------------------------------------------------------------------------------


def save_image(name, rgb, alpha=None):
    import numpy as np

    h, w, _ = rgb.shape
    img = bpy.data.images.get(name) or bpy.data.images.new(name, w, h, alpha=False)
    if tuple(img.size) != (w, h):
        img.scale(w, h)
    a = np.ones((h, w, 1), np.float32) if alpha is None else alpha[..., None]
    img.pixels.foreach_set(np.concatenate([rgb, a], axis=2).astype(np.float32).ravel())
    img.filepath_raw = f"{TEXTURES}/{name}.png"
    img.file_format = "PNG"
    img.save()
    return img


# --- materials ----------------------------------------------------------------------------------------------------


def material(name, build):
    m = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    nt.links.new(build(nt), out.inputs["Surface"])
    return m


def principled(nt, color, rough=0.4, metallic=0.0):
    p = nt.nodes.new("ShaderNodeBsdfPrincipled")
    p.inputs["Base Color"].default_value = (*color, 1) if len(color) == 3 else color
    p.inputs["Roughness"].default_value = rough
    p.inputs["Metallic"].default_value = metallic
    return p


def emission(nt, color, strength):
    e = nt.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (*color, 1)
    e.inputs["Strength"].default_value = strength
    return e


def materials():
    def obsidian(nt):
        # Tiles vary a little in shade.
        p = principled(nt, (0.012, 0.015, 0.022), 0.3)
        rnd = nt.nodes.new("ShaderNodeAttribute")
        rnd.attribute_type = "GEOMETRY"
        rnd.attribute_name = "tile"
        shade = nt.nodes.new("ShaderNodeMapRange")
        nt.links.new(rnd.outputs["Fac"], shade.inputs["Value"])
        shade.inputs["To Min"].default_value = 0.7
        shade.inputs["To Max"].default_value = 1.4
        tint = nt.nodes.new("ShaderNodeMix")
        tint.data_type = "RGBA"
        tint.blend_type = "MULTIPLY"
        tint.inputs["Factor"].default_value = 1
        tint.inputs["A"].default_value = (0.012, 0.015, 0.022, 1)
        nt.links.new(shade.outputs["Result"], tint.inputs["B"])
        nt.links.new(tint.outputs["Result"], p.inputs["Base Color"])
        return p.outputs["BSDF"]

    def gap(nt):
        return principled(nt, (0.004, 0.005, 0.007), 0.8).outputs["BSDF"]

    def titanium(nt):
        # Brushed: fine streaks along the object's X, too subtle to need a direction per part.
        p = principled(nt, (0.035, 0.038, 0.045), 0.35)
        coord = nt.nodes.new("ShaderNodeTexCoord")
        mapping = nt.nodes.new("ShaderNodeMapping")
        mapping.inputs["Scale"].default_value = (2, 120, 120)
        nt.links.new(coord.outputs["Object"], mapping.inputs["Vector"])
        noise = nt.nodes.new("ShaderNodeTexNoise")
        noise.inputs["Scale"].default_value = 3
        nt.links.new(mapping.outputs["Vector"], noise.inputs["Vector"])
        ramp = nt.nodes.new("ShaderNodeMapRange")
        ramp.inputs["To Min"].default_value = 0.025
        ramp.inputs["To Max"].default_value = 0.06
        nt.links.new(noise.outputs["Fac"], ramp.inputs["Value"])
        nt.links.new(ramp.outputs["Result"], p.inputs["Base Color"])
        return p.outputs["BSDF"]

    return {
        "obsidian": material("PlatformObsidian", obsidian),
        "gap": material("PlatformGap", gap),
        "titanium": material("PlatformTitanium", titanium),
        "cyan": material("PlatformCyan", lambda nt: emission(nt, CYAN, 6).outputs["Emission"]),
        "amber": material("PlatformAmber", lambda nt: emission(nt, AMBER, 6).outputs["Emission"]),
    }


# --- geometry -----------------------------------------------------------------------------------------------------


TILE_R0 = R_LEDGE + LIP - 0.03   # the lip overlaps the tiles' inner edge, a chord of the circle


def tile_point(k, t, f, z=0.0):
    """A point on the deck between the ledge's circle (f = 0) and the deck's hexagon (f = 1), on the ray through
    side k at fraction t."""
    h = hp(R_B, k, t, z)
    c = Vector((h.x, h.y, 0)).normalized() * TILE_R0
    c.z = z
    return c.lerp(h, f)


def tiles(b, mat, rnd, tile_ids):
    """Rows of tiles morphing from the ledge's circle to the hexagon, so the centre is round and the platform keeps
    its form."""
    for k in range(6):
        for j in range(TILE_ROWS):
            fa, fb = j / TILE_ROWS, (j + 1) / TILE_ROWS
            for i in range(TILE_SIDE):
                ta, tb = i / TILE_SIDE, (i + 1) / TILE_SIDE
                quad = [tile_point(k, ta, fa), tile_point(k, tb, fa), tile_point(k, tb, fb), tile_point(k, ta, fb)]
                first = len(b.faces)
                b.prism(inset(quad, GAP / 2), -TILE_T, mat, BEVEL)
                tile_ids.extend([rnd.random()] * (len(b.faces) - first))


def revolve(b, profile, mat, segments=128):
    """A ring swept round the centre along a (radius, z) profile: Builder.loft, round. Walked the same way."""
    b.group += 1
    up = Vector((0, 0, 1))
    for i in range(len(profile) - 1):
        (r0, z0), (r1, z1) = profile[i], profile[i + 1]
        for j in range(segments):
            a0, a1 = 2 * math.pi * j / segments, 2 * math.pi * (j + 1) / segments
            u0, u1 = Vector((math.cos(a0), math.sin(a0), 0)), Vector((math.cos(a1), math.sin(a1), 0))
            hint = (u0 + u1).normalized() * -(z1 - z0) + up * (r1 - r0)
            b.face([u0 * r0 + up * z0, u1 * r0 + up * z0, u1 * r1 + up * z1, u0 * r1 + up * z1], mat, hint)


def deck(mats, collection):
    """What is seen up close: the tiles, the ledge down into the core's well, the tiers stepping down past the
    field and the slab's outer face. One mesh, one baked texture, kept for these alone so the tiles get its texels."""
    b = Builder()
    O, T = 0, 1
    rnd = random.Random(11)
    ids = []
    tiles(b, O, rnd, ids)
    n_tiles = len(b.faces)
    # The well's floor, seen between the core's rings; up the ledge's wall, over its lip and down onto the tiles.
    revolve(b, [(0.3, WELL_Z), (R_LEDGE, WELL_Z)], O)
    revolve(b, [(R_LEDGE, WELL_Z), (R_LEDGE, LIP_Z), (R_LEDGE + LIP, LIP_Z), (R_LEDGE + LIP, BASE_Z)], T)
    # Down each tier's riser and out across its tread, then the slab's outer face.
    walk, kinds = [], []
    for i, r in enumerate(TIERS):
        z = -TIER_DROP * i
        last = i + 1 == len(TIERS)
        walk += [(r, z), (r, EDGE_Z if last else z - TIER_DROP)]
        kinds += [T] if last else [T, O]
    b.loft(walk, kinds)
    obj = b.make("PlatformDeck", [mats["obsidian"], mats["titanium"]], collection)
    attr = obj.data.attributes.new("tile", "FLOAT", "FACE")
    attr.data.foreach_set("value", ids + [0.0] * (len(obj.data.polygons) - n_tiles))
    return obj


def circle_strips(b, r, z, facing, width, mat, reach=0.06, segments=96, dashes=0, duty=0.5):
    """A line of light round a circle, as straight strips facing up, down, in or out: solid, or `dashes` dashes
    filling `duty` of it."""
    up = Vector((0, 0, 1))
    n = dashes or segments
    for j in range(n):
        a0 = 2 * math.pi * j / n
        a1 = a0 + 2 * math.pi / n * (duty if dashes else 1)
        p0, p1 = Vector((math.cos(a0), math.sin(a0), 0)), Vector((math.cos(a1), math.sin(a1), 0))
        mid = (p0 + p1).normalized()
        nrm = {"up": up, "down": -up, "in": -mid, "out": mid}[facing]
        b.strip(p0 * r + up * z + nrm * 0.002, p1 * r + up * z + nrm * 0.002, nrm, width, mat, reach)


def glow(mats, collection):
    b = Builder()
    C, A = 0, 1
    up = Vector((0, 0, 1))
    # The ledge: one line round its wall's top, facing the core, and dots round the well's floor under the rings.
    circle_strips(b, R_LEDGE, -0.035, "in", 0.02, C, 0.08, segments=128)
    circle_strips(b, 3.0, WELL_Z, "up", 0.03, C, 0.05, dashes=220, duty=0.25)
    # Seams along the corner lines and round the tiles' middle row.
    for k in range(6):
        b.strip(tile_point(k, 0, 0, -0.008), tile_point(k, 0, 1, -0.008), up, 0.012, C, 0.08)
        f = 2 / TILE_ROWS
        for i in range(TILE_SIDE):
            b.strip(tile_point(k, i / TILE_SIDE, f, -0.008), tile_point(k, (i + 1) / TILE_SIDE, f, -0.008), up, 0.012,
                    C, 0.08)
    # Each tier's riser, facing out over the city; amber marks the middle of the first.
    for i, r in enumerate(TIERS):
        z = -TIER_DROP * i - 0.03
        for k in range(6):
            spans = [(0, 0.44, C), (0.44, 0.56, A), (0.56, 1, C)] if i == 0 else [(0, 1, C)]
            for t0, t1, m in spans:
                b.strip(hp(r + 0.004, k, t0, z), hp(r + 0.004, k, t1, z), side_normal(k), 0.025, m, 0.1)
    canopy_glow(b, C)
    b.make("PlatformGlow", [mats["cyan"], mats["amber"]], collection)
    return b


def inset_quad(q, d):
    """A planar quad shrunk by d toward its centre along both of its directions."""
    u = (q[1] - q[0]).normalized()
    v = (q[3] - q[0]).normalized()
    return [q[0] + u * d + v * d, q[1] - u * d + v * d, q[2] - u * d - v * d, q[3] + u * d - v * d]


def underside(mats, collection):
    """What is seen only through the tiles' gaps or looking out past the deck's edge: the gaps' floor, the slab's underside,
    the angular supports under each corner and the column the platform stands on, down into the haze."""
    b = Builder()
    G, T = 0, 1
    up = Vector((0, 0, 1))
    b.group += 1
    for k in range(6):
        for i in range(TILE_SIDE):
            ta, tb = i / TILE_SIDE, (i + 1) / TILE_SIDE
            b.face([tile_point(k, ta, 0, BASE_Z), tile_point(k, tb, 0, BASE_Z), tile_point(k, tb, 1, BASE_Z),
                    tile_point(k, ta, 1, BASE_Z)], G, up)
    low = EDGE_Z - 0.3
    b.loft([(TIERS[-1], EDGE_Z), (8.0, low), (2.2, low)], T)
    for k in range(6):
        c = corner(k)
        a = c * 8.2 + up * (low + 0.1)
        z = c * 2.2 + up * -7.5
        along = (z - a).normalized()
        side = along.cross(up)
        b.box(a, z, side, 0.35, side.cross(along), 0.6, T)
    b.loft([(2.2, low), (2.2, -80.0)], T)
    g = Builder()
    for k in range(6):
        c = corner(k)
        g.strip(c * 2.21 + up * (low - 0.2), c * 2.21 + up * -80, c, 0.05, 0)
    b.make("PlatformUnderside", [mats["gap"], mats["titanium"]], collection)
    g.make("PlatformCoreGlow", [mats["cyan"]], collection)
    return g


# The pillars, after TRON's portal frames and the reference's: faceted monoliths on the corners, each leaning in a
# little to a knee under the eave, then bending in along the ceiling's ridge as its rib, so one frame runs from the
# deck to the ceiling's centre and two lines of light down its inner face trace all of it (2026-11-03: the armour-
# plated pillars and the ceiling's machinery read as industrial sci-fi, not TRON). A section is five-sided: a tip to
# the outside, two faces along the rails, a flat face toward the centre; it turns through the knee so that on the
# rib the flat face looks down and the tip runs into the ceiling.
FRAME_D, FRAME_W, FRAME_FLAT = 0.6, 0.8, 0.5   # at scale 1: centre to the flat face and to the tip, half width, flat
SEAMS = (-0.6, 0.6)   # the frame's lines, as fractions of the flat face's half width
SEAM_W = 0.028
PILLAR_BASE = 0.6     # the base block's top
RIB_DOWN = 0.12       # how far under the ceiling's slope a rib's centre runs


def slope_z(r):
    return EAVE_HIGH + (CEILING_Z - EAVE_HIGH) * (EAVE_IN - r) / (EAVE_IN - R_CEILING)


def frame_path():
    """The frame's sections in (distance from the axis, height, turn of the section in degrees, scale): up the
    shaft, through the knee, and along the ridge under the slope to the ceiling's centre ring."""
    rise = math.degrees(math.atan2(CEILING_Z - EAVE_HIGH, EAVE_IN - R_CEILING))
    turn = 90 - rise
    # On the rib the section's centre sits RIB_DOWN under the slope, measured square to it.
    down = (math.sin(math.radians(rise)) * RIB_DOWN, math.cos(math.radians(rise)) * RIB_DOWN)

    def rib(r):
        return (r - down[0], slope_z(r) - down[1], turn, 0.42)

    return [(PILLAR_OUT, PILLAR_FOOT, 0, 1.0), (8.78, 4.9, 0, 0.85), (8.35, 5.85, 45, 0.6), rib(EAVE_IN - 0.25),
            rib(R_CEILING + 0.12)]


def frame_section(k, r, z, turn, s):
    out = corner(k)
    t = math.radians(turn)
    u = out * math.cos(t) + Vector((0, 0, math.sin(t)))   # toward the tip
    v = Vector((-out.y, out.x, 0))
    c = out * r + Vector((0, 0, z))
    d, w, f = FRAME_D * s, FRAME_W * s, FRAME_FLAT * s
    return [c + u * pu + v * pv for pu, pv in [(d, 0), (0.2 * d, w), (-d, f / 2), (-d, -f / 2), (0.2 * d, -w)]]


def frame_sections(k):
    return [frame_section(k, *p) for p in frame_path()]


def frame(b, k, O, T):
    sections = frame_sections(k)
    # One closed tube, without the faces between its segments, which would only take up texture space.
    b.group += 1
    for lo, hi in zip(sections, sections[1:]):
        c = centroid(lo + hi)
        for i in range(5):
            quad = [lo[i], lo[(i + 1) % 5], hi[(i + 1) % 5], hi[i]]
            b.face(quad, O, centroid(quad) - c)
    end = sections[-1]
    b.face(end, O, centroid(end) - centroid(sections[-2]))
    # The base block it stands in, brushed metal, from the second tier to just over the deck.
    r, z, _, _ = frame_path()[0]
    base = [Vector((p.x, p.y, 0)) for p in frame_section(k, r, 0, 0, 1.18)]
    b.slab(base, PILLAR_FOOT, PILLAR_BASE, T, 0.025)


def flat_normal(lo, hi):
    return newell([lo[2], lo[3], hi[3], hi[2]]).normalized()


def frame_glow(b, k, C, A):
    sections = frame_sections(k)
    first = True
    for lo, hi in zip(sections, sections[1:]):
        n = flat_normal(lo, hi)
        if n.dot(-corner(k)) + n.z * -1 < 0:
            n = -n
        for f in SEAMS:
            a, z = lo[2].lerp(lo[3], 0.5 + f / 2), hi[2].lerp(hi[3], 0.5 + f / 2)
            if first:
                # Up from the base block's top.
                a = a.lerp(z, (PILLAR_BASE + 0.08 - a.z) / (z.z - a.z))
            b.strip(a + n * 0.003, z + n * 0.003, n, SEAM_W, C, 0.06)
        first = False
    # Amber across the base block's inner face, halfway between the deck and its top.
    r, _, _, _ = frame_path()[0]
    base = frame_section(k, r, PILLAR_BASE / 2, 0, 1.18)
    n = -corner(k)
    b.strip(base[2].lerp(base[3], 0.15) + n * 0.004, base[2].lerp(base[3], 0.85) + n * 0.004, n, 0.03, A, 0.05)


def canopy(mats, collection):
    """The pillars' frames, the eave beam on them and the roof: seen from below only, so the roof has no top."""
    b = Builder()
    O, T = 0, 1
    for k in range(6):
        frame(b, k, O, T)
    # The eave: down its outer face, in along its bottom, up its inner face, then up the roof's underside.
    b.loft([(EAVE_OUT, EAVE_TOP), (EAVE_OUT, EAVE_LOW), (EAVE_IN, EAVE_LOW), (EAVE_IN, EAVE_HIGH)], T)
    b.loft([(EAVE_IN, EAVE_HIGH), (R_CEILING, CEILING_Z)], O)
    return b.make("PlatformCanopy", [mats["obsidian"], mats["titanium"]], collection)


def canopy_glow(b, C, A=1):
    for k in range(6):
        frame_glow(b, k, C, A)
        # Along the eave's inner face, just above its bottom edge.
        r = EAVE_IN - 0.003
        b.strip(hp(r, k, 0, EAVE_LOW + 0.08), hp(r, k, 1, EAVE_LOW + 0.08), -side_normal(k), 0.03, C)
    ceiling_glow(b, C, A)


# The ceiling (2026-11-03, after the user's second ceiling reference, art/hub/reference/wormhole.png: a hexagonal
# window onto a wormhole, framed in steps, conduits running in to it past junction boxes lit amber): dark gloss panels
# on the six slopes in two rows, light in the seam between them, a channel down each slope's middle where three
# conduits run from the eave to a junction box and on into the frame, the frames' ribs down the ridges, and over the
# centre an opening onto space, framed in three steps up, with the wormhole above it (wormhole()). It replaces the
# first reference's closed well (art/hub/reference/sealing.jpeg).
R_MID = (EAVE_IN + R_CEILING) / 2   # where the slopes' two rows meet
PANEL_DEPTH = 0.06
# The opening's frame, walked from the ceiling's flat ring in and up: (circumradius, height) of each step.
OPENING = [(R_CEILING, CEILING_Z), (2.95, CEILING_Z), (2.95, 7.6), (2.6, 7.6), (2.6, 7.85), (2.25, 7.85), (2.25, 8.15)]
R_OPEN, OPEN_Z = OPENING[-1]
CHANNEL = (0.42, 0.58)   # the conduits' channel down each slope, as fractions of the side
CONDUITS = (-0.11, 0.0, 0.11)   # their offsets from the side's middle (m)
CONDUIT_R = 0.032
R_BOX = 4.35             # the junction box on each slope, its centre's ring


def slope_normal(k):
    """Down and in, off side k's slope."""
    n = -side_normal(k) * (CEILING_Z - EAVE_HIGH) - Vector((0, 0, EAVE_IN - R_CEILING))
    return n.normalized()


def slope_point(k, r, t, off=0.0):
    """On side k's slope at ring r and fraction t, `off` below it (along its normal)."""
    p = hp(r, k, t)
    return Vector((p.x, p.y, slope_z(r))) + slope_normal(k) * off


def slope_quad(k, ra, rb, ta, tb, gap=0.03):
    """A panel's outline on side k's slope, from ring ra to rb and ta to tb along the side, inset by gap."""
    quad = [hp(ra, k, ta), hp(ra, k, tb), hp(rb, k, tb), hp(rb, k, ta)]
    # Inset flat for even gaps, then lifted back onto the slope by the ring each point lies on.
    flat = inset(quad, gap)
    ring = [q.dot(side_normal(k)) / math.cos(math.radians(30)) for q in flat]
    return [Vector((q.x, q.y, slope_z(r))) for q, r in zip(flat, ring)]


def tube(b, pts, radius, mat, sides=8):
    """A pipe along a polyline, its rings mitred at the bends; open at its ends, which run into something."""
    b.group += 1
    rings = []
    for i, p in enumerate(pts):
        ins = (p - pts[i - 1]).normalized() if i > 0 else None
        out = (pts[i + 1] - p).normalized() if i + 1 < len(pts) else None
        d = ((ins or out) + (out or ins)).normalized()
        side = d.cross(Vector((0, 0, 1)) if abs(d.z) < 0.9 else Vector((1, 0, 0))).normalized()
        up = side.cross(d)
        # Wider at a bend, so the pipe keeps its width through it.
        s = 1 / max(ins.dot(d), 0.5) if ins and out else 1
        rings.append([p + (side * math.cos(a) + up * math.sin(a) * s) * radius
                      for a in (2 * math.pi * j / sides for j in range(sides))])
    for i in range(len(pts) - 1):
        for j in range(sides):
            j2 = (j + 1) % sides
            quad = [rings[i][j], rings[i][j2], rings[i + 1][j2], rings[i + 1][j]]
            b.face(quad, mat, centroid(quad) - (pts[i] + pts[i + 1]) / 2)


R_PORT = 3.12            # the block on the flat ring the conduits end in


def conduit_path(k, dx):
    """A conduit's line, `dx` off the side's middle: from the eave down the slope's channel, through its junction box
    and onto the flat ring, into the port block there."""
    off = PANEL_DEPTH * 0.75
    along = (corner(k + 1) - corner(k)).normalized() * dx
    return [slope_point(k, EAVE_IN - 0.05, 0.5, off) + along, slope_point(k, R_CEILING, 0.5, off) + along,
            hp(R_PORT, k, 0.5, CEILING_Z - off) + along]


def junction_box(k):
    """The box over side k's conduits: its two ends on the slope (along its normal), its axes along the side and in
    toward the centre."""
    n = slope_normal(k)
    a = slope_point(k, R_BOX, 0.5)
    tangent = (corner(k + 1) - corner(k)).normalized()
    radial = n.cross(tangent).normalized()
    if radial.dot(side_normal(k)) > 0:
        radial = -radial
    return a, a + n * 0.2, tangent, radial


def ceiling(mats, collection):
    b = Builder()
    O, T = 0, 1
    up = Vector((0, 0, 1))
    for k in range(6):
        n = slope_normal(k)
        for ra, rb in [(EAVE_IN, R_MID), (R_MID, R_CEILING)]:
            for ta, tb in [(0, 1 / 6), (1 / 6, CHANNEL[0]), (CHANNEL[1], 5 / 6), (5 / 6, 1)]:
                quad = slope_quad(k, ra, rb, ta, tb)
                b.plate([q + n * PANEL_DEPTH for q in quad], n, PANEL_DEPTH, O, 0.01)
        for dx in CONDUITS:
            tube(b, conduit_path(k, dx), CONDUIT_R, T)
        a, z, tangent, radial = junction_box(k)
        b.box(a, z, tangent, 0.95, radial, 0.62, T)
        port = hp(R_PORT, k, 0.5, CEILING_Z)
        b.box(port, port - up * 0.12, tangent, 0.5, side_normal(k), 0.3, T)
    # The flat ring round the opening, then its frame stepping up.
    b.loft(OPENING[:2], T)
    b.loft(OPENING[1:], [O, T, O, T, O])
    return b.make("PlatformCeiling", [mats["obsidian"], mats["titanium"]], collection)


def ceiling_glow(b, C, A):
    up = Vector((0, 0, 1))
    for k in range(6):
        # In the seam between the slope's two rows, behind the panels' faces; broken by the channel.
        n = slope_normal(k)
        r = R_MID - 0.002
        for ta, tb in [(0.04, CHANNEL[0] - 0.02), (CHANNEL[1] + 0.02, 0.96)]:
            b.strip(hp(r, k, ta, slope_z(r)) + n * 0.01, hp(r, k, tb, slope_z(r)) + n * 0.01, n, 0.03, C, 0.08)
        # The junction box's face: two amber lights, and a cyan line along its inner edge.
        a, z, tangent, radial = junction_box(k)
        face = z + n * 0.003
        for s in (-0.3, 0.3):
            c = face + tangent * s - radial * 0.12
            b.strip(c - tangent * 0.12, c + tangent * 0.12, n, 0.05, A, 0.08)
        c = face + radial * 0.22
        b.strip(c - tangent * 0.4, c + tangent * 0.4, n, 0.015, C, 0.04)
        # Each step's lip, facing down, and amber marks at the middle of the innermost wall.
        for r, z in OPENING[1::2]:
            b.strip(hp(r + 0.05, k, 0, z - 0.004), hp(r + 0.05, k, 1, z - 0.004), -up, 0.02, C, 0.06)
        # The port block's face, amber.
        port = hp(R_PORT, k, 0.5, CEILING_Z - 0.124)
        tangent = (corner(k + 1) - corner(k)).normalized()
        b.strip(port - tangent * 0.18, port + tangent * 0.18, -up, 0.05, A, 0.06)
        r = R_OPEN - 0.004
        for ta, tb in [(0.3, 0.42), (0.58, 0.7)]:
            b.strip(hp(r, k, ta, OPEN_Z - 0.15), hp(r, k, tb, OPEN_Z - 0.15), -side_normal(k), 0.04, A, 0.06)
        # Round the flat ring's outer edge.
        b.strip(hp(R_CEILING - 0.12, k, 0, CEILING_Z - 0.004), hp(R_CEILING - 0.12, k, 1, CEILING_Z - 0.004), -up, 0.015,
                C, 0.04)


# The force field (2026-11-03, the user's call after a reference of a hangar's hex shield, art/hub/reference/
# shield.png): a honeycomb of light across each opening between the pillars, from the slab's tiers up to the eave,
# in place of the glass parapet and its rail, which read as a balcony's. Drawn by zr/ForceField in Unity; here it only
# glows faintly, for the bake: its light on the deck's edge and the pillars. Each side's field runs between its two
# pillars' side edges, so it leans in with them.
FIELD_BOTTOM = -3 * TIER_DROP   # on the third tier's tread, under the second's edge


def field_ends(k, z):
    """Side k's field at height z: where it meets corner k's pillar and corner k+1's."""
    path = frame_path()
    rows = [(frame_section(k, *path[i])[1], frame_section(k + 1, *path[i])[4]) for i in range(3)]

    def at(i, j):
        a, b = rows[i][j], rows[i + 1][j]
        return a.lerp(b, (z - a.z) / (b.z - a.z))

    if z <= rows[1][0].z:
        return at(0, 0), at(0, 1)
    if z <= rows[2][0].z:
        return at(1, 0), at(1, 1)
    # Over the knee, straight up to the eave.
    return [Vector((p.x, p.y, z)) for p in rows[2]]


FIELD_ROWS = [FIELD_BOTTOM, 4.9, 5.9, EAVE_LOW]


def field(collection):
    """The field's mesh: UV0 its plane in metres (along the side from its middle, and height), for the honeycomb;
    UV1 how far each point is from the field's left and right ends, for the light where it meets the pillars."""
    m = Mesh()
    uv0, uv1 = [], []
    for k in range(6):
        # Along the side, from its middle (where the centre projects onto it).
        t = (corner(k + 1) - corner(k)).normalized()
        rows = [field_ends(k, z) for z in FIELD_ROWS]
        verts = []
        for z, (a, b) in zip(FIELD_ROWS, rows):
            sa, sb = a.dot(t), b.dot(t)
            verts += [a, b]
            uv0 += [(sa, z), (sb, z)]
            uv1 += [(0, sb - sa), (sb - sa, 0)]
        faces = [(2 * i, 2 * i + 1, 2 * i + 3, 2 * i + 2) for i in range(len(rows) - 1)]
        # Facing in (Unity draws it from both sides anyway).
        m.add([tuple(v) for v in verts], faces if newell([verts[0], verts[1], verts[3]]).dot(side_normal(k)) < 0
              else [tuple(reversed(f)) for f in faces])

    def look(nt):
        g = nt.nodes
        em = emission(nt, (0.35, 0.55, 1.0), 0.6)
        add = g.new("ShaderNodeAddShader")
        nt.links.new(g.new("ShaderNodeBsdfTransparent").outputs[0], add.inputs[0])
        nt.links.new(em.outputs[0], add.inputs[1])
        return add.outputs[0]

    obj = m.make("PlatformField", [material("PlatformField", look)], collection, smooth=False)
    for name, uvs in (("UVMap", uv0), ("Ends", uv1)):
        layer = obj.data.uv_layers.new(name=name)
        for loop in obj.data.loops:
            layer.data[loop.index].uv = uvs[loop.vertex_index]
    return obj


# The wormhole over the ceiling's opening: a funnel narrowing up into the dark, invisible itself, on which
# zr/Wormhole draws light swirling in and down its throat (the user's reference, art/hub/reference/wormhole.png). Its
# mouth is wider than the opening, so its edge is never seen; here it glows for the bake, the light it sheds on the
# core and the deck. UV: u round it, v from its mouth (0) to its throat (1).
WORMHOLE_Z, WORMHOLE_TOP = 8.3, 60.0
WORMHOLE_MOUTH, WORMHOLE_THROAT = 3.4, 0.35


def wormhole_radius(v):
    return WORMHOLE_THROAT + (WORMHOLE_MOUTH - WORMHOLE_THROAT) * (1 - v) ** 3


def wormhole(collection, around=96, along=64):
    verts, faces, uvs = [], [], []
    for j in range(along + 1):
        v = j / along
        r, z = wormhole_radius(v), WORMHOLE_Z + (WORMHOLE_TOP - WORMHOLE_Z) * v ** 1.5
        for i in range(around + 1):
            a = 2 * math.pi * i / around
            verts.append((r * math.cos(a), r * math.sin(a), z))
            uvs.append((i / around, v))
    for j in range(along):
        for i in range(around):
            a = j * (around + 1) + i
            # Facing the axis, where it's seen from.
            faces.append((a, a + around + 1, a + around + 2, a + 1))
    m = Mesh()
    m.add(verts, faces)
    look = lambda nt: emission(nt, (0.55, 0.5, 1.0), 2.5).outputs["Emission"]
    obj = m.make("Wormhole", [material("Wormhole", look)], collection)
    layer = obj.data.uv_layers.new(name="UVMap")
    for loop in obj.data.loops:
        layer.data[loop.index].uv = uvs[loop.vertex_index]
    return obj



# --- the core -----------------------------------------------------------------------------------------------------
# After the user's reference image (2026-11-03): a glass orb of layered amber circuitry round a glowing chip, floating
# just over a platform of machined rings in the ledge's well, with solid, dashed and dotted lines of light in their
# grooves and over them, all gold (since 2026-11-04). Each ring is its own object with its lights as a child, so Unity
# can turn and lift them; the rings share one baked texture (BAKED: CoreRing*). The orb's parts are children of its
# glass, so it moves as one.

CORE_Z, CORE_R = 1.0, 0.6
HOT = (1.0, 0.42, 0.08)
# The core's own palette, after the reference's (2026-11-03, the user: the colours and brightness didn't match it):
# gold rather than orange, white-hot at the centre.
GOLD = (1.0, 0.55, 0.15)
WHITE_HOT = (1.0, 0.7, 0.35)
# The rings, outer to inner (2026-11-04, the user's calls): 36 of them, of different widths, each one piece, flush
# against the next and a step higher (the steps differ too), so the platform rises in many narrow plates toward the
# orb; each ring turns on its own and rises and falls as one piece with the waves running in toward the orb
# (ZrCoreMotion). Seen only from above: no bottoms. Inner walls, though: a ring lifted above the next shows its inner
# wall to someone across the platform.
RING_COUNT, RING_OUTER, RING_CENTRE = 36, 2.85, 0.45
RING_TOP, RING_RISE = -0.16, 0.28
# One light on 16 of them, near the ring's inner edge, at the foot of the next step: a dotted ring, its dots at random,
# of random sizes and brightness. None on the centre plate, which holds the light pool.
LIT_RINGS = 16
LIGHT_IN = 0.022


def rings_spec():
    """(outer radius, inner radius, top, thickness) per ring, outer to inner; the last the centre plate. Widths and
    steps at random (seeded), scaled to fill the platform's width and rise."""
    import random

    rng = random.Random(5)
    n = RING_COUNT - 1
    widths = [rng.uniform(0.3, 1.0) ** 1.5 for _ in range(n)]
    steps = [rng.uniform(0.4, 1.0) for _ in range(n)]
    widths = [w / sum(widths) * (RING_OUTER - RING_CENTRE) for w in widths]
    steps = [x / sum(steps) * RING_RISE for x in steps]
    out, ro, top = [], RING_OUTER, RING_TOP
    for k in range(RING_COUNT):
        ri = ro - widths[k] if k < n else 0.0
        # The outermost reaches down into the ledge's well; the others only need to cover the steps under the wave.
        out.append((ro, ri, top, 0.1 if k == 0 else 0.05))
        if k < n:
            ro, top = ri, top + steps[k]
    return out


def lit_rings():
    """Which rings carry a light: 16 spread across the platform, the widest of each stretch, so it fits."""
    n = RING_COUNT - 1
    out = []
    for j in range(LIT_RINGS):
        stretch = range(j * n // LIT_RINGS, (j + 1) * n // LIT_RINGS)
        out.append(max(stretch, key=lambda k: RINGS[k][0] - RINGS[k][1]))
    return set(out)


RINGS = rings_spec()
# Holograms floating over the rings, turning on their own: (radius, height, colour, dashes, fill).
HOLOS = [(1.9, 0.18, "dim", 360, 0.3), (1.35, 0.24, "amber", 64, 0.6), (2.5, 0.08, "dim", 18, 0.85)]


def ring_profile(ri, ro, top, t):
    """The (r, z) section of a ring, walked as lathe() wants an open one to face out and up: up the outside, over the
    chamfered edges (so that they catch the light), inward over the top and down the inside; the centre plate ends on
    the axis."""
    e = 0.004
    prof = [(ro, top - t), (ro, top - e), (ro - e, top)]
    return prof + ([(ri + e, top), (ri, top - e), (ri, top - t)] if ri > 0 else [(0.0, top)])


def dots(m, r, z, rng, inward, tiers):
    """A dotted light round radius r: dots and short dashes at random along it, of random length, width and
    brightness, each white-hot along its middle like neon (its middle third in the brighter material). `inward` (0 at
    the outer ring, 1 at the orb) makes them brighter and more of them toward the orb; `tiers` the materials' indices
    (dim, amber, hot)."""
    dim, amber, hot = tiers
    around = 2 * math.pi * r
    for _ in range(rng.randint(round(around / (0.3 - 0.15 * inward)), round(around / 0.05))):
        a = rng.uniform(0, 360)
        length = rng.uniform(0.005, 0.025)
        width = rng.uniform(0.006, 0.018)
        x = rng.random()
        edge, core_ = (dim, dim) if x < 0.5 - 0.3 * inward else (dim, amber) if x < 0.85 - 0.2 * inward else (amber, hot)
        third = width / 3
        # One quad a strip: a dot is short enough that its curve doesn't show (16 of them make 2000-odd dots).
        a0, a1 = math.radians(a), math.radians(a + length / around * 360)
        for lo, hi, mat in ((r - 1.5 * third, r - 0.5 * third, edge), (r - 0.5 * third, r + 0.5 * third, core_),
                            (r + 0.5 * third, r + 1.5 * third, edge)):
            # Wound to face up, as lathe() winds an open profile walked inward.
            m.add([(hi * math.cos(a0), hi * math.sin(a0), z), (hi * math.cos(a1), hi * math.sin(a1), z),
                   (lo * math.cos(a1), lo * math.sin(a1), z), (lo * math.cos(a0), lo * math.sin(a0), z)],
                  [(0, 1, 2, 3)], mat)


class Mesh:
    """Faces with a material slot each, for the core's round parts (Builder's are hexagonal and flat shaded)."""

    def __init__(self):
        self.verts, self.faces, self.mats = [], [], []

    def add(self, verts, faces, mat=0):
        base = len(self.verts)
        self.verts += verts
        self.faces += [tuple(base + i for i in f) for f in faces]
        self.mats += [mat] * len(faces)

    def make(self, name, materials, collection, parent=None, smooth=True, location=(0, 0, 0)):
        me = bpy.data.meshes.new(name)
        me.from_pydata(self.verts, [], self.faces)
        for m in materials:
            me.materials.append(m)
        for poly, m in zip(me.polygons, self.mats):
            poly.material_index = m
            poly.use_smooth = smooth
        obj = bpy.data.objects.new(name, me)
        collection.objects.link(obj)
        obj.parent = parent
        obj.location = location
        return obj


def lathe(profile, segments=192, arcs=None, closed=True):
    """A surface of revolution from (r, z) points, as (verts, faces); `arcs` (count, gap in degrees) cuts it into
    pieces round the circle, like a machined ring in segments, each capped."""
    verts, faces = [], []
    full = arcs is None
    if full:
        pieces = [(0.0, 360.0)]
    elif isinstance(arcs, list):
        pieces = arcs  # explicit (from, to) degrees
    else:
        pieces = [(i * 360 / arcs[0] + arcs[1] / 2, (i + 1) * 360 / arcs[0] - arcs[1] / 2) for i in range(arcs[0])]
    m = len(profile)
    for a0, a1 in pieces:
        n = segments if full else max(4, round(segments * (a1 - a0) / 360))
        cols = n if full else n + 1
        base = len(verts)
        for i in range(cols):
            a = math.radians(a0 + (a1 - a0) * i / n)
            verts += [(r * math.cos(a), r * math.sin(a), z) for r, z in profile]
        # Wound so that a closed profile walked counter-clockwise in (r, z) faces out, and an open one walked inward
        # faces up (Unity culls back faces).
        for i in range(n):
            i2 = (i + 1) % cols
            for j in range(m if closed else m - 1):
                j2 = (j + 1) % m
                faces.append((base + i * m + j, base + i2 * m + j, base + i2 * m + j2, base + i * m + j2))
        if not full and closed:
            faces.append(tuple(base + j for j in range(m)))
            faces.append(tuple(base + (cols - 1) * m + j for j in reversed(range(m))))
    return verts, faces


def ring_line(r, w, z, dashes=0, duty=0.5):
    """A flat line of light round a circle, facing up: solid, or `dashes` dashes filling `duty` of it."""
    prof = [(r + w / 2, z), (r - w / 2, z)]
    if dashes:
        return lathe(prof, max(dashes * 4, 96), (dashes, 360 / dashes * (1 - duty)), closed=False)
    return lathe(prof, closed=False)


def sphere(r, nu=64, nv=32):
    verts, faces = [], []
    for j in range(nv + 1):
        lat = math.radians(-90 + 180 * j / nv)
        for i in range(nu + 1):
            lon = 2 * math.pi * i / nu
            verts.append((r * math.cos(lat) * math.cos(lon), r * math.cos(lat) * math.sin(lon), r * math.sin(lat)))
    for j in range(nv):
        for i in range(nu):
            a = j * (nu + 1) + i
            faces.append((a, a + 1, a + nu + 2, a + nu + 1))
    return verts, faces


def circuit_texture(name, n=1024, seed=1):
    """Circuit-board traces for a box projection round the orb: nested squares round the centre (the chip, whichever
    side it is seen from), traces running out of them square and diagonal with pads at their ends, scattered vias;
    brighter toward the centre. A mask: the shaders colour it."""
    import numpy as np

    rng = np.random.default_rng(seed)
    m = np.zeros((n, n), np.float32)

    def dot(x, y, rad):
        x0, x1 = int(max(0, x - rad)), int(min(n, x + rad + 1))
        y0, y1 = int(max(0, y - rad)), int(min(n, y + rad + 1))
        if x0 >= x1 or y0 >= y1:
            return
        yy, xx = np.mgrid[y0:y1, x0:x1]
        m[y0:y1, x0:x1] = np.maximum(m[y0:y1, x0:x1], np.clip(rad + 0.5 - np.hypot(xx - x, yy - y), 0, 1))

    def line(x0, y0, x1, y1, t=1.2):
        for f in np.linspace(0, 1, int(max(abs(x1 - x0), abs(y1 - y0)) * 2) + 1):
            dot(x0 + (x1 - x0) * f, y0 + (y1 - y0) * f, t)

    c = n / 2
    squares = [0.06, 0.09, 0.13, 0.17, 0.22, 0.28, 0.35, 0.43]
    for i, sq in enumerate(squares):
        h = sq * n
        pts = [(c - h, c - h), (c + h, c - h), (c + h, c + h), (c - h, c + h)]
        for k in range(4):
            (xa, ya), (xb, yb) = pts[k], pts[(k + 1) % 4]
            if i % 3 == 2:  # dashed
                for f in np.arange(0, 1, 0.08):
                    line(xa + (xb - xa) * f, ya + (yb - ya) * f, xa + (xb - xa) * (f + 0.05), ya + (yb - ya) * (f + 0.05))
            else:
                line(xa, ya, xb, yb, 1.6 if i < 3 else 1.1)
    for _ in range(260):
        sq = squares[rng.integers(0, len(squares) - 1)] * n
        side = rng.integers(0, 4)
        u = rng.uniform(-sq, sq)
        x, y = [(c + u, c - sq), (c + sq, c + u), (c + u, c + sq), (c - sq, c + u)][side]
        dx, dy = [(0, -1), (1, 0), (0, 1), (-1, 0)][side]
        for _seg in range(rng.integers(1, 4)):
            length = rng.uniform(15, 90)
            nx, ny = x + dx * length, y + dy * length
            if not (8 < nx < n - 8 and 8 < ny < n - 8):
                break
            line(x, y, nx, ny)
            x, y = nx, ny
            if rng.random() < 0.5:  # a 45 degree jog
                jx, jy = (dx - dy, dy + dx) if rng.random() < 0.5 else (dx + dy, dy - dx)
                jl = rng.uniform(8, 30)
                nx, ny = x + jx * jl / 1.41, y + jy * jl / 1.41
                line(x, y, nx, ny)
                x, y = nx, ny
        dot(x, y, 3.5)
        dot(x, y, 1.5)
    for _ in range(700):
        dot(rng.uniform(0, n), rng.uniform(0, n), rng.choice([1.0, 1.6, 2.4]))
    yy, xx = np.mgrid[0:n, 0:n]
    r = np.maximum(abs(xx - c), abs(yy - c)) / c
    v = m * (0.25 + 0.75 * (1 - r) ** 1.5)
    img = save_image(name, np.stack([v] * 3, axis=2).astype(np.float32))
    img.colorspace_settings.name = "Non-Color"
    return img


def circuit_shader(img, radius, color, strength, glass):
    """A shell: clear (or, `glass`, smoked glass with a cool rim) carrying the circuit texture, box-projected and
    glowing. zr/Core draws the same on the Quest."""
    def build(nt):
        coord = nt.nodes.new("ShaderNodeTexCoord")
        mapping = nt.nodes.new("ShaderNodeMapping")
        mapping.inputs["Location"].default_value = (0.5, 0.5, 0.5)
        mapping.inputs["Scale"].default_value = (1 / (2 * radius),) * 3
        nt.links.new(coord.outputs["Object"], mapping.inputs["Vector"])
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = img
        tex.projection, tex.projection_blend = "BOX", 0.25
        tex.interpolation = "Cubic"
        nt.links.new(mapping.outputs["Vector"], tex.inputs["Vector"])
        e = emission(nt, color, 1.0)
        gain = nt.nodes.new("ShaderNodeMath")
        gain.operation = "MULTIPLY"
        gain.inputs[1].default_value = strength
        nt.links.new(tex.outputs["Color"], gain.inputs[0])
        nt.links.new(gain.outputs["Value"], e.inputs["Strength"])
        if glass:
            # Smoked: the sky behind crosses it twice and the orb's own light once, so the inside reads dark and the
            # circuitry bright.
            under = nt.nodes.new("ShaderNodeBsdfGlass")
            under.inputs["Color"].default_value = (0.3, 0.32, 0.36, 1)
            under.inputs["Roughness"].default_value = 0.02
        else:
            under = nt.nodes.new("ShaderNodeBsdfTransparent")
        add = nt.nodes.new("ShaderNodeAddShader")
        nt.links.new(under.outputs[0], add.inputs[0])
        nt.links.new(e.outputs["Emission"], add.inputs[1])
        if not glass:
            return add.outputs["Shader"]
        # The rim's cool light, front faces only: the back of the shell, seen through it, would haze the whole orb.
        weight = nt.nodes.new("ShaderNodeLayerWeight")
        weight.inputs["Blend"].default_value = 0.5
        rim = math_chain(nt, weight.outputs["Facing"], [("POWER", 6.0), ("MULTIPLY", 3.0)])
        front = math_chain(nt, nt.nodes.new("ShaderNodeNewGeometry").outputs["Backfacing"], [("SUBTRACT_FROM", 1.0)])
        both = nt.nodes.new("ShaderNodeMath")
        both.operation = "MULTIPLY"
        nt.links.new(rim, both.inputs[0])
        nt.links.new(front, both.inputs[1])
        light = emission(nt, (0.55, 0.85, 1.0), 1.0)
        nt.links.new(both.outputs["Value"], light.inputs["Strength"])
        out = nt.nodes.new("ShaderNodeAddShader")
        nt.links.new(add.outputs["Shader"], out.inputs[0])
        nt.links.new(light.outputs["Emission"], out.inputs[1])
        return out.outputs["Shader"]
    return build


def math_chain(nt, socket, ops):
    """socket through Math nodes: (operation, value); SUBTRACT_FROM is value - x."""
    for op, value in ops:
        node = nt.nodes.new("ShaderNodeMath")
        if op == "SUBTRACT_FROM":
            node.operation = "SUBTRACT"
            node.inputs[0].default_value = value
            nt.links.new(socket, node.inputs[1])
        else:
            node.operation = op
            nt.links.new(socket, node.inputs[0])
            node.inputs[1].default_value = value
        socket = node.outputs["Value"]
    return socket


def bloom_shader(strength, power):
    """What bloom adds round a bright light, as geometry (the Quest has no post-processing): a shell brightest where
    it faces the eye, gone at its silhouette, additive."""
    def build(nt):
        weight = nt.nodes.new("ShaderNodeLayerWeight")
        f = math_chain(nt, weight.outputs["Facing"], [("SUBTRACT_FROM", 1.0), ("POWER", power), ("MULTIPLY", strength)])
        e = emission(nt, HOT, 1.0)
        nt.links.new(f, e.inputs["Strength"])
        add = nt.nodes.new("ShaderNodeAddShader")
        nt.links.new(nt.nodes.new("ShaderNodeBsdfTransparent").outputs[0], add.inputs[0])
        nt.links.new(e.outputs["Emission"], add.inputs[1])
        return add.outputs["Shader"]
    return build


def pool_shader(nt):
    """The light under the orb: hot in the middle, fading out to the disc's edge (its UV's u is the radius)."""
    coord = nt.nodes.new("ShaderNodeTexCoord")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(coord.outputs["UV"], sep.inputs["Vector"])
    f = math_chain(nt, sep.outputs["X"], [("SUBTRACT_FROM", 1.0), ("POWER", 5.0), ("MULTIPLY", 20.0)])
    e = emission(nt, HOT, 1.0)
    nt.links.new(f, e.inputs["Strength"])
    return e.outputs["Emission"]


def core(collection):
    import numpy as np

    import random

    lit = {
        "dim": material("RingDim", lambda nt: emission(nt, GOLD, 1.6).outputs["Emission"]),
        "amber": material("RingAmber", lambda nt: emission(nt, GOLD, 3.0).outputs["Emission"]),
        "hot": material("RingHot", lambda nt: emission(nt, WHITE_HOT, 6.0).outputs["Emission"]),
    }
    tiers = (0, 1, 2)
    metal = material("RingMetal", lambda nt: principled(nt, (0.02, 0.02, 0.025), 0.05, 0.7).outputs["BSDF"])
    rings = []
    rng = random.Random(11)
    lit_set = lit_rings()
    for i, (ro, ri, top, t) in enumerate(RINGS):
        # Each step of its section a strip of its own, so that shaded smooth it is round along the circle (a mirror
        # shows every facet) and still sharp at its edges.
        m = Mesh()
        prof = ring_profile(ri, ro, top, t)
        # Segments by radius: the same chord length on every ring, 192 round the outermost.
        segments = max(48, round(192 * ro / RING_OUTER))
        for a, b in zip(prof, prof[1:]):
            m.add(*lathe([a, b], segments=segments, closed=False))
        ring = m.make(f"CoreRing{i}", [metal], collection)
        rings.append(ring)
        if i in lit_set:
            lights = Mesh()
            dots(lights, ri + min(LIGHT_IN, (ro - ri) / 2), top + 0.0025, rng, i / (len(RINGS) - 1), tiers)
            lights.make(f"RingLights{i}", list(lit.values()), collection, parent=ring)
    for j, (r, z, col, dashes, duty) in enumerate(HOLOS):
        m = Mesh()
        m.add(*ring_line(r, 0.008, z, dashes, duty))
        m.make(f"Holo{j}", [lit[col]], collection)
    # The light pool on the centre plate, its UV's u the radius: hot under the orb, spreading over the inner grooves.
    pool_r, pool_z = 0.5, RINGS[-1][2] + 0.0035
    m = Mesh()
    m.add(*lathe([(pool_r, pool_z), (0.0, pool_z)], closed=False))
    pool = m.make("RingPool", [material("RingPool", pool_shader)], collection)
    uv = pool.data.uv_layers.new(name="UVMap")
    for loop in pool.data.loops:
        v = pool.data.vertices[loop.vertex_index].co
        uv.data[loop.index].uv = (math.hypot(v.x, v.y) / pool_r, 0.5)

    # The orb: smoked glass with faint circuitry, two clear shells of it inside, nested frames round a hot chip,
    # sparks between the layers, a glow round the chip; its light on the rings below.
    a, b = circuit_texture("CoreCircuitA", seed=1), circuit_texture("CoreCircuitB", seed=7)
    m = Mesh()
    m.add(*sphere(CORE_R))
    glass = m.make("CoreGlass", [material("CoreGlass", circuit_shader(b, CORE_R, (1.0, 0.55, 0.25), 0.35, True))],
                   collection, location=(0, 0, CORE_Z))
    # Shell 1 turned 45 degrees so its squares don't line up with the others' (the turn on the object, not in the
    # projection, so that zr/Core's projection matches).
    for name, r, img, strength, turn in (("CoreShell1", CORE_R * 0.8, a, 2.6, 45), ("CoreShell2", CORE_R * 0.55, b, 2.2, 0)):
        m = Mesh()
        m.add(*sphere(r))
        m.make(name, [material(name, circuit_shader(img, r, GOLD, strength, False))], collection,
               parent=glass).rotation_euler = (0, 0, math.radians(turn))
    m = Mesh()
    m.add(*cube(0.035))
    chip = material("CoreChip", lambda nt: emission(nt, HOT, 10.0).outputs["Emission"])
    frame = material("CoreFrame", lambda nt: emission(nt, GOLD, 3.5).outputs["Emission"])
    m.make("CoreChip", [chip], collection, parent=glass, smooth=False)
    for i, half in enumerate((0.1, 0.14, 0.19)):
        m = Mesh()
        m.add(*cube_frame(half, 0.0025))
        m.make(f"CoreFrame{i}", [frame], collection, parent=glass, smooth=False).rotation_euler = (
            0, 0, math.radians(15 * i))
    rng = np.random.default_rng(4)
    m = Mesh()
    for _ in range(260):
        d = rng.normal(size=3)
        p = d / np.linalg.norm(d) * CORE_R * 0.92 * rng.random() ** 0.7
        size = rng.choice([0.0015, 0.0025, 0.004])
        m.add([tuple(p + q) for q in np.array([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1),
                                                 (0, 0, -1)]) * size],
              [(0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5)])
    m.make("CoreSparks", [material("CoreSpark", lambda nt: emission(nt, WHITE_HOT, 14.0).outputs["Emission"])],
           collection, parent=glass, smooth=False)
    m = Mesh()
    m.add(*sphere(0.12, 32, 16))
    m.make("ChipBloom", [material("ChipBloom", bloom_shader(2.5, 3.0))], collection, parent=glass)
    # The orb's light on the rings and the ledge (on the Quest the rings carry it in their bake).
    spill = bpy.data.lights.get("CoreSpill") or bpy.data.lights.new("CoreSpill", "POINT")
    # Strong, as in the reference, where the inner rings are lit gold by it.
    spill.color, spill.energy, spill.shadow_soft_size = (1.0, 0.6, 0.25), 50.0, 0.25
    light = bpy.data.objects.new("CoreSpill", spill)
    light.location = (0, 0, CORE_Z - CORE_R - 0.15)
    collection.objects.link(light)


def cube(half):
    verts = [(x * half, y * half, z * half) for x in (-1, 1) for y in (-1, 1) for z in (-1, 1)]
    return verts, [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]


def cube_frame(half, t):
    """A cube's twelve edges as thin square bars, `half` its half size."""
    verts, faces = [], []
    corners = [(x, y, z) for x in (-1, 1) for y in (-1, 1) for z in (-1, 1)]
    for a in corners:
        for b in corners:
            if a < b and sum(x != y for x, y in zip(a, b)) == 1:
                axis = next(i for i in range(3) if a[i] != b[i])
                u, w = [i for i in range(3) if i != axis]
                base = len(verts)
                for end in (a, b):
                    for su, sw in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                        p = [c * half for c in end]
                        p[u] += su * t
                        p[w] += sw * t
                        verts.append(tuple(p))
                for k in range(4):
                    k2 = (k + 1) % 4
                    faces.append((base + k, base + k2, base + 4 + k2, base + 4 + k))
    return verts, faces


def scene():
    sc = bpy.data.scenes.get("Platform") or bpy.data.scenes.new("Platform")
    sc.render.engine = "CYCLES"
    sc.cycles.device = "GPU"
    world = bpy.data.worlds.get("PlatformSky") or bpy.data.worlds.new("PlatformSky")
    world.use_nodes = True
    nt = world.node_tree
    nt.nodes.clear()
    env = nt.nodes.new("ShaderNodeTexEnvironment")
    env.image = bpy.data.images.load(SKY, check_existing=True)
    coord = nt.nodes.new("ShaderNodeTexCoord")
    turn = nt.nodes.new("ShaderNodeMapping")
    turn.inputs["Rotation"].default_value = (0, 0, math.radians(SKY_TURN))
    nt.links.new(coord.outputs["Generated"], turn.inputs["Vector"])
    nt.links.new(turn.outputs["Vector"], env.inputs["Vector"])
    bg = nt.nodes.new("ShaderNodeBackground")
    out = nt.nodes.new("ShaderNodeOutputWorld")
    nt.links.new(env.outputs["Color"], bg.inputs["Color"])
    nt.links.new(bg.outputs["Background"], out.inputs["Surface"])
    sc.world = world
    return sc


def build():
    # The strips, for bake_glow.
    global STRIPS
    sc = scene()
    coll = sc.collection
    for o in list(coll.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    mats = materials()
    deck(mats, coll)
    g = glow(mats, coll)
    ceiling(mats, coll)
    field(coll)
    wormhole(coll)
    core(coll)
    STRIPS = g.strips + underside(mats, coll).strips
    canopy(mats, coll)
    return {o.name: len(o.data.polygons) for o in coll.objects if o.type == "MESH"}


# --- bake and export ----------------------------------------------------------------------------------------------

# What gets a baked texture, at what size: an object, or a pattern of them sharing one. The glow strips, the force field,
# the wormhole and the orb are drawn unlit in Unity from their own colours and textures, so they need none; nor do the
# core's rings since 2026-11-04 (the user's call): black glass, whose look is all reflection, which zr/BakedGloss
# draws (surfaces() still gives them their kind and UVs).
BAKED = [("PlatformDeck", "PlatformDeckLit", 8192), ("PlatformCanopy", "PlatformCanopyLit", 4096),
         ("PlatformCeiling", "PlatformCeilingLit", 4096), ("PlatformUnderside", "PlatformUndersideLit", 1024)]

# Baked light goes into 8-bit textures shown as is, so what is brighter than white would clip flat around every
# light. Above KNEE it rolls off toward white instead, keeping the falloff's shape.
KNEE = 0.7


def shoulder(x):
    import numpy as np

    over = np.maximum(x - KNEE, 0)
    return np.where(x < KNEE, x, KNEE + (1 - KNEE) * (1 - np.exp(-over / (1 - KNEE))))


def to_png(hdr, image):
    """The float bake through the shoulder into an 8-bit image. Its pixels are stored as they are given, sRGB
    encoded, so the linear values are encoded first."""
    import numpy as np

    w, h = hdr.size
    px = np.empty(w * h * 4, np.float32)
    hdr.pixels.foreach_get(px)
    px = px.reshape(-1, 4)
    c = np.clip(shoulder(px[:, :3]), 0, 1)
    px[:, :3] = np.where(c <= 0.0031308, c * 12.92, 1.055 * np.power(c, 1 / 2.4) - 0.055)
    img = bpy.data.images.get(image)
    if img is None or tuple(img.size) != (w, h):
        if img:
            bpy.data.images.remove(img)
        img = bpy.data.images.new(image, w, h)
    img.pixels.foreach_set(px.ravel())
    img.filepath_raw = f"{TEXTURES}/{image}.png"
    img.file_format = "PNG"
    img.save()
    return img


# The glow round each strip, baked into the surfaces next to it rather than drawn over them in Unity: at the strip's
# edge about half as bright as the strip, gone within a few centimetres, with a faint tail. Tight, like a light seen
# through clean air; how far it spreads follows the strip's reach.
GLOW_CORE, GLOW_TAIL = 0.5, 0.06


def glow_falloff(reach):
    return 0.15 * reach + 0.006


def strip_glow(pos, strips):
    """The strips' glow at each of the points `pos` (N x 3), in linear light."""
    import numpy as np

    out = np.zeros_like(pos)
    order = np.argsort(pos[:, 0])
    xs = pos[order, 0]
    colors = [np.array(CYAN, np.float32), np.array(AMBER, np.float32)]
    for a, z, n, width, mat, reach in strips:
        r = glow_falloff(reach)
        # The tail is down to a few thousandths of the strip's light here.
        far = width / 2 + 9 * r
        lo, hi = np.searchsorted(xs, [min(a.x, z.x) - far, max(a.x, z.x) + far])
        idx = order[lo:hi]
        p = pos[idx]
        near = ((p[:, 1] > min(a.y, z.y) - far) & (p[:, 1] < max(a.y, z.y) + far) &
                (p[:, 2] > min(a.z, z.z) - far) & (p[:, 2] < max(a.z, z.z) + far))
        idx, p = idx[near], p[near]
        a_, ab = np.array(a, np.float32), np.array(z - a, np.float32)
        t = np.clip((p - a_) @ ab / ab.dot(ab), 0, 1)
        e = np.maximum(np.linalg.norm(p - a_ - t[:, None] * ab, axis=1) - width / 2, 0)
        # Only in front of the strip: none on the surface behind it.
        front = (p - a_) @ np.array(n, np.float32) > -0.005
        g = (GLOW_CORE * np.exp(-e / r) + GLOW_TAIL * np.exp(-e / (3 * r))) * front * min(width / 0.03, 1) ** 0.5
        out[idx] += g[:, None] * colors[min(mat, 1)]
    return out


def bake_glow(objs, hdr):
    """Adds the strips' glow to the objects' baked image: bakes where each texel is (an emission encoding its position, as
    Cycles has no position bake), then sums the strips' glow there."""
    import numpy as np

    sc = bpy.context.scene
    w, h = hdr.size
    pos = bpy.data.images.get("BakePosition")
    if pos is None or tuple(pos.size) != (w, h):
        if pos:
            bpy.data.images.remove(pos)
        pos = bpy.data.images.new("BakePosition", w, h, float_buffer=True)
    pos.pixels.foreach_set(np.zeros(w * h * 4, np.float32))

    def position(nt):
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        enc = nt.nodes.new("ShaderNodeVectorMath")
        enc.operation = "MULTIPLY_ADD"
        enc.inputs[1].default_value = (1 / 256, 1 / 256, 1 / 256)
        enc.inputs[2].default_value = (0.5, 0.5, 0.5)
        nt.links.new(geo.outputs["Position"], enc.inputs[0])
        e = emission(nt, (1, 1, 1), 1)
        nt.links.new(enc.outputs["Vector"], e.inputs["Color"])
        return e.outputs["Emission"]

    m = material("BakePosition", position)
    node = m.node_tree.nodes.new("ShaderNodeTexImage")
    node.image = pos
    m.node_tree.nodes.active = node
    saved = {obj: list(obj.data.materials) for obj in objs}
    for obj, mats in saved.items():
        for i in range(len(mats)):
            obj.data.materials[i] = m
    samples = sc.cycles.samples
    sc.cycles.samples = 1
    bpy.ops.object.bake(type="EMIT")
    sc.cycles.samples = samples
    for obj, mats in saved.items():
        for i, s in enumerate(mats):
            obj.data.materials[i] = s

    px = np.empty(w * h * 4, np.float32)
    pos.pixels.foreach_get(px)
    px = px.reshape(-1, 4)
    valid = np.flatnonzero(px[:, :3].any(axis=1))
    glow = strip_glow((px[valid, :3] - 0.5) * 256, STRIPS)
    hpx = np.empty(w * h * 4, np.float32)
    hdr.pixels.foreach_get(hpx)
    hpx = hpx.reshape(-1, 4)
    hpx[valid, :3] += glow
    hdr.pixels.foreach_set(hpx.ravel())
    # A float image the deck's size is a gigabyte: an 8K bake ran a 32 GB machine out of memory holding them all.
    bpy.data.images.remove(pos)
    bpy.data.materials.remove(m)


# The BlenderKit materials art/hub/materials.py downloads, baked onto the platform in place of the plain ones, and
# repeated again at full resolution by zr/BakedGloss for the reflections. A kind per face: the deck's tiles, the
# pillars and the ceiling's panels a polished floor, the beams, bases and conduits dark brushed metal. The gloss panels
# are kept as a kind but no face takes them since 2026-11-03 (kind_of).
# (slug, metres per repeat, how much of its colour it keeps: the deck stays a dark one, how much of its metallic: a
# pure metal has no diffuse light to bake, so its surfaces would bake black and show nothing but the blurred probe)
# The core's rings (2026-11-04, the user's pick): Black Opaque Glass. It shares the floor's vertex colour:
# zr/BakedGloss on the rings' own material picks its slice for that.
KINDS = [("glossy-black-metal", 7.0, 1.0, 1.0), ("gloss-panels", 3.0, 1.0, 0.5), ("brushed-black", 1.0, 1.0, 1.0),
         ("black-glass", 1.0, 1.0, 1.0)]
FLOOR, PANELS, TRIM, RING = range(4)
CACHE = REPO + "/art/hub/cache"
# What kind_material() brought in, for bake() to remove again: BlenderKit's licence doesn't let hub.blend, which is in
# git, carry the materials themselves.
APPENDED = []


def kind_of(obj, mat):
    if mat == "RingMetal":
        return RING
    # The pillars and the ceiling the floor's polished black too, the roof's beams and the conduits brushed (2026-11-03,
    # the user's call: the gloss panels read as concrete).
    if mat == "PlatformObsidian":
        return FLOOR
    if mat == "PlatformTitanium":
        return TRIM
    return None


def surfaces(obj, bake=True):
    """Gives each face that takes a material its kind and a mapping, and the kind's material for the bake: a colour per
    face (R floor, G panels, B trim; black for none, 0 and 1 only, so no colour conversion changes them), kept for
    zr/BakedGloss, and UVs in metres, planar per face, along the floor or else level and up the face, so the
    materials keep their real size and run level around the pillars. A panel face starts its repeat at its corner and
    stretches it a little to fit a whole number, so the material's panel seams meet the face's edges. Not for a bake:
    the faces keep their own materials."""
    me = obj.data
    colors = me.color_attributes.get("Surface") or me.color_attributes.new("Surface", "BYTE_COLOR", "CORNER")
    uv = me.uv_layers.get("SurfaceUV") or me.uv_layers.new(name="SurfaceUV")
    slots = {}
    for poly in me.polygons:
        kind = kind_of(obj.name, obj.material_slots[poly.material_index].material.name)
        c = [0, 0, 0, 1]
        if kind is not None:
            c[FLOOR if kind == RING else kind] = 1
        n = poly.normal
        if abs(n.z) > 0.9:
            t, b = Vector((1, 0, 0)), Vector((0, 1, 0))
        else:
            t = Vector((-n.y, n.x, 0)).normalized()
            b = n.cross(t)
        ps = [me.vertices[me.loops[li].vertex_index].co for li in poly.loop_indices]
        us, vs = [p.dot(t) for p in ps], [p.dot(b) for p in ps]
        if kind == RING:
            us, vs = turned(ps, n)
        if kind == PANELS:
            us, vs = fit(us, KINDS[PANELS][1]), fit(vs, KINDS[PANELS][1])
        for li, u, v in zip(poly.loop_indices, us, vs):
            colors.data[li].color = c
            uv.data[li].uv = (u, v)
        if kind is not None and bake:
            if kind not in slots:
                me.materials.append(kind_material(kind))
                slots[kind] = len(me.materials) - 1
            poly.material_index = slots[kind]


def turned(ps, n):
    """UVs for a turned ring: u round it, v across (outward on a top, up a side), in metres, with a whole number of
    metres round the circle at the face's radius, so the metal's brushing meets itself where the circle closes."""
    rm = sum(math.hypot(p.x, p.y) for p in ps) / len(ps)
    k = max(1, round(2 * math.pi * rm)) / (2 * math.pi)
    a0 = math.atan2(ps[0].y, ps[0].x)
    us, vs = [], []
    for p in ps:
        a = math.atan2(p.y, p.x)
        a = a0 + (a - a0 + math.pi) % (2 * math.pi) - math.pi
        us.append(k * a)
        vs.append(math.hypot(p.x, p.y) if abs(n.z) > 0.5 else p.z)
    return us, vs


def fit(xs, size):
    lo, w = min(xs), max(xs) - min(xs)
    n = max(1, round(w / size))
    stretch = n * size / w if w > 0 else 1
    # Squeezing a 3 m panel onto a narrow strip only blurs it: past a third either way, it's just cut off.
    if not 0.75 <= stretch <= 1.33:
        stretch = 1
    return [(x - lo) * stretch for x in xs]


def kind_material(kind):
    """The kind's BlenderKit material from the cache, reading the metre UVs (one repeat per its size, its normal
    map's tangents along them too) and its colour darkened."""
    slug, size, keep, metal = KINDS[kind]
    name = "Tile " + slug
    if name in bpy.data.materials:
        return bpy.data.materials[name]
    with bpy.data.libraries.load(f"{CACHE}/{slug}.blend", link=False) as (src, dst):
        dst.materials = list(src.materials[:1])
    m = dst.materials[0]
    m.name = name
    nt = m.node_tree
    APPENDED.extend(n.image for n in nt.nodes if n.type == "TEX_IMAGE" and n.image)
    uv = nt.nodes.new("ShaderNodeUVMap")
    uv.uv_map = "SurfaceUV"
    scale = nt.nodes.new("ShaderNodeVectorMath")
    scale.operation = "SCALE"
    scale.inputs["Scale"].default_value = 1 / size
    nt.links.new(uv.outputs["UV"], scale.inputs[0])
    for link in list(nt.links):
        if link.from_node.type in ("TEX_COORD", "UVMAP") and link.from_node != uv and link.from_socket.name == "UV":
            nt.links.new(scale.outputs["Vector"], link.to_socket)
    for n in nt.nodes:
        if n.type == "TEX_IMAGE" and not n.inputs["Vector"].links:
            nt.links.new(scale.outputs["Vector"], n.inputs["Vector"])
        if n.type == "NORMAL_MAP":
            n.uv_map = "SurfaceUV"
    out = next(n for n in nt.nodes if n.type == "OUTPUT_MATERIAL" and n.is_active_output)
    bsdf = out.inputs["Surface"].links[0].from_node
    base = bsdf.inputs["Base Color"]
    dim = nt.nodes.new("ShaderNodeMix")
    dim.data_type = "RGBA"
    dim.blend_type = "MULTIPLY"
    dim.inputs["Factor"].default_value = 1
    dim.inputs["B"].default_value = (keep, keep, keep, 1)
    if base.links:
        nt.links.new(base.links[0].from_socket, dim.inputs["A"])
    else:
        dim.inputs["A"].default_value = base.default_value
    nt.links.new(dim.outputs["Result"], base)
    metallic = bsdf.inputs["Metallic"]
    if metallic.links:
        less = nt.nodes.new("ShaderNodeMath")
        less.operation = "MULTIPLY"
        less.inputs[1].default_value = metal
        nt.links.new(metallic.links[0].from_socket, less.inputs[0])
        nt.links.new(less.outputs["Value"], metallic)
    else:
        metallic.default_value *= metal
    return m


DRAFT_SAMPLES = 64


def bake(samples=384, draft=False, sizes=None):
    """Diffuse light (sky, strips, the core), emission and the strips' glow into each baked object's texture, with the
    surfaces' materials (surfaces()), relief included; then each of those objects is left with a single material
    showing it, so Unity draws it in one call. Rebuild before baking again. `sizes` overrides BAKED's texture sizes
    by object name; a draft bakes a quarter of each size (at least 1K) at DRAFT_SAMPLES."""
    import numpy as np

    sc = bpy.data.scenes["Platform"]
    bpy.context.window.scene = sc
    if draft:
        samples = DRAFT_SAMPLES
    sc.cycles.samples = samples
    sc.cycles.bake_type = "COMBINED"
    bk = sc.render.bake
    bk.margin = 16
    done = {}
    # The core's rings, unbaked: their UV0 unused (zr/BakedGloss reads the kind's UVs from UV1).
    for obj in sc.objects:
        if obj.name.startswith("CoreRing"):
            if not obj.data.uv_layers:
                obj.data.uv_layers.new(name="UVMap")
            surfaces(obj, bake=False)
    for name, image, size in BAKED:
        size = (sizes or {}).get(name, size)
        if draft:
            size = max(1024, size // 4)
        # Several objects bake into one texture together: edited at once, their UVs pack into one atlas.
        objs = sorted((o for o in sc.objects if fnmatch.fnmatchcase(o.name, name)), key=lambda o: o.name)
        for o in sc.objects:
            o.select_set(o in objs)
        bpy.context.view_layer.objects.active = objs[0]
        for obj in objs:
            uv = obj.data.uv_layers.get("Bake") or obj.data.uv_layers.new(name="Bake")
            obj.data.uv_layers.active = uv
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(island_margin=0.003)
        bpy.ops.object.mode_set(mode="OBJECT")
        for obj in objs:
            surfaces(obj)
        hdr = bpy.data.images.get(image + "HDR")
        if hdr is None or tuple(hdr.size) != (size, size):
            if hdr:
                bpy.data.images.remove(hdr)
            hdr = bpy.data.images.new(image + "HDR", size, size, float_buffer=True)
        for slot in {s.material for obj in objs for s in obj.material_slots}:
            nt = slot.node_tree
            node = nt.nodes.get("Bake target") or nt.nodes.new("ShaderNodeTexImage")
            node.name = "Bake target"
            node.image = hdr
            nt.nodes.active = node
        # The passes given each time rather than left to the operator's remembered ones, which bake_glow's bake changes.
        bpy.ops.object.bake(type="COMBINED", pass_filter={"DIRECT", "INDIRECT", "DIFFUSE", "EMIT"})
        px = np.empty(size * size * 4, np.float32)
        hdr.pixels.foreach_get(px)
        if not px.reshape(-1, 4)[:, :3].any():
            # Cycles only reports running out of GPU memory, and the bake comes out black.
            raise RuntimeError(f"{name}: the bake came out black (out of GPU memory? or only pure metals and black, "
                               "which have no diffuse light to bake: KINDS)")
        del px
        bake_glow(objs, hdr)
        img = to_png(hdr, image)
        bpy.data.images.remove(hdr)

        def lit(nt, img=img):
            tex = nt.nodes.new("ShaderNodeTexImage")
            tex.image = img
            e = emission(nt, (1, 1, 1), 1)
            nt.links.new(tex.outputs["Color"], e.inputs["Color"])
            return e.outputs["Emission"]

        baked = material(image, lit)
        for obj in objs:
            obj.data.materials.clear()
            obj.data.materials.append(baked)
            for poly in obj.data.polygons:
                poly.material_index = 0
        done[name] = image
    for m in [m for m in bpy.data.materials if m.name.startswith("Tile ")]:
        bpy.data.materials.remove(m)
    for img in APPENDED:
        bpy.data.images.remove(img)
    APPENDED.clear()
    return done


def export():
    sc = bpy.data.scenes["Platform"]
    bpy.context.window.scene = sc
    for o in sc.objects:
        o.select_set(o.type == "MESH")
    bpy.ops.export_scene.fbx(filepath=f"{UNITY}/Platform.fbx", use_selection=True, object_types={"MESH"},
                             mesh_smooth_type="FACE", path_mode="STRIP", embed_textures=False)
    import shutil
    for name in ["PlatformDeckLit", "PlatformCanopyLit", "PlatformCeilingLit", "PlatformUndersideLit",
                 "CoreCircuitA", "CoreCircuitB"]:
        shutil.copy(f"{TEXTURES}/{name}.png", f"{UNITY}/{name}.png")
    return "exported"


def gpu():
    prefs = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA"):
        try:
            prefs.compute_device_type = kind
        except TypeError:
            continue
        prefs.get_devices()
        if any(d.type == kind for d in prefs.devices):
            for d in prefs.devices:
                d.use = d.type == kind
            return kind
    return "CPU"


if __name__ == "__main__":
    import sys
    import time

    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    start = time.time()
    device = gpu()
    build()
    bake(draft="draft" in args, sizes={k: int(v) for k, v in (a.split("=") for a in args if "=" in a)})
    print(f"zr: baked on {device} in {time.time() - start:.0f} s{' (draft)' if 'draft' in args else ''}", flush=True)
    export()
    bpy.ops.wm.save_mainfile()
