using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

/// P8's open GPU item: looking straight down into the Hub's core the app ran 77 fps, 10.7 ms app GPU, with nothing
/// streamed (2026-11-06). What in that view costs it, measured rather than guessed (`dev.sh core-ab`): while a
/// `core-ab` file is on the headset, one part at a time is switched off for AbSeconds, with everything on for
/// AbSeconds between, so each part's cost shows against the same view and pose. Looked for once a second; with the
/// file gone everything is put back. Parts by the names art/hub/platform.py and ZrHubPlatformImport give them.
/// Two sets of steps, named in the file: "parts" (the default) switches off the view's parts one at a time, and the
/// rings' cheaper paths back to the old ones ("no plain tile" costs more if the plain tile saves); "foveation" turns
/// fixed foveated rendering up by Meta's API and by Unity's XR display, to see which reaches this app's rendering and
/// what each level saves (VrApi's Fov= says the level the system applies); "sky" samples the sky's cube one mip down,
/// which is what the 4K panorama's 1024 faces gave before the 8K one's 2048 (2026-11-10), and then none. The rings'
/// switches are logged at the start, so a run says what it measured.
public class ZrCoreAb : MonoBehaviour
{
    const string AbFile = "core-ab";
    const float AbSeconds = 5;

    class Step
    {
        public string label;  // as logged: "no deck", "meta foveation high"
        public Action<bool> on;
    }

