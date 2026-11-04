"""The Hub's surface detail: one seamless tile that zr/BakedGloss projects in world space over the baked surfaces, so
reflections break up the way they do on real polished metal instead of sliding over a perfect mirror.

  R, G  normal x, y (tangent space, 0.5 = flat): a slow warp of the panels, scratches and a fine grain
  B     reflection strength, halved (0.5 = unchanged): smudges, streaks and fingerprints (ambientCG's
        SurfaceImperfections003 and Fingerprints009, CC0, fetched by art/hub/materials.py), and the scratches

The detail is mid-scale on purpose: the tile spans 4 m, and anything finer than a few millimetres averages away in
the mips at the Quest's resolution.

Run after art/hub/materials.py: python3 -I art/hub/detail.py (-I, since platform.py here shadows the standard library;
numpy, Pillow). Writes quest/Assets/Environments/Hub/HubDetail.png.
"""

import os

import numpy as np
from PIL import Image

N = 1024
TILE_M = 4.0
OUT = os.path.join(os.path.dirname(__file__), "../../quest/Assets/Environments/Hub/HubDetail.png")
CACHE = os.path.join(os.path.dirname(__file__), "cache")

rng = np.random.default_rng(7)
k = np.fft.fftfreq(N) * N / TILE_M  # cycles per metre
kr = np.hypot(*np.meshgrid(k, k))


def noise(wavelength_m, width=0.5):
    """Seamless noise around one wavelength (a log-normal band), normalised to -1..1."""
    f = 1 / wavelength_m
    band = np.exp(-(np.log((kr + 1e-9) / f) ** 2) / (2 * width**2))
    n = np.real(np.fft.ifft2(np.fft.fft2(rng.standard_normal((N, N))) * band))
    return n / np.abs(n).max()


def wear(path, repeats):
    """A wear map repeated across the tile, normalised to -1..1 around its mean (+: more of the mark)."""
    side = N // repeats
    m = np.asarray(Image.open(os.path.join(CACHE, path)).convert("L").resize((side, side), Image.LANCZOS), np.float64)
    m = np.tile(m, (repeats, repeats))
    m = (m - m.mean()) / (3 * m.std())
    return np.clip(m, -1, 1)


def scratches(count):
    """Thin grooves wrapping around the tile; mostly along two directions, as wiping and foot traffic leave them."""
    s = np.zeros((N, N))
    px = N / TILE_M
    for _ in range(count):
        a = rng.choice([0.3, 1.9]) + rng.normal(0, 0.25) if rng.random() < 0.7 else rng.uniform(0, np.pi)
        length = rng.uniform(0.04, 0.35) * px
        depth = rng.uniform(0.3, 1)
        x, y = rng.uniform(0, N, 2)
        for t in np.linspace(0, length, int(length * 2)):
            s[int(y + t * np.sin(a)) % N, int(x + t * np.cos(a)) % N] = max(depth, 0)
    return s


warp = noise(1.2, 0.6) * 1.0 + noise(0.4) * 0.35
grain = noise(0.012, 0.4)
scratch = scratches(260)
height = warp * 6.0 + grain * 0.06 - scratch * 0.08  # millimetres

# The slope per pixel, wrapping around the edges so the tile stays seamless.
mm_per_px = TILE_M * 1000 / N
dx = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) / (2 * mm_per_px)
dy = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) / (2 * mm_per_px)
normal = np.dstack([-dx, -dy, np.ones_like(dx)])
normal /= np.linalg.norm(normal, axis=2, keepdims=True)

# Streaks 2 m long, as wiping leaves them; prints at three times life size (a repeat per 0.5 m rather than 0.15),
# or they average away in the mips.
streaks = wear("SurfaceImperfections003/SurfaceImperfections003_1K-JPG_Color.jpg", 2)
prints = wear("Fingerprints009/Fingerprints009_1K-JPG_Opacity.jpg", 8)
gloss = np.clip(1 - 0.35 * streaks - 0.3 * np.maximum(prints, 0) - 0.4 * np.minimum(scratch, 1), 0.3, 1.6)

img = np.dstack([0.5 + 0.5 * normal[..., 0], 0.5 + 0.5 * normal[..., 1], gloss / 2])
Image.fromarray(np.uint8(np.clip(img, 0, 1) * 255 + 0.5)).save(OUT)
tilt = np.degrees(np.arccos(normal[..., 2]))
print(f"{OUT}: tilt p50 {np.percentile(tilt, 50):.2f}° p99 {np.percentile(tilt, 99):.2f}°, gloss {gloss.min():.2f}..{gloss.max():.2f}")
