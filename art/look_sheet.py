"""Side by side and in numbers: an environment's look captures (`dev.sh look`) against its reference image.

    python3 art/look_sheet.py <look dir> [reference image]

<look dir> holds editor/, quest/ and blender/ (any of them), each with one PNG per view; editor/ also has <view>@3x.png,
the same view supersampled. Writes <look dir>/sheet.png (a row per view: editor, quest, blender, shimmer) and prints
per image:

  luma        mean, median and 95th percentile of Rec. 709 luma (0-1, on the sRGB values as displayed)
  clip        share of pixels with a channel at white: blown highlights
  black       share under 2% luma: crushed shadows
  floor       mean luma and clip in the lower 40% of the frame, where the deck is in most views
  glow        of the brightest 2% of saturated pixels, the share that is cyan / amber: the lights' palette
  sat         mean saturation (HSV) over pixels above 5% luma
  shimmer     editor only: RMS luma difference between the capture and its 3x supersampled render, whole frame and
              floor. That difference is aliasing, which reads as shimmer and crawl in the headset as the head moves.

Numbers make changes comparable across runs; whether it looks like the reference is still a judgment, the user's last.
"""

import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

FLOOR = 0.6     # the floor region starts this far down the frame
COLUMN = 640    # sheet column width


def load(path):
    return np.asarray(Image.open(path).convert("RGB"), np.float32) / 255


def luma(img):
    return img @ np.array([0.2126, 0.7152, 0.0722], np.float32)


def hsv(img):
    mx, mn = img.max(-1), img.min(-1)
    d = mx - mn
    s = np.where(mx > 0, d / np.maximum(mx, 1e-6), 0)
    r, g, b = img[..., 0], img[..., 1], img[..., 2]
    h = np.zeros_like(mx)
    dd = np.maximum(d, 1e-6)
    h = np.where(mx == r, ((g - b) / dd) % 6, h)
    h = np.where(mx == g, (b - r) / dd + 2, h)
    h = np.where(mx == b, (r - g) / dd + 4, h)
    return h * 60, s, mx


def stats(img):
    y = luma(img)
    h, s, _ = hsv(img)
    floor = slice(int(img.shape[0] * FLOOR), None)
    clip = (img >= 0.98).any(-1)
    lit = y > 0.05
    bright = (s > 0.3) & (y >= np.quantile(y, 0.98))
    n = max(bright.sum(), 1)
    cyan = (bright & (h >= 170) & (h <= 215)).sum() / n
    amber = (bright & (h >= 15) & (h <= 50)).sum() / n
    return {
        "luma": f"{y.mean():.3f}/{np.median(y):.3f}/{np.quantile(y, 0.95):.3f}",
        "clip": f"{100 * clip.mean():.2f}%",
        "black": f"{100 * (y < 0.02).mean():.1f}%",
        "floor": f"{y[floor].mean():.3f} clip {100 * clip[floor].mean():.2f}%",
        "glow": f"cyan {100 * cyan:.0f}% amber {100 * amber:.0f}%",
        "sat": f"{s[lit].mean() if lit.any() else 0:.2f}",
    }


def shimmer(native, supersampled):
    """The aliasing left in the native capture, and a map of where it is (brighter: more)."""
    h, w = native.shape[:2]
    ss = Image.fromarray((supersampled * 255).astype(np.uint8)).resize((w, h), Image.BOX)
    ref = np.asarray(ss, np.float32) / 255
    diff = np.abs(luma(native) - luma(ref))
    floor = slice(int(h * FLOOR), None)
    rms = lambda a: float(np.sqrt((a ** 2).mean()))
    heat = np.clip(diff * 6, 0, 1)
    heat_img = np.stack([heat, heat * 0.6, heat * 0.2], -1)
    return f"{rms(diff):.4f} floor {rms(diff[floor]):.4f}", heat_img


def thumb(img, label):
    im = Image.fromarray((np.clip(img, 0, 1) * 255).astype(np.uint8))
    im = im.resize((COLUMN, round(im.height * COLUMN / im.width)), Image.LANCZOS)
    d = ImageDraw.Draw(im)
    try:
        font = ImageFont.truetype("DejaVuSans.ttf", 18)
    except OSError:
        font = ImageFont.load_default()
    d.rectangle((0, 0, COLUMN, 26), fill=(0, 0, 0))
    d.text((6, 3), label, fill=(255, 255, 255), font=font)
    return im


def main():
    look = Path(sys.argv[1])
    reference = Path(sys.argv[2]) if len(sys.argv) > 2 else None
    sources = [s for s in ("editor", "quest", "blender") if (look / s).is_dir()]
    names = sorted({p.stem for s in sources for p in (look / s).glob("*.png") if "@" not in p.stem})
    rows = []
    report = []
    if reference and reference.exists():
        ref = load(reference)
        report.append(("reference", reference.name, stats(ref)))
        rows.append([thumb(ref, f"reference: {reference.name}")])
    for name in names:
        row = []
        for s in sources:
            p = look / s / f"{name}.png"
            if not p.exists():
                continue
            img = load(p)
            st = stats(img)
            row.append(thumb(img, f"{name}: {s}"))
            ss = look / s / f"{name}@3x.png"
            if ss.exists():
                st["shimmer"], heat = shimmer(img, load(ss))
                heat_row = thumb(heat, f"{name}: shimmer (editor, x6)")
            report.append((name, s, st))
        if (look / "editor" / f"{name}@3x.png").exists():
            row.append(heat_row)
        rows.append(row)
    for name, source, st in report:
        print(f"{name:<10} {source:<26} " + "  ".join(f"{k} {v}" for k, v in st.items()))
    if not rows:
        print("no captures found", file=sys.stderr)
        return 1
    cols = max(len(r) for r in rows)
    height = sum(max(t.height for t in r) for r in rows)
    sheet = Image.new("RGB", (cols * COLUMN, height), (24, 24, 24))
    y = 0
    for r in rows:
        for i, t in enumerate(r):
            sheet.paste(t, (i * COLUMN, y))
        y += max(t.height for t in r)
    sheet.save(look / "sheet.png")
    print(f"sheet: {look / 'sheet.png'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
