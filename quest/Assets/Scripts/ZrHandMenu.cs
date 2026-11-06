using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// The hand menu (its pages: ZrMenuPages). With the left controller it sits above the controller and opens with a
/// tap on the menu button. With the left hand it floats above the wrist: the watch pose (Hands, WatchPose) brings
/// it up and it goes once the pose is broken, or Meta's left-palm pinch toggles it and it stays (spec: Hands and
/// Wrist Hub, slice 2). Rows are picked with the right ray and trigger or pinch (ZrInput), or poked with the right
/// index fingertip or the right controller's tip (Hands, Poke). Long lists scroll with the right stick or a middle
/// pinch while the ray is on the menu.
///
/// Drawn in the scene (a world-space canvas over an opaque plate), not as a compositor layer, so a hand in front
/// covers it and a finger pushed through a row disappears into it (spec: Fit to zr). The panels are underlays, so
/// it shows in front of them. While the ray is on it or a fingertip is near it, panels behind get no input
/// ([Covers], [TakesRight]).
public class ZrHandMenu : MonoBehaviour
{
    public const int CompositionDepth = ZrPointer.CompositionDepth + 1;
    /// Where the menu's centre sits on the left controller, tilted back toward the eyes; the console goes above it.
    public static readonly Vector3 Position = new Vector3(0, 0.09f, 0.06f);
    public const float Width = 0.24f;
    // Rows at Meta's smallest recommended touch target (spec: Layout), and a margin round them.
    const float RowHeight = 0.024f, Pad = 0.012f;
    const int MaxRows = 10;
    public const float Height = MaxRows * RowHeight + 2 * Pad;
    // The plate is this far behind the rows' surface, so a row pushed in sinks up to the press depth and stays in
    // front of it.
    const float PlateBehind = 0.012f;
    // Text 9 mm, a 6.3 mm cap height: the spec's least at ~0.4 m (H6). Characters of "app — title" that fit.
    const float FontSize = 0.009f;
    const int MaxLabel = 44;
    // Metres per canvas unit: fonts rasterise at their size in units, so this keeps glyphs ~45 px tall.
    const float CanvasScale = 0.0002f;
    // With the hand: the menu's bottom edge this far above the wrist, and how quickly it follows (seconds).
    const float AboveWrist = 0.05f;
    // List rows scrolled per second at full stick deflection.
    const float RowsPerSecond = 12f;

    static ZrHandMenu instance;

    OVRCameraRig rig;
    ZrMenuPages pages;
    Transform root;
    Material plate;
    readonly List<RectTransform> rowRects = new List<RectTransform>();
    readonly List<Image> rowBackgrounds = new List<Image>();
    readonly List<Text> rowTexts = new List<Text>();
    List<ZrMenuPages.Row> rows = new List<ZrMenuPages.Row>();

    bool open, onController = true;
    // Opened with the menu button: stays until the button again, whatever the wrist does.
    bool pinned;
    readonly WatchPose watch = new WatchPose();
    readonly Poke poke = new Poke();
    bool tipNear;
    // W3: where the menu was when it began holding still for the tip, and when the last poke pressed.
    bool holding;
    Vector3 heldAt;
    float lastPoke = -1;
    // Why the menu didn't follow the wrist, logged as it changes: held for the tip, or the left hand lost or Low
    // (covered by the right hand, the user saw it stick, 2026-11-06); and the wrist's jumps while it follows.
    string followState = "";
    Vector3 lastWrist;
    readonly OneEuro follow = new OneEuro(Hands.FollowMinCutoff, Hands.FollowBeta);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr hand menu").AddComponent<ZrHandMenu>();

    /// Whether the ray hits the open menu, which then takes it from any panel behind.
    public static bool Covers(Ray ray) => instance != null && ZrInput.HasRay && instance.Hit(ray, out _, out _);

