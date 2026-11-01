"""The Hub's platform (P8): a hexagonal command deck, built from code so it can be tweaked and rebuilt.

Run inside hub.blend (blender-mcp or the Python console):
    exec(open("/path/to/art/hub/platform.py").read()); build()
then bake() and export(). Everything lands in the `Platform` scene, which uses the Hub's sky as its world so the bake
is lit like the skybox the headset shows.

Blender +Y is the user's forward in Unity, +Z is up. The hexagon has corners at 0, 60, ... degrees, so a flat side
faces the user and pillars (next step) stand at the corners, out of the forward view.
"""

import math
import random

import bmesh
import bpy
from mathutils import Vector

REPO = "/home/naqstt/Work/repos/zr"
TEXTURES = REPO + "/art/hub/textures"
UNITY = REPO + "/quest/Assets/Environments/Hub"

# Circumradii of the hexagonal rings, centre outward.
R_GLASS = 3.5     # recessed centre glass
R_SLOPE = 3.6     # glowing chamfer up from the glass
R_RIM = 3.85      # metal rim
R_A = 5.6         # inner tile band ends; a light channel follows
R_CH = 5.8
R_B = 8.42        # outer tile band ends at the step up to the rail plinth
R_PLINTH = 9.0
GLASS_Z = -0.06
PLINTH_Z = 0.12
EDGE_Z = -0.45    # the slab's outer face goes down to here
GAP = 0.02        # between tiles
TILE_T = 0.04
BEVEL = 0.006
BASE_Z = -0.025   # floor of the gaps between tiles

RAIL_H = 1.1
POSTS = 7         # per side
RAIL_END = 0.1    # fraction of a side left free at each corner for the pillars

# Pillars stand on the corners; the roof's eave beam joins their tops and its slopes rise to a closed centre.
PILLAR_OUT = 9.05
# Chevron cross-sections up a pillar: (height, width along each side from the corner, depth inward).
PILLAR = [(PLINTH_Z, 1.05, 0.6), (0.9, 0.85, 0.5), (5.2, 0.75, 0.42), (6.0, 1.15, 0.75), (6.35, 1.15, 0.75)]
EAVE_IN, EAVE_OUT = 8.1, 9.25
EAVE_LOW, EAVE_HIGH, EAVE_TOP = 6.0, 6.35, 6.7
R_CEILING = 3.4
CEILING_Z = 7.4

CYAN = (0.25, 0.85, 1.0)
AMBER = (1.0, 0.45, 0.08)

SKY = TEXTURES + "/Neon Spire City at Sunset - 360.png"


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
        # Every glowing strip, for its halo and its reflection in the floor: (a, b, normal, width, mat, halo, caps).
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

    def strip(self, a, b, normal, width, mat, halo=0.06, caps=True):
        """A flat glowing strip from a to b, facing `normal`, with a halo reaching `halo` beyond its edges; `caps`
        rounds the halo's ends, which strips continuing one another (a ring's segments) leave off."""
        side = (b - a).cross(normal).normalized() * width / 2
        self.face([a - side, b - side, b + side, a + side], mat, normal)
        self.strips.append((a.copy(), b.copy(), normal.copy(), width, mat, halo, caps))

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


def circuit_texture(size=1024, seed=7):
    """Traces in 45-degree steps with pads at their ends, white on black: a mask for the floor tiles' circuits."""
    import numpy as np

    rng = random.Random(seed)
    m = np.zeros((size, size), np.float32)
    cell = size // 64
    dirs = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)]

    def disc(x, y, r):
        x0, x1, y0, y1 = max(0, x - r), min(size, x + r + 1), max(0, y - r), min(size, y + r + 1)
        yy, xx = np.mgrid[y0:y1, x0:x1]
        m[y0:y1, x0:x1] = np.maximum(m[y0:y1, x0:x1], ((xx - x) ** 2 + (yy - y) ** 2 <= r * r).astype(np.float32))

    for _ in range(60):
        x, y = rng.randrange(4, 60) * cell, rng.randrange(4, 60) * cell
        d = rng.randrange(0, 8, 2)
        disc(x, y, 5)
        for _ in range(rng.randint(2, 5)):
            dx, dy = dirs[d]
            for _ in range(rng.randint(3, 12) * cell):
                nx, ny = x + dx, y + dy
                if not (6 <= nx < size - 6 and 6 <= ny < size - 6):
                    break
                x, y = nx, ny
                m[y - 1:y + 2, x - 1:x + 2] = 1
            d = (d + rng.choice([-1, 1])) % 8
        disc(x, y, 6)
        m[max(0, y - 3):y + 4, max(0, x - 3):x + 4] *= 0.0 if rng.random() < 0.5 else 1.0  # hollow pads, some
    rgb = np.repeat(m[..., None], 3, axis=2)
    return save_image("Circuits", rgb)


