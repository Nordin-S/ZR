using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// iris's body in the Hub (avatar spec, The body and Behaviour; slices 1-2): her mind (ZrAvatarMind) picks what she
/// does five times a second from what this senses, and this carries it out. In the core she costs nothing (renderer and
/// Animator off); out, she rezzes up from the feet (zr/Avatar _Rez) and dissolves down the same way going back.
///
/// What she does, by behaviour: Out, she rezzes at her place; Greet, waves to the user; Rest, idles (now and then her
/// second idle), looking at them; Watch, the user working a panel, folds her arms and looks at the panel and now and then
/// at them; Investigate, a desktop event, looks toward its panel or where its toast shows, shading her eyes; Follow,
/// her place gone bad, and Come, a hand held out to her, take her to a new place (1 m off for Come); Leave, she
/// dissolves where she stands.
///
/// Slice 4, motion: she glides to a new place along the fox's NavMesh (its path's corners pushed out to her width from
/// the core): she rises a quarter metre into a floating pose (her controller's second layer, ZrAvatarImport: legs
/// together, feet pointed, hands loosely closed; the user's reference), glides there, and settles back to her feet. Its
/// parts overlap, as animation's principles have it (2026-11-16, the user: the glide didn't feel right): she sets off
/// half risen, her head leading; arcs round the path's corners; eases in and out on springs; leans into what moves her
/// as a body hung from its chest would, banking into turns, gathering back before she sets off and swinging a little
/// past upright when she stops; her arms swing from her shoulders as she moves (ZrAvatarSway); and she turns to face as her place
/// says and lands over the last of the way, as one. Her amber trail on the deck is gone (it added nothing, the user).
/// A captured walk and stepped turns were tried first and looked "scary" on the headset, not an AI's presence;
/// then a 4 cm glide in her idle at 0.6 m/s didn't sell it, and was too slow (the user, 2026-11-14). A turn on the spot
/// of under FloatTurn degrees (as to point) she makes standing, lifted only a little. Without a path (no NavMesh) she moves by dissolving and rezzing at the
/// place, as before. At rest she glances at the fox when it starts something new. Her steps add point_at (a window's panel at u, v, or the fox: she turns so it is a little to her
/// right and points with her right hand, aimed by IK, the error logged) and gesture (the wave, shrug and look clips;
/// a nod, her look dipping twice).
///
/// The user calls her out and sends her back with both hands' index fingers and thumbs touching in a triangle, held
/// toward the core for a moment (the user's gesture, 2026-11-13), or the wrist hub's iris tile (Toggle); a hand held out
/// toward her at chest height, still for a moment, calls her over. Without her session (zr-host gone, or herdr's
/// `iris` ended) she goes in and won't come out (A8). A soft sound as she rezzes and dissolves (art/avatar/audio.py).
///
/// Her place: 1.5 m from the user, 45 degrees to the side they face (the right first, then the left, then 30, 60 and 75
/// degrees), turned to them, or with a panel worked, halfway between them and it, so that looking at either never
/// twists her far; on the deck and off the core's ledge (ZrWalkArea), never hiding any of a panel from their eyes,
/// never within 0.6 m of them, at least PanelClear m from every panel (nearer, looking at it twisted her body and head;
/// the user, 2026-11-13). It goes bad if she hides the worked panel a moment, a panel comes too near, or the worked one
/// is too far round from where she faces. The log has each behaviour with what made it win (A9) and each stretch
/// she spends in the user's way, too near them or on the ledge (A2).
///
/// Slice 3, the stack for two: she is companion 2 on the wire (proto/wire.md). Her needs are saved by the host every
/// 5 s and on each change (her state; the host's copy, if newer, is taken as it comes on each connection: without the
/// host she can't come out, so the headset keeps none of its own). The small LLM's intents and Claude's plans for her
/// run here one step at a time: behave out or in, go_to the user (a blink to 1 m) or a window's panel (a place beside
/// it), look_at, wait; reported done, cut (the user called, sent back or held a hand out), expired or refused, as the
/// fox's. Her behaviour changes go to the host's log, an investigation with the desktop event it answers.
public class ZrAvatar : MonoBehaviour
{
    // The triangle: index tips within Touch m of each other and thumb tips too, the index tips Apex to ApexMax m above
    // the thumbs, its middle Reach m or more in front of the eyes and within Degrees of the core, for Hold s. Then the
    // hands must part (index tips Part m apart) before it counts again.
    const float Touch = 0.035f, Apex = 0.03f, ApexMax = 0.18f, Reach = 0.2f, Degrees = 40, Hold = 0.35f, Part = 0.08f;
    // A hand held out to her: the wrist BeckonBelow to BeckonBelowMax m under the eyes (chest height, above the fox's
    // low call), BeckonOut m or more out from them, toward her within BeckonDegrees, slower than BeckonStill m/s, for
    // BeckonHold s.
    const float BeckonBelow = 0.1f, BeckonBelowMax = 0.45f, BeckonOut = 0.35f, BeckonDegrees = 25, BeckonStill = 0.3f, BeckonHold = 0.8f;
    // Her place from the user (metres), how near she comes when called, and how far it stays off the deck's edges.
    const float PlaceDistance = 1.5f, ComeDistance = 1f, PlaceMargin = 0.4f;
    static readonly float[] PlaceAngles = { 45, -45, 30, -30, 60, -60, 75, -75 };
    // Off every panel by this much (m; nearer, she twists to look at it), PanelNear for a place to go bad; the worked
    // panel within PanelAside degrees of where she faces for a new place, PanelBehind for one to go bad.
    const float PanelClear = 1, PanelNear = 0.8f, PanelAside = 65, PanelBehind = 95;
    // The user works a panel while pointing into it, and for WorkHold s after the ray leaves it: pointing comes and goes
    // between clicks, and she flickered between watching and resting with it.
    const float WorkHold = 4;
    // A new place holds at least PlaceSettle s. One that broke a rule, as none kept them all, holds until the user has
    // moved PlaceMoved m or worked another panel: re-placing at once looped, 17 moves in 17 s on the headset.
    const float PlaceSettle = 3, PlaceMoved = 0.5f;
    // Never nearer the user than this (spec); her place is bad nearer than PlaceNear or farther than PlaceFar, or in
    // their way for InWayBad s.
    const float TooNear = 0.6f, PlaceNear = 0.9f, PlaceFar = 2.6f, InWayBad = 1;
    // Her state to the host this often (s), as the fox's.
    const float SaveEvery = 5;
    // A step given up (expired) this long (s) past its own seconds when it hasn't ended; the step id of a plan's.
    const float StepMost = 10, StepWalk = 15;
    const long PlanStep = -1;
    // Seconds to rez out and dissolve back in, and each half of a move to a new place without a path.
    const float RezOut = 1.4f, RezIn = 1f, Blink = 0.4f;
    // Her glide (2026-11-16, the user: the glide didn't feel right; it ran rise, turn, go, stop, turn, land one after
    // another, each starting and stopping dead, upright throughout). How high she rises (m); her height a spring of
    // HoverHz and HoverDamping (a rise of about 0.6 s, eased at both ends, no bounce through the deck); her speed (m/s),
    // eased up to over SpeedEase s and braked at GlideBrake m/s^2; her turn's fastest (degrees/s) and how gently it
    // starts and stops (degrees/s^2); how near a corner counts as reached and the end as arrived (m).
    const float Hover = 0.25f, HoverHz = 0.85f, HoverDamping = 0.85f, GlideSpeed = 1.5f, SpeedEase = 0.3f,
                GlideBrake = 1.1f, GlideTurn = 180, TurnAccel = 360, CornerReach = 0.3f, Arrive = 0.03f;
    // Overlap and arcs: she sets off once Off of her rise is done; steers for a point Lead m on along her way, so its
    // corners round into arcs, a corner left behind within CornerPast m; turns to face as asked over the last FaceOver
    // m, and settles over the last SettleOver m, arriving, facing and landing as one. Her head looks LookLead m ahead.
    const float Off = 0.5f, Lead = 0.6f, CornerPast = 0.45f, FaceOver = 0.9f, SettleOver = 0.7f, LookLead = 1.5f;
    // Her lean: hung from her chest, she tips into what moves her as a pendulum would under LeanG m/s^2 (a stylised
    // gravity: 1.5 m/s^2 is 6 degrees), at most LeanMost degrees, on a spring of LeanHz and LeanDamping that swings a
    // little past and settles when she stops (follow-through); banking into turns as well. Setting off, she gathers
    // first: a lean back as if pushed by GatherPush m/s^2 for Gather s (anticipation).
    const float LeanG = 14, LeanMost = 9, LeanHz = 0.8f, LeanDamping = 0.5f, GatherPush = 1.2f, Gather = 0.3f;
    // A turn on the spot of more than FloatTurn degrees floats too; less, she rises only Lifted (m). Floating, she bobs
    // Bob m every BobEvery s.
    const float FloatTurn = 45, Lifted = 0.03f, Bob = 0.015f, BobEvery = 3.5f;
    // The ball's streak's brightest. (Her own trail is gone: it added nothing, the user, 2026-11-16.)
    const float TrailBright = 0.7f;
    // Her path's corners kept this far (m) from the core's ledge: the fox's NavMesh is cut for its 0.15 m, she is 0.25.
    const float LedgeClear = 0.25f;
    // Pointing: the target this many degrees to her right as she turns to it (she points with her right hand); her
    // finger's aim over the point clip's hold (s from its start), and the act's length.
    const float PointAside = 15, PointUp = 1.2f, PointHeld = 1.7f, PointDown = 5.8f, PointDone = 6.5f;
    // The nod: its dips (s each), how many, and how far down (a fraction of the distance to what she looks at).
    const float NodEach = 0.55f, NodDepth = 0.3f;
    const int Nods = 2;
    // How long she glances at the fox when it starts something new, and how near it must be (m).
    const float Glance = 2, GlanceNear = 8;
    // Seconds between thoughts; a look at her (within AttendDegrees for AttendSeconds) is attention; a headset pause of
    // Pause s or more is the user coming back (as the fox's).
    const float ThinkSeconds = 0.2f, AttendDegrees = 12, AttendSeconds = 1, Pause = 30;
    // How long the wave and the look run before she is done (s); about how often she shifts to her second idle, and how
    // long that lasts (its loop).
    const float WaveFor = 4.5f, LookFor = 7, Idle2Every = 30, Idle2For = 8.6f;
    // Her chest above her feet (m).
    const float Chest = 1.2f;
    // Play (fetch with the fox, her light flick; the user's pick, 2026-11-14, over a captured throw that read human and
    // athletic): Rounds throws a game; the fox within FoxAbout m to count as about; the ball to come to rest about
    // Toss m from her (TossTo), in a flight of FlightBase + FlightPer s a metre, where the fox can get it and at least
    // UserClear m from the user (aimed straight out from the user, the first throws went off the deck's edge,
    // 2026-11-14). Her hand up toward it over FlickUp s, the ball off at the top, the hand down over FlickDown;
    // the ball in her hand HoldFor s first. The fox bringing it back, she calls it within TakeFrom m; the game given up
    // after PlayStuck s with nothing happening. The ball's streak: TrailFor s behind it, BallTrail m wide, StreakFor s.
    const int Rounds = 3;
    // A lob: flat and fast, a throw rolled metres past where it landed, and a little off in where it left her hand put
    // it off the deck (2026-11-14); a second apart, 3.4 m high, too high. EdgeClear: its rest this far in from where
    // the fox can't go; never over the core (one predicted to cross it fell into the well).
    const float FoxAbout = 10, Toss = 4.5f, UserClear = 2.5f, FlightBase = 0.85f, FlightPer = 0.1f, EdgeClear = 0.7f;
    const float FlickUp = 0.45f, FlickDown = 0.6f, HoldFor = 1, TakeFrom = 1.8f, PlayStuck = 30;
    const float BallTrailLag = 0.22f, BallTrailWidth = 0.05f, StreakFor = 1.6f;
    static readonly float[] TossFar = { 1.5f, 2.25f, 3, 3.75f, 4.5f };
    static readonly float[] TossAngles = { 0, 30, -30, 60, -60, 90, -90, 120, -120, 150, -150, 180 };

