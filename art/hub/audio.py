"""The Hub's sounds, generated (no recordings): a Blade Runner-like ambience loop, and the sounds placed around the
deck (ZrHubSound): a hum under each ceiling machine, the beam's buzz, the map's ping, wind at the rails and a ship
passing in the distance.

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


def gusts(n, rate_hz, floor):
    """A smooth random envelope between floor and 1, changing about rate_hz times a second."""
    e = noise(n, lambda f: band(f, 0, rate_hz, 1))
    e = (e - e.min()) / (e.max() - e.min())
    return floor + (1 - floor) * e ** 1.5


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
# Four chords, 24 s each, fading into one another: D minor 9, B flat major 7 #11, G minor 9, A sus4 7. Slow, wide and
# a little unresolved, after the film's Vangelis pads.
CHORDS = [[50, 53, 57, 60, 64], [46, 50, 53, 57, 64], [43, 46, 50, 53, 57], [45, 50, 52, 55, 62]]


def pad(n):
    """Detuned saws, two per note and an octave below the root, under a filter that opens and closes slowly."""
    t = np.arange(n) / n
    slot = 1 / len(CHORDS)
    out = np.zeros((n, 2))
    for i, chord in enumerate(CHORDS):
        # Raised cosines two slots wide, one slot apart: they sum to one all the way round.
        d = (t - (i + 0.5) * slot + 0.5) % 1 - 0.5
        env = np.where(np.abs(d) < slot, 0.5 + 0.5 * np.cos(np.pi * d / slot), 0)
        notes = chord + [chord[0] - 12]
        for j, m in enumerate(notes):
            for cents in (-6, 5):
                f = on_loop(midi(m) * 2 ** (cents / 1200), LOOP)
                v = saw(phase(n, f, wobble=f * 0.002, cycles=7)) * (0.6 if j == len(notes) - 1 else 1)
                out += pan(v * env, (j / (len(notes) - 1)) * 1.2 - 0.6 + cents / 60)
    dark = filt(out, lambda f: band(f, 40, 500, 2))
    bright = filt(out, lambda f: band(f, 40, 1800, 2))
    open_ = slow(n, 3, 0, 1)[:, None]
    return dark * (1 - open_) + bright * open_


def sub(n):
    t = np.arange(n) / SR
    f = on_loop(midi(26), LOOP)  # D1
    x = np.sin(2 * np.pi * f * t) + 0.25 * np.sin(2 * np.pi * 2 * f * t) + 0.3 * np.sin(2 * np.pi * on_loop(midi(33), LOOP) * t)
    return np.stack([x, x], 1) * slow(n, 2, 0.6, 1)[:, None]


def city(n):
    """The city far below: a low rumble with traffic swelling in it."""
    rumble = noise(n, lambda f: band(f, 25, 180, 2), 2)
    traffic = noise(n, lambda f: band(f, 120, 700, 2), 2) * gusts(n, 0.1, 0.3)[:, None]
    return rumble + 0.35 * traffic


def wind(n, channels=2, lo=250, hi=1300, rate=0.08):
    w = noise(n, lambda f: band(f, lo, hi, 2), channels)
    g = gusts(n, rate, 0.25)
    return w * (g[:, None] if channels > 1 else g)


def horns(n):
    """Two ships' horns far off, one each side: low and brassy, with a slight fall in pitch."""
    out = np.zeros((n, 2))
    for start, p, root in [(28.0, -0.8, 33), (70.0, 0.7, 31)]:
        m = int(9 * SR)
        t = np.arange(m) / SR
        env = np.minimum(t / 2.0, 1) * np.where(t < 5, 1, np.exp(-(t - 5) / 1.2))
        x = np.zeros(m)
        for k, (interval, a) in enumerate([(0, 1), (7, 0.7), (12, 0.4)]):
            f = midi(root + interval) * (1 - 0.01 * t / 9)
            x += a * saw(np.cumsum(f) / SR + k * 0.3)
        x = filt(x * env, lambda f: band(f, 40, 450, 2))
        i = int(start * SR)
        seg = pan(x, p)
        idx = (np.arange(m) + i) % n
        out[idx] += seg
    return out


def chimes(n):
    """A few soft, inharmonic bell tones, far away in the reverb."""
    out = np.zeros((n, 2))
    for start, m, p in [(12.0, 74, -0.5), (47.0, 81, 0.4), (83.0, 77, 0.1)]:
        k = int(6 * SR)
        t = np.arange(k) / SR
        x = sum(a * np.sin(2 * np.pi * midi(m) * r * t) * np.exp(-t / d)
                for r, a, d in [(1, 1, 2.0), (2.76, 0.4, 0.9), (5.4, 0.2, 0.4)])
        x *= np.minimum(t / 0.01, 1)
        idx = (np.arange(k) + int(start * SR)) % n
        out[idx] += pan(x, p)
    return out


def ambience():
    n = int(LOOP * SR)
    p = pad(n)
    h = horns(n)
    c = chimes(n)
    # A faint hiss of distant rain over the city: the air a drone this dark needs on headphones.
    air = noise(n, lambda f: band(f, 2500, 9000, 1), 2) * gusts(n, 0.05, 0.5)[:, None]
    dry = 0.5 * p / p.std() + 0.4 * sub(n) / 0.7 + 0.22 * city(n) + 0.12 * wind(n) + 0.03 * air
    wet = reverb(0.6 * p / p.std() + 0.9 * h / h.std() + 0.25 * c / c.std(), 7.0, 1200)
    return save("HubAmbience", dry + 1.6 * wet)


# --- placed sounds ----------------------------------------------------------------------------------------------


def machine():
    """Mains hum and a fan, 8 s."""
    seconds = 8
    n = seconds * SR
    t = np.arange(n) / SR
    hum = sum(a * np.sin(2 * np.pi * 60 * h * t + rnd.uniform(0, 6.3)) for h, a in
              enumerate([1, 0.5, 0.35, 0.2, 0.12, 0.08], 1))
    buzz = filt(np.sign(np.sin(2 * np.pi * 120 * t)), lambda f: band(f, 100, 1500, 1))
    fan = noise(n, lambda f: band(f, 180, 900, 2)) * (1 + 0.25 * np.sin(2 * np.pi * 24 * t))
    return save("HubMachine", 0.6 * hum / hum.std() + 0.08 * buzz / buzz.std() + 0.45 * fan)


def beam():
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
    return save("HubBeam", 0.7 * low / low.std() + 0.18 * shimmer + 0.15 * crackle / crackle.std())


def ping():
    """The map's sweep: a soft sonar ping with its echo, one shot of 4 s."""
    n = 4 * SR
    t = np.arange(n) / SR
    f = midi(86)  # D6
    x = (np.sin(2 * np.pi * f * t) + 0.25 * np.sin(2 * np.pi * 2 * f * t) * np.exp(-t / 0.1)) * np.exp(-t / 0.35)
    x *= np.minimum(t / 0.004, 1)
    x[int(1.6 * SR):] = 0
    wet = reverb(x, 2.5, 3000)
    return save("HubPing", (0.8 * x + 0.5 * wet.mean(1) / np.abs(wet).max() * np.abs(x).max()))


def rail_wind():
    """Wind over the rail, gustier and brighter than the ambience's, 16 s, mono."""
    return save("HubWind", wind(16 * SR, 1, 400, 2600, 0.25))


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
    print([f() for f in (ambience, machine, beam, ping, rail_wind, ship)])
