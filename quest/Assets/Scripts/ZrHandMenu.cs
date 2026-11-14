using System.Collections;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.UI;

/// The hand menu, drawn as the wrist hub (spec: Hands and Wrist Hub, Wrist hub): an icon ring picks a page
/// (ZrMenuPages) for the list panel on the left, a clock in the centre, status and media tiles on the right and the
/// newest notification above. With the left controller it sits above the controller and opens with a tap on the
/// menu button. With the left hand it floats over the palm: the palm pose (Hands, PalmPose) brings it up and it
/// goes once the pose is broken, or Meta's left-palm pinch toggles it and it stays. Buttons are picked with the
/// right ray and trigger or pinch (ZrInput), or poked with the right index fingertip or the right controller's tip
/// (Hands, Poke). The list scrolls with the right stick or a middle pinch while the ray is on it, or a finger
/// flicked up or down in front of it (Hands, Flick).
///
/// Drawn in the scene, not as a compositor layer, so a hand in front covers it and a finger pushed through a button
/// disappears into it (spec: Fit to zr). Its glass is see-through over the panels (underlays) behind it. While the ray
/// is on it or a fingertip is near it, panels behind get no input ([Covers], [TakesRight]).
public class ZrHandMenu : MonoBehaviour
{
    public const int CompositionDepth = ZrPointer.CompositionDepth + 1;
    /// Where the hub's centre sits on the left controller, tilted back toward the eyes, and its height, for the
    /// console above it.
    public static readonly Vector3 Position = new Vector3(0, 0.12f, 0.06f);
    public const float Height = 0.25f;

    // Hub-local metres from its centre, +x right, +y up, -z toward the user (spec: Layout). Rows and buttons at
    // least Meta's smallest recommended touch target, 0.024 m.
    const float RowHeight = 0.024f, Pad = 0.008f;
    const int MaxRows = 6;
    // The list is wider than the spec's 0.12 m: at the spec's text size that fit 20 characters of "app — title".
    static readonly Vector2 ListAt = new Vector2(-0.19f, 0), ListSize = new Vector2(0.15f, MaxRows * RowHeight + 2 * Pad);
    const float ListYaw = -20, TileYaw = 15;
    // The ring: six discs evenly across, on an ellipse bowing toward the user. The spec's 0.10 m circle over
    // +-50 deg put the outer discs closer than their size, overlapping as seen from the front.
    const float RingY = -0.03f, RingStep = 0.036f, RingWide = 0.12f, RingDeep = 0.06f, Disc = 0.032f;
    static readonly Vector2 CentreAt = new Vector2(0, 0.04f);
    static readonly Vector2 StatusAt = new Vector2(0.18f, 0.06f), MediaAt = new Vector2(0.18f, -0.03f), TileSize = new Vector2(0.12f, 0.07f);
    // iris's tile under the media one: calls her out of the core and sends her back (avatar spec, Behaviour).
    static readonly Vector2 IrisAt = new Vector2(0.18f, -0.095f), IrisSize = new Vector2(0.12f, 0.035f);
    // Taller than the spec's 0.07 m, for its gauges with their labels and the Wi-Fi line under them.
    static readonly Vector2 StatusSize = new Vector2(0.12f, 0.08f);
    static readonly Vector2 ToastAt = new Vector2(0, 0.11f), ToastSize = new Vector2(0.14f, 0.03f);
    // Buttons stand this far in front of their plate, so one pushed in sinks up to the press depth.
    const float Raise = 0.003f;
    // Text 9 mm, a 6.3 mm cap height: the spec's least at ~0.4 m (H6). The clock larger.
    const float FontSize = 0.009f, ClockSize = 0.022f, IconSize = 0.016f;
    // A level's − and +: their sign's size, and the gap between them and the row they stand either side of.
    const float SideSize = 0.013f, SideGap = 0.003f;
    const int MaxLabel = 28;
    // Metres per canvas unit: fonts rasterise at their size in units, so this keeps glyphs ~45 px tall.
    const float CanvasScale = 0.0002f;
    // With the hand: the hub's centre from the wrist, in the level frame looking from the neck to the wrist (right,
    // up, forward, m), so it moves with the arm and not with the head: in the head's own facing, as it first was, a
    // head turn swung it round the wrist, 6 cm for 10 deg (the user's call, 2026-11-06). The neck, a pivot the head
    // turns about, rather than the eyes, which move as it turns. Where the user held a fingertip for it
    // (2026-11-06): 38 cm from the eyes, 16 deg below the horizon, nearly straight ahead, with the palm-up wrist
    // 56 cm away, 55 deg below, so 46 deg left of straight ahead from the neck. Over the back of the wrist, as the
    // spec had it, the right hand poking the hub covered the left from the headset's cameras and the hub shook.
    static readonly Vector3 FromWrist = new Vector3(0.318f, 0.355f, -0.059f);
    // The neck from the eyes, in the head's frame.
    static readonly Vector3 Neck = new Vector3(0, -0.075f, -0.08f);
    // The user's own size and place for it, set in VR (Settings › Hub) and kept on the headset, like the theme. A
    // place kept in the head's frame (OldPlacePref) is carried over to the neck's the first time the hub follows.
    const string ScalePref = "zr.hub.scale", PlacePref = "zr.hub.at", OldPlacePref = "zr.hub.place";
    const float ScaleStep = 0.1f, ScaleMin = 0.5f, ScaleMax = 1.5f;
    // Within this box round the hub (hub-local) the right fingertip is the hub's: it holds the hub still, and the
    // pose's dismissal waits.
    static readonly Vector3 NearLow = new Vector3(-0.29f, -0.11f, -0.13f), NearHigh = new Vector3(0.26f, 0.15f, 0.04f);
    // List rows scrolled per second at full stick deflection.
    const float RowsPerSecond = 12f;
    // Cards (zr/HubCard): glass see-through enough to show what is behind, dark enough to read text on; the quad
    // reaches this far past the card for its glints' glare.
    const float GlassAlpha = 0.72f, HaloMargin = 0.005f;
    // The light (spec: Visual style, after the concept): the funnel's width at the device's face (m), segments
    // round it; how brightly each part glows.
    const float ConeFoot = 0.005f, ConeGlow = 0.44f, GaugeGlow = 1f;
    const float BeamWidth = 0.004f, BeamGlow = 0.9f, FlareSize = 0.05f, FlareGlow = 0.9f;
    // The funnel takes in the whole hub and fades out above it (the user's calls, 2026-11-06: ending under the
    // ring, it read as a round plane everything stood on; then 20% larger, 20% fainter). Wherever the hub is from
    // the wrist: it is this wide (half, x and z) at the cards' lowest edge, ConeLow, and goes on widening to
    // ConeTopY. With a top of fixed width, a hub far to one side stood partly outside it. Hub-local metres.
    static readonly Vector2 ConeAround = new Vector2(0.3f, 0.12f);
    const float ConeLow = -0.09f, ConeTopY = 0.16f;
    // Dust in the air round it, lit where the funnel takes it in (zr/HubEmbers). Each speck lives Epochs x
    // EpochSeconds at a place in the funnel as it was when the speck appeared, so nearly all are in the light: a
    // lattice filling a box round the funnel took 12,000 for this density, 24k triangles (W5, 2026-11-06).
    const int Embers = 1500, Epochs = 8;
    const float EmberSize = 0.004f, EmberGlow = 1f, EpochSeconds = 0.5f;
    const int ConeSegments = 48;

