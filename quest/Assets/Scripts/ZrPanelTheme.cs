using UnityEngine;

/// How panel frames look in each state. One asset (Resources/ZrPanelTheme) holds the values; frames read it every
/// frame, so editing it in the inspector or assigning another to [Current] restyles every panel at once.
///
/// The Quest pipeline renders without HDR, and full-screen bloom costs too much fill rate in VR, so "glow" is
/// geometry: the border is an additive strip with a bright core and a soft falloff, and intensity past 1 turns
/// the core white instead of feeding a bloom pass.
[CreateAssetMenu(menuName = "zr/Panel Theme")]
public class ZrPanelTheme : ScriptableObject
{
    [Header("Inactive: not pointed at")]
    [ColorUsage(false, true)] public Color inactiveColor = new Color(0.1f, 0.8f, 1f);
    public float inactiveIntensity = 0.6f;

    [Header("Active: pointed at (Pointer mode)")]
    [ColorUsage(false, true)] public Color activeColor = new Color(1f, 0.45f, 0.05f);
    public float activeIntensity = 1.2f;
    // Extra intensity on becoming active, fading over activeFlashSeconds.
    public float activeFlash = 1.5f;
    public float activeFlashSeconds = 0.35f;
    // How much brighter the chamfered corners burn when active.
    public float activeCornerFlare = 1.5f;

    [Header("Edit: grabbed")]
    [ColorUsage(false, true)] public Color editColor = new Color(0.75f, 0.95f, 1f);
    public float editIntensity = 1f;
    // The border becomes a marching dashed line, in metres along the border.
    public float dashPeriod = 0.03f;
    public float dashSpeed = 0.05f;

    [Header("Shape, in metres")]
    // Space between the window's edge and the border line.
    public float gap = 0.035f;
    // Width of the bright line inside the strip, and of the whole strip with its glow.
    public float borderThickness = 0.003f;
    public float glowWidth = 0.02f;
    // 45° corner cut. Kept under about twice the gap, or it cuts into the window's corner.
    public float chamfer = 0.07f;
    // How far the corner flare reaches along each straight edge.
    public float cornerFlareLength = 0.08f;
    // Share of the top and bottom edges left open in their middle; 0 closes them.
    [Range(0, 0.9f)] public float edgeBreak = 0.3f;

    [Header("Edit-mode handles")]
    // Diamond size, and how far outside the border line they float.
    public float handleSize = 0.022f;
    public float handleOffset = 0.015f;
    public float handleIntensity = 1.2f;
    // Under the ray a handle grows and its core burns white.
    public float handleHoverIntensity = 3.5f;
    public float handleHoverScale = 1.4f;
    // How close the ray must pass, at 1 m; it widens with distance so far panels stay easy to hit.
    public float handleHoverRadius = 0.035f;

    [Header("Glass behind the frame")]
    public Color glassTint = new Color(0.02f, 0.04f, 0.06f);
    [Range(0, 1)] public float backgroundOpacity = 0.55f;

    [Header("Transitions")]
    public float transitionSeconds = 0.15f;
    public AnimationCurve transitionCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

    [Header("Visible to AI: the marker in the top edge's gap")]
    // The orb's gold: the orb is Claude's presence in the Hub.
    [ColorUsage(false, true)] public Color aiColor = new Color(1f, 0.75f, 0.3f);
    public float aiIntensity = 1.2f;
    // Its size in metres, and how long one slow breath of its glow takes.
    public float aiMarkerSize = 0.03f;
    public float aiBreathSeconds = 4f;

    [Header("Shaders (referenced here so builds include them)")]
    public Shader borderShader;
    public Shader glassShader;
    public Shader holeShader;

    static ZrPanelTheme current;

    /// The theme panels use: the Resources asset unless another was assigned.
    public static ZrPanelTheme Current
    {
        get
        {
            if (current == null)
                current = Resources.Load<ZrPanelTheme>("ZrPanelTheme");
            if (current == null)
            {
                Debug.LogWarning("zr: no Resources/ZrPanelTheme asset; panels get default colours and no frame");
                current = CreateInstance<ZrPanelTheme>();
            }
            return current;
        }
        set => current = value;
    }
}