def map_texture(size=2048, seed=3):
    """The centre glass: a holographic tactical map, in the colours the headset's UI uses."""
    import numpy as np

    rng = np.random.default_rng(seed)
    v = (np.arange(size) + 0.5) / size * 2 - 1  # -1..1 across the hexagon's circumradius
    x, y = np.meshgrid(v, v)
    r = np.hypot(x, y)
    th = np.arctan2(y, x)
    inr = math.cos(math.radians(30))
    # Distance to the hexagon's edge, positive inside (corners on the x axis, like the mesh).
    hexd = inr - np.max([np.abs(x * math.cos(a) + y * math.sin(a)) for a in np.radians([30, 90, 150])], axis=0)

    def line(d, w):
        return np.exp(-((d / w) ** 2))

    glow = np.zeros_like(x)
    glow += 1.6 * line(hexd - 0.012, 0.004) + 0.5 * line(hexd - 0.012, 0.03)
    glow += 0.35 * line(hexd - 0.05, 0.002)
    g = 1 / 24
    glow += 0.10 * (line((x / g) - np.round(x / g), 0.04) + line((y / g) - np.round(y / g), 0.04))
    for rr, s, dashed in [(0.06, 1.2, False), (0.13, 0.9, False), (0.22, 0.6, True), (0.36, 0.8, False),
                          (0.50, 0.5, True), (0.64, 0.9, False), (0.70, 0.35, False)]:
        ring = line(r - rr, 0.0035) + 0.25 * line(r - rr, 0.02)
        if dashed:
            ring *= (np.sin(th * 72) > 0).astype(np.float32)
        glow += s * ring
    spokes = np.abs(np.sin(th * 6))  # every 30 degrees
    glow += 0.25 * line(spokes * r, 0.002) * (r > 0.13) * (r < 0.70)
    glow += 0.9 * (line(x, 0.002) + line(y, 0.002)) * (r < 0.70)
    ticks = line(np.abs(np.sin(th * 36)) * r, 0.003) * ((r > 0.64) & (r < 0.67))
    glow += 0.8 * ticks
    glow += 2.0 * line(r, 0.015)
    # Land masses: low-frequency noise, filled faintly and outlined.
    n = np.zeros_like(x)
    for _ in range(14):
        f = rng.uniform(2, 7)
        a = rng.uniform(0, 2 * math.pi)
        n += np.sin((x * math.cos(a) + y * math.sin(a)) * f * math.pi + rng.uniform(0, 6.3)) / f
    land = (n > 0.35) & (hexd > 0.06)
    edge = line(n - 0.35, 0.01) * (hexd > 0.06)
    glow += 0.3 * land + 0.6 * edge
    glow *= hexd > 0
    base = np.array([0.01, 0.045, 0.09], np.float32)
    col = np.array(CYAN, np.float32)
    rgb = base + (1 - np.exp(-glow[..., None] * 1.2)) * col
    rgb = np.clip(rgb, 0, 1) ** 2.2  # stored sRGB; Blender's pixels are linear
    return save_image("PlatformMap", rgb[::-1].copy())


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
    circuits = circuit_texture()
    plan = map_texture()

    def obsidian(nt):
        # Tiles vary a little in shade, and some carry circuit traces that glow faintly.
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
        coord = nt.nodes.new("ShaderNodeTexCoord")
        mapping = nt.nodes.new("ShaderNodeMapping")
        mapping.inputs["Scale"].default_value = (0.35, 0.35, 0.35)  # one circuit tile per 2.9 m
        nt.links.new(coord.outputs["Object"], mapping.inputs["Vector"])
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = circuits
        tex.interpolation = "Linear"
        nt.links.new(mapping.outputs["Vector"], tex.inputs["Vector"])
        has = nt.nodes.new("ShaderNodeMath")
        has.operation = "GREATER_THAN"
        has.inputs[1].default_value = 1.15  # tiles whose shade is in the top third carry circuits
        nt.links.new(shade.outputs["Result"], has.inputs[0])
        amount = nt.nodes.new("ShaderNodeMath")
        amount.operation = "MULTIPLY"
        nt.links.new(tex.outputs["Color"], amount.inputs[0])
        nt.links.new(has.outputs["Value"], amount.inputs[1])
        p.inputs["Emission Color"].default_value = (*CYAN, 1)
        strength = nt.nodes.new("ShaderNodeMath")
        strength.operation = "MULTIPLY"
        strength.inputs[1].default_value = 0.12
        nt.links.new(amount.outputs["Value"], strength.inputs[0])
        nt.links.new(strength.outputs["Value"], p.inputs["Emission Strength"])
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

    def glass_center(nt):
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = plan
        coord = nt.nodes.new("ShaderNodeTexCoord")
        nt.links.new(coord.outputs["UV"], tex.inputs["Vector"])
        e = emission(nt, (1, 1, 1), 4)
        nt.links.new(tex.outputs["Color"], e.inputs["Color"])
        return e.outputs["Emission"]

    def glass_rail(nt):
        p = principled(nt, (0.02, 0.06, 0.08), 0.05)
        p.inputs["Alpha"].default_value = 0.2
        return p.outputs["BSDF"]

    return {
        "obsidian": material("PlatformObsidian", obsidian),
        "gap": material("PlatformGap", gap),
        "titanium": material("PlatformTitanium", titanium),
        "cyan": material("PlatformCyan", lambda nt: emission(nt, CYAN, 6).outputs["Emission"]),
        "amber": material("PlatformAmber", lambda nt: emission(nt, AMBER, 6).outputs["Emission"]),
        "map": material("PlatformMap", glass_center),
        # Drawn with zr/Glow in Unity; in Blender they only need to exist (hidden from the bake).
        "halo_cyan": material("PlatformHaloCyan", lambda nt: emission(nt, CYAN, 0).outputs["Emission"]),
        "halo_amber": material("PlatformHaloAmber", lambda nt: emission(nt, AMBER, 0).outputs["Emission"]),
        "refl_cyan": material("PlatformReflCyan", lambda nt: emission(nt, CYAN, 0).outputs["Emission"]),
        "refl_amber": material("PlatformReflAmber", lambda nt: emission(nt, AMBER, 0).outputs["Emission"]),
        "railglass": material("PlatformRailGlass", glass_rail),
    }