    /// The right fingertip is near the open menu: the right hand is poking it, so it isn't pointing at panels, and
    /// a pointing hand's curled fingers aren't a fist grabbing one.
    public static bool TakesRight => instance != null && instance.open && instance.tipNear;

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        var shader = Resources.Load<Shader>("Menu/ZrMenuPlate");
        if (rig == null || shader == null)
        {
            Debug.LogWarning("zr: hand menu has no OVRCameraRig or plate shader");
            enabled = false;
            return;
        }
        pages = new ZrMenuPages(FindFirstObjectByType<ZrDesktop>(), MaxRows, MaxLabel) { Close = () => Open(false) };
        Build(shader);
        Attach(true);
        root.gameObject.SetActive(false);
    }

    void Build(Shader shader)
    {
        root = new GameObject("zr hand menu view").transform;
        var back = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(back.GetComponent<Collider>());
        back.name = "plate";
        back.transform.SetParent(root, false);
        back.transform.localPosition = new Vector3(0, 0, PlateBehind);
        back.transform.localScale = new Vector3(Width, Height, 1);
        var r = back.GetComponent<MeshRenderer>();
        r.sharedMaterial = plate = new Material(shader);
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;

        var canvasObject = new GameObject("rows", typeof(RectTransform));
        canvasObject.transform.SetParent(root, false);
        var canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvasObject.transform.localScale = Vector3.one * CanvasScale;
        ((RectTransform)canvasObject.transform).sizeDelta = new Vector2(Width, Height) / CanvasScale;
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        for (int i = 0; i < MaxRows; i++)
        {
            var row = new GameObject($"row {i}", typeof(RectTransform)).GetComponent<RectTransform>();
            row.SetParent(canvasObject.transform, false);
            // 1 mm apart, so neighbouring rows read as separate buttons.
            row.sizeDelta = new Vector2(Width - 2 * Pad, RowHeight - 0.001f) / CanvasScale;
            row.localPosition = new Vector3(0, RowY(i), 0) / CanvasScale;
            var background = row.gameObject.AddComponent<Image>();
            background.raycastTarget = false;
            var label = new GameObject("label", typeof(RectTransform)).GetComponent<RectTransform>();
            label.SetParent(row, false);
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.offsetMin = new Vector2(0.006f / CanvasScale, 0);
            label.offsetMax = new Vector2(-0.006f / CanvasScale, 0);
            // A hair in front of its background (toward the user is -z).
            label.localPosition = new Vector3(label.localPosition.x, label.localPosition.y, -0.001f / CanvasScale);
            var text = label.gameObject.AddComponent<Text>();
            text.font = font;
            text.fontSize = Mathf.RoundToInt(FontSize / CanvasScale);
            text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.raycastTarget = false;
            rowRects.Add(row);
            rowBackgrounds.Add(background);
            rowTexts.Add(text);
        }
    }

    // Row i's centre, menu-local metres from the menu's centre.
    static float RowY(int i) => Height / 2 - Pad - (i + 0.5f) * RowHeight;

    /// On the left controller, or loose in the world to follow the left wrist.
    void Attach(bool controller)
    {
        onController = controller;
        follow.Reset();
        if (controller)
        {
            root.SetParent(rig.leftControllerAnchor, false);
            root.localPosition = Position;
            root.localRotation = Quaternion.Euler(45, 0, 0);
        }
        else
            root.SetParent(null, true);
    }

    void Update()
    {
        bool controller = OVRInput.IsControllerConnected(OVRInput.Controller.LTouch);
        if (controller != onController)
        {
            Open(false);
            Attach(controller);
        }
        tipNear = false;
        bool hasTip = ZrInput.RightTip(out Vector3 tip);
        Vector3 local = hasTip ? root.InverseTransformPoint(tip) : default;
        if (open && hasTip)
            tipNear = Near(local, Hands.WatchKeepNear);

        // With hands, Meta's left-palm pinch sends Start, as the menu button does on the controller.
        const OVRInput.Controller left = OVRInput.Controller.LTouch | OVRInput.Controller.LHand;
        // Holding the button with the stick sizes the console's text instead.
        if (OVRInput.GetUp(OVRInput.Button.Start, left) && !ZrConsole.SizedThisPress)
        {
            Open(!open);
            pinned = open;
        }
        if (!controller)
            Watch();
        if (!open)
            return;
        if (!onController)
        {
            // Only for a tip over the rows: a right hand resting beside the menu held it in place.
            bool still = hasTip && Mathf.Abs(local.z) < Hands.PokeHoldStill && Mathf.Abs(local.x) < Width / 2 &&
                Mathf.Abs(local.y) < Height / 2;
            if (still && !holding)
                heldAt = root.position;
            holding = still;
            Follow(still);
        }

        var ray = ZrInput.Ray;
        bool on = Hit(ray, out Vector3 point, out int rayRow);
        if (on)
        {
            // The ray on the menu leaves every panel, so the stick (or a hand's middle-pinch scroll, a row a
            // notch) isn't scrolling a window meanwhile.
            pages.Scroll -= ZrInput.Stick.y * RowsPerSecond * Time.deltaTime + ZrInput.Scroll / 120f;
            // No dot with a hand: the menu is poked, and the pinch ray's dot over the rows distracted (the user's call,
            // 2026-11-06). The hovered row's highlight still shows where the ray is.
            if (!ZrInput.IsHand)
                ZrPointer.Show(point, root.rotation, Vector3.Distance(ray.origin, point));
        }
        rows = pages.Build();

        // A poke: the tip's depth in front of the rows' surface (+z is away from the user), and the row under it.
        int pressed = poke.Update(hasTip, -local.z, hasTip ? RowAt(local) : -1);
        if (pressed >= 0 && rows[pressed].Action != null)
        {
            ZrInput.Tick();
            // W3: a double press is a second press too soon after one to be a new reach; the menu must not have
            // moved under the finger since it began holding still for it.
            string moved = holding ? $"{Vector3.Distance(root.position, heldAt) * 1000:F1} mm" : "not held";
            string after = lastPoke >= 0 ? $"{(Time.time - lastPoke) * 1000:F0} ms" : "first";
            lastPoke = Time.time;
            string slid = poke.Under != pressed ? $", slid to row {poke.Under}" : "";
            Debug.Log($"zr: poke row {pressed} \"{rows[pressed].Label}\" after {after}, menu moved {moved}{slid}");
            rows[pressed].Action();
        }
        int hovered = poke.Hovered >= 0 ? poke.Hovered : on ? rayRow : -1;
        if (hovered >= rows.Count || (hovered >= 0 && !rows[hovered].Active))
            hovered = -1;
        if (hovered >= 0)
        {
            rows[hovered].Hover?.Invoke();
            if (on && hovered == rayRow && rows[hovered].Action != null && ZrInput.Pressed)
                rows[hovered].Action();
        }
        pages.Tick();
        Draw(hovered);
    }

    /// The watch pose shows the menu and breaking it hides it, unless the menu button opened it.
    void Watch()
    {
        if (pinned)
            return;
        bool tracked = ZrInput.LeftWrist(out Vector3 wrist, out Vector3 back, out float curl, out bool confident);
        Transform head = rig.centerEyeAnchor;
        // While the menu is up, any tracking keeps the pose: it often drops to Low there.
        bool good = tracked && (confident || watch.Shown);
        bool shown = watch.Update(good, N(head.position), N(head.forward), N(wrist), N(back),
            curl >= Hands.FistCurl, tipNear, Time.time);
        if (watch.ShownAfter >= 0)
            // Spec W1, from the pose's start; the frame it is drawn in comes on top.
            Debug.Log($"zr: watch pose, menu shown {watch.ShownAfter * 1000:F0} ms after the pose began, wrist " +
                $"{Mathf.Asin((wrist - head.position).normalized.y) * Mathf.Rad2Deg:F0} deg from the horizon, " +
                $"{Vector3.Angle(head.forward, wrist - head.position):F0} deg off gaze, curl {curl:F0}");
        if (shown != open)
        {
            Open(shown);
            if (!shown)
                Debug.Log("zr: watch pose broken, menu hidden");
        }
    }

    static System.Numerics.Vector3 N(Vector3 v) => new System.Numerics.Vector3(v.x, v.y, v.z);

    /// Above the wrist, turned to the eyes and upright, smoothed against tracking jitter; held still while the
    /// fingertip is about to poke it.
    void Follow(bool holdStill)
    {
        bool tracked = ZrInput.LeftWrist(out Vector3 wrist, out _, out _, out bool confident);
        string state = holdStill ? "held for the tip" : !tracked ? "left hand lost" : confident ? "following" : "following, left hand Low";
        if (state != followState)
            Debug.Log($"zr: menu {state}");
        // Only from a frame it followed in too: across a hide or a hold the wrist has simply moved.
        bool followed = followState.StartsWith("following");
        followState = state;
        if (followed && state.StartsWith("following") && Vector3.Distance(wrist, lastWrist) > 0.03f)
            Debug.Log($"zr: menu wrist jumped {Vector3.Distance(wrist, lastWrist) * 100:F1} cm in a frame{(confident ? "" : " (Low)")}");
        if (tracked)
            lastWrist = wrist;
        if (holdStill || !tracked)
            return;
        Vector3 target = wrist + Vector3.up * (AboveWrist + Height / 2);
        var f = follow.Filter(N(target), Time.time);
        Vector3 at = new Vector3(f.X, f.Y, f.Z);
        Vector3 away = at - rig.centerEyeAnchor.position;
        root.SetPositionAndRotation(at, Quaternion.LookRotation(away, Vector3.up));
    }

    /// Opening always starts on the main page.
    void Open(bool on)
    {
        if (!on)
        {
            pinned = false;
            watch.Hide();
        }
        open = on;
        follow.Reset();
        followState = "";
        root.gameObject.SetActive(on);
        pages.Go(ZrMenuPages.Page.Main);
    }

    void Draw(int hovered)
    {
        plate.SetColor("_Color", ZrTheme.Background);
        for (int i = 0; i < MaxRows; i++)
        {
            bool shown = i < rows.Count;
            rowTexts[i].text = shown ? rows[i].Label : "";
            rowTexts[i].color = shown && rows[i].Active ? ZrTheme.Text : ZrTheme.Dim;
            // Only rows that do something look like buttons.
            rowBackgrounds[i].color = i == hovered ? ZrTheme.Hover : shown && rows[i].Active ? ZrTheme.Raised : ZrTheme.Background;
            // A poked row sinks with the finger, up to the press depth: the feedback a hand gets instead of haptics.
            float sink = i == poke.Down ? Mathf.Min(poke.Depth, Hands.PokePress) : 0;
            rowRects[i].localPosition = new Vector3(0, RowY(i), sink) / CanvasScale;
        }
    }

    /// The row a menu-local point is over, or -1.
    int RowAt(Vector3 p)
    {
        if (Mathf.Abs(p.x) > Width / 2 - Pad)
            return -1;
        float y = Height / 2 - Pad - p.y;
        int row = y >= 0 ? (int)(y / RowHeight) : -1;
        return row < rows.Count ? row : -1;
    }

    /// Within `distance` of the menu's surface, over it or just off its edge.
    static bool Near(Vector3 p, float distance) =>
        Mathf.Abs(p.z) < distance && Mathf.Abs(p.x) < Width / 2 + distance && Mathf.Abs(p.y) < Height / 2 + distance;

    /// Where the ray meets the open menu, and the row there.
    bool Hit(Ray ray, out Vector3 point, out int row)
    {
        point = default;
        row = -1;
        if (root == null || !open)
            return false;
        if (!new Plane(root.forward, root.position).Raycast(ray, out float distance))
            return false;
        point = ray.GetPoint(distance);
        Vector3 p = root.InverseTransformPoint(point);
        if (Mathf.Abs(p.x) > Width / 2 || Mathf.Abs(p.y) > Height / 2)
            return false;
        row = RowAt(p);
        return true;
    }
}
