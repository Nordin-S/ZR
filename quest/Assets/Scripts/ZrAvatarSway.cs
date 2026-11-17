using UnityEngine;

/// iris's arms alive (2026-11-17, the user: her arms look stiff, and not only gliding). Her captured idles hold them all
/// but still: over the 19 s idle her Arm Down-Up muscle moves 0.02 of its range, under a degree, and her elbows about a
/// degree; floating, her pose layer holds them fixed. Over whatever the clip and IK make of them, each frame:
/// - each arm hangs from its shoulder as a damped pendulum pushed by how the shoulder moves, so it lags as her body
///   sets off, swings past as she stops and out as she turns (follow-through, overlapping action);
/// - she breathes through them and they drift on slow noise, elbows and wrists too, the two arms never in step
///   (micro-movement, broken symmetry).
/// Only as much as an arm hangs (a gesture's raised or folded arms keep the clip's), and never inward past Inward:
/// her hands were in her thighs before ZrAvatarImport widened her arms' range. On the Animator's object, after its IK;
/// ZrAvatar adds it, and holds her right arm out of it while she points (ZrAvatarLook).
// After ZrAvatarLook's bend of her chest, so it swings her arms from where they hang.
[DefaultExecutionOrder(100)]
public class ZrAvatarSway : MonoBehaviour
{
    /// How much of this her right arm takes: 0 while she points.
    public float right = 1;

    // The pendulum: its length (m) under real gravity (0.79 Hz, an arm's own), how damped (the arm's tone), its widest
    // swing (radians), and the shoulder's acceleration eased over Smooth s (frame-to-frame differences are noisy).
    const float G = 9.81f, Length = 0.4f, Damping = 0.3f, Most = 0.35f, Smooth = 0.05f;
    // A shoulder moved further than this (m) in a frame was put there (rezzed, a new place), not moved.
    const float Jump = 0.25f;
    // Breathing: every BreathEvery s, the arms out and forward by up to Breath degrees, the right a little behind.
    const float BreathEvery = 4.2f, Breath = 1.2f, BreathLag = 0.6f;
    // Slow drift (degrees, Hz): the upper arm, the elbow's bend, the wrist.
    const float Drift = 1.6f, DriftHz = 0.12f, Elbow = 2.5f, ElbowHz = 0.1f, Wrist = 3.5f, WristHz = 0.15f;
    // An arm hangs fully when its upper arm is within HangFull of straight down (cosine), not at all past HangNone.
    const float HangFull = 0.9f, HangNone = 0.6f;
    // The most (degrees) an arm may come in toward her body.
    const float Inward = 0.5f;

    class Arm
    {
        public Transform upper, lower, hand;
        public Vector3 swing, rate, last, velocity, accel;
        public bool started;
        public float seed;
    }

    Arm left, rightArm;

    void Awake()
    {
        var animator = GetComponent<Animator>();
        Arm Of(HumanBodyBones u, HumanBodyBones l, HumanBodyBones h, float seed)
        {
            var a = new Arm
            {
                upper = animator.GetBoneTransform(u), lower = animator.GetBoneTransform(l),
                hand = animator.GetBoneTransform(h), seed = seed,
            };
            return a.upper != null && a.lower != null && a.hand != null ? a : null;
        }
        left = Of(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, 11.3f);
        rightArm = Of(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 47.9f);
    }

    void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (left == null || rightArm == null || dt <= 0)
            return;
        Vector3 mid = (left.upper.position + rightArm.upper.position) / 2;
        Vector3 forward = Flat(transform.forward).normalized;
        Move(left, mid, forward, 1, 0, dt);
        Move(rightArm, mid, forward, right, BreathLag, dt);
    }

    void Move(Arm a, Vector3 mid, Vector3 forward, float weight, float breathLag, float dt)
    {
        // The pendulum, in the pivot's frame: the hand pushed opposite the shoulder's acceleration.
        Vector3 p = a.upper.position;
        if (!a.started || (p - a.last).magnitude > Jump)
        {
            a.started = true;
            a.last = p;
            a.velocity = a.accel = Vector3.zero;
        }
        Vector3 v = (p - a.last) / dt;
        a.accel = Vector3.Lerp(a.accel, (v - a.velocity) / dt, 1 - Mathf.Exp(-dt / Smooth));
        a.velocity = v;
        a.last = p;
        float w = Mathf.Sqrt(G / Length);
        a.rate += (-w * w * a.swing - 2 * Damping * w * a.rate - Flat(a.accel) / Length) * dt;
        a.swing += a.rate * dt;
        if (a.swing.magnitude > Most)
        {
            a.swing = a.swing.normalized * Most;
            a.rate = Vector3.zero;
        }
        if (weight <= 0)
            return;

        Vector3 upperDir = (a.lower.position - a.upper.position).normalized;
        float hang = Mathf.InverseLerp(HangNone, HangFull, Vector3.Dot(upperDir, Vector3.down)) * weight;
        Vector3 outward = Flat(p - mid).normalized;
        float t = Time.time;
        // Breathing only opens the arms (its trough is rest), so it never brings them in.
        float breath = (1 - Mathf.Cos(2 * Mathf.PI * (t / BreathEvery - breathLag * 0.1f))) / 2 * Breath;
        Vector3 drift = (outward * Noise(t * DriftHz, a.seed) + forward * Noise(t * DriftHz, a.seed + 3.1f)) * Drift;
        Vector3 lean = a.swing * Mathf.Rad2Deg + (outward * 0.6f + forward * 0.4f) * breath + drift;
        // Not into her thighs.
        float inward = -Vector3.Dot(lean, outward);
        if (inward > Inward)
            lean += outward * (inward - Inward);
        lean *= hang;
        if (lean.sqrMagnitude > 1e-6f)
            a.upper.rotation = Quaternion.AngleAxis(lean.magnitude, Vector3.Cross(upperDir, lean).normalized) * a.upper.rotation;

        // The elbow bends and the wrist turns a little on noise of their own.
        Vector3 upper2 = (a.lower.position - a.upper.position).normalized, fore = (a.hand.position - a.lower.position).normalized;
        Vector3 hinge = Vector3.Cross(upper2, fore);
        if (hinge.sqrMagnitude < 0.0025f)
            hinge = Vector3.Cross(upper2, forward);
        a.lower.rotation = Quaternion.AngleAxis(Noise(t * ElbowHz, a.seed + 7.7f) * Elbow * hang, hinge.normalized) * a.lower.rotation;
        Vector3 across = Vector3.Cross(fore, Vector3.up);
        if (across.sqrMagnitude > 1e-4f)
            a.hand.rotation = Quaternion.AngleAxis(Noise(t * WristHz, a.seed + 13.3f) * Wrist * hang, across.normalized) * a.hand.rotation;
    }

    // Smooth noise from -1 to 1.
    static float Noise(float x, float seed) => Mathf.PerlinNoise(x, seed) * 2 - 1;

    static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0, v.z);
}
