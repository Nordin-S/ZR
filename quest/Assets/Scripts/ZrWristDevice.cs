using UnityEngine;

/// The device on the left wrist (spec: Hands and Wrist Hub, the band): the model art/wrist-device/device.py builds,
/// or the user's Tripo model tripo.py readies, on the inside of the tracked left wrist, shown while the drawn left hand
/// is. Its materials come in by name from the FBX and are swapped for zr/Device ones, so the look lives here rather
/// than in the importer: device.py's four flat ones, or tripo.py's one with its texture.
public class ZrWristDevice : MonoBehaviour
{
    // A watch sits behind the wrist joint, on the forearm, where the wrist doesn't bend under it (metres along the
    // arm, toward the elbow), and a little off the joint toward the device's face: level with it, the band's face
    // sank into the skin (the user's calls, 2026-11-06, with the face on the back of the wrist).
    const float BehindWrist = 0.015f, AboveWrist = 0.002f;
    // The model fits a 6.2 x 4.6 cm wrist; Meta's hand is a little slimmer.
    const float Scale = 0.9f;

    Transform device;
    static Texture2D color;
    // The model's highest point above its origin, scaled: where the face is.
    static float faceHeight;

    /// The device's face this frame, and its outward normal: where the hub's light cone starts. False while the
    /// device isn't shown.
    public static bool Face(out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        if (faceHeight <= 0 || !Place(out Vector3 p, out Quaternion r))
            return false;
        normal = r * Vector3.up;
        at = p + normal * faceHeight;
        return true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => new GameObject("zr wrist device").AddComponent<ZrWristDevice>();

    void Start()
    {
        var model = Resources.Load<GameObject>("Wrist/wrist-device");
        var shader = Resources.Load<Shader>("Wrist/ZrDevice");
        color = Resources.Load<Texture2D>("Wrist/wrist-device-color");
        if (model == null || shader == null)
        {
            Debug.LogWarning("zr: no wrist device model or shader");
            enabled = false;
            return;
        }
        device = Instantiate(model).transform;
        device.name = "zr wrist device model";
        device.localScale = Vector3.one * Scale;
        foreach (var r in device.GetComponentsInChildren<MeshRenderer>())
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                mats[i] = Material(shader, mats[i].name);
            r.sharedMaterials = mats;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
        device.gameObject.SetActive(false);
        float top = 0;
        foreach (var f in device.GetComponentsInChildren<MeshFilter>())
            top = Mathf.Max(top, f.sharedMesh.bounds.max.y * f.transform.localScale.y);
        faceHeight = top * Scale;
    }

    // device.py's materials, for a display without bloom: the glow is as bright as it can be, not HDR.
    static Material Material(Shader shader, string name)
    {
        var m = new Material(shader) { name = name };
        if (name.StartsWith("wrist-textured") && color != null)
        {
            Set(m, Color.white, 0, 0.3f, Color.black);
            m.SetTexture("_BaseMap", color);
            m.EnableKeyword("_TEXTURED");
        }
        else if (name.StartsWith("wrist-metal"))
            Set(m, new Color(0.32f, 0.34f, 0.37f), 1, 0.28f, Color.black);
        else if (name.StartsWith("wrist-glow"))
            Set(m, Color.black, 0, 0.5f, new Color(0.25f, 0.9f, 1f));
        else if (name.StartsWith("wrist-lens"))
            Set(m, new Color(0.003f, 0.010f, 0.016f), 0, 0.03f, new Color(0.02f, 0.10f, 0.14f));
        else
            Set(m, new Color(0.010f, 0.012f, 0.016f), 0, 0.16f, Color.black);
        return m;
    }

    static void Set(Material m, Color color, float metallic, float roughness, Color emission)
    {
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Roughness", roughness);
        m.SetColor("_Emission", emission);
    }

    // After the skeleton's bones have moved this frame.
    void LateUpdate()
    {
        bool shown = Place(out Vector3 at, out Quaternion rotation);
        device.gameObject.SetActive(shown);
        if (shown)
            device.SetPositionAndRotation(at, rotation);
    }

    static bool Place(out Vector3 at, out Quaternion rotation)
    {
        at = default;
        rotation = default;
        if (!ZrInput.LeftWristPose(out Pose wrist))
            return false;
        // The model's -Z is toward the hand and +Y out of its face; turned round the arm so the face is on the
        // inside of the wrist, where the hub shows over the palm (the user's call, 2026-11-06).
        rotation = wrist.rotation * Quaternion.Euler(0, 180, 180);
        at = wrist.position - wrist.forward * BehindWrist + (rotation * Vector3.up) * AboveWrist;
        return true;
    }
}
