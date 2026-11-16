using System.Collections.Generic;
using UnityEngine;

/// The Hub's core in motion (the user's call, 2026-11-03: its rings and surfaces "move in an up and down motion and
/// circular motions"): each ring turns slowly, neighbours the other way round, and rises and falls as one piece with
/// three waves of different strengths running in from the outermost ring toward the orb (2026-11-04: the whole ring,
/// not its surface, so the platform reads as a machine rather than a fluid); the holograms over them turn faster and
/// float; the orb drifts up and down and turns, and the circuit board on its glass turns to face you, following your
/// head slowly, like an eye (zr/Orb: _ZrEye), and its pulses run on this clock (_ZrPulse).
/// The rings as the orb's body (the user, 2026-11-14): at rest the waves are subtle; while Claude or the local model
/// works on a request (Work) each ring trembles, small and fast, as if humming with the computation; while iris speaks
/// her voice runs out from the orb across the rings as an equaliser, each ring lifted by one of her voice's bands as it
/// was a moment ago, the delay growing with its radius, so the sound reads as radiating out. Parts are found by the names art/hub/platform.py gives them (core); the FBX's axis change and scale are taken care
/// of by moving each along its parent's view of world up.
public class ZrCoreMotion : MonoBehaviour
{
    // The rings, outer to inner (art/hub/platform.py RING_COUNT): each turns 2 to 8 degrees a second, neighbours the
    // other way round.
    const int RingCount = 36;

    static float RingSpin(int i) => (i % 2 == 0 ? 1 : -1) * (2f + 6f * Mathf.Repeat(Mathf.Sin(i * 12.9898f) * 43758.55f, 1f));

    // The waves: (strength m, wavelength m, speed rad/s, phase), each strength swelling and fading slowly. Running
    // inward, since the phase grows with the radius and with time. Strong and quick enough to read (the user, the
    // same day: at a third of this it was hard to tell anything was happening).
    static readonly Vector4[] Waves =
    {
        new Vector4(0.035f, 1.2f, 1.8f, 0), new Vector4(0.02f, 0.75f, 1.2f, 1.7f), new Vector4(0.012f, 1.8f, 0.8f, 4.1f),
    };
    // Much subtler at rest (the user, 2026-11-14): this share of the waves above.
    const float Calm = 0.3f;
    // Working: each ring's tremble (m), two frequencies (Hz) under the headset's 72 Hz frame so they don't alias,
    // swelling and easing on a noise of its own (Hz) like bursts of computation; on and off over Settle (s).
    const float Tremble = 0.007f, TrembleFast = 19, TrembleSlow = 11.5f, TrembleBursts = 2.5f, Settle = 0.35f;
    // Speaking: the most a band lifts a ring (m), near the orb and at the outer edge; how fast her voice runs out
    // across the rings (m/s); its history, sampled at HistoryRate, long enough to cross them.
    const float VoiceLift = 0.06f, VoiceLiftEdge = 0.025f, VoiceSpeed = 3, HistoryRate = 60;
    const int History = 128;
    // The orb's own plate stays still; the rings' trembling and voice are full from the next ring out (m).
    const float BodyFrom = 0.45f, BodyFull = 0.6f;
    const float RingOuter = 2.85f;
    // Still on the orb's plate, full strength from about a metre out (metres from the centre).
    const float CalmInside = 0.45f, FullFrom = 1.1f;

    static readonly float[] HoloSpin = { 18f, -12f, 8f };
    const float HoloBob = 0.05f, HoloBobPeriod = 7f;
    const float OrbBob = 0.04f, OrbBobPeriod = 7.5f, OrbSpin = 3f;
    // How slowly the orb's board follows the eye: the time to make up most of the way (seconds).
    const float EyeFollow = 0.6f;
    static readonly int EyeId = Shader.PropertyToID("_ZrEye"), PulseId = Shader.PropertyToID("_ZrPulse");
    Vector3 eye;
    bool eyeSet;
    float pulseRate;

