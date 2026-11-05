using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// A new desktop notification, shown for a few seconds low in view: the hand menu's Notifications page keeps them
/// all, but a notification only there would go unnoticed. It follows the head lazily, so it stays readable without
/// being stuck to the eyes. Notifications already there when the host connects aren't shown again.
public class ZrToast : MonoBehaviour
{
    const int Width = 960, Height = 160, Padding = 16, FontSize = 30;
    // Characters of a line that fit at FontSize.
    const int MaxLine = 56;
    const float Seconds = 6f;
    // In front of the eyes, below the line of sight, and the toast's width, in metres.
    static readonly Vector3 Offset = new Vector3(0, -0.22f, 0.9f);
    const float WidthMeters = 0.48f;
    // How fast it catches up with the head: the share of the distance it covers per second.
    const float Follow = 3f;

    ZrLayerCanvas layer;
    ZrDesktop desktop;
    Transform head;
    Text title, body;
    readonly HashSet<string> seen = new HashSet<string>();
    // False until the first list since connecting has been taken as already seen.
    bool primed;
    float hideAt;

    static ZrToast instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr toast").AddComponent<ZrToast>();

    /// zr's own warning (the link monitor), shown like a notification.
    public static void Warn(string title, string text)
    {
        if (instance != null && instance.layer != null)
            instance.Show("", title, text);
    }

    void Start()
    {
        var rig = FindFirstObjectByType<OVRCameraRig>();
        desktop = FindFirstObjectByType<ZrDesktop>();
        if (rig == null || desktop == null)
        {
            enabled = false;
            return;
        }
        head = rig.centerEyeAnchor;
        // Over the panels, like the hand menu; the two don't meet.
        layer = new ZrLayerCanvas("zr toast", 2, Width, Height, ZrHandMenu.CompositionDepth, ZrTheme.Raised, null);
        layer.Quad.localScale = new Vector3(WidthMeters, WidthMeters * Height / Width, 1);
        title = Line("title", 0);
        body = Line("body", 1);
    }

    Text Line(string name, int i)
    {
        var rect = layer.Add(name);
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
        rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(Padding, -Padding - i * (Height - 2 * Padding) / 2);
        rect.sizeDelta = new Vector2(Width - 2 * Padding, (Height - 2 * Padding) / 2);
        var text = ZrLayerCanvas.Label(rect, FontSize);
        text.alignment = TextAnchor.MiddleLeft;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        return text;
    }

    void Update()
    {
        if (!desktop.Status.TryGetValue("notifications", out var state) || state == "")
        {
            // Not connected (the list resets), or hidden by the host's policy.
            primed = false;
            seen.Clear();
        }
        else
        {
            var lines = state.Split('\n');
            // Newest first: the first unseen one is the one to show.
            string[] newest = null;
            for (int i = 1; i < lines.Length; i++)
            {
                var f = lines[i].Split('\t');
                if (f.Length >= 4 && seen.Add(f[0]) && newest == null)
                    newest = f;
            }
            if (newest != null && primed)
                Show(newest[1], newest[2], newest[3]);
            primed = true;
        }

        if (!layer.Visible)
            return;
        layer.Background = ZrTheme.Raised;
        title.color = ZrTheme.Text;
        body.color = ZrTheme.Dim;
        if (Time.time > hideAt)
        {
            layer.Visible = false;
            return;
        }
        Place(Mathf.Clamp01(Follow * Time.deltaTime));
    }

    void Show(string app, string summary, string text)
    {
        title.text = Cut(app != "" ? $"{app}: {summary}" : summary);
        body.text = Cut(text.Replace('\n', ' '));
        hideAt = Time.time + Seconds;
        if (!layer.Visible)
            Place(1); // appears where the user looks, rather than sliding in from where it last was
        layer.Visible = true;
    }

    /// Toward its spot in front of the head, by `share` of the way; upright, facing the head.
    void Place(float share)
    {
        // Ahead on the horizontal, so looking down at the hand menu doesn't drag it down too.
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (forward.sqrMagnitude < 1e-4f)
            forward = Vector3.ProjectOnPlane(head.up, Vector3.up);
        var facing = Quaternion.LookRotation(forward.normalized, Vector3.up);
        Vector3 target = head.position + facing * Offset;
        Transform q = layer.Quad;
        q.SetPositionAndRotation(Vector3.Lerp(q.position, target, share), Quaternion.Slerp(q.rotation, facing, share));
    }

    static string Cut(string s) => s.Length > MaxLine ? s.Substring(0, MaxLine - 1) + "…" : s;
}
