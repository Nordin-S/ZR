using UnityEngine;

/// The ball for the fetch game (P9): a hologram the size of a tennis ball (zr/Ball) the user throws and the fox
/// fetches (ZrPet, Fetch), and bats about or brings over to play (Play). ZrPet makes one in its environment.
///
/// Its physics are its own few lines, with PhysX only to find what it meets: the shapes the eye sees, as colliders on
/// SolidLayer that ZrPetImport puts in the environment (the Hub's deck, the core's well and rings, the orb, the
/// pillars, the roof, the force field, which ripples where it is hit). An environment without them (the Void) is a
/// floor at the walk area's height, and the ball rolled off the pet's deck comes back by the user. It falls, bounces,
/// skids at each bounce and rolls to a stop, its grid turning as it rolls. Ahead runs the same steps forward, for
/// where the fox runs to. Where the fox can't get it (ZrPet), it dissolves and rebuilds on the deck (Rez).
///
/// Either hand holds it (ZrInput.Grabbing: a controller's grip, a tracked hand closed round it or pinching) once it
/// closes within reach of the ball, or of it in the fox's mouth; letting go throws it with the hand's velocity over
/// its last tenth of a second. A tracked hand that leaves the cameras' view keeps it until it is seen open again, so
/// a wind-up behind the head still throws. Aimed at with the right ray it glows, pulsing faster as the ray nears it, and snaps the
/// pointer's dot onto it; then the grip, a fist or a pinch calls it into the right hand from afar.
[DefaultExecutionOrder(100)]  // after ZrPet's LateUpdate, which poses the head the ball sits in
public class ZrBall : MonoBehaviour
{
    public const float Radius = 0.033f;
    // Restitution at the floor and the walls; horizontal speed kept at a bounce; under Settles m/s down it stops
    // bouncing and rolls, slowing by Rolling m/s each second.
    const float Gravity = 9.81f, Bounce = 0.62f, Skid = 0.85f, Settles = 0.35f, Rolling = 0.9f;
    /// The layer of the environment's colliders for it; the force field's is named FieldSolid.
    public const int SolidLayer = 30;
    public const string FieldSolid = "Field solid";
    const int Mask = 1 << SolidLayer;
    // Kept this far off what it touches, so a cast never starts inside it.
    const float Skin = 0.002f;
    // A hand closing within Reach of its surface holds it, if it closed no more than CatchFor ago (a fist swept
    // through it doesn't). Let go faster than ThrowSpeed, it was thrown: a controller's velocity over Track seconds,
    // times ThrowBoost (its speed peaks at the release, the fit is its average), at most MostSpeed. A tracked hand
    // lets go only once its fingers have opened, late in the swing and slowing, and the cameras blur a fast one: its
    // fastest Span-second stretch over the last Peak seconds instead, times HandBoost. First guesses, each logged.
    const float Reach = 0.12f, CatchFor = 0.3f, ThrowSpeed = 1.2f, Track = 0.1f, ThrowBoost = 1.3f, MostSpeed = 12;
    const float Peak = 0.2f, Span = 0.06f, HandBoost = 1.2f;
    // Holding hand out of the cameras' view (the user's ask, 2026-11-17: it dropped the ball mid wind-up): the ball
    // stays where the hand was last seen, in tracking space, until the hand is back. Only if it stays away HandGone
    // seconds (put down out of view) does the ball fall. A hand seen again often comes back already opening, the swing
    // done out of view: let go within SeenFor of its coming back, the ball stays in it that long, so the throw has the
    // follow-through to be measured by (at once, it had one sample and fell straight down, 2026-11-17).
    // Such a late throw is measured on a hand past its release, slowing and dropping: its speed times LateBoost, aimed
    // at least LateUp above level. First guesses from one throw (2026-11-17: peak 2.9 m/s, 53 deg down, against
    // 10.7 m/s for a throw let go in view), each logged. It goes where the user looks: the follow-through's own way
    // crosses the body and missed (the user, 2026-11-17); the log has how far off it and the swing would have been.
    const float HandGone = 5, SeenFor = 0.1f, LateBoost = 2.5f, LateUp = 25;
    // Aiming at it (the user's design, 2026-11-11: at a distance with hands it was hard to tell whether a grab would
    // take it). Dim at rest, no glow; the right ray passing within GlowFrom of it, it glows and pulses, slowly at
    // PulseSlow times a second there, faster toward PulseFast and brighter the nearer the ray; within SnapNear (never
    // under SnapDegrees, which far off is wider), the pointer's dot snaps onto it and it glows full and still, until
    // the ray is SnapKeep times that off. Snapped (or within SnapGrace of it, a fist moving the hand), the grip, a
    // fist or a pinch calls it into the right hand, in SummonFor, from up to SummonFar away.
    const float GlowFrom = 1, PulseSlow = 0.6f, PulseFast = 4, SnapNear = 0.1f, SnapDegrees = 3, SnapKeep = 1.5f;
    const float SnapGrace = 0.3f, SummonFar = 10, SummonFor = 0.25f;
    // The aiming ray (zr/AimRay; the user's ask, 2026-11-17: the glow alone still made it hard to aim): from the right
    // ray's start toward the ball once the ray points within RayDegrees of it, fuller the nearer, full when snapped;
    // it reaches as far as the ball, ending just short of it when snapped. In and out over about RayFor seconds.
    const float RayDegrees = 20, RayFor = 0.2f;
    // Its brightness at rest, against held, flying or aimed at (1).
    const float RestStrength = 0.6f;
    // Into the fox's mouth over TakeFor; off the deck in the Void by Lost, it comes back by the user (in the Hub, out
    // past its walls or through its floor somehow, by Gone). Dissolving over DerezFor, rebuilding over RezFor.
    const float TakeFor = 0.15f, Lost = 1, Gone = 15, DerezFor = 0.45f, RezFor = 0.6f;

