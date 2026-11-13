"""iris's sounds, generated (no recordings), as the Hub's are (art/hub/audio.py): her rezzing out of the core and
dissolving back into it (ZrAvatar plays them where she stands). Timed to her rez: out 1.4 s, back 1 s.

- rez: a breath of light rising (band-passed noise sweeping up), a shimmering amber chord gliding up into tune, glassy
  sparks thickening as she builds, and a soft bell as she is whole; a short reverb tail.
- derez: the bell first, softer, then the chord gliding down out of tune, sparks thinning, the breath falling away.

    python3 -I art/avatar/audio.py
"""
import wave

import numpy as np

REPO = "/home/naqstt/Work/repos/zr"
OUT = REPO + "/quest/Assets/Avatar"
SR = 48000
REZ, DEREZ = 1.4, 1.0
rnd = np.random.default_rng(5)
# An open amber chord (A, E, A, C#, E), a little detuned pairs for shimmer.
CHORD = [220.0, 329.6, 440.0, 554.4, 659.3]


def save(name, x):
    x = x / np.abs(x).max() * 10 ** (-1 / 20)
    pcm = np.round(x * 32767).astype("<i2")
    with wave.open(f"{OUT}/{name}.wav", "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())


def sweep_noise(n, lo, hi, width=0.6):
    """White noise through a band-pass whose centre glides from lo to hi (Hz), in blocks with crossfades."""
    out = np.zeros(n)
    block = 2048
    hop = block // 2
    win = np.hanning(block)
    f = np.fft.rfftfreq(block, 1 / SR)
    for s in range(0, n, hop):
        k = min(s / max(n - 1, 1), 1)
        c = lo * (hi / lo) ** k
        gain = np.exp(-0.5 * (np.log(np.maximum(f, 1) / c) / width) ** 2)
        seg = np.fft.irfft(np.fft.rfft(rnd.standard_normal(block)) * gain, block) * win
        e = min(s + block, n)
        out[s:e] += seg[:e - s]
    return out


def chord(t, glide):
    """The chord at times t, each partial's pitch scaled by glide(t), shimmering (a detuned twin, a slow tremolo)."""
    x = np.zeros_like(t)
    dt = 1 / SR
    for i, f in enumerate(CHORD):
        for detune in (1.0, 1.004):
            phase = np.cumsum(2 * np.pi * f * detune * glide(t)) * dt
            x += np.sin(phase) / (1 + 0.4 * i)
    return x * (0.8 + 0.2 * np.sin(2 * np.pi * 7 * t))


def sparks(n, density):
    """Short glassy pings at random, `density(t)` per second."""
    x = np.zeros(n)
    t = 0.0
    while t < n / SR:
        t += rnd.exponential(1 / max(density(t), 1e-3))
        s = int(t * SR)
        if s >= n:
            break
        f = rnd.uniform(2500, 6000)
        m = min(int(0.05 * SR), n - s)
        tt = np.arange(m) / SR
        x[s:s + m] += np.sin(2 * np.pi * f * tt) * np.exp(-tt * 90) * rnd.uniform(0.3, 1)
    return x


def bell(n, at, level):
    """A soft glass bell struck at `at` s: inharmonic partials, the higher dying first."""
    x = np.zeros(n)
    s = int(at * SR)
    tt = np.arange(n - s) / SR
    for ratio, amp, decay in ((1, 1, 2.5), (2.76, 0.5, 4), (5.4, 0.25, 7), (8.93, 0.12, 11)):
        x[s:] += amp * np.sin(2 * np.pi * 880 * ratio * tt) * np.exp(-tt * decay)
    attack = np.minimum(tt / 0.004, 1)
    x[s:] *= attack
    return x * level


def reverb(x, seconds=0.9):
    m = int(seconds * SR)
    tt = np.arange(m) / SR
    ir = rnd.standard_normal(m) * np.exp(-tt * 6)
    ir[0] = 0
    wet = np.fft.irfft(np.fft.rfft(x, len(x) + m) * np.fft.rfft(ir, len(x) + m))[:len(x)]
    return x + 0.25 * wet / np.abs(wet).max() * np.abs(x).max()


def rez():
    n = int((REZ + 1.2) * SR)
    t = np.arange(n) / SR
    k = np.clip(t / REZ, 0, 1)
    swell = np.where(t < REZ, k ** 1.5, np.exp(-(t - REZ) * 5))
    breath = sweep_noise(n, 250, 5000) * swell
    tune = chord(t, lambda t: 0.75 + 0.25 * np.clip(t / REZ, 0, 1) ** 0.6) * np.where(t < REZ, k, np.exp(-(t - REZ) * 3))
    spark = sparks(n, lambda t: 4 + 30 * min(t / REZ, 1) if t < REZ else 0.5)
    x = 0.35 * breath / np.abs(breath).max() + 0.4 * tune / np.abs(tune).max() + 0.25 * spark + bell(n, REZ, 0.5)
    x *= np.minimum(t / 0.05, 1)
    return reverb(x)


def derez():
    n = int((DEREZ + 0.8) * SR)
    t = np.arange(n) / SR
    k = np.clip(t / DEREZ, 0, 1)
    fade = (1 - k) ** 1.2
    breath = sweep_noise(n, 4000, 200) * fade
    tune = chord(t, lambda t: 1 - 0.3 * np.clip(t / DEREZ, 0, 1) ** 1.4) * fade
    spark = sparks(n, lambda t: max(30 * (1 - t / DEREZ), 0.1))
    x = 0.35 * breath / np.abs(breath).max() + 0.4 * tune / np.abs(tune).max() + 0.25 * spark + bell(n, 0.0, 0.3)
    return reverb(x)


if __name__ == "__main__":
    save("rez", rez())
    save("derez", derez())
    print(f"audio: rez, derez into {OUT}")
