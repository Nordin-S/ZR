using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Animations;
using UnityEngine.Playables;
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
/// - It steers itself along the NavMesh's path: it turns at an animal's rate and walks where it faces, slower while it
///   still has to turn, stepping round on the spot for a sharp turn; the agent only plans the path.
/// - Turning, its back curves into the turn and it leans into it; its tail and ears trail on springs.
public class ZrPet : MonoBehaviour
{
    public ZrPetKind kind;

    // Where it settles relative to the user: this far from them, and if it is in front of them (within InFront
    // degrees of where they have been facing), round to their side (ToSide degrees off it), out of the way of what's
    // ahead; far enough round that their facing swinging back and forth doesn't bring it in front again.
    const float Beside = 1.1f, InFront = 35, ToSide = 85;
    // Anywhere this near and far from the user is as good as beside them: it stays put, rather than moving each time
    // they turn their head.
    const float NearUser = 0.8f, FarUser = 1.8f;
    // The user's place and facing as it settles by, smoothed over this many seconds, so their head leaning, looking
    // down at it or glancing round doesn't move it.
    const float UserSmoothing = 1, FacingSmoothing = 3;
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
    // Steering: degrees a second it turns walking and trotting; metres a second per second it speeds up and slows.
    const float TurnWalking = 200, TurnTrotting = 110, Accel = 1.5f, Decel = 2f;
    // Facing something, the most it is off before it turns to it, standing; settled, before it gets up to turn.
    const float FacedDegrees = 10, TurnAround = 120;
    // How fast a switched clip's difference dies away (inertialization), per second: gone in about half a second,
    // easing out without overshoot.
    const float Ease = 10;
    // Stepping round on the spot keeps going this long after the turn, so it doesn't flick between stepping and
    // standing.
    const float StepHold = 0.3f;
    // Turning, its back curves this many degrees per degree a second, and it leans this many per (degree a second
    // times metre a second).
    const float Curve = 0.15f, Lean = 0.1f;

    enum Posture { Stand, Sit, Lie, Sleep }

    ZrPetMind mind = new ZrPetMind();
    OVRCameraRig rig;
    ZrDesktop desktop;
    ZrWalkArea area;
    NavMeshAgent agent;
    NavMeshDataInstance navMesh;
    Animator animator;
    Transform neck, head;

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
    int playStep;
    float lookYaw, lookPitch, lookWeight;
    Vector3? lookAt;
    float wayStart = -1, feetStart = -1;

    Posture posture = Posture.Stand;
    string changing;  // the clip taking it to changingTo
    Posture changingTo;
    float pace, yawRate, lastYaw;  // pace: metres a second it walks now
    bool turning;  // stepping round on the spot
    float steppedAt = -1;
    Vector3 userSmooth, facingSmooth;
    bool haveUser;
    Vector3? away;  // where a reflex is taking it, fixed for the episode
    Vector3? greetAt;  // where it greets the user, fixed when the greeting starts
    Vector3 lastGoal;

    // Inertialization: each bone's pose as shown last frame, and the difference at the last switch, easing out.
    Transform[] bones;
    Transform hips, spine, chest;
    Quaternion[] shown;
    Vector3[] offset;
    Vector3 hipsShown, hipsOffset;
    bool switched, haveShown;
    float since;