    // Called to iris's hand (avatar spec, Play): it rises to it over IrisCallFor, lifted out of a fox's mouth or off the
    // deck, from up to IrisCallFar away.
    const float IrisCallFor = 0.8f;
    public const float IrisCallFar = 12;

    public enum Holder { None, Left, Right, Pet, Summoned, Rezzing, Iris }

    public Holder Held { get; private set; }
    /// Throws so far: ZrPet sees a new one as a game of fetch, the user's or iris's.
    public int Throws { get; private set; }
    /// The last throw was iris's: the fox brings it back to her.
    public bool ByIris { get; private set; }
    public Vector3 Position => transform.position;
    public float Speed => velocity.magnitude;
    public bool Free => Held == Holder.None;
    public bool InHand => Held == Holder.Left || Held == Holder.Right || Held == Holder.Summoned;
    /// Someone has it to throw: the user, or iris.
    public bool Taken => InHand || Held == Holder.Iris;
    /// Lying or rolling on something, nobody holding it.
    public bool Grounded => Free && grounded;

    /// The right hand holds it or is about to (near it, or the ray on it): panels behind get no grip or pointer.
    public static bool TakesRight => instance != null && instance.takesRight;

    static ZrBall instance;
    ZrWalkArea area;
    OVRCameraRig rig;
    Vector3 velocity, spin;
    Transform mouth;
    System.Func<Vector3> irisHand;
    Vector3 mouthLocal, takenFrom, summonFrom;
    float takenAt, summonAt;
    readonly bool[] closed = new bool[2];
    readonly float[] closedAt = { -9, -9 };
    readonly Vector3[] lastAt = new Vector3[2];
    // When each holding hand went out of view (-1: in view), and where it was in tracking space.
    readonly float[] lostAt = { -1, -1 }, backAt = { -1, -1 };
    // Each hand let go before it had been in view SeenFor: a late throw.
    readonly bool[] late = new bool[2];
    readonly Vector3[] lostWhere = new Vector3[2];
    const int PathLength = 32;
    readonly Vector3[] path = new Vector3[PathLength];
    readonly float[] pathAt = new float[PathLength];
    int pathCount;
    bool gripWas, takesRight, rightNear, snapped;
    MeshRenderer ray;
    Material rayMat;
    Vector3 rayStart, rayEnd;
    float rayWant, rayShown, rayHot;
    static readonly int RayStartId = Shader.PropertyToID("_Start"), RayEndId = Shader.PropertyToID("_End"),
        RayStrengthId = Shader.PropertyToID("_Strength"), RayHotId = Shader.PropertyToID("_Hot");
    float aimed, snappedAt = -9, pulse;
    Transform sphere, spot, halo;
    Material ballMat, spotMat, haloMat;
    float glow;
    AudioSource sound;
    AudioClip bounce, derez, rez;
    bool solids, grounded;
    SphereCollider probe;
    readonly Collider[] touching = new Collider[8];
    Vector3 rezTo, fieldHit;
    float rezAt, fieldHitAt = -99;
    static readonly int RezId = Shader.PropertyToID("_Rez"), FieldHitId = Shader.PropertyToID("_ZrFieldHit");