    // Her eyes' lights in her head bone's own frame, from the mask's eye channel on the model (measured 2026-11-14):
    // placed from her gaze, the glows sat inside her head and below her eyes, as her head turns only part of the way.
    static readonly Vector3 LeftEye = new Vector3(-0.083f, 0.103f, -0.041f), RightEye = new Vector3(-0.094f, 0.100f, 0.023f);
    // Claude looking: a glow on each eye, facing the viewer (a cone from them looked strange, 2026-11-14; the eyes'
    // own light was already too bright to brighten visibly): across (m), at strength, drawn this much nearer the
    // viewer so her head's depth doesn't cut them.
    const float EyeGlowSize = 0.07f, EyeGlowStrength = 1.6f, EyeGlowPull = 0.06f;
    // Her heart's beat at rest (radians a second, zr/Avatar's), kept in time with the orb's pulse (ZrCoreMotion).
    const float HeartRate = 2.1f;

    static readonly int RezId = Shader.PropertyToID("_Rez"), FeetId = Shader.PropertyToID("_Feet");
    static readonly int HeartId = Shader.PropertyToID("_Heart"), GlintId = Shader.PropertyToID("_GlintClock");
    static readonly int AwayId = Shader.PropertyToID("_Away"), LookingId = Shader.PropertyToID("_Looking");
    static readonly int WorkId = Shader.PropertyToID("_ZrWork");

    public AudioClip rez, derez;

    /// Out of the core, or coming out (the wrist hub's tile reads it).
    public bool Out => mind.IsOut;
    /// Drawn whole: her eyes and body are there to look from and speak by (ZrOrbPresence's cone, the say card).
    public bool Whole => drawn >= 1;
    /// Thinking over what the user said, until her answer (the core's rings tremble with it, ZrOrbPresence).
    public bool Pondering => thinkingSince >= 0;
    /// Her eyes, and where they look (avatar spec, The design: two points of light, its cameras).
    public Vector3 Eyes => headBone != null
        ? headBone.TransformPoint((LeftEye + RightEye) / 2)
        : transform.position + Vector3.up * 1.6f;
    public Vector3 Gaze
    {
        get
        {
            Vector3 from = Eyes;
            Vector3 d = look != null && look.weight > 0.5f ? look.target - from : transform.forward;
            return d.sqrMagnitude > 1e-4f ? d.normalized : transform.forward;
        }
    }

    readonly ZrAvatarMind mind = new ZrAvatarMind();
    OVRCameraRig rig;
    ZrWalkArea area;
    ZrDesktop desktop;
    Animator animator;
    ZrAvatarLook look;
    Transform headBone;
    // Her eyes for Claude (companion_look), what she says (say), and the orb whose presence her body carries.
    ZrPetEyes eyes;
    ZrAvatarSay says;
    ZrAvatarVoice voice;
    ZrListen listen;
    // Thinking over what the user said (the host's `heard` given, until her answer, `thought`, or ThinkMost): since
    // when, their words for her card over the dots.
    float thinkingSince = -1;
    string thinkingOver;
    const float ThinkMost = 45;
    // Her words while her voice is heard: not on the card (the user's call, 2026-11-14), unless no voice came for them
    // in VoiceLate s (the host's voice down): then the card, as with her voice off.
    string unvoiced;
    float unvoicedAt;
    const float VoiceLate = 2;
    ZrOrbPresence presence;
    ZrCoreMotion core;
    float heartPhase, glintClock;
    readonly Transform[] eyeGlows = new Transform[2];
    // The game: its step, when it began, throws so far, when anything last happened, where the ball is to land, and
    // the ball's streak (where it has been lately, since its throw).
    enum Fetch { None, Calling, Holding, Turning, Flicking, Waiting }
    Fetch fetch;
    float fetchAt, fetchMoved;
    int rounds;
    Vector3 tossTo;
    Transform rightHand, rightIndex;
    MeshRenderer ballStreak;
    MaterialPropertyBlock ballStreakBlock;
    readonly Queue<(float t, Vector3 p)> ballTrailed = new Queue<(float, Vector3)>();
    float launchedAt = -99;
    Material eyeGlow;
    SkinnedMeshRenderer skin;
    MaterialPropertyBlock block;
    AudioSource sound;
    float drawn;
    float thinkAt;
    // A move to a new place: without a path, dissolving (1), then rezzing at it (2); gliding (3); 0 none.
    int moving;
    Vector3 blinkAt;
    Quaternion blinkFacing;
    // The glide: along its corners (the next routeAt), then turning to face as asked; her speed, turn rate and height.
    enum Stride { Glide, Face }
    Stride stride;
    readonly List<Vector3> route = new List<Vector3>();
    int routeAt;
    Quaternion goalFacing;
    float speed, speedRate, turnRate, hover, hoverRate, glidedFrom, glideLeft;
    bool faced, floats;
    readonly NavMeshPath path = new NavMeshPath();
    // Her lean (pitch forward, roll to her right; degrees) and its rate; her arms' sway (ZrAvatarSway).
    float pitch, pitchRate, roll, rollRate;
    ZrAvatarSway sway;
    // The ball's streak (zr/Streak).
    public Material trail;
    // Every clip's length.
    readonly Dictionary<string, float> lengths = new Dictionary<string, float>();
    // A gesture or point going (its clip, or "nod"), since when, and for how long; the point's target and its errors.
    string act;
    float actAt, actFor;
    Vector3 pointTarget;
    readonly List<float> pointErrors = new List<float>();
    // The fox, what it last did, and until when she glances at it.
    ZrPet pet;
    string petDoing;
    float glanceUntil;
    float triangleFor;
    bool triangleArmed = true;
    readonly float[] beckonFor = new float[2];
    readonly Vector3[] lastWrist = new Vector3[2];
    readonly bool[] hadWrist = new bool[2];
    bool beckoned;
    float attended, quiet;
    bool returned = true;  // she greets the user when the app starts
    float unmountedAt = -1;
    // Where a desktop event is, while she looks into it.
    Vector3 eventAt;
    string playing;
    float idleShiftAt = Idle2Every;
    // A2: how long she has been in the user's way, too near them, on the ledge.
    float inWay, tooNear, onLedge;
    // The panel last worked, and when (WorkHold).
    ZrStream worked;
    float workedAt = -WorkHold;
    // When and from where she last took a place, whether it broke a rule, and the panel worked then.
    float placedAt = -PlaceSettle;
    Vector3 placedEye;
    bool placedBroken;
    ZrStream placedPanel;

    // Her saved state (unix ms), whether the host's has come on this connection, and when it was last sent.
    long updated;
    bool reconciled;
    float savedAt;
    // The desktop event she looks into (its id, for the host's log).
    long answering;
    // The intent or plan step going (intentId, PlanStep for a plan's; 0 none), when it came and when it began, and
    // whether its move is over.
    long intentId;
    ZrStep step;
    float stepAt, stepBegan = -1;
    bool stepMoved;
    long planId;
    ZrStep[] planSteps;
    int planAt;
    float planUntil;
    bool stepNext;