    // Springs: tail and ears, root to tip; each bone's tip in the world, trailing where the clip puts it.
    class Spring
    {
        public Transform bone;
        public float length, stiffness, damping;
        public Vector3 tip, speed;
        public bool live;
    }
    readonly List<Spring> springs = new List<Spring>();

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
        bones = GetComponentInChildren<SkinnedMeshRenderer>().bones;
        shown = new Quaternion[bones.Length];
        offset = new Vector3[bones.Length];
        AddSprings();
        BuildNavMesh();
        Animate();
        OVRManager.HMDUnmounted += Unmounted;
        OVRManager.HMDMounted += Mounted;
    }

    // The walk area's ring as the NavMesh's one source: no scene geometry to collect, and nothing on the deck that
    // stands in the way so far.
    void BuildNavMesh()
    {
        var settings = NavMesh.CreateSettings();
        settings.agentRadius = kind.radius;
        settings.agentHeight = kind.height;
        settings.agentClimb = 0.05f;
        float outer = area.radius - RailMargin, inner = area.inner + LedgeMargin;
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
        Debug.Log($"zr: pet on a NavMesh ring {inner:F2}-{outer:F2} m round the core");
    }

    void Animate()
    {
        animator.applyRootMotion = false;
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

    void Update()
    {
        turning = false;
        Vector3 eye = rig.centerEyeAnchor.position;
        Vector3 head = new Vector3(eye.x, transform.position.y, eye.z);
        Vector3 facing = rig.centerEyeAnchor.forward;
        facing.y = 0;
        if (!haveUser)
        {
            userSmooth = head;
            facingSmooth = facing;
            haveUser = true;
        }
        userSmooth = Vector3.Lerp(userSmooth, head, 1 - Mathf.Exp(-Time.deltaTime / UserSmoothing));
        facingSmooth = Vector3.Lerp(facingSmooth, facing, 1 - Mathf.Exp(-Time.deltaTime / FacingSmoothing));
        Vector3 user = userSmooth;
        Senses(eye);
        if (Time.time >= thinkAt)
        {
            thinkAt = Time.time + ThinkSeconds;
            var was = mind.Current;
            var s = new ZrPetMind.Senses
            {
                UserDistance = Vector3.Distance(user, transform.position),
                Working = WorkingPanel() != null,
                Attending = attended >= AttendSeconds,
                Moving = Moving,
                Returned = returned,
                Quiet = quiet,
            };
            returned = false;
            var b = mind.Think(ThinkSeconds, s);
            if (b != was)
            {
                settled = false;
                pose = null;
                wandering = false;
                exploreUntil = 0;
                greetAt = null;
                Debug.Log($"zr: pet {b.ToString().ToLowerInvariant()} (energy {mind.Energy:F2}, curiosity {mind.Curiosity:F2}, " +
                          $"affection {mind.Affection:F2}, play {mind.Play:F2})");
            }
        }
        if (!Reflexes(eye, user))
            Behave(user, eye);
        Move();
        Fade();
    }

    bool Moving => agent.pathPending || (agent.hasPath && agent.remainingDistance > agent.stoppingDistance + 0.02f);

    void Senses(Vector3 eye)
    {
        Vector3 chest = transform.position + Vector3.up * kind.height * 0.6f;
        float angle = Vector3.Angle(rig.centerEyeAnchor.forward, chest - eye);
        attended = angle < AttendDegrees ? attended + Time.deltaTime : 0;
        bool busy = attended > 0 || WorkingPanel() != null;
        quiet = busy ? 0 : quiet + Time.deltaTime;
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
        float toUser = Vector3.Distance(user, transform.position);
        Episode(ref feetStart, toUser < Feet, "by the user's feet");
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
        if (toUser < Feet)
        {
            if (away == null || !Moving)
            {
                Vector3 from = transform.position - user;
                from.y = 0;
                away = user + (from.sqrMagnitude > 1e-4f ? from.normalized : -transform.forward) * Beside;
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
        Vector3 forward = facingSmooth.sqrMagnitude > 1e-4f ? facingSmooth.normalized : Vector3.forward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        float side = Vector3.Dot(transform.position - user, right) >= 0 ? 1 : -1;
        Vector3 besideUser = SettleSpot(user, forward, side);
        lookAt = null;
        Ears(null);
        bool wag = false;
        switch (mind.Current)
        {
            case B.Rest:
            case B.Watch:
            case B.Sleep:
            case B.Follow:
                Settle(besideUser, side, user, mind.Current == B.Follow && Vector3.Distance(user, transform.position) > 3
                    ? kind.trotSpeed : kind.walkSpeed);
                if (settled)
                    pose = !Faced(user) ? null
                        : mind.Current == B.Sleep ? "sleep" : mind.Current == B.Watch || mind.Energy > 0.45f ? "sit" : "lie";
                if (mind.Current != B.Sleep)
                {
                    var panel = WorkingPanel();
                    // Watching, mostly the panel, now and then the user; resting, the user now and then.
                    float t = Time.time % 8;
                    lookAt = mind.Current == B.Watch && panel != null && t > 2 ? panel.transform.position
                        : t < 4 || mind.Current == B.Follow ? eye : (Vector3?)null;
                }
                Ears(mind.Current == B.Sleep ? "ears_flat" : null);
                break;
            case B.Greet:
                greetAt ??= user + (forward * 0.7f + right * side * 0.5f);
                Settle(greetAt.Value, side, user, kind.trotSpeed);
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
                    exploreUntil = Time.time + 7;
                if (exploreUntil > 0 && Time.time < exploreUntil)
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
            case B.Play:
                wag = true;
                lookAt = eye;
                Ears("ears_perk");
                if (!Moving)
                {
                    // Round the user a quarter at a time, a bow at each stop; first over to them.
                    bool far = Vector3.Distance(user, transform.position) > 1.6f;
                    if (far || (pose == "play_bow" && posedFor > kind.Find("play_bow").length))
                    {
                        pose = null;
                        playStep++;
                        Vector3 around = Quaternion.Euler(0, playStep * 90, 0) * (right * side);
                        Go(user + around * 1.0f, kind.trotSpeed, "play");
                    }
                    else if (pose == null && Faced(user))
                        pose = "play_bow";
                }
                break;
        }
        tailWeight = Mathf.MoveTowards(tailWeight, wag ? 1 : 0, Time.deltaTime * 2);
    }

    // Where to settle by the user: where it is, if that is a comfortable distance and not in front of them; else on
    // the line from them to it at Beside, turned round to their side if that is in front.
    Vector3 SettleSpot(Vector3 user, Vector3 forward, float side)
    {
        Vector3 from = transform.position - user;
        from.y = 0;
        float d = from.magnitude;
        if (d < 1e-3f)
            from = -forward;
        float bearing = Vector3.SignedAngle(forward, from, Vector3.up);
        bool inFront = Mathf.Abs(bearing) < InFront;
        if (d >= NearUser && d <= FarUser && !inFront)
            return transform.position;
        if (inFront)
            from = Quaternion.AngleAxis(side * ToSide, Vector3.up) * forward;
        return user + from.normalized * Beside;
    }

    // To a spot near `want`, on the NavMesh and out of the way, going again only once the spot moved far enough.
    void Settle(Vector3 want, float side, Vector3 user, float speed)
    {
        if (!NavMesh.SamplePosition(want, out var hit, 1.5f, NavMesh.AllAreas))
        {
            // The core's ledge or the parapet there: the user's other side.
            Vector3 other = user + (user - want);
            if (!NavMesh.SamplePosition(other, out hit, 1.5f, NavMesh.AllAreas))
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
        }
        if (!Moving && !settled)
            settled = true;
    }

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
        if (Mathf.Abs(angle) <= FacedDegrees)
            return true;
        if (!Moving)
        {
            transform.Rotate(0, Mathf.Clamp(angle, -150 * Time.deltaTime, 150 * Time.deltaTime), 0);
            turning = true;
        }
        return false;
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
                // Between the two gaits' speeds, a little either way so it doesn't flicker.
                float mid = (kind.walkSpeed + kind.trotSpeed) / 2;
                bool trot = pace > (playing == "trot" ? mid - 0.05f : mid + 0.05f);
                Play(trot ? "trot" : "walk", pace / (trot ? kind.trotSpeed : kind.walkSpeed));
            }
            else if (turning || Time.time - steppedAt < StepHold)
                Play("walk", 0.5f);
            else if (posture == Posture.Stand)
                Play(pose != null && PostureOf(pose) == Posture.Stand ? pose : "idle");
            else
                Play(posture.ToString().ToLowerInvariant());
        }
        if (turning)
            steppedAt = Time.time;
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
    // more it still has to turn, easing into the stop; a corner behind it, it steps round on the spot first.
    void Steer()
    {
        if (!Moving)
        {
            pace = 0;
            return;
        }
        float dt = Time.deltaTime;
        Vector3 to = agent.steeringTarget - transform.position;
        to.y = 0;
        float angle = to.sqrMagnitude > 1e-6f ? Vector3.SignedAngle(transform.forward, to, Vector3.up) : 0;
        float rate = Mathf.Lerp(TurnWalking, TurnTrotting, pace / kind.trotSpeed);
        transform.Rotate(0, Mathf.Clamp(angle, -rate * dt, rate * dt), 0);
        float along = Mathf.Clamp01((Mathf.Cos(angle * Mathf.Deg2Rad) - 0.3f) / 0.7f);
        float want = Mathf.Min(agent.speed * along, Mathf.Sqrt(2 * Decel * Mathf.Max(agent.remainingDistance, 0)));
        pace = Mathf.MoveTowards(pace, want, (want > pace ? Accel : Decel) * dt);
        turning = along < 0.05f && pace < 0.05f;
        agent.nextPosition = transform.position + transform.forward * pace * dt;
        transform.position = agent.nextPosition;
    }

    void Fade()
    {
        layers.SetInputWeight(1, tailWeight);
        earsWeight = Mathf.MoveTowards(earsWeight, earsPlaying != null ? 1 : 0, Time.deltaTime * 3);
        layers.SetInputWeight(2, ears.IsValid() ? earsWeight : 0);
    }

    void LateUpdate()
    {
        if (!enabled || hips == null)
            return;
        Inertialize();
        Bend();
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

    // Turning: the back curved into the turn, from the loins to the neck, and the body leaning into it at speed.
    void Bend()
    {
        float dt = Mathf.Max(Time.deltaTime, 1e-4f);
        float yaw = transform.eulerAngles.y;
        float rate = Mathf.DeltaAngle(lastYaw, yaw) / dt;
        lastYaw = yaw;
        yawRate = Mathf.Lerp(yawRate, rate, 1 - Mathf.Exp(-dt * 8));
        if (posture != Posture.Stand || changing != null)
            return;
        float curve = Mathf.Clamp(yawRate * Curve, -25, 25);
        foreach (var (bone, share) in new[] { (spine, 0.3f), (chest, 0.3f), (neck, 0.4f) })
            if (bone != null)
                bone.rotation = Quaternion.AngleAxis(curve * share, Vector3.up) * bone.rotation;
        float lean = Mathf.Clamp(-yawRate * pace * Lean, -8, 8);
        hips.rotation = Quaternion.AngleAxis(lean, transform.forward) * hips.rotation;
    }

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

    // Look-at (spec, Animation): head and neck turned toward the target on top of the clip, clamped, eased.
    void LookAt()
    {
        if (neck == null || head == null)
            return;
        float yaw = 0, pitch = 0;
        if (lookAt.HasValue && playing != "sleep")
        {
            Vector3 d = transform.InverseTransformDirection(lookAt.Value - head.position);
            yaw = Mathf.Clamp(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, -70, 70);
            pitch = Mathf.Clamp(-Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg, -35, 35);
        }
        float k = 1 - Mathf.Exp(-Time.deltaTime * 4);
        lookYaw = Mathf.Lerp(lookYaw, yaw, k);
        lookPitch = Mathf.Lerp(lookPitch, pitch, k);
        lookWeight = Mathf.MoveTowards(lookWeight, lookAt.HasValue ? 1 : 0, Time.deltaTime * 2);
        Vector3 side = transform.right;
        foreach (var (bone, share) in new[] { (neck, 0.4f), (head, 0.6f) })
            bone.rotation = Quaternion.AngleAxis(lookYaw * share * lookWeight, Vector3.up) *
                            Quaternion.AngleAxis(lookPitch * share * lookWeight, side) * bone.rotation;
    }

    void OnDestroy()
    {
        OVRManager.HMDUnmounted -= Unmounted;
        OVRManager.HMDMounted -= Mounted;
        if (graph.IsValid())
            graph.Destroy();
        navMesh.Remove();
    }
}
