using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// Debug console on the left controller, above the hand menu: the right controller's live input, status lines
/// scripts post with [Status], and the latest Unity log lines. The hand menu shows and hides it (it starts
/// hidden); holding the left menu button and moving the left stick up or down changes the text size.
///
/// An overlay layer (ZrLayerCanvas) in front of the panels, so it doesn't vanish behind the panel being debugged.
public class ZrConsole : MonoBehaviour
{
    // In front of the panels' layers and the pointer (ZrPointer, ZrStream): smaller depths are composited in front.
    public const int CompositionDepth = 0;
    const int Lines = 18;
    const int TextureWidth = 1024, TextureHeight = 640;
    const int MinFont = 12, MaxFont = 48;
    const float Width = 0.3f; // m
    // Text size change at full stick deflection while the menu button is held.
    const float FontPerSecond = 24f;

    struct Entry
    {
        public string Line;
        public int Count;
    }

    static readonly object logLock = new object();
    static readonly List<Entry> log = new List<Entry>();
    static readonly SortedDictionary<string, string> status = new SortedDictionary<string, string>();

    static ZrConsole instance;
    ZrLayerCanvas layer;
    Text text;
    float fontSize = 22;

    /// The stick changed the text size during the current or last press of the menu button, so releasing it
    /// shouldn't open or close the hand menu.
    public static bool SizedThisPress { get; private set; }

    public static bool Shown
    {
        get => instance != null && instance.layer != null && instance.layer.Visible;
        set
        {
            if (instance != null && instance.layer != null)
                instance.layer.Visible = value;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        Application.logMessageReceivedThreaded += OnLog;
        instance = new GameObject("zr console").AddComponent<ZrConsole>();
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
        var rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            Debug.LogWarning("zr: console has no OVRCameraRig to attach to");
            enabled = false;
            return;
        }

        layer = new ZrLayerCanvas("zr console", 0, TextureWidth, TextureHeight, CompositionDepth,
            new Color(0.05f, 0.05f, 0.08f, 1), rig.leftControllerAnchor);
        var rect = layer.Add("text");
        text = ZrLayerCanvas.Label(rect, (int)fontSize);
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(16, 12);
        rect.offsetMax = new Vector2(-16, -12);

        // Tilted back toward the eyes like a wrist display, directly above the hand menu in the same plane.
        var tilt = Quaternion.Euler(45, 0, 0);
        float height = Width * TextureHeight / TextureWidth;
        float above = ZrHandMenu.Height / 2 + 0.01f + height / 2;
        layer.Quad.localRotation = tilt;
        layer.Quad.localPosition = ZrHandMenu.Position + tilt * Vector3.up * above;
        layer.Quad.localScale = new Vector3(Width, height, 1);
        Debug.Log("zr: console ready (hand menu: Console; hold left menu button + left stick for text size)");
    }

    void Update()
    {
        const OVRInput.Controller left = OVRInput.Controller.LTouch;
        if (OVRInput.GetDown(OVRInput.Button.Start, left))
            SizedThisPress = false;
        if (OVRInput.Get(OVRInput.Button.Start, left))
        {
            float y = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, left).y;
            if (layer.Visible && Mathf.Abs(y) > 0.2f)
            {
                fontSize = Mathf.Clamp(fontSize + y * FontPerSecond * Time.deltaTime, MinFont, MaxFont);
                text.fontSize = (int)fontSize;
                SizedThisPress = true;
            }
        }
        if (!layer.Visible)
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
