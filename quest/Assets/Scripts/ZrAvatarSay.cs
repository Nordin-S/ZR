using UnityEngine;
using UnityEngine.UI;

/// What iris says (avatar spec, Claude in the loop: `say`): a card above her head, or above the orb while she is in
/// the core, turned to the user and held for its reading time (2 s and 0.3 s a word); the newest replaces the last.
/// In the wrist hub's design language (the user's call, 2026-11-14: a flat compositor-layer card read well but
/// didn't belong): the hub's holographic glass (zr/HubCard) with its lit edge and glints, in her own warm light
/// rather than the theme's, drawn in the scene; it fades in and out, and is as tall as its text. Scaled with its
/// distance from the eyes, so its letters read the same wherever she stands.
public class ZrAvatarSay : MonoBehaviour
{
    // At a metre from the eyes (m, scaled with the distance): the card's width, its text's size (a 9 mm cap height
    // there, as the hub's 6.3 mm at 0.4 m), its padding; metres a canvas unit, so glyphs rasterise ~45 px tall.
    const float CardWidth = 0.42f, FontSize = 0.013f, Pad = 0.014f, CanvasScale = 0.0003f;
    // Above her head, or the orb (m), clear of it; how fast it follows (the share of the way a second); its fade in
    // and out (s).
    // From her head bone, at the base of her skull: 0.14 put the card through her head (2026-11-14).
    const float Above = 0.32f, AboveOrb = 0.35f, Follow = 8, FadeIn = 0.25f, FadeOut = 0.4f;
    // How long it stays after her voice ends (s).
    const float HoldAfter = 0.8f;
    // The glass, as the hub's (GlassAlpha), warm; her light (zr/Avatar's _Amber and _Hot); the text a little hotter.
    static readonly Color Glass = new Color(0.035f, 0.026f, 0.018f, 0.72f);
    static readonly Color Amber = new Color(1, 0.62f, 0.28f), Hot = new Color(1, 0.88f, 0.62f);
    static readonly Color Letters = new Color(1, 0.84f, 0.64f);
    public const float ReadBase = 2, ReadWord = 0.3f;
    // Her thinking dots (Say with dots): three bullets, each 2.6 times the text's size, in a row under the words
    // (m at a metre); a wave of light runs along them (Hz), each at least DotDim lit. "· · ·" in the text's own
    // size read as specks (2026-11-14).
    const float DotScale = 2.6f, DotRow = 0.03f, DotGap = 0.022f, DotWave = 1.1f, DotDim = 0.25f;

    Transform eyes, root, quad;
    Material card;
    RectTransform canvas;
    Text text;
    readonly Text[] dots = new Text[3];
    float hideAt = -1, level;
    bool placed, hiding, dotted;
    Vector2 size;

    /// Her voice still speaking it (ZrAvatarVoice): held a moment past the voice's end.
    public bool Held;

    /// Its thinking dots run while this is on (they show only on a card Say gave them).
    public bool Dots;

    /// Whether Say can show a card yet.
    public bool Ready => root != null;

    /// Shown now, or fading out.
    public bool Showing => level > 0 || Time.time < hideAt;

    void Start()
    {
        var rig = FindFirstObjectByType<OVRCameraRig>();
        var shader = Resources.Load<Shader>("Menu/ZrHubCard");
        if (rig == null || shader == null)
        {
            enabled = false;
            return;
        }
        eyes = rig.centerEyeAnchor;
        root = new GameObject("iris say").transform;

        var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(q.GetComponent<Collider>());
        quad = q.transform;
        quad.SetParent(root, false);
        var r = q.GetComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        card = r.sharedMaterial = new Material(shader);
        card.SetColor("_Color", Amber);
        card.SetColor("_Color2", Hot);
        card.SetFloat("_Seed", 17);
        card.SetFloat("_Header", 1);

        var c = new GameObject("text", typeof(RectTransform));
        c.transform.SetParent(root, false);
        // In front of the glass a hair, toward the user (-z, the quad facing them).
        c.transform.localPosition = new Vector3(0, 0, -0.001f);
        var cv = c.AddComponent<Canvas>();
        cv.renderMode = RenderMode.WorldSpace;
        // Glass first, then the text, as the hub orders them.
        cv.sortingOrder = 2;
        canvas = (RectTransform)c.transform;
        canvas.localScale = Vector3.one * CanvasScale;
        var t = new GameObject("words", typeof(RectTransform)).GetComponent<RectTransform>();
        t.SetParent(canvas, false);
        text = t.gameObject.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.material = new Material(Canvas.GetDefaultCanvasMaterial());
        text.fontSize = Mathf.RoundToInt(FontSize / CanvasScale);
        text.alignment = TextAnchor.MiddleCenter;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = false;
        text.raycastTarget = false;
        for (int i = 0; i < dots.Length; i++)
        {
            var d = new GameObject("dot", typeof(RectTransform)).GetComponent<RectTransform>();
            d.SetParent(canvas, false);
            d.sizeDelta = new Vector2(DotGap, DotRow) / CanvasScale;
            dots[i] = d.gameObject.AddComponent<Text>();
            dots[i].font = text.font;
            dots[i].material = text.material;
            dots[i].fontSize = Mathf.RoundToInt(FontSize * DotScale / CanvasScale);
            dots[i].alignment = TextAnchor.MiddleCenter;
            dots[i].horizontalOverflow = HorizontalWrapMode.Overflow;
            dots[i].verticalOverflow = VerticalWrapMode.Overflow;
            dots[i].raycastTarget = false;
            dots[i].text = "•";
        }
        root.gameObject.SetActive(false);
    }