# --- geometry -----------------------------------------------------------------------------------------------------


def tiles(b, mat, r0, r1, per_side, rows, rnd, tile_ids):
    for k in range(6):
        for j in range(rows):
            ra, rb = r0 + (r1 - r0) * j / rows, r0 + (r1 - r0) * (j + 1) / rows
            for i in range(per_side):
                ta, tb = i / per_side, (i + 1) / per_side
                quad = [hp(ra, k, ta), hp(ra, k, tb), hp(rb, k, tb), hp(rb, k, ta)]
                first = len(b.faces)
                b.prism(inset(quad, GAP / 2), -TILE_T, mat, BEVEL)
                value = rnd.random()
                tile_ids.extend([value] * (len(b.faces) - first))


def deck(mats, collection):
    """What is seen up close: floor tiles, the rim around the glass, the rail plinth, the slab's outer face and the
    rails' metal. One mesh, one baked texture, kept for these alone so the tiles get its texels."""
    b = Builder()
    O, T = 0, 1
    rnd = random.Random(11)
    ids = []
    tiles(b, O, R_RIM + GAP, R_A, 5, 2, rnd, ids)
    tiles(b, O, R_CH, R_B, 6, 2, rnd, ids)
    n_tiles = len(b.faces)
    b.loft([(R_SLOPE, 0), (R_RIM, 0), (R_RIM, BASE_Z)], T)
    # Up the step to the plinth, across it and down the slab's outer face.
    b.loft([(R_B, BASE_Z), (R_B, PLINTH_Z), (R_PLINTH, PLINTH_Z), (R_PLINTH, EDGE_Z)], T)
    obj = b.make("PlatformDeck", [mats["obsidian"], mats["titanium"]], collection)
    attr = obj.data.attributes.new("tile", "FLOAT", "FACE")
    attr.data.foreach_set("value", ids + [0.0] * (len(obj.data.polygons) - n_tiles))
    return obj


