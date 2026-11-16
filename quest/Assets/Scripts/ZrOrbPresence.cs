using UnityEngine;

/// The orb as Claude's presence (companions spec, slice 3), from the host's `claude` status module (herdr.rs): the
/// `iris` session's state, or `looking` and what at for a few seconds after Claude read the scene or the pet.
/// Asleep (no session) the orb is as the user approved it in P8; awake (the session idle, done, or waiting on the
/// user) its board brightens; working, its pulses run four times as fast as well (ZrCoreMotion counts them, so the
/// Hub's tick keeps time with them); looking, a soft cone of light (zr/OrbBeam) reaches from it toward the user, or
/// toward the pet when Claude reads the pet. Everything eases, so a two-second poll never shows as a jump.
/// Its personality (ROADMAP P9 slice 3b, the user's idea): each channel means one thing, and each behaviour comes from a
/// signal and is logged. Light is how present Claude is: the user stepping in toward the core, it brightens a little and
/// its board turns to them quicker; back after the user was away, it is dimmer the longer they were gone, and wakes.
/// Rotation is certainty: unsure (the session blocked, waiting on the user), its board goes lopsided and rolls off true,
/// and its beat goes slow and uneven. Coming to rest is a task's end: from work its pulses slow past their resting beat
/// once and come back, and a roll comes true with one overshoot, both on springs rather than eased. Form is errors:
/// something failed (in iris, or zr-host's own), its board breaks into shards for a moment and reforms. Interrupted by
/// the user, it stops at once: the work level, the roll and the pulse running all cut, the beat held a second.
/// Precision is certainty, so a finding (Claude's `orb_found`, at most one a minute) is the unsure look's opposite: any
/// roll and wander cut, the far side's board turning into line with the near one, a sharp front of light run out once,
/// the board and the chip's glow flared, about two seconds in all.
/// The host counts errors, interrupts and findings on the module's second line (`events <errors> <interrupts>
/// <found>`), so a two-second poll misses none; an increase is one happening.
/// iris out (avatar spec, The design: the orb is her heart), the orb dims to OutDim, not gone, so the Hub's centre
/// keeps its light and the way back shows; her body carries the presence (ZrAvatar reads Away and Looking, zr/Avatar
/// the globals), and instead of the cone her eyes glow (ZrAvatar), whatever Claude looks at.
/// Added by ZrCoreMotion; the board reads the orb's levels as globals (zr/Orb: _ZrAwake, _ZrWork, _ZrNear, _ZrUnsure,
/// _ZrDim, _ZrRoll, _ZrFracture, _ZrAlign, _ZrAlignFront), 0 when unset, so the editor and ZrLook's references keep the asleep look.
public class ZrOrbPresence : MonoBehaviour
{
    // Easing: the time to make up most of the way (seconds). The gaze comes and goes quicker than a mood.
    const float Ease = 0.8f, LookEase = 0.35f;
    const float WorkPulses = 4;
    // The cone: its radius at the orb and at the far end (metres, of an orb about 0.2 m across). Toward the user it
    // aims at the chest and stops short, so it never fills the eyes; toward the pet, at its head.
    const float NearRadius = 0.09f, FarRadius = 0.4f, Segments = 32;
    const float ChestBelowEye = 0.35f, UserShort = 0.7f, PetHead = 0.3f, PetShort = 0.1f, Shortest = 0.3f;

