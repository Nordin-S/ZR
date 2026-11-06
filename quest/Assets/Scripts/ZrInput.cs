using UnityEngine;

/// The right side's input this frame, from whichever drives it: the right controller, or the tracked right hand's
/// pinch ray (spec: Hands and Wrist Hub, Hands). Panels and the hand menu read this rather than the controller, so
/// hands feed the same InputModes steps the controller does. A connected controller wins; switching first ends the
/// side's gesture with every button up.
///
/// Also fades the drawn hands in and out with their tracking confidence, and gives the pinch its feedback (the ring
/// round the dot, a tick on click), since a hand has no haptics.
[DefaultExecutionOrder(-10)] // before the panels and the hand menu read it
public class ZrInput : MonoBehaviour
{
    public enum Source { Controller, Hand }

    /// What drives the right side this frame.
    public static Source Current { get; private set; } = Source.Controller;
    public static bool IsHand => Current == Source.Hand;
    /// Whether there is a ray at all; without one nothing is pointed at.
    public static bool HasRay { get; private set; }
    /// The ray's origin and direction (forward). With a hand, frozen while a pinch closes and briefly while
    /// tracking is lost.
    public static Pose Aim { get; private set; }
    public static Ray Ray => new Ray(Aim.position, Aim.forward);
    /// Window buttons as pressed now (InputModes.Left | Right | Middle).
    public static int Buttons { get; private set; }
    public static bool Grip { get; private set; }
    /// B, or a hand that stopped driving input.
    public static bool Release { get; private set; }
    /// Left pressed this frame.
    public static bool Pressed { get; private set; }
    /// The right stick, with a dead zone; zero with a hand.
    public static Vector2 Stick { get; private set; }
    /// Wheel units (1/120 notch) a hand scrolled this frame; positive is up.
    public static int Scroll { get; private set; }

    // A hand at full opacity takes this long to fade out or in.
    const float FadeSeconds = 0.15f;

    static ZrInput instance;

    OVRCameraRig rig;
    OVRHand rightHand;
    OVRSkeleton rightSkeleton;
    readonly OVRHand[] hands = new OVRHand[2];
    readonly SkinnedMeshRenderer[] handRenderers = new SkinnedMeshRenderer[2];
    readonly float[] fade = new float[2];
    MaterialPropertyBlock block;
    static readonly int FadeId = Shader.PropertyToID("_Fade");

