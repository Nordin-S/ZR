using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

/// The world around the panels: one of the environments built into the app, or the room itself (passthrough).
/// An environment is a scene loaded on top of this one and made the active scene, so its skybox, ambient light and
/// baked lightmaps come with it (budget: docs/QUEST-BUDGET.md). The pick is the user's, from the hand menu; the host
/// keeps it across runs (proto/wire.md, `environment`). Without a host, or before the user picked one, the first in
/// the list shows.
public class ZrEnvironment : MonoBehaviour
{
    [System.Serializable]
    public struct Entry
    {
        public string Name;
        // The scene's name in the build settings; empty for passthrough.
        public string Scene;
        public bool Passthrough;
    }

    public Entry[] environments;

    public static ZrEnvironment Instance { get; private set; }

    /// The environment shown, or being loaded.
    public string Current { get; private set; }

    ZrDesktop desktop;
    OVRCameraRig rig;
    OVRPassthroughLayer passthrough;
    string loaded; // the environment scene loaded, if any
    string lastHost; // the host's state as last seen
    string picked; // picked here and not yet answered by the host (or without one)
    bool loading;

    void Awake() => Instance = this;

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
        rig = FindFirstObjectByType<OVRCameraRig>();
        // The eye buffer's alpha decides how much of the underlays (passthrough, panels) shows through it. Taken as
        // premultiplied, additive glows (written without alpha) add their light over a window or the room behind
        // them instead of vanishing, and the hole a panel punches is plain transparent black.
        bool was = OVRManager.eyeFovPremultipliedAlphaModeEnabled;
        OVRManager.eyeFovPremultipliedAlphaModeEnabled = true;
        Debug.Log($"zr: eye buffer premultiplied alpha {was} -> {OVRManager.eyeFovPremultipliedAlphaModeEnabled}");
    }

    /// Show an environment and ask the host to keep it.
    public void Pick(string name)
    {
        picked = name;
        desktop?.Act("environment", "set", name);
    }

    void Update()
    {
        string host = null;
        if (desktop != null && desktop.Status.TryGetValue("environment", out var s) && s != "")
            host = s;
        // The host's answer, or another change from it, replaces a local pick.
        if (host != lastHost)
        {
            lastHost = host;
            picked = null;
        }
        if (loading || environments.Length == 0)
            return;
        Entry want = environments[0];
        string name = picked ?? host;
        foreach (var e in environments)
            if (e.Name == name)
                want = e;
        if (want.Name != Current)
            StartCoroutine(Load(want));
    }

    IEnumerator Load(Entry e)
    {
        loading = true;
        Current = e.Name;
        if (loaded != null)
        {
            SceneManager.SetActiveScene(gameObject.scene);
            yield return SceneManager.UnloadSceneAsync(loaded);
            loaded = null;
        }
        if (!string.IsNullOrEmpty(e.Scene))
        {
            yield return SceneManager.LoadSceneAsync(e.Scene, LoadSceneMode.Additive);
            SceneManager.SetActiveScene(SceneManager.GetSceneByName(e.Scene));
            loaded = e.Scene;
        }
        SetPassthrough(e.Passthrough);
        loading = false;
        Debug.Log($"zr: environment {e.Name}");
    }

    // Passthrough is an underlay: the eye buffer clears to transparent so the room shows wherever nothing is drawn,
    // and the panels stay overlays above it. Started only while shown: it costs GPU and memory.
    void SetPassthrough(bool on)
    {
        if (rig == null)
            return;
        if (on && passthrough == null)
        {
            OVRManager.instance.isInsightPassthroughEnabled = true;
            // Always an underlay, beneath every other layer.
            passthrough = rig.gameObject.AddComponent<OVRPassthroughLayer>();
        }
        else if (!on && passthrough != null)
        {
            Destroy(passthrough);
            passthrough = null;
            OVRManager.instance.isInsightPassthroughEnabled = false;
        }
        foreach (var cam in rig.GetComponentsInChildren<Camera>())
        {
            cam.clearFlags = on ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
            cam.backgroundColor = Color.clear;
        }
    }
}
