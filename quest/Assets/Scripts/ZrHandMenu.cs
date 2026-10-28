using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// The hand menu above the left controller, opened and closed with a tap on the left menu button and operated with
/// the right controller's ray and trigger. Rows: the debug console on or off, then every window the host offers.
/// A window on a panel is marked; trigger on a window's row shows it on a panel or takes it off.
///
/// An overlay layer like the console (ZrLayerCanvas), in front of the panels and behind the pointer, so the dot
/// shows where the ray is. While the ray is on the menu, panels behind it get no input ([Covers]).
public class ZrHandMenu : MonoBehaviour
{
    public const int CompositionDepth = ZrPointer.CompositionDepth + 1;
    /// Where the menu sits on the left controller, and its width and height in metres: the console goes above it.
    public static readonly Vector3 Position = new Vector3(0, 0.09f, 0.06f);
    public const float Size = 0.24f;
    const int TextureSize = 768;
    const int RowHeight = 48, Padding = 12, FontSize = 30;
    const int MaxRows = (TextureSize - 2 * Padding) / RowHeight;
    // Characters of "app — title" that fit on a row at FontSize.
    const int MaxLabel = 44;
    static readonly Color Background = new Color(0.05f, 0.05f, 0.08f, 1);
    static readonly Color Hover = new Color(0.25f, 0.3f, 0.45f, 1);
    static readonly Color Header = new Color(0.6f, 0.6f, 0.7f, 1);

    static ZrHandMenu instance;

    ZrLayerCanvas layer;
    ZrDesktop desktop;
    Transform aim;
    readonly List<Image> rowBackgrounds = new List<Image>();
    readonly List<Text> rowTexts = new List<Text>();
    // What each row does when picked; null for a header.
    readonly List<System.Action> actions = new List<System.Action>();
    int hovered = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => instance = new GameObject("zr hand menu").AddComponent<ZrHandMenu>();

    /// Whether the ray hits the open menu, which then takes it from any panel behind.
    public static bool Covers(Ray ray) => instance != null && instance.Hit(ray, out _, out _);

    void Start()
    {
        var rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig == null)
        {
            Debug.LogWarning("zr: hand menu has no OVRCameraRig to attach to");
            enabled = false;
            return;
        }
        aim = rig.rightControllerAnchor;
        desktop = FindFirstObjectByType<ZrDesktop>();

        layer = new ZrLayerCanvas("zr hand menu", 1, TextureSize, TextureSize, CompositionDepth, Background, rig.leftControllerAnchor);
        // Tilted back toward the eyes, like a wrist display.
        layer.Quad.localPosition = Position;
        layer.Quad.localRotation = Quaternion.Euler(45, 0, 0);
        layer.Quad.localScale = new Vector3(Size, Size, 1);
        for (int i = 0; i < MaxRows; i++)
        {
            var row = layer.Add($"row {i}");
            row.anchorMin = row.anchorMax = new Vector2(0, 1);
            row.pivot = new Vector2(0, 1);
            row.anchoredPosition = new Vector2(Padding, -Padding - i * RowHeight);
            row.sizeDelta = new Vector2(TextureSize - 2 * Padding, RowHeight);
            var background = row.gameObject.AddComponent<Image>();
            var label = layer.Add("label", row);
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.offsetMin = new Vector2(12, 0);
            label.offsetMax = new Vector2(-12, 0);
            var text = ZrLayerCanvas.Label(label, FontSize);
            text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            rowBackgrounds.Add(background);
            rowTexts.Add(text);
        }
    }

    void Update()
    {
        const OVRInput.Controller left = OVRInput.Controller.LTouch;
        // Holding the button with the stick sizes the console's text instead.
        if (OVRInput.GetUp(OVRInput.Button.Start, left) && !ZrConsole.SizedThisPress)
            layer.Visible = !layer.Visible;
        if (!layer.Visible)
            return;

        Build();
        var ray = new Ray(aim.position, aim.forward);
        hovered = -1;
        if (Hit(ray, out Vector3 point, out int row))
        {
            ZrPointer.Show(point, layer.Quad.rotation, Vector3.Distance(aim.position, point));
            if (row < actions.Count && actions[row] != null)
                hovered = row;
        }
        if (hovered >= 0 && OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch))
            actions[hovered]();
        for (int i = 0; i < MaxRows; i++)
            rowBackgrounds[i].color = i == hovered ? Hover : Background;
    }

    /// The rows, from the current state: rebuilt every frame the menu is open, which is cheap at this size.
    void Build()
    {
        actions.Clear();
        int n = 0;
        void Row(string label, System.Action action)
        {
            if (n >= MaxRows)
                return;
            rowTexts[n].text = label;
            rowTexts[n].color = action != null ? Color.white : Header;
            actions.Add(action);
            n++;
        }

        Row($"Console: {(ZrConsole.Shown ? "on" : "off")}", () => ZrConsole.Shown = !ZrConsole.Shown);
        Row("Windows", null);
        if (desktop != null)
            foreach (var w in desktop.Windows)
            {
                var (id, shown) = (w.Key, w.Value.Shown);
                string label = $"{w.Value.App} — {w.Value.Title}";
                if (label.Length > MaxLabel)
                    label = label.Substring(0, MaxLabel - 1) + "…";
                // A filled dot marks the windows on panels.
                Row($"{(shown ? "●" : "○")} {label}", () => desktop.Show(id, !shown));
            }
        for (int i = n; i < MaxRows; i++)
            rowTexts[i].text = "";
    }

    /// Where the ray meets the open menu, and the row there (rows count from the top, past the padding).
    bool Hit(Ray ray, out Vector3 point, out int row)
    {
        point = default;
        row = -1;
        if (layer == null || !layer.Visible)
            return false;
        Transform q = layer.Quad;
        if (!new Plane(q.forward, q.position).Raycast(ray, out float distance))
            return false;
        point = ray.GetPoint(distance);
        // Local coordinates divide out the quad's scale, so it spans -0.5..0.5 either way.
        Vector3 p = q.InverseTransformPoint(point);
        if (Mathf.Abs(p.x) > 0.5f || Mathf.Abs(p.y) > 0.5f)
            return false;
        float y = (0.5f - p.y) * TextureSize - Padding;
        row = y >= 0 ? (int)(y / RowHeight) : -1;
        return true;
    }
}