    /// The orb's pulses (zr/Orb: _ZrPulse), counted here rather than on the shader's own clock so that ZrHubSound's
    /// tick lands on them: the fraction of the current pulse run, 0 to 1.
    public float Pulse { get; private set; }
    /// How much faster than the material's rate the pulses run: Claude at work runs them faster (ZrOrbPresence).
    public float PulseSpeed { get; set; } = 1;
    /// Ends the pulse running now, so none shows until the next: the user interrupted Claude (ZrOrbPresence).
    public void CutPulse() => Pulse = 0;
    /// How much quicker than EyeFollow the board turns to the eye: the user near, it attends (ZrOrbPresence).
    public float EyeFollowSpeed { get; set; } = 1;
    /// How much Claude or the local model is working on a request, 0-1: the rings tremble (ZrOrbPresence).
    public float Work { get; set; }
    float work;
    readonly Vector3[] history = new Vector3[History];
    int historyAt;
    float historyTime;
    /// How fast the waves lift the rings, on average over the rings (m/s), for the sound of their machinery.
    public float RingSpeed { get; private set; }

    class Part
    {
        public Transform t;
        public Vector3 position, axis, up;
        public Quaternion rotation;
        public float spin, bob, period, phase;
        // A ring's middle radius (metres), which the waves lift it by; negative for the other parts.
        public float radius = -1;
        public float height;
        // A ring's band of her voice (0 low, 1 middle, 2 high), how much of it, and its tremble's phase.
        public int band;
        public float share, tremblePhase;
    }

    readonly List<Part> parts = new List<Part>();

    void Start()
    {
        // Each ring's outer radius is half its bounds' width (round, whatever its turn), its inner the next one's outer.
        var outer = new float[RingCount + 1];
        var rings = new Part[RingCount];
        for (int i = 0; i < RingCount; i++)
        {
            rings[i] = Add(transform.Find("CoreRing" + i), RingSpin(i), 0, 1, 0);
            if (rings[i] != null)
                outer[i] = rings[i].t.GetComponent<Renderer>().bounds.extents.x;
        }
        for (int i = 0; i < RingCount; i++)
            if (rings[i] != null)
            {
                rings[i].radius = (outer[i] + outer[i + 1]) / 2;
                // Neighbours on different bands, as an equaliser's bars, each at its own height.
                rings[i].band = (int)(Hash(i * 3.17f) * 3);
                rings[i].share = 0.6f + 0.4f * Hash(i * 5.31f + 2);
                rings[i].tremblePhase = Hash(i * 7.77f + 4) * 100;
            }
        for (int i = 0; i < HoloSpin.Length; i++)
            Add(transform.Find("Holo" + i), HoloSpin[i], HoloBob, HoloBobPeriod, i * 2.1f);
        var glass = transform.Find("CoreGlass");
        Add(glass, OrbSpin, OrbBob, OrbBobPeriod, 0);
        if (glass != null)
        {
            pulseRate = glass.GetComponent<Renderer>().sharedMaterial.GetFloat("_Pulse");
            gameObject.AddComponent<ZrOrbPresence>().Init(this, glass.GetComponent<Renderer>());
        }
    }

    void OnDisable()
    {
        // Back to each camera's own position, as in the editor.
        Shader.SetGlobalVector(EyeId, Vector4.zero);
        Shader.SetGlobalFloat(PulseId, 0);
        eyeSet = false;
    }

    static float Hash(float x) => Mathf.Repeat(Mathf.Sin(x * 12.9898f) * 43758.55f, 1f);

    /// Her voice's bands as they were `ago` seconds back.
    Vector3 Heard(float ago)
    {
        float k = Mathf.Clamp(ago * HistoryRate, 0, History - 2);
        int a = (int)k;
        return Vector3.Lerp(history[(historyAt - a + History) % History], history[(historyAt - a - 1 + History) % History], k - a);
    }

