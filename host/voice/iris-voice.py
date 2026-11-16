#!/usr/bin/env python3
"""iris's voice (avatar spec, Voice): Kokoro's af_bella with "the light" on it, the user's pick of 2026-11-14; in
Swedish, kokoro-sv's Klara (Kokoro retrained on Swedish speech, the user's pick of 2026-11-15), as af_bella read
Swedish with an English accent. Each utterance in one voice: Swedish if it reads as Swedish (swedish()).

zr-host starts this once and keeps it warm (the first line after a cold start takes seconds, a warm one ~0.2 s on
the GTX 1660 Ti). stdin: one utterance a line, `<id>\t<text>`. stdout: binary frames, nothing else:

    u64 id, u32 samples, u8 last, then that many s16le mono samples at 24 kHz

one or more per utterance, sentence by sentence so the headset starts on the first while the rest is made; an
utterance that fails ends with an empty last frame. stderr: diagnostics, and `READY` once the model is loaded.

The light: the chorus and echo the user heard in the samples (ffmpeg `chorus=0.6:0.9:40|55:0.25|0.2:0.3|0.4:1.5|2,
aecho=0.8:0.6:45|90:0.25|0.12,highpass=f=120`), done here in numpy so nothing but this process sits between the
model and the wire.
"""
import os
import re
import struct
import sys

RATE = 24000
VOICE = "af_bella"
SWEDISH_VOICE = "Klara"
# Words common in Swedish and rare in English, for telling her Swedish lines from her English ones; å, ä and ö settle
# it alone.
SWEDISH_WORDS = {
    "jag", "du", "och", "är", "det", "att", "inte", "vad", "med", "för", "på", "har", "kan", "vill", "som", "om",
    "ja", "nej", "hej", "men", "eller", "här", "där", "nu", "så", "mig", "dig", "vi", "ni", "den", "ett", "av",
    "till", "från", "också", "bara", "just", "lite", "mycket", "tack", "precis",
}
# Speaking level (RMS where voiced) and the limiter's knee, of full scale.
LOUD, KNEE = 0.2, 0.7


def claim_stdout():
    # Libraries print (torch, spacy, huggingface_hub); one stray byte on fd 1 would garble every frame after it,
    # so the real stdout is kept privately and fd 1 points at stderr (orion's kokoro-speak.py, the same lesson).
    out = os.fdopen(os.dup(1), "wb")
    os.dup2(2, 1)
    sys.stdout = sys.stderr
    return out


def light(x, np):
    """The chorus, the echo and the high-pass, on one sentence; its tails ring out past the end."""
    tail = int(0.15 * RATE)
    x = np.concatenate([x, np.zeros(tail, dtype=np.float32)])
    n = np.arange(len(x))
    t = n / RATE

    def delayed(d):  # x delayed by d samples (an array: fractional, varying), linearly interpolated
        p = n - d
        i = np.floor(p).astype(np.int64)
        f = (p - i).astype(np.float32)
        a = np.where(i >= 0, x[np.clip(i, 0, len(x) - 1)], 0)
        b = np.where(i + 1 >= 0, x[np.clip(i + 1, 0, len(x) - 1)], 0)
        return a * (1 - f) + b * f

    chorus = 0.6 * x
    for delay, decay, speed, depth in ((40, 0.25, 0.3, 1.5), (55, 0.2, 0.4, 2.0)):
        d = (delay + depth * np.sin(2 * np.pi * speed * t)) * RATE / 1000
        chorus = chorus + decay * delayed(d)
    chorus *= 0.9

    echo = 0.8 * chorus
    for delay, decay in ((45, 0.25), (90, 0.12)):
        k = delay * RATE // 1000
        echo[k:] += decay * chorus[:-k]
    echo *= 0.6

    # Second-order Butterworth high-pass at 120 Hz, by its magnitude in the frequency domain (no scipy here;
    # zero-phase, which the ear doesn't tell from the biquad's).
    spectrum = np.fft.rfft(echo)
    f = np.fft.rfftfreq(len(echo), 1 / RATE)
    r = (f / 120.0) ** 2
    spectrum *= r / np.sqrt(1 + r * r)
    y = np.fft.irfft(spectrum, len(echo)).astype(np.float32)
    return loud(y, np)