    // The eyes take the scene's renderers as it loads, before anything made at run time could join it (ZrPetEyes).
    void Awake()
    {
        eyes = gameObject.AddComponent<ZrPetEyes>();
        eyes.Who = "iris";
    }

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        says = gameObject.AddComponent<ZrAvatarSay>();
        voice = new GameObject("iris voice").AddComponent<ZrAvatarVoice>();
        listen = gameObject.AddComponent<ZrListen>();
        listen.Changed += Listening;
        presence = FindFirstObjectByType<ZrOrbPresence>();
        core = FindFirstObjectByType<ZrCoreMotion>();
        var halo = Shader.Find("zr/Halo");
        if (halo != null)
        {
            eyeGlow = new Material(halo);
            eyeGlow.SetColor("_Color", new Color(1, 0.8f, 0.55f));
            eyeGlow.SetVector("_Size", new Vector4(EyeGlowSize, EyeGlowSize, 0, 0));
            eyeGlow.SetFloat("_Core", 0.12f);
            eyeGlow.SetFloat("_Pull", EyeGlowPull);
            for (int i = 0; i < 2; i++)
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(g.GetComponent<Collider>());
                g.name = "iris eye glow";
                var r = g.GetComponent<MeshRenderer>();
                r.sharedMaterial = eyeGlow;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                g.SetActive(false);
                eyeGlows[i] = g.transform;
            }
        }
        area = FindFirstObjectByType<ZrWalkArea>();
        desktop = FindFirstObjectByType<ZrDesktop>();
        animator = GetComponentInChildren<Animator>();
        skin = GetComponentInChildren<SkinnedMeshRenderer>();
        block = new MaterialPropertyBlock();
        pet = FindFirstObjectByType<ZrPet>();
        if (animator != null)
        {
            look = animator.gameObject.AddComponent<ZrAvatarLook>();
            headBone = animator.GetBoneTransform(HumanBodyBones.Head);
            rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            rightIndex = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
            sway = animator.gameObject.AddComponent<ZrAvatarSway>();
            foreach (var clip in animator.runtimeAnimatorController.animationClips)
                lengths[clip.name] = clip.length;
        }
        if (trail != null)
        {
            ballStreak = Streak(trail);
            ballStreakBlock = new MaterialPropertyBlock();
        }
        if (desktop != null)
            desktop.Companion += FromHost;
        OVRManager.HMDMounted += Mounted;
        OVRManager.HMDUnmounted += Unmounted;
        // From her chest, where she builds up from and sinks into.
        var from = new GameObject("Sound").transform;
        from.SetParent(transform, false);
        from.localPosition = Vector3.up * Chest;
        sound = from.gameObject.AddComponent<AudioSource>();
        sound.playOnAwake = false;
        sound.spatialBlend = 1;
        sound.rolloffMode = AudioRolloffMode.Linear;
        sound.minDistance = 1;
        sound.maxDistance = 10;
        sound.dopplerLevel = 0;
        Apply();
        // The host sends her state once, on connect, which is before her environment's scene loads: without it she
        // never reconciles, so never saves nor reports.
        if (desktop != null && desktop.CompanionState(2) != null)
            FromHost(desktop.CompanionState(2));
    }

    void OnDestroy()
    {
        if (voice != null)
            Destroy(voice.gameObject);
        foreach (var g in eyeGlows)
            if (g != null)
                Destroy(g.gameObject);
        if (eyeGlow != null)
            Destroy(eyeGlow);
        if (desktop != null)
            desktop.Companion -= FromHost;
        if (listen != null)
            listen.Changed -= Listening;
        OVRManager.HMDMounted -= Mounted;
        OVRManager.HMDUnmounted -= Unmounted;
    }

    /// The wrist hub's tile: out if in, in if out.
    public void Toggle() => Call(!mind.IsOut, "the tile");

    void Call(bool @out, string by)
    {
        if (@out && !Present())
        {
            Debug.Log($"zr: iris asleep, not called out ({by}): no session");
            ZrToast.Warn("iris is asleep", "Her session isn't running, so she stays in the core.");
            return;
        }
        Debug.Log($"zr: iris called {(@out ? "out" : "back")} ({by})");
        Cut();
        mind.Call(@out);
        thinkAt = 0;
    }

    bool Present()
    {
        if (desktop == null || !desktop.Connected)
            return false;
        // herdr's `iris` up: the orb's own reading of the `claude` status module (ZrOrbPresence), empty when asleep.
        // The host says `absent` without herdr or her session (herdr.rs): not up either.
        if (!desktop.Status.TryGetValue("claude", out var v))
            return false;
        string state = v.Split('\n')[0].Split('\t')[0];
        return state != "" && state != "absent";
    }

    void FromHost(string json)
    {
        ZrCompanionMessage m;
        try
        {
            m = JsonUtility.FromJson<ZrCompanionMessage>(json);
        }
        catch (System.Exception)
        {
            return;
        }
        if (m == null)
            return;
        if (m.type == "event")
        {
            if (m.kind != "window_opened" && m.kind != "notification")
                return;
            var panel = m.kind == "window_opened" ? desktop.PanelOf(m.window) : null;
            eventAt = panel != null ? panel.transform.position : ToastSpot();
            answering = m.id;
            mind.Notice();
            thinkAt = 0;
            return;
        }
        if (m.companion != 2)
            return;
        if (m.type == "state")
        {
            reconciled = true;
            var st = JsonUtility.FromJson<ZrAvatarState>(json);
            if (st != null && st.updated > updated && st.state != null)
            {
                mind.Company = st.state.company;
                mind.Curiosity = st.state.curiosity;
                updated = st.updated;
                Debug.Log($"zr: iris restored (company {mind.Company:F2}, curiosity {mind.Curiosity:F2})");
            }
            else
                Save();  // ours is newer, or the host has none
        }
        else if (m.type == "intent")
        {
            // Claude's plan comes first: the small LLM's choices wait until it ends, as the fox's.
            if (planId != 0)
                ReportIntent(m.id, "refused");
            else
                BeginStep(new ZrStep { intent = m.intent, target = m.target, behaviour = m.behaviour, window = m.window,
                                       seconds = m.seconds, gesture = m.gesture }, m.id);
        }
        else if (m.type == "plan")
        {
            thinkingSince = -1;
            Plan(m);
        }
        else if (m.type == "ack")
        {
            // While she thinks: her voice only, the card keeps their words and her dots.
            Debug.Log($"zr: iris acknowledges ({m.id}): {m.text}");
            voice.Expect(m.id, 0);
        }
        else if (m.type == "thought")
            thinkingSince = -1;
        else if (m.type == "look")
            Look(m.id);
        else if (m.type == "say")
        {
            thinkingSince = -1;
            SayNow(m.id, m.text);
        }
        else if (m.type == "heard")
            Heard(m);
    }

    // Thinking over what the user said: their words with dots running under them on her card, held, until she answers.
    void Thinking()
    {
        if (thinkingSince >= 0 && Time.time - thinkingSince > ThinkMost)
            thinkingSince = -1;
        says.Dots = thinkingSince >= 0;
    }

    // What she says (`say`, alone or a plan's step; `id` and `step` its voice's): heard if her voice is on, else read.
    bool Speak(string text, long id, int step)
    {
        if (says == null || !says.Ready)
            return false;
        voice.Expect(id, step);
        unvoiced = null;
        if (ZrSoundLevels.Of(ZrSoundLevels.Kind.Voice) <= 0 || ZrSoundLevels.Of(ZrSoundLevels.Kind.Overall) <= 0)
            return says.Say(text);
        unvoiced = text;
        unvoicedAt = Time.time;
        says.Hide();
        return true;
    }

    void Unvoiced()
    {
        if (unvoiced == null)
            return;
        if (voice.Heard)
            unvoiced = null;
        else if (Time.time - unvoicedAt > VoiceLate)
        {
            Debug.Log("zr: iris's voice didn't come: her card shows it");
            says.Say(unvoiced);
            unvoiced = null;
        }
    }

    // Claude looking (ZrOrbPresence): her eyes glow, each a halo facing the viewer, on her eyes as her head turns.
    void EyeGlows()
    {
        if (eyeGlow == null)
            return;
        // Listening to the user, as when Claude looks through them; thinking it over, a slow pulse: she's about to answer.
        float listening = listen != null && listen.Listening ? 1 : 0;
        float thinking = thinkingSince >= 0 ? 0.45f + 0.35f * Mathf.Sin((Time.time - thinkingSince) * 2 * Mathf.PI * 0.8f) : 0;
        float level = Whole && headBone != null ? Mathf.Max(presence != null ? presence.Looking : 0, Mathf.Max(listening, thinking)) : 0;
        bool on = level > 0.01f;
        if (eyeGlows[0].gameObject.activeSelf != on)
            foreach (var g in eyeGlows)
                g.gameObject.SetActive(on);
        if (!on)
            return;
        eyeGlow.SetFloat("_Strength", EyeGlowStrength * level);
        eyeGlows[0].position = headBone.TransformPoint(LeftEye);
        eyeGlows[1].position = headBone.TransformPoint(RightEye);
    }

    // What she sees, for Claude: from her eyes along her gaze; in the core she has none.
    void Look(long id)
    {
        if (!Whole)
        {
            Debug.Log($"zr: iris look ({id}) refused: in the core");
            desktop?.SendCompanion(JsonUtility.ToJson(new ZrLookReport
                { type = "look", id = id, error = "iris is in the core: a plan with behave out brings her out" }));
            return;
        }
        eyes.Look(id, Eyes, Gaze, desktop);
    }

    // The user talking to her (ZrListen): her card says she listens while they hold it, then waits on the words.
    void Listening(bool on)
    {
        if (says == null)
            return;
        // Talking over her: her voice and her thinking stop for what comes next.
        voice.Expect(-1, -1);
        thinkingSince = -1;
        thinkingOver = null;
        unvoiced = null;
        says.Say(on ? "listening…" : "…");
    }

    // What the host made of it: their words on her card until she answers (her say replaces it), or why not.
    void Heard(ZrCompanionMessage m)
    {
        if (says == null)
            return;
        if (m.given)
        {
            // She has their words: thinking, shown until she answers.
            thinkingSince = Time.time;
            says.Say(thinkingOver ?? "", true);
            return;
        }
        if (!string.IsNullOrEmpty(m.error))
        {
            Debug.Log($"zr: iris didn't hear ({m.id}): {m.error}");
            says.Say($"({m.error})");
            return;
        }
        Debug.Log($"zr: iris heard ({m.id}): {m.text.Length} characters");
        thinkingOver = $"“{m.text}”";
        says.Say(thinkingOver);
    }

    // A say on its own (companion_say): by her if she is out, else above the orb; the host hears when it showed.
    void SayNow(long id, string text)
    {
        if (string.IsNullOrEmpty(text) || !Speak(text, id, 0))
            return;
        Debug.Log($"zr: iris says ({id}, {ZrAvatarSay.ReadingTime(text):F1} s): {text.Length} characters");
        Report(new ZrAvatarReport { type = "said", id = id });
    }

    void Save()
    {
        savedAt = Time.time;
        if (!reconciled || desktop == null || rig == null)
            return;
        updated = ZrPetState.Now();
        Vector3 t = (desktop != null && desktop.Space != null ? desktop.Space : rig.trackingSpace).InverseTransformPoint(transform.position);
        desktop.SendCompanion(JsonUtility.ToJson(new ZrAvatarState
        {
            updated = updated,
            tracking = new[] { t.x, t.y, t.z },
            state = new ZrAvatarState.Body
            {
                company = mind.Company, curiosity = mind.Curiosity, present = Present(),
                behaviour = mind.Current.ToString().ToLowerInvariant(), environment = gameObject.scene.name,
            },
        }));
    }

    // An intent, or a plan's step: one she can carry out (refused if not, or without her session), replacing one going
    // (reported cut).
    bool BeginStep(ZrStep s, long id)
    {
        bool known = s.intent == "behave" ? s.behaviour == "out" || s.behaviour == "in" || s.behaviour == "play" && pet != null
            : s.intent == "go_to" ? s.target == "user" || s.target == "event"
            : s.intent == "point_at" ? s.target == "event" || s.target == "pet" && pet != null
            : s.intent == "gesture" ? s.gesture == "nod" || s.gesture != null && lengths.ContainsKey(s.gesture)
            : s.intent == "look_at" ? s.target != "pet" || pet != null
            : s.intent == "say" ? !string.IsNullOrEmpty(s.text) && says != null
            : s.intent == "wait";
        if (!known || !Present())
        {
            ReportIntent(id, "refused");
            return false;
        }
        if (intentId != 0 && intentId != PlanStep)
            ReportIntent(intentId, "cut");
        intentId = id;
        step = s;
        stepAt = Time.time;
        stepBegan = -1;
        stepMoved = false;
        // A step's walk or gesture gives way to the new one; Follow's and Come's walks are their own to finish.
        if (mind.Current == ZrAvatarMind.Behaviour.Intent)
            Halt();
        if (act != null)
            EndAct();
        mind.Ask(s.intent != "behave" ? ZrAvatarMind.Behaviour.Intent
                 : s.behaviour == "out" ? ZrAvatarMind.Behaviour.Out
                 : s.behaviour == "play" ? ZrAvatarMind.Behaviour.Play : ZrAvatarMind.Behaviour.Leave);
        thinkAt = 0;
        Debug.Log($"zr: iris asked {s.intent} {s.target}{s.behaviour}{s.gesture} {(s.seconds > 0 ? s.seconds + " s" : "")} " +
                  $"({(id == PlanStep ? $"plan {planId} step {planAt}" : $"intent {id}")})");
        return true;
    }

    // The step going: begun once the mind takes it up, ended when done or given up on.
    void StepTick(Vector3 eye)
    {
        if (intentId == 0)
            return;
        var b = mind.Current;
        bool whole = drawn >= 1 && moving == 0;
        string outcome = null;
        if (!Present())
            outcome = "refused";
        else if (step.intent == "behave")
        {
            // Play is done once the game is on: it goes on by itself, longer than a plan.
            if (step.behaviour == "play" ? b == ZrAvatarMind.Behaviour.Play
                : step.behaviour == "out" ? mind.IsOut && whole && b != ZrAvatarMind.Behaviour.Out : b == ZrAvatarMind.Behaviour.In)
                outcome = "done";
        }
        else if (b == ZrAvatarMind.Behaviour.Intent)
        {
            if (stepBegan < 0)
            {
                stepBegan = Time.time;
                if (step.intent == "go_to")
                    Move(eye, b);
                else if (step.intent == "point_at")
                {
                    // Turned so it is a little to her right, then the point (below, once turned).
                    pointTarget = StepTarget(eye);
                    Vector3 to = Flat(pointTarget - transform.position);
                    if (to.sqrMagnitude > 1e-4f)
                        Go(transform.position, Quaternion.LookRotation(to) * Quaternion.Euler(0, -PointAside, 0));
                    else
                        stepMoved = true;
                }
                else if (step.intent == "gesture")
                    Act(step.gesture);
                // Her voice for it, now its step has come: the plan's id and the step from 1.
                else if (step.intent == "say" && Speak(step.text, planId, planAt + 1))
                {
                    Report(new ZrAvatarReport { type = "said", id = planId, step = planAt + 1 });
                }
            }
            if (step.intent == "point_at" && stepMoved && act == null && moving == 0)
            {
                stepMoved = false;
                pointErrors.Clear();
                Act("point");
            }
            bool over = step.intent == "go_to" ? stepMoved
                : step.intent == "point_at" || step.intent == "gesture" ? act == null && moving == 0 && Time.time > actAt
                : step.intent == "say" ? Time.time - stepBegan >= ZrAvatarSay.ReadingTime(step.text) && !voice.Speaking
                : Time.time - stepBegan >= Mathf.Max(step.seconds, 1);
            if (over)
                outcome = "done";
        }
        // Given up StepMost s past what it should take, counted from when it began (it may wait for her to come out or
        // finish looking into something): its seconds, its gesture, a walk's StepWalk more.
        float most = StepMost + step.seconds + (act != null ? actFor : 0) + (step.intent == "go_to" || step.intent == "point_at" ? StepWalk : 0)
                     // Twice its reading time for a say: her voice may take longer than reading it.
                     + (step.intent == "say" ? 2 * ZrAvatarSay.ReadingTime(step.text) : 0);
        if (outcome == null && Time.time - (stepBegan >= 0 ? stepBegan : stepAt) > most)
            outcome = "expired";
        if (outcome != null)
            EndStep(outcome);
    }

    void EndStep(string outcome)
    {
        long id = intentId;
        intentId = 0;
        mind.Drop();
        if (mind.Current == ZrAvatarMind.Behaviour.Intent)
            mind.Finished(ZrAvatarMind.Behaviour.Intent);
        ReportIntent(id, outcome);
    }

    // A plan from the host: it replaces one going (reported cut) and takes over from an intent going.
    void Plan(ZrCompanionMessage m)
    {
        if (planId != 0)
            EndPlan("cut");
        if (intentId != 0 && intentId != PlanStep)
            EndStep("cut");
        intentId = 0;
        planId = m.id;
        planSteps = m.steps ?? new ZrStep[0];
        planAt = 0;
        planUntil = Time.time + Mathf.Clamp(m.seconds, 2, 15);
        stepNext = false;
        Debug.Log($"zr: iris plan {m.id}: {planSteps.Length} steps in {m.seconds} s");
        if (planSteps.Length == 0)
            EndPlan("refused");
        else if (PlanStepBegin())
            ReportPlan(m.id, "started");
    }

    // Starts the plan's step planAt; false if it couldn't, and the plan is then over.
    bool PlanStepBegin()
    {
        var s = planSteps[planAt];
        if (s.target == "window" && (desktop == null || desktop.PanelOf(s.window) == null))
        {
            Debug.Log($"zr: iris plan {planId}: window {s.window} isn't on a panel");
            EndPlan("aborted");
            return false;
        }
        var e = new ZrStep { intent = s.intent, target = s.target == "window" ? "event" : s.target, behaviour = s.behaviour,
                             window = s.window, seconds = s.seconds, gesture = s.gesture, u = s.u, v = s.v, text = s.text };
        if (s.target == "window")
            eventAt = desktop.PanelOf(s.window).transform.position;
        if (!BeginStep(e, PlanStep))
        {
            if (planId != 0)
                EndPlan("refused");
            return false;
        }
        return planId != 0;
    }

    void PlanTick()
    {
        if (planId == 0)
            return;
        if (Time.time > planUntil)
        {
            if (intentId == PlanStep)
            {
                intentId = 0;
                mind.Drop();
                if (mind.Current == ZrAvatarMind.Behaviour.Intent)
                    mind.Finished(ZrAvatarMind.Behaviour.Intent);
            }
            EndPlan("expired");
            return;
        }
        if (stepNext && intentId == 0)
        {
            stepNext = false;
            PlanStepBegin();
        }
    }

    // A step ended: on to the next if it was done, else the plan ends there.
    void StepEnded(string outcome)
    {
        if (planId == 0)
            return;
        if (outcome != "done")
            EndPlan(outcome == "cut" ? "cut" : outcome == "expired" ? "expired" : "aborted");
        else if (++planAt >= planSteps.Length)
            EndPlan("done");
        else
            stepNext = true;
    }

    void EndPlan(string outcome)
    {
        long id = planId;
        planId = 0;
        planSteps = null;
        stepNext = false;
        ReportPlan(id, outcome);
    }

    // The user called her, sent her back or held a hand out: what she was asked is cut short.
    void Cut()
    {
        if (intentId != 0)
            EndStep("cut");
        if (planId != 0)
            EndPlan("cut");
    }

    void ReportPlan(long id, string outcome)
    {
        Debug.Log($"zr: iris plan {id} {outcome} at step {planAt}");
        Report(new ZrAvatarReport { type = "plan", id = id, outcome = outcome, step = planAt });
    }

    void ReportIntent(long id, string outcome)
    {
        if (id == PlanStep)
        {
            StepEnded(outcome);
            return;
        }
        Debug.Log($"zr: iris intent {id} {outcome}");
        Report(new ZrAvatarReport { type = "intent", id = id, outcome = outcome });
    }

    void Report(ZrAvatarReport r)
    {
        if (desktop == null)
            return;
        r.at = desktop.HostNow();
        desktop.SendCompanion(JsonUtility.ToJson(r));
    }

    // What a step looks or points at: the user, the event's or window's panel (else where the event showed; pointing,
    // the panel's point u, v from its top left), the fox's head, or the deck's edge beyond her.
    Vector3 StepTarget(Vector3 eye)
    {
        if (step.target == "event")
        {
            var panel = desktop != null && step.window != 0 ? desktop.PanelOf(step.window) : null;
            if (panel != null && step.intent == "point_at")
                return panel.transform.TransformPoint(new Vector3(step.u - 0.5f, 0.5f - step.v, 0));
            return panel != null ? panel.transform.position : eventAt;
        }
        if (step.target == "pet" && pet != null)
            return pet.Head;
        if (step.target == "rail" && area != null)
        {
            Vector3 outward = Flat(transform.position - area.transform.position);
            outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : transform.forward;
            return area.transform.position + outward * area.radius + Vector3.up * 1.2f;
        }
        return eye;
    }

    // Where a notification shows: ahead of the user, a little up; near enough to look toward.
    Vector3 ToastSpot()
    {
        var eye = rig.centerEyeAnchor;
        var f = Flat(eye.forward);
        return eye.position + (f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward) * 1.5f + Vector3.up * 0.2f;
    }

    void Unmounted() => unmountedAt = Time.realtimeSinceStartup;

    void Mounted()
    {
        if (unmountedAt >= 0 && Time.realtimeSinceStartup - unmountedAt >= Pause)
        {
            returned = true;
            quiet = 0;
        }
        unmountedAt = -1;
    }

    ZrStream WorkingPanel()
    {
        if (desktop == null)
            return null;
        foreach (var p in desktop.Panels)
            if (p.Working)
            {
                worked = p;
                workedAt = Time.time;
                return p;
            }
        return worked != null && Time.time - workedAt < WorkHold ? worked : null;
    }

    void Update()
    {
        if (rig == null)
            return;
        Vector3 eye = rig.centerEyeAnchor.position;
        Triangle(eye);
        Senses(eye);
        if (Time.time >= thinkAt)
            Think(eye);
        StepTick(eye);
        PlanTick();
        if (Time.time - savedAt >= SaveEvery)
            Save();
        Carry(eye);
        Game();
        BallStreak();
        Watched(eye);
        Thinking();
        Unvoiced();
        EyeGlows();
        // Above her head while she is out, else above the orb she is; her voice from the same place, the card held
        // while she speaks.
        Vector3 speaker = Whole && headBone != null ? headBone.position : presence != null ? presence.Heart : transform.position;
        voice.At(speaker);
        if (says != null)
        {
            says.Held = voice.Speaking || listen.Listening || thinkingSince >= 0;
            says.Over(speaker, !Whole);
        }
    }

    void Senses(Vector3 eye)
    {
        float dt = Time.deltaTime;
        bool shown = drawn >= 1 && moving == 0;
        Vector3 chest = transform.position + Vector3.up * Chest;
        attended = shown && Vector3.Angle(rig.centerEyeAnchor.forward, chest - eye) < AttendDegrees ? attended + dt : 0;
        quiet = attended > 0 || WorkingPanel() != null ? 0 : quiet + dt;
        // A hand held out to her (out only: in, she is the orb, and the triangle calls her).
        bool any = false;
        for (int i = 0; i < 2; i++)
        {
            if (!ZrInput.Hand(i == 0, out _, out var wrist))
            {
                beckonFor[i] = 0;
                hadWrist[i] = false;
                continue;
            }
            float speed = hadWrist[i] && dt > 0 ? Vector3.Distance(wrist, lastWrist[i]) / dt : BeckonStill;
            lastWrist[i] = wrist;
            hadWrist[i] = true;
            Vector3 reach = wrist - eye;
            float below = -reach.y;
            bool held = shown && below >= BeckonBelow && below <= BeckonBelowMax && Flat(reach).magnitude >= BeckonOut &&
                        Vector3.Angle(Flat(reach), Flat(chest - eye)) <= BeckonDegrees && speed < BeckonStill;
            beckonFor[i] = held ? beckonFor[i] + dt : 0;
            any |= beckonFor[i] >= BeckonHold;
        }
        if (any && !beckoned)
        {
            Debug.Log("zr: iris beckoned");
            Cut();
        }
        beckoned = any;
    }

    void Think(Vector3 eye)
    {
        thinkAt = Time.time + ThinkSeconds;
        var was = mind.Current;
        var s = new ZrAvatarMind.Senses
        {
            Present = Present(),
            Working = WorkingPanel() != null,
            Attending = attended >= AttendSeconds,
            Returned = returned,
            Quiet = quiet,
            Beckoned = beckoned,
            PlaceBad = drawn >= 1 && moving == 0 && PlaceBad(eye),
            BallFree = BallFree(),
        };
        returned = false;
        var b = mind.Think(ThinkSeconds, s);
        if (b != was)
            Begin(was, b, eye);
    }

    void Begin(ZrAvatarMind.Behaviour was, ZrAvatarMind.Behaviour b, Vector3 eye)
    {
        Debug.Log($"zr: iris {b.ToString().ToLowerInvariant()} ({mind.Why})");
        // Out of the user's way mid-game, it pauses (the ball let go if she has it) and picks up after.
        if (was == ZrAvatarMind.Behaviour.Play)
            EndGame(mind.InGame);
        if (b == ZrAvatarMind.Behaviour.Play && was != ZrAvatarMind.Behaviour.Follow)
            BeginGame();
        else if (b == ZrAvatarMind.Behaviour.Play)
        {
            fetch = Fetch.Waiting;
            fetchAt = fetchMoved = Time.time;
        }
        Report(new ZrAvatarReport
        {
            type = "behaviour", from = was.ToString().ToLowerInvariant(), to = b.ToString().ToLowerInvariant(),
            @event = b == ZrAvatarMind.Behaviour.Investigate ? answering : 0,
        });
        Save();
        switch (b)
        {
            case ZrAvatarMind.Behaviour.Out:
                if (drawn <= 0)
                {
                    Place(eye, PlaceDistance, out var at, out var facing);
                    transform.SetPositionAndRotation(at, facing);
                }
                Sound(rez, 0.8f);
                break;
            case ZrAvatarMind.Behaviour.Leave:
                Halt();
                moving = 0;
                Sound(derez, 0.8f);
                break;
            case ZrAvatarMind.Behaviour.Follow:
            case ZrAvatarMind.Behaviour.Come:
                Move(eye, b);
                break;
        }
    }

    void Sound(AudioClip clip, float volume)
    {
        if (clip == null)
            return;
        // One cuts the other short: called back mid-rez, she doesn't finish the bell.
        sound.Stop();
        sound.clip = clip;
        sound.volume = volume * ZrSoundLevels.Of(ZrSoundLevels.Kind.Companions);
        sound.Play();
    }

    // Carries out the behaviour: how much of her is drawn, where she stands, her clip and her look.
    void Carry(Vector3 eye)
    {
        var b = mind.Current;
        float dt = Time.deltaTime;
        // A move belongs to Follow, Come or a step; anything else that wins stops her where she is.
        if (moving != 0 && b != ZrAvatarMind.Behaviour.Follow && b != ZrAvatarMind.Behaviour.Come &&
            b != ZrAvatarMind.Behaviour.Intent && b != ZrAvatarMind.Behaviour.Play)
        {
            if (moving == 1)
                transform.SetPositionAndRotation(blinkAt, blinkFacing);
            Halt();
            moving = 0;
        }
        if (moving == 1)
        {
            drawn = Mathf.MoveTowards(drawn, 0, dt / Blink);
            if (drawn <= 0)
            {
                transform.SetPositionAndRotation(blinkAt, blinkFacing);
                moving = 2;
                Sound(rez, 0.35f);
            }
        }
        else if (moving == 2)
        {
            drawn = Mathf.MoveTowards(drawn, 1, dt / Blink);
            if (drawn >= 1)
                Arrived(b);
        }
        else if (moving == 3)
            Glide(b, dt);
        else
        {
            float to = mind.IsOut ? 1 : 0;
            if (drawn != to)
            {
                drawn = Mathf.MoveTowards(drawn, to, dt / (to > 0 ? RezOut : RezIn));
                if (drawn >= 1 && b == ZrAvatarMind.Behaviour.Out || drawn <= 0 && b == ZrAvatarMind.Behaviour.Leave)
                    mind.Finished(b);
            }
        }
        Apply();
        Lift(dt);
        if (drawn <= 0 || animator == null)
            return;

        // The clip for what she does; the gestures play once and hand back to her idle by themselves. At rest, now and
        // then a loop of her second idle. Gliding, her idle (Glide); a step's gesture or point, the
        // act.
        b = mind.Current;
        if (act != null && Time.time - actAt >= actFor)
            EndAct();
        if (playing == "idle2" && Time.time >= idleShiftAt + Idle2For)
            idleShiftAt = Time.time + Idle2Every * Random.Range(0.7f, 1.4f);
        if (moving != 3)
        {
            string want = act != null && act != "nod" ? act : b switch
            {
                ZrAvatarMind.Behaviour.Watch => "fold_arms",
                ZrAvatarMind.Behaviour.Greet => "wave",
                ZrAvatarMind.Behaviour.Investigate => "look",
                _ => Time.time >= idleShiftAt ? "idle2" : "idle",
            };
            Play(want, 0.6f);
        }
        if (b == ZrAvatarMind.Behaviour.Greet && mind.Since >= WaveFor || b == ZrAvatarMind.Behaviour.Investigate && mind.Since >= LookFor)
            mind.Finished(b);

        // At rest, a glance at the fox when it starts something new near her.
        if (pet != null && pet.isActiveAndEnabled && pet.Doing != petDoing)
        {
            if (petDoing != null && b == ZrAvatarMind.Behaviour.Rest && moving == 0 &&
                Flat(pet.transform.position - transform.position).magnitude < GlanceNear)
                glanceUntil = Time.time + Glance;
            petDoing = pet.Doing;
        }

        // Where she looks: walking, where she goes; the user, the panel they work (and now and then them), the event,
        // what a step looks or points at, or the fox for a glance.
        var panel = WorkingPanel();
        Vector3 head = transform.position + Vector3.up * 1.55f;
        // Gliding, her head leads her body round the way's turns.
        Vector3 at = moving == 3 && stride == Stride.Glide && route.Count > 0
            ? Ahead(LookLead) + Vector3.up * 1.4f
            : act == "point" ? pointTarget
            : act == "look" ? head + transform.forward * 5
            : b switch
            {
                ZrAvatarMind.Behaviour.Investigate => eventAt,
                ZrAvatarMind.Behaviour.Intent when step != null && step.intent == "look_at" => StepTarget(eye),
                ZrAvatarMind.Behaviour.Watch when panel != null && Mathf.Repeat(Time.time, 9) < 6.5f => panel.transform.position,
                ZrAvatarMind.Behaviour.Rest when Time.time < glanceUntil && pet != null => pet.Head,
                _ => eye,
            };
        look.target = look.weight <= 0 ? at : Vector3.Lerp(look.target, at, 1 - Mathf.Exp(-dt / 0.3f));
        // The nod: what she looks at dips and comes back up, twice.
        float nod = act == "nod" ? Time.time - actAt : -1;
        if (nod >= 0 && nod < NodEach * Nods)
            look.target = at + Vector3.down * Vector3.Distance(head, at) * NodDepth * Mathf.Sin(Mathf.PI * nod / NodEach % Mathf.PI);
        look.weight = Mathf.MoveTowards(look.weight, drawn >= 1 ? 1 : 0, dt);
        // The point: the arm aimed over the clip's hold, eased in and out with it.
        float p = act == "point" ? Time.time - actAt : -1;
        look.pointAt = pointTarget;
        look.point = p < 0 ? 0 : Mathf.SmoothStep(0, 1, Mathf.InverseLerp(PointUp, PointHeld, p)) *
                                 (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(PointDown, PointDone - 0.2f, p)));
    }

    void LateUpdate()
    {
        // Her right arm is the point's while she points (or flicks the ball).
        if (sway != null && look != null)
            sway.right = 1 - look.point;
        // The point's aim once fully raised, after the IK has had its frame (A4 later: within 3 degrees).
        if (act == "point" && look != null && look.point >= 0.99f)
            pointErrors.Add(look.error);
    }

    void Play(string clip, float fade)
    {
        if (clip == playing)
            return;
        animator.CrossFadeInFixedTime(clip, fade, 0, 0);
        playing = clip;
    }

    // A gesture or a point, once; the nod is her look's (Carry).
    void Act(string name)
    {
        act = name;
        actAt = Time.time;
        actFor = name == "nod" ? NodEach * Nods + 0.2f : name == "point" ? PointDone
            : name == "look" ? LookFor : lengths.TryGetValue(name, out var l) ? l - 0.3f : 2;
        if (name != "nod")
        {
            playing = null;
            Play(name, 0.4f);
        }
        Debug.Log($"zr: iris {(name == "point" ? "points" : "gesture " + name)}");
    }

    void EndAct()
    {
        if (act == "point" && pointErrors.Count > 0)
        {
            pointErrors.Sort();
            Debug.Log($"zr: iris pointed: error p50 {pointErrors[pointErrors.Count / 2]:F1}, " +
                      $"p95 {pointErrors[(int)(pointErrors.Count * 0.95f)]:F1} degrees over {pointErrors.Count} frames");
        }
        act = null;
    }

    // To a new place: by her place's rules, beside a panel she was asked to go to, or near the user when called.
    void Move(Vector3 eye, ZrAvatarMind.Behaviour b)
    {
        var by = b == ZrAvatarMind.Behaviour.Intent && step != null && step.target == "event" && desktop != null
            ? desktop.PanelOf(step.window) : null;
        Place(eye, b == ZrAvatarMind.Behaviour.Come || b == ZrAvatarMind.Behaviour.Intent && by == null
                  ? ComeDistance : PlaceDistance, out var at, out var facing, by);
        Go(at, facing);
    }

    // Glides to `at` and turns to `facing`: along the NavMesh's path if there is one, else dissolving and rezzing there.
    void Go(Vector3 at, Quaternion facing)
    {
        Halt();
        goalFacing = facing;
        route.Clear();
        routeAt = 0;
        speed = speedRate = 0;
        faced = false;
        glidedFrom = Time.time;
        Vector3 from = transform.position;
        at.y = from.y;
        stride = Stride.Glide;
        moving = 3;
        floats = true;
        if (Flat(at - from).magnitude < Arrive)
        {
            stride = Stride.Face;
            floats = Quaternion.Angle(transform.rotation, facing) > FloatTurn;
            return;
        }
        if (Flat(at - from).magnitude < CornerReach)
        {
            route.Add(at);
            return;
        }
        if (NavMesh.SamplePosition(from, out var a, 1, NavMesh.AllAreas) &&
            NavMesh.SamplePosition(at, out var z, 1, NavMesh.AllAreas) &&
            NavMesh.CalculatePath(a.position, z.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete)
        {
            float length = 0;
            var corners = path.corners;
            for (int i = 1; i < corners.Length - 1; i++)
                route.Add(OffLedge(corners[i], from.y));
            route.Add(at);
            Vector3 last = from;
            foreach (var c in route)
            {
                length += Flat(c - last).magnitude;
                last = c;
            }
            Debug.Log($"zr: iris glides {length:F1} m ({route.Count} legs)");
            return;
        }
        Debug.Log("zr: iris has no path, so moves by dissolving");
        moving = 1;
        blinkAt = at;
        blinkFacing = facing;
        Sound(derez, 0.35f);
    }

    // A path's corner kept out from the core's ledge by her width.
    Vector3 OffLedge(Vector3 c, float y)
    {
        c.y = y;
        if (area == null || area.inner <= 0)
            return c;
        Vector3 core = area.transform.position;
        Vector3 off = Flat(c - core);
        float least = area.inner + LedgeClear + PlaceMargin;
        if (off.magnitude < least && off.sqrMagnitude > 1e-6f)
            c = new Vector3(core.x, y, core.z) + off.normalized * least;
        return c;
    }

    // Stops a glide where she is; she settles (Carry).
    void Halt()
    {
        speed = speedRate = turnRate = 0;
        if (moving == 3)
            moving = 0;
    }

    // The glide, its parts overlapping: she sets off while still rising, steers for a point a little on along her way
    // (the corners round into arcs), eases up to speed and down to her place, turning to face as asked and settling
    // over its last stretch; what's left of the turn she finishes there, on her feet or lifted a little.
    void Glide(ZrAvatarMind.Behaviour b, float dt)
    {
        // Cut off mid-dissolve by a new move, she comes back whole as she goes.
        drawn = Mathf.MoveTowards(drawn, 1, dt / Blink);
        Play("idle", 0.5f);
        if (stride == Stride.Glide)
        {
            if (routeAt < route.Count - 1 && Flat(route[routeAt] - transform.position).magnitude < Mathf.Max(CornerReach, CornerPast))
                routeAt++;
            glideLeft = Left();
            Vector3 aim = Flat(Ahead(Lead) - transform.position);
            Quaternion way = aim.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(aim) : transform.rotation;
            float facing = Mathf.SmoothStep(0, 1, 1 - glideLeft / FaceOver);
            TurnToward(Quaternion.Slerp(way, goalFacing, facing), dt);
            // Slower while the way is still round from her; not for her turn to face at the end.
            float round = aim.sqrMagnitude > 1e-6f ? Vector3.Angle(transform.forward, aim) * (1 - facing) : 0;
            float most = GlideSpeed * Mathf.Clamp01(Mathf.Cos(round * Mathf.Deg2Rad)) *
                         Mathf.SmoothStep(0, 1, Mathf.InverseLerp(Off * 0.5f, Off, hover / Hover));
            float want = Mathf.Min(most, Mathf.Sqrt(2 * GlideBrake * Mathf.Max(0, glideLeft - Arrive)));
            speed = Mathf.Max(0, Mathf.SmoothDamp(speed, want, ref speedRate, SpeedEase, Mathf.Infinity, dt));
            if (aim.sqrMagnitude > 1e-6f)
                transform.position += aim.normalized * Mathf.Min(speed * dt, aim.magnitude);
            if (routeAt == route.Count - 1 && Flat(route[routeAt] - transform.position).magnitude < Arrive)
            {
                var end = route[routeAt];
                transform.position = new Vector3(end.x, transform.position.y, end.z);
                speed = speedRate = 0;
                glideLeft = 0;
                stride = Stride.Face;
            }
            return;
        }
        if (!faced && Mathf.Abs(TurnToward(goalFacing, dt)) < 0.5f && Mathf.Abs(turnRate) < 5)
        {
            transform.rotation = goalFacing;
            faced = true;
        }
        if (faced && hover <= 0.002f && Mathf.Abs(hoverRate) < 0.02f)
        {
            Debug.Log($"zr: iris arrived after {Time.time - glidedFrom:F1} s");
            Arrived(b);
        }
    }

    // The way left along her route (m), and the point `d` m on along it from where she is.
    float Left()
    {
        float left = Flat(route[routeAt] - transform.position).magnitude;
        for (int i = routeAt + 1; i < route.Count; i++)
            left += Flat(route[i] - route[i - 1]).magnitude;
        return left;
    }

    Vector3 Ahead(float d)
    {
        Vector3 from = transform.position;
        for (int i = routeAt; i < route.Count; i++)
        {
            Vector3 leg = Flat(route[i] - from);
            float m = leg.magnitude;
            if (m >= d && m > 1e-6f)
                return from + leg / m * d;
            d -= m;
            from = new Vector3(route[i].x, from.y, route[i].z);
        }
        return from;
    }

    // Turns her as a whole toward `goal`, the rate easing up and down (never past it); the angle left (degrees).
    float TurnToward(Quaternion goal, float dt)
    {
        float angle = Vector3.SignedAngle(transform.forward, goal * Vector3.forward, Vector3.up);
        float want = Mathf.Sign(angle) * Mathf.Min(GlideTurn, Mathf.Sqrt(2 * TurnAccel * Mathf.Abs(angle)));
        turnRate = Mathf.MoveTowards(turnRate, want, TurnAccel * dt);
        float step = turnRate * dt;
        if (Mathf.Abs(step) > Mathf.Abs(angle) || Mathf.Sign(step) != Mathf.Sign(angle))
            step = Mathf.Sign(step) == Mathf.Sign(angle) ? angle : 0;
        transform.rotation = Quaternion.Euler(0, step, 0) * transform.rotation;
        return angle - step;
    }

    // A streak of light on the deck (zr/Streak): one quad the shader lays out between two points, never culled.
    MeshRenderer Streak(Material material)
    {
        var quad = new Mesh { name = "iris trail" };
        quad.SetVertices(new[] { Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero });
        quad.SetUVs(0, new[] { new Vector2(0, -1), new Vector2(0, 1), new Vector2(1, -1), new Vector2(1, 1) });
        quad.SetTriangles(new[] { 0, 1, 3, 0, 3, 2 }, 0);
        quad.bounds = new Bounds(Vector3.zero, Vector3.one * 1e5f);
        var go = new GameObject("Trail");
        go.transform.SetParent(transform.parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = quad;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.enabled = false;
        return r;
    }

    // Her height off the deck and her lean, each a spring: risen while she moves, settling over the glide's last
    // stretch; leaning into her speeding up, slowing and turning, hung from her chest (her arms swing of themselves,
    // ZrAvatarSway).
    void Lift(float dt)
    {
        float top = floats ? Hover : Lifted;
        float target = moving != 3 ? 0
            : stride == Stride.Glide ? top * Mathf.SmoothStep(0, 1, glideLeft / SettleOver)
            : faced ? 0
            : Quaternion.Angle(transform.rotation, goalFacing) > FloatTurn ? top : Mathf.Min(Lifted, top);
        float w = 2 * Mathf.PI * HoverHz;
        hoverRate += (w * w * (target - hover) - 2 * HoverDamping * w * hoverRate) * dt;
        hover += hoverRate * dt;
        if (hover < 0)
            hover = hoverRate = 0;
        float risen = Mathf.SmoothStep(0, 1, hover / Hover);

        // What moves her: speeding up along her way (a gather back as she sets off) and turning at speed.
        bool gliding = moving == 3 && stride == Stride.Glide;
        float ahead = gliding ? speedRate - (Time.time - glidedFrom < Gather ? GatherPush : 0) : 0;
        float aside = gliding ? speed * turnRate * Mathf.Deg2Rad : 0;
        Spring(ref pitch, ref pitchRate, Lean(ahead), LeanHz, LeanDamping, dt);
        Spring(ref roll, ref rollRate, Lean(aside), LeanHz, LeanDamping, dt);

        if (animator != null)
        {
            // Tipped about her chest, so her feet swing as she leans; on her feet, upright.
            var tilt = Quaternion.Euler(pitch * risen, 0, -roll * risen);
            Vector3 chest = Vector3.up * Chest;
            animator.transform.localRotation = tilt;
            animator.transform.localPosition = Vector3.up * (hover + risen * Bob * Mathf.Sin(Time.time * 2 * Mathf.PI / BobEvery)) +
                                               chest - tilt * chest;
        }
        // Her floating pose, the controller's second layer (ZrAvatarImport), taken as she rises.
        if (animator != null && animator.layerCount > 1)
            animator.SetLayerWeight(1, risen);
    }

    // A pendulum's lean (degrees) under `accel` m/s^2.
    static float Lean(float accel) => Mathf.Clamp(Mathf.Atan2(accel, LeanG) * Mathf.Rad2Deg, -LeanMost, LeanMost);

    // A damped spring of `hz` and `damping` toward `target`.
    static void Spring(ref float x, ref float rate, float target, float hz, float damping, float dt)
    {
        float w = 2 * Mathf.PI * hz;
        rate += (w * w * (target - x) - 2 * damping * w * rate) * dt;
        x += rate * dt;
    }

    // The move is over: a step's to end (StepTick), else the behaviour's done. Her place counts from here.
    void Arrived(ZrAvatarMind.Behaviour b)
    {
        moving = 0;
        placedAt = Time.time;
        if (b == ZrAvatarMind.Behaviour.Intent)
            stepMoved = true;
        // The game's turn is the game's to follow (Game), not its end.
        else if (b != ZrAvatarMind.Behaviour.Play)
            mind.Finished(b);
    }

    void Apply()
    {
        bool shown = drawn > 0;
        if (skin != null)
        {
            skin.enabled = shown;
            skin.GetPropertyBlock(block);
            block.SetFloat(RezId, drawn);
            // Her body's feet, lifted with her as she floats: from her root on the deck, her head went past the rez's
            // top as she rose (2026-11-14).
            block.SetFloat(FeetId, animator != null ? animator.transform.position.y : transform.position.y);
            // The orb's presence in her (avatar spec, The design): her heart beats on the orb's pulse (its working
            // tempo, its uneven beat unsure, held when interrupted), her glints run faster while she works; away,
            // dimmer; looking, her eyes brighter. The orb's other moments (an error, a finding) she reads as globals.
            float dt = Time.deltaTime;
            heartPhase = Mathf.Repeat(heartPhase + dt * HeartRate * (core != null ? core.PulseSpeed : 1), 2 * Mathf.PI);
            glintClock += dt * (1 + 2 * Shader.GetGlobalFloat(WorkId));
            block.SetFloat(HeartId, heartPhase);
            block.SetFloat(GlintId, glintClock);
            block.SetFloat(AwayId, presence != null ? presence.Away : 0);
            block.SetFloat(LookingId, presence != null ? presence.Looking : 0);
            skin.SetPropertyBlock(block);
        }
        if (animator != null && animator.enabled != shown)
        {
            animator.enabled = shown;
            // Enabled again, the Animator starts over in its default state, the idle.
            playing = shown ? "idle" : null;
        }
    }

    // Her place by the user: the first of the angles that lands on the deck (pushed back 0.3 m at most), hides no panel,
    // is clear of the panels and not too near them, and from which the worked panel is not too far round; else the one
    // that breaks fewest of those.
    // `by`, a panel she was asked to go to: the angles from the line to it rather than from where the user faces, and
    // turned between them and it.
    void Place(Vector3 eye, float distance, out Vector3 at, out Quaternion facing, ZrStream by = null)
    {
        Vector3 user = eye;
        user.y = transform.position.y;
        Vector3 forward = by != null ? Flat(by.transform.position - eye) : Flat(rig.centerEyeAnchor.forward);
        forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
        var panel = by != null ? by : WorkingPanel();
        at = transform.position;
        facing = transform.rotation;
        int fewest = int.MaxValue;
        foreach (float angle in PlaceAngles)
        {
            Vector3 p = user + Quaternion.Euler(0, angle, 0) * forward * distance;
            Vector3 c = Clamp(p);
            c.y = transform.position.y;
            var f = Facing(c, user, panel);
            int broken = ((c - p).sqrMagnitude > 0.09f ? 1 : 0) + (Flat(c - user).magnitude < TooNear + 0.2f ? 1 : 0) +
                         (HidesAny(eye, c, f) ? 1 : 0) + (NearestPanel(c) < PanelClear ? 1 : 0) +
                         (panel != null && Aside(c, f, panel) > PanelAside ? 1 : 0);
            if (broken < fewest)
            {
                fewest = broken;
                at = c;
                facing = f;
                if (broken == 0)
                    break;
            }
        }
        placedAt = Time.time;
        placedEye = eye;
        placedPanel = panel;
        placedBroken = fewest > 0;
        if (placedBroken)
            Debug.Log($"zr: iris took a place breaking {fewest} rule(s)");
    }

    // Turned to the user, or with a panel worked, halfway between them and it.
    static Quaternion Facing(Vector3 at, Vector3 user, ZrStream panel)
    {
        Vector3 toUser = Flat(user - at).normalized;
        Vector3 to = toUser;
        if (panel != null)
        {
            Vector3 toPanel = Flat(Nearest(panel, at) - at).normalized;
            to = toUser + toPanel;
            if (to.sqrMagnitude < 1e-3f)
                to = toUser;
        }
        return to.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(to.normalized) : Quaternion.identity;
    }

    // How far round from where she faces (degrees) the panel is.
    static float Aside(Vector3 at, Quaternion facing, ZrStream panel) =>
        Vector3.Angle(facing * Vector3.forward, Flat(Nearest(panel, at) - at));

    // The point of the panel nearest `at`, its height ignored (her whole height stands there).
    static Vector3 Nearest(ZrStream panel, Vector3 at)
    {
        var t = panel.transform;
        Vector3 local = t.InverseTransformPoint(at);
        local.x = Mathf.Clamp(local.x, -0.5f, 0.5f);
        local.y = Mathf.Clamp(local.y, -0.5f, 0.5f);
        local.z = 0;
        Vector3 p = t.TransformPoint(local);
        p.y = at.y;
        return p;
    }

    // How far (m) she, at `at`, is from the nearest panel, across the floor.
    float NearestPanel(Vector3 at)
    {
        float d = float.MaxValue;
        if (desktop != null)
            foreach (var p in desktop.Panels)
                d = Mathf.Min(d, Flat(Nearest(p, at) - at).magnitude);
        return d;
    }

    bool HidesAny(Vector3 eye, Vector3 at, Quaternion facing)
    {
        if (desktop != null)
            foreach (var p in desktop.Panels)
                if (Hides(eye, at, facing, p))
                    return true;
        return false;
    }

    // Whether she, standing at `at`, hides part of the panel from the eyes: a ray from them through her head, chest, hips
    // or either shoulder meets the panel's plane behind her, inside the panel (as the fox's). It was a 0.3 m band round
    // the line to the panel's middle, which missed her standing before the rest of a wide panel.
    static bool Hides(Vector3 eye, Vector3 at, Quaternion facing, ZrStream panel)
    {
        var t = panel.transform;
        var plane = new Plane(t.forward, t.position);
        Vector3 side = facing * Vector3.right * 0.22f;
        foreach (var p in new[] { at + Vector3.up * 1.55f, at + Vector3.up * Chest, at + Vector3.up * 0.9f,
                                  at + Vector3.up * 1.4f + side, at + Vector3.up * 1.4f - side })
        {
            var ray = new Ray(eye, p - eye);
            if (!plane.Raycast(ray, out float d) || d < Vector3.Distance(eye, p))
                continue;
            Vector3 local = t.InverseTransformPoint(ray.GetPoint(d));
            if (Mathf.Abs(local.x) < 0.5f && Mathf.Abs(local.y) < 0.5f)
                return true;
        }
        return false;
    }

    Vector3 Clamp(Vector3 p)
    {
        if (area == null)
            return p;
        float outer = area.radius - PlaceMargin, inner = area.inner > 0 ? area.inner + PlaceMargin : 0;
        return area.Clamp(p, outer, inner);
    }

    static Vector3 Flat(Vector3 v)
    {
        v.y = 0;
        return v;
    }

    // Whether her place has gone bad: not while it settles (PlaceSettle; a place that broke a rule, until the user moves
    // or works another panel); else what is wrong with it, logged as it goes bad.
    bool PlaceBad(Vector3 eye)
    {
        if (Time.time - placedAt < PlaceSettle)
            return false;
        if (placedBroken && Flat(eye - placedEye).magnitude < PlaceMoved && WorkingPanel() == placedPanel)
            return false;
        var why = Bad(eye);
        if (why != null && mind.Current != ZrAvatarMind.Behaviour.Follow)
            Debug.Log($"zr: iris's place is bad: {why}");
        return why != null;
    }

    // What is wrong with her place, or null: too near the user (Come brings her to 1 m, which is fine) or too far,
    // hiding the worked panel a moment, a panel come too near her, or the worked one too far round from where she faces.
    string Bad(Vector3 eye)
    {
        float d = Flat(transform.position - eye).magnitude;
        var panel = WorkingPanel();
        float near = NearestPanel(transform.position);
        float aside = panel != null ? Aside(transform.position, transform.rotation, panel) : 0;
        return d < TooNear + 0.1f ? $"{d:F2} m from the user" : d > PlaceFar ? $"{d:F1} m from the user"
            : inWay >= InWayBad ? "in the line to the worked panel" : near < PanelNear ? $"{near:F2} m from a panel"
            : aside > PanelBehind ? $"the worked panel {aside:F0} degrees round" : null;
    }

    // A2: each stretch she spends in the user's way, too near them, or on the core's ledge, logged as it ends.
    void Watched(Vector3 eye)
    {
        bool whole = drawn >= 1 && moving == 0;
        float dt = Time.deltaTime;
        var panel = WorkingPanel();
        Stretch(ref inWay, whole && panel != null && Hides(eye, transform.position, transform.rotation, panel), dt,
                "in the line to the worked panel");
        Stretch(ref tooNear, whole && Flat(transform.position - eye).magnitude < TooNear, dt, $"within {TooNear} m of the user");
        bool ledge = area != null && area.inner > 0 && Flat(transform.position - area.transform.position).magnitude < area.inner;
        Stretch(ref onLedge, whole && ledge, dt, "inside the core's ledge");
    }

    static void Stretch(ref float t, bool now, float dt, string what)
    {
        if (now)
            t += dt;
        else if (t > 0)
        {
            Debug.Log($"zr: iris was {what} for {t:F1} s");
            t = 0;
        }
    }

    void Triangle(Vector3 eye)
    {
        if (!ZrInput.Tips(true, out var leftIndex, out var leftThumb) || !ZrInput.Tips(false, out var rightIndex, out var rightThumb))
        {
            triangleFor = 0;
            triangleArmed = true;
            return;
        }
        float indexGap = Vector3.Distance(leftIndex, rightIndex);
        if (indexGap > Part)
            triangleArmed = true;
        Vector3 apex = (leftIndex + rightIndex) / 2, foot = (leftThumb + rightThumb) / 2, middle = (apex + foot) / 2;
        float rise = apex.y - foot.y;
        Vector3 core = area != null ? area.transform.position : Vector3.zero;
        Vector3 toCore = Flat(core - eye), toward = Flat(middle - eye);
        bool made = indexGap <= Touch && Vector3.Distance(leftThumb, rightThumb) <= Touch && rise >= Apex && rise <= ApexMax &&
                    toward.magnitude >= Reach && Vector3.Angle(toward, toCore) <= Degrees;
        triangleFor = made ? triangleFor + Time.deltaTime : 0;
        if (triangleArmed && triangleFor >= Hold)
        {
            triangleArmed = false;
            Call(!mind.IsOut, "the triangle");
        }
    }

    // ---- Play: fetch with the fox (avatar spec, Play) ----

    // The ball loose on the deck within her call, nobody holding it, and the fox about to fetch it.
    bool BallFree()
    {
        var ball = pet != null ? pet.Toy : null;
        return ball != null && drawn >= 1 && ball.Grounded && ball.Speed < 0.1f &&
               Vector3.Distance(ball.Position, transform.position) < ZrBall.IrisCallFar &&
               Vector3.Distance(pet.transform.position, transform.position) < FoxAbout;
    }

    // Her palm: between her wrist and her index finger's root, where the ball sits.
    Vector3 Palm() => rightHand != null && rightIndex != null
        ? Vector3.Lerp(rightHand.position, rightIndex.position, 0.6f)
        : transform.position + Vector3.up * Chest + transform.right * 0.25f;

    void BeginGame()
    {
        rounds = 0;
        fetch = Fetch.None;
        fetchMoved = Time.time;
    }

    // The game over, or paused: the ball let go if she has it, her hand down.
    void EndGame(bool paused)
    {
        var ball = pet != null ? pet.Toy : null;
        if (ball != null && ball.Held == ZrBall.Holder.Iris)
            ball.Release();
        Debug.Log(paused ? $"zr: iris game paused after {rounds} throws" : $"zr: iris game over after {rounds} throws");
        fetch = Fetch.None;
    }

    void Step(Fetch f)
    {
        fetch = f;
        fetchAt = fetchMoved = Time.time;
    }

    // The game's steps: the ball called into her hand (off the deck, or out of the fox's mouth as it brings it), held
    // a moment, turned toward where it is to land, her hand up toward it and the ball off; then the fox fetches.
    void Game()
    {
        if (mind.Current != ZrAvatarMind.Behaviour.Play || drawn < 1)
            return;
        var ball = pet != null ? pet.Toy : null;
        if (ball == null)
        {
            mind.Finished(ZrAvatarMind.Behaviour.Play);
            return;
        }
        if (ball.InHand)
        {
            Debug.Log("zr: iris the user took the ball");
            mind.Finished(ZrAvatarMind.Behaviour.Play);
            return;
        }
        if (Time.time - fetchMoved > PlayStuck)
        {
            Debug.Log($"zr: iris game stuck ({fetch}, the ball {ball.Held})");
            mind.Finished(ZrAvatarMind.Behaviour.Play);
            return;
        }
        float t = Time.time - fetchAt;
        switch (fetch)
        {
            case Fetch.None:
            case Fetch.Waiting:
            {
                // Waiting: the fox bringing it, she calls it within TakeFrom; loose on the deck and the fox not after
                // it, she calls it from there. After the last round the fox keeps it: it drops it at her feet.
                bool bringing = pet.BringingToIris && Vector3.Distance(ball.Position, transform.position) < TakeFrom;
                bool loose = BallFree() && (fetch == Fetch.None || t > 4 && !pet.Fetching);
                if (ball.Held == ZrBall.Holder.Iris)
                    Step(Fetch.Holding);
                else if ((bringing || loose) && rounds >= Rounds)
                {
                    Debug.Log($"zr: iris game done, {rounds} throws");
                    mind.Finished(ZrAvatarMind.Behaviour.Play);
                }
                else if (bringing || loose)
                {
                    ball.CallToIris(Palm);
                    Step(Fetch.Calling);
                }
                break;
            }
            case Fetch.Calling:
                if (ball.Held != ZrBall.Holder.Iris)
                    Step(Fetch.Waiting);
                else if (t > 0.9f)
                    Step(Fetch.Holding);
                break;
            case Fetch.Holding:
                if (t > HoldFor)
                {
                    tossTo = TossTo(ball);
                    Vector3 to = Flat(tossTo - transform.position);
                    // Turned so it is a little to her right: she flicks with her right hand.
                    if (to.sqrMagnitude > 1e-4f)
                        Go(transform.position, Quaternion.LookRotation(to) * Quaternion.Euler(0, -PointAside, 0));
                    Step(Fetch.Turning);
                }
                break;
            case Fetch.Turning:
                if (moving == 0 || t > 3)
                    Step(Fetch.Flicking);
                break;
            case Fetch.Flicking:
                if (t >= FlickUp && ball.Held == ZrBall.Holder.Iris)
                {
                    ball.Launch(Aim(ball, tossTo));
                    rounds++;
                    launchedAt = Time.time;
                    ballTrailed.Clear();
                }
                if (t >= FlickUp + FlickDown)
                    Step(Fetch.Waiting);
                break;
        }
        if (fetch == Fetch.Waiting && (pet.BringingToIris || !ball.Grounded))
            fetchMoved = Time.time;

        if (look == null)
            return;
        // Her look: on the ball wherever it is; her hand up toward where it goes as she flicks it, else at her side.
        look.target = Vector3.Lerp(look.target, ball.Position, 1 - Mathf.Exp(-Time.deltaTime / 0.2f));
        if (fetch == Fetch.Calling)
        {
            look.pointAt = ball.Position;
            look.point = Mathf.SmoothStep(0, 0.6f, t / 0.3f);
        }
        else if (fetch == Fetch.Flicking)
        {
            look.pointAt = tossTo + Vector3.up * 1.2f;
            look.point = t < FlickUp ? Mathf.SmoothStep(0, 1, t / FlickUp) : 1 - Mathf.SmoothStep(0, 1, (t - FlickUp) / FlickDown);
        }
    }

    // Where to toss it: each of TossAngles round from away from the user, each of TossFar out, the throw run through
    // the ball's own physics, bounces and roll and all; of those that come to rest somewhere fine and not over the
    // core, the one whose rest is nearest Toss m from her. A throw always rolls on past where it lands, so asking its
    // rest to be near where it was aimed found none (2026-11-14). Else short toward the user's side of her.
    Vector3 TossTo(ZrBall ball)
    {
        Vector3 user = rig.centerEyeAnchor.position;
        Vector3 away = Flat(transform.position - user);
        away = away.sqrMagnitude > 1e-4f ? away.normalized : transform.forward;
        float floor = area != null ? area.Floor : transform.position.y;
        Vector3 from = Palm(), best = Vector3.zero;
        float bestOff = float.MaxValue, bestFar = 0, bestAngle = 0, bestRest = 0;
        foreach (float far in TossFar)
            foreach (float a in TossAngles)
            {
                Vector3 p = transform.position + Quaternion.Euler(0, a, 0) * away * far;
                p.y = floor + ZrBall.Radius;
                Vector3 rest = ball.RestsAt(from, Flight(from, p), 5);
                float off = Mathf.Abs(Flat(rest - transform.position).magnitude - Toss);
                if (off < bestOff && Fine(rest, user) && !OverCore(from, rest))
                {
                    best = p;
                    bestOff = off;
                    bestFar = far;
                    bestAngle = a;
                    bestRest = Flat(rest - transform.position).magnitude;
                }
            }
        if (bestOff < float.MaxValue)
        {
            Debug.Log($"zr: iris tosses {bestFar:F1} m at {bestAngle:F0} deg from away, to rest {bestRest:F1} m off");
            return best;
        }
        Debug.Log("zr: iris tosses short: no throw comes to rest where the fox can get it");
        Vector3 near = transform.position - away * 1.5f;
        return new Vector3(near.x, floor + ZrBall.Radius, near.z);
    }

    // A rest spot the fox can reach with room to spare, clear of the user and the panels.
    bool Fine(Vector3 rest, Vector3 user)
    {
        Vector3 c = area != null ? area.transform.position : Vector3.zero;
        Vector3 outward = Flat(rest - c);
        outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : Vector3.forward;
        return pet.Reaches(rest) && pet.Reaches(rest + outward * EdgeClear) && pet.Reaches(rest - outward * EdgeClear) &&
               Flat(rest - user).magnitude >= UserClear && NearestPanel(rest) >= PanelClear;
    }

    // Whether the way from `a` to `b` passes nearer the core than either end: over the core, not round the deck.
    bool OverCore(Vector3 a, Vector3 b)
    {
        Vector3 c = area != null ? area.transform.position : Vector3.zero;
        Vector3 ab = Flat(b - a), ac = Flat(c - a);
        float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector3.Dot(ac, ab) / ab.sqrMagnitude) : 0;
        float least = Flat(a + ab * t - c).magnitude;
        return least < Mathf.Min(Flat(a - c).magnitude, Flat(b - c).magnitude) - 0.5f;
    }

    // At the release, from where the ball really is: the throw to `to`, checked again, else shorter along the same
    // line until one comes to rest somewhere fine; else the shortest.
    Vector3 Aim(ZrBall ball, Vector3 to)
    {
        Vector3 from = ball.Position, user = rig.centerEyeAnchor.position;
        Vector3 v = Flight(from, to);
        foreach (float k in new[] { 1, 0.8f, 0.6f, 0.4f, 0.2f })
        {
            Vector3 p = Vector3.Lerp(new Vector3(from.x, to.y, from.z), to, k);
            v = Flight(from, p);
            Vector3 rest = ball.RestsAt(from, v, 6);
            if (Fine(rest, user) && !OverCore(from, rest))
            {
                if (k < 1)
                    Debug.Log($"zr: iris shortens her toss to {k:P0}");
                return v;
            }
        }
        Debug.Log("zr: iris tosses short, no rest spot fine from her hand");
        return v;
    }

    // The velocity that carries it from `from` to `to` in a flight as long as the distance asks.
    static Vector3 Flight(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        float flat = Flat(d).magnitude, time = FlightBase + FlightPer * flat;
        Vector3 v = Flat(d) / time;
        v.y = (d.y + 0.5f * 9.81f * time * time) / time;
        return v;
    }

    // The ball's streak of her light, for its flight after her flick: from where it was a moment ago to where it is.
    void BallStreak()
    {
        if (ballStreak == null)
            return;
        var ball = pet != null ? pet.Toy : null;
        float since = Time.time - launchedAt;
        bool on = ball != null && since < StreakFor && ball.Free;
        if (ballStreak.enabled != on)
            ballStreak.enabled = on;
        if (!on)
            return;
        ballTrailed.Enqueue((Time.time, ball.Position));
        while (ballTrailed.Count > 1 && Time.time - ballTrailed.Peek().t > BallTrailLag)
            ballTrailed.Dequeue();
        ballStreakBlock.SetVector("_Head", ball.Position);
        ballStreakBlock.SetVector("_Tail", ballTrailed.Peek().p);
        ballStreakBlock.SetFloat("_Width", BallTrailWidth);
        ballStreakBlock.SetFloat("_Fade", TrailBright * (1 - since / StreakFor));
        ballStreak.SetPropertyBlock(ballStreakBlock);
    }

}

/// iris's state for the host (proto/wire.md, companion 2): her needs, what she does, whether her session is up.
[System.Serializable]
public class ZrAvatarState
{
    public string type = "state", kind = "avatar", name = "iris";
    public int companion = 2;
    public long updated;
    public float[] tracking;
    public Body state;

    [System.Serializable]
    public class Body
    {
        public float company, curiosity;
        public string behaviour, environment;
        public bool present;
    }
}

/// COMPANION_EVENT from iris: a behaviour change (`from`, `to`, `event`), or how an intent or plan went (`id`,
/// `outcome`, a plan's `step`).
[System.Serializable]
public class ZrAvatarReport
{
    public string type, from, to, outcome;
    public int companion = 2, step;
    public long id, at, @event;
}