    readonly HandGestures gestures = new HandGestures();
    Source last = Source.Controller;
    Pose frozen, lastGood;
    bool wasFrozen;
    int lastButtons;
    float lostSince = -1;
    AudioSource tick;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr input").AddComponent<ZrInput>();

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            Debug.LogWarning("zr: input has no OVRCameraRig");
            enabled = false;
            return;
        }
        foreach (var hand in FindObjectsByType<OVRHand>(FindObjectsSortMode.None))
        {
            int side = hand.GetHand() == OVRPlugin.Hand.HandRight ? 1 : 0;
            hands[side] = hand;
            handRenderers[side] = hand.GetComponent<SkinnedMeshRenderer>();
            if (side == 1)
            {
                rightHand = hand;
                rightSkeleton = hand.GetComponent<OVRSkeleton>();
            }
        }
        if (rightHand == null)
            Debug.LogWarning("zr: no right OVRHand in the scene; controllers only");
        block = new MaterialPropertyBlock();
        tick = gameObject.AddComponent<AudioSource>();
        tick.clip = Tick();
        tick.playOnAwake = false;
        tick.spatialBlend = 0;
        tick.volume = 0.35f;
    }

    void Update()
    {
        Pressed = false;
        Scroll = 0;
        Release = false;
        bool controller = rightHand == null || OVRInput.IsControllerConnected(OVRInput.Controller.RTouch);
        var now = controller ? Source.Controller : Source.Hand;
        if (now != last)
        {
            // End the old source's gesture first, with everything up, where its ray was.
            if (last == Source.Hand)
                gestures.End();
            Buttons = lastButtons = 0;
            Grip = false;
            Release = true;
            Stick = Vector2.zero;
            ZrPointer.Pinch = -1;
            Debug.Log($"zr: right side now {now}");
            last = Current = now;
            return;
        }

        if (controller)
            FromController();
        else
            FromHand();
        Pressed = (Buttons & ~lastButtons & InputModes.Left) != 0;
        lastButtons = Buttons;
    }

    void FromController()
    {
        const OVRInput.Controller c = OVRInput.Controller.RTouch;
        Transform aim = rig.rightControllerAnchor;
        Aim = new Pose(aim.position, aim.rotation);
        HasRay = true;
        Buttons = (OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, c) ? InputModes.Left : 0)
                | (OVRInput.Get(OVRInput.Button.One, c) ? InputModes.Right : 0)
                | (OVRInput.Get(OVRInput.Button.PrimaryThumbstick, c) ? InputModes.Middle : 0);
        Grip = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, c);
        Release = OVRInput.Get(OVRInput.Button.Two, c);
        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, c);
        Stick = stick.magnitude < 0.2f ? Vector2.zero : stick;
        ZrPointer.Pinch = -1;
    }

    void FromHand()
    {
        Stick = Vector2.zero;
        bool tracked = rightHand.IsTracked && rightHand.IsPointerPoseValid;
        Pose live = default;
        if (tracked)
        {
            // OVRHand keeps the pointer pose in tracking space, parented to nothing unless given a root: placed
            // through the rig's tracking space here, so it moves with the rig when the user glides or teleports.
            Transform p = rightHand.PointerPose;
            Transform space = p.parent != null ? p.parent : rig.trackingSpace;
            live = new Pose(space.TransformPoint(p.localPosition), space.rotation * p.localRotation);
        }
        Vector3 at = Wrist();
        float curl = Curl();
        var step = gestures.Update(new HandFrame
        {
            Tracked = tracked,
            Confident = tracked && rightHand.HandConfidence == OVRHand.TrackingConfidence.High,
            Index = rightHand.GetFingerPinchStrength(OVRHand.HandFinger.Index),
            Middle = rightHand.GetFingerPinchStrength(OVRHand.HandFinger.Middle),
            Curl = curl,
            X = at.x, Y = at.y, Z = at.z,
            RayMoved = wasFrozen && tracked ? Vector3.Angle(frozen.forward, live.forward) : 0,
            Time = Time.time,
        });

        // Spec H3: how long a button stays down after tracking goes (the trip to the host comes on top).
        if (!tracked && lostSince < 0)
            lostSince = Time.realtimeSinceStartup;
        if (step.Release && (lastButtons != 0 || Grip))
            Debug.Log($"zr: hand lost for {(Time.realtimeSinceStartup - lostSince) * 1000:F0} ms, buttons up");
        if (tracked)
            lostSince = -1;

        if (step.Freeze && !wasFrozen)
            frozen = tracked ? live : lastGood;
        wasFrozen = step.Freeze;
        if (tracked)
            lastGood = live;
        HasRay = step.Aim;
        Aim = step.Freeze ? frozen : live;
        Buttons = step.Raw;
        Grip = step.Grip;
        Release = step.Release;
        Scroll = step.Scroll;
        if (step.Clicked || (step.Raw & ~lastButtons & InputModes.Right) != 0)
            tick.Play();
        // H2: a release that isn't at the frozen ray is a drag; how far the ray had turned says whether it was
        // meant (past Hands.FollowDegrees) or the pinch's own drift.
        if (tracked && (lastButtons & InputModes.Left) != 0 && (step.Raw & InputModes.Left) == 0)
            Debug.Log($"zr: pinch release frozen {step.Freeze} drift {Vector3.Angle(frozen.forward, live.forward):F2} deg");
        // The ring shows only on a ray worth trusting; frozen or held rays still point, but don't invite a pinch.
        ZrPointer.Pinch = step.Confident ? step.Pinch : -1;
        ZrConsole.Status("hand", $"<b>hand</b> {(tracked ? rightHand.HandConfidence.ToString() : "lost")} " +
            $"index {rightHand.GetFingerPinchStrength(OVRHand.HandFinger.Index):F2} middle {rightHand.GetFingerPinchStrength(OVRHand.HandFinger.Middle):F2} " +
            $"curl {curl:F0}{(step.Freeze ? " frozen" : "")}{(Grip ? " fist" : "")} buttons {Buttons}");
    }

    // H5: Unity's main thread time per frame, logged a second at a time (p50, p95) with the source driving input,
    // so `dev.sh multi` compares hands with controllers. VrApi reports the GPU side.
    readonly FrameTiming[] timing = new FrameTiming[1];
    readonly System.Collections.Generic.List<double> mainMs = new System.Collections.Generic.List<double>();
    float secondStart;

    void Cost()
    {
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, timing) == 1 && timing[0].cpuMainThreadFrameTime > 0)
            mainMs.Add(timing[0].cpuMainThreadFrameTime);
        if (Time.realtimeSinceStartup - secondStart < 1)
            return;
        secondStart = Time.realtimeSinceStartup;
        if (mainMs.Count == 0)
            return;
        mainMs.Sort();
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "zr: cpu main p50={0:F2} p95={1:F2} source={2}",
            mainMs[mainMs.Count / 2], mainMs[(int)((mainMs.Count - 1) * 0.95)], Current));
        mainMs.Clear();
    }

    void LateUpdate()
    {
        Cost();
        if (!IsHand)
            ZrConsole.Status("hand", null);
        for (int i = 0; i < 2; i++)
        {
            var r = handRenderers[i];
            if (r == null)
                continue;
            var h = hands[i];
            bool show = h.IsTracked && h.HandConfidence == OVRHand.TrackingConfidence.High;
            fade[i] = Mathf.MoveTowards(fade[i], show ? 1 : 0, Time.deltaTime / FadeSeconds);
            r.enabled = fade[i] > 0;
            r.GetPropertyBlock(block);
            block.SetFloat(FadeId, fade[i]);
            r.SetPropertyBlock(block);
        }
    }

    Vector3 Wrist()
    {
        var bone = Bone(rightSkeleton, OVRSkeleton.BoneId.XRHand_Wrist);
        return bone != null ? bone.position : rightHand.transform.position;
    }

    /// The least bend of middle, ring and little finger, each summed over its three joints: high only when all
    /// three are curled, as in a fist.
    float Curl()
    {
        if (rightSkeleton == null || !rightSkeleton.IsInitialized || !rightSkeleton.IsDataValid)
            return 0;
        return Mathf.Min(
            Bend(OVRSkeleton.BoneId.XRHand_MiddleMetacarpal, OVRSkeleton.BoneId.XRHand_MiddleProximal, OVRSkeleton.BoneId.XRHand_MiddleIntermediate, OVRSkeleton.BoneId.XRHand_MiddleDistal, OVRSkeleton.BoneId.XRHand_MiddleTip),
            Bend(OVRSkeleton.BoneId.XRHand_RingMetacarpal, OVRSkeleton.BoneId.XRHand_RingProximal, OVRSkeleton.BoneId.XRHand_RingIntermediate, OVRSkeleton.BoneId.XRHand_RingDistal, OVRSkeleton.BoneId.XRHand_RingTip),
            Bend(OVRSkeleton.BoneId.XRHand_LittleMetacarpal, OVRSkeleton.BoneId.XRHand_LittleProximal, OVRSkeleton.BoneId.XRHand_LittleIntermediate, OVRSkeleton.BoneId.XRHand_LittleDistal, OVRSkeleton.BoneId.XRHand_LittleTip));
    }

    /// Angles between a finger's successive segments, from the joints' positions: independent of how the
    /// skeleton orients its bones.
    float Bend(params OVRSkeleton.BoneId[] joints)
    {
        float sum = 0;
        Vector3? previous = null;
        for (int i = 1; i < joints.Length; i++)
        {
            Transform a = Bone(rightSkeleton, joints[i - 1]), b = Bone(rightSkeleton, joints[i]);
            if (a == null || b == null)
                return 0;
            Vector3 d = b.position - a.position;
            if (previous is Vector3 p)
                sum += Vector3.Angle(p, d);
            previous = d;
        }
        return sum;
    }

    static Transform Bone(OVRSkeleton skeleton, OVRSkeleton.BoneId id)
    {
        if (skeleton == null || !skeleton.IsInitialized)
            return null;
        var bones = skeleton.Bones;
        for (int i = 0; i < bones.Count; i++)
            if (bones[i].Id == id)
                return bones[i].Transform;
        return null;
    }

    /// A short click: a few cycles of a high sine, decaying fast.
    static AudioClip Tick()
    {
        const int rate = 48000;
        var samples = new float[rate / 100];
        for (int i = 0; i < samples.Length; i++)
        {
            float t = (float)i / rate;
            samples[i] = Mathf.Sin(2 * Mathf.PI * 2400 * t) * Mathf.Exp(-t * 900);
        }
        var clip = AudioClip.Create("zr tick", samples.Length, 1, rate, false);
        clip.SetData(samples, 0);
        return clip;
    }
}