    /// The ball, made at `at` in `scene` (the pet's environment, so it goes when that does).
    public static ZrBall Make(ZrWalkArea area, OVRCameraRig rig, UnityEngine.SceneManagement.Scene scene, Vector3 at)
    {
        var shader = Resources.Load<Shader>("Ball/ZrBall");
        if (shader == null)
        {
            Debug.LogWarning("zr: ball off: no shader");
            return null;
        }
        var go = new GameObject("Ball");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
        var b = go.AddComponent<ZrBall>();
        b.area = area;
        b.rig = rig;
        go.transform.position = new Vector3(at.x, area.Floor + Radius, at.z);
        b.sphere = b.Part(PrimitiveType.Sphere, go.transform, shader, 0, out b.ballMat);
        b.sphere.localScale = Vector3.one * Radius * 2;
        b.halo = b.Part(PrimitiveType.Quad, go.transform, shader, 2, out b.haloMat);
        b.halo.localScale = Vector3.one * 0.2f;
        b.haloMat.SetFloat("_Size", 0.2f);
        // On the floor under it, not under the ball's transform: it stays down while the ball flies.
        b.spot = b.Part(PrimitiveType.Quad, null, shader, 1, out b.spotMat);
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(b.spot.gameObject, scene);
        b.spot.rotation = Quaternion.Euler(90, 0, 0);
        b.MakeRay(scene);
        b.sound = go.AddComponent<AudioSource>();
        b.sound.playOnAwake = false;
        b.sound.spatialBlend = 1;
        b.sound.rolloffMode = AudioRolloffMode.Linear;
        b.sound.minDistance = 0.5f;
        b.sound.maxDistance = 8;
        b.sound.dopplerLevel = 0;
        b.bounce = BounceClip();
        b.derez = Sweep("zr ball derez", 1100, 260, 0.45f);
        b.rez = Sweep("zr ball rez", 300, 1200, 0.6f);
        // The shapes it meets, if the environment has them; and itself as one, to be pushed out of them.
        foreach (var c in FindObjectsByType<Collider>(FindObjectsSortMode.None))
            b.solids |= c.gameObject.layer == SolidLayer && c.gameObject.scene == scene;
        var probe = new GameObject("Ball probe");
        probe.transform.SetParent(go.transform, false);
        probe.layer = SolidLayer + 1;
        b.probe = probe.AddComponent<SphereCollider>();
        b.probe.radius = Radius;
        Debug.Log($"zr: ball made, {(b.solids ? "meeting the environment's shapes" : "on a flat floor")}");
        instance = b;
        return b;
    }

    // One quad that zr/AimRay lays out between two points, in `scene` like the spot. Without its shader, no ray.
    void MakeRay(UnityEngine.SceneManagement.Scene scene)
    {
        var shader = Resources.Load<Shader>("Ball/ZrAimRay");
        if (shader == null)
        {
            Debug.LogWarning("zr: ball's aiming ray off: no shader");
            return;
        }
        var mesh = new Mesh { name = "zr aim ray" };
        mesh.vertices = new Vector3[4];
        mesh.uv = new[] { new Vector2(0, -1), new Vector2(0, 1), new Vector2(1, -1), new Vector2(1, 1) };
        mesh.triangles = new[] { 0, 1, 2, 2, 1, 3 };
        // Where it is drawn comes from the shader, so the mesh's own place means nothing: never culled.
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 10000);
        var go = new GameObject("Ball aim ray");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        ray = go.AddComponent<MeshRenderer>();
        rayMat = new Material(shader);
        rayMat.SetColor("_Color", ballMat.GetColor("_Color"));
        ray.sharedMaterial = rayMat;
        ray.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ray.receiveShadows = false;
        ray.enabled = false;
    }

    Transform Part(PrimitiveType type, Transform parent, Shader shader, int mode, out Material material)
    {
        var go = GameObject.CreatePrimitive(type);
        Destroy(go.GetComponent<Collider>());
        go.name = "Ball " + (mode == 0 ? "sphere" : mode == 1 ? "spot" : "halo");
        material = new Material(shader);
        material.SetFloat("_Mode", mode);
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        if (parent != null)
            go.transform.SetParent(parent, false);
        return go.transform;
    }

    /// The fox takes it in its mouth: `local` in `head`'s space.
    public void Take(Transform head, Vector3 local)
    {
        Held = Holder.Pet;
        mouth = head;
        mouthLocal = local;
        takenFrom = transform.position;
        takenAt = Time.time;
        velocity = spin = Vector3.zero;
    }

