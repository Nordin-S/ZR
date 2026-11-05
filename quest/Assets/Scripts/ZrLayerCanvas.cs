using UnityEngine;
using UnityEngine.UI;

/// A uGUI canvas shown as an OVROverlay layer: rendered into a texture by a camera of its own, shown on a quad.
/// UI meant to be seen with the panels (the debug console, the hand menu) must be a compositor layer itself, as the
/// panels are. An overlay covers the whole scene; given a hole shader, the canvas is an underlay instead, seen through
/// a hole at its quad like a panel, so what is nearer in the scene (a hand) covers it.
public class ZrLayerCanvas
{
    // Unnamed layer for the canvases, which sit far below the scene (beyond the eye cameras' far plane) so only
    // their own cameras ever render them.
    const int Layer = 31;

    public readonly Canvas Canvas;
    public readonly Transform Quad;
    readonly OVROverlay overlay;
    readonly Camera view;
    readonly GameObject hole;

    /// `slot` keeps canvases apart down there: each camera sees only its own. The quad is parented to `parent`,
    /// at its origin, for the caller to place; it starts hidden.
    public ZrLayerCanvas(string name, int slot, int width, int height, int compositionDepth, Color background, Transform parent,
        Shader holeShader = null)
    {
        // URP renders a camera only into a target with a depth buffer, and the texture must exist before the
        // first render pass uses it; otherwise nothing clears it and every frame's drawing piles up.
        var texture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        texture.Create();
        var camera = new GameObject($"{name} camera");
        camera.transform.position = new Vector3(slot * 100, -10000, 0);
        view = camera.AddComponent<Camera>();
        view.targetTexture = texture;
        view.stereoTargetEye = StereoTargetEyeMask.None; // renders the texture only, never to the headset
        view.cullingMask = 1 << Layer;
        view.clearFlags = CameraClearFlags.SolidColor;
        view.backgroundColor = background;
        view.orthographic = true;
        view.nearClipPlane = 0.1f;
        view.farClipPlane = 10;
        view.enabled = false;

        var canvasObject = new GameObject($"{name} canvas") { layer = Layer };
        Canvas = canvasObject.AddComponent<Canvas>();
        Canvas.renderMode = RenderMode.ScreenSpaceCamera;
        Canvas.worldCamera = view;
        Canvas.planeDistance = 1;

        // Built inactive so OVROverlay creates its layer only once the texture is set.
        var quad = new GameObject($"{name} layer");
        quad.SetActive(false);
        Quad = quad.transform;
        Quad.SetParent(parent, false);
        overlay = quad.AddComponent<OVROverlay>();
        overlay.currentOverlayType = holeShader != null ? OVROverlay.OverlayType.Underlay : OVROverlay.OverlayType.Overlay;
        overlay.currentOverlayShape = OVROverlay.OverlayShape.Quad;
        overlay.compositionDepth = compositionDepth;
        overlay.isDynamic = true; // the texture is redrawn every frame
        overlay.textures = new Texture[] { texture, null }; // one texture for both eyes
        overlay.enabled = false;
        if (holeShader != null)
        {
            // The layer's own quad (-0.5..0.5, scaled with it), shown only with the layer: a hole with nothing
            // behind it shows black.
            hole = new GameObject($"{name} hole");
            hole.transform.SetParent(Quad, false);
            hole.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            var r = hole.AddComponent<MeshRenderer>();
            r.sharedMaterial = new Material(holeShader);
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            hole.SetActive(false);
        }
        quad.SetActive(true);
    }

    /// What the canvas is drawn on: the colour behind its UI.
    public Color Background
    {
        get => view.backgroundColor;
        set => view.backgroundColor = value;
    }

    public bool Visible
    {
        get => overlay.enabled;
        set
        {
            overlay.enabled = value;
            view.enabled = value;
            if (hole != null)
                hole.SetActive(value);
        }
    }

    /// A child of the canvas on the canvas's layer, so its camera renders it.
    public RectTransform Add(string name, Transform under = null)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = Layer };
        go.transform.SetParent(under != null ? under : Canvas.transform, false);
        return (RectTransform)go.transform;
    }

    public static Text Label(RectTransform rect, int size)
    {
        var text = rect.gameObject.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = size;
        text.color = Color.white;
        text.supportRichText = true;
        return text;
    }
}
