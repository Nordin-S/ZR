"""The Hub's space (P8, 2026-11-03, the user's call over the sunset city), procedural, so it is ours to change:

- `space`: the sky, an 8K equirectangular panorama rendered by Cycles. Stars, denser along a Milky Way band, nebulae
  in blue and amber, a sun.
- `planet`: the same with the planet painted in, below and ahead, its night side a lattice of cyan light (the Grid seen
  from orbit) and its sunrise limb thin and amber. Since the user's call for a 3D planet that turns (2026-11-03) the
  headset draws the planet itself, from `planet-maps`; this stays for comparing.
- `planet-maps`: the planet's surface for zr/Planet, as two equirectangular maps rendered from its centre: its lights
  (<out>Lights.png) and its land and clouds (<out>Surface.png: R land, G clouds).
- `wormhole`: a tiling texture for zr/Wormhole (numpy, no render): R swirling cloud, G its colour (blue to amber),
  B specks of light falling in.

    blender -b --python art/hub/sky.py -- <space|planet|planet-maps|wormhole> <out.png> [width] [samples]

Directions here are as Blender's environment lookup takes them, which the panorama camera matches: platform.py turns
the lookup by SKY_TURN, as Unity's zr/SkyGrade does by its rotation, which puts -X straight ahead of the deck, +Y to
its right and +Z up.
"""

import math
import sys

import bpy
from mathutils import Vector

SUN = Vector((-0.88, 0.47, 0.06)).normalized()   # ahead and to the right, just over the planet's limb
PLANET_R = 1000.0
PLANET_DIR = Vector((-0.5, 0, -0.866))          # 60 degrees below ahead
PLANET_SIZE = 50                               # its angular radius in degrees: the limb ahead at 10 degrees down
CYAN = (0.25, 0.85, 1.0)
AMBER = (1.0, 0.45, 0.08)


class Nodes:
    """Terse node building: sockets or plain numbers in, the node's first output out."""

    def __init__(self, nt):
        self.nt = nt

    def new(self, kind, **props):
        n = self.nt.nodes.new(kind)
        for k, v in props.items():
            setattr(n, k, v)
        return n

    def link(self, a, b):
        self.nt.links.new(a, b)

    def put(self, socket, value):
        if isinstance(value, bpy.types.NodeSocket):
            self.link(value, socket)
        else:
            socket.default_value = value

    def math(self, op, a, b=0.0, clamp=False):
        n = self.new("ShaderNodeMath", operation=op, use_clamp=clamp)
        self.put(n.inputs[0], a)
        self.put(n.inputs[1], b)
        return n.outputs[0]

    def vmath(self, op, a, b=(0, 0, 0)):
        n = self.new("ShaderNodeVectorMath", operation=op)
        self.put(n.inputs[0], a)
        self.put(n.inputs[1], b)
        return n.outputs["Value" if op in ("DOT_PRODUCT", "LENGTH") else "Vector"]

    def mix(self, a, b, f, blend="MIX"):
        n = self.new("ShaderNodeMix", data_type="RGBA", blend_type=blend)
        self.put(n.inputs["Factor"], f)
        # The colour variants of A and B, not the float ones the names find first.
        for name, v in (("A", a), ("B", b)):
            sock = next(s for s in n.inputs if s.name == name and s.type == "RGBA")
            self.put(sock, v if isinstance(v, bpy.types.NodeSocket) else (*v, 1))
        return next(s for s in n.outputs if s.name == "Result" and s.type == "RGBA")

    def ramp(self, fac, stops):
        n = self.new("ShaderNodeValToRGB")
        self.put(n.inputs["Fac"], fac)
        els = n.color_ramp.elements
        while len(els) < len(stops):
            els.new(0.5)
        for e, (pos, col) in zip(els, stops):
            e.position = pos
            e.color = (*col, 1)
        return n.outputs["Color"]

    def noise(self, vec, scale, detail=6, rough=0.6, dims="3D"):
        n = self.new("ShaderNodeTexNoise", noise_dimensions=dims)
        self.put(n.inputs["Vector"], vec)
        n.inputs["Scale"].default_value = scale
        n.inputs["Detail"].default_value = detail
        n.inputs["Roughness"].default_value = rough
        return n.outputs["Fac"]

    def smooth(self, x, lo, hi):
        """0 below lo, 1 above hi."""
        n = self.new("ShaderNodeMapRange", interpolation_type="SMOOTHSTEP")
        self.put(n.inputs["Value"], x)
        n.inputs["From Min"].default_value = lo
        n.inputs["From Max"].default_value = hi
        return n.outputs["Result"]