def rail_frame(k):
    """Where a side's rail stands: its post positions at the base and top, leaning outward a little."""
    base_r, top_r = 8.72, 8.85
    pts = []
    for i in range(POSTS):
        t = RAIL_END + (1 - 2 * RAIL_END) * i / (POSTS - 1)
        pts.append((hp(base_r, k, t, PLINTH_Z), hp(top_r, k, t, PLINTH_Z + RAIL_H)))
    return pts


def rails(b, mat):
    up = Vector((0, 0, 1))
    for k in range(6):
        posts = rail_frame(k)
        along = (posts[-1][0] - posts[0][0]).normalized()
        n = side_normal(k)
        for base, top in posts:
            b.box(base, top, along, 0.05, n, 0.08, mat)
        # Top and bottom rails, end to end.
        for h, size in [(RAIL_H - 0.03, 0.07), (0.16, 0.05)]:
            f = h / RAIL_H
            a = posts[0][0].lerp(posts[0][1], f) - along * 0.05
            z = posts[-1][0].lerp(posts[-1][1], f) + along * 0.05
            b.box(a, z, up, size, n, 0.09, mat)


def glow(mats, collection):
    b = Builder()
    C, A = 0, 1
    up = Vector((0, 0, 1))
    b.loft([(R_GLASS, GLASS_Z), (R_SLOPE, 0)], C)
    # The light channel between the tile bands.
    b.loft([(R_A + 0.08, BASE_Z + 0.012), (R_CH - 0.08, BASE_Z + 0.012)], C)
    for k in range(6):
        b.strips.append((hp(R_SLOPE, k, 0, 0), hp(R_SLOPE, k, 1, 0), up, 0.05, C, 0.25, True))
        r = (R_A + R_CH) / 2
        b.strips.append((hp(r, k, 0, 0), hp(r, k, 1, 0), up, 0.04, C, 0.15, True))
    # Seams along the corner lines, and light slots in the middle of each side of the outer band.
    for k in range(6):
        b.strip(hp(R_RIM + GAP, k, 0, -0.008), hp(R_A, k, 0, -0.008), up, 0.012, C, 0.08)
        b.strip(hp(R_CH, k, 0, -0.008), hp(R_B, k, 0, -0.008), up, 0.012, C, 0.08)
        r = R_CH + (R_B - R_CH) / 2
        b.strip(hp(r, k, 1 / 3, -0.008), hp(r, k, 2 / 3, -0.008), up, 0.012, C, 0.08)
    # Step lights on the plinth's riser: cyan dashes, amber at the corners.
    for k in range(6):
        inward = -side_normal(k)
        r = R_B - 0.003
        for i in range(5):
            t0 = 0.12 + i * 0.16
            b.strip(hp(r, k, t0, 0.07), hp(r, k, t0 + 0.12, 0.07), inward, 0.02, C)
        for t0, t1 in [(0.015, 0.07), (0.93, 0.985)]:
            b.strip(hp(r, k, t0, 0.07), hp(r, k, t1, 0.07), inward, 0.02, A)
        # The slab's outer edge line.
        out = side_normal(k)
        b.strip(hp(R_PLINTH + 0.003, k, 0, -0.15), hp(R_PLINTH + 0.003, k, 1, -0.15), out, 0.035, C, 0.1)
        # The rail's top: a strip along its inner face.
        posts = rail_frame(k)
        along = (posts[-1][0] - posts[0][0]).normalized()
        f = (RAIL_H - 0.03) / RAIL_H
        a = posts[0][0].lerp(posts[0][1], f) - along * 0.05 - side_normal(k) * 0.046
        z = posts[-1][0].lerp(posts[-1][1], f) + along * 0.05 - side_normal(k) * 0.046
        b.strip(a, z, -side_normal(k), 0.02, C)
    canopy_glow(b, C)
    b.make("PlatformGlow", [mats["cyan"], mats["amber"]], collection)
    return b


def center(mats, collection):
    b = Builder()
    b.face([hp(R_GLASS, k, 0, GLASS_Z) for k in range(6)], 0, Vector((0, 0, 1)))
    obj = b.make("PlatformCenter", [mats["map"]], collection)
    uv = obj.data.uv_layers.new(name="UVMap")
    for loop in obj.data.loops:
        v = obj.data.vertices[loop.vertex_index].co
        uv.data[loop.index].uv = (v.x / (2 * R_GLASS) + 0.5, v.y / (2 * R_GLASS) + 0.5)
    return obj


