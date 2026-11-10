using UnityEngine;

/// The orb as Claude's presence (companions spec, slice 3), from the host's `claude` status module (herdr.rs): the
/// `iris` session's state, or `looking` and what at for a few seconds after Claude read the scene or the pet.
/// Asleep (no session) the orb is as the user approved it in P8; awake (the session idle, done, or waiting on the
/// user) its board brightens; working, its pulses run four times as fast as well (ZrCoreMotion counts them, so the
/// Hub's tick keeps time with them); looking, a soft cone of light (zr/OrbBeam) reaches from it toward the user, or
/// toward the pet when Claude reads the pet. Everything eases, so a two-second poll never shows as a jump.
/// Added by ZrCoreMotion; the board reads the orb's levels as globals (zr/Orb: _ZrAwake, _ZrWork), 0 when unset, so
/// the editor and ZrLook's references keep the asleep look.
public class ZrOrbPresence : MonoBehaviour
{
    // Easing: the time to make up most of the way (seconds). The gaze comes and goes quicker than a mood.
    const float Ease = 0.8f, LookEase = 0.35f;
    const float WorkPulses = 4;
    // The cone: its radius at the orb and at the far end (metres, of an orb about 0.2 m across). Toward the user it
    // aims at the chest and stops short, so it never fills the eyes; toward the pet, at its head.
    const float NearRadius = 0.09f, FarRadius = 0.4f, Segments = 32;
    const float ChestBelowEye = 0.35f, UserShort = 0.7f, PetHead = 0.3f, PetShort = 0.1f, Shortest = 0.3f;

    static readonly int AwakeId = Shader.PropertyToID("_ZrAwake"), WorkId = Shader.PropertyToID("_ZrWork");
    static readonly int LevelId = Shader.PropertyToID("_Level");

    ZrDesktop desktop;
    ZrCoreMotion core;
    Renderer orb;
    ZrPet pet;
    GameObject beam;
    Material beamMaterial;
    float awake, work, look;
    string state = "", target = "user";

    public void Init(ZrCoreMotion motion, Renderer glass)
    {
        core = motion;
        orb = glass;
    }

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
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
        var f = s.Split('\n')[0].Split('\t');
        if (f[0] != state || (f[0] == "looking" && f.Length > 1 && f[1] != target))
        {
            state = f[0];
            if (state == "looking")
                target = f.Length > 1 ? f[1] : "user";
            Debug.Log($"zr: orb {(state == "" ? "asleep" : state)}{(state == "looking" ? " at " + target : "")}");
        }
        bool up = state == "idle" || state == "done" || state == "blocked" || state == "working" || state == "looking";
        float k = 1 - Mathf.Exp(-Time.deltaTime / Ease), kl = 1 - Mathf.Exp(-Time.deltaTime / LookEase);
        awake = Mathf.Lerp(awake, up ? 1 : 0, k);
        work = Mathf.Lerp(work, state == "working" ? 1 : 0, k);
        look = Mathf.Lerp(look, state == "looking" ? 1 : 0, kl);
        Shader.SetGlobalFloat(AwakeId, awake);
        Shader.SetGlobalFloat(WorkId, work);
        if (core != null)
            core.PulseSpeed = 1 + (WorkPulses - 1) * work;
        Gaze();
    }

    void Gaze()
    {
        if (beam == null)
            return;
        Vector3? at = null;
        float shortBy = UserShort;
        if (target == "pet")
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
        var from = orb.bounds.center;
        var d = at.HasValue ? at.Value - from : Vector3.zero;
        float length = d.magnitude - shortBy;
        bool show = look > 0.01f && length > Shortest;
        if (beam.activeSelf != show)
            beam.SetActive(show);
        if (!show)
            return;
        beam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(d));
        beam.transform.localScale = new Vector3(1, 1, length);
        beamMaterial.SetFloat(LevelId, look);
    }

    void OnDisable()
    {
        Shader.SetGlobalFloat(AwakeId, 0);
        Shader.SetGlobalFloat(WorkId, 0);
        if (beam != null)
            beam.SetActive(false);
    }

    void OnDestroy()
    {
        if (beam != null)
            Destroy(beam);
        if (beamMaterial != null)
            Destroy(beamMaterial);
    }
}