MILKY_AXIS = Vector((0.35, -0.55, 0.76)).normalized()   # the Milky Way's great circle: behind and over the deck


def star_map(width, seed=7):
    """Stars scattered on the sphere and drawn into an equirectangular image, three times as dense in the Milky Way.
    Drawn rather than made by a cell noise in the shader: the sphere slicing a 3D cell grid leaves rings of missing
    stars wherever it runs along the grid. A star is a small round spot, widened along a row toward the poles as the
    projection widens there, so it stays round on the sky; most are faint, a few bright, white to blue or amber."""
    import numpy as np

    rng = np.random.default_rng(seed)
    h = width // 2
    n = width * 14
    d = rng.normal(size=(n * 2, 3))
    d /= np.linalg.norm(d, axis=1)[:, None]
    band = np.exp(-((d @ np.array(MILKY_AXIS)) / 0.16) ** 2)
    d = d[rng.random(len(d)) < (1 + 2 * band) / 3][:n]
    n = len(d)
    level = np.minimum(rng.pareto(1.6, n) * 0.05, 12.0)
    tint = rng.random(n)
    colour = np.where(tint[:, None] < 0.6, np.array([0.7, 0.82, 1.0]) + (tint[:, None] / 0.6) * 0.3,
                      np.array([1.0, 1.0, 1.0]) - ((tint[:, None] - 0.6) / 0.4) * np.array([0, 0.25, 0.5]))
    # Blender's lookup: u = 0.5 - atan2(y, x) / 2 pi, v from the bottom by elevation.
    u = (0.5 - np.arctan2(d[:, 1], d[:, 0]) / (2 * np.pi)) * width
    lat = np.arcsin(np.clip(d[:, 2], -1, 1))
    v = (0.5 - lat / np.pi) * h
    px = 180 / h   # degrees per pixel
    sigma = np.clip((0.03 + 0.03 * np.sqrt(level)) / px, 0.5, None)   # brighter ones a little larger
    stretch = 1 / np.maximum(np.cos(lat), 0.02)
    img = np.zeros((h, width, 3), np.float32)
    reach = 3
    for dy in range(-reach, reach + 1):
        y = np.floor(v).astype(int) + dy
        ok_y = (y >= 0) & (y < h)
        wide = np.minimum(np.ceil(reach * stretch).astype(int), width // 4)
        for dx in range(-wide.max(), wide.max() + 1):
            sel = ok_y & (np.abs(dx) <= wide)
            if not sel.any():
                continue
            x = np.floor(u[sel]).astype(int) + dx
            fy = (y[sel] + 0.5 - v[sel]) / sigma[sel]
            fx = (x + 0.5 - u[sel]) / (sigma[sel] * stretch[sel])
            w = np.exp(-0.5 * (fx * fx + fy * fy)) * level[sel]
            np.add.at(img, (y[sel], x % width), colour[sel] * w[:, None])
    image = bpy.data.images.new("Stars", width, h, alpha=False, float_buffer=True)
    rgba = np.concatenate([img[::-1], np.ones((h, width, 1), np.float32)], axis=2)
    image.pixels.foreach_set(rgba.ravel())
    image.pack()
    return image


def _scaled(g, colour, s):
    n = g.new("ShaderNodeVectorMath", operation="SCALE")
    g.put(n.inputs[0], colour)
    g.put(n.inputs["Scale"], s)
    return n.outputs["Vector"]


def world(sc, variant, width):
    w = bpy.data.worlds.new("Space")
    sc.world = w
    w.use_nodes = True
    nt = w.node_tree
    g = Nodes(nt)
    bg = nt.nodes["Background"]
    d = g.vmath("NORMALIZE", g.new("ShaderNodeTexCoord").outputs["Generated"])
    # The Milky Way: a great circle tilted across the sky, behind and over the deck, away from the planet.
    h = g.vmath("DOT_PRODUCT", d, tuple(MILKY_AXIS))
    band = g.math("EXPONENT", g.math("MULTIPLY", -1, g.math("POWER", g.math("DIVIDE", h, 0.16), 2)))
    band = g.math("MULTIPLY", band, g.smooth(g.noise(d, 2.5, 8, 0.55), 0.35, 0.65))
    env = g.new("ShaderNodeTexEnvironment", interpolation="Linear")
    env.image = star_map(width)
    light = env.outputs["Color"]
    # The band's own glow, broken by dust lanes, and a faint nebula: deep blue to violet with a cyan edge.
    dust = g.smooth(g.noise(d, 7, 10, 0.6), 0.45, 0.62)
    glow = g.math("MULTIPLY", g.math("MULTIPLY", band, dust), 0.14)
    light = g.vmath("ADD", light, _scaled(g, (0.6, 0.72, 1.0), glow))
    cloud = g.noise(g.vmath("ADD", d, (3.1, 1.7, 0.4)), 1.4, 9, 0.62)
    shade = g.ramp(cloud, [(0.42, (0, 0, 0)), (0.55, (0.03, 0.04, 0.14)), (0.66, (0.10, 0.04, 0.18)),
                           (0.76, (0.05, 0.22, 0.32))])
    # In a few patches only, so most of the sky stays black.
    patches = g.smooth(g.noise(g.vmath("ADD", d, (-2.3, 0.6, 5.1)), 0.9, 3, 0.5), 0.5, 0.66)
    amount = g.math("MULTIPLY", patches, 0.9 if variant == "space" else 0.45)
    light = g.vmath("ADD", light, _scaled(g, shade, amount))
    # And warmer clouds in other patches, amber to rose round blue cores, like the wormhole's: the grey sky read as
    # dull (2026-11-03, the user).
    warm = g.noise(g.vmath("ADD", d, (7.7, -4.2, 1.3)), 1.8, 10, 0.6)
    tint = g.ramp(warm, [(0.45, (0, 0, 0)), (0.55, (0.10, 0.03, 0.02)), (0.64, (0.22, 0.08, 0.05)),
                          (0.72, (0.10, 0.12, 0.25)), (0.8, (0.3, 0.2, 0.32))])
    where = g.smooth(g.noise(g.vmath("ADD", d, (1.9, 6.4, -3.3)), 0.8, 3, 0.5), 0.5, 0.64)
    light = g.vmath("ADD", light, _scaled(g, tint, g.math("MULTIPLY", where, 0.8)))
    # The sun: a hot white point, an amber glow round it in the sky (the sky's own, not halo geometry).
    s = g.math("MAXIMUM", g.vmath("DOT_PRODUCT", d, tuple(SUN)), 0)
    disc = g.smooth(s, math.cos(math.radians(0.35)), math.cos(math.radians(0.25)))
    near = g.math("POWER", s, 900)
    wide = g.math("POWER", s, 40)
    light = g.vmath("ADD", light, _scaled(g, (1.0, 0.96, 0.9), g.math("MULTIPLY", disc, 40)))
    light = g.vmath("ADD", light, _scaled(g, (1.0, 0.7, 0.4), g.math("MULTIPLY", near, 1.2)))
    light = g.vmath("ADD", light, _scaled(g, AMBER, g.math("MULTIPLY", wide, 0.12)))
    g.link(light, bg.inputs["Color"])


def lattice(g, pos):
    """The planet's lights at its surface point `pos` (unit vector): the colour of its cyan lattice and amber sparks,
    day or night. Cell edges at two scales, only where there is land, densest in its cores; and its land."""
    land = g.noise(pos, 3, 8, 0.6)
    lit = g.smooth(land, 0.5, 0.62)
    edges = None
    # A regular lattice (cells of a cube grid: straight lines) and a looser network finer than it.
    for scale, width, weight, jitter in ((36, 0.02, 1.0, 0.0), (150, 0.04, 0.55, 0.35)):
        v = g.new("ShaderNodeTexVoronoi", feature="DISTANCE_TO_EDGE", voronoi_dimensions="3D")
        g.put(v.inputs["Vector"], pos)
        v.inputs["Scale"].default_value = scale
        v.inputs["Randomness"].default_value = jitter
        e = g.math("MULTIPLY", g.math("SUBTRACT", 1, g.smooth(v.outputs["Distance"], 0, width)), weight)
        edges = e if edges is None else g.math("MAXIMUM", edges, e)
    nodes_v = g.new("ShaderNodeTexVoronoi", feature="F1", voronoi_dimensions="3D")
    g.put(nodes_v.inputs["Vector"], pos)
    nodes_v.inputs["Scale"].default_value = 140
    spark = g.math("SUBTRACT", 1, g.smooth(nodes_v.outputs["Distance"], 0, 0.12))
    lights = g.math("MULTIPLY", edges, lit)
    sparks = g.math("MULTIPLY", spark, g.smooth(land, 0.58, 0.7))
    return lights, sparks, land


def planet(sc):
    """A dark sphere below and ahead: night lights on the side away from the sun, a thin lit crescent and a glowing
    rim of atmosphere on the sun's side."""
    dist = PLANET_R / math.sin(math.radians(PLANET_SIZE))
    centre = PLANET_DIR.normalized() * dist
    bpy.ops.mesh.primitive_uv_sphere_add(segments=256, ring_count=128, radius=PLANET_R, location=centre)
    body = bpy.context.object
    bpy.ops.object.shade_smooth()
    m = bpy.data.materials.new("Planet")
    m.use_nodes = True
    nt = m.node_tree
    g = Nodes(nt)
    out = nt.nodes["Material Output"]
    p = nt.nodes["Principled BSDF"]
    p.inputs["Base Color"].default_value = (0.03, 0.035, 0.05, 1)
    p.inputs["Roughness"].default_value = 0.7
    # Where the surface faces away from the sun: the lights show only there.
    n = g.new("ShaderNodeNewGeometry").outputs["Normal"]
    night = g.smooth(g.math("MULTIPLY", g.vmath("DOT_PRODUCT", n, tuple(SUN)), -1), -0.05, 0.25)
    pos = g.vmath("NORMALIZE", g.new("ShaderNodeTexCoord").outputs["Object"])
    lights, sparks, _ = lattice(g, pos)
    lights = g.math("MULTIPLY", lights, night)
    sparks = g.math("MULTIPLY", sparks, night)
    e = g.new("ShaderNodeEmission")
    colour = g.vmath("ADD", _scaled(g, CYAN, g.math("MULTIPLY", lights, 0.9)), _scaled(g, AMBER, g.math("MULTIPLY", sparks, 1.5)))
    g.link(colour, e.inputs["Color"])
    e.inputs["Strength"].default_value = 1
    add = g.new("ShaderNodeAddShader")
    g.link(p.outputs["BSDF"], add.inputs[0])
    g.link(e.outputs["Emission"], add.inputs[1])
    g.link(add.outputs[0], out.inputs["Surface"])
    body.data.materials.append(m)

    # The atmosphere: a shell a little larger, glowing toward its rim, cyan, amber where the sun comes through.
    bpy.ops.mesh.primitive_uv_sphere_add(segments=256, ring_count=128, radius=PLANET_R * 1.015, location=centre)
    shell = bpy.context.object
    bpy.ops.object.shade_smooth()
    a = bpy.data.materials.new("Atmosphere")
    a.use_nodes = True
    nt = a.node_tree
    g = Nodes(nt)
    nt.nodes.remove(nt.nodes["Principled BSDF"])
    geo = g.new("ShaderNodeNewGeometry")
    facing = g.math("ABSOLUTE", g.vmath("DOT_PRODUCT", geo.outputs["Normal"], geo.outputs["Incoming"]))
    rim = g.math("POWER", g.math("SUBTRACT", 1, facing), 6)
    sunward = g.smooth(g.vmath("DOT_PRODUCT", geo.outputs["Normal"], tuple(SUN)), -0.25, 0.35)
    toward = g.math("POWER", g.math("MAXIMUM", g.vmath("DOT_PRODUCT", geo.outputs["Incoming"],
                                                         tuple(-SUN)), 0), 6)
    col = g.mix((0.15, 0.45, 1.0), AMBER, g.math("MULTIPLY", sunward, toward, clamp=True))
    em = g.new("ShaderNodeEmission")
    g.link(col, em.inputs["Color"])
    g.put(em.inputs["Strength"], g.math("MULTIPLY", rim, g.math("ADD", 0.25, g.math("MULTIPLY", sunward, 2.5))))
    add = g.new("ShaderNodeAddShader")
    g.link(em.outputs[0], add.inputs[0])
    g.link(g.new("ShaderNodeBsdfTransparent").outputs[0], add.inputs[1])
    g.link(add.outputs[0], nt.nodes["Material Output"].inputs["Surface"])
    shell.data.materials.append(a)

    sun = bpy.data.lights.new("Sun", "SUN")
    sun.energy = 3
    sun.angle = math.radians(0.5)
    lamp = bpy.data.objects.new("Sun", sun)
    sc.collection.objects.link(lamp)
    lamp.rotation_euler = (-SUN).to_track_quat("-Z", "Y").to_euler()


def clouds(g, pos):
    """Cloud cover at `pos`: wisps, gathered into bands and storms by a larger noise."""
    wisps = g.smooth(g.noise(g.vmath("ADD", pos, (5.3, -2.1, 8.7)), 5, 12, 0.62), 0.42, 0.66)
    bands = g.smooth(g.noise(g.vmath("ADD", pos, (-4.4, 3.3, 0.9)), 1.2, 4, 0.5), 0.32, 0.55)
    return g.math("MULTIPLY", wisps, bands)


def planet_maps(sc, out, width, samples):
    """Renders the planet's surface from its centre with a panorama camera, so each map is equirectangular in the
    same lookup as the sky (u = 0.5 - atan2(y, x) / 2 pi, v by latitude); zr/Planet's sphere (ZrSpace) is mapped the
    same way."""
    bpy.ops.mesh.primitive_uv_sphere_add(segments=256, ring_count=128, radius=1)
    body = bpy.context.object
    bpy.ops.object.shade_smooth()
    m = bpy.data.materials.new("PlanetMap")
    m.use_nodes = True
    nt = m.node_tree
    g = Nodes(nt)
    nt.nodes.remove(nt.nodes["Principled BSDF"])
    em = g.new("ShaderNodeEmission")
    g.link(em.outputs[0], nt.nodes["Material Output"].inputs["Surface"])
    body.data.materials.append(m)
    pos = g.vmath("NORMALIZE", g.new("ShaderNodeTexCoord").outputs["Object"])
    lights, sparks, land = lattice(g, pos)
    colour = g.vmath("ADD", _scaled(g, CYAN, g.math("MULTIPLY", lights, 0.9)), _scaled(g, AMBER, sparks))
    comb = g.new("ShaderNodeCombineXYZ")
    g.link(g.smooth(land, 0.47, 0.56), comb.inputs[0])
    g.link(clouds(g, pos), comb.inputs[1])
    sc.world = bpy.data.worlds.new("Black")
    sc.world.use_nodes = True
    sc.world.node_tree.nodes["Background"].inputs["Color"].default_value = (0, 0, 0, 1)
    sc.render.resolution_x, sc.render.resolution_y = width, width // 2
    sc.render.resolution_percentage = 100
    sc.render.image_settings.file_format = "PNG"
    sc.render.image_settings.color_depth = "8"
    sc.cycles.samples = samples
    stem = out[:-4] if out.endswith(".png") else out
    for name, socket, transform in (("Lights", colour, "Standard"), ("Surface", comb.outputs[0], "Raw")):
        g.link(socket, em.inputs["Color"])
        sc.view_settings.view_transform = transform
        sc.render.filepath = f"{stem}{name}.png"
        bpy.ops.render.render(write_still=True)
        print(f"zr sky: planet {name} {width}x{width // 2} -> {sc.render.filepath}", flush=True)


def wormhole_texture(out, size=1024, seed=5):
    """Tiling noise shaped in the frequency domain, so it wraps both ways: R cloud streaked across (zr/Wormhole runs u
    round the funnel, so the streaks turn into its swirl), G a smoother field for its colour, B sparse specks drawn out
    along v, the way light falls in."""
    import numpy as np

    rng = np.random.default_rng(seed)
    fy = np.fft.fftfreq(size)[:, None] * size
    fx = np.fft.rfftfreq(size)[None, :] * size

    def shaped(sx, sy, power):
        spec = np.fft.rfft2(rng.standard_normal((size, size)))
        k = np.sqrt((fx / sx) ** 2 + (fy / sy) ** 2) + 1e-6
        x = np.fft.irfft2(spec * k ** -power * (k > 0.5), (size, size))
        return (x - x.mean()) / x.std()

    cloud = shaped(1.0, 3.0, 1.6)
    cloud = np.clip(0.45 + 0.35 * cloud, 0, 1) ** 2
    colour = np.clip(0.5 + 0.35 * shaped(1, 1, 2.2), 0, 1)
    specks = np.zeros((size, size))
    ys, xs = rng.integers(0, size, 2500), rng.integers(0, size, 2500)
    specks[ys, xs] = rng.random(2500) ** 2 * 6
    # Drawn out along v by a circular blur: a short tail behind each.
    tail = np.exp(-np.arange(24) / 6.0)
    specks = sum(np.roll(specks, i, axis=0) * t for i, t in enumerate(tail))
    specks = np.clip(specks, 0, 1)
    rgba = np.stack([cloud, colour, specks, np.ones_like(cloud)], -1).astype(np.float32)
    img = bpy.data.images.new("Wormhole", size, size, alpha=False, float_buffer=True)
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(rgba[::-1].ravel())
    img.filepath_raw = out
    img.file_format = "PNG"
    img.save()
    print(f"zr sky: wormhole {size}x{size} -> {out}", flush=True)


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    variant, out = args[0], args[1]
    width = int(args[2]) if len(args) > 2 else 8192
    samples = int(args[3]) if len(args) > 3 else 128
    if variant == "wormhole":
        wormhole_texture(out, width)
        return
    sc = bpy.context.scene
    for o in list(sc.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    sc.render.engine = "CYCLES"
    prefs = bpy.context.preferences.addons["cycles"].preferences
    prefs.compute_device_type = "OPTIX"
    prefs.get_devices()
    for dev in prefs.devices:
        dev.use = dev.type == "OPTIX"
    sc.cycles.device = "GPU"
    sc.cycles.samples = samples
    # Denoising would smear the stars.
    sc.cycles.use_denoising = False
    sc.view_settings.view_transform = "Standard"
    sc.view_settings.look = "None"
    cd = bpy.data.cameras.new("Pano")
    cd.type = "PANO"
    cd.panorama_type = "EQUIRECTANGULAR"
    cd.clip_end = 1e5
    cam = bpy.data.objects.new("Pano", cd)
    sc.collection.objects.link(cam)
    sc.camera = cam
    cam.rotation_euler = (math.radians(90), 0, math.radians(-90))
    if variant == "planet-maps":
        planet_maps(sc, out, width, samples)
        return
    world(sc, variant, width)
    if variant == "planet":
        planet(sc)
    sc.render.resolution_x, sc.render.resolution_y = width, width // 2
    sc.render.resolution_percentage = 100
    sc.render.image_settings.file_format = "PNG"
    sc.render.image_settings.color_depth = "8"
    sc.render.filepath = out
    bpy.ops.render.render(write_still=True)
    print(f"zr sky: {variant} {width}x{width // 2} -> {out}", flush=True)


main()