def loud(y, np):
    """To a speaking level, the same each sentence: Kokoro's own came out at RMS 0.014 (peaks 0.12) and was lost under
    the Hub's ambience on the headset (2026-11-14). RMS over where she is voiced, to LOUD; peaks softly limited."""
    voiced = y[np.abs(y) > 0.1 * float(np.max(np.abs(y)))] if y.size else y
    if voiced.size == 0:
        return y
    y = y * (LOUD / float(np.sqrt(np.mean(voiced**2))))
    # Soft above the knee, so a loud syllable rounds off rather than clips.
    a = np.abs(y)
    over = a > KNEE
    y[over] = np.sign(y[over]) * (KNEE + (1 - KNEE) * np.tanh((a[over] - KNEE) / (1 - KNEE)))
    return y


def swedish(text):
    """Whether a line reads as Swedish: å, ä or ö in it, or Swedish words outnumbering one in five."""
    if re.search(r"[åäöÅÄÖ]", text):
        return True
    words = re.findall(r"[a-zA-Z]+", text.lower())
    return bool(words) and sum(w in SWEDISH_WORDS for w in words) / len(words) > 0.2


def load_swedish():
    """kokoro-sv's Klara, warmed with her own model, on the CPU: on the GPU it wanted 1.6 GB, which with Hyprland,
    NVENC, af_bella and the small LLM there wasn't (2026-11-15). On the CPU, a 6 s line in ~2.5 s. None, said why on
    stderr, when it can't load: then Swedish is read by af_bella as before."""
    try:
        from kokoro_sv import SwedishKokoro

        tts = SwedishKokoro(device="cpu")
        tts.synthesize("Klar.", voice=SWEDISH_VOICE)
        return tts
    except Exception as err:  # noqa: BLE001
        print(f"iris's Swedish voice couldn't load: {err}", file=sys.stderr, flush=True)
        return None


def warm(pipeline):
    """The first call loads the voice and compiles kernels."""
    for _ in pipeline("Ready.", voice=VOICE):
        pass
    return pipeline


def sentences(text):
    """Split at sentence ends so the first one is heard while the next is made."""
    parts = [p.strip() for p in re.split(r"(?<=[.!?…])\s+", text)]
    return [p for p in parts if p]


def frame(out, id, samples, last):
    out.write(struct.pack("<QIB", id, len(samples), 1 if last else 0))
    out.write(samples.tobytes())
    out.flush()


def main():
    out = claim_stdout()
    try:
        import numpy as np
        from kokoro import KPipeline

        device = os.environ.get("ZR_VOICE_DEVICE") or None
        try:
            pipeline = warm(KPipeline(lang_code="a", device=device, repo_id="hexgrad/Kokoro-82M"))
        except Exception as err:  # noqa: BLE001
            # The GPU's 6 GB are shared with Hyprland, NVENC and the small LLM: without room there, the CPU
            # (slower to the first sound, still well under a sentence's length).
            if device == "cpu":
                raise
            print(f"iris's voice on the CPU: {err}", file=sys.stderr, flush=True)
            pipeline = warm(KPipeline(lang_code="a", device="cpu", repo_id="hexgrad/Kokoro-82M"))
    except Exception as err:  # noqa: BLE001 — zr-host logs why and carries on with the card alone
        print(f"iris's voice couldn't load: {err}", file=sys.stderr, flush=True)
        return 1
    sv = load_swedish()
    print("READY", file=sys.stderr, flush=True)

    def english(sentence):
        chunks = []
        for r in pipeline(sentence, voice=VOICE):
            a = r.audio.detach().cpu().numpy() if hasattr(r.audio, "detach") else np.asarray(r.audio)
            chunks.append(np.asarray(a, dtype=np.float32).reshape(-1))
        return np.concatenate(chunks) if chunks else None

    def klara(sentence):
        return np.asarray(sv.synthesize(sentence, voice=SWEDISH_VOICE), dtype=np.float32).reshape(-1)

    for line in sys.stdin:
        id, _, text = line.rstrip("\n").partition("\t")
        try:
            id = int(id)
        except ValueError:
            continue
        try:
            parts = sentences(text)
            speak = klara if sv is not None and swedish(text) else english
            ended = False
            for i, sentence in enumerate(parts):
                said = speak(sentence)
                if said is None or said.size == 0:
                    continue
                y = light(np.nan_to_num(said), np)
                ended = i == len(parts) - 1
                frame(out, id, (np.clip(y, -1, 1) * 32767).astype("<i2"), ended)
            if not ended:
                frame(out, id, np.zeros(0, dtype="<i2"), True)
        except Exception as err:  # noqa: BLE001 — one bad line isn't a reason to lose the warm model
            print(f"iris couldn't say {id}: {err}", file=sys.stderr, flush=True)
            frame(out, id, np.zeros(0, dtype="<i2"), True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