    // Ring discs: their icon (Noto Sans Symbols 2) and the page each opens.
    static readonly (string Icon, ZrMenuPages.Page Page)[] Ring =
    {
        ("▣", ZrMenuPages.Page.Windows), ("▦", ZrMenuPages.Page.Apps), ("✉", ZrMenuPages.Page.Notifications),
        ("♫", ZrMenuPages.Page.Sound), ("⇆", ZrMenuPages.Page.Connections), ("⚙", ZrMenuPages.Page.Settings),
    };

    static ZrHandMenu instance;

    /// Something poked or pointed at: a rectangle on a surface, its face `Z` in front of it (toward the user).
    class Button
    {
        public Transform Surface;
        public Vector2 At, Size;
        public float Z;
        public Transform Quad;
        public Material Shape;
        public Text Label;
        public System.Action Action;
        public bool Shown, Active, Selected;
    }

    OVRCameraRig rig;
    ZrMenuPages pages;
    ZrDesktop desktop;
    Transform root, list;
    Shader shapeShader;
    Material textMaterial;
    Font font, icons;
    readonly List<Button> buttons = new List<Button>();
    // The plates behind: they take the ray, and are drawn as glass.
    readonly List<Button> plates = new List<Button>();
    Button[] rowButtons, ringButtons, mediaButtons;
    // A level's − and + at the ends of its row (Sound in VR), hidden on other rows.
    Button[] minusButtons, plusButtons;
    Button toast, iris;
    ZrAvatar avatar;
    Text clock, date, wifiLine, media;
    Text[] gaugeValues, gaugeLabels;
    Material[] gauges;
    // The light: the cone (in world space, rebuilt each frame between the device and the ring) and everything
    // else, which turns or fades with the hub.
    Shader glowShader;
    Mesh cone, beam, flare;
    Material embers;
    GameObject embersObject;
    // The funnel per epoch, for the specks born in it (foot, axis, top x and z each), and the epoch last kept.
    readonly Vector4[] dustFrames = new Vector4[Epochs * 4];
    int dustEpoch;
    bool freshDust;
    bool oldPlace;
    int cards;
    Vector3[] coneVertices, beamVertices = new Vector3[4], flareVertices = new Vector3[4];
    GameObject coneObject, beamObject, flareObject;
    Transform ringSurface;
    readonly List<(Material Material, float Glow)> glowLevels = new List<(Material, float)>();
    Text[] badges;
    List<ZrMenuPages.Row> rows = new List<ZrMenuPages.Row>();

    bool open, onController = true;
    // Opened with the menu button: stays until the button again, whatever the wrist does.
    bool pinned;
    readonly PalmPose palm = new PalmPose();
    readonly Poke poke = new Poke();
    readonly Flick flick = new Flick();
    bool tipNear;
    // W3: where the hub was when it began holding still for the tip, and when the last poke pressed.
    bool holding;
    Vector3 heldAt;
    float lastPoke = -1;
    // Why the hub didn't follow the wrist, logged as it changes: held for the tip, or the left hand lost or Low
    // (covered by the right hand, the user saw it stick, 2026-11-06); and the wrist's jumps while it follows.
    string followState = "";
    Vector3 lastWrist;
    string lastBreak = "";
    float scale = 1;
    Vector3 offset = FromWrist;
    // Settings › Hub › Move: the next pinch drags the hub, and letting go places it.
    bool moving, dragging;
    Vector3 dragFrom, offsetFrom;
    readonly OneEuro follow = new OneEuro(Hands.FollowMinCutoff, Hands.FollowBeta);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr hand menu").AddComponent<ZrHandMenu>();

    /// Whether the ray hits the open hub, which then takes it from any panel behind.
    public static bool Covers(Ray ray) => instance != null && ZrInput.HasRay && instance.open && instance.HitPlate(ray);

    /// The right fingertip is near the open hub: the right hand is poking it, so it isn't pointing at panels, and
    /// a pointing hand's curled fingers aren't a fist grabbing one.
    public static bool TakesRight => instance != null && instance.open && (instance.tipNear || instance.moving);

    /// The hub's size, 1 as designed (Settings › Hub).
    public static float Scale => instance != null ? instance.scale : 1;
    public static bool Moving => instance != null && instance.moving;

    /// Larger or smaller by `steps` of ScaleStep, kept.
    public static void Resize(int steps)
    {
        if (instance == null)
            return;
        instance.scale = Mathf.Clamp(Mathf.Round((instance.scale + steps * ScaleStep) * 10) / 10, ScaleMin, ScaleMax);
        instance.root.localScale = Vector3.one * instance.scale;
        PlayerPrefs.SetFloat(ScalePref, instance.scale);
        PlayerPrefs.Save();
    }

    /// The next pinch and drag moves the hub (with the hand; on the controller it stays where it is).
    public static void Move()
    {
        if (instance != null && !instance.onController)
            (instance.moving, instance.dragging) = (true, false);
    }

    /// Back to the designed size and place.
    public static void ResetPlace()
    {
        if (instance == null)
            return;
        instance.offset = FromWrist;
        instance.oldPlace = false;
        PlayerPrefs.DeleteKey(PlacePref);
        PlayerPrefs.DeleteKey(OldPlacePref);
        Resize(Mathf.RoundToInt((1 - instance.scale) / ScaleStep));
    }

