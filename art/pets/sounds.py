"""The fox's sounds, generated like the Hub's (art/hub/audio.py, whose helpers this uses): a few soft cues, no words
(companions spec, open question 6), played one at a time from its head by ZrPet, quieter than the Hub's ambience.
Small and warm, a little glassy so they belong to a construct of light: a chirp (greeting, there), a rising query
(called over), a content purr (stroked), a sigh (lying down to sleep).

Run with -I, since art/hub/platform.py shadows Python's own platform module:
    python3 -I art/pets/sounds.py
"""
import importlib.util

import numpy as np

REPO = "/home/naqstt/Work/repos/zr"
spec = importlib.util.spec_from_file_location("hub_audio", REPO + "/art/hub/audio.py")
audio = importlib.util.module_from_spec(spec)
spec.loader.exec_module(audio)
audio.OUT = REPO + "/quest/Assets/Pets/Fox/Sounds"
SR, band, filt, noise, reverb, save = audio.SR, audio.band, audio.filt, audio.noise, audio.reverb, audio.save


def shot(seconds):
    """A one-shot's sample times, with room after it for the reverb's tail."""
    n = int((seconds + 0.6) * SR)
    return n, np.arange(n) / SR


def envelope(t, attack, length):
    """Soft in and out: a raised cosine over `length`, its rise `attack` long. Nothing clicks."""
    rise = np.clip(t / attack, 0, 1)
    fall = np.clip((length - t) / (length - attack), 0, 1)
    return (0.5 - 0.5 * np.cos(np.pi * rise)) * (0.5 - 0.5 * np.cos(np.pi * fall))


def voice(t, f, partials=((1, 1.0), (2, 0.35), (3, 0.12))):
    """A pitch contour f(t) in Hz voiced as a soft, mostly-fundamental tone with a faint glassy partial."""
    phase = np.cumsum(f) / SR
    x = sum(level * np.sin(2 * np.pi * k * phase) for k, level in partials)
    return x + 0.05 * np.sin(2 * np.pi * 4.1 * phase)


def finish(name, x):
    """A small room, then rolled off above 6 kHz so nothing is sharp at ear height."""
    wet = reverb(x, 0.5, 3000).mean(1)
    x = 0.85 * x + 0.3 * wet / max(np.abs(wet).max(), 1e-9) * np.abs(x).max()
    return save(name, filt(x, lambda f: band(f, 120, 6000, 2)))


def chirp():
    """0.16 s: a quick up-and-over chirp, 700 Hz to 1250 and down a little."""
    length = 0.16
    n, t = shot(length)
    u = np.clip(t / length, 0, 1)
    f = 700 + 550 * np.sin(np.pi * 0.8 * u) ** 0.8
    return finish("FoxChirp", voice(t, f) * envelope(t, 0.015, length))


def query():
    """0.32 s: two soft notes, the second higher, sliding up at its end, a small trill through it: "mrrp?"."""
    length = 0.32
    n, t = shot(length)
    u = np.clip(t / length, 0, 1)
    step = 0.5 + 0.5 * np.tanh((u - 0.45) * 30)
    f = 480 + 160 * step + 180 * np.clip((u - 0.7) / 0.3, 0, 1) ** 2
    trill = 0.75 + 0.25 * np.sin(2 * np.pi * 28 * t)
    return finish("FoxQuery", voice(t, f) * trill * envelope(t, 0.02, length))


def content():
    """1.1 s: a low purr, 150 Hz pulsed at 23 Hz with a breath of noise under it, swelling and fading."""
    length = 1.1
    n, t = shot(length)
    f = 150 + 6 * np.sin(2 * np.pi * 1.3 * t)
    pulse = (0.5 + 0.5 * np.sin(2 * np.pi * 23 * t)) ** 1.5
    breath = noise(n, lambda f: band(f, 200, 900, 2)) * 0.15
    x = (voice(t, f, ((1, 1.0), (2, 0.5), (3, 0.25), (4, 0.1))) + breath) * pulse
    return finish("FoxContent", x * envelope(t, 0.25, length))


def sigh():
    """0.9 s: a breath out, band-passed noise darkening as it fades, a faint voiced tone falling under it."""
    length = 0.9
    n, t = shot(length)
    u = np.clip(t / length, 0, 1)
    air = noise(n, lambda f: band(f, 300, 1800, 2))
    # Darker as it goes: a high and a low band crossfaded.
    dark = noise(n, lambda f: band(f, 200, 700, 2))
    x = air * (1 - u) + dark * u
    x += 0.25 * voice(t, 260 - 70 * u, ((1, 1.0), (2, 0.2)))
    return finish("FoxSigh", x * envelope(t, 0.12, length))


if __name__ == "__main__":
    import os

    os.makedirs(audio.OUT, exist_ok=True)
    print([f() for f in (chirp, query, content, sigh)])
