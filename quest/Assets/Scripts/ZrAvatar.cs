using UnityEngine;

/// iris's body in the Hub (avatar spec, The body and Behaviour; slices 1-2): her mind (ZrAvatarMind) picks what she
/// does five times a second from what this senses, and this carries it out. In the core she costs nothing (renderer and
/// Animator off); out, she rezzes up from the feet (zr/Avatar _Rez) and dissolves down the same way going back.
///
/// What she does, by behaviour: Out, she rezzes at her place; Greet, waves to the user; Rest, idles (now and then her
/// second idle), looking at them; Watch, the user working a panel, folds her arms and looks at the panel and now and then
/// at them; Investigate, a desktop event, looks toward its panel or where its toast shows, shading her eyes; Follow,
/// her place gone bad, and Come, a hand held out to her, take her to a new place (1 m off for Come) by dissolving and
/// rezzing there, quick, until slice 4 gives her a walk (the spec: she never slides); Leave, she dissolves.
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
    // Seconds to rez out and dissolve back in, and each half of a move to a new place.
    const float RezOut = 1.4f, RezIn = 1f, Blink = 0.4f;
    // Seconds between thoughts; a look at her (within AttendDegrees for AttendSeconds) is attention; a headset pause of
    // Pause s or more is the user coming back (as the fox's).
    const float ThinkSeconds = 0.2f, AttendDegrees = 12, AttendSeconds = 1, Pause = 30;
    // How long the wave and the look run before she is done (s); about how often she shifts to her second idle, and how
    // long that lasts (its loop).
    const float WaveFor = 4.5f, LookFor = 7, Idle2Every = 30, Idle2For = 8.6f;
    // Her chest above her feet (m).
    const float Chest = 1.2f;

    static readonly int RezId = Shader.PropertyToID("_Rez"), FeetId = Shader.PropertyToID("_Feet");

    public AudioClip rez, derez;

    /// Out of the core, or coming out (the wrist hub's tile reads it).
    public bool Out => mind.IsOut;

    readonly ZrAvatarMind mind = new ZrAvatarMind();
    OVRCameraRig rig;
    ZrWalkArea area;
    ZrDesktop desktop;
    Animator animator;
    ZrAvatarLook look;
    SkinnedMeshRenderer skin;
    MaterialPropertyBlock block;
    AudioSource sound;
    float drawn;
    float thinkAt;
    // A move to a new place: dissolving (1), then rezzing at it (2); 0 none.
    int moving;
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

    [System.Serializable]
    class Message
    {
        public string type, kind;
        public int window;
    }

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        area = FindFirstObjectByType<ZrWalkArea>();
        desktop = FindFirstObjectByType<ZrDesktop>();
        animator = GetComponentInChildren<Animator>();
        skin = GetComponentInChildren<SkinnedMeshRenderer>();
        block = new MaterialPropertyBlock();
        if (animator != null)
            look = animator.gameObject.AddComponent<ZrAvatarLook>();
        if (desktop != null)
            desktop.Companion += FromHost;
        OVRManager.HMDMounted += Mounted;
        OVRManager.HMDUnmounted += Unmounted;
        // From her chest, where she builds up from and sinks into.
        var voice = new GameObject("Sound").transform;
        voice.SetParent(transform, false);
        voice.localPosition = Vector3.up * Chest;
        sound = voice.gameObject.AddComponent<AudioSource>();
        sound.playOnAwake = false;
        sound.spatialBlend = 1;
        sound.rolloffMode = AudioRolloffMode.Linear;
        sound.minDistance = 1;
        sound.maxDistance = 10;
        sound.dopplerLevel = 0;
        Apply();
    }

    void OnDestroy()
    {
        if (desktop != null)
            desktop.Companion -= FromHost;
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
        mind.Call(@out);
        thinkAt = 0;
    }

    bool Present()
    {
        if (desktop == null || !desktop.Connected)
            return false;
        // herdr's `iris` up: the orb's own reading of the `claude` status module (ZrOrbPresence), empty when asleep.
        return desktop.Status.TryGetValue("claude", out var v) && v.Split('\n')[0].Split('\t')[0] != "";
    }

    void FromHost(string json)
    {
        Message m;
        try
        {
            m = JsonUtility.FromJson<Message>(json);
        }
        catch (System.Exception)
        {
            return;
        }
        if (m == null || m.type != "event" || (m.kind != "window_opened" && m.kind != "notification"))
            return;
        var panel = m.kind == "window_opened" ? desktop.PanelOf(m.window) : null;
        eventAt = panel != null ? panel.transform.position : ToastSpot();
        mind.Notice();
        thinkAt = 0;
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
        Carry(eye);
        Watched(eye);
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
            Debug.Log("zr: iris beckoned");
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
        };
        returned = false;
        var b = mind.Think(ThinkSeconds, s);
        if (b != was)
            Begin(b, eye);
    }

    void Begin(ZrAvatarMind.Behaviour b, Vector3 eye)
    {
        Debug.Log($"zr: iris {b.ToString().ToLowerInvariant()} ({mind.Why})");
        switch (b)
        {
            case ZrAvatarMind.Behaviour.Out:
                if (drawn <= 0)
                    Place(eye, PlaceDistance);
                Sound(rez, 0.8f);
                break;
            case ZrAvatarMind.Behaviour.Leave:
                moving = 0;
                Sound(derez, 0.8f);
                break;
            case ZrAvatarMind.Behaviour.Follow:
            case ZrAvatarMind.Behaviour.Come:
                moving = 1;
                Sound(derez, 0.35f);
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
        sound.volume = volume;
        sound.Play();
    }

    // Carries out the behaviour: how much of her is drawn, where she stands, her clip and her look.
    void Carry(Vector3 eye)
    {
        var b = mind.Current;
        float dt = Time.deltaTime;
        if (moving == 1)
        {
            drawn = Mathf.MoveTowards(drawn, 0, dt / Blink);
            if (drawn <= 0)
            {
                Place(eye, b == ZrAvatarMind.Behaviour.Come ? ComeDistance : PlaceDistance);
                moving = 2;
                Sound(rez, 0.35f);
            }
        }
        else if (moving == 2)
        {
            drawn = Mathf.MoveTowards(drawn, 1, dt / Blink);
            if (drawn >= 1)
            {
                moving = 0;
                mind.Finished(b);
            }
        }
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
        if (drawn <= 0 || animator == null)
            return;

        // The clip for what she does; the gestures play once and hand back to her idle by themselves. At rest, now and
        // then a loop of her second idle.
        b = mind.Current;
        if (playing == "idle2" && Time.time >= idleShiftAt + Idle2For)
            idleShiftAt = Time.time + Idle2Every * Random.Range(0.7f, 1.4f);
        string want = b switch
        {
            ZrAvatarMind.Behaviour.Watch => "fold_arms",
            ZrAvatarMind.Behaviour.Greet => "wave",
            ZrAvatarMind.Behaviour.Investigate => "look",
            _ => Time.time >= idleShiftAt ? "idle2" : "idle",
        };
        if (want != playing)
        {
            animator.CrossFadeInFixedTime(want, 0.6f);
            playing = want;
        }
        if (b == ZrAvatarMind.Behaviour.Greet && mind.Since >= WaveFor || b == ZrAvatarMind.Behaviour.Investigate && mind.Since >= LookFor)
            mind.Finished(b);

        // Where she looks: the user, the panel they work (and now and then them), or the event.
        var panel = WorkingPanel();
        Vector3 at = b switch
        {
            ZrAvatarMind.Behaviour.Investigate => eventAt,
            ZrAvatarMind.Behaviour.Watch when panel != null && Mathf.Repeat(Time.time, 9) < 6.5f => panel.transform.position,
            _ => eye,
        };
        look.target = look.weight <= 0 ? at : Vector3.Lerp(look.target, at, 1 - Mathf.Exp(-dt / 0.3f));
        look.weight = Mathf.MoveTowards(look.weight, drawn >= 1 ? 1 : 0, dt);
    }

    void Apply()
    {
        bool shown = drawn > 0;
        if (skin != null)
        {
            skin.enabled = shown;
            skin.GetPropertyBlock(block);
            block.SetFloat(RezId, drawn);
            block.SetFloat(FeetId, transform.position.y);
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
    void Place(Vector3 eye, float distance)
    {
        Vector3 user = eye;
        user.y = transform.position.y;
        Vector3 forward = Flat(rig.centerEyeAnchor.forward);
        forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
        var panel = WorkingPanel();
        Vector3 at = Vector3.zero;
        Quaternion facing = transform.rotation;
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
        transform.SetPositionAndRotation(at, facing);
        placedAt = Time.time;
        placedEye = eye;
        placedPanel = panel;
        placedBroken = fewest > 0;
        if (placedBroken)
            Debug.Log($"zr: iris took a place breaking {fewest} rule(s): {Bad(eye) ?? "none now"}");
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
}
