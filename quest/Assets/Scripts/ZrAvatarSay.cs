using UnityEngine;
using UnityEngine.UI;

/// What iris says (avatar spec, Claude in the loop: `say`): a card of warm light above her head, or above the orb
/// while she is in the core, turned to the user and held for its reading time (2 s and 0.3 s a word); the newest
/// replaces the last. A compositor layer like the toast, so its letters are as sharp as a panel's; sized by its
/// distance from the eyes, so they read the same wherever she stands. As low as the console, so the pointer and the
/// wrist hub draw over it.
public class ZrAvatarSay : MonoBehaviour
{
    const int Width = 1024, Height = 256, Padding = 28, FontSize = 34;
    // The card's width a metre from the eyes (m): its letters then about 0.6 degrees tall, a little more than a
    // panel's text at the same distance (14 px of a 1920 px window on a panel about as wide as it is far).
    const float WidthPerMetre = 0.4f;
    // Above her head, or the orb (m), clear of it; and how fast it follows (the share of the way a second).
    const float Above = 0.12f, AboveOrb = 0.35f, Follow = 8;
    public const float ReadBase = 2, ReadWord = 0.3f;

    ZrLayerCanvas layer;
    Text text;
    Transform eyes;
    float hideAt;
    bool placed;

    /// Shown now.
    public bool Showing => layer != null && layer.Visible;

    void Start()
    {
        var rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            enabled = false;
            return;
        }
        eyes = rig.centerEyeAnchor;
        layer = new ZrLayerCanvas("zr iris say", 3, Width, Height, ZrConsole.CompositionDepth,
            new Color(0.035f, 0.028f, 0.02f, 1), null);
        var rect = layer.Add("text");
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(Padding, Padding);
        rect.offsetMax = new Vector2(-Padding, -Padding);
        text = ZrLayerCanvas.Label(rect, FontSize);
        text.supportRichText = false;
        text.alignment = TextAnchor.MiddleCenter;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.color = new Color(1, 0.8f, 0.58f);
    }

    /// How long `words` hold (s).
    public static float ReadingTime(string words) =>
        ReadBase + ReadWord * words.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries).Length;

    /// Shows `words` from now for their reading time, where Over puts it; false before the layer exists.
    public bool Say(string words)
    {
        if (layer == null)
            return false;
        text.text = words;
        hideAt = Time.time + ReadingTime(words);
        placed = false;
        layer.Visible = true;
        return true;
    }

    /// Where it shows this frame: above `head` (her out) or the orb.
    public void Over(Vector3 head, bool orb)
    {
        if (!Showing)
            return;
        if (Time.time > hideAt)
        {
            layer.Visible = false;
            return;
        }
        float distance = Mathf.Max(0.5f, Vector3.Distance(eyes.position, head));
        float w = WidthPerMetre * distance, h = w * Height / Width;
        Vector3 at = head + Vector3.up * ((orb ? AboveOrb : Above) + h / 2);
        Vector3 to = at - eyes.position;
        var facing = Quaternion.LookRotation(to.sqrMagnitude > 1e-4f ? to : Vector3.forward);
        if (!placed)
            layer.Quad.SetPositionAndRotation(at, facing);
        else
        {
            float k = 1 - Mathf.Exp(-Follow * Time.deltaTime);
            layer.Quad.SetPositionAndRotation(Vector3.Lerp(layer.Quad.position, at, k),
                Quaternion.Slerp(layer.Quad.rotation, facing, k));
        }
        placed = true;
        layer.Quad.localScale = new Vector3(w, h, 1);
    }
}
