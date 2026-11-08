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
public class ZrPet : MonoBehaviour
{
    public ZrPetKind kind;
    [Tooltip("Seconds to crossfade from one clip to the next")]
    public float fade = 0.4f;

    // Where it settles relative to the user: beside them, a little behind, out of the way of what's in front.
    const float Beside = 1.1f, Behind = 0.3f;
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

    ZrPetMind mind = new ZrPetMind();
    OVRCameraRig rig;
    ZrDesktop desktop;
    ZrWalkArea area;
    NavMeshAgent agent;
    NavMeshDataInstance navMesh;
    Animator animator;
    Transform neck, head;

    PlayableGraph graph;
    AnimationMixerPlayable bodyMixer;
    AnimationLayerMixerPlayable layers;
    readonly AnimationClipPlayable[] slots = new AnimationClipPlayable[2];
    int active = -1, previous = -1;
    float blend = 1;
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
        }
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
        if (NavMesh.SamplePosition(transform.position, out var hit, 2, NavMesh.AllAreas))
            agent.Warp(hit.position);
        spot = transform.position;
        Debug.Log($"zr: pet on a NavMesh ring {inner:F2}-{outer:F2} m round the core");
    }

    void Animate()
    {
        animator.applyRootMotion = false;
        graph = PlayableGraph.Create("zr pet");
        graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
        bodyMixer = AnimationMixerPlayable.Create(graph, 2);
        layers = AnimationLayerMixerPlayable.Create(graph, 3);
        graph.Connect(bodyMixer, 0, layers, 0);
        layers.SetInputWeight(0, 1);
        tail = AnimationClipPlayable.Create(graph, kind.Find("tail_wag"));
        graph.Connect(tail, 0, layers, 1);
        layers.SetLayerMaskFromAvatarMask(1, Mask(n => n.StartsWith("tail.")));
        layers.SetLayerMaskFromAvatarMask(2, Mask(n => n.StartsWith("ear.")));
        AnimationPlayableOutput.Create(graph, "pet", animator).SetSourcePlayable(layers);
        graph.Play();
        Play("idle");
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

    /// Crossfades the body to the clip of that name from what plays now.
    void Play(string name, float speed = 1)
    {
        if (name == playing)
        {
            slots[active].SetSpeed(speed);
            return;
        }
        var clip = kind.Find(name);
        if (clip == null)
            return;
        playing = name;
        int slot = active < 0 ? 0 : 1 - active;
        if (slots[slot].IsValid())
        {
            graph.Disconnect(bodyMixer, slot);
            slots[slot].Destroy();
        }
        slots[slot] = AnimationClipPlayable.Create(graph, clip);
        slots[slot].SetSpeed(speed);
        graph.Connect(slots[slot], 0, bodyMixer, slot);
        previous = active;
        active = slot;
        blend = previous < 0 ? 1 : 0;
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
        Vector3 eye = rig.centerEyeAnchor.position;
        Vector3 user = new Vector3(eye.x, transform.position.y, eye.z);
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
        if (inWay)
        {
            // Sideways off the line, to the side it is already on.
            Vector3 line = panel.transform.position - eye;
            Vector3 side = Vector3.Cross(Vector3.up, new Vector3(line.x, 0, line.z)).normalized;
            if (Vector3.Dot(transform.position - user, side) < 0)
                side = -side;
            Go(transform.position + side * 0.8f, kind.walkSpeed * 1.5f);
            return true;
        }
        if (toUser < Feet + 0.1f)
        {
            Vector3 away = transform.position - user;
            away.y = 0;
            Go(transform.position + (away.sqrMagnitude > 1e-4f ? away.normalized : transform.forward) * 0.7f, kind.walkSpeed);
            return true;
        }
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
        Vector3 forward = rig.centerEyeAnchor.forward;
        forward.y = 0;
        forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        float side = Vector3.Dot(transform.position - user, right) >= 0 ? 1 : -1;
        Vector3 besideUser = user + right * side * Beside - forward * Behind;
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
                {
                    Face(user);
                    pose = mind.Current == B.Sleep ? "sleep" : mind.Current == B.Watch || mind.Energy > 0.45f ? "sit" : "lie";
                }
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
                Vector3 greet = user + (forward * 0.7f + right * side * 0.5f);
                Settle(greet, side, user, kind.trotSpeed);
                lookAt = eye;
                wag = true;
                Ears("ears_perk");
                if (settled)
                    Face(user);
                if (settled && FaceDone(user))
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
                    Go(Wander(user), kind.walkSpeed);
                    wandering = true;
                }
                else if (!Moving && exploreUntil == 0)
                    exploreUntil = Time.time + 7;
                if (exploreUntil > 0 && Time.time < exploreUntil)
                {
                    Vector3 c = area.transform.position;
                    Face(transform.position + (transform.position - new Vector3(c.x, transform.position.y, c.z)));
                    pose = "sit";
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
                        Go(user + around * 1.0f, kind.trotSpeed);
                    }
                    else if (pose == null)
                    {
                        Face(user);
                        if (FaceDone(user))
                            pose = "play_bow";
                    }
                }
                break;
        }
        tailWeight = Mathf.MoveTowards(tailWeight, wag ? 1 : 0, Time.deltaTime * 2);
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
                Go(spot, speed);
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

    void Go(Vector3 to, float speed)
    {
        if (!NavMesh.SamplePosition(to, out var hit, 1f, NavMesh.AllAreas))
            return;
        agent.speed = speed;
        agent.SetDestination(hit.position);
        pose = null;
        settled = false;
    }

    void Face(Vector3 target)
    {
        Vector3 d = target - transform.position;
        d.y = 0;
        if (d.sqrMagnitude < 1e-4f)
            return;
        transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(d), 150 * Time.deltaTime);
    }

    bool FaceDone(Vector3 target)
    {
        Vector3 d = target - transform.position;
        d.y = 0;
        return d.sqrMagnitude < 1e-4f || Vector3.Angle(transform.forward, d) < 10;
    }

    // The body's clip from what it does: walking or trotting at its speed, else its pose, else standing.
    void Move()
    {
        agent.updateRotation = Moving;
        float v = new Vector3(agent.velocity.x, 0, agent.velocity.z).magnitude;
        string was = playing;
        if (v > 0.03f)
        {
            bool trot = v > (kind.walkSpeed + kind.trotSpeed) / 2;
            Play(trot ? "trot" : "walk", v / (trot ? kind.trotSpeed : kind.walkSpeed));
            pose = null;
        }
        else if (pose != null)
            Play(pose);
        else
            Play("idle");
        posedFor = playing == was ? posedFor + Time.deltaTime : 0;
    }

    void Fade()
    {
        if (active >= 0 && blend < 1)
            blend = Mathf.Min(1, blend + Time.deltaTime / fade);
        if (active >= 0)
        {
            bodyMixer.SetInputWeight(active, blend);
            if (previous >= 0)
                bodyMixer.SetInputWeight(previous, 1 - blend);
        }
        layers.SetInputWeight(1, tailWeight);
        earsWeight = Mathf.MoveTowards(earsWeight, earsPlaying != null ? 1 : 0, Time.deltaTime * 3);
        layers.SetInputWeight(2, ears.IsValid() ? earsWeight : 0);
    }

    // Look-at (spec, Animation): head and neck turned toward the target on top of the clip, clamped, eased.
    void LateUpdate()
    {
        if (!enabled || neck == null || head == null)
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