def rail_glass(mats, collection):
    b = Builder()
    for k in range(6):
        posts = rail_frame(k)
        lo, hi = 0.19 / RAIL_H, (RAIL_H - 0.07) / RAIL_H
        quad = [posts[0][0].lerp(posts[0][1], lo), posts[-1][0].lerp(posts[-1][1], lo),
                posts[-1][0].lerp(posts[-1][1], hi), posts[0][0].lerp(posts[0][1], hi)]
        b.face(quad, 0, -side_normal(k))
    return b.make("PlatformRailGlass", [mats["railglass"]], collection)


def underside(mats, collection):
    """What is seen only through the tiles' gaps or looking over the rail: the gaps' floor, the slab's underside, the
    angular supports under each corner and the column the platform stands on, down into the haze."""
    b = Builder()
    G, T = 0, 1
    b.loft([(R_RIM, BASE_Z), (R_B, BASE_Z)], G)
    b.loft([(R_PLINTH, EDGE_Z), (7.4, -1.0), (2.2, -1.0)], T)
    for k in range(6):
        c = corner(k)
        a = c * 7.6 + Vector((0, 0, -0.9))
        z = c * 2.2 + Vector((0, 0, -7.0))
        along = (z - a).normalized()
        side = along.cross(Vector((0, 0, 1)))
        b.box(a, z, side, 0.35, side.cross(along), 0.6, T)
    b.loft([(2.2, -1.0), (2.2, -80.0)], T)
    up = Vector((0, 0, 1))
    g = Builder()
    for k in range(6):
        c = corner(k)
        g.strip(c * 2.21 + up * -1.2, c * 2.21 + up * -80, c, 0.05, 0)
    return (b.make("PlatformUnderside", [mats["gap"], mats["titanium"]], collection),
            g.make("PlatformCoreGlow", [mats["cyan"]], collection))


def pillar_section(k, z, w, d):
    """A pillar's chevron cross-section at height z: the corner's tip, along each side, and in toward the centre."""
    tip = corner(k) * PILLAR_OUT
    e1 = (corner(k + 1) - corner(k)).normalized()
    e2 = (corner(k - 1) - corner(k)).normalized()
    a, f = tip + e1 * w, tip + e2 * w
    pts = [tip, a, a - side_normal(k) * d, tip - corner(k) * d * 1.9, f - side_normal(k - 1) * d, f]
    return [Vector((p.x, p.y, z)) for p in pts]


def pillar_strips(k):
    """The two glow lines up a pillar's inner faces, as (bottom, top, face normal) between its taper sections."""
    lo, hi = pillar_section(k, *PILLAR[1]), pillar_section(k, *PILLAR[2])
    out = []
    for i, j, t in [(2, 3, 0.25), (4, 3, 0.25)]:
        a, b = lo[i].lerp(lo[j], t), hi[i].lerp(hi[j], t)
        n = (lo[j] - lo[i]).cross(hi[i] - lo[i]).normalized()
        if n.dot(-corner(k)) < 0:
            n = -n
        out.append((a + n * 0.003, b + n * 0.003, n))
    return out


def slope_z(r):
    return EAVE_HIGH + (CEILING_Z - EAVE_HIGH) * (EAVE_IN - r) / (EAVE_IN - R_CEILING)


