"""The Hub's sounds, generated (no recordings): a deep-space hum as the ambience loop, and the sounds ZrHubSound places
where their sources are: the orb's glassy hum and the tick of a pulse leaving its chip, the core rings' whir, the force
field's electric hum, the wormhole's rumble overhead.

Every loop repeats without a seam by construction: oscillators run a whole number of cycles per loop, noise is
shaped in the frequency domain over exactly the loop's length, and reverb is a circular convolution, so the tail at
the end rings on into the start.

Run with -I, since platform.py next to this file shadows Python's own platform module:
    python3 -I art/hub/audio.py
"""
import math
import wave

import numpy as np

REPO = "/home/naqstt/Work/repos/zr"
OUT = REPO + "/quest/Assets/Environments/Hub/Audio"
SR = 48000
rnd = np.random.default_rng(11)


def save(name, x):
    """x: mono (n,) or stereo (n, 2), normalised to -1 dBFS; the levels are set in Unity."""
    x = x / np.abs(x).max() * 10 ** (-1 / 20)
    pcm = np.round(x * 32767).astype("<i2")
    with wave.open(f"{OUT}/{name}.wav", "wb") as w:
        w.setnchannels(1 if x.ndim == 1 else 2)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())
    return name


def freqs(n):
    return np.fft.rfftfreq(n, 1 / SR)


def band(f, lo, hi, order=2):
    """A smooth band-pass gain; lo 0 makes it a low-pass."""
    f = np.maximum(f, 1e-3)
    g = 1 / (1 + (f / hi) ** (2 * order))
    return g / (1 + (lo / f) ** (2 * order)) if lo > 0 else g


def filt(x, shape):
    """x filtered by a gain over frequency, circularly, so a loop stays a loop."""
    return np.fft.irfft(np.fft.rfft(x, axis=0) * shape(freqs(len(x)))[:, None] if x.ndim == 2 else
                        np.fft.rfft(x) * shape(freqs(len(x))), len(x), axis=0)


def noise(n, shape, channels=1):
    x = filt(rnd.standard_normal((n, channels)) if channels > 1 else rnd.standard_normal(n), shape)
    return x / x.std()


def on_loop(f, seconds):
    """f moved to the nearest frequency that runs a whole number of cycles in the loop."""
    return round(f * seconds) / seconds


def phase(n, f, wobble=0.0, cycles=0):
    """Phase in cycles of an oscillator at f with a sinusoidal pitch wobble (in Hz) of `cycles` per loop. f must be
    on the loop: the wobble integrates to nothing over the loop, so the phase ends where it started."""
    t = np.arange(n) / n
    inst = f + wobble * np.sin(2 * np.pi * cycles * t + rnd.uniform(0, 2 * np.pi))
    return np.cumsum(inst) / SR


def saw(p):
    return 2 * (p % 1) - 1


def slow(n, cycles, lo=0.0, hi=1.0):
    """A sinusoid between lo and hi running `cycles` times over the loop."""
    t = np.arange(n) / n
    return lo + (hi - lo) * (0.5 + 0.5 * np.sin(2 * np.pi * cycles * t + rnd.uniform(0, 2 * np.pi)))


def reverb(x, seconds, damp_hz):
    """A large, dark hall: decaying noise per channel, darker as it decays. Circular, so a loop's tail rings into its
    start; a one-shot needs enough silence at its end for the tail."""
    n = len(x)
    m = int(seconds * SR)
    t = np.arange(m) / SR
    out = np.zeros((n, 2))
    src = x if x.ndim == 2 else np.stack([x, x], 1)
    for c in range(2):
        early = rnd.standard_normal(m) * np.exp(-t * 6.9 / seconds)
        bright = filt(early, lambda f: band(f, 60, damp_hz * 3, 1))
        dark = filt(early, lambda f: band(f, 60, damp_hz, 1))
        # High frequencies die first: crossfade from the bright tail to the dark one.
        k = np.exp(-t / (0.25 * seconds))
        ir = np.zeros(n)
        ir[:m] = bright * k + dark * (1 - k)
        ir /= np.sqrt((ir ** 2).sum())
        out[:, c] = np.fft.irfft(np.fft.rfft(src[:, c]) * np.fft.rfft(ir), n)
    return out


