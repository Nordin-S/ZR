using System.Collections.Generic;
using UnityEngine;

/// The Hub's core in motion (the user's call, 2026-11-03: its rings and surfaces "move in an up and down motion and
/// circular motions"): each ring turns slowly, neighbours the other way round, and rises and falls in a wave running
/// in toward the orb; the holograms over them turn faster and float; the orb drifts up and down while its inner shells
/// and the frames round its chip turn against each other. Slow on purpose: it should read as a machine idling, not
/// spinning. Parts are found by the names art/hub/platform.py gives them (core); the FBX's axis change and scale are
/// taken care of by moving each along its parent's view of world up.
public class ZrCoreMotion : MonoBehaviour
{
    // Per ring, outer to inner: degrees per second (sign is the direction).
    static readonly float[] RingSpin = { 2.5f, -4f, 3.5f, -6f, 5f, -8f, 3f };
    const float RingBob = 0.03f, RingBobPeriod = 9f, RingWave = 0.7f;   // metres, seconds, radians from ring to ring
    static readonly float[] HoloSpin = { 18f, -12f, 8f };
    const float HoloBob = 0.05f, HoloBobPeriod = 7f;
    const float OrbBob = 0.04f, OrbBobPeriod = 7.5f, OrbSpin = 3f;
    // The orb's insides: degrees per second, and the axis in the orb's own frame (Blender's, z up).
    static readonly (string name, float speed, Vector3 axis)[] Inside =
    {
        ("CoreShell1", -9f, Vector3.forward), ("CoreShell2", 13f, Vector3.forward),
        ("CoreFrame0", 22f, new Vector3(1, 1, 0)), ("CoreFrame1", -16f, new Vector3(-1, 1, 1)), ("CoreFrame2", 11f, new Vector3(0, 1, 1)),
    };

    class Part
    {
        public Transform t;
        public Vector3 position, axis, up;
        public Quaternion rotation;
        public float spin, bob, period, phase;
    }

    readonly List<Part> parts = new List<Part>();

    void Start()
    {
        for (int i = 0; i < RingSpin.Length; i++)
        {
            Add(transform.Find("CoreRing" + i), RingSpin[i], RingBob, RingBobPeriod, -i * RingWave);
            // The light pool lies on the centre plate and goes up and down with it.
            if (i == RingSpin.Length - 1)
                Add(transform.Find("RingPool"), RingSpin[i], RingBob, RingBobPeriod, -i * RingWave);
        }
        for (int i = 0; i < HoloSpin.Length; i++)
            Add(transform.Find("Holo" + i), HoloSpin[i], HoloBob, HoloBobPeriod, i * 2.1f);
        var orb = transform.Find("CoreGlass");
        Add(orb, OrbSpin, OrbBob, OrbBobPeriod, 0);
        if (orb != null)
            foreach (var (name, speed, axis) in Inside)
            {
                var p = Add(orb.Find(name), speed, 0, 1, 0);
                if (p != null)
                    p.axis = axis.normalized;
            }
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
        foreach (var p in parts)
        {
            p.t.localRotation = Quaternion.AngleAxis(p.spin * time % 360f, p.axis) * p.rotation;
            if (p.bob > 0)
                p.t.localPosition = p.position + p.up * (p.bob * Mathf.Sin(2 * Mathf.PI * time / p.period + p.phase));
        }
    }
}
