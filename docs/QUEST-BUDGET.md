# Quest 2 performance budget

What an environment may cost on the headset, so the P8 exit test (2+ themed environments at a stable 90 Hz with 6
panels open) holds. Measured on the device rather than taken from Meta's guidance, whose Quest 2 numbers disagree
with each other by 2-3x: under 100 draw calls on one page, 200-300 for a "medium" app or 400-600 for a light one on
another, 750k-1M triangles.

## The budget

At 90 Hz a frame is 11.1 ms, but stale frames start once the **app's GPU time reaches ~7.5 ms**: the compositor
(6 panel layers, timewarp) and the system share the GPU. Budget against **6.5 ms app GPU time**, p95, measured with
`./dev.sh budget` or the VrApi `App=` stat.

| Item | Cost (app GPU time, 90 Hz) | Budget |
|---|---|---|
| zr with 6 panels streaming, no environment | 1.8 ms | fixed |
| Draw calls (opaque, URP Lit, near-zero pixels) | ~0.7 ms per 100 | **≤ 300** |
| Triangles on screen (unlit, view covered once) | ~1-1.5 ms per 100k | **≤ 200k** |
| Shading the whole view once: Unlit / Simple Lit | +0.7 / +0.8 ms | baked lighting into Unlit or Simple Lit |
| Shading the whole view once: URP Lit (PBR) | +3.2 ms | avoid for large surfaces |
| Realtime main-light shadows | +0.1 ms (50 flat casters) to +1.1 ms (200 casters) | off; bake |
| Overdraw | Lit over the view about twice: 16 ms (48 fps) | keep transparent/overlapping surfaces small |
| Textures | not stress-tested yet (see below) | ≤ 256 MB, ASTC, mipmapped |

Costs roughly add up. A worked example inside the budget: 1.8 ms base + 200 draws (1.4) + 150k triangles (~2) +
Simple Lit over the view (0.8) = ~6 ms.

The CPU isn't the limit for these loads: Unity's main thread stayed at 3.5-6 ms p50 even at 2000 draw calls, where
the GPU was already at 98%. Even tiny draws cost GPU time on the Quest 2's tiled GPU (~7 µs each with 4x MSAA).

The streamed windows weren't affected by the headset's load: in both runs they sent a flat ~38 fps (60 fps test
sources) from start to end, light steps and overloaded ones alike (`logs/multi-20261030-005045/host.log`). That cap
is on the laptop's side and is a regression against P4's ~58 fps; see the roadmap, P7.

## Measurements

2026-10-30, Quest 2, app at 90 Hz, Mobile quality level (URP, 4x MSAA, render scale 0.8, no HDR), fixed foveation
off, 6 test windows streaming over USB (`./dev.sh multi 6` alongside `./dev.sh budget`). 15 s per step, the first 5 s
skipped. `lvl` is the GPU clock level the runtime chose; under ~80% load it stays at 2 (lower clocks), so the
light steps' costs are slightly pessimistic. Logs: `logs/budget-20261030-005049/`.

| Step | fps (min) | stale | app GPU p50/p95 ms | GPU% | lvl | Unity main thread p50/p95 ms |
|---|---|---|---|---|---|---|
| baseline: panels only | 90.0 (90) | 0 | 1.79 / 1.84 | 43 | 2 | 3.55 / 4.21 |
| 200 draws, 2 cm Lit quads | 90.0 (90) | 0 | 3.21 / 3.24 | 56 | 2 | 3.66 / 4.04 |
| 500 draws | 90.0 (90) | 0 | 5.57 / 5.59 | 76 | 2 | 5.39 / 7.44 |
| 1000 draws | 89.1 (87) | 45 | 8.02 / 8.06 | 94 | 4 | 4.77 / 6.11 |
| 2000 draws | 51.6 (51) | 402 | 14.73 / 14.97 | 98 | 4 | 6.10 / 9.49 |
| view-filling wall, 10k tris: Unlit | 90.0 (90) | 1 | 2.45 / 2.48 | 48 | 2 | 4.12 / 4.34 |
| same wall: Simple Lit | 90.0 (90) | 0 | 2.61 / 2.65 | 50 | 2 | 4.21 / 5.78 |
| same wall: Lit | 90.0 (90) | 1 | 5.03 / 5.04 | 71 | 2 | 4.31 / 5.32 |
| same wall: Lit + realtime shadows | 90.0 (90) | 1 | 5.09 / 5.12 | 72 | 2 | 4.25 / 5.08 |
| Unlit wall, 100k tris | 90.0 (90) | 2 | 3.79 / 3.84 | 60 | 2 | 4.13 / 4.83 |
| 250k tris | 90.0 (90) | 1 | 5.75 / 5.81 | 78 | 2 | 3.95 / 4.21 |
| 500k tris | 89.9 (89) | 11 | 7.43 / 7.47 | 90 | 4 | 4.39 / 5.69 |
| 1M tris | 60.5 (60) | 312 | 12.61 / 12.76 | 98 | 4 | 3.50 / 4.04 |
| 1.5M tris | 44.3 (43) | 470 | 17.66 / 17.99 | 99 | 4 | 3.59 / 3.91 |
| baseline again | 90.0 (90) | 3 | 1.77 / 1.81 | 41 | 2 | 4.06 / 4.71 |

A first run (`logs/budget-20261030-004241/`) scattered larger patches and so measured overdraw rather than draw
calls or triangles: 200 Lit patches of 0.5 m with 500k triangles, about twice over the view, ran at 48 fps; the same
in Unlit held 89.4 fps. Shadows on top of that added 1.1 ms. That is where the overdraw row comes from.

Unity reports no render thread time on the Quest (always 0), so CPU cost per draw call isn't split out; the
headset was GPU-bound before the CPU mattered.

## Not measured yet

- **Texture memory and bandwidth.** With zr and 6 panels running the app's PSS is 374 MB (69 MB graphics) and VrApi
  reports 1.6 GB free of 5.7 GB. The 256 MB environment budget is a conservative share of that, not a measured
  limit. Stress it when the first environment has real textures.
- **Fixed foveated rendering** (off today). It would lower shading cost at the edges; try it if an environment needs
  the room.
- **Hands, avatars, animated objects** (skinning, CPU): no such content yet.

## Method

`ZrBudgetProbe` (in the Hello scene, dev-only) does nothing unless `dev.sh budget` pushed a `budget` file. Then it
sets the refresh rate and steps through loads in front of where the head starts: 2 cm quads scattered over the view
for draw calls (next to no pixels), and a wall tiled from 50 patches covering ±50° x ±35° at 4 m for shading and
triangles (the view covered once, no overdraw). It logs each step and Unity's CPU frame timings once a second; dev.sh
lines those up with VrApi's per-second stats. `./dev.sh budget-report <dir>` prints a run's table again.