def pan(x, p):
    """Mono x placed between left (-1) and right (1), equal power."""
    a = (p + 1) * np.pi / 4
    return np.stack([x * math.cos(a), x * math.sin(a)], 1)


def midi(m):
    return 440 * 2 ** ((m - 69) / 12)


# --- the ambience -----------------------------------------------------------------------------------------------

LOOP = 96.0
# Open fifths on D, low to high, and how loud each is: no chord changes, nothing that resolves.
DRONE = [(38, 1.0), (45, 0.8), (50, 0.6), (57, 0.35), (64, 0.2)]


def drone(n):
    """Detuned saws on the fifths under a low filter, each voice swelling and fading on its own slow cycle."""
    out = np.zeros((n, 2))
    for j, (m, level) in enumerate(DRONE):
        swell = slow(n, 1 + j % 3, 0.4, 1)
        for cents in (-4, 4):
            f = on_loop(midi(m) * 2 ** (cents / 1200), LOOP)
            v = saw(phase(n, f, wobble=f * 0.001, cycles=5)) * level * swell
            out += pan(v, (j / (len(DRONE) - 1)) * 1.2 - 0.6 + cents / 40)
    return filt(out, lambda f: band(f, 30, 380, 2))


def sub(n):
    t = np.arange(n) / SR
    f = on_loop(midi(26), LOOP)  # D1
    x = np.sin(2 * np.pi * f * t) + 0.25 * np.sin(2 * np.pi * 2 * f * t) + 0.3 * np.sin(2 * np.pi * on_loop(midi(33), LOOP) * t)
    return np.stack([x, x], 1) * slow(n, 2, 0.6, 1)[:, None]


def shimmer(n):
    """High sines, far apart, each fading in and out: the faint glitter over the drone."""
    t = np.arange(n) / SR
    out = np.zeros((n, 2))
    for m, p, cycles in [(86, -0.7, 3), (93, 0.5, 5), (98, 0.1, 4), (105, -0.2, 7)]:
        f = on_loop(midi(m), LOOP)
        out += pan(np.sin(2 * np.pi * f * t) * slow(n, cycles, 0, 1) ** 3, p)
    return out


def ambience():
    """Deep space: the drone and the sub, the shimmer, a soft hiss, all in a long dark reverb. No city, wind or
    horns: in space nothing carries a sound to the deck from outside (2026-11-03, the user's call with the sky)."""
    n = int(LOOP * SR)
    d = drone(n)
    sh = shimmer(n)
    hiss = noise(n, lambda f: band(f, 300, 3000, 1), 2)
    dry = 0.5 * d / d.std() + 0.45 * sub(n) / 0.7 + 0.02 * hiss
    wet = reverb(0.6 * d / d.std() + 0.5 * sh / sh.std(), 8.0, 900)
    return save("HubAmbience", dry + 1.4 * wet)


# --- placed sounds ----------------------------------------------------------------------------------------------


def loop_time(seconds):
    n = int(seconds * SR)
    return n, np.arange(n) / SR


def tone(t, f, seconds):
    return np.sin(2 * np.pi * on_loop(f, seconds) * t)


def orb():
    """The orb's hum, 8 s: soft and glassy, for the smoked-glass orb (2026-11-04) in place of the beam's buzz. Low
    sines on D beating slowly against their neighbours, a wine glass's inharmonic partials ringing faintly over them,
    in a short bright room. No crackle: on the glass it read as harsh."""
    seconds = 8.0
    n, t = loop_time(seconds)
    low = sum(level * (tone(t, midi(m), seconds) + tone(t, midi(m) + 0.25, seconds))
              for m, level in ((38, 0.45), (50, 1.0), (57, 0.4)))
    glass = sum(level * tone(t, midi(86) * k, seconds) * slow(n, c, 0, 1) ** 2
                for k, level, c in ((1, 1.0, 1), (2.32, 0.5, 2), (4.25, 0.25, 3)))
    x = 0.8 * low / low.std() + 0.22 * glass / glass.std()
    return save("HubOrb", 0.8 * x + 0.4 * reverb(x, 2.0, 2500).mean(1))