    /// iris calls it to her hand: `hand` says where her palm is each frame. From the deck, the air or a fox's mouth.
    public void CallToIris(System.Func<Vector3> hand)
    {
        if (!Free && Held != Holder.Pet)
            return;
        Debug.Log($"zr: ball called by iris from {Vector3.Distance(transform.position, hand()):F1} m{(Held == Holder.Pet ? ", out of the fox's mouth" : "")}");
        Held = Holder.Iris;
        irisHand = hand;
        mouth = null;
        takenFrom = transform.position;
        takenAt = Time.time;
        velocity = spin = Vector3.zero;
    }

    /// iris lets it fly with `v` from her hand: thrown, for the fox to fetch back to her (her light flick).
    public void Launch(Vector3 v)
    {
        if (Held != Holder.Iris)
            return;
        Held = Holder.None;
        velocity = v;
        Throws++;
        ByIris = true;
        Debug.Log($"zr: ball thrown by iris {v.magnitude:F1} m/s, lands {area.Distance(Ahead(4)):F1} m from the centre");
    }

    /// iris lets it go without a throw (the game over, or she goes back in).
    public void Release()
    {
        if (Held != Holder.Iris)
            return;
        Held = Holder.None;
        velocity = Vector3.down * 0.5f;
    }

    /// The fox lets go of it.
    public void Drop(Vector3 v)
    {
        if (Held != Holder.Pet)
            return;
        Held = Holder.None;
        velocity = v;
    }

    /// The fox bats it.
    public void Nudge(Vector3 v)
    {
        if (Free)
            velocity = v;
    }

    /// Where it will be `seconds` from now as it flies or rolls on by itself (where it is, if held). Coarser steps
    /// than its own, each a few casts, called a few times a second.
    public Vector3 Ahead(float seconds)
    {
        Vector3 p = transform.position, v = velocity;
        if (!Free)
            return p;
        const float dt = 1f / 15;
        for (float t = 0; t < Mathf.Min(seconds, 3) && v != Vector3.zero; t += dt)
            Step(ref p, ref v, dt, false, out _);
        return p;
    }

    /// Where it would come to rest (or be after `seconds`) thrown from `from` with `v`: iris's aim (her flick).
    public Vector3 RestsAt(Vector3 from, Vector3 v, float seconds = 4)
    {
        Vector3 p = from;
        const float dt = 1f / 15;
        for (float t = 0; t < seconds && v != Vector3.zero; t += dt)
            Step(ref p, ref v, dt, false, out _);
        return p;
    }

    /// Dissolves where it lies and rebuilds at `at` on the floor: where ZrPet can't get it.
    public void Rez(Vector3 at)
    {
        if (!Free)
            return;
        Held = Holder.Rezzing;
        rezTo = at + Vector3.up * (Radius + Skin);
        rezAt = Time.time;
        velocity = Vector3.zero;
        sound.pitch = 1;
        sound.PlayOneShot(derez, 0.5f * ZrSoundLevels.Of(ZrSoundLevels.Kind.Companions));
        Debug.Log($"zr: ball out of the fox's reach, {area.Distance(transform.position):F2} m from the centre, " +
                  $"{transform.position.y - area.Floor:F2} m up: back on the deck {Vector3.Distance(transform.position, rezTo):F1} m off");
    }

    // Aimed at, before the pointer's dot is placed (ZrPointer's LateUpdate), and called by it.
    void Update()
    {
        if (area == null)
            return;
        Aim();
        Summon();
    }

    void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (dt <= 0 || area == null)
            return;
        Vector3 was = transform.position;
        Hands();
        switch (Held)
        {
            case Holder.None:
            {
                Vector3 p = was;
                float impact = Step(ref p, ref velocity, dt, true, out bool field);
                transform.position = p;
                if (impact > 0.3f)
                {
                    // The force field rings higher than the floor.
                    sound.pitch = Random.Range(0.92f, 1.08f) * (field ? 1.7f : 1);
                    sound.PlayOneShot(bounce, Mathf.Clamp01(impact / 4) * 0.7f * ZrSoundLevels.Of(ZrSoundLevels.Kind.Companions));
                }
                Vector3 flat = new Vector3(velocity.x, 0, velocity.z);
                if (grounded)
                    spin = Vector3.Cross(Vector3.up, flat) / Radius;
                if (solids ? area.Distance(p) > Gone || p.y < area.Floor - 3
                           : area.Distance(p) > area.radius + Lost || p.y < area.Floor - 2)
                    Return();
                break;
            }
            case Holder.Rezzing:
            {
                float t = Time.time - rezAt;
                if (t >= DerezFor && transform.position != rezTo)
                {
                    transform.position = rezTo;
                    sound.PlayOneShot(rez, 0.5f * ZrSoundLevels.Of(ZrSoundLevels.Kind.Companions));
                }
                if (t >= DerezFor + RezFor)
                {
                    Held = Holder.None;
                    grounded = true;
                }
                break;
            }
            case Holder.Pet:
                if (mouth == null)
                {
                    Held = Holder.None;
                    break;
                }
                transform.position = Vector3.Lerp(takenFrom, mouth.TransformPoint(mouthLocal),
                    Mathf.SmoothStep(0, 1, (Time.time - takenAt) / TakeFor));
                break;
            case Holder.Iris:
                transform.position = Vector3.Lerp(takenFrom, irisHand(),
                    Mathf.SmoothStep(0, 1, (Time.time - takenAt) / IrisCallFor));
                break;
            case Holder.Summoned:
            {
                float t = (Time.time - summonAt) / SummonFor;
                bool grab = ZrInput.Grabbing(false, true, Radius, out var at, out var how, out _);
                if (t < 1)
                {
                    // Out of the hand's way when there is none.
                    if (at == default)
                        at = summonFrom;
                    transform.position = Vector3.Lerp(summonFrom, at, Mathf.SmoothStep(0, 1, t));
                    break;
                }
                if (grab)
                {
                    Hold(Holder.Right, at, how, "called into the hand");
                    break;
                }
                Held = Holder.None;
                velocity = Vector3.zero;
                Debug.Log($"zr: ball called, the hand open ({how})");
                break;
            }
        }
        if (Held != Holder.None)
            spin = Vector3.Lerp(spin, Vector3.zero, dt * 4);
        if (spin != Vector3.zero)
            sphere.rotation = Quaternion.AngleAxis(spin.magnitude * dt * Mathf.Rad2Deg, spin.normalized) * sphere.rotation;
        Show(dt);
        takesRight = Held == Holder.Right || Held == Holder.Summoned || rightNear || snapped;
    }