    // The user near: from where they arrive, mid-deck, to the deck's inner edge (metres from the orb, level; the Hub's
    // walk area keeps them 3.5-6.9 m out). Near, the board follows the eye this much quicker.
    const float FarFrom = 5.2f, NearAt = 3.6f, NearFollow = 2.5f;
    // Unsure: how far the board rolls off true either way (degrees), how slowly that wanders, and the beat's slowest
    // and fastest against its resting rate, wandering too.
    const float UnsureRoll = 20, UnsureWander = 0.15f, BeatLow = 0.3f, BeatHigh = 1.2f, BeatWander = 0.6f;
    // Settling: springs, a little under half damped, so each overshoots once (about 16%) and is still in ~3 s.
    const float SettleOmega = 2.5f, SettleDamping = 0.5f;
    // Away: dimmer the longer, most of the way in this many seconds; not for a moment's lift of the headset; and the
    // wake on return.
    const float AwayDim = 10, AwayMin = 3, WakeEase = 1.5f;
    // Off the head the headset may run on (2026-11-11: minutes on a table, no pause, no unmount), so a head stiller
    // than any worn one for this long is away too, from when it went still; moving again, it is back.
    const float StillAway = 15, StillMove = 0.01f, StillTurn = 1f;
    // Broken: whole for this long, then back on this time constant (seconds), so it is whole again within a second;
    // no more often than this, so a run of failures can't strobe. Interrupted: the beat held this long.
    const float FractureHold = 0.12f, FractureBack = 0.16f, FractureEvery = 3, InterruptHold = 1;
    // Found: into line over AlignIn, held to AlignHold, then back on AlignBack (seconds); the front crosses the board
    // (rho 0 to 1.2) in AlignSweep; the chip's glow flares by this much at the peak.
    const float AlignIn = 0.2f, AlignHold = 0.7f, AlignBack = 0.45f, AlignSweep = 0.5f, FlareFound = 1.2f;
    const float SlowestBeat = 0.2f;
    // The chip's glow (zr/Halo quads, art/hub/platform.py) is most of the orb's light, so near and dimmed show there
    // too: the board alone moved the orb's brightness 1-2% (editor renders, 2026-11-11).
    static readonly string[] Flares = { "ChipFlare", "CoreFlare" };
    const float FlareNear = 0.35f, FlareDim = 0.7f;
    // How dim the orb is with iris out (as _ZrDim, 0-1); her cone's width against the orb's, and how far it reaches
    // along her gaze (m).
    const float OutDim = 0.85f, EyeWidth = 0.4f, GazeReach = 2.5f;
    static readonly int StrengthId = Shader.PropertyToID("_Strength");

    static readonly int AwakeId = Shader.PropertyToID("_ZrAwake"), WorkId = Shader.PropertyToID("_ZrWork");
    static readonly int NearId = Shader.PropertyToID("_ZrNear"), UnsureId = Shader.PropertyToID("_ZrUnsure");
    static readonly int DimId = Shader.PropertyToID("_ZrDim"), RollId = Shader.PropertyToID("_ZrRoll");
    static readonly int FractureId = Shader.PropertyToID("_ZrFracture");
    static readonly int AlignId = Shader.PropertyToID("_ZrAlign"), AlignFrontId = Shader.PropertyToID("_ZrAlignFront");
    static readonly int LevelId = Shader.PropertyToID("_Level");

    ZrDesktop desktop;
    ZrCoreMotion core;
    Renderer orb;
    ZrPet pet;
    ZrAvatar iris;
    GameObject beam;
    Material beamMaterial;
    Material[] flares = new Material[0];
    float[] flareStrength = new float[0];
    float awake, work, workVel, look, near, unsure, roll, rollVel, dim, fracture, outLevel;
    float fracturedAt = -100, heldUntil = -1, foundAt = -100;
    long errorsSeen = -1, interruptsSeen = -1, foundSeen = -1;
    bool wasNear, settling;
    // When the user went, on the wall clock: the app pauses as the headset comes off, and Oculus sends its unmount
    // only on resume, a moment before the mount (seen 2026-11-11: paused 21 s, unmounted to mounted 1 s).
    System.DateTime? awayFrom;
    bool stillAway;
    Vector3 stillAt;
    Quaternion stillTurn;
    float stillSince, stillMoved, stillTurned;
    string state = "", target = "user";

    /// The orb's centre: where iris is while in (her say card shows above it).
    public Vector3 Heart => orb != null ? orb.bounds.center : transform.position;
    /// How far gone the user is (the dimming on their return), and how much Claude looks now: iris's body shows both.
    public float Away => dim;
    public float Looking => look;

    public void Init(ZrCoreMotion motion, Renderer glass)
    {
        core = motion;
        orb = glass;
    }

    void OnEnable()
    {
        OVRManager.HMDUnmounted += Unmounted;
        OVRManager.HMDMounted += Mounted;
    }

    void Unmounted() => awayFrom ??= System.DateTime.UtcNow;

    void OnApplicationPause(bool paused)
    {
        if (paused)
            awayFrom ??= System.DateTime.UtcNow;
    }

    // Nothing draws while the headset is off, so the dimming is worked out on return from how long it was.
    void Mounted() => Back("on the head again");

    float AwayFor() => awayFrom.HasValue ? (float)(System.DateTime.UtcNow - awayFrom.Value).TotalSeconds : 0;

