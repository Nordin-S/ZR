using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Unity.Profiling;
using B = ZrPetMind.Behaviour;

/// The pet (companions spec, The pet): its body and senses around ZrPetMind. It senses the user (where they are and
/// look, which panel they work, their coming back), lets the mind pick a behaviour five times a second, and carries
/// it out: walking the environment's NavMesh (built here over its ZrWalkArea, the core's ledge left out) with the
/// walk or trot clip matched to its speed, settling with sit, lie or sleep, the tail and ears on layers of their own,
/// the head turned toward what it watches. Two reflexes beat every behaviour: out of the line from the user's eyes to
/// the panel they work, and away from their feet; each time it is in the way it is logged with how long (N2).
///
/// How it moves, so it reads as an animal (the clips are a real dog's, art/pets/mocap.py):
/// - Postures change through their own clips (sit_down, get_up, ...), never by blending a stand into a sit.
/// - Clips switch at once and the pose it had eases into the new one (inertialization: the difference decays as a
///   critically damped spring that starts with the old pose's motion), so nothing stops dead or pops.
/// - It steers itself along the NavMesh's path: it turns at the dog's rate, speeding into and out of a turn like a body
///   with weight, its head leading, and walks where it faces, slower while it still has to turn; the agent only plans
///   the path.
/// - Its paws hold the floor (Plant): a paw on the ground stays where it was put while the body turns or moves over it,
///   and steps once the body has gone too far over it, so a turn on the spot is the paws stepping round, not a glide.
/// - Turning, its back curves into the turn and it leans into it; its tail and ears trail on springs.
///
/// It senses gestures at it (Gestures): a hand held out low toward it calls it over (Come), a fingertip stroking its
/// back holds it there content (Petted), the ray on it with a pinch is a poke. It makes a few soft sounds from its
/// head (Say), none while the user works a panel or media plays.
///
/// The ball (ZrBall, made here): thrown, it runs after it, takes it in its mouth, brings it back and drops it at the
/// user's feet with a bow (Fetch). Playful, it plays with the ball by itself, a bow and a swipe at it and after it
/// again, and now and then brings it over; with the user watching, it brings it to them to throw (Play).
public class ZrPet : MonoBehaviour
{
    public ZrPetKind kind;

    // Where it settles by the user: a spot picked at random this near to far from them, whichever way they look (until
    // they can tell it where), kept until the user is outside KeepNear to KeepFar of it.
    const float SpotNear = 0.9f, SpotFar = 1.4f, KeepNear = 0.6f, KeepFar = 2f;
    // The spot is on the side of the user it is already on, within this many degrees, so it doesn't cross their feet.
    const float SpotSide = 110;
    // The user's place as it settles by, smoothed over this many seconds, so their head leaning or looking down at it
    // doesn't move it.
    const float UserSmoothing = 1;
    // It looks for a new spot only once the old one is this far off (metres), so it doesn't shuffle.
    const float Resettle = 0.7f;
    // Its own room on the walk area: off the core's ledge and the parapet by this much more than the user's eyes.
    const float LedgeMargin = 0.15f, RailMargin = 0.25f;
    // The user attends to it after looking within this many degrees of it for AttendSeconds.
    const float AttendDegrees = 12, AttendSeconds = 1;
    // Away from the feet: never nearer than this (spec, Rules).
    const float Feet = 0.5f;
    // Back after a pause: the headset off at least this long.
    const float Pause = 30;
    const float ThinkSeconds = 0.2f;
    // Steering: degrees a second it turns walking, trotting and on the spot, as the dog in the capture does scaled to
    // the fox's size (80-110 at 0.2 m/s there, art/pets/mocap.py's time scale on top); metres a second per second it
    // speeds up and slows.
    const float TurnWalking = 120, TurnTrotting = 80, TurnOnSpot = 90, Accel = 2.5f, Decel = 2f;
    // Further than RunFrom to go when it hurries (coming, greeting, after the ball and back with it), it runs, at
    // RunShare of the run's speed; nearer, it trots, and under 2 m walks. The gallop (Quaternius's) is one 0.57 s
    // stride of 1.1 m: played slower than its own speed it read as slow motion on the headset (2026-11-16), and a
    // gallop's cadence only rises with its speed. Its run is never slower than twice RunBand over RunAbove, so it
    // gets into the run and keeps it through the turns its path takes, whatever a kind's gait speeds.
    const float RunFrom = 4, RunShare = 1.3f;
    // Gaits switch a band either side of the speed between two gaits' speeds, so they don't flicker.
    const float RunBand = 0.1f, TrotBand = 0.05f;
    float RunAbove => (kind.trotSpeed + kind.runSpeed) / 2;
    // Its turning speeds up and slows at this many degrees a second per second, and eases into the heading at this
    // rate per second: no turn starts or stops dead.
    const float TurnAccel = 400, TurnEase = 4;
    // Facing something, the most it is off before it turns to it, standing; settled, before it gets up to turn.
    const float FacedDegrees = 10, TurnAround = 120;
    // Paws: on the ground below this height (metres) while not swinging forward; a planted paw steps once the body has
    // moved this far (metres) or turned this far (degrees) over it. A leg is asked to reach at most Reach of its
    // length, eased in from SoftReach (near straight, a few millimetres more is a big turn of the knee: it snapped).
    // A step takes StepTime, lifts the paw Lift at its middle, and turning on the spot lands ahead by Lead of the turn
    // the body makes in a step.
    const float Ground = 0.035f, StepDrift = 0.07f, StepTwist = 35, SoftReach = 0.92f, Reach = 0.98f;
    const float StepTime = 0.2f, Lift = 0.035f, Lead = 0.5f;
    // How fast a switched clip's difference dies away (inertialization), per second: gone in about half a second,
    // easing out without overshoot.
    const float Ease = 10;
    // Looking: at most this many degrees round from where the clip has its head, and up or down (less lying, its head
    // low); walking, its head leads a turn by this share of it. It glances at the user for GlanceFor seconds every
    // GlanceEvery, at random within each.
    const float LookYaw = 70, LookPitch = 30, LookPitchLying = 15, LeadShare = 0.5f;
    static readonly Vector2 GlanceFor = new Vector2(2, 5), GlanceEvery = new Vector2(4, 12);
    // Turning, its body bends into the turn as a dog's or a cat's does, up to BendMost degrees from the loins to the
    // head (BendShares of it to the spine, chest and neck). Walking, along the arc it walks: its length from loins to
    // shoulders (Arc, metres) over the arc's radius, at least ArcPace m/s; on the spot, head and shoulders lead by
    // SpotLead of the turn still to make. It leans this many degrees per (degree a second times metre a second).
    const float BendMost = 75, Arc = 0.25f, ArcPace = 0.15f, SpotLead = 0.5f, BendRate = 6, Lean = 0.1f;
    static readonly float[] BendShares = { 0.25f, 0.25f, 0.5f };

    // Gestures at it (companions spec, Perception). A hand held out low toward it: the wrist this far below the eyes
    // and out from them, toward it within BeckonDegrees, slower than BeckonStill m/s, for BeckonHold s, with it no more
    // than BeckonTo m away (near already, it still comes to the hand and sniffs it: the user sees the call landed). The
    // first headset log, the user seated (eyes 1.0-1.1 m up): calling, the wrist 0.51-0.69 m below and 0.2-0.35 out;
    // a hand at rest, 0.25-0.5 below and as far out, so it's the reach down that tells them apart. A call goes once,
    // as the hold is reached; a hand left there doesn't call it again and again. Stroking: a fingertip within
    // StrokeNear of its back's line (hips, chest, neck; the fox is 0.19 m wide), no more than StrokeUnder below it
    // (a finger in the fur measured down to 0.04), moving along it about StrokeTravel within StrokeWithin s; stroked
    // until StrokeHold s after.
    const float BeckonBelow = 0.5f, BeckonOut = 0.2f, BeckonDegrees = 40, BeckonStill = 0.3f, BeckonHold = 0.8f;
    const float BeckonTo = 4;
    const float StrokeNear = 0.1f, StrokeUnder = 0.05f, StrokeTravel = 0.06f, StrokeWithin = 1, StrokeHold = 0.6f;
    // Called over, it comes to this far from the user toward the hand, and sniffs at it this long.
    const float ComeTo = 0.75f, SniffFor = 1.5f;
    readonly float[] beckonFor = new float[2], handSpeed = new float[2], strokeTravel = new float[2];
    readonly float[] strokeAt = { -1, -1 }, handLogAt = new float[2];
    readonly Vector3[] lastWrist = new Vector3[2];
    readonly bool[] hadWrist = new bool[2];
    bool beckoned, poked, wasBeckoned, wasStroked;
    float strokedUntil = -1;
    Vector3 beckonHand;
    Vector3? comeAt;
    float sniffedFor;

    // Sounds: from its head, at most one every SayEvery seconds, quieter than the Hub's ambience (0.5, all round).
    const float SayEvery = 3, Voice = 0.4f;
    AudioSource voice;
    float sayAt = -SayEvery;

    enum Posture { Stand, Sit, Lie, Sleep }

    ZrPetMind mind = new ZrPetMind();

    /// What it is doing, and where its head is: what iris glances at and points to (avatar spec, slice 4).
    public string Doing => mind.Current.ToString();
    public Vector3 Head => head != null ? head.position : transform.position + Vector3.up * (kind != null ? kind.height : 0.4f);
    OVRCameraRig rig;
    ZrDesktop desktop;
    ZrWalkArea area;
    NavMeshAgent agent;
    NavMeshDataInstance navMesh;
    Animator animator;
    Transform neck, head;
    ZrPetEyes eyes;

    PlayableGraph graph;
    AnimationLayerMixerPlayable layers;
    AnimationClipPlayable body;
    string playing;
    AnimationClipPlayable tail, ears;
    float tailWeight, earsWeight;
    string earsPlaying;

    float thinkAt, attended, quiet, unmountedAt = -1;
    bool returned = true;  // it greets the user when the app starts
    Vector3 spot;
    bool settled;
    float posedFor;
    string pose;
    bool wandering;
    float exploreUntil;
    // Exploring, at each spot first: its nose to the ground (Quaternius's clips, 2026-11-14), or nothing.
    string nosing;
    static readonly string[] Nosings = { "sniff", "forage", null };
    float lookYaw, lookPitch, lookWeight;
    Vector3? lookAt;
    float? leadYaw;  // walking, degrees its head leads the turn by
    Vector3 gazeLocal;  // the head's gaze in the head bone's own frame (straight ahead in the rest pose)
    float glanceUntil, glanceNext;
    float wayStart = -1, feetStart = -1, ledgeStart = -1, workStart = -1;

    // N1's measurement (`dev.sh pet-ab`): while this file is on the headset, the pet is drawn and hidden by turns,
    // AbSeconds each, its animation and update stopped while hidden, so its whole cost shows at the same view. Looked
    // for once a second; Unity's draw and triangle counts logged a second after each turn.
    const string AbFile = "pet-ab";
    const float AbSeconds = 5;
    bool abOn, abHidden;
    float abCheck, abSince, countAt;
    ProfilerRecorder draws, triangles;
    SkinnedMeshRenderer skin;

    // Persistence (companions spec; proto/wire.md, COMPANION): its state goes to the host and into the headset's own
    // copy every SaveSeconds and on each behaviour change, once the host's copy has been heard (or after HostWait
    // without a host), so a fresh headset doesn't overwrite what the host kept. The newer wins.
    const float SaveSeconds = 5, HostWait = 10;
    string petName;
    long updated;
    bool reconciled;
    float savedAt, startedAt;
    // A desktop event (a window opened, a notification) it looks into: the host's id for it, the window's panel (0:
    // none, then the toast's spot in front of the user), and the id still to answer at the next think.
    long answering;
    int interestWindow;
    Vector3 interestAt;
    bool investigating;
    float lookedFor, perkUntil;
    // A few steps toward it, stopping this far short; it looks this long once facing it. An ear for one it can't
    // look into (asleep, following, greeting, playing) stays up this long.
    const float InvestigateSteps = 0.6f, InvestigateStop = 1f, InvestigateLook = 3, PerkFor = 1.5f;

