using System;
using System.Collections.Generic;
using UnityEngine;

/// P8's open GPU item: looking straight down into the Hub's core the app ran 77 fps, 10.7 ms app GPU, with nothing
/// streamed (2026-11-06). What in that view costs it, measured rather than guessed (`dev.sh core-ab`): while a
/// `core-ab` file is on the headset, one part at a time is switched off for AbSeconds, with everything on for
/// AbSeconds between, so each part's cost shows against the same view and pose. Looked for once a second; with the
/// file gone everything is put back. Parts by the names art/hub/platform.py and ZrHubPlatformImport give them.
/// The first run (2026-11-08) found the rings' tile and grooves; this one checks their cheaper paths (switched back,
/// "no groove texture" and "no plain tile" cost more), whether the ring lights' cost is their pixels or their
/// triangles (collapsed to nothing, they still draw every triangle), and what else is in the view.
public class ZrCoreAb : MonoBehaviour
{
    const string AbFile = "core-ab";
    const float AbSeconds = 5;

    class Step
    {
        public string name;
        public Action<bool> off;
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
            bool want = System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, AbFile));
            if (want && !on)
                on = Find();
            else if (!want && on)
                Stop();
        }
        if (!on || Time.time < next)
            return;
        next = Time.time + AbSeconds;
        if (step >= 0)
        {
            steps[step].off(false);
            step = -1;
            Debug.Log("zr: core A/B all");
            return;
        }
        step = last = (last + 1) % steps.Count;
        steps[step].off(true);
        Debug.Log($"zr: core A/B no {steps[step].name}");
    }

    bool Find()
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
        Material(m, "groove texture", "_GrooveRange", v => Vector4.zero);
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
        steps.Add(new Step { name = "ring light pixels", off = Collapse });
        restore.Add(() => Collapse(false));
        foreach (var g in new[] { "ring lights", "orb", "rings", "pool", "holograms", "inlays", "deck", "underside", "field",
                                  "planet", "motes" })
            if (groups.TryGetValue(g, out var list))
                Renderers(g, list);
        var sky = RenderSettings.skybox;
        if (sky != null)
        {
            steps.Add(new Step { name = "sky", off = o => RenderSettings.skybox = o ? null : sky });
            restore.Add(() => RenderSettings.skybox = sky);
        }
        Debug.Log($"zr: core A/B on: {rings.Count} rings, {lightSets.Count} light sets; " +
            $"steps of {AbSeconds:F0} s: {string.Join(", ", steps.ConvertAll(s => s.name))}");
        step = -1;
        last = steps.Count - 1;
        next = Time.time + AbSeconds;
        Debug.Log("zr: core A/B all");
        return true;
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
        steps.Add(new Step { name = name, off = o => Set(o ? off(was) : was) });
        restore.Add(() => Set(was));
    }

    void Renderers(string name, List<Renderer> rs)
    {
        if (rs.Count == 0)
            return;
        steps.Add(new Step { name = name, off = o => { foreach (var r in rs) if (r != null) r.enabled = !o; } });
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