    readonly List<Step> steps = new List<Step>();
    readonly List<Action> restore = new List<Action>();
    bool on;
    int step = -1;  // -1: everything on
    int last;  // the step switched off last time, so they take turns
    float check, next;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        // Only on the headset: in the editor the materials are the assets themselves.
        if (Application.isEditor)
            return;
        var go = new GameObject("ZrCoreAb");
        DontDestroyOnLoad(go);
        go.AddComponent<ZrCoreAb>();
    }

    void Update()
    {
        if (Time.time >= check)
        {
            check = Time.time + 1;
            string path = System.IO.Path.Combine(Application.persistentDataPath, AbFile);
            bool want = System.IO.File.Exists(path);
            if (want && !on)
                on = Find(System.IO.File.ReadAllText(path).Trim());
            else if (!want && on)
                Stop();
        }
        if (!on || Time.time < next)
            return;
        next = Time.time + AbSeconds;
        if (step >= 0)
        {
            steps[step].on(false);
            step = -1;
            Debug.Log("zr: core A/B all");
            return;
        }
        step = last = (last + 1) % steps.Count;
        steps[step].on(true);
        Debug.Log($"zr: core A/B step {steps[step].label}");
    }

    bool Find(string set)
    {
        steps.Clear();
        restore.Clear();
        var groups = new Dictionary<string, List<Renderer>>();
        var lightSets = new List<Transform>();
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            string n = r.name, group =
                n.StartsWith("CoreRing") ? "rings" :
                n.StartsWith("RingLights") ? "ring lights" :
                n == "CoreGlass" || n == "CoreChip" || n == "CoreSparks" || n == "ChipBloom" ? "orb" :
                n == "RingPool" ? "pool" :
                n.StartsWith("Holo") ? "holograms" :
                n == "PlatformGlow" || n == "PlatformCoreGlow" ? "inlays" :
                n == "PlatformDeck" ? "deck" :
                n == "PlatformUnderside" ? "underside" :
                n == "PlatformField" ? "field" :
                n == "Planet" || n == "Air" ? "planet" :
                n == "Motes" ? "motes" : null;
            if (group == null)
                continue;
            if (!groups.TryGetValue(group, out var list))
                groups[group] = list = new List<Renderer>();
            list.Add(r);
            if (group == "ring lights")
                lightSets.Add(r.transform);
        }
        if (!groups.TryGetValue("rings", out var rings))
        {
            Debug.Log("zr: core A/B: no core here (the Hub isn't loaded)");
            return false;
        }
        var m = rings[0].sharedMaterial;
        Debug.Log($"zr: core A/B rings: _Plain {m.GetFloat("_Plain")}, _GrooveRange {m.GetFloat("_GrooveRange")}, " +
            $"_Grooves {m.GetVector("_Grooves")}, keywords {string.Join(" ", m.shaderKeywords)}");
        if (set == "foveation")
            Foveation();
        else if (set == "sky")
            Sky();
        else
            Parts(m, groups, lightSets);
        string named = set == "foveation" || set == "sky" ? set : "parts";
        Debug.Log($"zr: core A/B on ({named}): {rings.Count} rings, {lightSets.Count} light sets; " +
            $"steps of {AbSeconds:F0} s: {string.Join(", ", steps.ConvertAll(s => s.label))}");
        step = -1;
        last = steps.Count - 1;
        next = Time.time + AbSeconds;
        Debug.Log("zr: core A/B all");
        return true;
    }

    void Sky()
    {
        var sky = RenderSettings.skybox;
        var cube = sky != null ? sky.GetTexture("_Tex") : null;
        if (cube == null)
        {
            Debug.Log("zr: core A/B: no sky cube");
            return;
        }
        Debug.Log($"zr: core A/B sky: {cube.name} {cube.width}x{cube.height} a face, {cube.mipmapCount} mips, " +
            $"{cube.graphicsFormat}");
        float bias = cube.mipMapBias;
        steps.Add(new Step { label = "sky one mip down", on = o => cube.mipMapBias = o ? bias + 1 : bias });
        steps.Add(new Step { label = "no sky", on = o => RenderSettings.skybox = o ? null : sky });
        restore.Add(() => { cube.mipMapBias = bias; RenderSettings.skybox = sky; });
    }

    void Parts(Material m, Dictionary<string, List<Renderer>> groups, List<Transform> lightSets)
    {
        Material(m, "plain tile", "_Plain", v => Vector4.zero);
        Material(m, "grooves", "_Grooves", v => new Vector4(v.x, 0, v.z, v.w));
        // Every triangle still drawn, none covering a pixel.
        var scales = lightSets.ConvertAll(t => t.localScale);
        void Collapse(bool o)
        {
            for (int i = 0; i < lightSets.Count; i++)
                if (lightSets[i] != null)
                    lightSets[i].localScale = o ? scales[i] * 1e-4f : scales[i];
        }
        steps.Add(new Step { label = "no ring light pixels", on = Collapse });
        restore.Add(() => Collapse(false));
        foreach (var g in new[] { "ring lights", "orb", "rings", "pool", "holograms", "inlays", "deck", "underside", "field",
                                  "planet", "motes" })
            if (groups.TryGetValue(g, out var list))
                Renderers(g, list);
        var sky = RenderSettings.skybox;
        if (sky != null)
        {
            steps.Add(new Step { label = "no sky", on = o => RenderSettings.skybox = o ? null : sky });
            restore.Add(() => RenderSettings.skybox = sky);
        }
    }

    // Meta's API (OVRManager, through its OpenXR foveation feature) and Unity's XR display (URP's own foveation) each
    // at three levels; off between, as everything else.
    void Foveation()
    {
        var displays = new List<XRDisplaySubsystem>();
        SubsystemManager.GetSubsystems(displays);
        Debug.Log($"zr: core A/B foveation: Meta's supported {OVRManager.fixedFoveatedRenderingSupported}, " +
            $"{displays.Count} XR displays");
        void Meta(OVRManager.FoveatedRenderingLevel level)
        {
            OVRManager.foveatedRenderingLevel = level;
            Debug.Log($"zr: core A/B Meta's level now {OVRManager.foveatedRenderingLevel}");
        }
        void Unity(float level)
        {
            foreach (var d in displays)
            {
                d.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.None;
                d.foveatedRenderingLevel = level;
            }
            if (displays.Count > 0)
                Debug.Log($"zr: core A/B Unity's level now {displays[0].foveatedRenderingLevel}");
        }
        foreach (var (name, level) in new[] { ("low", OVRManager.FoveatedRenderingLevel.Low),
                                              ("medium", OVRManager.FoveatedRenderingLevel.Medium),
                                              ("high", OVRManager.FoveatedRenderingLevel.High) })
            steps.Add(new Step { label = $"meta foveation {name}", on = o => Meta(o ? level : OVRManager.FoveatedRenderingLevel.Off) });
        foreach (var (name, level) in new[] { ("low", 1 / 3f), ("medium", 2 / 3f), ("high", 1f) })
            steps.Add(new Step { label = $"unity foveation {name}", on = o => Unity(o ? level : 0) });
        restore.Add(() => { Meta(OVRManager.FoveatedRenderingLevel.Off); Unity(0); });
    }

    void Material(Material m, string name, string property, Func<Vector4, Vector4> off)
    {
        bool vector = !m.HasFloat(property);  // colours and vectors both read as vectors
        Vector4 was = vector ? m.GetVector(property) : new Vector4(m.GetFloat(property), 0, 0, 0);
        void Set(Vector4 v)
        {
            if (vector)
                m.SetVector(property, v);
            else
                m.SetFloat(property, v.x);
        }
        steps.Add(new Step { label = "no " + name, on = o => Set(o ? off(was) : was) });
        restore.Add(() => Set(was));
    }

    void Renderers(string name, List<Renderer> rs)
    {
        if (rs.Count == 0)
            return;
        steps.Add(new Step { label = "no " + name, on = o => { foreach (var r in rs) if (r != null) r.enabled = !o; } });
        restore.Add(() => { foreach (var r in rs) if (r != null) r.enabled = true; });
    }

    void Stop()
    {
        foreach (var r in restore)
            r();
        on = false;
        step = -1;
        Debug.Log("zr: core A/B off");
    }

    void OnDestroy()
    {
        if (on)
            Stop();
    }
}