    // Each hand: holding it, following the hand and keeping its path, and letting go; or closing on it.
    void Hands()
    {
        for (int i = 0; i < 2; i++)
        {
            bool left = i == 0;
            var me = left ? Holder.Left : Holder.Right;
            bool held = Held == me;
            bool grab = ZrInput.Grabbing(left, held, Radius, out var at, out var how, out bool controller);
            if (grab && !closed[i])
                closedAt[i] = Time.time;
            closed[i] = grab;
            bool hand = at != default;
            if (!left)
                rightNear = hand && Vector3.Distance(at, transform.position) < Reach + Radius + 0.05f;
            if (held)
            {
                if (hand)
                {
                    if (lostAt[i] >= 0)
                    {
                        // From the last place seen to here is no motion of the hand's: the throw is measured from
                        // what follows.
                        Debug.Log($"zr: ball's hand back in view after {Time.time - lostAt[i]:F2} s ({how})");
                        lostAt[i] = -1;
                        backAt[i] = Time.time;
                        pathCount = 0;
                    }
                    transform.position = at;
                    Record(at);
                    float seen = Time.time - backAt[i];
                    if (grab)
                        late[i] = false;
                    else if (backAt[i] >= 0 && seen < SeenFor)
                        late[i] = true;
                    else
                    {
                        // The swing: from where the hand was last seen to where it came back.
                        Vector3? swing = late[i] && pathCount > 0
                            ? path[pathCount - 1] - rig.trackingSpace.TransformPoint(lostWhere[i]) : null;
                        LetGo(backAt[i] < 0 || seen > 1 ? how : $"{how}, in view again {seen:F2} s", controller, swing);
                        late[i] = false;
                    }
                }
                else if (lostAt[i] < 0)
                {
                    lostAt[i] = Time.time;
                    lostWhere[i] = rig.trackingSpace.InverseTransformPoint(transform.position);
                    Debug.Log($"zr: ball's hand out of view, still held ({(left ? "left" : "right")})");
                }
                else if (Time.time - lostAt[i] > HandGone)
                {
                    lostAt[i] = -1;
                    pathCount = 0;
                    LetGo($"hand out of view {HandGone:F0} s", false, null);
                }
                else
                    transform.position = rig.trackingSpace.TransformPoint(lostWhere[i]);
                lastAt[i] = at;
                continue;
            }
            lostAt[i] = backAt[i] = -1;
            late[i] = false;
            // Swept from where the hand was, so a quick snatch doesn't pass it between two frames.
            if (grab && Time.time - closedAt[i] <= CatchFor && (Free || Held == Holder.Pet || Held == Holder.Iris) &&
                Near(lastAt[i] == default ? at : lastAt[i], at, transform.position) < Reach + Radius)
                Hold(me, at, how, Held == Holder.Pet ? "taken from the fox" : Held == Holder.Iris ? "taken from iris"
                    : Grounded ? "picked up" : $"caught at {Speed:F1} m/s");
            lastAt[i] = at;
        }
    }

    void Hold(Holder hand, Vector3 at, string how, string what)
    {
        Held = hand;
        mouth = null;
        velocity = Vector3.zero;
        pathCount = 0;
        transform.position = at;
        Record(at);
        Debug.Log($"zr: ball {what} ({(hand == Holder.Left ? "left" : "right")}, {how})");
    }