    void Back(string how)
    {
        float away = AwayFor();
        awayFrom = null;
        stillAway = false;
        if (away < AwayMin)
            return;
        dim = Mathf.Max(dim, 1 - Mathf.Exp(-away / AwayDim));
        Debug.Log($"zr: orb wakes after {away:F0} s away ({how}), dimmed {dim:F2}");
    }

    // The head's stillness: an anchor pose, moved on whenever the head leaves it by more than a worn head's least.
    void Stillness(Transform head)
    {
        float moved = Vector3.Distance(head.position, stillAt), turned = Quaternion.Angle(head.rotation, stillTurn);
        if (moved > StillMove || turned > StillTurn)
        {
            float still = Time.time - stillSince;
            if (stillAway)
                Back($"moved after {still:F0} s still");
            stillAt = head.position;
            stillTurn = head.rotation;
            stillSince = Time.time;
            stillMoved = stillTurned = 0;
            return;
        }
        stillMoved = Mathf.Max(stillMoved, moved);
        stillTurned = Mathf.Max(stillTurned, turned);
        if (!stillAway && Time.time - stillSince > StillAway)
        {
            stillAway = true;
            awayFrom ??= System.DateTime.UtcNow.AddSeconds(-StillAway);
            Debug.Log($"zr: orb the user away: still {StillAway:F0} s (within {stillMoved * 1000:F1} mm, {stillTurned:F2} deg)");
        }
    }

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
        var found = new System.Collections.Generic.List<Material>();
        foreach (var name in Flares)
            if (GameObject.Find(name) is GameObject g && g.TryGetComponent<Renderer>(out var fr))
                found.Add(fr.material);
        flares = found.ToArray();
        flareStrength = System.Array.ConvertAll(flares, f => f.GetFloat(StrengthId));
        var shader = Resources.Load<Shader>("Orb/ZrOrbBeam");
        if (shader == null || orb == null)
            return;
        beamMaterial = new Material(shader);
        // Not under the core: its parts are scaled by the FBX and the orb bobs and spins.
        beam = new GameObject("OrbBeam");
        beam.AddComponent<MeshFilter>().sharedMesh = Cone();
        var r = beam.AddComponent<MeshRenderer>();
        r.sharedMaterial = beamMaterial;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        beam.SetActive(false);
    }

    /// An open cone along +z, 0 to 1, with its normals and uv (x round it, y along it).
    static Mesh Cone()
    {
        int n = (int)Segments;
        var v = new Vector3[(n + 1) * 2];
        var nor = new Vector3[v.Length];
        var uv = new Vector2[v.Length];
        var tri = new int[n * 6];
        float slope = FarRadius - NearRadius;
        for (int i = 0; i <= n; i++)
        {
            float a = 2 * Mathf.PI * i / n;
            var round = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
            var normal = (round - Vector3.forward * slope).normalized;
            v[i * 2] = round * NearRadius;
            v[i * 2 + 1] = round * FarRadius + Vector3.forward;
            nor[i * 2] = nor[i * 2 + 1] = normal;
            uv[i * 2] = new Vector2((float)i / n, 0);
            uv[i * 2 + 1] = new Vector2((float)i / n, 1);
        }
        for (int i = 0; i < n; i++)
        {
            int a = i * 2, t = i * 6;
            tri[t] = a; tri[t + 1] = a + 1; tri[t + 2] = a + 2;
            tri[t + 3] = a + 2; tri[t + 4] = a + 1; tri[t + 5] = a + 3;
        }
        var m = new Mesh { name = "OrbBeam", vertices = v, normals = nor, uv = uv, triangles = tri };
        // Its bounds as placed are worked out from these; a 1 m cone's are right before the scale.
        m.RecalculateBounds();
        return m;
    }

    void Update()
    {
        string s = desktop != null && desktop.Status.TryGetValue("claude", out var v) ? v : "";
        var lines = s.Split('\n');
        var f = lines[0].Split('\t');
        Happenings(lines.Length > 1 ? lines[1].Split('\t') : null);
        if (f[0] != state || (f[0] == "looking" && f.Length > 1 && f[1] != target))
        {
            state = f[0];
            if (state == "looking")
                target = f.Length > 1 ? f[1] : "user";
            Debug.Log($"zr: orb {(state == "" ? "asleep" : state)}{(state == "looking" ? " at " + target : "")}");
        }
        bool up = state == "idle" || state == "done" || state == "blocked" || state == "working" || state == "looking";
        float dt = Time.deltaTime, t = Time.time;
        float k = 1 - Mathf.Exp(-dt / Ease), kl = 1 - Mathf.Exp(-dt / LookEase);
        awake = Mathf.Lerp(awake, up ? 1 : 0, k);
        look = Mathf.Lerp(look, state == "looking" ? 1 : 0, kl);
        unsure = Mathf.Lerp(unsure, state == "blocked" ? 1 : 0, k);
        // Away and still drawing (the headset on a table), it dims as it goes; back, it wakes.
        float dimTo = stillAway ? 1 - Mathf.Exp(-AwayFor() / AwayDim) : 0;
        dim = Mathf.Lerp(dim, dimTo, 1 - Mathf.Exp(-dt / (stillAway ? 1 : WakeEase)));

        // Work comes on eased and goes on the spring when the task is over (done, or idle): the settle shows as the
        // beat slowing past its rest once. Blocked or looking, it isn't over, so it eases off without settling.
        bool working = state == "working", over = state == "done" || state == "idle" || state == "";
        if (!over)
            settling = false;
        if (working || !over && !settling)
        {
            work = Mathf.Lerp(work, working ? 1 : 0, k);
            workVel = 0;
        }
        else
        {
            if (!settling && work > 0.5f)
            {
                settling = true;
                Debug.Log("zr: orb settles");
            }
            Spring(ref work, ref workVel, 0, dt);
        }
        // Off true while unsure, wandering; true again on the spring as it resolves.
        float rollTo = unsure * UnsureRoll * Mathf.Deg2Rad * (2 * Mathf.PerlinNoise(t * UnsureWander, 3.7f) - 1);
        Spring(ref roll, ref rollVel, rollTo, dt);

        var cam = Camera.main;
        if (cam != null)
            Stillness(cam.transform);
        if (cam != null && orb != null)
        {
            var d = cam.transform.position - orb.bounds.center;
            d.y = 0;
            float m = d.magnitude;
            near = Mathf.Lerp(near, Mathf.InverseLerp(FarFrom, NearAt, m), k);
            // Logged with a margin either side, so standing at the threshold doesn't fill the log.
            if (wasNear ? near < 0.4f : near > 0.6f)
            {
                wasNear = !wasNear;
                Debug.Log($"zr: orb {(wasNear ? "attends, the user near" : "the user back out")} at {m:F1} m");
            }
        }

        Shader.SetGlobalFloat(AwakeId, awake);
        Shader.SetGlobalFloat(WorkId, work);
        Shader.SetGlobalFloat(NearId, near);
        Shader.SetGlobalFloat(UnsureId, unsure);
        if (iris == null)
            iris = FindFirstObjectByType<ZrAvatar>();
        float irisOut = iris != null && iris.Whole ? 1 : 0;
        outLevel = Mathf.Lerp(outLevel, irisOut, k);
        float shownDim = Mathf.Max(dim, OutDim * outLevel);
        Shader.SetGlobalFloat(DimId, shownDim);
        Shader.SetGlobalFloat(RollId, roll);
        float broken = Time.time - fracturedAt;
        fracture = broken < FractureHold ? 1 : Mathf.Exp(-(broken - FractureHold) / FractureBack);
        if (fracture < 0.01f)
            fracture = 0;
        Shader.SetGlobalFloat(FractureId, fracture);
        float since = Time.time - foundAt;
        float align = since < AlignIn ? Mathf.SmoothStep(0, 1, since / AlignIn)
            : since < AlignHold ? 1 : Mathf.Exp(-(since - AlignHold) / AlignBack);
        if (align < 0.01f)
            align = 0;
        Shader.SetGlobalFloat(AlignId, align);
        Shader.SetGlobalFloat(AlignFrontId, since < AlignSweep ? 1.2f * since / AlignSweep : 0);
        // Broken, the chip's light flickers with it.
        float flicker = 1 - 0.6f * fracture * (0.5f + 0.5f * Mathf.Sin(Time.time * 60));
        for (int i = 0; i < flares.Length; i++)
            flares[i].SetFloat(StrengthId,
                flareStrength[i] * (1 + FlareNear * near + FlareFound * align) * (1 - FlareDim * shownDim) * flicker);
        if (core != null)
        {
            float beat = Mathf.Lerp(1, Mathf.Lerp(BeatLow, BeatHigh, Mathf.PerlinNoise(t * BeatWander, 9.1f)), unsure);
            core.PulseSpeed = Time.time < heldUntil ? 0 : Mathf.Max(SlowestBeat, (1 + (WorkPulses - 1) * work) * beat);
            core.EyeFollowSpeed = 1 + (NearFollow - 1) * near;
            // Claude's session at work, or iris thinking over what the user said (Claude or the local model), and
            // not cut by an interrupt: the rings tremble.
            core.Work = Time.time < heldUntil ? 0 : Mathf.Max(Mathf.Clamp01(work), iris != null && iris.Pondering ? 1 : 0);
        }
        Gaze();
    }

    // The host's counts: the first seen (or after a host restart, lower) is where counting starts, not a happening.
    void Happenings(string[] e)
    {
        if (e == null || e.Length < 4 || e[0] != "events" || !long.TryParse(e[1], out long errors) ||
            !long.TryParse(e[2], out long interrupts) || !long.TryParse(e[3], out long found))
            return;
        if (foundSeen >= 0 && found > foundSeen)
        {
            // Resolved: whatever was off true is true at once.
            roll = rollVel = unsure = 0;
            foundAt = Time.time;
            Debug.Log($"zr: orb aligns (found {found})");
        }
        foundSeen = found;
        if (errorsSeen >= 0 && errors > errorsSeen)
        {
            if (Time.time - fracturedAt >= FractureEvery)
            {
                fracturedAt = Time.time;
                Debug.Log($"zr: orb breaks up (error {errors})");
            }
            else
                Debug.Log($"zr: orb error {errors} within {FractureEvery:F0} s of the last, not shown");
        }
        if (interruptsSeen >= 0 && interrupts > interruptsSeen)
        {
            // Before this frame's state is read, so the done that comes with it doesn't settle.
            work = workVel = roll = rollVel = unsure = 0;
            settling = true;
            heldUntil = Time.time + InterruptHold;
            if (core != null)
                core.CutPulse();
            Debug.Log($"zr: orb stops at once (interrupt {interrupts})");
        }
        errorsSeen = errors;
        interruptsSeen = interrupts;
    }

    static void Spring(ref float x, ref float v, float to, float dt)
    {
        v += (SettleOmega * SettleOmega * (to - x) - 2 * SettleDamping * SettleOmega * v) * dt;
        x += v * dt;
    }

    void Gaze()
    {
        if (beam == null)
            return;
        Vector3? at = null;
        float shortBy = UserShort;
        bool fromHer = iris != null && iris.Whole;
        var from = fromHer ? iris.Eyes : orb.bounds.center;
        if (target == "iris" && fromHer)
        {
            at = from + iris.Gaze * GazeReach;
            shortBy = 0;
        }
        else if (target == "pet")
        {
            if (pet == null)
                pet = FindFirstObjectByType<ZrPet>();
            if (pet != null)
            {
                at = pet.transform.position + Vector3.up * PetHead;
                shortBy = PetShort;
            }
        }
        var cam = Camera.main;
        if (at == null && cam != null)
            at = cam.transform.position - Vector3.up * ChestBelowEye;
        var d = at.HasValue ? at.Value - from : Vector3.zero;
        float length = d.magnitude - shortBy;
        // From her, no cone: it looked strange on the headset (the user, 2026-11-14); her eyes glow instead (ZrAvatar).
        bool show = look > 0.01f && length > Shortest && !fromHer;
        if (beam.activeSelf != show)
            beam.SetActive(show);
        if (!show)
            return;
        beam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(d));
        float w = fromHer ? EyeWidth : 1;
        beam.transform.localScale = new Vector3(w, w, length);
        beamMaterial.SetFloat(LevelId, look);
    }

    void OnDisable()
    {
        OVRManager.HMDUnmounted -= Unmounted;
        OVRManager.HMDMounted -= Mounted;
        foreach (var id in new[] { AwakeId, WorkId, NearId, UnsureId, DimId, RollId, FractureId, AlignId, AlignFrontId })
            Shader.SetGlobalFloat(id, 0);
        for (int i = 0; i < flares.Length; i++)
            flares[i].SetFloat(StrengthId, flareStrength[i]);
        if (beam != null)
            beam.SetActive(false);
    }

    void OnDestroy()
    {
        if (beam != null)
            Destroy(beam);
        if (beamMaterial != null)
            Destroy(beamMaterial);
        foreach (var f in flares)
            Destroy(f);
    }
}
