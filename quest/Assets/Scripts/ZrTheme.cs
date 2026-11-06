using System.Collections.Generic;
using UnityEngine;

/// The VR UI's colours: zr's own look, or the desktop's current Omarchy theme (the host's `theme` status module,
/// proto/wire.md), following it when the user switches themes on the desktop. The choice is the user's, from the
/// hand menu, and kept across runs.
///
/// The hand menu and the toast read the colours here every frame; panel frames get a copy of the ZrPanelTheme asset
/// with its colours replaced, so everything else about the frames (sizes, glow, timing) stays as designed.
public class ZrTheme : MonoBehaviour
{
    const string Pref = "zr.theme.omarchy";

    // zr's own look.
    static readonly Color ZrBackground = new Color(0.05f, 0.05f, 0.08f, 1);
    static readonly Color ZrRaised = new Color(0.08f, 0.08f, 0.13f, 1);
    static readonly Color ZrHover = new Color(0.25f, 0.3f, 0.45f, 1);
    static readonly Color ZrText = Color.white;
    static readonly Color ZrDim = new Color(0.65f, 0.65f, 0.75f, 1);
    // The Hub's and the wrist device's glowing cyan.
    static readonly Color ZrAccent = new Color(0.25f, 0.9f, 1f, 1);
    // The hub's second light, the concept's violet.
    static readonly Color ZrAccent2 = new Color(0.55f, 0.35f, 1f, 1);

    /// Menu background, a raised surface on it (the toast), a hovered row, text, text that isn't an action, and the
    /// wrist hub's light and its second colour.
    public static Color Background = ZrBackground, Raised = ZrRaised, Hover = ZrHover, Text = ZrText, Dim = ZrDim,
        Accent = ZrAccent, Accent2 = ZrAccent2;

    /// Whether the Omarchy theme is in use (when the host sends one).
    public static bool Omarchy
    {
        get => PlayerPrefs.GetInt(Pref, 1) == 1;
        set
        {
            PlayerPrefs.SetInt(Pref, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    /// The desktop theme's name ("tokyo-night"), or null while the host hasn't sent one.
    public static string DesktopTheme { get; private set; }

    ZrDesktop desktop;
    string applied; // the state and choice the colours were last set from
    ZrPanelTheme panelTheme; // the copy panels use while the Omarchy theme is in use

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => new GameObject("zr theme").AddComponent<ZrTheme>();

    void Start() => desktop = FindFirstObjectByType<ZrDesktop>();

    void Update()
    {
        string state = null;
        if (desktop != null && desktop.Status.TryGetValue("theme", out var s) && s != "")
            state = s;
        string key = $"{Omarchy}\n{state}";
        if (key == applied)
            return;
        applied = key;
        var palette = Parse(state, out string name);
        DesktopTheme = name;
        if (Omarchy && palette != null)
            Apply(palette, name);
        else
            UseZr();
    }

    void Apply(Dictionary<string, Color> p, string name)
    {
        Color C(string key, Color fallback) => p.TryGetValue(key, out var c) ? c : fallback;
        Background = C("background", ZrBackground);
        Raised = C("lighter_background", Background);
        // Muted is the palette's subdued tone a step up from the background: a hover that still reads in a headset.
        Hover = C("muted", C("selection", ZrHover));
        Text = C("bright_foreground", C("foreground", ZrText));
        Dim = C("foreground", ZrDim);
        Accent = C("accent", ZrAccent);
        Accent2 = C("magenta", C("purple", Accent));

        // A fresh copy of the asset per theme: the asset itself is never changed (in the editor it would be saved),
        // and colours the palette lacks stay the asset's.
        if (panelTheme != null)
            Destroy(panelTheme);
        ZrPanelTheme.Current = null;
        panelTheme = Instantiate(ZrPanelTheme.Current);
        panelTheme.inactiveColor = C("accent", panelTheme.inactiveColor);
        panelTheme.activeColor = C("orange", C("yellow", panelTheme.activeColor));
        panelTheme.editColor = C("bright_foreground", panelTheme.editColor);
        panelTheme.glassTint = C("darker_background", panelTheme.glassTint);
        ZrPanelTheme.Current = panelTheme;
        Debug.Log($"zr: theme {name} from the desktop");
    }

    // Not Reset: Unity calls a MonoBehaviour's Reset in the editor.
    void UseZr()
    {
        Background = ZrBackground;
        Raised = ZrRaised;
        Hover = ZrHover;
        Text = ZrText;
        Dim = ZrDim;
        Accent = ZrAccent;
        Accent2 = ZrAccent2;
        // Null makes Current load the asset again.
        ZrPanelTheme.Current = null;
        if (panelTheme != null)
            Destroy(panelTheme);
        Debug.Log("zr: theme zr");
    }

    /// The `theme` module's state: `name, mode`, then `key, #rrggbb` lines. Null if there's none.
    static Dictionary<string, Color> Parse(string state, out string name)
    {
        name = null;
        if (state == null)
            return null;
        var lines = state.Split('\n');
        name = lines[0].Split('\t')[0];
        var palette = new Dictionary<string, Color>();
        for (int i = 1; i < lines.Length; i++)
        {
            var f = lines[i].Split('\t');
            if (f.Length == 2 && ColorUtility.TryParseHtmlString(f[1], out var c))
                palette[f[0]] = c;
        }
        return palette;
    }
}
