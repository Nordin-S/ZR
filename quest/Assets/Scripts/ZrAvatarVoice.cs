using UnityEngine;

/// iris's voice (avatar spec, Voice): what she says, spoken as the host's VOICE brings it (Kokoro on the laptop,
/// voice.rs), from her head while she is out, from the orb while she is in, with Unity's built-in 3D panning as the
/// Hub's own sounds (ARCHITECTURE.md, Environment sound). Only the say on her card now is heard: a new say cuts the
/// last one off, and pieces for any other are dropped. Her loudness, eased, is `_ZrVoice` for her heart and the orb.
public class ZrAvatarVoice : MonoBehaviour
{
    // The host's rate (voice.rs RATE); the most it holds ahead (s), far more than a say's 280 characters take.
    const int Rate = 24000, Most = Rate * 40;
    // Full voice up close, falling off linearly to half at the far side of the deck (m); 3D panning only.
    const float Near = 2, Far = 30;
    // Loudness to light: RMS 0.15 (the host speaks at 0.2 where voiced, voice.rs) is full; it comes in fast and goes out slower (a share a
    // second), so the light follows syllables without flicker.
    const float Gain = 6.5f, Attack = 30, Release = 9;
    static readonly int VoiceId = Shader.PropertyToID("_ZrVoice");

    AudioSource source;
    readonly float[] ring = new float[Most];
    readonly object gate = new object();
    int read, count;
    // The say heard now: its id and step; whether its last piece came.
    long id = -1;
    int step = -1;
    bool ended = true, got;
    float rms, level;

    /// Speaking now, or its voice still coming.
    public bool Speaking
    {
        get
        {
            lock (gate)
                return count > 0 || !ended && got;
        }
    }

    /// Some of the expected say's voice has come.
    public bool Heard
    {
        get
        {
            lock (gate)
                return got;
        }
    }

    /// Whether iris is speaking anywhere (the Hub's sound makes room for her).
    public static bool Talking { get; private set; }

    /// Her loudness now, eased, 0-1.
    public float Level => level;

    void Start()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.clip = AudioClip.Create("iris voice", Rate, 1, Rate, true, Fill);
        source.loop = true;
        source.spatialBlend = 1;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = Near;
        source.maxDistance = Far;
        source.dopplerLevel = 0;
        source.Play();
        var desktop = FindFirstObjectByType<ZrDesktop>();
        if (desktop != null)
            desktop.Voice += Piece;
    }

    /// The say (its id, and its step in a plan from 1, 0 on its own) whose voice is heard from now; the last is cut.
    public void Expect(long say, int sayStep)
    {
        lock (gate)
        {
            id = say;
            step = sayStep;
            ended = false;
            got = false;
            count = 0;
        }
    }

    /// Where her voice comes from this frame.
    public void At(Vector3 p) => transform.position = p;

    // VOICE's payload: u64 id, u16 step, u8 last, then s16le PCM.
    void Piece(byte[] p)
    {
        if (p.Length < 11)
            return;
        long pid = (long)System.BitConverter.ToUInt64(p, 0);
        int pstep = System.BitConverter.ToUInt16(p, 8);
        bool last = p[10] != 0;
        lock (gate)
        {
            if (pid != id || pstep != step)
                return;
            int n = (p.Length - 11) / 2;
            for (int i = 0; i < n && count < Most; i++, count++)
                ring[(read + count) % Most] = System.BitConverter.ToInt16(p, 11 + 2 * i) / 32768f;
            got = true;
            if (last)
                ended = true;
        }
    }

    // On the audio thread: what is queued, then silence; how loud this block was.
    void Fill(float[] data)
    {
        float sum = 0;
        int real;
        lock (gate)
        {
            real = Mathf.Min(count, data.Length);
            for (int i = 0; i < real; i++)
            {
                float s = ring[(read + i) % Most];
                data[i] = s;
                sum += s * s;
            }
            read = (read + real) % Most;
            count -= real;
        }
        for (int i = real; i < data.Length; i++)
            data[i] = 0;
        rms = data.Length > 0 ? Mathf.Sqrt(sum / data.Length) : 0;
    }

    void Update()
    {
        float target = Mathf.Clamp01(rms * Gain);
        float k = 1 - Mathf.Exp(-(target > level ? Attack : Release) * Time.deltaTime);
        level = Mathf.Lerp(level, target, k);
        if (level < 0.005f)
            level = 0;
        Shader.SetGlobalFloat(VoiceId, level);
        Talking = Speaking;
        source.volume = ZrSoundLevels.Of(ZrSoundLevels.Kind.Voice);
    }

    void OnDestroy()
    {
        var desktop = FindFirstObjectByType<ZrDesktop>();
        if (desktop != null)
            desktop.Voice -= Piece;
        Shader.SetGlobalFloat(VoiceId, 0);
        Talking = false;
    }
}
