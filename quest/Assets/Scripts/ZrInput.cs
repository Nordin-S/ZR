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
    // The keyboard's controller tip (ZrKeyboard.TipOffset): a point just past the controller's front.
    const float ControllerTip = 0.06f;

    OVRCameraRig rig;
    OVRHand rightHand;
    OVRSkeleton rightSkeleton, leftSkeleton;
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
    const float TickVolume = 0.35f;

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
            else
                leftSkeleton = hand.GetComponent<OVRSkeleton>();
        }
        if (rightHand == null)
            Debug.LogWarning("zr: no right OVRHand in the scene; controllers only");
        block = new MaterialPropertyBlock();
        tick = gameObject.AddComponent<AudioSource>();
        tick.clip = TickClip();
        tick.playOnAwake = false;
        tick.spatialBlend = 0;
        tick.volume = TickVolume;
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

    /// The right index fingertip, or the right controller's tip, whichever drives the right side: what pokes the
    /// hand menu. False while it isn't tracked well enough to press with.
    public static bool RightTip(out Vector3 tip)
    {
        tip = default;
        if (instance == null || instance.rig == null)
            return false;
        if (!IsHand)
        {
            Transform a = instance.rig.rightControllerAnchor;
            tip = a.position + a.forward * ControllerTip;
            return true;
        }
        var hand = instance.rightHand;
        if (hand == null || !hand.IsTracked || hand.HandConfidence != OVRHand.TrackingConfidence.High)
            return false;
        Transform bone = Bone(instance.rightSkeleton, OVRSkeleton.BoneId.XRHand_IndexTip);
        if (bone == null)
            return false;
        tip = bone.position;
        return true;
    }

    /// Either hand's index fingertip and wrist, for what the pet senses (a hand held out to it, a finger stroking its
    /// back): a controller's tip and its anchor while one is connected on that side, else the tracked hand's joints
    /// (any confidence). False while neither is tracked.
    public static bool Hand(bool left, out Vector3 tip, out Vector3 wrist)
    {
        tip = wrist = default;
        if (instance == null || instance.rig == null)
            return false;
        if (OVRInput.IsControllerConnected(left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch))
        {
            Transform a = left ? instance.rig.leftControllerAnchor : instance.rig.rightControllerAnchor;
            wrist = a.position;
            tip = a.position + a.forward * ControllerTip;
            return true;
        }
        var hand = instance.hands[left ? 0 : 1];
        if (hand == null || !hand.IsTracked)
            return false;
        var skeleton = left ? instance.leftSkeleton : instance.rightSkeleton;
        Transform t = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexTip), w = Bone(skeleton, OVRSkeleton.BoneId.XRHand_Wrist);
        if (t == null || w == null)
            return false;
        tip = t.position;
        wrist = w.position;
        return true;
    }

    /// A tracked hand's index and thumb tips (any confidence: hands touching each other track less surely), for iris's
    /// triangle (ZrAvatar). False with a controller on that side or the hand not tracked.
    public static bool Tips(bool left, out Vector3 index, out Vector3 thumb)
    {
        index = thumb = default;
        if (instance == null || OVRInput.IsControllerConnected(left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch))
            return false;
        var hand = instance.hands[left ? 0 : 1];
        if (hand == null || !hand.IsTracked)
            return false;
        var skeleton = left ? instance.leftSkeleton : instance.rightSkeleton;
        Transform i = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexTip), t = Bone(skeleton, OVRSkeleton.BoneId.XRHand_ThumbTip);
        if (i == null || t == null)
            return false;
        index = i.position;
        thumb = t.position;
        return true;
    }

    /// One tracked hand's phone sign (PhoneSign.Pose), by the eyes at `head`, and what was measured (for the log).
    /// False with a controller on that side or the hand not tracked.
    public static bool Phone(bool left, Vector3 head, out string measured)
    {
        measured = null;
        if (instance == null || OVRInput.IsControllerConnected(left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch))
            return false;
        var hand = instance.hands[left ? 0 : 1];
        if (hand == null || !hand.IsTracked || !hand.IsDataHighConfidence)
            return false;
        var k = left ? instance.leftSkeleton : instance.rightSkeleton;
        Transform thumb = Bone(k, OVRSkeleton.BoneId.XRHand_ThumbTip), knuckle = Bone(k, OVRSkeleton.BoneId.XRHand_IndexProximal);
        Transform palm = Bone(k, OVRSkeleton.BoneId.XRHand_Palm);
        if (thumb == null || knuckle == null || palm == null)
            return false;
        float index = Bend(k, OVRSkeleton.BoneId.XRHand_IndexMetacarpal, OVRSkeleton.BoneId.XRHand_IndexProximal, OVRSkeleton.BoneId.XRHand_IndexIntermediate, OVRSkeleton.BoneId.XRHand_IndexDistal, OVRSkeleton.BoneId.XRHand_IndexTip);
        float middle = Bend(k, OVRSkeleton.BoneId.XRHand_MiddleMetacarpal, OVRSkeleton.BoneId.XRHand_MiddleProximal, OVRSkeleton.BoneId.XRHand_MiddleIntermediate, OVRSkeleton.BoneId.XRHand_MiddleDistal, OVRSkeleton.BoneId.XRHand_MiddleTip);
        float ring = Bend(k, OVRSkeleton.BoneId.XRHand_RingMetacarpal, OVRSkeleton.BoneId.XRHand_RingProximal, OVRSkeleton.BoneId.XRHand_RingIntermediate, OVRSkeleton.BoneId.XRHand_RingDistal, OVRSkeleton.BoneId.XRHand_RingTip);
        float little = Bend(k, OVRSkeleton.BoneId.XRHand_LittleMetacarpal, OVRSkeleton.BoneId.XRHand_LittleProximal, OVRSkeleton.BoneId.XRHand_LittleIntermediate, OVRSkeleton.BoneId.XRHand_LittleDistal, OVRSkeleton.BoneId.XRHand_LittleTip);
        float spread = Vector3.Distance(thumb.position, knuckle.position), near = Vector3.Distance(palm.position, head);
        measured = $"index {index:F0} middle {middle:F0} ring {ring:F0} little {little:F0} thumb {spread * 100:F1} cm, {near * 100:F0} cm from the eyes";
        return PhoneSign.Pose(true, index, middle, ring, little, spread, near);
    }

    // Holding the ball (ZrBall): a controller's grip past the first to close, open again under the second; a tracked
    // hand's three outer fingers curled round it (Curl, less than a fist's FistCurl) or a firm pinch, and let go once
    // both are open. First guesses: what each measured is logged as the ball is grabbed and let go.
    const float GripClose = 0.6f, GripOpen = 0.35f, HoldCurl = 120f, LetGoCurl = 80f, HoldPinch = 0.9f, LetGoPinch = 0.5f;
    // Metres from the palm joint to the palm's skin.
    const float PalmHalf = 0.015f;

    /// A hand closed to hold something, and where the centre of a ball `radius` across sits in it (`at`: in front of
    /// the controller's grip, or against the tracked hand's palm), with `held` whether it held a moment ago, so a grip
    /// that opens a little doesn't drop it. False with no hand there (`at` default). `how` says what closed it, for
    /// the log; `controller` whether a controller holds it rather than a hand.
    public static bool Grabbing(bool left, bool held, float radius, out Vector3 at, out string how, out bool controller)
    {
        at = default;
        how = null;
        controller = false;
        if (instance == null || instance.rig == null)
            return false;
        var c = left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
        controller = OVRInput.IsControllerConnected(c);
        if (controller)
        {
            Transform a = left ? instance.rig.leftControllerAnchor : instance.rig.rightControllerAnchor;
            at = a.position + a.forward * 0.03f - a.up * 0.03f;
            float grip = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, c);
            how = $"grip {grip:F2}";
            return grip >= (held ? GripOpen : GripClose);
        }
        var hand = instance.hands[left ? 0 : 1];
        var skeleton = left ? instance.leftSkeleton : instance.rightSkeleton;
        if (hand == null || !hand.IsTracked)
            return false;
        Transform palm = Bone(skeleton, OVRSkeleton.BoneId.XRHand_Palm);
        Transform w = Bone(skeleton, OVRSkeleton.BoneId.XRHand_Wrist);
        Transform index = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexProximal);
        Transform little = Bone(skeleton, OVRSkeleton.BoneId.XRHand_LittleProximal);
        if (palm == null || w == null || index == null || little == null)
            return false;
        // The palm joint is inside the hand: on it, the ball showed through the back. Out of the palm's side by the
        // hand's half thickness and the radius; the back's normal as LeftWrist finds it, mirrored for the right.
        Vector3 back = left ? Vector3.Cross(little.position - w.position, index.position - w.position)
                            : Vector3.Cross(index.position - w.position, little.position - w.position);
        at = palm.position - back.normalized * (PalmHalf + radius);
        float curl = Curl(skeleton), pinch = hand.GetFingerPinchStrength(OVRHand.HandFinger.Index);
        how = $"curl {curl:F0} pinch {pinch:F2}";
        return held ? curl >= LetGoCurl || pinch >= LetGoPinch : curl >= HoldCurl || pinch >= HoldPinch;
    }

    /// The right hand's pose for moving (HandLocomotion), and where a teleport arc leaves it: from the knuckles, along
    /// them from the wrist. False without a tracked right hand (or a controller in it).
    public static bool RightMove(out MoveFrame frame, out Pose aim)
    {
        frame = new MoveFrame { Time = Time.time };
        aim = default;
        var hand = instance != null ? instance.hands[1] : null;
        if (hand == null || !hand.IsTracked || OVRInput.IsControllerConnected(OVRInput.Controller.RTouch))
            return false;
        var skeleton = instance.rightSkeleton;
        Transform w = Bone(skeleton, OVRSkeleton.BoneId.XRHand_Wrist);
        Transform index = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexProximal);
        Transform little = Bone(skeleton, OVRSkeleton.BoneId.XRHand_LittleProximal);
        Transform tip = Bone(skeleton, OVRSkeleton.BoneId.XRHand_ThumbTip);
        Transform joint = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexIntermediate);
        if (w == null || index == null || little == null || tip == null || joint == null)
            return false;
        Vector3 knuckles = (index.position + little.position) / 2, along = (knuckles - w.position).normalized;
        // Out of the back of the hand (LeftWrist's, mirrored): level when the fist is upright, up as the palm turns
        // down and the thumb to the left.
        Vector3 back = Vector3.Cross(index.position - w.position, little.position - w.position).normalized;
        Vector3 look = Vector3.ProjectOnPlane(instance.rig.centerEyeAnchor.forward, Vector3.up);
        Vector3 flat = Vector3.ProjectOnPlane(along, Vector3.up);
        frame.Tracked = true;
        frame.Curl = Curl(skeleton);
        frame.Roll = Mathf.Asin(Mathf.Clamp(back.y, -1, 1)) * Mathf.Rad2Deg;
        frame.Ahead = Mathf.Abs(along.y) < 0.7f && flat.sqrMagnitude > 1e-4f && Vector3.Angle(flat, look) < 60;
        frame.Thumb = Vector3.Distance(tip.position, joint.position);
        aim = new Pose(knuckles, Quaternion.LookRotation(along));
        return true;
    }

    /// The tracked left hand, for the watch pose and the menu above it: its wrist, the back of the hand's outward
    /// normal, its curl (Curl) and whether it is tracked with High confidence. False while it isn't tracked at all.
    /// Any confidence will do to follow: held up in the watch pose, the hand is often only Low to the cameras, and
    /// the menu stopped following it there.
    public static bool LeftWrist(out Vector3 wrist, out Vector3 back, out float curl, out bool confident)
    {
        wrist = back = default;
        curl = 0;
        confident = false;
        var hand = instance != null ? instance.hands[0] : null;
        if (hand == null || !hand.IsTracked)
            return false;
        confident = hand.HandConfidence == OVRHand.TrackingConfidence.High;
        var skeleton = instance.leftSkeleton;
        Transform w = Bone(skeleton, OVRSkeleton.BoneId.XRHand_Wrist);
        Transform index = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexProximal);
        Transform little = Bone(skeleton, OVRSkeleton.BoneId.XRHand_LittleProximal);
        if (w == null || index == null || little == null)
            return false;
        wrist = w.position;
        // From the joints' positions, not a bone's axes (which depend on the skeleton's conventions): on a left
        // hand, little-to-index knuckles crossed with wrist-to-knuckles points out of the back of the hand.
        back = Vector3.Cross(little.position - w.position, index.position - w.position).normalized;
        curl = Curl(skeleton);
        return true;
    }

    /// Where the device on the left wrist sits: the wrist joint, with forward toward the knuckles and up out of the
    /// back of the hand. False while the drawn left hand is hidden, so the device goes with it.
    public static bool LeftWristPose(out Pose pose)
    {
        pose = default;
        if (instance == null || instance.fade[0] <= 0 || !LeftWrist(out Vector3 wrist, out Vector3 back, out _, out _))
            return false;
        var skeleton = instance.leftSkeleton;
        Transform index = Bone(skeleton, OVRSkeleton.BoneId.XRHand_IndexProximal);
        Transform little = Bone(skeleton, OVRSkeleton.BoneId.XRHand_LittleProximal);
        Vector3 forward = Vector3.ProjectOnPlane((index.position + little.position) / 2 - wrist, back);
        if (forward.sqrMagnitude < 1e-8f)
            return false;
        pose = new Pose(wrist, Quaternion.LookRotation(forward, back));
        return true;
    }

    void PlayTick()
    {
        tick.volume = TickVolume * ZrSoundLevels.Of(ZrSoundLevels.Kind.Menu);
        tick.Play();
    }

    /// The click's tick, for presses that aren't the pinch's (a poke).
    public static void Tick()
    {
        if (instance != null && instance.tick != null)
            instance.PlayTick();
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
        float curl = Curl(rightSkeleton);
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
            PlayTick();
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
    static float Curl(OVRSkeleton skeleton)
    {
        if (skeleton == null || !skeleton.IsInitialized || !skeleton.IsDataValid)
            return 0;
        return Mathf.Min(
            Bend(skeleton, OVRSkeleton.BoneId.XRHand_MiddleMetacarpal, OVRSkeleton.BoneId.XRHand_MiddleProximal, OVRSkeleton.BoneId.XRHand_MiddleIntermediate, OVRSkeleton.BoneId.XRHand_MiddleDistal, OVRSkeleton.BoneId.XRHand_MiddleTip),
            Bend(skeleton, OVRSkeleton.BoneId.XRHand_RingMetacarpal, OVRSkeleton.BoneId.XRHand_RingProximal, OVRSkeleton.BoneId.XRHand_RingIntermediate, OVRSkeleton.BoneId.XRHand_RingDistal, OVRSkeleton.BoneId.XRHand_RingTip),
            Bend(skeleton, OVRSkeleton.BoneId.XRHand_LittleMetacarpal, OVRSkeleton.BoneId.XRHand_LittleProximal, OVRSkeleton.BoneId.XRHand_LittleIntermediate, OVRSkeleton.BoneId.XRHand_LittleDistal, OVRSkeleton.BoneId.XRHand_LittleTip));
    }

    /// Angles between a finger's successive segments, from the joints' positions: independent of how the
    /// skeleton orients its bones.
    static float Bend(OVRSkeleton skeleton, params OVRSkeleton.BoneId[] joints)
    {
        float sum = 0;
        Vector3? previous = null;
        for (int i = 1; i < joints.Length; i++)
        {
            Transform a = Bone(skeleton, joints[i - 1]), b = Bone(skeleton, joints[i]);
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
    static AudioClip TickClip()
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