    // An intent from the host (companions slice 2: the small LLM's, proto/wire.md COMPANION), one step it carries out
    // with its own body; its id to report how it ended, what it is, and where its target is.
    long intentId;
    ZrCompanionMessage intent;
    int intentWindow;
    Vector3 intentAt;  // the toast's spot or the rail's point, fixed as it arrives
    Vector3? intentGoal;  // go_to: where it walks, fixed once picked
    // Claude's plan (companions slice 3, `companion_plan`): its steps run one after another as intents, the one going
    // under the id PlanStep; the next starts at the think after one is done. Over at planUntil whatever it is doing.
    const long PlanStep = -1;
    long planId;
    ZrStep[] planSteps;
    int planAt;
    float planUntil;
    bool stepNext;
    float intentFor;  // seconds into an emote, or looking once arrived
    // Going to the user, it stops this far from them; to the event, this far short. Arrived, it looks a moment; an
    // ear or tail emote lasts EmoteFor, a sound ends the step EmoteFor after.
    const float GoToUser = 0.9f, GoToLook = 1.5f, EmoteFor = 2;

    // What it perceives goes to the host's router (proto/wire.md, COMPANION_EVENT `perceived`), each kind at most
    // once per PerceiveEvery seconds: a stroke goes on for a while, a look comes and goes.
    const float PerceiveEvery = 5;
    readonly Dictionary<string, float> perceivedAt = new Dictionary<string, float>();
    bool attendedSent;

    Posture posture = Posture.Stand;
    string changing;  // the clip taking it to changingTo
    Posture changingTo;
    float pace, yawRate, lastYaw;  // pace: metres a second it walks now
    float turnSpeed, steerAngle;  // degrees a second it turns now; how far off its path's next corner it faces
    float turnLeft, bend;  // degrees of the turn still to make; degrees its body is bent into it
    bool turned;  // turned this frame
    Vector3 userSmooth;
    bool haveUser;
    Vector3? away;  // where a reflex is taking it, fixed for the episode
    Vector3? restAt;  // where it settles by the user, picked at random
    Vector3? greetAt;  // where it greets the user, fixed when the greeting starts
    Vector3? turningTo;  // what it turns on the spot to face, which its head turns to first
    Vector3 lastGoal;

    // Inertialization: each bone's pose as shown last frame, and the difference at the last switch, easing out.
    Transform[] bones;
    Transform hips, spine, chest;
    Quaternion[] shown;
    Vector3[] offset;
    Vector3 hipsShown, hipsOffset;
    bool switched, haveShown;
    float since;

    // Paws: each leg's bones, and its paw held on the floor or stepping (Plant).
    class Leg
    {
        public Transform upper, lower, paw, toes;  // paw: from the wrist or hock to the ball of the foot
        public float toeLength, reach;
        public Leg[] near;  // the legs beside it and in line with it: it steps on its own only while they stand
        public bool planted, stepping, seen;
        public Vector3 at, from, to, last;  // planted: its toe; stepping: from and to as offsets from the clip's toe
        public float yaw, fromYaw, step = 1;  // the body's yaw when it planted; the paw's twist at the step's start
        public float bendSign = 1;  // which way its knee or elbow bends about its hinge, from the clips
    }
    readonly List<Leg> legs = new List<Leg>();
    float plantWeight;

    // Springs: tail and ears, root to tip; each bone's tip in the world, trailing where the clip puts it.
    class Spring
    {
        public Transform bone;
        public float length, stiffness, damping;
        public Vector3 tip, speed;
        public bool live;
    }
    readonly List<Spring> springs = new List<Spring>();

