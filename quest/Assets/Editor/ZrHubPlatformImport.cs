using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// Brings the Hub's platform from Blender (art/hub/platform.py: build, bake, export) into the Hub scene: texture
/// sizes, the materials its Blender materials map to, and the instance in the scene. Safe to run again after every
/// export; it only fills in what's missing and resets the values below.
public static class ZrHubPlatformImport
{
    const string Dir = "Assets/Environments/Hub/";
    static readonly Color Cyan = new Color(0.25f, 0.85f, 1f), Amber = new Color(1f, 0.45f, 0.08f);

    [MenuItem("zr/Import Hub Platform")]
    public static void Import()
    {
        AssetDatabase.Refresh();
        foreach (var (texture, size) in new[] { ("PlatformDeckLit", 4096), ("PlatformCanopyLit", 2048), ("PlatformUndersideLit", 1024), ("PlatformMap", 2048) })
            TextureSize(texture, size);

        var deck = Copy("HubDeck", "PlatformDeck", "PlatformDeckLit");
        var canopy = Copy("HubDeck", "PlatformCanopy", "PlatformCanopyLit");
        var underside = Copy("HubTower", "PlatformUnderside", "PlatformUndersideLit");
        var centre = Copy("HubGlass", "PlatformCenter", "PlatformMap");
        var amber = Copy("HubInlay", "PlatformAmber", null);
        amber.SetColor("_BaseColor", Amber);
        var cyan = AssetDatabase.LoadAssetAtPath<Material>(Dir + "HubInlay.mat");

        // A dark floor: a faint blue sheen of the sky rather than the sunset. It marks the stencil and draws after
        // what stands on it, so the reflections show only where the floor is in view (zr/Glow).
        deck.SetFloat("_Gloss", 0.22f);
        deck.SetFloat("_Facing", 0.015f);
        deck.SetColor("_SkyTint", new Color(0.18f, 0.3f, 0.5f, 1));
        deck.SetFloat("_StencilRef", 1);
        deck.renderQueue = 2010;
        canopy.SetColor("_SkyTint", new Color(0.3f, 0.4f, 0.55f, 1));
        centre.shader = Shader.Find("zr/HoloMap");
        centre.renderQueue = -1;
        centre.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "PlatformMap.png"));

        var materials = new (string, Material)[]
        {
            ("PlatformDeckLit", deck), ("PlatformCanopyLit", canopy), ("PlatformUndersideLit", underside),
            ("PlatformMap", centre), ("PlatformCyan", cyan), ("PlatformAmber", amber), ("PlatformRailGlass", RailGlass()),
            ("PlatformHaloCyan", Glow("PlatformHaloCyan", Cyan, false)), ("PlatformHaloAmber", Glow("PlatformHaloAmber", Amber, false)),
            ("PlatformReflCyan", Glow("PlatformReflCyan", Cyan, true)), ("PlatformReflAmber", Glow("PlatformReflAmber", Amber, true)),
        };
        foreach (var (_, m) in materials)
            EditorUtility.SetDirty(m);
        AssetDatabase.SaveAssets();

        var model = (ModelImporter)AssetImporter.GetAtPath(Dir + "Platform.fbx");
        model.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
        foreach (var (name, m) in materials)
            model.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), name), m);
        model.importCameras = false;
        model.importLights = false;
        model.importAnimation = false;
        model.animationType = ModelImporterAnimationType.None;
        model.SaveAndReimport();

        PlaceInHub();
    }

    static void TextureSize(string texture, int size)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(Dir + texture + ".png");
        importer.maxTextureSize = size;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = size;
        android.format = TextureImporterFormat.ASTC_6x6;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
    }

    /// A material made from one of the old Hub's (same shader and settings), with the platform's own texture.
    static Material Copy(string from, string to, string baseMap)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(Dir + to + ".mat");
        if (m == null)
        {
            m = new Material(AssetDatabase.LoadAssetAtPath<Material>(Dir + from + ".mat"));
            AssetDatabase.CreateAsset(m, Dir + to + ".mat");
        }
        if (baseMap != null)
            m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + baseMap + ".png"));
        return m;
    }

    static Material RailGlass()
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformRailGlass.mat");
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            AssetDatabase.CreateAsset(m, Dir + "PlatformRailGlass.mat");
        }
        m.SetFloat("_Surface", 1);
        m.SetFloat("_Blend", 0);
        m.SetFloat("_Cull", 0);
        m.SetFloat("_ZWrite", 0);
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_SrcBlendAlpha", 1);
        m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        m.renderQueue = 3000;
        m.SetColor("_BaseColor", new Color(0.05f, 0.16f, 0.22f, 0.22f));
        return m;
    }

    /// zr/Glow as a halo around the strips, or as their reflection under the floor.
    static Material Glow(string name, Color color, bool reflection)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(Dir + name + ".mat");
        if (m == null)
        {
            m = new Material(Shader.Find("zr/Glow"));
            AssetDatabase.CreateAsset(m, Dir + name + ".mat");
        }
        m.SetColor("_Color", color);
        if (reflection)
        {
            m.SetFloat("_Intensity", 0.35f);
            m.SetFloat("_Falloff", 3);
            m.SetFloat("_Core", 1.5f);
            m.SetFloat("_CoreFalloff", 40);
            m.SetFloat("_Fade", 0.3f);
            m.SetFloat("_Fresnel", 1);
            m.SetFloat("_ZTest", (float)CompareFunction.Always);
            m.SetFloat("_StencilRef", 1);
            m.SetFloat("_StencilComp", (float)CompareFunction.Equal);
        }
        else
        {
            m.SetFloat("_Intensity", 0.45f);
            m.SetFloat("_Falloff", 4);
            m.SetFloat("_Core", 0);
            m.SetFloat("_Fade", 0);
            m.SetFloat("_Fresnel", 0);
            m.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
            m.SetFloat("_StencilRef", 0);
            m.SetFloat("_StencilComp", (float)CompareFunction.Always);
        }
        return m;
    }

    /// The platform replaces the first Hub's deck and consoles, which stay in the scene switched off until the new
    /// consoles are in; the walk area stops just inside the rail plinth's step.
    static void PlaceInHub()
    {
        var hub = EditorSceneManager.OpenScene(Dir + "Hub.unity", OpenSceneMode.Single);
        GameObject platform = null;
        foreach (var root in hub.GetRootGameObjects())
        {
            if (root.name == "Hub" || root.name == "Holo Displays")
                root.SetActive(false);
            if (root.name == "Platform")
                platform = root;
            if (root.name == "Walk Area")
                root.GetComponent<ZrWalkArea>().radius = 6.9f;
        }
        if (platform == null)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Platform.fbx");
            platform = (GameObject)PrefabUtility.InstantiatePrefab(prefab, hub);
            // Like the first Hub's model: Blender's export faces the other way.
            platform.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(0, 180, 0));
        }
        foreach (var r in platform.GetComponentsInChildren<MeshRenderer>())
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
        EditorSceneManager.MarkSceneDirty(hub);
        EditorSceneManager.SaveScene(hub);
        Debug.Log("zr: Hub platform imported");
    }
}
