using UnityEngine;
using UnityEngine.SceneManagement;

/// Gives an environment the VR UI's colours (ZrTheme: zr's own, or the desktop's Omarchy theme), so the world
/// changes with the menu and panel frames when the user switches themes. Copies of the materials take the colours;
/// the assets themselves are never changed (in the editor they would be saved). The ambient light takes them too: it's
/// the only light here, and what the controller models (URP Lit) are lit by.
public class ZrEnvironmentColors : MonoBehaviour
{
    public Material sky;
    public Renderer floor;

    Material skyCopy, floorCopy;
    Color applied;
    bool active; // whether this scene's render settings were set since it became the active scene

    void Start()
    {
        skyCopy = new Material(sky);
        floorCopy = floor.material;
    }

    void Update()
    {
        // RenderSettings belong to the active scene, which this one becomes only once ZrEnvironment has loaded it.
        if (SceneManager.GetActiveScene() != gameObject.scene)
        {
            active = false;
            return;
        }
        // Background stands in for the whole palette: ZrTheme sets all its colours at once.
        if (!active || ZrTheme.Background != applied)
            Apply();
    }

    void Apply()
    {
        active = true;
        applied = ZrTheme.Background;
        RenderSettings.skybox = skyCopy;
        Color background = ZrTheme.Background, hover = ZrTheme.Hover;
        Color horizon = Color.Lerp(background, hover, 0.6f);
        skyCopy.SetColor("_Zenith", background);
        skyCopy.SetColor("_Horizon", horizon);
        skyCopy.SetColor("_Ground", background * 0.7f);
        floorCopy.SetColor("_Floor", background * 0.8f);
        floorCopy.SetColor("_Line", Color.Lerp(background, hover, 0.8f));
        floorCopy.SetColor("_Fade", horizon);
        RenderSettings.ambientLight = Color.Lerp(horizon, Color.white, 0.5f);
    }

    void OnDestroy()
    {
        Destroy(skyCopy);
        Destroy(floorCopy);
    }
}
