"""The Hub's sounds, generated (no recordings): a deep-space hum as the ambience loop, and the sounds placed around the
deck (ZrHubSound): the core's buzz, a ping and a ship passing in the distance.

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


def core():
    """Low electric hum with a high shimmer and faint crackle, 6 s."""
    seconds = 6
    n = seconds * SR
    t = np.arange(n) / SR
    low = filt(saw(110 * t), lambda f: band(f, 60, 700, 2))
    shimmer = (np.sin(2 * np.pi * 1760 * t) + 0.6 * np.sin(2 * np.pi * 1761.5 * t)) * slow(n, 2, 0.3, 1)
    crackle = np.zeros(n)
    hits = rnd.integers(0, n, 50)
    crackle[hits] = rnd.uniform(-1, 1, 50)
    crackle = filt(crackle, lambda f: band(f, 2000, 7000, 2))
    return save("HubCore", 0.7 * low / low.std() + 0.18 * shimmer + 0.15 * crackle / crackle.std())


def ping():
    """A soft sonar ping with its echo, one shot of 4 s."""
    n = 4 * SR
    t = np.arange(n) / SR
    f = midi(86)  # D6
    x = (np.sin(2 * np.pi * f * t) + 0.25 * np.sin(2 * np.pi * 2 * f * t) * np.exp(-t / 0.1)) * np.exp(-t / 0.35)
    x *= np.minimum(t / 0.004, 1)
    x[int(1.6 * SR):] = 0
    wet = reverb(x, 2.5, 3000)
    return save("HubPing", (0.8 * x + 0.5 * wet.mean(1) / np.abs(wet).max() * np.abs(x).max()))


def ship():
    """A ship's engine for the flybys, 6 s loop: a low drone, a turbine whine and the roar of its exhaust."""
    seconds = 6
    n = seconds * SR
    t = np.arange(n) / SR
    drone = filt(saw(48 * t) + 0.5 * saw(72 * t), lambda f: band(f, 30, 350, 2))
    whine = np.sin(2 * np.pi * 1850 * t + 0.4 * np.sin(2 * np.pi * 0.5 * t))
    roar = noise(n, lambda f: band(f, 90, 1600, 1))
    return save("HubShip", 0.6 * drone / drone.std() + 0.12 * whine + 0.5 * roar)


if __name__ == "__main__":
    import os

    os.makedirs(OUT, exist_ok=True)
    print([f() for f in (ambience, core, ping, ship)])