    /// A ring's working and speaking on top of the waves (metres).
    float Body(Part p, float t)
    {
        float body = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(BodyFrom, BodyFull, p.radius));
        if (body <= 0)
            return 0;
        float h = 0;
        if (work > 0.001f)
        {
            float burst = 0.5f + Mathf.PerlinNoise(t * TrembleBursts, p.tremblePhase);
            h += work * Tremble * burst * (0.6f * Mathf.Sin(2 * Mathf.PI * TrembleFast * t + p.tremblePhase)
                                           + 0.4f * Mathf.Sin(2 * Mathf.PI * TrembleSlow * t + p.tremblePhase * 1.7f));
        }
        float lift = Mathf.Lerp(VoiceLift, VoiceLiftEdge, Mathf.InverseLerp(BodyFrom, RingOuter, p.radius));
        h += Heard((p.radius - BodyFrom) / VoiceSpeed)[p.band] * p.share * lift;
        return h * body;
    }

    /// The waves' height at radius r, at time t (metres).
    static float Wave(float r, float t)
    {
        float h = 0;
        foreach (var w in Waves)
            h += w.x * (0.75f + 0.25f * Mathf.Sin(0.2f * t + w.w)) * Mathf.Sin(2 * Mathf.PI / w.y * r + w.z * t + w.w);
        return Calm * h * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(CalmInside, FullFrom, r));
    }

    Part Add(Transform t, float spin, float bob, float period, float phase)
    {
        if (t == null)
            return null;
        var parent = t.parent;
        var p = new Part
        {
            t = t, position = t.localPosition, rotation = t.localRotation, spin = spin, bob = bob, period = period, phase = phase,
            axis = parent.InverseTransformDirection(Vector3.up),
            // World metres in the parent's units (the FBX's parts are scaled by 100).
            up = parent.InverseTransformVector(Vector3.up),
        };
        parts.Add(p);
        return p;
    }

    void Update()
    {
        float time = Time.time;
        work = Mathf.Lerp(work, Mathf.Clamp01(Work), 1 - Mathf.Exp(-Time.deltaTime / Settle));
        while (historyTime + 1 / HistoryRate <= time)
        {
            historyTime = historyTime == 0 ? time : historyTime + 1 / HistoryRate;
            historyAt = (historyAt + 1) % History;
            history[historyAt] = ZrAvatarVoice.Bands;
        }
        float lift = 0;
        int rings = 0;
        foreach (var p in parts)
        {
            p.t.localRotation = Quaternion.AngleAxis(p.spin * time % 360f, p.axis) * p.rotation;
            if (p.radius >= 0)
            {
                float h = Wave(p.radius, time) + Body(p, time);
                lift += Mathf.Abs(h - p.height);
                rings++;
                p.height = h;
                p.t.localPosition = p.position + p.up * h;
            }
            else if (p.bob > 0)
                p.t.localPosition = p.position + p.up * (p.bob * Mathf.Sin(2 * Mathf.PI * time / p.period + p.phase));
        }
        if (rings > 0 && Time.deltaTime > 0)
            RingSpeed = lift / rings / Time.deltaTime;
        Pulse = Mathf.Repeat(Pulse + Time.deltaTime * pulseRate * PulseSpeed, 1);
        Shader.SetGlobalFloat(PulseId, Pulse);

        // The centre eye, the same for both eyes, so the board is where both see it.
        var cam = Camera.main;
        if (cam != null)
        {
            var at = cam.transform.position;
            eye = eyeSet ? Vector3.Lerp(eye, at, 1 - Mathf.Exp(-Time.deltaTime * EyeFollowSpeed / EyeFollow)) : at;
            eyeSet = true;
            Shader.SetGlobalVector(EyeId, new Vector4(eye.x, eye.y, eye.z, 1));
        }
    }
}
