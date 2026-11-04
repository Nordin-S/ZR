"""The circuitry on the Hub's orb (P8, 2026-11-04), after the user's reference (art/hub/reference/core.png): one circuit
board centred on the chip, which zr/Core wraps round the glass from the side it is seen from, so that whoever looks at
the orb sees the board facing them. Chamfered square frames round the chip and pins off the outermost, large circles
(some broken), traces running out between them, straight and at 45 degrees, to vias; small blocks like chips here and
there, and more vias along the circles.

The texture's radius is the angle from the eye's side of the orb: its centre faces the eye, its edge is the orb's
silhouette (90 degrees round). Its R channel is the lines, G the vias, both masks: the shader colours them.

Run: python3 -I art/hub/orb.py (numpy, Pillow). Writes art/hub/textures/OrbCircuit.png and its Unity copy.
"""

import math
import os

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = [os.path.join(HERE, "textures/OrbCircuit.png"),
       os.path.normpath(os.path.join(HERE, "../../quest/Assets/Environments/Hub/OrbCircuit.png"))]
# Drawn at twice the size and halved, for smooth edges.
N, SCALE = 2048, 2


class Board:
    def __init__(self, n):
        self.n = n
        self.lines = np.zeros((n, n), np.float32)
        self.vias = np.zeros((n, n), np.float32)

    def px(self, x, y):
        """Board coordinates (-1..1, y up) to pixels."""
        return (x + 1) / 2 * self.n, (1 - y) / 2 * self.n

    def dot(self, layer, x, y, rad, value=1.0):
        n = self.n
        x0, x1 = int(max(0, x - rad - 1)), int(min(n, x + rad + 2))
        y0, y1 = int(max(0, y - rad - 1)), int(min(n, y + rad + 2))
        if x0 >= x1 or y0 >= y1:
            return
        yy, xx = np.mgrid[y0:y1, x0:x1]
        cover = np.clip(rad + 0.5 - np.hypot(xx - x, yy - y), 0, 1) * value
        layer[y0:y1, x0:x1] = np.maximum(layer[y0:y1, x0:x1], cover)

    def line(self, a, b, width, value=1.0):
        (xa, ya), (xb, yb) = self.px(*a), self.px(*b)
        steps = int(max(abs(xb - xa), abs(yb - ya)) / max(width * 0.5, 0.5)) + 1
        for f in np.linspace(0, 1, steps + 1):
            self.dot(self.lines, xa + (xb - xa) * f, ya + (yb - ya) * f, width / 2, value)

    def path(self, pts, width, value=1.0):
        for a, b in zip(pts, pts[1:]):
            self.line(a, b, width, value)

    def via(self, p, rad):
        x, y = self.px(*p)
        self.dot(self.vias, x, y, rad)
        # A ring round it on the lines, like a pad.
        self.dot(self.lines, x, y, rad * 1.8, 0.6)

    def arc(self, r, a0, a1, width, value=1.0):
        steps = max(2, int(abs(a1 - a0) * r * 200))
        pts = [(r * math.cos(a), r * math.sin(a)) for a in np.linspace(a0, a1, steps)]
        self.path(pts, width, value)


def chamfered(h, cut):
    """A square of half size h with its corners cut by `cut`, as a closed list of points."""
    c = h - cut
    return [(-c, h), (c, h), (h, c), (h, -c), (c, -h), (-c, -h), (-h, -c), (-h, c), (-c, h)]


