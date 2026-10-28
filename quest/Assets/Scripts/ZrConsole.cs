using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// Debug console on the left controller: the right controller's live input, status lines scripts post with
/// [Status], and the latest Unity log lines. A tap on the left menu button shows and hides it (it starts hidden);
/// holding the button and moving the left stick up or down changes the text size.
///
/// The panels are OVROverlay compositor layers, which cover all scene geometry, so a console drawn in the scene
/// would vanish behind whichever panel is being debugged. It is an overlay layer itself instead: a canvas
/// rendered into a texture by its own camera, shown on a quad in front of the panels.
public class ZrConsole : MonoBehaviour
{
    // In front of the panels' layers and the pointer (ZrPointer, ZrStream): smaller depths are composited in front.
    public const int CompositionDepth = 0;
    const int Lines = 18;
    const int TextureWidth = 1024, TextureHeight = 640;
    const int MinFont = 12, MaxFont = 48;
    // Text size change at full stick deflection while the menu button is held.
    const float FontPerSecond = 24f;
    // Unnamed layer for the canvas, which sits far below the scene (beyond the eye cameras' far plane) so only
    // the console camera ever renders it.
    const int Layer = 31;
    static readonly Vector3 Hidden = new Vector3(0, -10000, 0);

    struct Entry
    {
        public string Line;
        public int Count;
    }

    static readonly object logLock = new object();
    static readonly List<Entry> log = new List<Entry>();
    static readonly SortedDictionary<string, string> status = new SortedDictionary<string, string>();

    Camera view;
    OVROverlay overlay;
    Text text;
    OVRCameraRig rig;
    float fontSize = 22;
    bool sizedWhileHeld; // the stick changed the size during this press, so releasing doesn't toggle

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        Application.logMessageReceivedThreaded += OnLog;
        new GameObject("zr console").AddComponent<ZrConsole>();
    }

    /// A line shown above the log until replaced; null removes it. Lines are sorted by key.
    public static void Status(string key, string line)
    {
        lock (logLock)
        {
            if (line == null)
                status.Remove(key);
            else
                status[key] = line;
        }
    }

    // Any thread may log (the Android plugin's callbacks, Unity's job threads).
    static void OnLog(string message, string stack, LogType type)
    {
        string line = message.Split('\n')[0];
        if (type != LogType.Log)
            line = $"<color={(type == LogType.Warning ? "yellow" : "red")}>{line}</color>";
        lock (logLock)
        {
            // Errors repeated every frame, often several in turn, would push everything else off: a line already
            // shown moves to the bottom with a count instead.
            int i = log.FindIndex(e => e.Line == line);
            var entry = new Entry { Line = line, Count = 1 };
            if (i >= 0)
            {
                entry.Count = log[i].Count + 1;
                log.RemoveAt(i);
            }
            log.Add(entry);
            if (log.Count > Lines)
                log.RemoveAt(0);
        }
    }

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            Debug.LogWarning("zr: console has no OVRCameraRig to attach to");
            enabled = false;
            return;
        }

        // URP renders a camera only into a target with a depth buffer, and the texture must exist before the
        // first render pass uses it; otherwise nothing clears it and every frame's text piles up.
        var texture = new RenderTexture(TextureWidth, TextureHeight, 24, RenderTextureFormat.ARGB32);
        texture.Create();
        var camera = new GameObject("zr console camera");
        camera.transform.position = Hidden;
        view = camera.AddComponent<Camera>();
        view.targetTexture = texture;
        view.stereoTargetEye = StereoTargetEyeMask.None; // renders the texture only, never to the headset
        view.cullingMask = 1 << Layer;
        view.clearFlags = CameraClearFlags.SolidColor;
        view.backgroundColor = new Color(0.05f, 0.05f, 0.08f, 1);
        view.orthographic = true;
        view.nearClipPlane = 0.1f;
        view.farClipPlane = 10;
        view.enabled = false;

        var canvasObject = new GameObject("zr console canvas") { layer = Layer };
        var canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = view;
        canvas.planeDistance = 1;
        var textObject = new GameObject("text") { layer = Layer };
        textObject.transform.SetParent(canvasObject.transform, false);
        text = textObject.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = (int)fontSize;
        text.color = Color.white;
        text.supportRichText = true;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        var rect = text.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(16, 12);
        rect.offsetMax = new Vector2(-16, -12);

        // Built inactive so OVROverlay creates its layer only once the texture is set.
        var quad = new GameObject("zr console layer");
        quad.SetActive(false);
        // Above the controller and tilted back toward the eyes, like a wrist display.
        quad.transform.SetParent(rig.leftControllerAnchor, false);
        quad.transform.localPosition = new Vector3(0, 0.09f, 0.06f);
        quad.transform.localRotation = Quaternion.Euler(45, 0, 0);
        quad.transform.localScale = new Vector3(0.3f, 0.3f * TextureHeight / TextureWidth, 1);
        overlay = quad.AddComponent<OVROverlay>();
        overlay.currentOverlayType = OVROverlay.OverlayType.Overlay;
        overlay.currentOverlayShape = OVROverlay.OverlayShape.Quad;
        overlay.compositionDepth = CompositionDepth;
        overlay.isDynamic = true; // the texture is redrawn every frame
        overlay.textures = new Texture[] { texture, null }; // one texture for both eyes
        overlay.enabled = false;
        quad.SetActive(true);
        Debug.Log($"zr: console ready (tap left menu button; hold it + left stick for text size)");
    }

    void Update()
    {
        const OVRInput.Controller left = OVRInput.Controller.LTouch;
        if (OVRInput.Get(OVRInput.Button.Start, left))
        {
            float y = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, left).y;
            if (overlay.enabled && Mathf.Abs(y) > 0.2f)
            {
                fontSize = Mathf.Clamp(fontSize + y * FontPerSecond * Time.deltaTime, MinFont, MaxFont);
                text.fontSize = (int)fontSize;
                sizedWhileHeld = true;
            }
        }
        if (OVRInput.GetUp(OVRInput.Button.Start, left))
        {
            if (!sizedWhileHeld)
            {
                overlay.enabled = !overlay.enabled;
                view.enabled = overlay.enabled;
            }
            sizedWhileHeld = false;
        }
        if (!overlay.enabled)
            return;

        const OVRInput.Controller hand = OVRInput.Controller.RTouch;
        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, hand);
        var pressed = new List<string>();
        if (OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, hand)) pressed.Add("trigger");
        if (OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, hand)) pressed.Add("grip");
        if (OVRInput.Get(OVRInput.Button.One, hand)) pressed.Add("A");
        if (OVRInput.Get(OVRInput.Button.Two, hand)) pressed.Add("B");
        if (OVRInput.Get(OVRInput.Button.PrimaryThumbstick, hand)) pressed.Add("stick");
        var s = new System.Text.StringBuilder();
        s.Append($"<b>right</b> stick ({stick.x:F2}, {stick.y:F2})  {(pressed.Count > 0 ? string.Join(" ", pressed) : "-")}\n");
        lock (logLock)
        {
            foreach (var line in status.Values)
                s.Append(line).Append('\n');
            s.Append("<color=grey>--------</color>\n");
            foreach (var e in log)
                s.Append(e.Count > 1 ? $"{e.Line} (x{e.Count})" : e.Line).Append('\n');
        }
        text.text = s.ToString();
    }
}
