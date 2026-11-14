using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// A companion's eyes for Claude (companions spec, `companion_look`; iris's since the avatar's slice 5): a small JPEG
/// of what it would see from its head,
/// sent to zr-host in parts: zr-host takes no message from the headset over 4096 bytes (wire.rs, MAX_INCOMING).
///
/// Nothing of a window or of the user's own things may be in it. Window content never is: it reaches the headset only
/// as compositor layers, which no Unity camera draws, and a panel shows as its hole. Beyond that it draws only from an
/// allowlist: the environment scene's renderers as they were when it loaded (taken in Awake, before anything made at
/// run time could join that scene), less the pet itself, and the panels' holes; never the layer canvases' layer
/// (toasts, console). So a toast, a menu or the keyboard can't be in it even if one ends up in that scene.
public class ZrPetEyes : MonoBehaviour
{
    public const int Width = 512, Height = 288, Quality = 75;
    const float Fov = 60;
    // Base64 characters a part: with the JSON round them and the message's header, under 4096 bytes.
    const int Part = 3800;
    const int LayerCanvas = 31;  // ZrLayerCanvas.Layer

    /// Whose eyes, for the log.
    public string Who = "pet";

    readonly HashSet<Renderer> scenery = new HashSet<Renderer>();

    void Awake()
    {
        var own = new HashSet<Renderer>(GetComponentsInChildren<Renderer>(true));
        foreach (var root in gameObject.scene.GetRootGameObjects())
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                if (!own.Contains(r))
                    scenery.Add(r);
    }

    /// Looks from `eye` along `gaze` at the end of this frame (the eyes already drawn, so hiding things never shows
    /// in the headset) and sends it as look `id`.
    public void Look(long id, Vector3 eye, Vector3 gaze, ZrDesktop desktop) => StartCoroutine(Capture(id, eye, gaze, desktop));

    IEnumerator Capture(long id, Vector3 eye, Vector3 gaze, ZrDesktop desktop)
    {
        yield return new WaitForEndOfFrame();
        var allowed = new HashSet<Renderer>(scenery);
        foreach (var s in FindObjectsByType<ZrStream>(FindObjectsSortMode.None))
            if (s.Hole != null)
                allowed.Add(s.Hole);
        var hidden = new List<Renderer>();
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            if (r.enabled && !allowed.Contains(r))
            {
                r.enabled = false;
                hidden.Add(r);
            }
        byte[] jpg;
        float start = Time.realtimeSinceStartup;
        try
        {
            var flat = new Vector3(gaze.x, 0, gaze.z);
            var view = new ZrLook.View
            {
                Name = Who,
                Position = eye,
                Yaw = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg,
                Pitch = -Mathf.Asin(Mathf.Clamp(gaze.normalized.y, -1, 1)) * Mathf.Rad2Deg,
                Fov = Fov,
            };
            jpg = ZrLook.Render(view, Width, Height, 1, ~(1 << LayerCanvas), t => t.EncodeToJPG(Quality));
        }
        finally
        {
            foreach (var r in hidden)
                r.enabled = true;
        }
        float ms = (Time.realtimeSinceStartup - start) * 1000;
        Debug.Log($"zr: {Who} looked ({id}): {(jpg == null ? "readback failed" : jpg.Length + " bytes")} in {ms:F0} ms, "
                  + $"{allowed.Count} renderers allowed, {hidden.Count} hidden");
        if (jpg == null)
        {
            desktop?.SendCompanion(JsonUtility.ToJson(new ZrLookReport { type = "look", id = id, error = "readback failed" }));
            yield break;
        }
        string b64 = System.Convert.ToBase64String(jpg);
        int parts = (b64.Length + Part - 1) / Part;
        for (int i = 0; i < parts; i++)
            desktop?.SendCompanion(JsonUtility.ToJson(new ZrLookReport
            {
                type = "look", id = id, part = i, parts = parts,
                jpg = b64.Substring(i * Part, Mathf.Min(Part, b64.Length - i * Part)),
            }));
    }
}