def canopy(mats, collection):
    """Pillars, the eave beam on them and the roof: seen from below only, so the roof has no top."""
    b = Builder()
    O, T = 0, 1
    for k in range(6):
        sections = [pillar_section(k, *s) for s in PILLAR]
        axis = corner(k) * (PILLAR_OUT - 0.6)
        for lo, hi in zip(sections, sections[1:]):
            b.group += 1
            for j in range(6):
                quad = [lo[j], lo[(j + 1) % 6], hi[(j + 1) % 6], hi[j]]
                c = centroid(quad)
                b.face(quad, T, c - Vector((axis.x, axis.y, c.z)))
    # The eave: down its outer face, in along its bottom, up its inner face, then up the roof's underside.
    b.loft([(EAVE_OUT, EAVE_TOP), (EAVE_OUT, EAVE_LOW), (EAVE_IN, EAVE_LOW), (EAVE_IN, EAVE_HIGH)], T)
    b.loft([(EAVE_IN, EAVE_HIGH), (R_CEILING, CEILING_Z)], O)
    b.face([hp(R_CEILING, k, 0, CEILING_Z) for k in range(6)], T, Vector((0, 0, -1)))
    # The rails are here rather than with the floor: the floor's material marks where reflections may draw.
    rails(b, T)
    # Panels hung under the slopes, in rows that follow the hexagon.
    rows, per_side = 2, 3
    for k in range(6):
        n = -side_normal(k) * (CEILING_Z - EAVE_HIGH) - Vector((0, 0, EAVE_IN - R_CEILING))
        n.normalize()
        for j in range(rows):
            ra = EAVE_IN - (EAVE_IN - R_CEILING) * j / rows
            rb = EAVE_IN - (EAVE_IN - R_CEILING) * (j + 1) / rows
            for i in range(per_side):
                ta, tb = i / per_side, (i + 1) / per_side
                quad = [hp(ra, k, ta, slope_z(ra)), hp(ra, k, tb, slope_z(ra)), hp(rb, k, tb, slope_z(rb)),
                        hp(rb, k, ta, slope_z(rb))]
                # Inset flat for even gaps, then lifted back onto the slope by the ring each point lies on.
                flat = inset([Vector((p.x, p.y, 0)) for p in quad], 0.03)
                ring = [q.dot(side_normal(k)) / math.cos(math.radians(30)) for q in flat]
                quad = [Vector((q.x, q.y, slope_z(r))) for q, r in zip(flat, ring)]
                b.plate([q + n * 0.06 for q in quad], n, 0.06, O, 0.01)
    return b.make("PlatformCanopy", [mats["obsidian"], mats["titanium"]], collection)


def canopy_glow(b, C):
    up = Vector((0, 0, 1))
    for k in range(6):
        for a, z, n in pillar_strips(k):
            b.strip(a, z, n, 0.04, C)
        # Along the eave's inner face, just above its bottom edge.
        r = EAVE_IN - 0.003
        b.strip(hp(r, k, 0, EAVE_LOW + 0.08), hp(r, k, 1, EAVE_LOW + 0.08), -side_normal(k), 0.03, C)
        # Ridge seams where the slopes meet, below the panels' gaps.
        c = corner(k)
        b.strip(c * EAVE_IN + up * (EAVE_HIGH - 0.005), c * R_CEILING + up * (CEILING_Z - 0.005), -up, 0.03, C)
    # The ceiling's emblem: rings and a hub, facing down.
    for radius, width in [(0.35, 0.05), (0.9, 0.025), (1.5, 0.06), (2.3, 0.025), (3.0, 0.04)]:
        segs = 48
        for i in range(segs):
            a0, a1 = 2 * math.pi * i / segs, 2 * math.pi * (i + 1) / segs
            p0, p1 = [Vector((math.cos(a) * radius, math.sin(a) * radius, CEILING_Z - 0.004)) for a in (a0, a1)]
            b.strip(p0, p1, -up, width, C, 0.08, caps=False)


def halo_quads(b, a, z, n, width, extra, mat, caps, core=False):
    """A soft band around a strip: a middle quad and, with `caps`, a rounded end each side (zr/Glow's UVs)."""
    along = (z - a).normalized()
    side = (z - a).cross(n).normalized() * (width / 2 + extra)
    if n.z > 0.9 and max(a.z, z.z) < 0.002:
        # A strip down in a floor gap: its halo lies on the tiles around it.
        a, z = Vector((a.x, a.y, 0.002)), Vector((z.x, z.y, 0.002))
    else:
        a, z = a + n * 0.004, z + n * 0.004
    b.group += 1
    b.face([a - side, z - side, z + side, a + side], mat, n, [(1, 0), (1, 0), (1, 1), (1, 1)])
    if caps:
        e = along * extra
        b.face([a - e - side, a - side, a + side, a - e + side], mat, n, [(0, 0), (1, 0), (1, 1), (0, 1)])
        b.face([z - side, z + e - side, z + e + side, z + side], mat, n, [(1, 0), (0, 0), (0, 1), (1, 1)])


def halos(glow_b, mats, collection):
    b = Builder()
    for a, z, n, width, mat, extra, caps in glow_b.strips:
        halo_quads(b, a, z, n, width, extra, mat, caps)
    return b.make("PlatformHalo", [mats["halo_cyan"], mats["halo_amber"]], collection)