    // The eyes take the scene's renderers as it loads, before anything made at run time could join it (ZrPetEyes).
    void Awake() => eyes = gameObject.AddComponent<ZrPetEyes>();

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        desktop = FindFirstObjectByType<ZrDesktop>();
        animator = GetComponentInChildren<Animator>();
        foreach (var root in gameObject.scene.GetRootGameObjects())
            if (area == null)
                area = root.GetComponentInChildren<ZrWalkArea>();
        if (kind == null || animator == null || rig == null || area == null)
        {
            Debug.LogWarning($"zr: pet off: kind {kind != null}, animator {animator != null}, rig {rig != null}, walk area {area != null}");
            enabled = false;
            return;
        }
        foreach (var t in animator.GetComponentsInChildren<Transform>())
        {
            if (t.name == "neck") neck = t;
            if (t.name == "head") head = t;
            if (t.name == "hips") hips = t;
            if (t.name == "spine") spine = t;
            if (t.name == "chest") chest = t;
        }
        skin = GetComponentInChildren<SkinnedMeshRenderer>();
        bones = skin.bones;
        // The head's gaze from the rig's rest pose, where the fox looks straight ahead: its bone's rotation there from
        // the mesh's bind pose, so it holds whatever pose the scene starts in.
        int h = System.Array.IndexOf(bones, head);
        if (h >= 0)
        {
            var bind = (skin.transform.localToWorldMatrix * skin.sharedMesh.bindposes[h].inverse).rotation;
            gazeLocal = Quaternion.Inverse(bind) * transform.forward;
        }
        shown = new Quaternion[bones.Length];
        offset = new Vector3[bones.Length];
        AddSprings();
        AddLegs();
        AddVoice();
        BuildNavMesh();
        Animate();
        OVRManager.HMDUnmounted += Unmounted;
        OVRManager.HMDMounted += Mounted;
        draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        startedAt = Time.time;
        petName = kind.name;
        Restore(ZrPetState.Load(), true);
        ball = ZrBall.Make(area, rig, gameObject.scene, transform.position + transform.forward * 0.5f);
        if (desktop != null)
        {
            desktop.Companion += FromHost;
            if (desktop.CompanionState(1) != null)
                FromHost(desktop.CompanionState(1));
        }
    }

    ZrPetState Snapshot()
    {
        float yaw = transform.eulerAngles.y;
        Vector3 t = (desktop != null && desktop.Space != null ? desktop.Space : rig.trackingSpace).InverseTransformPoint(transform.position);
        return new ZrPetState
        {
            tracking = new[] { t.x, t.y, t.z },
            kind = kind.name.ToLowerInvariant(),
            name = petName,
            updated = updated,
            state = new ZrPetState.Body
            {
                energy = mind.Energy, curiosity = mind.Curiosity, affection = mind.Affection, play = mind.Play,
                behaviour = mind.Current.ToString().ToLowerInvariant(),
                environment = gameObject.scene.name,
                x = transform.position.x, z = transform.position.z, yaw = yaw,
            },
        };
    }

    void Save()
    {
        savedAt = Time.time;
        if (!reconciled)
            return;
        updated = ZrPetState.Now();
        var st = Snapshot();
        st.Keep();
        desktop?.SendCompanion(JsonUtility.ToJson(st));
    }

    // Needs, behaviour and name; where it was only as it starts, in the same environment, on its NavMesh.
    void Restore(ZrPetState st, bool place)
    {
        if (st == null || st.state == null)
            return;
        if (!System.Enum.TryParse(st.state.behaviour, true, out B b))
            b = B.Rest;
        mind.Restore(st.state.energy, st.state.curiosity, st.state.affection, st.state.play, b);
        if (!string.IsNullOrEmpty(st.name))
            petName = st.name;
        updated = st.updated;
        bool placed = false;
        if (place && st.state.environment == gameObject.scene.name &&
            NavMesh.SamplePosition(new Vector3(st.state.x, transform.position.y, st.state.z), out var hit, 0.3f,
                                   NavMesh.AllAreas))
        {
            agent.Warp(hit.position);
            transform.SetPositionAndRotation(hit.position, Quaternion.Euler(0, st.state.yaw, 0));
            spot = hit.position;
            placed = true;
        }
        Debug.Log($"zr: pet {petName} restored ({mind.Current.ToString().ToLowerInvariant()}, energy {mind.Energy:F2}, " +
                  $"curiosity {mind.Curiosity:F2}, affection {mind.Affection:F2}, play {mind.Play:F2}" +
                  $"{(placed ? ", where it was" : "")})");
    }

    // COMPANION: the host's copy of the state on each connection, then desktop events.
    void FromHost(string json)
    {
        ZrCompanionMessage m;
        try
        {
            m = JsonUtility.FromJson<ZrCompanionMessage>(json);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"zr: pet: bad COMPANION ({e.Message})");
            return;
        }
        // iris's (avatar spec, the stack for two): ZrAvatar's. Events have no companion: both take them.
        if (m.companion > 1)
            return;
        if (m.type == "state" || m.type == "persona")
            Persona(m.persona);
        if (m.type == "state")
        {
            bool first = !reconciled;
            reconciled = true;
            if (m.updated > updated)
                Restore(JsonUtility.FromJson<ZrPetState>(json), first && Time.time - startedAt < HostWait);
            else
                Save();  // ours is newer, or the host has none: it gets ours
        }
        else if (m.type == "event" && (m.kind == "window_opened" || m.kind == "notification"))
        {
            answering = m.id;
            interestWindow = m.kind == "window_opened" ? m.window : 0;
            interestAt = ToastSpot();
            mind.Notice();
            // Thinks at once: N3 times the reaction from when the host sent the event.
            thinkAt = 0;
            Debug.Log($"zr: pet noticed {m.kind} ({m.app_id})");
        }
        else if (m.type == "intent")
        {
            // Claude's plan comes first: the small LLM's choices wait until it ends.
            if (planId != 0)
                ReportIntent(m.id, "refused");
            else
                Begin(m);
        }
        else if (m.type == "plan")
            Plan(m);
        else if (m.type == "look")
            Look(m.id);
    }

    // What it sees from its head, for Claude: along its gaze, or straight ahead without a head bone.
    void Look(long id)
    {
        Vector3 at = head != null ? head.position : transform.position + Vector3.up * kind.height;
        Vector3 gaze = head != null && gazeLocal != Vector3.zero ? head.rotation * gazeLocal : transform.forward;
        eyes.Look(id, at, gaze, desktop);
    }

    // The host's persona is the one: it comes with the state on every connection and when Claude changes it.
    void Persona(ZrPersona p)
    {
        var r = p?.rates ?? new ZrPersona.Rates();
        mind.Scale(r.energy, r.curiosity, r.affection, r.play);
        Debug.Log($"zr: pet persona: energy {mind.EnergyScale}, curiosity {mind.CuriosityScale}, "
                  + $"affection {mind.AffectionScale}, play {mind.PlayScale}");
    }

    // An intent from the host: a behaviour of its own for a while, or a step it holds as Intent. A newer one replaces
    // the one going (reported cut); one it can't carry out is refused.
    bool Begin(ZrCompanionMessage m)
    {
        B b = B.Intent;
        bool known = m.intent == "go_to" || m.intent == "look_at" || m.intent == "emote" || m.intent == "wait" ||
                     (m.intent == "behave" && System.Enum.TryParse(m.behaviour, true, out b) &&
                      (b == B.Rest || b == B.Explore || b == B.Play || b == B.Sleep));
        if (!known)
        {
            ReportIntent(m.id, "refused");
            return false;
        }
        if (intentId != 0)
            ReportIntent(intentId, "cut");
        intentId = m.id;
        intent = m;
        intentWindow = m.target == "event" ? m.window : 0;
        intentAt = m.target == "rail" ? RailPoint() : ToastSpot();
        intentGoal = null;
        intentFor = 0;
        bool timed = m.intent == "behave" || m.intent == "look_at" || m.intent == "wait";
        mind.Intend(b, timed ? m.seconds : ZrPetMind.IntentMost, timed);
        thinkAt = 0;
        Debug.Log($"zr: pet told {m.intent} {m.target}{m.behaviour}{m.emote} {(m.seconds > 0 ? m.seconds + " s" : "")} " +
                  $"(intent {m.id}, for {m.on} {m.@event})");
        return true;
    }

    // A plan from the host: it replaces one going (reported cut) and takes over from an intent going.
    void Plan(ZrCompanionMessage m)
    {
        if (planId != 0)
            EndPlan("cut");
        // The old step goes quietly: the new plan's first step takes its place.
        if (intentId == PlanStep)
            intentId = 0;
        planId = m.id;
        planSteps = m.steps ?? new ZrStep[0];
        planAt = 0;
        planUntil = Time.time + Mathf.Clamp(m.seconds, 2, 15);
        stepNext = false;
        Debug.Log($"zr: pet plan {m.id}: {planSteps.Length} steps in {m.seconds} s");
        if (planSteps.Length == 0)
            EndPlan("refused");
        else if (Step())
            ReportPlan(m.id, "started");
    }

    // Starts the plan's step planAt; false if it couldn't, and the plan is then over.
    bool Step()
    {
        var s = planSteps[planAt];
        if (s.target == "window" && (desktop == null || desktop.PanelOf(s.window) == null))
        {
            Debug.Log($"zr: pet plan {planId}: window {s.window} isn't on a panel");
            EndPlan("aborted");
            return false;
        }
        var m = new ZrCompanionMessage
        {
            type = "intent", id = PlanStep, intent = s.intent, target = s.target == "window" ? "event" : s.target,
            window = s.window, behaviour = s.behaviour, emote = s.emote, seconds = s.seconds, on = "plan", @event = planId,
        };
        return Begin(m) && planId != 0;
    }

    // A step ended: on to the next if it was done, else the plan ends there.
    void StepEnded(string outcome)
    {
        if (planId == 0)
            return;
        if (outcome != "done")
        {
            EndPlan(outcome == "cut" ? "cut" : "aborted");
            return;
        }
        if (++planAt >= planSteps.Length)
            EndPlan("done");
        else
            stepNext = true;
    }

    void PlanTick()
    {
        if (planId == 0)
            return;
        if (Time.time > planUntil)
        {
            bool stepping = intentId == PlanStep;
            EndPlan("expired");
            if (stepping)
                mind.Finished(B.Intent);
            return;
        }
        if (stepNext && intentId == 0)
        {
            stepNext = false;
            Step();
        }
    }

    void EndPlan(string outcome)
    {
        ReportPlan(planId, outcome);
        planId = 0;
        planSteps = null;
        stepNext = false;
    }

    void ReportPlan(long id, string outcome)
    {
        Debug.Log($"zr: pet plan {id} {outcome} at step {planAt}");
        desktop?.SendCompanion(JsonUtility.ToJson(new ZrPlanReport
        {
            type = "plan", id = id, outcome = outcome, step = planAt, at = desktop != null ? desktop.HostNow() : 0,
        }));
    }

    void ReportIntent(long id, string outcome)
    {
        if (id == PlanStep)
        {
            StepEnded(outcome);
            return;
        }
        Debug.Log($"zr: pet intent {id} {outcome}");
        desktop?.SendCompanion(JsonUtility.ToJson(new ZrIntentReport
        {
            type = "intent", id = id, outcome = outcome, at = desktop != null ? desktop.HostNow() : 0,
        }));
    }

    // Something it perceived, to the host's router.
    void Perceive(string what, float every = PerceiveEvery)
    {
        if (perceivedAt.TryGetValue(what, out float at) && Time.time - at < every)
            return;
        perceivedAt[what] = Time.time;
        desktop?.SendCompanion(JsonUtility.ToJson(new ZrPetReport
        {
            type = "perceived", kind = what, at = desktop != null ? desktop.HostNow() : 0,
        }));
    }

    // Where an intent's target is: the user's eyes, the event's place (its window's panel, else the toast's spot), or
    // the rail's point picked as it came.
    Vector3 IntentTarget(Vector3 eye)
    {
        if (intent == null || intent.target == "user")
            return eye;
        if (intent.target == "event")
        {
            var panel = intentWindow != 0 && desktop != null ? desktop.PanelOf(intentWindow) : null;
            return panel != null ? panel.transform.position : intentAt;
        }
        return intentAt + Vector3.up * 0.8f;
    }

    // The walk area's edge straight out from its centre through the pet: by the rail, looking out.
    Vector3 RailPoint()
    {
        Vector3 c = area.transform.position;
        Vector3 outward = transform.position - c;
        outward.y = 0;
        if (outward.sqrMagnitude < 1e-4f)
            outward = transform.forward;
        return new Vector3(c.x, area.Floor, c.z) + outward.normalized * (area.radius - RailMargin - 0.05f);
    }

    // A behaviour change, or a reaction that isn't one, to the host's event log; `ev` is the desktop event answered.
    void Report(string type, B from, string to, long ev)
    {
        var r = new ZrPetReport
        {
            type = type, from = from.ToString().ToLowerInvariant(), to = to, @event = ev,
            at = desktop != null ? desktop.HostNow() : 0,
        };
        desktop?.SendCompanion(JsonUtility.ToJson(r));
    }

    // Where a toast shows (ZrToast): in front of the user, a little low.
    Vector3 ToastSpot()
    {
        Transform eye = rig.centerEyeAnchor;
        Vector3 f = Vector3.ProjectOnPlane(eye.forward, Vector3.up);
        if (f.sqrMagnitude < 1e-4f)
            f = Vector3.ProjectOnPlane(eye.up, Vector3.up);
        return eye.position + f.normalized * 0.9f + Vector3.down * 0.22f;
    }

    // What it investigates: the new window's panel once there is one, else the toast's spot.
    Vector3 Interest()
    {
        var panel = interestWindow != 0 && desktop != null ? desktop.PanelOf(interestWindow) : null;
        return panel != null ? panel.transform.position : interestAt;
    }

    // The walk area's ring as the NavMesh's one source: no scene geometry to collect, and nothing on the deck that
    // stands in the way so far.
    void BuildNavMesh()
    {
        var settings = NavMesh.CreateSettings();
        settings.agentRadius = kind.radius;
        settings.agentHeight = kind.height;
        settings.agentClimb = 0.05f;
        float outer = DeckOuter, inner = DeckInner;
        const int n = 96;
        var vertices = new Vector3[n * 2];
        var triangles = new int[n * 6];
        for (int i = 0; i < n; i++)
        {
            float a = i * Mathf.PI * 2 / n;
            var d = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
            vertices[i * 2] = d * inner;
            vertices[i * 2 + 1] = d * outer;
            int j = (i + 1) % n;
            // Wound to face up, or the builder takes them for a ceiling.
            new[] { i * 2, i * 2 + 1, j * 2, i * 2 + 1, j * 2 + 1, j * 2 }.CopyTo(triangles, i * 6);
        }
        var ring = new Mesh { vertices = vertices, triangles = triangles };
        var source = new NavMeshBuildSource
        {
            shape = NavMeshBuildSourceShape.Mesh, sourceObject = ring,
            transform = Matrix4x4.Translate(new Vector3(area.transform.position.x, area.Floor, area.transform.position.z)),
        };
        var centre = new Vector3(area.transform.position.x, area.Floor, area.transform.position.z);
        var data = NavMeshBuilder.BuildNavMeshData(settings, new List<NavMeshBuildSource> { source },
            new Bounds(centre, new Vector3(outer * 2 + 1, 2, outer * 2 + 1)), Vector3.zero, Quaternion.identity);
        navMesh = NavMesh.AddNavMeshData(data);
        agent = gameObject.AddComponent<NavMeshAgent>();
        agent.agentTypeID = settings.agentTypeID;
        agent.radius = kind.radius;
        agent.height = kind.height;
        agent.speed = kind.walkSpeed;
        agent.angularSpeed = 300;
        agent.acceleration = 1.5f;
        agent.stoppingDistance = 0.05f;
        agent.obstacleAvoidanceType = ObstacleAvoidanceType.NoObstacleAvoidance;
        // It plans the path; Steer walks it.
        agent.updatePosition = false;
        agent.updateRotation = false;
        if (NavMesh.SamplePosition(transform.position, out var hit, 2, NavMesh.AllAreas))
        {
            agent.Warp(hit.position);
            transform.position = hit.position;
        }
        spot = transform.position;
        Debug.Log($"zr: pet on a NavMesh ring {inner:F2}-{outer:F2} m round the centre");
    }

    void Animate()
    {
        animator.applyRootMotion = false;
        // Posed every frame, seen or not: the layers on top of the clip (easing, bend, look, paws, springs) build on the
        // pose the clip wrote this frame, and with the default culling an unseen fox's bones weren't written, so those
        // piled up frame on frame and the body snapped back, or flew apart, when it came into view again.
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        graph = PlayableGraph.Create("zr pet");
        graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
        layers = AnimationLayerMixerPlayable.Create(graph, 3);
        tail = AnimationClipPlayable.Create(graph, kind.Find("tail_wag"));
        graph.Connect(tail, 0, layers, 1);
        layers.SetLayerMaskFromAvatarMask(1, Mask(n => n.StartsWith("tail.")));
        layers.SetLayerMaskFromAvatarMask(2, Mask(n => n.StartsWith("ear.")));
        AnimationPlayableOutput.Create(graph, "pet", animator).SetSourcePlayable(layers);
        graph.Play();
        Play("idle");
    }

    void AddVoice()
    {
        var go = new GameObject("voice");
        go.transform.SetParent(head != null ? head : transform, false);
        voice = go.AddComponent<AudioSource>();
        voice.playOnAwake = false;
        voice.spatialBlend = 1;
        voice.rolloffMode = AudioRolloffMode.Linear;
        voice.minDistance = 0.5f;
        voice.maxDistance = 6;
        voice.dopplerLevel = 0;
        voice.volume = Voice;
    }

    /// One of its sounds, unless it spoke just now, the user works a panel or media plays (quiet during focus).
    void Say(string name)
    {
        var clip = name == null ? null : kind.SoundOf(name);
        if (clip == null)
            return;
        string quiet = Time.time - sayAt < SayEvery ? "spoke just now" : WorkingPanel() != null ? "a panel worked"
                     : desktop != null && desktop.MediaPlaying ? "media playing" : null;
        Debug.Log(quiet == null ? $"zr: pet says {name}" : $"zr: pet quiet ({name}): {quiet}");
        if (quiet != null)
            return;
        sayAt = Time.time;
        voice.pitch = Random.Range(0.95f, 1.05f);
        voice.volume = Voice * ZrSoundLevels.Of(ZrSoundLevels.Kind.Companions);
        voice.PlayOneShot(clip);
    }

    // The ball game. Chasing, at its run, to where the ball will be when it gets there, planned
    // afresh every ChaseEvery; it takes the ball once its mouth is within PickUp of it, the ball under PickUpLow above
    // the floor and slower than PickUpSlower. It brings it to OfferAt from the user, holds it up OfferFor, then drops
    // it. Lying within BringBack of the user, the ball is theirs to throw.
    const float ChaseEvery = 0.25f, PickUp = 0.22f, PickUpLow = 0.3f, PickUpSlower = 2.5f;
    const float OfferAt = 0.7f, OfferFor = 1.5f, BringBack = 1.3f, WithUser = 5;
    // Lying still out of its reach this long (in the core's well, on the tiers past the deck's edge), the ball is
    // rebuilt on the deck (ZrBall.Rez).
    const float RezAfter = 1;
    enum Game { None, Chase, Carry, Offer, Bow, Bat, Done }
    ZrBall ball;
    ZrAvatar iris;

    // iris out of the core, to fetch the ball back to: else her throw is brought to the user.
    ZrAvatar Iris()
    {
        if (iris == null)
            iris = FindFirstObjectByType<ZrAvatar>();
        return iris != null && iris.Whole ? iris : null;
    }

    /// The ball, for iris's game; whether it could get the ball at `p`, and whether it is after it now.
    public ZrBall Toy => ball;
    public bool Reaches(Vector3 p) => Reachable(p);
    public bool Fetching => mind.Current == B.Fetch;
    /// Fetching iris's throw, the ball in its mouth: hers to call back.
    public bool BringingToIris => ball != null && ball.ByIris && ball.Held == ZrBall.Holder.Pet && mind.Current == B.Fetch;
    Game game;
    bool bring;
    int bats, batsLeft, throwsSeen;
    float gameAt, chaseAt, attendedAt = -99, outOfReach;
    Vector3? giveAt;

    // Tail stiffer at its root than its tip, swinging a little past and back; ears stiffer still.
    void AddSprings()
    {
        var all = animator.GetComponentsInChildren<Transform>();
        for (int k = 1; k <= 6; k++)
            Add(System.Array.Find(all, t => t.name == "tail." + k), Mathf.Lerp(220, 60, (k - 1) / 5f), 0.4f);
        foreach (var side in new[] { "L", "R" })
            Add(System.Array.Find(all, t => t.name == "ear." + side), 400, 0.3f);

        void Add(Transform bone, float stiffness, float ratio)
        {
            if (bone == null)
                return;
            float length = bone.childCount > 0 ? bone.GetChild(0).localPosition.magnitude * bone.lossyScale.y : 0.12f;
            springs.Add(new Spring { bone = bone, length = Mathf.Max(length, 0.05f), stiffness = stiffness,
                                     damping = 2 * ratio * Mathf.Sqrt(stiffness) });
        }
    }

    // The fox's legs, front then hind, left then right; the paw is the bone from wrist or hock to the toes' tip.
    void AddLegs()
    {
        var all = animator.GetComponentsInChildren<Transform>();
        foreach (var (upper, lower, paw, toes, length) in new[] {
                     ("upperarm", "forearm", "frontpaw", "fronttoes", kind.frontToes),
                     ("thigh", "shin", "hindpaw", "hindtoes", kind.hindToes) })
            foreach (var side in new[] { ".L", ".R" })
            {
                var leg = new Leg { upper = System.Array.Find(all, t => t.name == upper + side),
                                    lower = System.Array.Find(all, t => t.name == lower + side),
                                    paw = System.Array.Find(all, t => t.name == paw + side),
                                    toes = System.Array.Find(all, t => t.name == toes + side), toeLength = length };
                if (leg.upper == null || leg.lower == null || leg.paw == null || leg.toes == null)
                {
                    legs.Clear();
                    return;
                }
                leg.reach = Vector3.Distance(leg.upper.position, leg.lower.position) +
                            Vector3.Distance(leg.lower.position, leg.paw.position);
                legs.Add(leg);
            }
        for (int i = 0; i < 4; i++)
            legs[i].near = new[] { legs[i ^ 1], legs[i ^ 2] };
    }

    AvatarMask Mask(System.Func<string, bool> bone)
    {
        var mask = new AvatarMask();
        mask.AddTransformPath(animator.transform, true);
        for (int i = 0; i < mask.transformCount; i++)
        {
            string path = mask.GetTransformPath(i);
            mask.SetTransformActive(i, bone(path.Substring(path.LastIndexOf('/') + 1)));
        }
        return mask;
    }

    /// Switches the body to the clip of that name; the pose it had eases into it (Inertialize).
    void Play(string name, float speed = 1)
    {
        if (name == playing)
        {
            body.SetSpeed(speed);
            return;
        }
        var clip = kind.Find(name);
        if (clip == null)
            return;
        playing = name;
        if (body.IsValid())
        {
            graph.Disconnect(layers, 0);
            body.Destroy();
        }
        body = AnimationClipPlayable.Create(graph, clip);
        body.SetSpeed(speed);
        graph.Connect(body, 0, layers, 0);
        layers.SetInputWeight(0, 1);
        switched = haveShown;
    }

    void Ears(string name)
    {
        if (name == earsPlaying)
            return;
        earsPlaying = name;
        if (name == null)
            return;
        if (ears.IsValid())
        {
            graph.Disconnect(layers, 2);
            ears.Destroy();
        }
        ears = AnimationClipPlayable.Create(graph, kind.Find(name));
        graph.Connect(ears, 0, layers, 2);
    }

    // True while the A/B has it hidden.
    bool Ab()
    {
        if (Time.time >= abCheck)
        {
            abCheck = Time.time + 1;
            bool on = System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, AbFile));
            if (on && !abOn)
                abSince = Time.time;
            abOn = on;
        }
        bool hide = abOn && (int)((Time.time - abSince) / AbSeconds) % 2 == 1;
        if (hide != abHidden)
        {
            abHidden = hide;
            skin.enabled = !hide;
            animator.enabled = !hide;
            countAt = Time.time + 1;
            Debug.Log($"zr: pet A/B {(hide ? "hidden" : "shown")}");
        }
        if (countAt > 0 && Time.time >= countAt)
        {
            countAt = 0;
            Debug.Log($"zr: render with the pet {(abHidden ? "hidden" : "shown")}: {draws.LastValue} draws, {triangles.LastValue} triangles" +
                      (draws.Valid ? "" : " (no draw counter in this build)"));
        }
        return abHidden;
    }

    void Update()
    {
        if (Ab())
            return;
        turned = false;
        Vector3 eye = rig.centerEyeAnchor.position;
        Vector3 head = new Vector3(eye.x, transform.position.y, eye.z);
        if (!haveUser)
        {
            userSmooth = head;
            haveUser = true;
        }
        userSmooth = Vector3.Lerp(userSmooth, head, 1 - Mathf.Exp(-Time.deltaTime / UserSmoothing));
        Vector3 user = userSmooth;
        Senses(eye);
        Gestures(eye);
        if (Time.time >= thinkAt)
        {
            thinkAt = Time.time + ThinkSeconds;
            var was = mind.Current;
            bool thrown = ball != null && ball.Throws != throwsSeen;
            if (ball != null)
                throwsSeen = ball.Throws;
            var s = new ZrPetMind.Senses
            {
                UserDistance = Vector3.Distance(user, transform.position),
                Working = WorkingPanel() != null,
                Attending = attended >= AttendSeconds,
                Moving = Moving,
                Returned = returned,
                Quiet = quiet,
                Beckoned = beckoned,
                Stroked = Time.time < strokedUntil,
                Poked = poked,
                Thrown = thrown,
                BallLoose = BallLoose(),
            };
            // The user's throw is an event; iris's is her own game, in her behaviour's log.
            if (thrown && !ball.ByIris)
                Perceive("threw_ball", 60);
            if (beckoned)
                Perceive("beckoned");
            if (poked)
                Perceive("poked");
            if (s.Stroked)
                Perceive("stroked");
            if (returned)
                Perceive("returned");
            // Once per look: the user looking at it a second or more.
            if (s.Attending && !attendedSent)
                Perceive("attended");
            attendedSent = s.Attending;
            returned = false;
            beckoned = poked = false;
            var b = mind.Think(ThinkSeconds, s);
            // Thrown again while it fetches: after it afresh.
            if (thrown && b == B.Fetch && b == was)
            {
                game = Game.Chase;
                giveAt = null;
                if (ball.Held == ZrBall.Holder.Pet)
                    ball.Drop(Vector3.zero);
            }
            string ended = mind.EndedIntent();
            if (ended != null && intentId != 0)
            {
                ReportIntent(intentId, ended);
                intentId = 0;
                intent = null;
            }
            PlanTick();
            // A plan's next step takes over in this same think: else what the mind picked when the last step ended
            // (a nap, with its sigh and its walk to a spot) shows for a frame between the two.
            if (intentId == PlanStep && b != B.Intent)
                b = mind.Think(0, s);
            long answered = answering;
            answering = 0;
            if (b != was)
            {
                settled = false;
                // Sitting or lying, it looks into something from where it is.
                if (b != B.Investigate)
                    pose = null;
                investigating = false;
                lookedFor = 0;
                wandering = false;
                exploreUntil = 0;
                nosing = null;
                greetAt = null;
                comeAt = null;
                sniffedFor = 0;
                // A fresh spot by the user after it has been off doing something of its own; called over, it stays
                // where it came to.
                if (was == B.Explore || was == B.Play || was == B.Greet || was == B.Intent || was == B.Fetch)
                    restAt = null;
                if (was == B.Come)
                    restAt = transform.position;
                // Those walk paths of their own (Go), not to the spot: whatever settles next plans afresh, or it walks on
                // along the old path while it thinks itself headed for the spot.
                if (was == B.Explore || was == B.Play || was == B.Investigate || was == B.Intent || was == B.Fetch)
                    spot = Vector3.positiveInfinity;
                // Whatever it does next, it does without the ball in its mouth.
                if (ball != null && ball.Held == ZrBall.Holder.Pet)
                    ball.Drop(transform.forward * 0.3f);
                game = b == B.Fetch ? Game.Chase : Game.None;
                bring = true;
                giveAt = null;
                Say(b == B.Come ? "query" : b == B.Petted ? "content" : b == B.Greet ? "chirp" : b == B.Sleep ? "sigh" : null);
                Debug.Log($"zr: pet {b.ToString().ToLowerInvariant()} (energy {mind.Energy:F2}, curiosity {mind.Curiosity:F2}, " +
                          $"affection {mind.Affection:F2}, play {mind.Play:F2})");
                Report("behaviour", was, b.ToString().ToLowerInvariant(), b == B.Investigate ? answered : 0);
                Save();
            }
            else if (answered != 0 && b == B.Investigate)
            {
                // Already looking into one: on to the new one.
                investigating = false;
                lookedFor = 0;
                Report("reaction", b, "investigate", answered);
            }
            if (answered != 0 && b != B.Investigate)
            {
                // Busy or asleep: an ear for it.
                perkUntil = Time.time + PerkFor;
                Report("reaction", b, "ears_perk", answered);
            }
        }
        if (!reconciled && Time.time - startedAt > HostWait)
            reconciled = true;
        if (Time.time - savedAt >= SaveSeconds)
            Save();
        if (!Reflexes(eye, user))
            Behave(user, eye);
        if (ball != null && ball.Grounded && ball.Speed < 0.05f && !Reachable(ball.Position))
        {
            if ((outOfReach += Time.deltaTime) > RezAfter)
            {
                outOfReach = 0;
                ball.Rez(area.Clamp(new Vector3(ball.Position.x, area.Floor, ball.Position.z), DeckOuter - 0.1f, DeckInner + 0.1f));
            }
        }
        else
            outOfReach = 0;
        Move();
        if (!turned)
            turnSpeed = turnLeft = 0;
        Fade();
    }

    bool Moving => agent.pathPending || (agent.hasPath && agent.remainingDistance > agent.stoppingDistance + 0.02f);

    void Senses(Vector3 eye)
    {
        Vector3 chest = transform.position + Vector3.up * kind.height * 0.6f;
        float angle = Vector3.Angle(rig.centerEyeAnchor.forward, chest - eye);
        attended = angle < AttendDegrees ? attended + Time.deltaTime : 0;
        if (attended >= AttendSeconds)
            attendedAt = Time.time;
        bool busy = attended > 0 || WorkingPanel() != null;
        quiet = busy ? 0 : quiet + Time.deltaTime;
    }

    // Gestures at it, each hand: held out low toward it (beckoned while held), a fingertip stroking along its back
    // (stroked until StrokeHold after), and the right ray on it with a pinch, no panel or menu nearer (poked).
    void Gestures(Vector3 eye)
    {
        float dt = Time.deltaTime;
        Vector3 toPet = transform.position - eye;
        toPet.y = 0;
        for (int i = 0; i < 2; i++)
        {
            if (!ZrInput.Hand(i == 0, out var tip, out var wrist))
            {
                hadWrist[i] = false;
                beckonFor[i] = strokeTravel[i] = 0;
                strokeAt[i] = -1;
                continue;
            }
            // Smoothed over a fifth of a second: a tracked hand jitters frame to frame.
            float speed = hadWrist[i] && dt > 0 ? Vector3.Distance(wrist, lastWrist[i]) / dt : BeckonStill;
            handSpeed[i] = hadWrist[i] ? Mathf.Lerp(handSpeed[i], speed, 1 - Mathf.Exp(-dt / 0.2f)) : speed;
            lastWrist[i] = wrist;
            hadWrist[i] = true;
            Vector3 reach = wrist - eye;
            float below = -reach.y;
            reach.y = 0;
            bool held = below >= BeckonBelow && reach.magnitude >= BeckonOut && toPet.magnitude <= BeckonTo &&
                        Vector3.Angle(reach, toPet) <= BeckonDegrees && handSpeed[i] < BeckonStill;
            beckonFor[i] = held ? beckonFor[i] + dt : 0;
            float along = 0, off = float.PositiveInfinity;
            Vector3 near = default;
            if (hips != null && chest != null && neck != null)
                along = Along(tip, out off, out near);
            // The thresholds are first guesses: while a hand is anywhere near either gesture, what it measured, once a
            // second, to tune them from the headset's log.
            if (Time.time >= handLogAt[i] && ((below >= 0.25f && reach.magnitude >= 0.25f) || off < 0.3f))
            {
                handLogAt[i] = Time.time + 1;
                Debug.Log($"zr: pet hand {(i == 0 ? "L" : "R")}: eye {eye.y:F2} m up, wrist {below:F2} below and {reach.magnitude:F2} out, " +
                          $"{Vector3.Angle(reach, toPet):F0} deg off the pet {toPet.magnitude:F2} m away, {handSpeed[i]:F2} m/s, held {beckonFor[i]:F1} s; " +
                          $"tip {off:F2} from the back, {tip.y - near.y:F2} above it, stroked {strokeTravel[i]:F2} m");
            }
            if (beckonFor[i] >= BeckonHold && beckonFor[i] - dt < BeckonHold)
            {
                beckoned = true;
                beckonHand = wrist;
            }

            if (off < StrokeNear && tip.y > near.y - StrokeUnder)
            {
                if (strokeAt[i] >= 0)
                    strokeTravel[i] += Mathf.Abs(along - strokeAt[i]);
                strokeAt[i] = along;
            }
            else
                strokeAt[i] = -1;
            // What it travelled over about the last StrokeWithin seconds.
            strokeTravel[i] *= Mathf.Exp(-dt / StrokeWithin);
            if (strokeTravel[i] >= StrokeTravel)
                strokedUntil = Time.time + StrokeHold;
        }

        // The ray snapped to the ball (ZrBall), a press calls the ball rather than pokes.
        if (ZrInput.Pressed && ZrInput.HasRay && WorkingPanel() == null && !ZrHandMenu.TakesRight && !ZrKeyboard.TakesRight &&
            !ZrBall.TakesRight)
        {
            var ray = ZrInput.Ray;
            if (!ZrHandMenu.Covers(ray) && Hit(ray, out float d) && !PanelBefore(ray, d))
            {
                poked = true;
                // Answered at once, ears and a chirp, whether or not it turns to play.
                perkUntil = Time.time + PerkFor;
                Say("chirp");
                Debug.Log($"zr: pet poked {d:F2} m from the hand");
            }
        }

        // Logged as each starts, to tune the thresholds on the headset.
        bool stroked = Time.time < strokedUntil, beckoning = beckonFor[0] >= BeckonHold || beckonFor[1] >= BeckonHold;
        if (beckoning && !wasBeckoned)
            Debug.Log($"zr: pet beckoned, {toPet.magnitude:F2} m away");
        if (stroked && !wasStroked)
            Debug.Log("zr: pet stroked");
        wasBeckoned = beckoning;
        wasStroked = stroked;
    }

    // Where along its back's line (hips, chest, neck; metres from the hips) the point nearest p is, how far p is
    // from it, and the point.
    float Along(Vector3 p, out float off, out Vector3 nearest)
    {
        float a = Segment(p, hips.position, chest.position, out float offA, out Vector3 nearA);
        float b = Segment(p, chest.position, neck.position, out float offB, out Vector3 nearB);
        bool first = offA <= offB;
        off = first ? offA : offB;
        nearest = first ? nearA : nearB;
        return first ? a : Vector3.Distance(hips.position, chest.position) + b;
    }

    static float Segment(Vector3 p, Vector3 a, Vector3 b, out float off, out Vector3 nearest)
    {
        Vector3 ab = b - a;
        float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
        nearest = a + ab * t;
        off = Vector3.Distance(p, nearest);
        return t * ab.magnitude;
    }

    // The ray on its body: within its radius of its back's line, at five points along it.
    bool Hit(Ray ray, out float distance)
    {
        distance = float.MaxValue;
        if (hips == null || chest == null || neck == null)
            return false;
        Vector3 h = hips.position, c = chest.position, n = neck.position;
        foreach (var p in new[] { h, (h + c) / 2, c, (c + n) / 2, n })
        {
            float t = Vector3.Dot(p - ray.origin, ray.direction);
            if (t > 0 && Vector3.Distance(ray.GetPoint(t), p) < kind.radius && t < distance)
                distance = t;
        }
        return distance < float.MaxValue;
    }

    // A panel the ray meets before `distance`: the press is the panel's.
    bool PanelBefore(Ray ray, float distance)
    {
        if (desktop == null)
            return false;
        foreach (var panel in desktop.Panels)
        {
            var t = panel.transform;
            if (!new Plane(t.forward, t.position).Raycast(ray, out float d) || d >= distance)
                continue;
            Vector3 local = t.InverseTransformPoint(ray.GetPoint(d));
            if (Mathf.Abs(local.x) <= 0.5f && Mathf.Abs(local.y) <= 0.5f)
                return true;
        }
        return false;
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
                return p;
        return null;
    }

    // Whether the pet standing at `at` hides part of the panel from the eye: a ray from the eye through its back,
    // nose or tail end meets the panel's plane behind it, inside the panel.
    bool Hides(Vector3 eye, Vector3 at, ZrStream panel)
    {
        var t = panel.transform;
        var plane = new Plane(t.forward, t.position);
        Vector3 along = transform.forward * 0.3f, up = Vector3.up * kind.height * 0.8f;
        foreach (var p in new[] { at + up, at + up + along, at + up * 0.6f - along })
        {
            var ray = new Ray(eye, p - eye);
            if (!plane.Raycast(ray, out float d) || d < Vector3.Distance(eye, p))
                continue;
            Vector3 local = t.InverseTransformPoint(ray.GetPoint(d));
            if (Mathf.Abs(local.x) < 0.55f && Mathf.Abs(local.y) < 0.55f)
                return true;
        }
        return false;
    }

    // The reflexes (spec, Move aside; Rules): out of the line to the working panel, and off the user's feet. They
    // beat every behaviour; true while one acts.
    bool Reflexes(Vector3 eye, Vector3 user)
    {
        var panel = WorkingPanel();
        bool inWay = panel != null && Hides(eye, transform.position, panel);
        Episode(ref wayStart, inWay, "in the line to the working panel");
        // Being stroked, the user leans over it: their head near it then isn't their feet, and it stays under the hand.
        float toUser = Vector3.Distance(user, transform.position);
        // Nor after the ball at their feet.
        bool atFeet = toUser < Feet && mind.Current != B.Petted && mind.Current != B.Fetch && game == Game.None;
        Episode(ref feetStart, atFeet, "by the user's feet");
        // N2: inside the core's ledge (the NavMesh keeps it out: this checks it does), and how long the user worked.
        Episode(ref ledgeStart, area.inner > 0 && area.Distance(transform.position) < area.inner, "inside the core's ledge");
        Episode(ref workStart, panel != null, "with the user working a panel");
        // Each episode picks where to go once and goes there; a new place only once there and still in the way.
        if (inWay)
        {
            if (away == null || !Moving)
            {
                // Sideways off the line, to the side it is already on.
                Vector3 line = panel.transform.position - eye;
                Vector3 side = Vector3.Cross(Vector3.up, new Vector3(line.x, 0, line.z)).normalized;
                if (Vector3.Dot(transform.position - user, side) < 0)
                    side = -side;
                away = transform.position + side * 0.8f;
                Go(away.Value, kind.walkSpeed * 1.5f, "out of the line to the working panel");
            }
            return true;
        }
        if (atFeet)
        {
            if (away == null || !Moving)
            {
                restAt = null;
                away = RestSpot(user);
                Go(away.Value, kind.walkSpeed, "off the user's feet");
            }
            return true;
        }
        if (away != null && Moving)
            return true;  // finishing the move aside
        away = null;
        return false;
    }

    void Episode(ref float start, bool now, string what)
    {
        if (now && start < 0)
            start = Time.time;
        else if (!now && start >= 0)
        {
            Debug.Log($"zr: pet was {what} for {Time.time - start:F1} s");
            start = -1;
        }
    }

    void Behave(Vector3 user, Vector3 eye)
    {
        Vector3 fromUser = transform.position - user;
        fromUser.y = 0;
        fromUser = fromUser.sqrMagnitude > 1e-4f ? fromUser.normalized : -transform.forward;
        turningTo = null;
        lookAt = null;
        leadYaw = null;
        Ears(null);
        bool wag = false;
        switch (mind.Current)
        {
            case B.Rest:
            case B.Watch:
            case B.Sleep:
            case B.Follow:
                Settle(RestSpot(user), user, mind.Current == B.Follow && Vector3.Distance(user, transform.position) > 3
                    ? Mathf.Max(kind.trotSpeed, Hurry(Vector3.Distance(user, transform.position) - 1)) : kind.walkSpeed);
                if (settled)
                    pose = !Faced(user) ? null
                        : mind.Current == B.Sleep ? "sleep" : mind.Current == B.Watch || mind.Energy > 0.45f ? "sit" : "lie";
                if (mind.Current != B.Sleep && !Moving)
                {
                    // Watching, mostly the panel, now and then the user; resting, the user now and then. Walking, where
                    // it goes (below).
                    var panel = WorkingPanel();
                    bool glance = Glance();
                    lookAt = mind.Current == B.Watch && panel != null && !glance ? panel.transform.position
                        : glance ? eye : (Vector3?)null;
                }
                Ears(mind.Current == B.Sleep ? "ears_flat" : null);
                break;
            case B.Greet:
                // Up to the user from where it is.
                greetAt ??= user + fromUser * 0.7f;
                Settle(greetAt.Value, user, Mathf.Max(kind.trotSpeed, Hurry(Vector3.Distance(user, transform.position))));
                lookAt = eye;
                wag = true;
                Ears("ears_perk");
                if (settled && Faced(user))
                {
                    pose = "play_bow";
                    if (posedFor > kind.Find("play_bow").length)
                        mind.Finished(B.Greet);
                }
                break;
            case B.Explore:
                // To a spot on the deck, half the time the rail; there it sits and looks out, then on to the next.
                if (!wandering)
                {
                    Go(Wander(user), kind.walkSpeed, "explore");
                    wandering = true;
                }
                else if (!Moving && exploreUntil == 0)
                {
                    exploreUntil = Time.time + 7;
                    nosing = Nosings[Random.Range(0, Nosings.Length)];
                }
                if (nosing != null && exploreUntil > 0)
                {
                    // Its nose where the clip puts it, not turned to anything; the look out comes after, as long.
                    pose = nosing;
                    exploreUntil = Time.time + 7;
                    if (playing == nosing && posedFor > kind.Find(nosing).length)
                        nosing = null;
                }
                else if (exploreUntil > 0 && Time.time < exploreUntil)
                {
                    Vector3 c = area.transform.position;
                    pose = Faced(transform.position + (transform.position - new Vector3(c.x, transform.position.y, c.z)))
                        ? "sit" : null;
                    lookAt = transform.position + transform.forward * 3 + Vector3.up * (0.8f + 0.4f * Mathf.Sin(Time.time * 0.7f));
                }
                else if (exploreUntil > 0)
                {
                    exploreUntil = 0;
                    wandering = false;
                }
                Ears("ears_perk");
                break;
            case B.Investigate:
            {
                // A few steps toward it, ears up; only turning while the user works a panel (quiet during focus), or
                // when sitting or lying, or close already. Once facing it, it looks a while, then rests again (and
                // goes back to its spot).
                Vector3 at = Interest();
                Vector3 ground = new Vector3(at.x, transform.position.y, at.z);
                Ears("ears_perk");
                lookAt = at;
                if (!investigating)
                {
                    investigating = true;
                    Vector3 d = ground - transform.position;
                    float steps = Mathf.Min(InvestigateSteps, d.magnitude - InvestigateStop);
                    if (WorkingPanel() == null && posture == Posture.Stand && changing == null && steps > 0.2f)
                        Go(transform.position + d.normalized * steps, kind.walkSpeed, "investigate");
                }
                if (!Moving)
                {
                    string held = posture == Posture.Sit ? "sit" : posture == Posture.Lie ? "lie" : null;
                    bool faced = Faced(ground);
                    pose = faced ? held : null;
                    if (faced && (lookedFor += Time.deltaTime) > InvestigateLook)
                        mind.Finished(B.Investigate);
                }
                break;
            }
            case B.Come:
            {
                // Over to the hand held out: just short of the user toward it, where it sniffs at the hand, wagging,
                // and stays (restAt).
                Vector3 toHand = beckonHand - user;
                toHand.y = 0;
                comeAt ??= user + (toHand.sqrMagnitude > 1e-4f ? toHand.normalized : fromUser) * ComeTo;
                Settle(comeAt.Value, user, Hurry(Vector3.Distance(user, transform.position)));
                wag = true;
                Ears("ears_perk");
                if (settled && Faced(new Vector3(beckonHand.x, transform.position.y, beckonHand.z)))
                {
                    lookAt = beckonHand;
                    if (sniffedFor == 0)
                        Say("chirp");
                    if ((sniffedFor += Time.deltaTime) > SniffFor)
                        mind.Finished(B.Come);
                }
                break;
            }
            case B.Intent:
                wag = Act(user, eye, fromUser);
                break;
            case B.Petted:
                // Still under the hand: it stops where it is and sits (lying, it stays down), looks up at the user, ears
                // back, wagging.
                if (agent.hasPath)
                    agent.ResetPath();
                pose = posture == Posture.Lie || posture == Posture.Sleep ? "lie" : "sit";
                lookAt = eye;
                wag = true;
                Ears("ears_flat");
                break;
            case B.Fetch:
                wag = true;
                Ears("ears_perk");
                // iris's throw goes back to her (avatar spec, Play), while she is out to take it.
                if (ball != null && ball.ByIris && Iris() is ZrAvatar her)
                {
                    Vector3 fromHer = transform.position - her.transform.position;
                    fromHer.y = 0;
                    fromHer = fromHer.sqrMagnitude > 1e-4f ? fromHer.normalized : -transform.forward;
                    Ball(her.Eyes, her.Eyes, fromHer);
                }
                else if (ball != null)
                    Ball(user, eye, fromUser);
                else
                    mind.Finished(B.Fetch);
                break;
            case B.Play:
                wag = true;
                Ears("ears_perk");
                if (PlayBall(user, eye, fromUser))
                    break;
                // The ball in the user's hand, its eyes on it.
                lookAt = ball != null && ball.Taken ? ball.Position : eye;
                if (!Moving)
                {
                    // Round the user a quarter at a time from where it is, a bow at each stop; first over to them.
                    bool far = Vector3.Distance(user, transform.position) > 1.6f;
                    if (far || (pose == "play_bow" && posedFor > kind.Find("play_bow").length))
                    {
                        pose = null;
                        Vector3 around = Quaternion.Euler(0, 90, 0) * fromUser;
                        Go(user + around * 1.0f, kind.trotSpeed, "play");
                    }
                    else if (pose == null && Faced(user))
                        pose = "play_bow";
                }
                break;
        }
        // Its head leads a turn: toward what it turns on the spot to face, before its body gets there; walking, into
        // the turn by part of it, smoothly, nothing else drawing its eyes.
        if (turningTo.HasValue)
            lookAt = turningTo.Value + Vector3.up * kind.height * 0.8f;
        else if (Moving && lookAt == null)
            leadYaw = steerAngle * LeadShare;
        if (Time.time < perkUntil)
            Ears("ears_perk");
        tailWeight = Mathf.MoveTowards(tailWeight, wag ? 1 : 0, Time.deltaTime * 2);
    }

    // The intent's step (B.Intent): go to its target, look at it, an emote, or wait where it is. A step with an end of
    // its own says it is done (mind.Finished); the rest last their seconds. True while it wags.
    bool Act(Vector3 user, Vector3 eye, Vector3 fromUser)
    {
        if (intent == null)
        {
            mind.Finished(B.Intent);
            return false;
        }
        Vector3 target = IntentTarget(eye);
        Vector3 ground = new Vector3(target.x, transform.position.y, target.z);
        string held = posture == Posture.Sit ? "sit" : posture == Posture.Lie || posture == Posture.Sleep ? "lie" : null;
        switch (intent.intent)
        {
            case "go_to":
            {
                if (intentGoal == null)
                {
                    Vector3 from = transform.position - ground;
                    from.y = 0;
                    from = from.sqrMagnitude > 1e-4f ? from.normalized : fromUser;
                    Vector3 want = intent.target == "user" ? user + fromUser * GoToUser
                        : intent.target == "event" ? ground + from * InvestigateStop : intentAt;
                    // The user off the deck: as near as the deck goes.
                    if (!NavMesh.SamplePosition(want, out var hit, 1.5f, NavMesh.AllAreas) &&
                        !(intent.target == "user" && NavMesh.SamplePosition(OntoDeck(want), out hit, 0.5f, NavMesh.AllAreas)))
                    {
                        Debug.Log($"zr: pet can't go to {intent.target}: off its walk area");
                        ReportIntent(intentId, "refused");
                        intentId = 0;
                        intent = null;
                        mind.Finished(B.Intent);
                        mind.EndedIntent();
                        return false;
                    }
                    intentGoal = hit.position;
                }
                Settle(intentGoal.Value, user, Vector3.Distance(transform.position, intentGoal.Value) > 2 ? kind.trotSpeed : kind.walkSpeed);
                Ears("ears_perk");
                if (settled && Faced(ground))
                {
                    lookAt = target;
                    if ((intentFor += Time.deltaTime) > GoToLook)
                        mind.Finished(B.Intent);
                }
                return intent.target == "user";
            }
            case "look_at":
                if (agent.hasPath)
                    agent.ResetPath();
                pose = Faced(ground) ? held : null;
                lookAt = target;
                Ears("ears_perk");
                return false;
            case "emote":
            {
                if (agent.hasPath)
                    agent.ResetPath();
                intentFor += Time.deltaTime;
                string e = intent.emote;
                if (e == "play_bow" || e == "stretch" || e == "look_around")
                {
                    // A standing clip: up first if sitting or lying (Move), then once through.
                    pose = e;
                    if (playing == e && posedFor > kind.Find(e).length)
                        mind.Finished(B.Intent);
                    return e == "play_bow";
                }
                pose = held;
                if (e == "ears_perk" || e == "ears_flat")
                    Ears(e);
                else if (e != "tail_wag" && intentFor <= Time.deltaTime)
                    Say(e);
                if (intentFor > EmoteFor)
                    mind.Finished(B.Intent);
                return e == "tail_wag";
            }
            default:  // wait
                if (agent.hasPath)
                    agent.ResetPath();
                pose = held;
                if (Glance())
                    lookAt = eye;
                return false;
        }
    }

    // The ball lies or rolls on its deck where it can get it, nobody holding it; or it has it in its mouth already.
    bool BallLoose()
    {
        return ball != null && (ball.Held == ZrBall.Holder.Pet || (ball.Grounded && Reachable(ball.Position)));
    }

    // Within its mouth's reach from the deck, on the deck's floor: not down in the core's well or on the tiers.
    bool Reachable(Vector3 p)
    {
        float r = area.Distance(p);
        return r >= DeckInner - 0.45f && r <= DeckOuter + 0.35f && Mathf.Abs(p.y - area.Floor - ZrBall.Radius) < 0.06f;
    }

    // Playing with the ball while there is one to play with: brought to the user when they watch, else batted about,
    // and after a few swipes brought over anyway, the user near. Lying by the user already, it is theirs to throw, and
    // it plays round them (Behave). True while it plays with the ball.
    bool PlayBall(Vector3 user, Vector3 eye, Vector3 fromUser)
    {
        if (ball == null)
            return false;
        if (game == Game.None)
        {
            bool withUser = Time.time - attendedAt < WithUser;
            if (ball.Taken || !BallLoose() || (withUser && Across(ball.Position - user) < BringBack))
                return false;
            game = Game.Chase;
            bring = withUser;
            bats = 0;
            batsLeft = Random.Range(2, 5);
            Debug.Log(bring ? "zr: pet brings the ball over to play" : "zr: pet plays with the ball");
        }
        Ball(user, eye, fromUser);
        return true;
    }

    // The ball game's steps: after it, then back to the user with it (bring) or a bow and a swipe at it; dropped at
    // their feet, a bow. The user taking it, or catching it, ends it with the bow.
    void Ball(Vector3 user, Vector3 eye, Vector3 fromUser)
    {
        if (ball.Taken && game != Game.Bow && game != Game.Done)
        {
            game = Game.Bow;
            pose = null;
            if (agent.hasPath)
                agent.ResetPath();
            Debug.Log($"zr: pet {(ball.InHand ? "the user" : "iris")} has the ball");
        }
        switch (game)
        {
            case Game.Chase:
                if (!Chase())
                    break;
                if (bring)
                {
                    ball.Take(head, kind.mouth);
                    game = Game.Carry;
                    Debug.Log($"zr: pet has the ball, {Vector3.Distance(user, transform.position):F1} m from the user");
                }
                else
                {
                    game = Game.Bat;
                    pose = null;
                }
                break;
            case Game.Carry:
            {
                float far = Vector3.Distance(user, transform.position);
                if (far < 2)
                    lookAt = eye;
                giveAt ??= user + fromUser * OfferAt;
                Settle(giveAt.Value, user, Hurry(far));
                if (settled && Faced(user))
                {
                    game = Game.Offer;
                    gameAt = Time.time;
                }
                break;
            }
            case Game.Offer:
                // Held up to them a moment, to take from its mouth; else dropped at their feet.
                lookAt = eye;
                if (Time.time - gameAt > OfferFor)
                {
                    ball.Drop(-fromUser * 0.4f);
                    game = Game.Bow;
                    pose = null;
                    Debug.Log("zr: pet dropped the ball at the user's feet");
                }
                break;
            case Game.Bow:
                lookAt = eye;
                if (agent.hasPath)
                    agent.ResetPath();
                if (pose == "play_bow" && posedFor > kind.Find("play_bow").length)
                {
                    pose = null;
                    game = mind.Current == B.Fetch ? Game.Done : Game.None;
                    if (mind.Current == B.Fetch)
                        mind.Finished(B.Fetch);
                }
                else if (pose != "play_bow" && Faced(user))
                    pose = "play_bow";
                break;
            case Game.Bat:
            {
                // A bow at it or a pounce on it (Quaternius's leap, 2026-11-14), then a swipe that sends it off ahead, a
                // little aside; and after it again.
                Vector3 b = ball.Position, ground = new Vector3(b.x, transform.position.y, b.z);
                lookAt = b;
                if (!ball.Free)
                {
                    game = Game.Chase;
                    break;
                }
                if (pose != "play_bow" && pose != "pounce")
                {
                    if (Faced(ground))
                        pose = Random.value < 0.5f ? "pounce" : "play_bow";
                    break;
                }
                // The swipe as the bow is held, or as the pounce lands.
                if (playing != pose || posedFor < kind.Find(pose).length * (pose == "pounce" ? 0.75f : 0.6f))
                    break;
                Vector3 dir = Quaternion.Euler(0, Random.Range(-35f, 35f), 0) * Flat(ground - transform.position);
                ball.Nudge(dir * Random.Range(1.2f, 2.4f) + Vector3.up * Random.Range(0.5f, 1.5f));
                pose = null;
                game = Game.Chase;
                bats++;
                if (bats >= batsLeft && Vector3.Distance(user, transform.position) < 4)
                    bring = true;
                Debug.Log($"zr: pet bats the ball ({bats}){(bring ? ", then brings it over" : "")}");
                break;
            }
            case Game.Done:
                lookAt = eye;
                break;
        }
    }

    // After the ball: to where it will be by the time it gets there, its mouth to it, planned afresh every
    // ChaseEvery. True once it can take it.
    bool Chase()
    {
        Vector3 b = ball.Position, ground = new Vector3(b.x, transform.position.y, b.z);
        lookAt = b;
        Vector3 d = ground - transform.position;
        Vector3 mouth = head != null ? head.TransformPoint(kind.mouth) : transform.position + transform.forward * 0.3f;
        float reach = Mathf.Clamp(Vector3.Dot(mouth - transform.position, transform.forward), 0.15f, 0.5f);
        float off = Across(b - mouth);
        bool low = ball.Free && b.y < area.Floor + PickUpLow && ball.Speed < PickUpSlower;
        if (low && (off < PickUp || (!Moving && d.magnitude < reach + 0.2f && Vector3.Angle(transform.forward, d) < 25)))
        {
            if (agent.hasPath)
                agent.ResetPath();
            return true;
        }
        if (Time.time >= chaseAt)
        {
            chaseAt = Time.time + ChaseEvery;
            float speed = Hurry(float.MaxValue);
            Vector3 p = ball.Ahead(d.magnitude / speed);
            p = ball.Ahead(Across(p - transform.position) / speed);
            Vector3 to = p - transform.position;
            to.y = 0;
            if (to.magnitude > reach + 0.1f)
                Go(p - to.normalized * reach, speed, "after the ball");
            else if (agent.hasPath)
                agent.ResetPath();
        }
        if (!Moving)
            Faced(ground);
        return false;
    }

    // Whether it glances at the user now: for a few seconds every so often, at random, so its head isn't on a beat.
    bool Glance()
    {
        if (Time.time >= glanceNext)
        {
            glanceUntil = Time.time + Random.Range(GlanceFor.x, GlanceFor.y);
            glanceNext = glanceUntil + Random.Range(GlanceEvery.x, GlanceEvery.y);
        }
        return Time.time < glanceUntil;
    }

    // Where to settle by the user: the spot it picked, while the user is still a comfortable distance from it; else a
    // new one at random round them, on the side it is on so it doesn't walk across their feet.
    Vector3 RestSpot(Vector3 user)
    {
        if (restAt.HasValue)
        {
            Vector3 d = restAt.Value - user;
            d.y = 0;
            if (d.magnitude >= KeepNear && d.magnitude <= KeepFar)
                return restAt.Value;
        }
        Vector3 from = transform.position - user;
        from.y = 0;
        Vector3? any = null;
        for (int tries = 0; tries < 12; tries++)
        {
            Vector3 dir = Quaternion.Euler(0, Random.Range(0f, 360f), 0) * Vector3.forward;
            Vector3 p = user + dir * Random.Range(SpotNear, SpotFar);
            if (!NavMesh.SamplePosition(p, out var hit, 0.2f, NavMesh.AllAreas))
                continue;
            any ??= hit.position;
            if (from.sqrMagnitude < 1e-4f || Vector3.Angle(from, dir) <= SpotSide)
            {
                any = hit.position;
                break;
            }
        }
        restAt = any ?? transform.position;
        return restAt.Value;
    }

    // To a spot near `want`, on the NavMesh and out of the way, going again only once the spot moved far enough.
    void Settle(Vector3 want, Vector3 user, float speed)
    {
        if (!NavMesh.SamplePosition(want, out var hit, 1.5f, NavMesh.AllAreas))
        {
            // The core's ledge or the parapet there, the user on the deck: the user's other side. The user off it (the
            // Hub puts them on the core's platform, 2026-11-10): the deck's edge nearest the spot, which stays put while
            // the user's other side would swing round the ledge with every turn of the head.
            Vector3 other = user + (user - want);
            if (!(OnDeck(user) && NavMesh.SamplePosition(other, out hit, 1.5f, NavMesh.AllAreas)) &&
                !NavMesh.SamplePosition(OntoDeck(want), out hit, 0.5f, NavMesh.AllAreas))
                return;
        }
        if (Vector3.Distance(hit.position, spot) > Resettle || (!settled && !Moving))
        {
            if (Vector3.Distance(hit.position, transform.position) > 0.15f)
            {
                spot = hit.position;
                Go(spot, speed, mind.Current.ToString().ToLowerInvariant());
                settled = false;
                pose = null;
                return;
            }
            spot = hit.position;
            if (agent.hasPath)
                agent.ResetPath();
        }
        if (!Moving && !settled)
            settled = true;
    }

    // The pet's walk ring, as BuildNavMesh lays it, less the agent's radius the NavMesh keeps from its edges.
    bool OnDeck(Vector3 p)
    {
        float r = area.Distance(p);
        return r >= DeckInner && r <= DeckOuter;
    }

    Vector3 OntoDeck(Vector3 p) => area.Clamp(p, DeckOuter - kind.radius - 0.05f, DeckInner + kind.radius + 0.05f);

    float DeckInner => area.inner > 0 ? area.inner + LedgeMargin : 0;
    float DeckOuter => area.radius - RailMargin;

    Vector3 Wander(Vector3 user)
    {
        Vector3 c = area.transform.position;
        float here = Mathf.Atan2(transform.position.x - c.x, transform.position.z - c.z);
        for (int tries = 0; tries < 10; tries++)
        {
            float a = here + Random.Range(-1.6f, 1.6f);
            // Half the time to the rail, to look out.
            float r = Random.value < 0.5f ? area.radius - RailMargin - 0.05f
                : Random.Range(area.inner + LedgeMargin + 0.3f, area.radius - RailMargin);
            var p = new Vector3(c.x + Mathf.Sin(a) * r, area.Floor, c.z + Mathf.Cos(a) * r);
            if (Vector3.Distance(p, user) > 1.5f && NavMesh.SamplePosition(p, out var hit, 0.5f, NavMesh.AllAreas))
                return hit.position;
        }
        return transform.position;
    }

    void Go(Vector3 to, float speed, string why)
    {
        if (!NavMesh.SamplePosition(to, out var hit, 1f, NavMesh.AllAreas))
            return;
        if (Vector3.Distance(hit.position, lastGoal) > 0.3f)
        {
            // Where it goes and why, to see on the headset's log what makes it move.
            var u = userSmooth;
            Debug.Log($"zr: pet goes {Vector3.Distance(transform.position, hit.position):F2} m ({why}), " +
                      $"{Vector3.Distance(u, hit.position):F2} m from the user, it was {Vector3.Distance(u, transform.position):F2}");
            lastGoal = hit.position;
        }
        agent.speed = speed;
        agent.SetDestination(hit.position);
        pose = null;
        settled = false;
    }

    // Whether it faces the target well enough to settle there. Standing, it steps round toward it until it does;
    // settled, it stays put unless the target has gone round behind it, then it gets up to turn (pose null).
    bool Faced(Vector3 target)
    {
        Vector3 d = target - transform.position;
        d.y = 0;
        if (d.sqrMagnitude < 1e-4f)
            return true;
        float angle = Vector3.SignedAngle(transform.forward, d, Vector3.up);
        if (posture != Posture.Stand || changing != null)
            return Mathf.Abs(angle) < TurnAround;
        if (Moving)
            return Mathf.Abs(angle) <= FacedDegrees;
        // Turning on through the last few degrees too, so it eases into facing it rather than stopping dead.
        Turn(angle, TurnOnSpot);
        if (Mathf.Abs(angle) <= FacedDegrees)
            return true;
        turningTo = target;
        return false;
    }

    // Turns toward a heading `angle` degrees off, at most `rate` degrees a second: speeding up and slowing at
    // TurnAccel, easing into the heading, never past it.
    void Turn(float angle, float rate)
    {
        float dt = Time.deltaTime;
        float want = Mathf.Clamp(angle * TurnEase, -rate, rate);
        want = Mathf.Sign(want) * Mathf.Min(Mathf.Abs(want), Mathf.Sqrt(2 * TurnAccel * Mathf.Abs(angle)));
        turnSpeed = Mathf.MoveTowards(turnSpeed, want, TurnAccel * dt);
        float by = turnSpeed * dt;
        if (Mathf.Abs(by) > Mathf.Abs(angle) && Mathf.Sign(by) == Mathf.Sign(angle))
            by = angle;
        transform.Rotate(0, by, 0);
        turnLeft = angle - by;
        turned = true;
    }

    // The body's clip from what it does: changing posture through the clip between the two, walking or trotting at
    // its speed, else its pose, else standing. It stands before it walks anywhere.
    void Move()
    {
        string was = playing;
        if (changing != null && posedFor >= kind.Find(changing).length)
        {
            posture = changingTo;
            changing = null;
        }
        if (changing == null)
        {
            var want = Moving ? Posture.Stand : PostureOf(pose);
            if (posture != want)
            {
                var (clip, next) = Step(posture, want);
                if (clip != null && kind.Find(clip) != null)
                {
                    changing = clip;
                    changingTo = next;
                    Play(clip);
                }
                else
                    posture = next;
            }
        }
        agent.isStopped = changing != null || posture != Posture.Stand;
        if (changing == null)
        {
            if (posture == Posture.Stand)
                Steer();
            else
                pace = 0;
            if (pace > 0.03f)
            {
                // Between two gaits' speeds, a little either way so it doesn't flicker.
                float walkTrot = (kind.walkSpeed + kind.trotSpeed) / 2;
                bool run = pace > (playing == "run" ? RunAbove - RunBand : RunAbove + RunBand);
                bool trot = !run && pace > (playing == "trot" || playing == "run" ? walkTrot - TrotBand : walkTrot + TrotBand);
                Play(run ? "run" : trot ? "trot" : "walk", pace / (run ? kind.runSpeed : trot ? kind.trotSpeed : kind.walkSpeed));
            }
            else if (posture == Posture.Stand)
                Play(pose != null && PostureOf(pose) == Posture.Stand ? pose : "idle");
            else
                Play(posture.ToString().ToLowerInvariant());
        }
        posedFor = playing == was ? posedFor + Time.deltaTime : 0;
    }

    static Posture PostureOf(string pose) =>
        pose == "sit" ? Posture.Sit : pose == "lie" ? Posture.Lie : pose == "sleep" ? Posture.Sleep : Posture.Stand;

    // The next step from one posture toward another, and the clip it takes; asleep it is lying first.
    static (string, Posture) Step(Posture from, Posture to)
    {
        switch (from)
        {
            case Posture.Stand:
                return to == Posture.Sit ? ("sit_down", Posture.Sit) : ("lie_down", Posture.Lie);
            case Posture.Sit:
                return to == Posture.Stand ? ("stand_up", Posture.Stand) : ("sit_to_lie", Posture.Lie);
            case Posture.Lie:
                return to == Posture.Stand ? ("get_up", Posture.Stand)
                    : to == Posture.Sit ? ("lie_to_sit", Posture.Sit) : (null, Posture.Sleep);
            default:
                return (null, Posture.Lie);
        }
    }

    // Along the agent's path: turned toward its next corner at an animal's rate, moving where it faces, slower the
    // more it still has to turn, easing into the stop; a corner behind it, it turns on the spot first, its paws
    // stepping round (Plant).
    void Steer()
    {
        if (!Moving)
        {
            pace = 0;
            steerAngle = 0;
            return;
        }
        float dt = Time.deltaTime;
        Vector3 to = agent.steeringTarget - transform.position;
        to.y = 0;
        float angle = to.sqrMagnitude > 1e-6f ? Vector3.SignedAngle(transform.forward, to, Vector3.up) : 0;
        steerAngle = angle;
        Turn(angle, pace < 0.05f ? TurnOnSpot : Mathf.Lerp(TurnWalking, TurnTrotting, pace / kind.trotSpeed));
        float along = Mathf.Clamp01((Mathf.Cos(angle * Mathf.Deg2Rad) - 0.3f) / 0.7f);
        float want = Mathf.Min(agent.speed * along, Mathf.Sqrt(2 * Decel * Mathf.Max(agent.remainingDistance, 0)));
        pace = Mathf.MoveTowards(pace, want, (want > pace ? Accel : Decel) * dt);
        agent.nextPosition = transform.position + transform.forward * pace * dt;
        transform.position = agent.nextPosition;
    }

    void Fade()
    {
        layers.SetInputWeight(1, tailWeight);
        earsWeight = Mathf.MoveTowards(earsWeight, earsPlaying != null ? 1 : 0, Time.deltaTime * 3);
        layers.SetInputWeight(2, ears.IsValid() ? earsWeight : 0);
    }

    // Its paws' height, for its hologram's scanlines and interference (zr/Fox): its renderer's matrix is the hips'.
    static readonly int FeetId = Shader.PropertyToID("_ZrPetFeet");

    void LateUpdate()
    {
        if (!enabled || hips == null || abHidden)
            return;
        Shader.SetGlobalFloat(FeetId, transform.position.y);
        Inertialize();
        Bend();
        Plant();
        LookAt();
        Swing();
    }

    // The pose shown last eased into the clip just switched to: their difference per bone decays as a critically
    // damped spring from rest. (Starting it with the old pose's motion carried a leg's swing on past the new clip's
    // and back: twitches on the headset.)
    void Inertialize()
    {
        if (switched)
        {
            switched = false;
            since = 0;
            for (int i = 0; i < bones.Length; i++)
                offset[i] = Vector(shown[i] * Quaternion.Inverse(bones[i].localRotation));
            hipsOffset = hipsShown - hips.localPosition;
        }
        float ease = (1 + Ease * since) * Mathf.Exp(-Ease * since);
        if (ease > 1e-3f)
        {
            for (int i = 0; i < bones.Length; i++)
            {
                Vector3 x = offset[i] * ease;
                float a = x.magnitude;
                if (a > 1e-5f)
                    bones[i].localRotation = Quaternion.AngleAxis(a * Mathf.Rad2Deg, x / a) * bones[i].localRotation;
            }
            hips.localPosition += hipsOffset * ease;
        }
        since += Time.deltaTime;
        for (int i = 0; i < bones.Length; i++)
            shown[i] = bones[i].localRotation;
        hipsShown = hips.localPosition;
        haveShown = true;
    }

    // A rotation as its axis times its angle (radians), the short way round.
    static Vector3 Vector(Quaternion q)
    {
        if (q.w < 0)
            q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
        q.ToAngleAxis(out float degrees, out Vector3 axis);
        return float.IsFinite(axis.x) && degrees > 1e-4f ? axis * (degrees * Mathf.Deg2Rad) : Vector3.zero;
    }

    // Turning: the body bent into the turn, from the loins to the neck, and leaning into it at speed.
    void Bend()
    {
        float dt = Mathf.Max(Time.deltaTime, 1e-4f);
        float yaw = transform.eulerAngles.y;
        float rate = Mathf.DeltaAngle(lastYaw, yaw) / dt;
        lastYaw = yaw;
        yawRate = Mathf.Lerp(yawRate, rate, 1 - Mathf.Exp(-dt * 8));
        bool standing = posture == Posture.Stand && changing == null;
        float walking = Mathf.Clamp01(pace / ArcPace);
        float want = Mathf.Lerp(turnLeft * SpotLead, Arc * yawRate / Mathf.Max(pace, ArcPace), walking);
        bend = Mathf.Lerp(bend, standing ? Mathf.Clamp(want, -BendMost, BendMost) : 0, 1 - Mathf.Exp(-dt * BendRate));
        if (!standing)
            return;
        var bones = new[] { spine, chest, neck };
        for (int i = 0; i < bones.Length; i++)
            if (bones[i] != null)
                bones[i].rotation = Quaternion.AngleAxis(bend * BendShares[i], Vector3.up) * bones[i].rotation;
        float lean = Mathf.Clamp(-yawRate * pace * Lean, -8, 8);
        hips.rotation = Quaternion.AngleAxis(lean, transform.forward) * hips.rotation;
    }

    // The paws on the floor: each paw the clip puts on the ground (low, and not swinging forward) stays where it was put
    // while the body moves and turns over it, its leg reaching for it; it lifts when the clip lifts it, easing back
    // into the clip's swing, or steps on its own once the body has gone too far over it, while the legs beside it
    // stand. In every posture: where one clip leaves a paw and the next has it differ (the dog shifted its paws
    // between takes, up to 10 cm), the switch eased the paw over the floor; held, it steps there instead.
    void Plant()
    {
        float dt = Time.deltaTime;
        if (legs.Count == 0 || dt <= 0)
            return;
        plantWeight = Mathf.MoveTowards(plantWeight, 1, dt * 5);
        float yaw = transform.eulerAngles.y;
        Vector3 pivot = transform.position;
        foreach (var leg in legs)
        {
            Quaternion clipRot = leg.paw.rotation;
            Vector3 toe = leg.toes.position + leg.toes.rotation * Vector3.up * leg.toeLength;
            Vector3 foot = toe - leg.paw.position;  // the wrist or hock to the toes' tip, as the clip has them
            Vector3 local = transform.InverseTransformPoint(toe);
            float forward = leg.seen ? (local.z - leg.last.z) / dt : 0;
            leg.last = local;
            leg.seen = true;
            if (plantWeight <= 0)
            {
                leg.planted = leg.stepping = false;
                leg.step = 1;
                leg.from = leg.to = Vector3.zero;
                continue;
            }
            bool ground = local.y < Ground && forward < 0.05f;
            Vector3 target = toe;
            Quaternion rot = clipRot;
            if (leg.planted)
            {
                Vector3 at = new Vector3(leg.at.x, toe.y, leg.at.z);
                float twist = Mathf.DeltaAngle(yaw, leg.yaw);
                rot = Quaternion.AngleAxis(twist, Vector3.up) * clipRot;
                // Out of reach, the paw slides along the floor toward the leg rather than the leg snapping straight
                // or stepping in mid-stride: the outer hind leg in a turn.
                Vector3 within = Within(leg, at, rot * Quaternion.Inverse(clipRot) * foot, leg.reach * Reach);
                if (within != at)
                {
                    at = within;
                    leg.at = new Vector3(at.x, leg.at.y, at.z);
                }
                Vector3 drift = at - toe;
                drift.y = 0;
                bool far = drift.magnitude > StepDrift || Mathf.Abs(twist) > StepTwist;
                if (!ground || (far && leg.near[0].planted && leg.near[1].planted))
                {
                    leg.planted = false;
                    leg.stepping = ground;
                    leg.step = 0;
                    leg.from = at - toe;
                    leg.fromYaw = twist;
                    // A step of its own lands ahead of where the clip has the paw, by part of the turn and move the
                    // body makes meanwhile, so it doesn't fall behind again at once.
                    // Walking, the clip's own swing puts the paw ahead.
                    leg.to = Vector3.zero;
                    if (leg.stepping && pace < 0.05f)
                    {
                        Vector3 r = toe - pivot;
                        r.y = 0;
                        leg.to = Quaternion.AngleAxis(turnSpeed * StepTime * Lead, Vector3.up) * r - r;
                    }
                }
                else
                    target = at;
            }
            if (!leg.planted)
            {
                leg.step = Mathf.Min(leg.step + dt / StepTime, 1);
                float s = leg.step * leg.step * (3 - 2 * leg.step);
                target = toe + Vector3.Lerp(leg.from, leg.to, s);
                rot = Quaternion.AngleAxis(leg.fromYaw * (1 - s), Vector3.up) * clipRot;
                if (leg.stepping)
                    target.y += Lift * Mathf.Sin(Mathf.PI * leg.step);
                if (leg.step >= 1 && ground)
                {
                    leg.planted = true;
                    leg.stepping = false;
                    leg.at = target;
                    leg.yaw = yaw;
                    rot = clipRot;
                }
            }
            target = Vector3.Lerp(toe, target, plantWeight);
            rot = Quaternion.Slerp(clipRot, rot, plantWeight);
            foot = rot * Quaternion.Inverse(clipRot) * foot;
            target = SoftWithin(leg, target, foot);
            Reach2(leg, target - foot);
            leg.paw.rotation = rot;
        }
    }

    // The toes at `toe` moved toward the leg along the floor (or straight at it, if it is too high above them) until
    // the wrist or hock, `foot` back from them, is at most `most` from the shoulder or hip.
    static Vector3 Within(Leg leg, Vector3 toe, Vector3 foot, float most)
    {
        Vector3 d = toe - foot - leg.upper.position;
        if (d.magnitude <= most)
            return toe;
        Vector3 flat = new Vector3(d.x, 0, d.z);
        if (Mathf.Abs(d.y) < most && flat.sqrMagnitude > 1e-8f)
            return toe + flat * (Mathf.Sqrt(most * most - d.y * d.y) / flat.magnitude - 1);
        return toe - d * (1 - most / d.magnitude);
    }

    // The same, eased: reaches beyond SoftReach of the leg are drawn in smoothly toward Reach, never past it.
    static Vector3 SoftWithin(Leg leg, Vector3 toe, Vector3 foot)
    {
        float r = (toe - foot - leg.upper.position).magnitude;
        float soft = leg.reach * SoftReach, hard = leg.reach * Reach;
        if (r <= soft)
            return toe;
        float eased = soft + (hard - soft) * (float)System.Math.Tanh((r - soft) / (hard - soft));
        return Within(leg, toe, foot, eased);
    }

    // Two-bone IK: the upper and lower bones turned so the lower one's end (the wrist or hock) is at `target`. The knee
    // or elbow bends about its own hinge (fox.py turns the leg bones about their x only) and keeps the way it bends: a
    // hinge from the bones' cross product flips as the leg straightens, which snapped the knee.
    const float FoldNear = 0.03f;  // m, hip to paw (as fox.py FOLD_NEAR)

    static void Reach2(Leg leg, Vector3 target)
    {
        Transform upper = leg.upper, lower = leg.lower, end = leg.paw;
        Vector3 a = upper.position, b = lower.position, c = end.position;
        Vector3 ab = b - a, bc = c - b, at = target - a;
        float l1 = ab.magnitude, l2 = bc.magnitude;
        if (l1 < 1e-5f || l2 < 1e-5f || at.sqrMagnitude < 1e-8f)
            return;
        Vector3 hinge = lower.rotation * Vector3.right;
        float bend = Vector3.SignedAngle(ab, bc, hinge);
        if (Mathf.Abs(bend) > 5)
            leg.bendSign = Mathf.Sign(bend);
        float d = Mathf.Clamp(at.magnitude, Mathf.Abs(l1 - l2) + 1e-4f, (l1 + l2) * 0.999f);
        float want = leg.bendSign * (180 - Inner(d, l1, l2) * Mathf.Rad2Deg);
        lower.rotation = Quaternion.AngleAxis(want - bend, hinge) * lower.rotation;
        // Folded tight the paw is a centimetre or two from the hip, where the line to it (and so the aim) swings round
        // with each millimetre: there the thigh keeps the clip's direction (fox.py leans it the way a folded leg goes).
        // The leg swings about its hinge (forward and back) first, then the rest the shortest way: from-to alone has no
        // axis to keep where the clip's paw and the planted one are on opposite sides of the hip (sitting down from a
        // walk, the paw left behind and the clip's folded forward), and spun the thigh over the top in a frame.
        Vector3 now = end.position - a;
        float sure = Mathf.Clamp01((Mathf.Min(now.magnitude, at.magnitude) - FoldNear / 2) / (FoldNear / 2));
        Quaternion swing = Quaternion.AngleAxis(Vector3.SignedAngle(Vector3.ProjectOnPlane(now, hinge),
                                                                    Vector3.ProjectOnPlane(at, hinge), hinge), hinge);
        Quaternion aim = Quaternion.FromToRotation(swing * now, at) * swing;
        upper.rotation = Quaternion.Slerp(Quaternion.identity, aim, sure) * upper.rotation;
    }

    // The angle (radians) between sides s1 and s2 of a triangle whose third side is `opposite`.
    static float Inner(float opposite, float s1, float s2) =>
        Mathf.Acos(Mathf.Clamp((s1 * s1 + s2 * s2 - opposite * opposite) / (2 * s1 * s2), -1, 1));

    // The tail and ears, root to tip: each bone's tip pulled by a spring toward where the clip puts it, so they trail
    // the body's moves and swing a little past.
    void Swing()
    {
        float dt = Mathf.Min(Time.deltaTime, 1f / 30);
        foreach (var s in springs)
        {
            Vector3 root = s.bone.position;
            Vector3 want = root + s.bone.rotation * Vector3.up * s.length;
            if (!s.live || (s.tip - want).sqrMagnitude > 0.25f)
            {
                s.tip = want;
                s.speed = Vector3.zero;
                s.live = true;
            }
            s.speed += ((want - s.tip) * s.stiffness - s.speed * s.damping) * dt;
            s.tip += s.speed * dt;
            Vector3 d = s.tip - root;
            if (d.sqrMagnitude < 1e-8f)
                continue;
            s.tip = root + d.normalized * s.length;
            s.bone.rotation = Quaternion.FromToRotation(s.bone.rotation * Vector3.up, d) * s.bone.rotation;
        }
    }

    // Look-at (spec, Animation): head and neck turned toward the target on top of the clip, clamped, eased. Measured
    // from where the clip has the head looking (its gaze), so the eyes end on the target whatever the clip does with
    // the head; turned round the vertical first, then up or down in the plane it then looks along, so the head doesn't
    // roll. The neck takes part of the turn and the head the rest.
    void LookAt()
    {
        if (neck == null || head == null || gazeLocal == Vector3.zero)
            return;
        Vector3 gaze = head.rotation * gazeLocal;
        float yaw = 0, pitch = 0;
        bool on = playing != "sleep" && (lookAt.HasValue || leadYaw.HasValue);
        if (on && lookAt.HasValue)
        {
            Vector3 want = lookAt.Value - head.position;
            float limit = posture == Posture.Lie || posture == Posture.Sleep ? LookPitchLying : LookPitch;
            yaw = Mathf.Clamp(Vector3.SignedAngle(Flat(gaze), Flat(want), Vector3.up), -LookYaw, LookYaw);
            pitch = Mathf.Clamp(Elevation(want) - Elevation(gaze), -limit, limit);
        }
        else if (on)
            yaw = Mathf.Clamp(leadYaw.Value, -LookYaw, LookYaw);
        float dt = Time.deltaTime, k = 1 - Mathf.Exp(-dt * 3);
        lookYaw = Mathf.Lerp(lookYaw, yaw, k);
        lookPitch = Mathf.Lerp(lookPitch, pitch, k);
        lookWeight = Mathf.MoveTowards(lookWeight, on ? 1 : 0, dt * 1.5f);
        if (lookWeight <= 0)
            return;
        Quaternion turn = Quaternion.AngleAxis(lookYaw * lookWeight, Vector3.up);
        Vector3 across = turn * Flat(gaze);
        float up = Mathf.Clamp(Elevation(gaze) + lookPitch * lookWeight, -80, 80) * Mathf.Deg2Rad;
        Vector3 aim = across * Mathf.Cos(up) + Vector3.up * Mathf.Sin(up);
        Quaternion all = Quaternion.FromToRotation(turn * gaze, aim) * turn;
        neck.rotation = Quaternion.Slerp(Quaternion.identity, all, 0.4f) * neck.rotation;
        head.rotation = Quaternion.FromToRotation(head.rotation * gazeLocal, aim) * head.rotation;
    }

    static float Across(Vector3 v) => new Vector2(v.x, v.z).magnitude;

    // How fast it goes somewhere `far` metres off when it hurries: runs, trots or walks.
    float Hurry(float far) => far > RunFrom ? Mathf.Max(kind.runSpeed * RunShare, RunAbove + 2 * RunBand)
        : far > 2 ? kind.trotSpeed : kind.walkSpeed;

    static Vector3 Flat(Vector3 v)
    {
        v.y = 0;
        return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
    }

    static float Elevation(Vector3 v) => Mathf.Atan2(v.y, new Vector2(v.x, v.z).magnitude) * Mathf.Rad2Deg;

    // The headset taken off or the app sent to the back: it may be killed there without OnDestroy.
    void OnApplicationPause(bool paused)
    {
        if (paused && kind != null && agent != null)
            Save();
    }

    void OnDestroy()
    {
        OVRManager.HMDUnmounted -= Unmounted;
        OVRManager.HMDMounted -= Mounted;
        // Started only once Start got as far as the NavMesh.
        if (agent != null)
        {
            draws.Dispose();
            triangles.Dispose();
        }
        if (desktop != null)
            desktop.Companion -= FromHost;
        if (kind != null && agent != null)
            Save();
        if (graph.IsValid())
            graph.Destroy();
        navMesh.Remove();
    }
}
