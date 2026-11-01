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
RAIL_FOOT = 0.08  # height of the block each post stands on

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


def monitor_texture(w=2048, h=1024, seed=5):
    """The ceiling machines' monitors, light on black (drawn additively): three portrait screens side by side, each
    shown on two machines. Seen from 5 m and more below, where a monitor is about 120 pixels across, so the shapes are
    few and bold: frames, a radar, the deck's plan, graphs and readout bars, mostly half bright so that only a few
    lines reach white. Drawn at twice the size and averaged down, so thin lines stay smooth. Shapes, not text."""
    import numpy as np

    S = 2
    W, H = w * S, h * S
    rnd = np.random.default_rng(seed)
    img = np.zeros((H, W), np.float32)

    def stamp(x0, y0, x1, y1, fn):
        x0, y0, x1, y1 = max(int(x0), 0), max(int(y0), 0), min(int(x1), W), min(int(y1), H)
        if x0 >= x1 or y0 >= y1:
            return
        yy, xx = np.mgrid[y0:y1, x0:x1].astype(np.float32)
        img[y0:y1, x0:x1] = np.maximum(img[y0:y1, x0:x1], fn(xx, yy))

    def rect(x0, y0, x1, y1, v):
        x0, y0, x1, y1 = int(x0), int(y0), int(x1), int(y1)
        img[y0:y1, x0:x1] = np.maximum(img[y0:y1, x0:x1], v)

    def frame(x0, y0, x1, y1, v, t=8, notch=120):
        rect(x0, y0, x1, y0 + t, v)
        rect(x0, y1 - t, x1, y1, v)
        rect(x0, y0, x0 + t, y1, v)
        rect(x1 - t, y0, x1, y1, v)
        # Brighter corner brackets.
        for cx, cy, sx, sy in [(x0, y0, 1, 1), (x1, y0, -1, 1), (x0, y1, 1, -1), (x1, y1, -1, -1)]:
            rect(min(cx, cx + sx * notch), min(cy, cy + sy * 2 * t), max(cx, cx + sx * notch), max(cy, cy + sy * 2 * t), 1)
            rect(min(cx, cx + sx * 2 * t), min(cy, cy + sy * notch), max(cx, cx + sx * 2 * t), max(cy, cy + sy * notch), 1)

    def ring(cx, cy, r, v, t=6.0):
        stamp(cx - r - t, cy - r - t, cx + r + t + 1, cy + r + t + 1,
              lambda x, y: v * np.clip(1 - np.abs(np.hypot(x - cx, y - cy) - r) / t, 0, 1))

    def line(x0, y0, x1, y1, v, t=5.0):
        def fn(x, y):
            px, py = x - x0, y - y0
            dx, dy = x1 - x0, y1 - y0
            f = np.clip((px * dx + py * dy) / max(dx * dx + dy * dy, 1e-6), 0, 1)
            return v * np.clip(1 - np.hypot(px - f * dx, py - f * dy) / t, 0, 1)

        stamp(min(x0, x1) - t, min(y0, y1) - t, max(x0, x1) + t + 1, max(y0, y1) + t + 1, fn)

    def readouts(x0, y0, x1, y1, step=56):
        for y in range(int(y0), int(y1), step):
            x = x0
            while x < x1 - 60:
                n = rnd.integers(40, 160)
                rect(x, y, min(x + n, x1), y + 20, rnd.choice([0.3, 0.45, 0.6]))
                x += n + rnd.integers(24, 50)

    def hexagon(cx, cy, r, v, t=6.0):
        pts = [(cx + r * math.cos(math.radians(60 * i + 30)), cy + r * math.sin(math.radians(60 * i + 30)))
               for i in range(6)]
        for (xa, ya), (xb, yb) in zip(pts, pts[1:] + pts[:1]):
            line(xa, ya, xb, yb, v, t)
        return pts

    def graph(x0, x1, base, amp, v, t=5.0):
        ys = np.convolve(rnd.standard_normal(60), np.ones(6) / 6, "valid")
        ys = ys / np.abs(ys).max()
        pts = list(zip(np.linspace(x0, x1, len(ys)), base - amp * ys))
        for (xa, ya), (xb, yb) in zip(pts, pts[1:]):
            line(xa, ya, xb, yb, v, t)
        rect(x0, base + amp + 10, x1, base + amp + 14, 0.3)

    pw = W // 3
    for i in range(3):
        x0, x1 = i * pw, (i + 1) * pw
        cx = (x0 + x1) / 2
        for x in range(x0 + 60, x1 - 60, 160):
            rect(x, 60, x + 2, H - 60, 0.04)
        for y in range(60, H - 60, 160):
            rect(x0 + 60, y, x1 - 60, y + 2, 0.04)
        frame(x0 + 40, 40, x1 - 40, H - 40, 0.8)
        readouts(x0 + 110, 110, x1 - 110, 230)
        rect(x0 + 90, 260, x1 - 90, 266, 0.45)
        if i == 0:
            # A radar sweeping its contacts, a waveform under it.
            r = pw * 0.32
            cy = H * 0.43
            for f, v in [(1, 0.9), (0.66, 0.4), (0.33, 0.4)]:
                ring(cx, cy, r * f, v, 8 if f == 1 else 5)
            line(cx - r, cy, cx + r, cy, 0.3)
            line(cx, cy - r, cx, cy + r, 0.3)
            a0 = rnd.uniform(0, 2 * math.pi)
            stamp(cx - r, cy - r, cx + r, cy + r, lambda x, y: np.where(
                np.hypot(x - cx, y - cy) < r, 0.4 * np.exp(-np.mod(np.arctan2(y - cy, x - cx) - a0, 2 * math.pi) * 2.5), 0))
            for _ in range(4):
                a, d = rnd.uniform(0, 2 * math.pi), rnd.uniform(0.25, 0.85) * r
                ring(cx + d * math.cos(a), cy + d * math.sin(a), 12, 1, 10)
            graph(x0 + 120, x1 - 120, H * 0.8, 70, 0.7)
            readouts(x0 + 110, H * 0.9, x1 - 110, H - 90)
        elif i == 1:
            # The deck's plan: its rings, the pillars at the corners, and the six machines overhead.
            cy = H * 0.45
            outer = hexagon(cx, cy, pw * 0.36, 0.85, 7)
            hexagon(cx, cy, pw * 0.25, 0.45)
            hexagon(cx, cy, pw * 0.11, 0.7)
            for x, y in outer:
                line(cx, cy, x, y, 0.2, 4)
                ring(x, y, 20, 1, 12)
            for j in range(6):
                a = math.radians(60 * j)
                ring(cx + pw * 0.18 * math.cos(a), cy + pw * 0.18 * math.sin(a), 14, 0.6, 6)
            for j in range(3):
                y = H * 0.76 + j * 70
                rect(x0 + 120, y, x1 - 120, y + 6, 0.35)
                rect(x0 + 120, y + 14, x0 + 120 + (x1 - x0 - 240) * rnd.uniform(0.3, 0.9), y + 34, 0.45)
        else:
            # A bar chart peaking in the middle, two traces under it.
            bx0, bx1, base = x0 + 130, x1 - 130, H * 0.55
            for j, x in enumerate(np.arange(bx0, bx1, 44)):
                hgt = (0.3 + 0.7 * rnd.uniform()) * H * 0.22 * math.exp(-((x - cx) / (0.4 * (bx1 - bx0))) ** 2)
                rect(x, base - hgt, x + 28, base, 0.4)
                rect(x, base - hgt, x + 28, base - hgt + 8, 0.95)
            rect(bx0, base + 10, bx1, base + 16, 0.5)
            graph(x0 + 120, x1 - 120, H * 0.7, 50, 0.65)
            graph(x0 + 120, x1 - 120, H * 0.84, 50, 0.45)
    img = img.reshape(h, S, w, S).mean(axis=(1, 3))
    blue = np.array((0.3, 0.7, 1.0), np.float32)
    # Only the brightest lines lean toward white.
    rgb = img[..., None] * blue + (img[..., None] ** 4) * 0.3
    return save_image("PlatformScreen", np.clip(rgb, 0, 1)[::-1].copy())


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
    monitors = monitor_texture()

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
        has.inputs[1].default_value = 1.26  # tiles whose shade is in the top fifth carry circuits
        nt.links.new(shade.outputs["Result"], has.inputs[0])
        amount = nt.nodes.new("ShaderNodeMath")
        amount.operation = "MULTIPLY"
        nt.links.new(tex.outputs["Color"], amount.inputs[0])
        nt.links.new(has.outputs["Value"], amount.inputs[1])
        p.inputs["Emission Color"].default_value = (*CYAN, 1)
        strength = nt.nodes.new("ShaderNodeMath")
        strength.operation = "MULTIPLY"
        strength.inputs[1].default_value = 0.06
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

    def steel(nt):
        # Pipes and cables: a lighter, smoother metal than the panels they run along, so they show against them.
        return principled(nt, (0.14, 0.15, 0.17), 0.3).outputs["BSDF"]

    def glass_center(nt):
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = plan
        coord = nt.nodes.new("ShaderNodeTexCoord")
        nt.links.new(coord.outputs["UV"], tex.inputs["Vector"])
        e = emission(nt, (1, 1, 1), 4)
        nt.links.new(tex.outputs["Color"], e.inputs["Color"])
        return e.outputs["Emission"]

    def screen(nt):
        # Light without a surface: it lights what is below it and casts no shadow.
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = monitors
        coord = nt.nodes.new("ShaderNodeTexCoord")
        nt.links.new(coord.outputs["UV"], tex.inputs["Vector"])
        e = emission(nt, (1, 1, 1), 3)
        nt.links.new(tex.outputs["Color"], e.inputs["Color"])
        add = nt.nodes.new("ShaderNodeAddShader")
        nt.links.new(e.outputs["Emission"], add.inputs[0])
        nt.links.new(nt.nodes.new("ShaderNodeBsdfTransparent").outputs["BSDF"], add.inputs[1])
        return add.outputs["Shader"]

    def glass_rail(nt):
        p = principled(nt, (0.02, 0.06, 0.08), 0.05)
        p.inputs["Alpha"].default_value = 0.2
        return p.outputs["BSDF"]

    return {
        "obsidian": material("PlatformObsidian", obsidian),
        "gap": material("PlatformGap", gap),
        "titanium": material("PlatformTitanium", titanium),
        "steel": material("PlatformSteel", steel),
        "cyan": material("PlatformCyan", lambda nt: emission(nt, CYAN, 6).outputs["Emission"]),
        "amber": material("PlatformAmber", lambda nt: emission(nt, AMBER, 6).outputs["Emission"]),
        "map": material("PlatformMap", glass_center),
        "ceiling_map": material("PlatformCeilingMap", glass_center),
        "louver": material("PlatformLouver", lambda nt: emission(nt, (0.15, 0.45, 1.0), 2).outputs["Emission"]),
        "screen": material("PlatformScreen", screen),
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
            b.box(base, base + up * RAIL_FOOT, along, 0.1, n, 0.14, mat)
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
        b.strips.append((hp(R_SLOPE, k, 0, 0), hp(R_SLOPE, k, 1, 0), up, 0.05, C, 0.25))
        r = (R_A + R_CH) / 2
        b.strips.append((hp(r, k, 0, 0), hp(r, k, 1, 0), up, 0.04, C, 0.15))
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
        # A small light on each rail post's foot, facing in.
        for base, _ in posts:
            p = base - side_normal(k) * 0.072 + up * RAIL_FOOT / 2
            b.strip(p - along * 0.03, p + along * 0.03, -side_normal(k), 0.015, C, 0.04)
    canopy_glow(b, C)
    b.make("PlatformGlow", [mats["cyan"], mats["amber"]], collection)
    return b


def screens(mats, collection):
    """A monitor on each ceiling machine's bottom, facing down. Its picture's top is the outer edge, which is the far
    one from under the roof; each of the texture's three screens shows on two machines."""
    b = Builder()
    for k in range(6):
        _, bottom, _ = machine(k)
        flat = inset_quad(bottom, 0.06)
        b.group += 1
        u0, u1 = (k % 3) / 3, (k % 3 + 1) / 3
        # Along the side the quad runs to the viewer's left (seen from the centre, looking out), so u runs back.
        b.face([p + Vector((0, 0, -0.004)) for p in flat], 0, Vector((0, 0, -1)), [(u1, 1), (u0, 1), (u0, 0), (u1, 0)])
    return b.make("PlatformScreens", [mats["screen"]], collection)


def inset_quad(q, d):
    """A planar quad shrunk by d toward its centre along both of its directions."""
    u = (q[1] - q[0]).normalized()
    v = (q[3] - q[0]).normalized()
    return [q[0] + u * d + v * d, q[1] - u * d + v * d, q[2] - u * d - v * d, q[3] + u * d - v * d]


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
    b.make("PlatformUnderside", [mats["gap"], mats["titanium"]], collection)
    g.make("PlatformCoreGlow", [mats["cyan"]], collection)
    return g


def pillar_section(k, z, w, d):
    """A pillar's chevron cross-section at height z: the corner's tip, along each side, and in toward the centre."""
    tip = corner(k) * PILLAR_OUT
    e1 = (corner(k + 1) - corner(k)).normalized()
    e2 = (corner(k - 1) - corner(k)).normalized()
    a, f = tip + e1 * w, tip + e2 * w
    pts = [tip, a, a - side_normal(k) * d, tip - corner(k) * d * 1.9, f - side_normal(k - 1) * d, f]
    return [Vector((p.x, p.y, z)) for p in pts]


# Pillar detail: the shaft between PILLAR[1] and PILLAR[2] carries armour plates in height bands; a base block and a
# collar below the bracket. Faces of the chevron by vertex index: two sides that face along the rails, two inner faces.
PILLAR_FACES = [(1, 2, False), (2, 3, True), (3, 4, True), (4, 5, False)]
PILLAR_BANDS = [(1.0, 2.35), (2.45, 3.8), (3.9, 5.0)]
PILLAR_BASE = (0.6, 1.3, 0.85)     # top, width, depth
PILLAR_COLLAR = (5.1, 5.3, 0.85, 0.52)  # bottom, top, width, depth


def pillar_faces(k, lo, hi):
    """The detailed faces of a pillar between sections lo and hi: (point on the face at fraction t along it and f up
    it, outward normal, whether it faces the deck)."""
    axis = corner(k) * (PILLAR_OUT - 0.6)
    out = []
    for i, j, inner in PILLAR_FACES:
        n = (lo[j] - lo[i]).cross(hi[i] - lo[i]).normalized()
        mid = (lo[i] + lo[j]) / 2
        if n.dot(Vector((mid.x - axis.x, mid.y - axis.y, 0))) < 0:
            n = -n

        def at(t, f, i=i, j=j):
            return lo[i].lerp(lo[j], t).lerp(hi[i].lerp(hi[j], t), f)

        out.append((at, n, inner))
    return out


def shaft(k):
    return pillar_section(k, *PILLAR[1]), pillar_section(k, *PILLAR[2])


def pillar_detail(b, k, O, T):
    lo, hi = shaft(k)
    span = hi[0].z - lo[0].z
    for at, n, inner in pillar_faces(k, lo, hi):
        # Inner faces are split down the middle for the light channel.
        columns = [(0.06, 0.44), (0.56, 0.94)] if inner else [(0.12, 0.88)]
        for z0, z1 in PILLAR_BANDS:
            f0, f1 = (z0 - lo[0].z) / span, (z1 - lo[0].z) / span
            for t0, t1 in columns:
                quad = [at(t0, f0), at(t1, f0), at(t1, f1), at(t0, f1)]
                b.plate([q + n * 0.04 for q in quad], n, 0.04, O, 0.008)
    top, w, d = PILLAR_BASE
    b.slab(pillar_section(k, top, w, d), PLINTH_Z, top, T, 0.025)
    z0, z1, w, d = PILLAR_COLLAR
    b.slab(pillar_section(k, z1, w, d), z0, z1, T, 0.015)


def pillar_glow(b, k, C, A):
    lo, hi = shaft(k)
    span = hi[0].z - lo[0].z
    for at, n, inner in pillar_faces(k, lo, hi):
        if inner:
            f0, f1 = (PILLAR_BANDS[0][0] - lo[0].z) / span, (PILLAR_BANDS[-1][1] - lo[0].z) / span
            b.strip(at(0.5, f0) + n * 0.006, at(0.5, f1) + n * 0.006, n, 0.035, C, 0.06)
    z0, z1, w, d = PILLAR_COLLAR
    band(b, k, z0, z1, w, d, 0.1, 0.9, 0.04, C)
    top, w, d = PILLAR_BASE
    band(b, k, PLINTH_Z, top, w, d, 0.3, 0.7, 0.03, A)


def band(b, k, z0, z1, w, d, t0, t1, width, mat):
    """A light across the inner faces of a pillar block (section w, d from z0 to z1), halfway up it."""
    top = pillar_section(k, z1, w, d)
    low = [Vector((p.x, p.y, z0)) for p in top]
    for at, n, inner in pillar_faces(k, low, top):
        if inner:
            b.strip(at(t0, 0.5) + n * 0.004, at(t1, 0.5) + n * 0.004, n, width, mat, 0.05)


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
        pillar_detail(b, k, O, T)
    # The eave: down its outer face, in along its bottom, up its inner face, then up the roof's underside.
    b.loft([(EAVE_OUT, EAVE_TOP), (EAVE_OUT, EAVE_LOW), (EAVE_IN, EAVE_LOW), (EAVE_IN, EAVE_HIGH)], T)
    b.loft([(EAVE_IN, EAVE_HIGH), (R_CEILING, CEILING_Z)], O)
    # Vent plates along the eave's inner face, above its light.
    for k in range(6):
        for i in range(6):
            t0, t1 = 0.04 + i * 0.16, 0.04 + i * 0.16 + 0.12
            quad = [hp(EAVE_IN, k, t, z) - side_normal(k) * 0.03 for t, z in
                    [(t0, EAVE_LOW + 0.15), (t1, EAVE_LOW + 0.15), (t1, EAVE_HIGH - 0.04), (t0, EAVE_HIGH - 0.04)]]
            b.plate(quad, -side_normal(k), 0.03, O, 0.005)
    # The rails are here rather than with the floor: the floor's material marks where reflections may draw.
    rails(b, T)
    return b.make("PlatformCanopy", [mats["obsidian"], mats["titanium"]], collection)


def canopy_glow(b, C, A=1):
    up = Vector((0, 0, 1))
    for k in range(6):
        pillar_glow(b, k, C, 1)
        # Along the eave's inner face, just above its bottom edge.
        r = EAVE_IN - 0.003
        b.strip(hp(r, k, 0, EAVE_LOW + 0.08), hp(r, k, 1, EAVE_LOW + 0.08), -side_normal(k), 0.03, C)
    ceiling_glow(b, C, A)

# The ceiling, after the user's ceiling reference (art/hub/reference/ceiling): ribs down the ridges with lit edges,
# louvred light panels and hanging machinery with small screens on the slopes, cables sagging between them, and a
# holo-map recessed over the centre, where the beam starts.
R_HOLO = 2.9      # the recessed map's circumradius
HOLO_Z = 7.65     # its height, up a well above the ceiling
RIB_W, RIB_D = 0.24, 0.2
R_MID = (EAVE_IN + R_CEILING) / 2   # where the slopes' two rows meet


def slope_normal(k):
    """Down and in, off side k's slope."""
    n = -side_normal(k) * (CEILING_Z - EAVE_HIGH) - Vector((0, 0, EAVE_IN - R_CEILING))
    return n.normalized()


def slope_quad(k, ra, rb, ta, tb, gap=0.03):
    """A panel's outline on side k's slope, from ring ra to rb and ta to tb along the side, inset by gap."""
    quad = [hp(ra, k, ta), hp(ra, k, tb), hp(rb, k, tb), hp(rb, k, ta)]
    # Inset flat for even gaps, then lifted back onto the slope by the ring each point lies on.
    flat = inset(quad, gap)
    ring = [q.dot(side_normal(k)) / math.cos(math.radians(30)) for q in flat]
    return [Vector((q.x, q.y, slope_z(r))) for q, r in zip(flat, ring)]


def machine(k):
    """The box hanging in the middle of side k's inner row: its outline on the slope and its bottom face."""
    n = slope_normal(k)
    top = slope_quad(k, R_MID - 0.25, R_CEILING + 0.35, 0.36, 0.64)
    c = centroid(top)
    bottom = [c + (p - c) * 0.75 + Vector((0, 0, -0.42)) for p in top]
    return top, bottom, n


def rib(k):
    """The beam down ridge k (corner k's line): its centre line's ends, across, and down."""
    c = corner(k)
    a = c * EAVE_IN + Vector((0, 0, EAVE_HIGH - RIB_D / 2))
    z = c * R_CEILING + Vector((0, 0, CEILING_Z - RIB_D / 2))
    along = (z - a).normalized()
    across = along.cross(Vector((0, 0, 1))).normalized()
    down = across.cross(along)
    if down.z > 0:
        down = -down
    return a, z, across, down


def ceiling(mats, collection):
    b = Builder()
    O, T, L, P = 0, 1, 2, 3
    for k in range(6):
        n = slope_normal(k)
        # Outer row: armour plates either side of a louvred light panel.
        for ta, tb in [(0, 1 / 3), (2 / 3, 1)]:
            quad = slope_quad(k, EAVE_IN, R_MID, ta, tb)
            b.plate([q + n * 0.06 for q in quad], n, 0.06, O, 0.01)
        louver(b, slope_quad(k, EAVE_IN - 0.2, R_MID + 0.15, 1 / 3 + 0.02, 2 / 3 - 0.02), n, T, L)
        # Inner row: plates either side of the hanging machine.
        for ta, tb in [(0, 0.34), (0.66, 1)]:
            quad = slope_quad(k, R_MID, R_CEILING, ta, tb)
            b.plate([q + n * 0.06 for q in quad], n, 0.06, O, 0.01)
        top, bottom, _ = machine(k)
        b.frustum(top, bottom, T)
        fins(b, top, bottom, T)
        # Cables sagging from the machine's row to the eave's, two across the louvre where its light outlines them,
        # each end in a junction box.
        along = (corner(k + 1) - corner(k)).normalized()
        for a, z, sag, r in cables(k):
            cable(b, a, z, sag, r, P)
            for e in (a, z):
                b.box(e - along * 0.07, e + along * 0.07, n, 0.1, n.cross(along), 0.12, P)
        # A pair of pipes along the side between the louvre and the machine, clamped to the slope.
        for r in PIPE_RINGS:
            a, z = hp(r, k, 0.06, slope_z(r)) + n * BELOW, hp(r, k, 0.94, slope_z(r)) + n * BELOW
            pipe(b, a, z, n, P)
        a, z, across, down = rib(k)
        b.box(a, z, across, RIB_W, down, RIB_D, T)
        # Conduits along both sides of the rib.
        for side in (-1, 1):
            off = across * side * (RIB_W / 2 + 0.06) + down * 0.02
            pipe(b, a + off + (z - a).normalized() * 0.3, z + off - (z - a).normalized() * 0.3, down, P)
    # The centre: a flat ring, then a well up to the map.
    b.loft([(R_CEILING, CEILING_Z), (R_HOLO, CEILING_Z)], T)
    b.loft([(R_HOLO, CEILING_Z), (R_HOLO, HOLO_Z)], O)
    return b.make("PlatformCeiling", [mats["obsidian"], mats["titanium"], mats["louver"], mats["steel"]], collection)


def louver(b, quad, n, T, L):
    """Light shining through slats: a glowing back plate under the slope, slats across it and a frame round it."""
    b.group += 1
    b.face([q + n * 0.005 for q in quad], L, n)
    for i in range(4):
        p, q = quad[i], quad[(i + 1) % 4]
        across = n.cross(q - p).normalized()
        if across.dot(centroid(quad) - p) < 0:
            across = -across
        b.box(p + n * 0.07 + across * 0.05, q + n * 0.07 + across * 0.05, n, 0.14, across, 0.1, T)
    slats = 11
    for i in range(slats):
        f = 0.08 + 0.84 * (i + 0.5) / slats
        p, q = quad[0].lerp(quad[3], f), quad[1].lerp(quad[2], f)
        along = (q - p).normalized()
        b.box(p + along * 0.08 + n * 0.06, q - along * 0.08 + n * 0.06, n, 0.1, n.cross(along), 0.035, T)


PIPE_RINGS = (5.64, 5.77)
PIPE_R = 0.035
BELOW = 0.11   # how far under the slope pipes and cable ends run: clear of the 6 cm plates


def cables(k):
    """Side k's cables: their ends just under the slope, their sag and radius."""
    n = slope_normal(k)
    out = []
    for t0, t1, sag, r in [(0.3, 0.68, 0.6, 0.026), (0.26, 0.7, 0.75, 0.02), (0.74, 0.76, 0.5, 0.026)]:
        ra, rb = R_CEILING + 0.6, EAVE_IN - 0.5
        out.append((hp(ra, k, t0, slope_z(ra)) + n * BELOW, hp(rb, k, t1, slope_z(rb)) + n * BELOW, sag, r))
    return out


def pipe(b, a, z, off, mat, every=1.1):
    """A straight pipe from a to z with square clamps along it; `off` points away from what it is clamped to."""
    cable(b, a, z, 0, PIPE_R, mat, segs=1, sides=8)
    along = (z - a).normalized()
    side = along.cross(off).normalized()
    n = max(int((z - a).length / every), 1)
    for i in range(n + 1):
        p = a.lerp(z, (i + 0.5) / (n + 1))
        b.box(p - along * 0.03, p + along * 0.03, side, 0.1, off, 0.1, mat)


def fins(b, top, bottom, mat):
    """Cooling fins round a machine's sides: thin bars standing out from each side face."""
    c = centroid(top + bottom)
    for i in range(4):
        j = (i + 1) % 4
        fn = newell([top[i], top[j], bottom[j], bottom[i]]).normalized()
        if fn.dot(centroid([top[i], top[j], bottom[j], bottom[i]]) - c) < 0:
            fn = -fn
        for g in (0.2, 0.34, 0.48, 0.62):
            p, q = top[i].lerp(bottom[i], g), top[j].lerp(bottom[j], g)
            p, q = p.lerp(q, 0.08), q.lerp(p, 0.08)
            b.box(p + fn * 0.02, q + fn * 0.02, fn, 0.04, (q - p).cross(fn), 0.025, mat)


def cable(b, a, z, sag, radius, mat, segs=14, sides=6):
    """A tube hanging from a to z, sagging by sag in the middle."""
    b.group += 1
    up = Vector((0, 0, 1))
    pts = [a.lerp(z, i / segs) - up * sag * 4 * (i / segs) * (1 - i / segs) for i in range(segs + 1)]
    rings = []
    for i, p in enumerate(pts):
        t = (pts[min(i + 1, segs)] - pts[max(i - 1, 0)]).normalized()
        u = t.cross(up).normalized()
        v = u.cross(t)
        rings.append([p + (u * math.cos(2 * math.pi * j / sides) + v * math.sin(2 * math.pi * j / sides)) * radius
                      for j in range(sides)])
    for i in range(segs):
        for j in range(sides):
            quad = [rings[i][j], rings[i + 1][j], rings[i + 1][(j + 1) % sides], rings[i][(j + 1) % sides]]
            b.face(quad, mat, centroid(quad) - pts[i].lerp(pts[i + 1], 0.5))


def ceiling_glow(b, C, A):
    up = Vector((0, 0, 1))
    for k in range(6):
        # Down both lower edges of each rib.
        a, z, across, down = rib(k)
        for side in (-1, 1):
            off = down * (RIB_D / 2 + 0.003) + across * side * (RIB_W / 2 - 0.025)
            b.strip(a + off, z + off, down, 0.022, C, 0.06)
        # A lit band round the machine's sides near its bottom, and an amber status light.
        top, bottom, n = machine(k)
        for i in range(4):
            p, q = top[i].lerp(bottom[i], 0.82), top[(i + 1) % 4].lerp(bottom[(i + 1) % 4], 0.82)
            out = (p + q) / 2 - centroid(top + bottom)
            out.z = 0
            fn = newell([top[i], top[(i + 1) % 4], bottom[(i + 1) % 4], bottom[i]]).normalized()
            if fn.dot(out) < 0:
                fn = -fn
            b.strip(p + fn * 0.004, q + fn * 0.004, fn, 0.02, C, 0.04)
        # Along the louvre's inner edge, toward the centre.
        quad = slope_quad(k, EAVE_IN - 0.2, R_MID + 0.15, 1 / 3 + 0.02, 2 / 3 - 0.02)
        n = slope_normal(k)
        b.strip(quad[2] + n * 0.143, quad[3] + n * 0.143, n, 0.02, C, 0.05)
        # A light on each cable's junction boxes.
        along = (corner(k + 1) - corner(k)).normalized()
        for a, z, _, _ in cables(k):
            for e in (a, z):
                b.strip(e + n * 0.052 - along * 0.035, e + n * 0.052 + along * 0.035, n, 0.018, A if e is z else C, 0.03)
    # The map's frame: round the well's mouth, and a thin line up at the map.
    for k in range(6):
        b.strip(hp(R_HOLO + 0.07, k, 0, CEILING_Z - 0.004), hp(R_HOLO + 0.07, k, 1, CEILING_Z - 0.004), -up, 0.06, C,
                0.12)
        b.strip(hp(R_HOLO - 0.004, k, 0, HOLO_Z - 0.03), hp(R_HOLO - 0.004, k, 1, HOLO_Z - 0.03), -side_normal(k), 0.02,
                C, 0.04)
        b.strip(hp(R_CEILING - 0.12, k, 0, CEILING_Z - 0.004), hp(R_CEILING - 0.12, k, 1, CEILING_Z - 0.004), -up, 0.015,
                C, 0.04)


def ceiling_map(mats, collection):
    """The map recessed in the ceiling: the floor's map, its own material so it doesn't mark the floor's stencil."""
    b = Builder()
    b.face([hp(R_HOLO, k, 0, HOLO_Z) for k in range(6)], 0, Vector((0, 0, -1)))
    obj = b.make("PlatformCeilingMap", [mats["ceiling_map"]], collection)
    uv = obj.data.uv_layers.new(name="UVMap")
    for loop in obj.data.loops:
        v = obj.data.vertices[loop.vertex_index].co
        uv.data[loop.index].uv = (v.x / (2 * R_HOLO) + 0.5, v.y / (2 * R_HOLO) + 0.5)
    return obj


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
    # The strips, for bake_glow.
    global STRIPS
    sc = scene()
    coll = sc.collection
    for o in list(coll.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    mats = materials()
    deck(mats, coll)
    g = glow(mats, coll)
    center(mats, coll)
    rail_glass(mats, coll)
    ceiling(mats, coll)
    ceiling_map(mats, coll)
    screens(mats, coll)
    STRIPS = g.strips + underside(mats, coll).strips
    canopy(mats, coll)
    return {o.name: len(o.data.polygons) for o in coll.objects}


# --- bake and export ----------------------------------------------------------------------------------------------

# What gets a baked texture, at what size. The glow strips, the centre's map and the rail glass are drawn unlit in
# Unity from their own colours and texture, so they need none.
BAKED = [("PlatformDeck", "PlatformDeckLit", 4096), ("PlatformCanopy", "PlatformCanopyLit", 2048),
         ("PlatformCeiling", "PlatformCeilingLit", 2048), ("PlatformUnderside", "PlatformUndersideLit", 1024)]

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


def bake_glow(obj, hdr):
    """Adds the strips' glow to obj's baked image: bakes where each texel is (an emission encoding its position, as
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
    saved = list(obj.data.materials)
    for i in range(len(saved)):
        obj.data.materials[i] = m
    samples = sc.cycles.samples
    sc.cycles.samples = 1
    bpy.ops.object.bake(type="EMIT")
    sc.cycles.samples = samples
    for i, s in enumerate(saved):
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


def bake(samples=384):
    """Diffuse light (sky, strips, map), emission and the strips' glow into each baked object's texture, then each of those objects
    is left with a single material showing it, so Unity draws it in one call. Rebuild before baking again."""
    import numpy as np

    sc = bpy.data.scenes["Platform"]
    bpy.context.window.scene = sc
    sc.cycles.samples = samples
    sc.cycles.bake_type = "COMBINED"
    bk = sc.render.bake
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
        hdr = bpy.data.images.get(image + "HDR")
        if hdr is None or tuple(hdr.size) != (size, size):
            if hdr:
                bpy.data.images.remove(hdr)
            hdr = bpy.data.images.new(image + "HDR", size, size, float_buffer=True)
        for slot in obj.material_slots:
            nt = slot.material.node_tree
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
            raise RuntimeError(f"{name}: the bake came out black (out of GPU memory?)")
        bake_glow(obj, hdr)
        img = to_png(hdr, image)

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
    for name in ["PlatformDeckLit", "PlatformCanopyLit", "PlatformCeilingLit", "PlatformUndersideLit", "PlatformMap",
                 "PlatformScreen"]:
        shutil.copy(f"{TEXTURES}/{name}.png", f"{UNITY}/{name}.png")
    return "exported"