    /// `swing` is given for a late throw (SeenFor): where the hand went while out of view.
    void LetGo(string how, bool controller, Vector3? swing)
    {
        Vector3 last = HandVelocity(Track, 0), peak = last;
        for (float ago = 0; ago <= Peak - Span; ago += 0.02f)
        {
            Vector3 v1 = HandVelocity(Span, ago);
            if (v1.sqrMagnitude > peak.sqrMagnitude)
                peak = v1;
        }
        Vector3 v = Vector3.ClampMagnitude(controller ? last * ThrowBoost : peak * HandBoost, MostSpeed);
        how += $", last {Track:F1} s {last.magnitude:F1} m/s, peak {peak.magnitude:F1}";
        if (swing is Vector3 moved)
        {
            Vector3 look = Vector3.ProjectOnPlane(rig.centerEyeAnchor.forward, Vector3.up);
            if (look.sqrMagnitude < 1e-4f)
                look = Vector3.ProjectOnPlane(rig.trackingSpace.forward, Vector3.up);
            Vector3 through = Vector3.ProjectOnPlane(peak, Vector3.up), across = Vector3.ProjectOnPlane(moved, Vector3.up);
            float measured = Mathf.Atan2(peak.y, through.magnitude) * Mathf.Rad2Deg;
            float lift = Mathf.Max(measured, LateUp) * Mathf.Deg2Rad;
            v = Mathf.Min(peak.magnitude * LateBoost, MostSpeed) * (look.normalized * Mathf.Cos(lift) + Vector3.up * Mathf.Sin(lift));
            // Off the look, + to the right: where the follow-through and the swing would have sent it.
            how += $", late: measured {measured:F0} deg up, follow-through {Vector3.SignedAngle(look, through, Vector3.up):F0} deg off the look, " +
                   $"swing {Vector3.SignedAngle(look, across, Vector3.up):F0} ({across.magnitude:F2} m)";
        }
        Held = Holder.None;
        velocity = v;
        float s = v.magnitude;
        float up = Mathf.Atan2(v.y, new Vector2(v.x, v.z).magnitude) * Mathf.Rad2Deg;
        if (s >= ThrowSpeed)
        {
            Throws++;
            ByIris = false;
            Debug.Log($"zr: ball thrown {s:F1} m/s, {up:F0} deg up, lands {area.Distance(Ahead(4)):F1} m from the centre ({how})");
        }
        else
            Debug.Log($"zr: ball let go {s:F2} m/s ({how})");
    }

    void Record(Vector3 at)
    {
        System.Array.Copy(path, 0, path, 1, PathLength - 1);
        System.Array.Copy(pathAt, 0, pathAt, 1, PathLength - 1);
        path[0] = at;
        pathAt[0] = Time.time;
        pathCount = Mathf.Min(pathCount + 1, PathLength);
    }

    // The hand's velocity, a least-squares line through its path over `span` seconds ending `ago` seconds back.
    Vector3 HandVelocity(float span, float ago)
    {
        int from = 0, n = 0;
        float mt = 0, end = Time.time - ago;
        Vector3 mp = Vector3.zero;
        while (from < pathCount && pathAt[from] > end + 1e-4f)
            from++;
        for (int i = from; i < pathCount && end - pathAt[i] <= span; i++, n++)
        {
            mt += pathAt[i];
            mp += path[i];
        }
        if (n < 2)
            return Vector3.zero;
        mt /= n;
        mp /= n;
        float tt = 0;
        Vector3 tp = Vector3.zero;
        for (int i = from; i < from + n; i++)
        {
            float d = pathAt[i] - mt;
            tt += d * d;
            tp += d * (path[i] - mp);
        }
        return tt > 1e-8f ? tp / tt : Vector3.zero;
    }

    // How near the right ray passes it (aimed, 0-1, from GlowFrom in to the snap), and snapped: the dot on it.
    void Aim()
    {
        aimed = 0;
        rayWant = 0;
        bool was = snapped;
        snapped = false;
        if (Free && ZrInput.HasRay && !ZrHandMenu.TakesRight && !ZrKeyboard.TakesRight)
        {
            var ray = ZrInput.Ray;
            Vector3 to = transform.position - ray.origin;
            float along = Vector3.Dot(to, ray.direction);
            if (along > Reach && along < SummonFar)
            {
                float miss = (to - ray.direction * along).magnitude;
                float snap = Mathf.Max(SnapNear, along * Mathf.Tan(SnapDegrees * Mathf.Deg2Rad));
                snapped = miss <= (was ? snap * SnapKeep : snap);
                aimed = snapped ? 1 : Mathf.Clamp01(1 - (miss - snap) / Mathf.Max(GlowFrom - snap, 0.01f));
                rayWant = snapped ? 1 : Mathf.Max(aimed, Mathf.SmoothStep(0, 1, 1 - Vector3.Angle(ray.direction, to) / RayDegrees));
                rayStart = ray.origin;
                rayEnd = snapped ? transform.position - to.normalized * Radius * 2 : ray.origin + ray.direction * along;
                if (snapped)
                {
                    snappedAt = Time.time;
                    // On its near side, facing the ray, nearer than any panel behind it.
                    ZrPointer.Show(transform.position - to.normalized * Radius, Quaternion.LookRotation(to), along - Radius);
                }
            }
        }
        if (snapped != was)
            Debug.Log(snapped ? $"zr: ball aimed at, {Vector3.Distance(transform.position, ZrInput.Ray.origin):F1} m off" : "zr: ball aim off");
    }

