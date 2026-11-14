using UnityEngine;

/// The Hub's sound (art/hub/audio.py makes the clips): a deep-space hum all around, and each of the platform's machines
/// heard where it is: the orb's glassy hum, and a tick each time a pulse of light leaves its chip; the core rings'
/// machinery, louder and higher the faster their waves lift them; the force field's electric hum, on the field where
/// it is nearest you; the wormhole's rumble overhead. Nothing from outside: in space nothing carries a sound to the
/// deck, so the meteors and shooting stars pass silently (the user's call, 2026-11-03). It ducks while the desktop
/// plays media, whose sound comes from the laptop, not the headset, and a little while iris speaks (ZrAvatarVoice), so
/// she is heard over it.
public class ZrHubSound : MonoBehaviour
{
    public AudioClip ambience, orb, tick, rings, field, wormhole;
    [Range(0, 1)] public float duck = 0.35f;
    // Under her voice: less than for media, and quicker in and out (s for the whole way), as she speaks in bursts.
    const float VoiceDuck = 0.55f, VoiceRamp = 0.3f;

    // Heights over the deck (art/hub/platform.py): the orb (CORE_Z), the rings' tops, a little up the wormhole's
    // throat (WORMHOLE_Z 8.3, its mouth).
    const float OrbHeight = 1.0f, RingHeight = -0.1f, WormholeHeight = 12f;
    // The force field's six sides, measured from its mesh (PlatformField): how far each is from the centre, and half
    // its length between the pillars; the heights the sound runs along, the deck to its knee.
    const float FieldIn = 8.2f, FieldHalf = 3.9f, FieldLow = 0.2f, FieldHigh = 4.9f;
    // When a pulse leaves the chip: zr/Orb's front is at the centre a seventh of the way through each run.
    const float PulseLeaves = 0.2f / 1.4f;
    // The rings' speed (m/s, ZrCoreMotion.RingSpeed) from quiet to full; between them the waves swell and fade.
    const float RingsQuiet = 0.015f, RingsFull = 0.04f;

    AudioSource[] sources;
    float[] levels;
    AudioSource ticker, machinery, fieldHum;
    float machineryPitch, ringsActive;
    ZrDesktop desktop;
    ZrCoreMotion core;
    float gain = 1, pulse;

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
        core = FindFirstObjectByType<ZrCoreMotion>();
        sources = new[]
        {
            Add("Ambience", ambience, Vector3.zero, 0.5f, 0, 0),
            Add("Orb", orb, Vector3.up * OrbHeight, 0.3f, 0.8f, 6),
            ticker = Add("Tick", tick, Vector3.up * OrbHeight, 0.2f, 0.6f, 6, false),
            machinery = Add("Rings", rings, Vector3.up * RingHeight, 0.3f, 1.5f, 8),
            // Full level from 1.5 m: the walk area (6.8 m) keeps the eyes at least ~1.4 m from the field. Heard
            // from 7 m, about halfway in to the core (the user, 2026-11-04: the walls too quiet at 0.35, 0.5-4 m).
            fieldHum = Add("Field", field, new Vector3(0, 1, FieldIn), 0.8f, 1.5f, 7),
            Add("Wormhole", wormhole, Vector3.up * WormholeHeight, 0.5f, 8, 40),
        };
        levels = new float[sources.Length];
        for (int i = 0; i < sources.Length; i++)
            levels[i] = sources[i].volume;
        machineryPitch = machinery.pitch;
        if (core != null)
            pulse = core.Pulse;
    }

    /// A source at `at` (local); `far` 0 makes it the same in both ears wherever the user stands. Loops start at a
    /// random point and slightly off pitch, so the copies don't sound as one.
    AudioSource Add(string name, AudioClip clip, Vector3 at, float volume, float near, float far, bool loop = true)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.localPosition = at;
        var s = go.AddComponent<AudioSource>();
        s.clip = clip;
        s.volume = volume;
        s.loop = loop;
        s.playOnAwake = false;
        // Nothing here moves fast enough to bend in pitch, and with Doppler a teleport would bend all of them.
        s.dopplerLevel = 0;
        if (far > 0)
        {
            s.spatialBlend = 1;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = near;
            s.maxDistance = far;
        }
        if (loop)
        {
            s.pitch = Random.Range(0.97f, 1.03f);
            s.time = Random.Range(0, clip.length);
            s.Play();
        }
        return s;
    }

    void Update()
    {
        bool playing = desktop != null && desktop.MediaPlaying;
        float to = Mathf.Min(playing ? duck : 1, ZrAvatarVoice.Talking ? VoiceDuck : 1);
        gain = Mathf.MoveTowards(gain, to, Time.deltaTime / (to < gain && ZrAvatarVoice.Talking || gain < to && !playing ? VoiceRamp : 1.5f));
        for (int i = 0; i < sources.Length; i++)
            sources[i].volume = levels[i] * gain * ZrSoundLevels.Of(ZrSoundLevels.Kind.Environment);

        if (core != null)
        {
            // Crossing PulseLeaves, the wrap round from 1 to 0 included.
            float now = core.Pulse;
            if (now < pulse ? (pulse < PulseLeaves || now >= PulseLeaves) : (pulse < PulseLeaves && now >= PulseLeaves))
                ticker.Play();
            pulse = now;

            // Smoothed over half a second: the speed is a frame's difference, and the first is a jump.
            float active = Mathf.InverseLerp(RingsQuiet, RingsFull, core.RingSpeed);
            ringsActive = Mathf.Lerp(ringsActive, active, 1 - Mathf.Exp(-Time.deltaTime / 0.5f));
            machinery.volume *= 0.35f + 0.65f * ringsActive;
            machinery.pitch = machineryPitch * (0.85f + 0.3f * ringsActive);
        }

        var cam = Camera.main;
        if (cam != null)
            fieldHum.transform.localPosition = NearestOnField(transform.InverseTransformPoint(cam.transform.position));
    }

    /// The point of the force field nearest p (local): on the side it faces (sides face 30 + 60k degrees round from
    /// +x), along that side as far as its pillars.
    static Vector3 NearestOnField(Vector3 p)
    {
        float a = Mathf.Atan2(p.z, p.x) * Mathf.Rad2Deg;
        float side = (Mathf.Round((a - 30) / 60) * 60 + 30) * Mathf.Deg2Rad;
        var n = new Vector3(Mathf.Cos(side), 0, Mathf.Sin(side));
        var along = new Vector3(-n.z, 0, n.x);
        float s = Mathf.Clamp(Vector3.Dot(p, along), -FieldHalf, FieldHalf);
        return n * FieldIn + along * s + Vector3.up * Mathf.Clamp(p.y, FieldLow, FieldHigh);
    }
}