    void Start()
    {
        rig = FindFirstObjectByType<OVRCameraRig>();
        shapeShader = Resources.Load<Shader>("Menu/ZrHubCard");
        glowShader = Resources.Load<Shader>("Menu/ZrHubGlow");
        var embersShader = Resources.Load<Shader>("Menu/ZrHubEmbers");
        icons = Resources.Load<Font>("Menu/NotoSansSymbols2-Regular");
        if (rig == null || shapeShader == null || glowShader == null || embersShader == null || icons == null)
        {
            Debug.LogWarning("zr: hand menu has no OVRCameraRig, shaders or icon font");
            enabled = false;
            return;
        }
        desktop = FindFirstObjectByType<ZrDesktop>();
        pages = new ZrMenuPages(desktop, MaxRows, MaxLabel) { Close = () => Open(false) };
        Build();
        BuildLight(embersShader);
        scale = PlayerPrefs.GetFloat(ScalePref, 1);
        root.localScale = Vector3.one * scale;
        oldPlace = !PlayerPrefs.HasKey(PlacePref) && PlayerPrefs.HasKey(OldPlacePref);
        string place = oldPlace ? OldPlacePref : PlacePref;
        if (PlayerPrefs.HasKey(place))
        {
            var f = PlayerPrefs.GetString(place).Split(' ');
            if (f.Length == 3 && float.TryParse(f[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
                float.TryParse(f[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y) &&
                float.TryParse(f[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                offset = new Vector3(x, y, z);
        }
        Attach(true);
        root.gameObject.SetActive(false);
        StartCoroutine(Warm());
    }

    // The hub's first draw builds its shaders' pipelines and the fonts' glyphs: the first opening stalled 0.6 s
    // (W5, 2026-11-06). So it is drawn for two frames at the start, too small to see.
    IEnumerator Warm()
    {
        yield return null;
        Transform eye = rig.centerEyeAnchor;
        root.SetPositionAndRotation(eye.position + eye.forward * 0.5f, eye.rotation);
        root.localScale = Vector3.one * 1e-4f;
        var lights = new[] { coneObject, beamObject, flareObject, embersObject };
        foreach (var o in lights)
        {
            o.transform.position = root.position;
            o.SetActive(true);
        }
        root.gameObject.SetActive(true);
        rows = pages.Build();
        Fill();
        Draw(-1);
        yield return null;
        yield return null;
        foreach (var o in lights)
        {
            o.SetActive(false);
            o.transform.position = Vector3.zero;
        }
        root.localScale = Vector3.one * scale;
        root.gameObject.SetActive(open);
        Debug.Log("zr: hub drawn once, hidden, to build its shaders");
    }

    void Build()
    {
        root = new GameObject("zr hand menu view").transform;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        textMaterial = new Material(UnityEngine.Canvas.GetDefaultCanvasMaterial());

        list = Surface("list", ListAt, 0, ListYaw);
        var listCanvas = Canvas(list, ListSize);
        Plate(list, Vector2.zero, ListSize, true);
        rowButtons = new Button[MaxRows];
        minusButtons = new Button[MaxRows];
        plusButtons = new Button[MaxRows];
        for (int i = 0; i < MaxRows; i++)
        {
            var b = rowButtons[i] = Add(list, new Vector2(0, RowY(i)), new Vector2(ListSize.x - 2 * Pad, RowHeight - 0.002f), Raise);
            b.Label = Label(listCanvas, b, FontSize, TextAnchor.MiddleLeft, 0.006f);
            float side = RowHeight - 0.002f, end = (ListSize.x - 2 * Pad - side) / 2;
            for (int s = 0; s < 2; s++)
            {
                var e = Add(list, new Vector2(s == 0 ? -end : end, RowY(i)), new Vector2(side, side), Raise);
                e.Label = Label(listCanvas, e, SideSize, TextAnchor.MiddleCenter, 0);
                (s == 0 ? minusButtons : plusButtons)[i] = e;
            }
        }

        var ring = ringSurface = Surface("ring", new Vector2(0, RingY), 0, 0);
        var ringCanvas = Canvas(ring, new Vector2(2 * RingWide + Disc, Disc));
        ringButtons = new Button[Ring.Length];
        badges = new Text[Ring.Length];
        for (int i = 0; i < Ring.Length; i++)
        {
            float x = (i - (Ring.Length - 1) / 2f) * RingStep;
            float z = RingDeep * Mathf.Sqrt(Mathf.Max(0, 1 - x * x / (RingWide * RingWide)));
            var b = ringButtons[i] = Add(ring, new Vector2(x, 0), Vector2.one * Disc, z);
            b.Label = Label(ringCanvas, b, IconSize, TextAnchor.MiddleCenter, 0, icons);
            b.Label.text = Ring[i].Icon;
            var page = Ring[i].Page;
            b.Action = () => pages.Go(page);
            b.Active = true;
            // A count over the disc's upper right (Notifications).
            badges[i] = Text(ringCanvas, new Vector2(x + Disc * 0.45f, Disc * 0.45f), new Vector2(0.03f, 0.012f), -z - 0.002f,
                0.0085f, TextAnchor.MiddleLeft, font);
        }

        var centre = Surface("centre", CentreAt, 0, 0);
        var centreCanvas = Canvas(centre, new Vector2(0.1f, 0.07f));
        clock = Text(centreCanvas, new Vector2(0, 0.008f), new Vector2(0.1f, 0.03f), 0, ClockSize, TextAnchor.MiddleCenter, font);
        date = Text(centreCanvas, new Vector2(0, -0.016f), new Vector2(0.1f, 0.014f), 0, FontSize, TextAnchor.MiddleCenter, font);

        // Gauge rings for battery, volume and the link, their number inside and name under, the Wi-Fi line below.
        var statusTile = Surface("status", StatusAt, 0, TileYaw);
        var statusCanvas = Canvas(statusTile, StatusSize);
        Plate(statusTile, Vector2.zero, StatusSize, true);
        gauges = new Material[3];
        gaugeValues = new Text[3];
        gaugeLabels = new Text[3];
        for (int i = 0; i < 3; i++)
        {
            var at = new Vector2((i - 1) * 0.038f, 0.012f);
            var g = Loop(statusTile, "gauge", 0.74f, 1);
            g.localPosition = new Vector3(at.x, at.y, -0.001f);
            g.localScale = Vector3.one * 0.015f;
            gauges[i] = Glow(g, GaugeGlow, true);
            gaugeValues[i] = Text(statusCanvas, at, new Vector2(0.03f, 0.012f), -0.002f, 0.0085f, TextAnchor.MiddleCenter, font);
            gaugeLabels[i] = Text(statusCanvas, at - new Vector2(0, 0.025f), new Vector2(0.038f, 0.011f), -0.001f, 0.0075f, TextAnchor.MiddleCenter, font);
        }
        wifiLine = Text(statusCanvas, new Vector2(0, -0.03f), new Vector2(StatusSize.x - 0.012f, 0.011f), -0.001f, 0.0085f, TextAnchor.MiddleCenter, font);

        var mediaTile = Surface("media", MediaAt, 0, TileYaw);
        var mediaCanvas = Canvas(mediaTile, TileSize);
        Plate(mediaTile, Vector2.zero, TileSize, true);
        media = Text(mediaCanvas, new Vector2(0, 0.018f), new Vector2(TileSize.x - 0.012f, 0.014f), -0.001f, 0.0085f, TextAnchor.MiddleLeft, font);
        string[] mediaIcons = { "⏮", "⏯", "⏭" };
        string[] mediaActs = { "previous", "play-pause", "next" };
        mediaButtons = new Button[3];
        for (int i = 0; i < 3; i++)
        {
            var b = mediaButtons[i] = Add(mediaTile, new Vector2((i - 1) * 0.036f, -0.011f), new Vector2(0.032f, 0.028f), Raise);
            b.Label = Label(mediaCanvas, b, IconSize, TextAnchor.MiddleCenter, 0, icons);
            b.Label.text = mediaIcons[i];
            string act = mediaActs[i];
            b.Action = () => desktop?.Act("media", act);
        }

        var irisTile = Surface("iris", IrisAt, 0, TileYaw);
        var irisCanvas = Canvas(irisTile, IrisSize);
        Plate(irisTile, Vector2.zero, IrisSize, false);
        iris = Add(irisTile, Vector2.zero, IrisSize - new Vector2(0.008f, 0.008f), Raise);
        iris.Label = Label(irisCanvas, iris, 0.0085f, TextAnchor.MiddleCenter, 0);
        iris.Action = () => avatar?.Toggle();

        var toastSlot = Surface("toast", ToastAt, 0, 0);
        var toastCanvas = Canvas(toastSlot, ToastSize);
        toast = Add(toastSlot, Vector2.zero, ToastSize, 0);
        toast.Label = Label(toastCanvas, toast, 0.0085f, TextAnchor.MiddleLeft, 0.006f);
        toast.Action = () => pages.Go(ZrMenuPages.Page.Notifications);
    }

    Transform Surface(string name, Vector2 at, float z, float yaw)
    {
        var t = new GameObject(name).transform;
        t.SetParent(root, false);
        t.localPosition = new Vector3(at.x, at.y, z);
        t.localRotation = Quaternion.Euler(0, yaw, 0);
        return t;
    }

    RectTransform Canvas(Transform surface, Vector2 size)
    {
        var o = new GameObject("text", typeof(RectTransform));
        o.transform.SetParent(surface, false);
        var c = o.AddComponent<Canvas>();
        c.renderMode = RenderMode.WorldSpace;
        // Transparent things sort by the distance to their centre, which at an angle put a row's quad in front of
        // its text; by order instead: glass, buttons, text.
        c.sortingOrder = 2;
        o.transform.localScale = Vector3.one * CanvasScale;
        ((RectTransform)o.transform).sizeDelta = size / CanvasScale;
        return (RectTransform)o.transform;
    }

    Text Text(RectTransform canvas, Vector2 at, Vector2 size, float z, float fontSize, TextAnchor anchor, Font f)
    {
        var r = new GameObject("label", typeof(RectTransform)).GetComponent<RectTransform>();
        r.SetParent(canvas, false);
        r.sizeDelta = size / CanvasScale;
        r.localPosition = new Vector3(at.x, at.y, z) / CanvasScale;
        var t = r.gameObject.AddComponent<Text>();
        t.font = f;
        t.material = textMaterial;
        t.fontSize = Mathf.RoundToInt(fontSize / CanvasScale);
        t.alignment = anchor;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    // A row button `width` wide about its centre, its text so aligned; the shape and text follow.
    void Fit(Button b, float width, TextAnchor anchor)
    {
        if (Mathf.Approximately(b.Size.x, width) && b.Label.alignment == anchor)
            return;
        b.Size = new Vector2(width, b.Size.y);
        var quadSize = b.Size + Vector2.one * 2 * HaloMargin;
        b.Quad.localScale = new Vector3(quadSize.x, quadSize.y, 1);
        b.Shape.SetVector("_Size", b.Size);
        b.Shape.SetVector("_Quad", quadSize);
        b.Label.alignment = anchor;
        ((RectTransform)b.Label.transform).sizeDelta = (b.Size - new Vector2(2 * 0.006f, 0)) / CanvasScale;
    }

    // A button's text, a hair in front of it, inset by `inset` either side.
    Text Label(RectTransform canvas, Button b, float fontSize, TextAnchor anchor, float inset, Font f = null) =>
        Text(canvas, b.At, b.Size - new Vector2(2 * inset, 0), -b.Z - 0.001f, fontSize, anchor, f ?? font);

    // A quad at surface-local z (toward the user is -z), drawn in `order` among the hub's transparent things.
    Material ShapeQuad(Transform surface, Vector2 at, Vector2 size, float z, int order, out Transform quad)
    {
        var o = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(o.GetComponent<Collider>());
        o.transform.SetParent(surface, false);
        o.transform.localPosition = new Vector3(at.x, at.y, z);
        var quadSize = size + Vector2.one * 2 * HaloMargin;
        o.transform.localScale = new Vector3(quadSize.x, quadSize.y, 1);
        var r = o.GetComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sortingOrder = order;
        var m = r.sharedMaterial = new Material(shapeShader);
        // Each card's glints their own.
        m.SetFloat("_Seed", cards++);
        m.SetVector("_Size", size);
        m.SetVector("_Quad", quadSize);
        // A disc when square and button-sized, else rounded corners.
        m.SetFloat("_Radius", size.x == size.y ? size.x / 2 : Mathf.Min(0.006f, size.y / 2));
        quad = o.transform;
        return m;
    }

    // A card: glass with a lit edge, and the concept's short mark along the top of a titled one.
    void Plate(Transform surface, Vector2 at, Vector2 size, bool header)
    {
        var b = new Button { Surface = surface, At = at, Size = size, Shown = true };
        b.Shape = ShapeQuad(surface, at, size, 0, 0, out b.Quad);
        b.Shape.SetFloat("_Header", header ? 1 : 0);
        plates.Add(b);
    }

    // A button with its face `raise` in front of the surface.
    Button Add(Transform surface, Vector2 at, Vector2 size, float raise)
    {
        var b = new Button { Surface = surface, At = at, Size = size, Z = raise };
        b.Shape = ShapeQuad(surface, at, size, -raise, 1, out b.Quad);
        buttons.Add(b);
        return b;
    }

    // Row i's centre on the list, from its centre.
    static float RowY(int i) => ListSize.y / 2 - Pad - (i + 0.5f) * RowHeight;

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
            // In the rig's tracking space, as the hands are, so moving the user (a glide, a teleport, arriving in an
            // environment) carries the hub along: loose in the world it stayed behind, and a poke pressed as the user
            // was moved never let go, the tip behind the button, holding the hub there (2026-11-10).
            root.SetParent(rig.trackingSpace, true);
    }

    // Spec W5: what the open hub adds, from Unity's own counts a second after it shows and after it hides.
    ProfilerRecorder draws, triangles;
    float countAt;
    // W5's measurement (`dev.sh hub-ab`): while this file is on the headset, the open hub is drawn and hidden by
    // turns, AbSeconds each, so its cost shows at the same view and pose. Looked for once a second.
    const string AbFile = "hub-ab";
    const float AbSeconds = 5;
    bool abOn, abHidden;
    float abCheck, openedAt = -1, closedAt = -1;

    void OnEnable()
    {
        draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
    }

    void OnDisable()
    {
        draws.Dispose();
        triangles.Dispose();
    }

    void Update()
    {
        if (countAt > 0 && Time.time >= countAt)
        {
            countAt = 0;
            Debug.Log($"zr: render with the hub {(open && !abHidden ? "shown" : "hidden")}: {draws.LastValue} draws, {triangles.LastValue} triangles" +
                (draws.Valid ? "" : " (no draw counter in this build)"));
        }
        if (Time.time >= abCheck)
        {
            abCheck = Time.time + 1;
            abOn = System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, AbFile));
        }
        // Stalls round the hub, with when they came: the first opening once stalled 0.6 s (W5, 2026-11-06).
        if (Time.unscaledDeltaTime > 0.05f && (open || (closedAt >= 0 && Time.time - closedAt < 3)))
            Debug.Log($"zr: a frame took {Time.unscaledDeltaTime * 1000:F0} ms, the hub " +
                (open ? $"open {Time.time - openedAt:F1} s" : $"closed {Time.time - closedAt:F1} s"));
        bool controller = OVRInput.IsControllerConnected(OVRInput.Controller.LTouch);
        if (controller != onController)
        {
            Open(false);
            Attach(controller);
        }
        tipNear = false;
        bool hasTip = ZrInput.RightTip(out Vector3 tip);
        if (open && hasTip)
            tipNear = Inside(root.InverseTransformPoint(tip), NearLow, NearHigh, 0);

        // With hands, Meta's left-palm pinch sends Start, as the menu button does on the controller.
        const OVRInput.Controller left = OVRInput.Controller.LTouch | OVRInput.Controller.LHand;
        // Holding the button with the stick sizes the console's text instead.
        if (OVRInput.GetUp(OVRInput.Button.Start, left) && !ZrConsole.SizedThisPress)
        {
            Open(!open);
            pinned = open;
        }
        if (!controller)
            Palm();
        if (!open)
            return;
        bool hide = abOn && (int)((Time.time - openedAt) / AbSeconds) % 2 == 1;
        if (hide != abHidden)
        {
            abHidden = hide;
            root.gameObject.SetActive(!hide);
            countAt = Time.time + 1;
            Debug.Log($"zr: hub A/B {(hide ? "hidden" : "shown")}");
        }
        if (moving)
        {
            Drag();
            rows = pages.Build();
            Fill();
            Draw(-1);
            Light();
            return;
        }

        // The button under the tip, nearest its surface, and how far in front of it the tip is; the one held down
        // stays the one, wherever the finger slides.
        int under = -1;
        float front = 1;
        if (hasTip)
        {
            if (poke.Down >= 0)
                (under, front) = (poke.Down, Front(buttons[poke.Down], tip, out _));
            else
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (!buttons[i].Shown)
                        continue;
                    float f = Front(buttons[i], tip, out bool over);
                    if (over && f > -2 * Hands.PokePress && Mathf.Abs(f) < Mathf.Abs(front))
                        (under, front) = (i, f);
                }
        }
        if (!onController)
        {
            // Only for a tip just in front of a button: a right hand resting beside the hub held it in place.
            bool still = under >= 0 && front < Hands.PokeHoldStill;
            if (still && !holding)
                heldAt = root.localPosition;
            holding = still;
            Follow(still);
        }

        var ray = ZrInput.Ray;
        int rayButton = RayButton(ray, out Vector3 point, out bool onList);
        if (HitPlate(ray, out Vector3 platePoint))
        {
            // No dot with a hand: the hub is poked, and the pinch ray's dot over it distracted (the user's call,
            // 2026-11-06). The hovered button's highlight still shows where the ray is.
            if (!ZrInput.IsHand)
                ZrPointer.Show(rayButton >= 0 ? point : platePoint, root.rotation, Vector3.Distance(ray.origin, rayButton >= 0 ? point : platePoint));
        }
        // The ray on the list leaves every panel, so the stick (or a hand's middle-pinch scroll, a row a notch)
        // isn't scrolling a window meanwhile.
        if (onList)
            pages.Scroll -= ZrInput.Stick.y * RowsPerSecond * Time.deltaTime + ZrInput.Scroll / 120f;
        float? listFront = null;
        if (hasTip)
        {
            Vector3 l = list.InverseTransformPoint(tip);
            if (Mathf.Abs(l.x) < ListSize.x / 2 && Mathf.Abs(l.y) < ListSize.y / 2)
                listFront = (-l.z - Raise) * list.lossyScale.x;
        }
        float metres = root.lossyScale.x;
        pages.Scroll += flick.Update(listFront, hasTip ? list.InverseTransformPoint(tip).y * metres : 0, Time.deltaTime) / (RowHeight * metres);

        rows = pages.Build();
        Fill();

        int pressed = poke.Update(hasTip, front, under);
        if (pressed >= 0 && buttons[pressed].Active && buttons[pressed].Action != null)
        {
            ZrInput.Tick();
            // W3: a double press is a second press too soon after one to be a new reach; the hub must not have
            // moved under the finger since it began holding still for it.
            string moved = holding ? $"{Vector3.Distance(root.localPosition, heldAt) * 1000:F1} mm" : "not held";
            string after = lastPoke >= 0 ? $"{(Time.time - lastPoke) * 1000:F0} ms" : "first";
            lastPoke = Time.time;
            string slid = poke.Under != pressed ? $", slid to {poke.Under}" : "";
            Debug.Log($"zr: poke {Name(pressed)} \"{buttons[pressed].Label.text}\" after {after}, hub moved {moved}{slid}");
            buttons[pressed].Action();
        }
        int hovered = poke.Hovered >= 0 ? poke.Hovered : rayButton;
        if (hovered >= 0 && !buttons[hovered].Active)
            hovered = -1;
        int row = System.Array.IndexOf(rowButtons, hovered >= 0 ? buttons[hovered] : null);
        if (row >= 0)
            rows[row].Hover?.Invoke();
        if (hovered >= 0 && hovered == rayButton && buttons[hovered].Action != null && ZrInput.Pressed)
            buttons[hovered].Action();
        pages.Tick();
        Draw(hovered);
        Light();
    }

    // A button for the log: "row 3", "ring 2", "media 1", "toast".
    string Name(int i)
    {
        var b = buttons[i];
        int at;
        if ((at = System.Array.IndexOf(rowButtons, b)) >= 0)
            return $"row {at}";
        if ((at = System.Array.IndexOf(minusButtons, b)) >= 0)
            return $"row {at} −";
        if ((at = System.Array.IndexOf(plusButtons, b)) >= 0)
            return $"row {at} +";
        if ((at = System.Array.IndexOf(ringButtons, b)) >= 0)
            return $"ring {at}";
        if ((at = System.Array.IndexOf(mediaButtons, b)) >= 0)
            return $"media {at}";
        return "toast";
    }

    /// This frame's content: the page's rows, the ring's selection and badge, the tiles.
    void Fill()
    {
        for (int i = 0; i < MaxRows; i++)
        {
            var b = rowButtons[i];
            b.Shown = i < rows.Count;
            b.Label.text = b.Shown ? rows[i].Label : "";
            b.Active = b.Shown && rows[i].Active;
            b.Action = b.Shown ? rows[i].Action : null;
            // A level's row: narrowed between its − and +, its text centred.
            bool ends = b.Shown && (rows[i].Minus != null || rows[i].Plus != null);
            float full = ListSize.x - 2 * Pad, side = RowHeight - 0.002f;
            Fit(b, ends ? full - 2 * (side + SideGap) : full, ends ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft);
            var (minus, plus) = (minusButtons[i], plusButtons[i]);
            // A hidden button's quad goes, but its text stays unless emptied, as the rows' own.
            minus.Shown = plus.Shown = ends;
            minus.Label.text = ends ? "−" : "";
            plus.Label.text = ends ? "+" : "";
            minus.Active = plus.Active = ends;
            minus.Action = ends ? rows[i].Minus : null;
            plus.Action = ends ? rows[i].Plus : null;
        }
        int section = Section(pages.Current);
        for (int i = 0; i < Ring.Length; i++)
        {
            ringButtons[i].Shown = true;
            ringButtons[i].Selected = i == section;
        }
        var now = System.DateTime.Now;
        clock.text = now.ToString("HH:mm");
        date.text = now.ToString("ddd d MMM");

        string[][] Module(string name) => desktop != null ? pages.Module(name) : null;
        var notifications = Module("notifications");
        int count = notifications != null ? int.Parse(notifications[0][0]) : 0;
        badges[2].text = count > 0 ? count.ToString() : "";
        // The toast slot: how to move the hub while moving it, else the newest notification.
        bool newest = count > 0 && notifications.Length > 1;
        toast.Shown = moving || newest;
        toast.Active = !moving && newest;
        if (moving)
            toast.Label.text = dragging ? "Let go to place the hub" : "Pinch and drag to move the hub";
        else if (newest)
        {
            var f = notifications[1];
            string text = f[1] != "" ? $"{f[1]}: {f[2]}" : f[2];
            toast.Label.text = text.Length > MaxLabel + 4 ? text.Substring(0, MaxLabel + 3) + "…" : text;
        }
        else
            toast.Label.text = "";
        toast.Quad.gameObject.SetActive(toast.Shown);
        // Only where she is (the Hub).
        if (avatar == null)
            avatar = FindFirstObjectByType<ZrAvatar>();
        iris.Shown = iris.Active = avatar != null;
        iris.Label.text = avatar == null ? "" : avatar.Out ? "Send iris back" : "Call iris out";
        iris.Quad.gameObject.SetActive(iris.Shown);

        void Gauge(int i, string label, string value, float fill)
        {
            gaugeLabels[i].text = label;
            gaugeValues[i].text = value;
            gauges[i].SetFloat("_Fill", Mathf.Clamp01(fill));
        }
        var battery = Module("battery");
        if (battery != null && int.TryParse(battery[0][0], out int charge))
            Gauge(0, battery[0][1] == "charging" ? "Battery ↑" : "Battery", charge.ToString(), charge / 100f);
        else
            Gauge(0, "Battery", "–", 0);
        var sound = Module("volume");
        if (sound != null && int.TryParse(sound[0][0], out int volume))
            Gauge(1, "Volume", sound[0][1] == "1" ? "mute" : volume.ToString(), sound[0][1] == "1" ? 0 : volume / 100f);
        else
            Gauge(1, "Volume", "–", 0);
        // The link's quality from its ping: full at 10 ms or less, empty at 100 ms.
        var link = ZrLink.Current;
        if (link.Known && link.Pings > 0)
            Gauge(2, "Ping ms", link.PingP50.ToString("F0"), 1 - (link.PingP95 - 10) / 90);
        else
            Gauge(2, "Link", link.Known ? "…" : "–", 0);
        var wifi = Module("wifi");
        wifiLine.text = wifi == null ? "" : wifi[0][0] != "1" ? "Wi-Fi off" : wifi[0][1] != "" ? $"Wi-Fi {wifi[0][1]}" : "No Wi-Fi";

        var m = Module("media");
        bool playing = m != null && m[0][2] != "";
        media.text = playing ? Cut($"{(m[0][1] == "Playing" ? "►" : "||")} {m[0][2]}", 24) : "Nothing playing";
        foreach (var b in mediaButtons)
            b.Shown = b.Active = m != null;
    }

    static string Cut(string s, int n) => s.Length > n ? s.Substring(0, n - 1) + "…" : s;

    // Which ring disc a page is under.
    static int Section(ZrMenuPages.Page page) => page switch
    {
        ZrMenuPages.Page.Windows or ZrMenuPages.Page.Window => 0,
        ZrMenuPages.Page.Apps or ZrMenuPages.Page.Tray or ZrMenuPages.Page.TrayItem => 1,
        ZrMenuPages.Page.Notifications => 2,
        ZrMenuPages.Page.Sound => 3,
        ZrMenuPages.Page.Connections or ZrMenuPages.Page.Wifi or ZrMenuPages.Page.Bluetooth or ZrMenuPages.Page.Link => 4,
        _ => 5,
    };

    /// The palm pose shows the hub and breaking it hides it, unless the menu button opened it.
    void Palm()
    {
        if (pinned)
            return;
        bool tracked = ZrInput.LeftWrist(out Vector3 wrist, out Vector3 back, out float curl, out bool confident);
        Transform head = rig.centerEyeAnchor;
        // While the hub is up, any tracking keeps the pose: it often drops to Low there.
        bool good = tracked && (confident || palm.Shown);
        bool shown = palm.Update(good, N(head.position), N(head.forward), N(wrist), N(back),
            curl <= Hands.PalmOpenCurl, tipNear || moving, Time.time);
        if (palm.ShownAfter >= 0)
            // Spec W1, from the pose's start; the frame it is drawn in comes on top.
            Debug.Log($"zr: palm pose, menu shown {palm.ShownAfter * 1000:F0} ms after the pose began, wrist " +
                $"{Mathf.Asin((wrist - head.position).normalized.y) * Mathf.Rad2Deg:F0} deg from the horizon, " +
                $"{Vector3.Angle(head.forward, wrist - head.position):F0} deg off gaze, curl {curl:F0}");
        // Why the pose last broke while the hub was up, for the log when it closes.
        if (palm.Shown && good)
        {
            string why = PalmPose.Why(N(head.position), N(head.forward), N(wrist), N(back), true);
            if (why != null)
                lastBreak = why;
        }
        else if (palm.Shown && !good)
            lastBreak = tracked ? "left hand not confident" : "left hand lost";
        if (shown != open)
        {
            Open(shown);
            if (!shown)
                Debug.Log($"zr: palm pose broken ({lastBreak}), menu hidden");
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
        if (oldPlace && confident)
        {
            // Where it was in the head's frame, kept in the neck's.
            offset = Quaternion.Inverse(Facing(wrist)) * (Level(rig.centerEyeAnchor.forward) * offset);
            oldPlace = false;
            SavePlace();
            PlayerPrefs.DeleteKey(OldPlacePref);
            Debug.Log($"zr: hub place carried over to the neck's frame, {offset.x * 100:F1} right, {offset.y * 100:F1} up, {offset.z * 100:F1} forward (cm)");
        }
        Vector3 target = wrist + Facing(wrist) * offset;
        // Smoothed in tracking space, so a move of the rig isn't smoothed over as if the hand had swung there.
        Transform space = rig.trackingSpace;
        var f = follow.Filter(N(space.InverseTransformPoint(target)), Time.time);
        Vector3 at = space.TransformPoint(new Vector3(f.X, f.Y, f.Z));
        Vector3 away = at - rig.centerEyeAnchor.position;
        root.SetPositionAndRotation(at, Quaternion.LookRotation(away, Vector3.up));
    }

    // The frame the hub's place from the wrist is in: level, looking from the neck to the wrist.
    Quaternion Facing(Vector3 wrist)
    {
        Transform eye = rig.centerEyeAnchor;
        return Level(wrist - eye.TransformPoint(Neck));
    }

    // Level, looking along `forward`, or the head's way if that is straight up or down.
    Quaternion Level(Vector3 forward)
    {
        Vector3 level = Vector3.ProjectOnPlane(forward, Vector3.up);
        if (level.sqrMagnitude < 1e-4f)
            level = Vector3.ProjectOnPlane(rig.centerEyeAnchor.forward, Vector3.up);
        return level.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(level, Vector3.up) : Quaternion.identity;
    }

    void SavePlace()
    {
        PlayerPrefs.SetString(PlacePref, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1} {2}", offset.x, offset.y, offset.z));
        PlayerPrefs.Save();
    }

    /// Settings › Hub › Move: while the right pinch (or trigger) is held, the hub's place moves with the hand; on
    /// letting go it is kept, and moving ends.
    void Drag()
    {
        bool held = (ZrInput.Buttons & InputModes.Left) != 0;
        Vector3 hand = ZrInput.Aim.position;
        if (held && !dragging)
            (dragging, dragFrom, offsetFrom) = (true, hand, offset);
        else if (held)
            offset = offsetFrom + Quaternion.Inverse(Facing(lastWrist)) * (hand - dragFrom);
        else if (dragging)
        {
            (moving, dragging) = (false, false);
            oldPlace = false;
            SavePlace();
            Debug.Log($"zr: hub placed {offset.x * 100:F1} right, {offset.y * 100:F1} up, {offset.z * 100:F1} forward of the wrist (cm), size {scale * 100:F0}%");
        }
        Follow(false);
    }

    /// Opening starts on the Windows page, or wherever the hub was left this session (spec: Data model).
    void Open(bool on)
    {
        if (!on)
        {
            pinned = false;
            palm.Hide();
        }
        open = on;
        countAt = Time.time + 1;
        abHidden = false;
        freshDust = true;
        if (on)
            openedAt = Time.time;
        else
            closedAt = Time.time;
        follow.Reset();
        followState = "";
        root.gameObject.SetActive(on);
        if (!on)
        {
            coneObject.SetActive(false);
            beamObject.SetActive(false);
            flareObject.SetActive(false);
            embersObject.SetActive(false);
        }
    }

    void Draw(int hovered)
    {
        Color a1 = ZrTheme.Accent, a2 = ZrTheme.Accent2;
        Color glass = ZrTheme.Background;
        glass.a = GlassAlpha;
        void Card(Material m, Color tint, float edge, float glints, float select)
        {
            m.SetColor("_Color", a1);
            m.SetColor("_Color2", a2);
            m.SetColor("_Tint", tint);
            m.SetFloat("_Edge", edge);
            m.SetFloat("_Glints", glints);
            m.SetFloat("_Select", select);
        }
        foreach (var p in plates)
            Card(p.Shape, glass, 0.9f, 1, 0);
        for (int i = 0; i < buttons.Count; i++)
        {
            var b = buttons[i];
            // A page's title is the card's header, not a button: no shape, in the light's colour.
            bool title = b == rowButtons[0] && !b.Active;
            b.Quad.gameObject.SetActive(b.Shown && !title);
            if (!b.Shown)
                continue;
            bool hover = i == hovered;
            Color tint = b.Active ? ZrTheme.Raised : ZrTheme.Background;
            tint.a = b.Active ? 0.55f : 0.3f;
            // Hovered or selected glows like the concept's chosen row; the rest a quiet edge.
            Card(b.Shape, tint, hover || b.Selected ? 1.2f : b.Active ? 0.5f : 0.15f, hover || b.Selected ? 1 : b.Active ? 0.6f : 0,
                hover ? 0.55f : b.Selected ? 0.35f : 0);
            b.Label.color = title || b.Selected ? a1 : b.Active ? ZrTheme.Text : ZrTheme.Dim;
            // A poked button sinks with the finger, up to the press depth: the feedback a hand gets instead of
            // haptics.
            float sink = i == poke.Down ? Mathf.Min(poke.Depth, Hands.PokePress) : 0;
            float z = -b.Z + sink;
            b.Quad.localPosition = new Vector3(b.At.x, b.At.y, z);
            var r = (RectTransform)b.Label.transform;
            r.localPosition = new Vector3(r.localPosition.x, r.localPosition.y, (z - 0.001f) / CanvasScale);
        }
        foreach (var t in badges)
            t.color = a1;
        clock.color = wifiLine.color = media.color = ZrTheme.Text;
        date.color = ZrTheme.Dim;
        foreach (var t in gaugeValues)
            t.color = ZrTheme.Text;
        foreach (var t in gaugeLabels)
            t.color = ZrTheme.Dim;
        foreach (var (m, glow) in glowLevels)
        {
            m.SetColor("_Color", new Color(a1.r, a1.g, a1.b, glow));
            m.SetColor("_Color2", a2);
        }
        embers.SetColor("_Color", new Color(a1.r, a1.g, a1.b, EmberGlow));
        embers.SetColor("_Color2", a2);
    }

    void BuildLight(Shader embersShader)
    {
        // The funnel, in world space: rebuilt each frame, its foot at the device and its top above the hub.
        coneObject = World("zr hub funnel", out cone, ConeGlow, 1);
        coneVertices = new Vector3[(ConeSegments + 1) * 2];
        var uv = new Vector2[coneVertices.Length];
        var triangles = new int[ConeSegments * 6];
        for (int k = 0; k <= ConeSegments; k++)
        {
            uv[2 * k] = new Vector2((float)k / ConeSegments, 0);
            uv[2 * k + 1] = new Vector2((float)k / ConeSegments, 1);
            if (k < ConeSegments)
            {
                int a = 2 * k, t = 6 * k;
                (triangles[t], triangles[t + 1], triangles[t + 2]) = (a, a + 1, a + 2);
                (triangles[t + 3], triangles[t + 4], triangles[t + 5]) = (a + 1, a + 3, a + 2);
            }
        }
        cone.vertices = coneVertices;
        cone.uv = uv;
        cone.triangles = triangles;
        // The beam up its middle, and the flare at the lens: quads turned to the eye each frame.
        int[] quad = { 0, 1, 2, 0, 2, 3 };
        beamObject = World("zr hub beam", out beam, BeamGlow, 0);
        beam.vertices = beamVertices;
        // Its u along the beam, v across: zr/HubGlow's line, fading toward the top.
        beam.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
        beam.triangles = quad;
        beamObject.GetComponent<MeshRenderer>().sharedMaterial.SetFloat("_Fade", 1);
        flareObject = World("zr hub flare", out flare, FlareGlow, 3);
        flare.vertices = flareVertices;
        flare.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
        flare.triangles = quad;

        // The dust; where the funnel is, the shader is told each frame (Light).
        var er = new System.Random(11);
        float E() => (float)er.NextDouble();
        var ev = new List<Vector3>();
        var ec = new List<Vector2>();
        var ea = new List<Vector2>();
        var eb = new List<Vector4>();
        var et = new List<int>();
        for (int i = 0; i < Embers; i++)
        {
            // Its epoch slot, and seeds.
            var a = new Vector2(i % Epochs, E());
            var b = new Vector4(E(), E(), E(), E());
            int at = ev.Count;
            foreach (var corner in new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right })
            {
                ev.Add(Vector3.zero);
                ec.Add(corner);
                ea.Add(a);
                eb.Add(b);
            }
            et.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
        }
        var em = new Mesh { name = "embers" };
        em.SetVertices(ev);
        em.SetUVs(0, ec);
        em.SetUVs(1, ea);
        em.SetUVs(2, eb);
        em.SetTriangles(et, 0);
        // Placed by the shader, anywhere round the user: never culled.
        em.bounds = new Bounds(Vector3.zero, Vector3.one * 1000);
        embersObject = new GameObject("zr hub embers");
        embersObject.AddComponent<MeshFilter>().sharedMesh = em;
        var emr = embersObject.AddComponent<MeshRenderer>();
        emr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        emr.receiveShadows = false;
        emr.sharedMaterial = embers = new Material(embersShader);
        embers.SetFloat("_Size", EmberSize);
        embersObject.SetActive(false);
    }

    // A glow mesh in world space, rebuilt each frame (the funnel, beam and flare), hidden until the hub shows.
    GameObject World(string name, out Mesh mesh, float glow, float mode)
    {
        var o = new GameObject(name);
        mesh = new Mesh { name = name };
        mesh.MarkDynamic();
        o.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = o.AddComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        var m = r.sharedMaterial = new Material(glowShader);
        m.SetFloat("_Mode", mode);
        glowLevels.Add((m, glow));
        o.SetActive(false);
        return o;
    }

    /// A flat ring in a transform's XY plane, radius 1 (scaled by the transform), from `inner` to `outer`: u from
    /// the top clockwise as seen from -z, v across.
    Transform Loop(Transform parent, string name, float inner, float outer)
    {
        const int segments = 64;
        var verts = new Vector3[(segments + 1) * 2];
        var uv = new Vector2[verts.Length];
        var tris = new int[segments * 6];
        for (int k = 0; k <= segments; k++)
        {
            float a = 2 * Mathf.PI * k / segments;
            // Clockwise from the top as the user sees it: they look along +z.
            var d = new Vector3(Mathf.Sin(a), Mathf.Cos(a), 0);
            verts[2 * k] = d * inner;
            verts[2 * k + 1] = d * outer;
            uv[2 * k] = new Vector2((float)k / segments, 0);
            uv[2 * k + 1] = new Vector2((float)k / segments, 1);
            if (k < segments)
            {
                int b = 2 * k, t = 6 * k;
                (tris[t], tris[t + 1], tris[t + 2]) = (b, b + 1, b + 2);
                (tris[t + 3], tris[t + 4], tris[t + 5]) = (b + 1, b + 3, b + 2);
            }
        }
        var mesh = new Mesh { name = name, vertices = verts, uv = uv, triangles = tris };
        var o = new GameObject(name);
        o.transform.SetParent(parent, false);
        o.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = o.AddComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return o.transform;
    }

    Material Glow(Transform t, float glow, bool gauge = false)
    {
        var m = new Material(glowShader);
        if (gauge)
            m.SetFloat("_Track", 0.2f);
        t.GetComponent<MeshRenderer>().sharedMaterial = m;
        glowLevels.Add((m, glow));
        return m;
    }

    /// Tells the dust where the funnel is now, to light the specks in it, and where it was when each was born.
    void Dust(Vector3 foot, Vector3 topAt, Vector3 x, Vector3 z)
    {
        Vector3 axis = topAt - foot;
        var frame = new Matrix4x4(axis, x, z, new Vector4(0, 0, 0, 1)).inverse;
        embers.SetVector("_Foot", foot);
        embers.SetVector("_Inv0", frame.GetRow(0));
        embers.SetVector("_Inv1", frame.GetRow(1));
        embers.SetVector("_Inv2", frame.GetRow(2));
        float epochs = Time.time / EpochSeconds;
        int now = Mathf.FloorToInt(epochs);
        // Just shown: every epoch's specks in the funnel as it is.
        int from = freshDust ? now - Epochs + 1 : Mathf.Max(dustEpoch + 1, now - Epochs + 1);
        freshDust = false;
        for (int e = from; e <= now; e++)
        {
            int k = 4 * (((e % Epochs) + Epochs) % Epochs);
            (dustFrames[k], dustFrames[k + 1], dustFrames[k + 2], dustFrames[k + 3]) = (foot, axis, x, z);
        }
        dustEpoch = now;
        embers.SetVectorArray("_Frames", dustFrames);
        embers.SetFloat("_Epoch", now);
        embers.SetFloat("_Phase", epochs - now);
        embers.SetFloat("_Size", EmberSize * scale);
    }

    /// The funnel from the device's face up round the hub, the beam up its middle
    /// and the flare at the lens.
    void Light()
    {
        Vector3 foot = default;
        bool shown = !abHidden && !onController && ZrWristDevice.Face(out foot, out _);
        coneObject.SetActive(shown);
        beamObject.SetActive(shown);
        flareObject.SetActive(shown);
        embersObject.SetActive(shown);
        if (!shown)
            return;
        // Through the ellipse round the cards' lowest edge, on to the top: a straight cone from the foot.
        float footY = root.InverseTransformPoint(foot).y;
        float widen = (ConeTopY - footY) / Mathf.Max(ConeLow - footY, 0.05f);
        Vector3 topAt = foot + (root.TransformPoint(new Vector3(0, ConeLow, 0)) - foot) * widen;
        Vector3 topX = root.TransformVector(new Vector3(ConeAround.x, 0, 0)) * widen;
        Vector3 topZ = root.TransformVector(new Vector3(0, 0, ConeAround.y)) * widen;
        Dust(foot, topAt, topX, topZ);
        for (int k = 0; k <= ConeSegments; k++)
        {
            float a = 2 * Mathf.PI * k / ConeSegments;
            Vector3 across = root.right * Mathf.Cos(a) + root.forward * Mathf.Sin(a);
            coneVertices[2 * k] = foot + across * ConeFoot;
            coneVertices[2 * k + 1] = topAt + topX * Mathf.Cos(a) + topZ * Mathf.Sin(a);
        }
        cone.vertices = coneVertices;
        cone.RecalculateBounds();

        Vector3 eye = rig.centerEyeAnchor.position;
        Vector3 top = root.Find("centre").TransformPoint(new Vector3(0, 0.002f, 0.02f));
        Vector3 side = Vector3.Cross(top - foot, eye - foot).normalized * BeamWidth * scale / 2;
        (beamVertices[0], beamVertices[1], beamVertices[2], beamVertices[3]) = (foot - side, foot + side, top + side, top - side);
        beam.vertices = beamVertices;
        beam.RecalculateBounds();

        Vector3 toEye = (eye - foot).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, toEye).normalized * FlareSize * scale / 2;
        Vector3 up = Vector3.Cross(toEye, right).normalized * FlareSize * scale / 2;
        Vector3 c = foot + toEye * 0.004f;
        (flareVertices[0], flareVertices[1], flareVertices[2], flareVertices[3]) = (c - right - up, c - right + up, c + right + up, c + right - up);
        flare.vertices = flareVertices;
        flare.RecalculateBounds();
    }

    /// How far in front of a button's face the tip is, and whether it is over the button.
    static float Front(Button b, Vector3 tip, out bool over)
    {
        Vector3 l = b.Surface.InverseTransformPoint(tip);
        over = Mathf.Abs(l.x - b.At.x) <= b.Size.x / 2 && Mathf.Abs(l.y - b.At.y) <= b.Size.y / 2;
        // Surfaces face the user along -z; the face is Z in front of the surface. In metres at any hub size.
        return (-l.z - b.Z) * b.Surface.lossyScale.x;
    }

    static bool Inside(Vector3 p, Vector3 low, Vector3 high, float margin) =>
        p.x > low.x - margin && p.y > low.y - margin && p.z > low.z - margin &&
        p.x < high.x + margin && p.y < high.y + margin && p.z < high.z + margin;

    /// The nearest shown button the ray meets, where, and whether the ray is on the list.
    int RayButton(Ray ray, out Vector3 point, out bool onList)
    {
        point = default;
        onList = false;
        int best = -1;
        float nearest = float.MaxValue;
        for (int i = 0; i < buttons.Count; i++)
            if (buttons[i].Shown && Hit(buttons[i], ray, out Vector3 p, out float d) && d < nearest)
                (best, nearest, point) = (i, d, p);
        onList = Hit(plates[0], ray, out _, out _);
        return best;
    }

    bool HitPlate(Ray ray) => HitPlate(ray, out _);

    bool HitPlate(Ray ray, out Vector3 point)
    {
        point = default;
        float nearest = float.MaxValue;
        foreach (var b in plates)
            if (Hit(b, ray, out Vector3 p, out float d) && d < nearest)
                (nearest, point) = (d, p);
        foreach (var b in buttons)
            if (b.Shown && Hit(b, ray, out Vector3 p, out float d) && d < nearest)
                (nearest, point) = (d, p);
        return nearest < float.MaxValue;
    }

    /// Where the ray meets a button's face, if it does.
    static bool Hit(Button b, Ray ray, out Vector3 point, out float distance)
    {
        point = default;
        Vector3 face = b.Surface.TransformPoint(new Vector3(b.At.x, b.At.y, -b.Z));
        if (!new Plane(b.Surface.forward, face).Raycast(ray, out distance))
            return false;
        point = ray.GetPoint(distance);
        Vector3 l = b.Surface.InverseTransformPoint(point);
        return Mathf.Abs(l.x - b.At.x) <= b.Size.x / 2 && Mathf.Abs(l.y - b.At.y) <= b.Size.y / 2;
    }
}
