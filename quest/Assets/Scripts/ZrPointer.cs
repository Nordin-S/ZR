using UnityEngine;

/// The dot where the right ray (controller or pinch ray, ZrInput) hits a panel in Pointer mode. With zr-hypr's per-surface input the
/// desktop cursor never moves, so captured frames show no pointer; the headset draws its own. It is also ahead of
/// the stream: it moves with this frame's ray, not with a frame that went through the host and the encoder.
///
/// Like the console it is an overlay layer, since the panels' layers cover all scene geometry: in front of the
/// panels and the hand menu, behind the console.
///
/// With a hand, a ring round the dot closes onto it as the index pinch closes, and is bright once it presses: the
/// feedback a hand gets instead of a trigger's travel and haptics.
public class ZrPointer : MonoBehaviour
{
    public const int CompositionDepth = ZrConsole.CompositionDepth + 1;
    const int TextureSize = 64;
    // Diameter as a fraction of the distance from the eyes, so the dot looks the same size near and far: about
    // 0.7 degrees, a little larger than a desktop cursor at arm's length.
    const float AngularSize = 0.012f;
    static readonly Vector3 Hidden = new Vector3(0, -10000, 0);
    // The ring's diameter, in dot diameters, with the pinch open and at the press.
    const float RingOpen = 3.2f, RingClosed = 1.5f;

    /// The hand's index pinch toward a press, 0-1, or -1 for no ring (a controller). Set by ZrInput.
    public static float Pinch = -1;

    static ZrPointer instance;

    Transform quad, ring;
    OVROverlay ringOverlay;
    Transform eyes;
    // The nearest hit any panel reported this frame; panels report in their Update, the dot moves in LateUpdate.
    bool hit;
    Vector3 hitPoint;
    Quaternion hitRotation;
    float hitDistance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr pointer").AddComponent<ZrPointer>();

    /// A panel facing `rotation` is pointed at, at `point`. Called each frame the ray is on a panel in Pointer mode.
    public static void Show(Vector3 point, Quaternion rotation, float distance)
    {
        if (instance == null || (instance.hit && distance >= instance.hitDistance))
            return;
        instance.hit = true;
        instance.hitPoint = point;
        instance.hitRotation = rotation;
        instance.hitDistance = distance;
    }

    void Start()
    {
        var rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            Debug.LogWarning("zr: pointer has no OVRCameraRig to follow");
            enabled = false;
            return;
        }
        eyes = rig.centerEyeAnchor;

        // Built inactive so OVROverlay creates its layer only once the texture is set. Hidden by moving it away
        // rather than disabling it: a disabled OVROverlay destroys its layer, and it is shown and hidden often.
        var go = new GameObject("zr pointer layer");
        go.SetActive(false);
        quad = go.transform;
        quad.position = Hidden;
        var overlay = go.AddComponent<OVROverlay>();
        overlay.currentOverlayType = OVROverlay.OverlayType.Overlay;
        overlay.currentOverlayShape = OVROverlay.OverlayShape.Quad;
        overlay.compositionDepth = CompositionDepth;
        overlay.textures = new Texture[] { Dot(), null }; // one texture for both eyes
        go.SetActive(true);

        var ringGo = new GameObject("zr pointer ring");
        ringGo.SetActive(false);
        ring = ringGo.transform;
        ring.position = Hidden;
        ringOverlay = ringGo.AddComponent<OVROverlay>();
        ringOverlay.currentOverlayType = OVROverlay.OverlayType.Overlay;
        ringOverlay.currentOverlayShape = OVROverlay.OverlayShape.Quad;
        ringOverlay.compositionDepth = CompositionDepth;
        ringOverlay.textures = new Texture[] { Ring(), null };
        ringOverlay.overridePerLayerColorScaleAndOffset = true;
        ringGo.SetActive(true);
    }

    void LateUpdate()
    {
        if (!hit)
        {
            quad.position = Hidden;
            ring.position = Hidden;
            return;
        }
        quad.SetPositionAndRotation(hitPoint, hitRotation);
        float size = Vector3.Distance(eyes.position, hitPoint) * AngularSize;
        quad.localScale = new Vector3(size, size, 1);
        if (Pinch >= 0)
        {
            ring.SetPositionAndRotation(hitPoint, hitRotation);
            float r = size * Mathf.Lerp(RingOpen, RingClosed, Pinch);
            ring.localScale = new Vector3(r, r, 1);
            float a = Pinch >= 1 ? 1 : Mathf.Lerp(0.35f, 0.7f, Pinch);
            ringOverlay.colorScale = new Vector4(1, 1, 1, a);
        }
        else
            ring.position = Hidden;
        hit = false;
    }

    // A thin white ring with a dark edge either side, so it shows on light and dark windows alike.
    static Texture2D Ring()
    {
        var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false);
        var pixels = new Color32[TextureSize * TextureSize];
        float r = TextureSize / 2f;
        for (int y = 0; y < TextureSize; y++)
            for (int x = 0; x < TextureSize; x++)
            {
                // Distance from the ring's middle line, in pixels.
                float d = Mathf.Abs(Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)) - (r - 4));
                float alpha = Mathf.Clamp01(3.5f - d);
                byte c = (byte)(Mathf.Clamp01(2f - d) * 255);
                pixels[y * TextureSize + x] = new Color32(c, c, c, (byte)(alpha * 255));
            }
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    // White with a dark rim, so it shows on light and dark windows alike; the edge is antialiased in the alpha.
    static Texture2D Dot()
    {
        var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false);
        var pixels = new Color32[TextureSize * TextureSize];
        float r = TextureSize / 2f;
        for (int y = 0; y < TextureSize; y++)
            for (int x = 0; x < TextureSize; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)) / r;
                float alpha = Mathf.Clamp01((1 - d) * r);
                float white = Mathf.Clamp01((0.7f - d) * r);
                byte c = (byte)(Mathf.Lerp(0.1f, 1f, white) * 255);
                pixels[y * TextureSize + x] = new Color32(c, c, c, (byte)(alpha * 255));
            }
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }
}