def build(seed=3):
    rng = np.random.default_rng(seed)
    b = Board(N * SCALE)
    w_fine, w_mid, w_bold = 2.2 * SCALE, 3.0 * SCALE, 4.5 * SCALE

    # The chip's frames, brightest inside, and the pins off the outermost.
    frames = [(0.05, 0.015, w_bold, 1.0), (0.075, 0.022, w_bold, 0.9), (0.105, 0.03, w_mid, 0.8),
              (0.145, 0.045, w_mid, 0.7)]
    for h, cut, w, v in frames:
        b.path(chamfered(h, cut), w, v)
    pin_in, pin_out = 0.15, 0.19
    for side in range(4):
        for u in np.arange(-0.09, 0.0901, 0.018):
            p0, p1 = [((u, pin_in), (u, pin_out)), ((pin_in, u), (pin_out, u)), ((u, -pin_in), (u, -pin_out)),
                      ((-pin_in, u), (-pin_out, u))][side]
            b.line(p0, p1, w_fine, 0.8)
    # Larger chamfered squares, one dashed.
    for h, dashed in ((0.27, False), (0.35, True)):
        pts = chamfered(h, h * 0.3)
        if dashed:
            for a, c in zip(pts, pts[1:]):
                for f in np.arange(0, 1, 0.1):
                    g = min(f + 0.06, 1)
                    b.line((a[0] + (c[0] - a[0]) * f, a[1] + (c[1] - a[1]) * f),
                           (a[0] + (c[0] - a[0]) * g, a[1] + (c[1] - a[1]) * g), w_fine, 0.55)
        else:
            b.path(pts, w_mid, 0.6)

    # Circles, some broken into arcs, with vias along them.
    for r, w, v, gaps in ((0.44, w_mid, 0.65, 0), (0.6, w_fine, 0.5, 3), (0.74, w_mid, 0.6, 2), (0.86, w_fine, 0.45, 5),
                          (0.95, w_mid, 0.55, 0)):
        if gaps == 0:
            b.arc(r, 0, 2 * math.pi, w, v)
        else:
            cuts = np.sort(rng.uniform(0, 2 * math.pi, gaps * 2))
            for k in range(0, len(cuts), 2):
                b.arc(r, cuts[k], cuts[k + 1] if k + 1 < len(cuts) else cuts[0] + 2 * math.pi, w, v)
        for a in rng.uniform(0, 2 * math.pi, int(r * 14)):
            b.via((r * math.cos(a), r * math.sin(a)), rng.choice([3.0, 4.5]) * SCALE)

    # Traces from the pins outward: straight on, a 45-degree jog now and then, a via where they end.
    dirs = [(0, 1), (1, 0), (0, -1), (-1, 0)]
    for side in range(4):
        dx, dy = dirs[side]
        for u in np.arange(-0.09, 0.0901, 0.018):
            if rng.random() < 0.25:
                continue
            x, y = (u * abs(dy) + pin_out * dx, u * abs(dx) + pin_out * dy)
            pts = [(x, y)]
            end = rng.uniform(0.3, 0.97)
            while math.hypot(x, y) < end:
                length = rng.uniform(0.04, 0.16)
                x, y = x + dx * length, y + dy * length
                pts.append((x, y))
                if rng.random() < 0.55:
                    s = rng.choice([-1, 1])
                    jog = rng.uniform(0.02, 0.08)
                    # 45 degrees: along and across together.
                    x, y = x + (dx + s * dy) * jog, y + (dy - s * dx) * jog
                    pts.append((x, y))
            if math.hypot(x, y) > 0.99:
                pts[-1] = (x * 0.99 / math.hypot(x, y), y * 0.99 / math.hypot(x, y))
            b.path(pts, w_fine, 0.55)
            b.via(pts[-1], rng.choice([3.5, 5.0]) * SCALE)
    # Short traces in the outer rings, along and across them, ending in vias: the busy edge of the reference's board.
    for _ in range(90):
        a, r = rng.uniform(0, 2 * math.pi), rng.uniform(0.46, 0.93)
        p = (r * math.cos(a), r * math.sin(a))
        da = rng.uniform(0.05, 0.25) * rng.choice([-1, 1])
        q = (r * math.cos(a + da), r * math.sin(a + da))
        out = rng.uniform(0.02, 0.06)
        b.path([p, q, (q[0] * (1 + out), q[1] * (1 + out))], w_fine, 0.45)
        b.via((q[0] * (1 + out), q[1] * (1 + out)), 3.0 * SCALE)
    # Small blocks like chips, outlined, with a row of pins.
    for _ in range(14):
        a, r = rng.uniform(0, 2 * math.pi), rng.uniform(0.5, 0.82)
        cx, cy = r * math.cos(a), r * math.sin(a)
        hw, hh = rng.uniform(0.025, 0.06), rng.uniform(0.012, 0.025)
        b.path([(cx - hw, cy - hh), (cx + hw, cy - hh), (cx + hw, cy + hh), (cx - hw, cy + hh), (cx - hw, cy - hh)],
               w_fine, 0.6)
        for xp in np.arange(cx - hw + 0.008, cx + hw, 0.012):
            b.line((xp, cy + hh), (xp, cy + hh + 0.012), w_fine * 0.8, 0.5)
    # Vias scattered on their own.
    for _ in range(160):
        r, a = 0.2 + 0.78 * rng.random() ** 0.7, rng.uniform(0, 2 * math.pi)
        b.via((r * math.cos(a), r * math.sin(a)), rng.choice([2.5, 3.5]) * SCALE)
    return b


def main():
    b = build()
    rgb = np.zeros((N * SCALE, N * SCALE, 3), np.float32)
    rgb[..., 0], rgb[..., 1] = b.lines, b.vias
    img = Image.fromarray(np.uint8(np.clip(rgb, 0, 1) * 255 + 0.5), "RGB").resize((N, N), Image.LANCZOS)
    for path in OUT:
        img.save(path)
        print("wrote", path)


if __name__ == "__main__":
    main()
