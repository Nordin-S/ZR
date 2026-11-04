using System.Collections.Generic;
using UnityEngine;

/// The chamfered frame around a streamed panel: a glowing border strip and smoked glass behind it, styled by
/// [ZrPanelTheme] for the panel's state. The window itself is a compositor layer (an underlay seen through its
/// hole, or an overlay over the whole scene), so the frame lies around the window rather than over it; glass behind
/// the window would never be seen.
public class ZrPanelFrame : MonoBehaviour
{
    public enum State { Inactive, Active, Edit }

    /// Which side each Edit-mode handle sits on, as (x, y) in -1, 0, 1: corners and edge middles, clockwise from
    /// the top-left. Dragging one moves those sides of the window; a 0 leaves that axis alone.
    public static readonly Vector2[] HandleSides =
    {
        new Vector2(-1, 1), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0),
        new Vector2(1, -1), new Vector2(0, -1), new Vector2(-1, -1), new Vector2(-1, 0),
    };

    Transform frame;
    Mesh borderMesh, glassMesh;
    Material border, glass;
    Vector2 size; // the size the frame is drawn at, in metres: the panel's, or a resize being previewed; 0 until known
    Vector2 panelSize; // the panel's size in metres, as its transform is scaled
    float builtFrom; // shape inputs the meshes were built for, to rebuild when the theme changes

    Mesh diamond;
    Transform[] handles;
    Material[] handleMaterials;
    float[] handleHover; // 0..1, eased toward 1 under the ray
    bool handlesShown;
    int hovered = -1;

    // Shown while the user lets AI see the window, in the gap at the middle of the top edge.
    Transform aiMarker;
    Material aiMaterial;

    /// The user lets AI see this window.
    public bool AiVisible { get; set; }

    State state;
    // Values shown when the current transition started, and how far it has run.
    Color fromColor;
    float fromIntensity, fromDash, fromFlare;
    float elapsed = float.MaxValue, sinceActive = float.MaxValue;
    Color shownColor;
    float shownIntensity, shownDash, shownFlare;

    public State Current
    {
        get => state;
        set
        {
            if (value == state)
                return;
            (fromColor, fromIntensity, fromDash, fromFlare) = (shownColor, shownIntensity, shownDash, shownFlare);
            elapsed = 0;
            if (value == State.Active)
                sinceActive = 0;
            state = value;
        }
    }

    void Awake()
    {
        var theme = ZrPanelTheme.Current;
        frame = new GameObject("frame").transform;
        frame.SetParent(transform, false);
        frame.gameObject.SetActive(false); // until the panel's size is known
        if (theme.borderShader == null || theme.glassShader == null)
        {
            Debug.LogWarning("zr: panel theme has no shaders; panels have no frame");
            enabled = false;
            return;
        }
        border = new Material(theme.borderShader);
        glass = new Material(theme.glassShader);
        borderMesh = new Mesh { name = "zr frame border" };
        glassMesh = new Mesh { name = "zr frame glass" };
        Part("glass", glassMesh, glass);
        Part("border", borderMesh, border);
        diamond = Diamond();
        handles = new Transform[HandleSides.Length];
        handleMaterials = new Material[HandleSides.Length];
        handleHover = new float[HandleSides.Length];
        for (int i = 0; i < handles.Length; i++)
        {
            handleMaterials[i] = new Material(theme.borderShader);
            handles[i] = Part($"handle {i}", diamond, handleMaterials[i]).transform;
            handles[i].gameObject.SetActive(false);
        }
        aiMaterial = new Material(theme.borderShader);
        aiMarker = Part("ai", diamond, aiMaterial).transform;
        aiMarker.gameObject.SetActive(false);
        (shownColor, shownIntensity) = (theme.inactiveColor, theme.inactiveIntensity);
    }

    GameObject Part(string name, Mesh mesh, Material material)
    {
        var part = new GameObject(name);
        part.transform.SetParent(frame, false);
        part.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = part.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return part;
    }

    /// A unit octahedron, taller than wide and flattened toward the user. Every vertex sits on the border shader's
    /// bright line (uv.y 0.5), so it renders as solid glowing colour.
    static Mesh Diamond()
    {
        var mesh = new Mesh { name = "zr handle" };
        mesh.SetVertices(new List<Vector3>
        {
            new Vector3(0, 0.5f, 0), new Vector3(0, -0.5f, 0), new Vector3(0.3f, 0, 0),
            new Vector3(-0.3f, 0, 0), new Vector3(0, 0, 0.15f), new Vector3(0, 0, -0.15f),
        });
        var uv = new Vector2(0, 0.5f);
        mesh.SetUVs(0, new List<Vector2> { uv, uv, uv, uv, uv, uv });
        var none = new Color(1, 1, 1, 0);
        mesh.SetColors(new List<Color> { none, none, none, none, none, none });
        mesh.SetTriangles(new List<int>
        {
            0, 2, 4, 0, 4, 3, 0, 3, 5, 0, 5, 2, 1, 4, 2, 1, 3, 4, 1, 5, 3, 1, 2, 5,
        }, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// Edit mode: whether the handles are out, and which one the ray is on (-1 for none).
    public void ShowHandles(bool shown, int hover)
    {
        if (handles == null)
            return;
        if (shown != handlesShown)
        {
            foreach (var h in handles)
                h.gameObject.SetActive(shown);
            handlesShown = shown;
        }
        hovered = shown ? hover : -1;
    }

    /// The handle the ray passes closest to, within reach, or -1.
    public int HandleAt(Ray ray)
    {
        if (!handlesShown)
            return -1;
        float radius = ZrPanelTheme.Current.handleHoverRadius;
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < handles.Length; i++)
        {
            Vector3 v = handles[i].position - ray.origin;
            float along = Vector3.Dot(v, ray.direction);
            if (along <= 0)
                continue;
            float off = (v - ray.direction * along).magnitude;
            if (off < radius * Mathf.Max(1, along) && off < bestDistance)
                (best, bestDistance) = (i, off);
        }
        return best;
    }

    /// The panel's size in metres, as its transform is scaled. The frame undoes that scale so its own sizes stay in
    /// metres whatever the panel's aspect.
    public void SetSize(float width, float height)
    {
        size = panelSize = new Vector2(width, height);
        frame.localScale = new Vector3(1 / width, 1 / height, 1);
        frame.localPosition = Vector3.zero;
        builtFrom = float.NaN;
        frame.gameObject.SetActive(enabled);
    }

    /// Draw the frame at a size the window is being resized to, its centre `offset` metres from the panel's (along
    /// the panel's right and up), while the video keeps its current size inside.
    public void Preview(float width, float height, Vector2 offset)
    {
        if (panelSize == Vector2.zero)
            return;
        // The frame's parent is scaled to the panel's size, so its position is in fractions of it.
        var position = new Vector3(offset.x / panelSize.x, offset.y / panelSize.y, 0);
        if (size == new Vector2(width, height) && frame.localPosition == position)
            return;
        size = new Vector2(width, height);
        frame.localPosition = position;
        builtFrom = float.NaN;
    }

    /// Back to the panel's own size, after a previewed resize didn't arrive.
    public void EndPreview()
    {
        if (size != panelSize && panelSize != Vector2.zero)
            SetSize(panelSize.x, panelSize.y);
    }

    void Update()
    {
        var t = ZrPanelTheme.Current;
        if (size == Vector2.zero)
            return;
        float shape = t.gap + 3 * t.borderThickness + 7 * t.glowWidth + 11 * t.chamfer + 13 * t.cornerFlareLength
            + 17 * t.edgeBreak;
        if (shape != builtFrom)
        {
            Build(t);
            builtFrom = shape;
        }

        (Color color, float intensity, float dash, float flare) target = state switch
        {
            State.Active => (t.activeColor, t.activeIntensity, 0f, t.activeCornerFlare),
            State.Edit => (t.editColor, t.editIntensity, 1f, 0f),
            _ => (t.inactiveColor, t.inactiveIntensity, 0f, 0f),
        };
        elapsed += Time.deltaTime;
        sinceActive += Time.deltaTime;
        float k = t.transitionCurve.Evaluate(Mathf.Clamp01(elapsed / Mathf.Max(t.transitionSeconds, 1e-4f)));
        shownColor = Color.Lerp(fromColor, target.color, k);
        shownIntensity = Mathf.Lerp(fromIntensity, target.intensity, k);
        shownDash = Mathf.Lerp(fromDash, target.dash, k);
        shownFlare = Mathf.Lerp(fromFlare, target.flare, k);
        // The flash rides on top of the shown value, so it never becomes a transition's starting point.
        float flash = state == State.Active
            ? t.activeFlash * (1 - Mathf.Clamp01(sinceActive / Mathf.Max(t.activeFlashSeconds, 1e-4f)))
            : 0;

        border.SetColor("_Color", shownColor);
        border.SetFloat("_Intensity", shownIntensity + flash);
        border.SetFloat("_Core", Mathf.Clamp01(t.borderThickness / Mathf.Max(t.glowWidth, 1e-4f)));
        border.SetFloat("_Dash", shownDash);
        border.SetFloat("_DashPeriod", Mathf.Max(t.dashPeriod, 1e-3f));
        border.SetFloat("_DashSpeed", t.dashSpeed);
        border.SetFloat("_Flare", shownFlare);
        glass.SetColor("_Tint", t.glassTint);
        glass.SetFloat("_Opacity", t.backgroundOpacity);
        glass.SetColor("_Edge", shownColor * 0.25f);

        if (aiMarker.gameObject.activeSelf != AiVisible)
            aiMarker.gameObject.SetActive(AiVisible);
        if (AiVisible)
        {
            float breath = 0.75f + 0.25f * Mathf.Cos(Time.time * 2 * Mathf.PI / Mathf.Max(t.aiBreathSeconds, 0.1f));
            aiMaterial.SetColor("_Color", t.aiColor);
            aiMaterial.SetFloat("_Intensity", t.aiIntensity * breath);
            aiMarker.localScale = Vector3.one * t.aiMarkerSize;
        }

        if (!handlesShown)
            return;
        for (int i = 0; i < handles.Length; i++)
        {
            handleHover[i] = Mathf.MoveTowards(handleHover[i], i == hovered ? 1 : 0, Time.deltaTime / 0.1f);
            handles[i].localScale = Vector3.one * (t.handleSize * Mathf.Lerp(1, t.handleHoverScale, handleHover[i]));
            handleMaterials[i].SetColor("_Color", t.editColor);
            handleMaterials[i].SetFloat("_Intensity", Mathf.Lerp(t.handleIntensity, t.handleHoverIntensity, handleHover[i]));
        }
    }

    void Build(ZrPanelTheme t)
    {
        float w = size.x / 2 + t.gap, h = size.y / 2 + t.gap;
        float c = Mathf.Min(t.chamfer, 1.9f * t.gap + t.glowWidth / 2, w, h);
        var corners = new[]
        {
            new Vector2(-w + c, h), new Vector2(w - c, h), new Vector2(w, h - c), new Vector2(w, -h + c),
            new Vector2(w - c, -h), new Vector2(-w + c, -h), new Vector2(-w, -h + c), new Vector2(-w, h - c),
        };
        BuildBorder(corners, t.glowWidth / 2, t.cornerFlareLength, Mathf.Clamp01(t.edgeBreak));
        BuildGlass(corners, h);
        aiMarker.localPosition = new Vector3(0, h, -0.002f);
        // Corner handles float out from the middle of their chamfer, edge handles from the middle of their edge.
        float o = t.handleOffset, diagonal = o * 0.7071f;
        for (int i = 0; i < handles.Length; i++)
        {
            Vector2 s = HandleSides[i];
            Vector2 at = s.x != 0 && s.y != 0
                ? new Vector2(s.x * (w - c / 2 + diagonal), s.y * (h - c / 2 + diagonal))
                : new Vector2(s.x * (w + o), s.y * (h + o));
            handles[i].localPosition = new Vector3(at.x, at.y, -0.002f);
        }
    }

    /// A strip along the closed outline: uv.x is metres along it (for dashes), uv.y 0..1 across it (for the glow's
    /// profile), and vertex alpha 1 on the chamfers and at the ends of the edge breaks, fading to 0 along the
    /// straight edges (for the flare). `edgeBreak` is the share of the top and bottom edges left open.
    void BuildBorder(Vector2[] corners, float halfWidth, float flareLength, float edgeBreak)
    {
        var points = new List<Vector2>();
        var flare = new List<float>();
        var open = new List<bool>(); // no strip from this point to the next
        void Run(Vector2 a, Vector2 b, bool fade, bool gap)
        {
            points.Add(a);
            flare.Add(1);
            open.Add(gap);
            if (!fade || gap)
                return;
            Vector2 dir = (b - a).normalized;
            float reach = Mathf.Min(flareLength, Vector2.Distance(a, b) / 2);
            points.Add(a + dir * reach);
            flare.Add(0);
            open.Add(false);
            points.Add(b - dir * reach);
            flare.Add(0);
            open.Add(false);
        }
        for (int i = 0; i < corners.Length; i++)
        {
            Vector2 a = corners[i], b = corners[(i + 1) % corners.Length];
            // Even corners start the straight edges; odd ones start the chamfers, which flare along their length.
            // Corners 0 and 4 start the top and bottom edges, which open in the middle.
            if (i % 2 == 1)
                Run(a, b, fade: false, gap: false);
            else if ((i == 0 || i == 4) && edgeBreak > 0)
            {
                Vector2 middle = (a + b) / 2, half = (b - a) * (edgeBreak / 2);
                Run(a, middle - half, fade: true, gap: false);
                Run(middle - half, middle + half, fade: false, gap: true);
                Run(middle + half, b, fade: true, gap: false);
            }
            else
                Run(a, b, fade: true, gap: false);
        }

        int n = points.Count;
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        var colors = new List<Color>();
        var triangles = new List<int>();
        float along = 0;
        for (int i = 0; i <= n; i++)
        {
            Vector2 p = points[i % n], prev = points[(i + n - 1) % n], next = points[(i + 1) % n];
            if (i > 0)
                along += Vector2.Distance(points[i - 1], p);
            Vector2 n0 = Outward(prev, p), n1 = Outward(p, next);
            Vector2 miter = (n0 + n1).normalized;
            Vector2 offset = miter * (halfWidth / Mathf.Max(Vector2.Dot(miter, n0), 0.5f));
            // Slightly in front of the panel, so it never fights the glass.
            vertices.Add((Vector3)(p - offset) + new Vector3(0, 0, -0.001f));
            vertices.Add((Vector3)(p + offset) + new Vector3(0, 0, -0.001f));
            uvs.Add(new Vector2(along, 0));
            uvs.Add(new Vector2(along, 1));
            var tint = new Color(1, 1, 1, flare[i % n]);
            colors.Add(tint);
            colors.Add(tint);
            if (i > 0 && !open[i - 1])
            {
                int v = 2 * i;
                triangles.AddRange(new[] { v - 2, v - 1, v, v - 1, v + 1, v });
            }
        }
        borderMesh.Clear();
        borderMesh.SetVertices(vertices);
        borderMesh.SetUVs(0, uvs);
        borderMesh.SetColors(colors);
        borderMesh.SetTriangles(triangles, 0);
        borderMesh.RecalculateBounds();
    }

    // Outward normal of the outline's segment a→b; the outline is convex around the origin.
    static Vector2 Outward(Vector2 a, Vector2 b)
    {
        Vector2 d = (b - a).normalized, normal = new Vector2(d.y, -d.x);
        return Vector2.Dot(normal, (a + b) / 2) < 0 ? -normal : normal;
    }

    /// The octagon filled from its centre, a little behind the panel. uv.x is 0 at the centre and 1 at the outline
    /// (for the edge tint), uv.y 0 at the bottom and 1 at the top (for the sheen).
    void BuildGlass(Vector2[] corners, float h)
    {
        var vertices = new List<Vector3> { new Vector3(0, 0, 0.002f) };
        var uvs = new List<Vector2> { new Vector2(0, 0.5f) };
        var triangles = new List<int>();
        for (int i = 0; i < corners.Length; i++)
        {
            vertices.Add(new Vector3(corners[i].x, corners[i].y, 0.002f));
            uvs.Add(new Vector2(1, (corners[i].y + h) / (2 * h)));
            triangles.AddRange(new[] { 0, 1 + i, 1 + (i + 1) % corners.Length });
        }
        glassMesh.Clear();
        glassMesh.SetVertices(vertices);
        glassMesh.SetUVs(0, uvs);
        glassMesh.SetTriangles(triangles, 0);
        glassMesh.RecalculateBounds();
    }

    void OnDestroy()
    {
        foreach (Object o in new Object[] { border, glass, borderMesh, glassMesh, diamond, aiMaterial })
            if (o != null)
                Destroy(o);
        if (handleMaterials != null)
            foreach (var m in handleMaterials)
                Destroy(m);
    }
}
