using System.Collections.Generic;
using UnityEngine;

/// The Hub's core in motion (the user's call, 2026-11-03: its rings and surfaces "move in an up and down motion and
/// circular motions"): each ring turns slowly, neighbours the other way round, and rises and falls as one piece with
/// three waves of different strengths running in from the outermost ring toward the orb (2026-11-04: the whole ring,
/// not its surface, so the platform reads as a machine rather than a fluid); the holograms over them turn faster and
/// float; the orb drifts up and down and turns, and the circuit board on its glass turns to face you, following your
/// head slowly, like an eye (zr/Orb: _ZrEye), and its pulses run on this clock (_ZrPulse). Parts are found by the names art/hub/platform.py gives them (core); the FBX's axis change and scale are taken care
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
                rings[i].radius = (outer[i] + outer[i + 1]) / 2;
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

    /// The waves' height at radius r, at time t (metres).
    static float Wave(float r, float t)
    {
        float h = 0;
        foreach (var w in Waves)
            h += w.x * (0.75f + 0.25f * Mathf.Sin(0.2f * t + w.w)) * Mathf.Sin(2 * Mathf.PI / w.y * r + w.z * t + w.w);
        return h * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(CalmInside, FullFrom, r));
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
        float lift = 0;
        int rings = 0;
        foreach (var p in parts)
        {
            p.t.localRotation = Quaternion.AngleAxis(p.spin * time % 360f, p.axis) * p.rotation;
            if (p.radius >= 0)
            {
                float h = Wave(p.radius, time);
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