def tick():
    """One shot, 2.5 s: a pulse of light leaving the orb's chip (ZrHubSound times it to zr/Orb's pulse). A soft
    glassy tick, a small bell on D an octave over the orb's glass, its partials a glass's, and a little room."""
    n, t = loop_time(2.5)
    click = noise(n, lambda f: band(f, 2500, 8000, 2)) * np.exp(-t / 0.002)
    bell = sum(level * np.sin(2 * np.pi * midi(98) * k * t) * np.exp(-t / d)
               for k, level, d in ((1, 1.0, 0.18), (2.76, 0.35, 0.08), (5.4, 0.15, 0.04)))
    x = (0.25 * click + bell) * np.minimum(t / 0.001, 1)
    x[int(0.9 * SR):] = 0
    wet = reverb(x, 1.4, 3500).mean(1)
    return save("HubTick", 0.8 * x + 0.6 * wet / np.abs(wet).max() * np.abs(x).max())


def rings():
    """The core rings' machinery, 8 s: a gear's whine on A with its teeth's flutter, the whir of bearings, a low
    rumble. ZrHubSound raises its level and pitch as the waves lift the rings faster, so it reads as what drives them
    (the user's call, 2026-11-04: the platform a machine, not a fluid)."""
    seconds = 8.0
    n, t = loop_time(seconds)
    teeth = 0.75 + 0.25 * np.abs(tone(t, 14, seconds))
    gear = filt(saw(phase(n, on_loop(midi(45), seconds), wobble=0.4, cycles=3)), lambda f: band(f, 150, 1200, 2)) * teeth
    whir = noise(n, lambda f: band(f, 250, 1400, 2)) * (0.75 + 0.25 * tone(t, 7, seconds))
    rumble = noise(n, lambda f: band(f, 40, 160, 2))
    return save("HubRings", 0.5 * gear / gear.std() + 0.6 * whir + 0.35 * rumble)


def field():
    """The force field's hum, 6 s: an electric buzz on D, a faint high sizzle swelling and fading, now and then a
    small crackle. ZrHubSound puts it on the field where it is nearest you, so you hear it as you walk up to it."""
    seconds = 6.0
    n, t = loop_time(seconds)
    f0 = on_loop(midi(50), seconds)
    buzz = filt(saw(f0 * t) + 0.4 * saw(2 * f0 * t), lambda f: band(f, 100, 900, 2))
    sizzle = noise(n, lambda f: band(f, 3000, 9000, 2)) * slow(n, 2, 0.3, 1)
    crackle = np.zeros(n)
    hits = rnd.integers(0, n, 14)
    crackle[hits] = rnd.uniform(-1, 1, 14)
    crackle = filt(crackle, lambda f: band(f, 1500, 6000, 2))
    return save("HubField", 0.7 * buzz / buzz.std() + 0.12 * sizzle + 0.035 * crackle / crackle.std())


def wormhole():
    """The wormhole's rumble overhead, 24 s: low noise swirling (its bands swelling one after the other), a deep
    tone on A drifting in pitch, in a long dark reverb. Felt more than heard; kept over 50 Hz or so as well, which the
    Quest's speakers can still play."""
    seconds = 24.0
    n, t = loop_time(seconds)
    deep = noise(n, lambda f: band(f, 30, 90, 2)) * slow(n, 3, 0.3, 1)
    swirl = noise(n, lambda f: band(f, 90, 260, 2)) * slow(n, 5, 0.2, 1)
    drift = sum(level * np.sin(2 * np.pi * phase(n, on_loop(midi(m), seconds), wobble=0.6, cycles=2))
                for m, level in ((33, 1.0), (40, 0.5)))
    x = 0.6 * deep + 0.5 * swirl + 0.4 * drift / drift.std()
    return save("HubWormhole", 0.7 * x + 0.6 * reverb(x, 6.0, 400).mean(1))


if __name__ == "__main__":
    import os

    os.makedirs(OUT, exist_ok=True)
    print([f() for f in (ambience, orb, tick, rings, field, wormhole)])