    /// How long `words` hold (s).
    public static float ReadingTime(string words) =>
        ReadBase + ReadWord * words.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries).Length;

    /// Shows `words` from now for their reading time, where Over puts it, with her thinking dots under them if
    /// `withDots` (running while Dots is on); false before the card exists.
    public bool Say(string words, bool withDots = false)
    {
        if (root == null)
            return false;
        text.text = words;
        // As tall as the text wrapped at the card's width, the dots' row under it.
        float inner = CardWidth - 2 * Pad;
        text.rectTransform.sizeDelta = new Vector2(inner / CanvasScale, 0);
        float h = string.IsNullOrEmpty(words) ? 0 : text.preferredHeight * CanvasScale;
        text.rectTransform.sizeDelta = new Vector2(inner / CanvasScale, h / CanvasScale);
        dotted = withDots;
        float row = dotted ? DotRow : 0, all = h + row;
        text.rectTransform.anchoredPosition = new Vector2(0, (all - h) / 2 / CanvasScale);
        for (int i = 0; i < dots.Length; i++)
        {
            dots[i].gameObject.SetActive(dotted);
            dots[i].rectTransform.anchoredPosition = new Vector2((i - 1) * DotGap, (row - all) / 2) / CanvasScale;
        }
        h = all;
        size = new Vector2(CardWidth, h + 2 * Pad);
        canvas.sizeDelta = size / CanvasScale;
        // The quad reaches past the card for its glints' glare, as the hub's (HaloMargin).
        var quadSize = size + Vector2.one * 0.01f;
        quad.localScale = new Vector3(quadSize.x, quadSize.y, 1);
        card.SetVector("_Size", size);
        card.SetVector("_Quad", quadSize);
        card.SetFloat("_Radius", 0.008f);
        hideAt = Time.time + ReadingTime(words);
        hiding = false;
        placed = level > 0;
        root.gameObject.SetActive(true);
        return true;
    }

    /// Fades it out now, Held or not, until the next Say.
    public void Hide()
    {
        hideAt = -1;
        hiding = true;
    }

    /// Where it shows this frame: above `head` (her out) or the orb.
    public void Over(Vector3 head, bool orb)
    {
        if (root == null || !Showing)
            return;
        if (Held && !hiding)
            hideAt = Mathf.Max(hideAt, Time.time + HoldAfter);
        bool on = Time.time < hideAt;
        level = Mathf.MoveTowards(level, on ? 1 : 0, Time.deltaTime / (on ? FadeIn : FadeOut));
        if (level <= 0 && !on)
        {
            root.gameObject.SetActive(false);
            return;
        }
        float distance = Mathf.Max(0.5f, Vector3.Distance(eyes.position, head));
        Vector3 at = head + Vector3.up * ((orb ? AboveOrb : Above) + size.y * distance / 2);
        Vector3 to = at - eyes.position;
        // Facing the user: the quad's front is -z, toward them.
        var facing = Quaternion.LookRotation(to.sqrMagnitude > 1e-4f ? to : Vector3.forward);
        if (!placed)
            root.SetPositionAndRotation(at, facing);
        else
        {
            float k = 1 - Mathf.Exp(-Follow * Time.deltaTime);
            root.SetPositionAndRotation(Vector3.Lerp(root.position, at, k), Quaternion.Slerp(root.rotation, facing, k));
        }
        placed = true;
        root.localScale = Vector3.one * distance;
        // Fading: the glass and its light together, the text with them; the edge flares a little as it comes.
        var g = Glass;
        g.a *= level;
        card.SetColor("_Tint", g * new Color(level, level, level, 1));
        card.SetFloat("_Edge", level * (0.9f + 0.5f * (1 - level)));
        card.SetFloat("_Glints", level);
        var l = Letters;
        l.a = level;
        text.color = l;
        // A wave of light along the dots, left to right, while she thinks; once she stops they settle dim.
        if (dotted)
            for (int i = 0; i < dots.Length; i++)
            {
                float wave = Dots ? Mathf.Max(0, Mathf.Sin((Time.time * DotWave - i * 0.22f) * 2 * Mathf.PI)) : 0;
                var c = Hot;
                c.a = level * (DotDim + (1 - DotDim) * wave * wave);
                dots[i].color = c;
            }
    }

    void OnDestroy()
    {
        if (root != null)
            Destroy(root.gameObject);
        if (card != null)
            Destroy(card);
    }
}