    // Snapped, or a moment ago, and the grip, a fist or a pinch: into the right hand.
    void Summon()
    {
        bool grip = ZrInput.Grip;
        bool pressed = (grip && !gripWas) || ZrInput.Pressed;
        gripWas = grip;
        if (!pressed || !Free || Time.time - snappedAt > SnapGrace || ZrHandMenu.TakesRight || ZrKeyboard.TakesRight)
            return;
        Held = Holder.Summoned;
        summonFrom = transform.position;
        summonAt = Time.time;
        velocity = Vector3.zero;
        snapped = false;
        Debug.Log($"zr: ball called from {Vector3.Distance(transform.position, ZrInput.Ray.origin):F1} m ({(grip ? "grip" : "pinch")})");
    }

    // Distance from p to the segment a-b.
    static float Near(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a;
        float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude) : 0;
        return Vector3.Distance(p, a + ab * t);
    }

    // One step of its flight or roll: the speed it hit something at, or 0, and whether that was the force field. `real`
    // for its own step (it lights the field and keeps whether it is on something), not Ahead's.
    float Step(ref Vector3 p, ref Vector3 v, float dt, bool real, out bool field)
    {
        field = false;
        if (!solids)
            return StepFlat(ref p, ref v, dt, real);
        float impact = 0;
        // Out of anything it got into (put down inside the deck by a hand, or a rez).
        int n = Physics.OverlapSphereNonAlloc(p, Radius, touching, Mask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (Physics.ComputePenetration(probe, p, Quaternion.identity, touching[i], touching[i].transform.position,
                    touching[i].transform.rotation, out Vector3 outward, out float depth))
                p += outward * (depth + Skin);
        // On something it isn't falling onto or leaving: rolling on it, gravity only along it.
        bool on = Physics.SphereCast(p + Vector3.up * Skin, Radius, Vector3.down, out var under, Skin * 3, Mask,
            QueryTriggerInteraction.Ignore) && under.normal.y > 0.5f;
        float vn = on ? Vector3.Dot(v, under.normal) : 0;
        on &= Mathf.Abs(vn) <= Settles;
        if (on)
        {
            v -= under.normal * vn;
            v += Vector3.ProjectOnPlane(Vector3.down * Gravity, under.normal) * dt;
            float s = Mathf.Max(0, v.magnitude - Rolling * dt);
            v = s > 1e-3f ? v.normalized * s : Vector3.zero;
        }
        else
            v.y -= Gravity * dt;
        if (real)
            grounded = on;
        // Along the way, bouncing off what it meets: up to three times in a step.
        float left = dt;
        for (int i = 0; i < 3 && left > 0; i++)
        {
            float speed = v.magnitude, d = speed * left;
            if (d < 1e-5f)
                break;
            Vector3 dir = v / speed;
            if (!Physics.SphereCast(p, Radius, dir, out var hit, d + Skin, Mask, QueryTriggerInteraction.Ignore))
            {
                p += v * left;
                break;
            }
            float travel = Mathf.Max(0, hit.distance - Skin);
            p += dir * travel;
            left -= travel / speed;
            float into = Vector3.Dot(v, hit.normal);
            if (into >= 0)
                continue;
            Vector3 normal = hit.normal * into, along = v - normal;
            if (-into > Settles)
            {
                impact = Mathf.Max(impact, -into);
                v = along * Skid - normal * Bounce;
                if (hit.collider.name == FieldSolid)
                {
                    field = true;
                    if (real)
                    {
                        fieldHit = hit.point;
                        fieldHitAt = Time.time;
                    }
                }
            }
            else
                v = along;
        }
        return impact;
    }

    // The Void's: a floor at the walk area's height and nothing else.
    float StepFlat(ref Vector3 p, ref Vector3 v, float dt, bool real)
    {
        float floor = area.Floor + Radius, impact = 0;
        if (p.y <= floor + 0.001f && v.y == 0)
        {
            Vector3 flat = new Vector3(v.x, 0, v.z);
            float s = Mathf.Max(0, flat.magnitude - Rolling * dt);
            v = s > 0 ? flat.normalized * s : Vector3.zero;
        }
        else
            v.y -= Gravity * dt;
        p += v * dt;
        if (p.y < floor)
        {
            p.y = floor;
            if (-v.y > Settles)
            {
                impact = -v.y;
                v = new Vector3(v.x * Skid, -v.y * Bounce, v.z * Skid);
            }
            else
                v.y = 0;
        }
        if (real)
            grounded = p.y <= floor + 0.001f && v.y == 0;
        return impact;
    }

    // Off the deck where nothing can get it: dropped back in front of the user.
    void Return()
    {
        Transform eye = rig.centerEyeAnchor;
        Vector3 f = Vector3.ProjectOnPlane(eye.forward, Vector3.up);
        f = f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward;
        Vector3 at = eye.position + f * 0.6f;
        transform.position = new Vector3(at.x, area.Floor + 1, at.z);
        velocity = Vector3.zero;
        Debug.Log("zr: ball lost off the deck, back by the user");
    }

    void Show(float dt)
    {
        // Dissolving from the top down, then rebuilt from the bottom up.
        float t = Time.time - rezAt, built = Held != Holder.Rezzing ? 1 : t < DerezFor ? 1 - t / DerezFor : (t - DerezFor) / RezFor;
        ballMat.SetFloat(RezId, built);
        haloMat.SetFloat(RezId, built);
        spotMat.SetFloat(RezId, built);
        float age = Time.time - fieldHitAt;
        if (age < 3)
            Shader.SetGlobalVector(FieldHitId, new Vector4(fieldHit.x, fieldHit.y, fieldHit.z, age));
        bool lively = Taken || Held == Holder.Pet || (Free && !Grounded && Speed > 1.5f);
        glow = Mathf.MoveTowards(glow, lively ? 1 : 0, dt * 3);
        // Aimed at: pulsing, faster and fuller the nearer the ray; snapped, full and still.
        pulse += dt * 2 * Mathf.PI * Mathf.Lerp(PulseSlow, PulseFast, aimed);
        float aim = snapped ? 1 : aimed * (0.55f + 0.45f * Mathf.Sin(pulse));
        float g = Mathf.Max(glow, aim);
        ballMat.SetFloat("_Glow", g);
        ballMat.SetFloat("_Strength", Mathf.Lerp(RestStrength, 1, g));
        haloMat.SetFloat("_Glow", g);
        // Its rebuilding flares the glow even at rest.
        haloMat.SetFloat("_Strength", Held == Holder.Rezzing ? 1 : g);
        Vector3 p = transform.position;
        float h = Mathf.Max(0, p.y - area.Floor - Radius);
        spot.position = new Vector3(p.x, area.Floor + 0.003f, p.z);
        spot.localScale = Vector3.one * (0.14f + h * 0.12f);
        spotMat.SetFloat("_Strength", 0.5f * Mathf.Exp(-h * 1.2f));
        ShowRay(dt);
    }

    void ShowRay(float dt)
    {
        if (ray == null)
            return;
        rayShown = Mathf.MoveTowards(rayShown, rayWant, dt / RayFor);
        rayHot = Mathf.MoveTowards(rayHot, snapped ? 1 : 0, dt / RayFor);
        ray.enabled = rayShown > 0.002f;
        if (!ray.enabled)
            return;
        rayMat.SetVector(RayStartId, rayStart);
        rayMat.SetVector(RayEndId, rayEnd);
        rayMat.SetFloat(RayStrengthId, Mathf.SmoothStep(0, 1, rayShown));
        rayMat.SetFloat(RayHotId, rayHot);
    }

    // A soft, hollow tock, falling a little in pitch, with a high glassy tick on top.
    static AudioClip BounceClip()
    {
        const int rate = 48000;
        var samples = new float[rate * 6 / 100];
        float phase = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float t = (float)i / rate;
            phase += 2 * Mathf.PI * Mathf.Lerp(720, 480, t / 0.06f) / rate;
            samples[i] = 0.8f * Mathf.Sin(phase) * Mathf.Exp(-t * 70) + 0.25f * Mathf.Sin(2 * Mathf.PI * 2600 * t) * Mathf.Exp(-t * 260);
        }
        var clip = AudioClip.Create("zr ball", samples.Length, 1, rate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    // A tone gliding from one pitch to another, shimmering, fading in and out.
    static AudioClip Sweep(string name, float from, float to, float seconds)
    {
        const int rate = 48000;
        var samples = new float[(int)(rate * seconds)];
        float phase = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float f = (float)i / samples.Length;
            phase += 2 * Mathf.PI * Mathf.Lerp(from, to, f * f) / rate;
            float env = Mathf.Sin(Mathf.PI * f) * (0.75f + 0.25f * Mathf.Sin(f * 60));
            samples[i] = 0.5f * env * (Mathf.Sin(phase) + 0.3f * Mathf.Sin(phase * 2.01f));
        }
        var clip = AudioClip.Create(name, samples.Length, 1, rate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    void OnDestroy()
    {
        if (spot != null)
            Destroy(spot.gameObject);
        if (instance == this)
            instance = null;
        Shader.SetGlobalVector(FieldHitId, new Vector4(0, 0, 0, 99));
    }
}