def reflections(glow_b, mats, collection):
    """The strips above the floor mirrored below it, softer the higher they hang, with their bright line."""
    b = Builder()
    for a, z, n, width, mat, extra, caps in glow_b.strips:
        if min(a.z, z.z) < 0.03:
            continue
        m = lambda p: Vector((p.x, p.y, -p.z))
        height = (a.z + z.z) / 2
        halo_quads(b, m(a), m(z), Vector((n.x, n.y, -n.z)), width, 0.05 + 0.03 * height, mat, caps)
    return b.make("PlatformReflection", [mats["refl_cyan"], mats["refl_amber"]], collection)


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
    bg = nt.nodes.new("ShaderNodeBackground")
    out = nt.nodes.new("ShaderNodeOutputWorld")
    nt.links.new(env.outputs["Color"], bg.inputs["Color"])
    nt.links.new(bg.outputs["Background"], out.inputs["Surface"])
    sc.world = world
    return sc


def build():
    sc = scene()
    coll = sc.collection
    for o in list(coll.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    mats = materials()
    deck(mats, coll)
    g = glow(mats, coll)
    center(mats, coll)
    rail_glass(mats, coll)
    underside(mats, coll)
    canopy(mats, coll)
    # Drawn only in Unity: kept out of the bake, where they would shade the deck.
    for obj in (halos(g, mats, coll), reflections(g, mats, coll)):
        obj.hide_render = True
    return {o.name: len(o.data.polygons) for o in coll.objects}


# --- bake and export ----------------------------------------------------------------------------------------------

# What gets a baked texture, at what size. The glow strips, the centre's map and the rail glass are drawn unlit in
# Unity from their own colours and texture, so they need none.
BAKED = [("PlatformDeck", "PlatformDeckLit", 4096), ("PlatformCanopy", "PlatformCanopyLit", 2048),
         ("PlatformUnderside", "PlatformUndersideLit", 1024)]


def bake(samples=128):
    """Diffuse light (sky, strips, map) plus emission into each baked object's texture, then each of those objects
    is left with a single material showing it, so Unity draws it in one call. Rebuild before baking again."""
    sc = bpy.data.scenes["Platform"]
    bpy.context.window.scene = sc
    sc.cycles.samples = samples
    sc.cycles.bake_type = "COMBINED"
    bk = sc.render.bake
    bk.use_pass_direct = bk.use_pass_indirect = True
    bk.use_pass_diffuse = bk.use_pass_emit = True
    bk.use_pass_glossy = bk.use_pass_transmission = False
    bk.margin = 16
    done = {}
    for name, image, size in BAKED:
        obj = bpy.data.objects[name]
        for o in sc.objects:
            o.select_set(o == obj)
        bpy.context.view_layer.objects.active = obj
        uv = obj.data.uv_layers.get("Bake") or obj.data.uv_layers.new(name="Bake")
        obj.data.uv_layers.active = uv
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(island_margin=0.003)
        bpy.ops.object.mode_set(mode="OBJECT")
        img = bpy.data.images.get(image)
        if img is None or tuple(img.size) != (size, size):
            if img:
                bpy.data.images.remove(img)
            img = bpy.data.images.new(image, size, size)
        for slot in obj.material_slots:
            nt = slot.material.node_tree
            node = nt.nodes.get("Bake target") or nt.nodes.new("ShaderNodeTexImage")
            node.name = "Bake target"
            node.image = img
            nt.nodes.active = node
        bpy.ops.object.bake(type="COMBINED")
        img.filepath_raw = f"{TEXTURES}/{image}.png"
        img.file_format = "PNG"
        img.save()

        def lit(nt, img=img):
            tex = nt.nodes.new("ShaderNodeTexImage")
            tex.image = img
            e = emission(nt, (1, 1, 1), 1)
            nt.links.new(tex.outputs["Color"], e.inputs["Color"])
            return e.outputs["Emission"]

        obj.data.materials.clear()
        obj.data.materials.append(material(image, lit))
        for poly in obj.data.polygons:
            poly.material_index = 0
        done[name] = image
    return done


def export():
    sc = bpy.data.scenes["Platform"]
    bpy.context.window.scene = sc
    for o in sc.objects:
        o.select_set(o.type == "MESH")
    bpy.ops.export_scene.fbx(filepath=f"{UNITY}/Platform.fbx", use_selection=True, object_types={"MESH"},
                             mesh_smooth_type="FACE", path_mode="STRIP", embed_textures=False)
    import shutil
    for name in ["PlatformDeckLit", "PlatformCanopyLit", "PlatformUndersideLit", "PlatformMap"]:
        shutil.copy(f"{TEXTURES}/{name}.png", f"{UNITY}/{name}.png")
    return "exported"
