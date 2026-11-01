using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// Brings the Hub's platform from Blender (art/hub/platform.py: build, bake, export) into the Hub scene: texture
/// sizes, the materials its Blender materials map to, and the instance in the scene. Safe to run again after every
/// export; it only fills in what's missing and resets the values below.
public static class ZrHubPlatformImport
{
    const string Dir = "Assets/Environments/Hub/";
    static readonly Color Amber = new Color(1f, 0.45f, 0.08f);

    [MenuItem("zr/Import Hub Platform")]
    public static void Import()
    {
        AssetDatabase.Refresh();
        foreach (var (texture, size) in new[] { ("PlatformDeckLit", 4096), ("PlatformCanopyLit", 2048), ("PlatformUndersideLit", 1024), ("PlatformMap", 2048),
                     ("PlatformScreen", 1024), ("PlatformCeilingLit", 2048) })
            TextureSize(texture, size);

        var deck = Copy("HubDeck", "PlatformDeck", "PlatformDeckLit");
        var canopy = Copy("HubDeck", "PlatformCanopy", "PlatformCanopyLit");
        var underside = Copy("HubTower", "PlatformUnderside", "PlatformUndersideLit");
        var ceiling = Copy("HubDeck", "PlatformCeiling", "PlatformCeilingLit");
        var screen = Shaded("PlatformScreen", "zr/HoloScreen");
        screen.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "PlatformScreen.png"));
        screen.SetFloat("_Intensity", 2f);
        var centre = Copy("HubGlass", "PlatformCenter", "PlatformMap");
        var amber = Copy("HubInlay", "PlatformAmber", null);
        amber.SetColor("_BaseColor", Amber);
        var cyan = AssetDatabase.LoadAssetAtPath<Material>(Dir + "HubInlay.mat");

        centre.shader = Shader.Find("zr/HoloMap");
        centre.renderQueue = -1;
        centre.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "PlatformMap.png"));
        // The same map recessed in the ceiling.
        var ceilingMap = Copy("PlatformCenter", "PlatformCeilingMap", "PlatformMap");

        var materials = new (string, Material)[]
        {
            ("PlatformDeckLit", deck), ("PlatformCanopyLit", canopy), ("PlatformUndersideLit", underside),
            ("PlatformScreen", screen), ("PlatformCeilingLit", ceiling), ("PlatformCeilingMap", ceilingMap),
            ("PlatformMap", centre), ("PlatformCyan", cyan), ("PlatformAmber", amber), ("PlatformRailGlass", RailGlass()),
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
        BakeReflections(deck, canopy, ceiling, underside);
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

    /// art/hub/detail.py's tile: data, not colour, and repeated across the platform. ASTC 4x4, since bigger blocks
    /// smear the scratches into the smudges.
    static Texture2D DetailTexture()
    {
        const string path = Dir + "HubDetail.png";
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.sRGBTexture = false;
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.anisoLevel = 4;
        importer.maxTextureSize = 1024;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = 1024;
        android.format = TextureImporterFormat.ASTC_4x4;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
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

    /// A material of its own on one of zr's shaders, created the first time.
    static Material Shaded(string name, string shader)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(Dir + name + ".mat");
        if (m == null)
        {
            m = new Material(Shader.Find(shader));
            AssetDatabase.CreateAsset(m, Dir + name + ".mat");
        }
        m.shader = Shader.Find(shader);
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

    /// The platform replaces the first Hub's deck and consoles; the walk area stops just inside the rail plinth's step.
    static void PlaceInHub()
    {
        var hub = EditorSceneManager.OpenScene(Dir + "Hub.unity", OpenSceneMode.Single);
        GameObject platform = null;
        foreach (var root in hub.GetRootGameObjects())
        {
            if (root.name == "Hub" || root.name == "Holo Displays")
                Object.DestroyImmediate(root);
            else if (root.name == "Platform")
                platform = root;
            else if (root.name == "Walk Area")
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
        Atmosphere(hub);
        Sound(hub);
        EditorSceneManager.MarkSceneDirty(hub);
        EditorSceneManager.SaveScene(hub);
        Debug.Log("zr: Hub platform imported");
    }

    /// The air around the platform: a beam from the ceiling's map down to the floor's, and the sky graded toward a blue
    /// dusk with haze along the horizon.
    static void Atmosphere(Scene hub)
    {
        GameObject beam = null;
        foreach (var root in hub.GetRootGameObjects())
            if (root.name == "Beam")
                beam = root;
        if (beam == null)
        {
            beam = new GameObject("Beam");
            SceneManager.MoveGameObjectToScene(beam, hub);
            beam.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            beam.AddComponent<MeshRenderer>();
        }
        // From the floor's map, just below the floor, to the ceiling's, up its well (art/hub/platform.py: GLASS_Z,
        // HOLO_Z).
        beam.transform.SetPositionAndRotation(new Vector3(0, 3.795f, 0), Quaternion.identity);
        beam.transform.localScale = new Vector3(1, 7.71f, 1);
        var renderer = beam.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = Shaded("HubBeam", "zr/Beam");
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        var sky = AssetDatabase.LoadAssetAtPath<Material>(Dir + "HubSkybox.mat");
        sky.shader = Shader.Find("zr/SkyGrade");
        sky.SetFloat("_Exposure", 0.9f);
        sky.SetFloat("_Saturation", 1.1f);
        sky.SetColor("_Shadows", new Color(0.7f, 0.82f, 1.15f));
        sky.SetColor("_Highlights", new Color(1.1f, 0.95f, 0.85f));
        sky.SetFloat("_Split", 0.5f);
        sky.SetColor("_Haze", new Color(0.3f, 0.42f, 0.62f));
        sky.SetFloat("_HazeAmount", 0.35f);
        sky.SetFloat("_HazeWidth", 0.1f);
        sky.SetFloat("_HazeBelow", 2f);
        EditorUtility.SetDirty(sky);
    }

    /// The Hub's sounds (art/hub/audio.py), played by ZrHubSound.
    static void Sound(Scene hub)
    {
        GameObject sound = null;
        foreach (var root in hub.GetRootGameObjects())
            if (root.name == "Sound")
                sound = root;
        if (sound == null)
        {
            sound = new GameObject("Sound", typeof(ZrHubSound));
            SceneManager.MoveGameObjectToScene(sound, hub);
        }
        var s = sound.GetComponent<ZrHubSound>();
        s.ambience = Clip("HubAmbience", AudioClipLoadType.CompressedInMemory);
        s.machine = Clip("HubMachine", AudioClipLoadType.DecompressOnLoad);
        s.beam = Clip("HubBeam", AudioClipLoadType.DecompressOnLoad);
        s.ping = Clip("HubPing", AudioClipLoadType.DecompressOnLoad);
        s.wind = Clip("HubWind", AudioClipLoadType.DecompressOnLoad);
        s.ship = Clip("HubShip", AudioClipLoadType.DecompressOnLoad);
        s.map = AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformCenter.mat");
        EditorUtility.SetDirty(s);
    }

    /// Vorbis on the Quest. The long ambience stays compressed in memory and decodes as it plays (~1.5 MB rather than
    /// 18); the short loops decode once.
    static AudioClip Clip(string name, AudioClipLoadType load)
    {
        var path = Dir + "Audio/" + name + ".wav";
        AssetDatabase.ImportAsset(path);
        var importer = (AudioImporter)AssetImporter.GetAtPath(path);
        var settings = importer.defaultSampleSettings;
        settings.loadType = load;
        settings.compressionFormat = AudioCompressionFormat.Vorbis;
        settings.quality = 0.6f;
        importer.defaultSampleSettings = settings;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
    }

    // The room the reflections are corrected for (zr/BakedGloss): a cylinder through the pillars, floor to ceiling,
    // captured at standing height in the middle.
    static readonly Vector3 ProbeAt = new Vector3(0, 1.5f, 0);
    const float RoomRadius = 9f, RoomCeiling = 7.4f;

    /// The whole Hub captured into a cube from the middle of the deck, which the platform's surfaces reflect instead
    /// of the bare sky: the floor then mirrors the pillars, the roof and the lights. Re-baked with every import,
    /// since it shows the geometry.
    [MenuItem("zr/Bake Hub Reflections")]
    public static void BakeReflections() => BakeReflections(
        AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformDeck.mat"),
        AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformCanopy.mat"),
        AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformCeiling.mat"),
        AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformUnderside.mat"));

    static void BakeReflections(Material deck, Material canopy, Material ceiling, Material underside)
    {
        var hub = EditorSceneManager.OpenScene(Dir + "Hub.unity", OpenSceneMode.Single);
        ReflectionProbe probe = null;
        foreach (var root in hub.GetRootGameObjects())
        {
            if (root.name == "Reflections")
                probe = root.GetComponent<ReflectionProbe>();
            if (root.name == "Platform")
                foreach (Transform part in root.transform)
                    GameObjectUtility.SetStaticEditorFlags(part.gameObject, StaticEditorFlags.ReflectionProbeStatic);
        }
        if (probe == null)
        {
            var go = new GameObject("Reflections");
            SceneManager.MoveGameObjectToScene(go, hub);
            probe = go.AddComponent<ReflectionProbe>();
        }
        probe.transform.position = ProbeAt;
        probe.mode = ReflectionProbeMode.Baked;
        probe.resolution = 512;
        probe.hdr = true;
        probe.size = new Vector3(2 * RoomRadius, 2 * RoomCeiling, 2 * RoomRadius);
        probe.importance = 0;
        const string path = Dir + "HubReflection.exr";
        if (!Lightmapping.BakeReflectionProbe(probe, path))
        {
            Debug.LogError("zr: Hub reflection bake failed");
            return;
        }
        var cube = AssetDatabase.LoadAssetAtPath<Cubemap>(path);
        var detail = DetailTexture();
        // Cool and dim: through the gaps between the pillars the cube holds the sunset, which turned the black floor
        // brown. On the deck subtle and blurred well down the mips: the pillars, the roof and the strips show as soft
        // shapes in a polished floor, not a mirror.
        var dusk = new Color(0.25f, 0.4f, 0.6f);
        foreach (var (m, gloss, facing, blur, bump) in new[] { (deck, 0.22f, 0.015f, 3.5f, 1.5f), (canopy, 0.25f, 0.02f, 2.5f, 1.5f), (ceiling, 0.3f, 0.03f, 2f, 1f), (underside, 0.22f, 0.015f, 3f, 1f) })
        {
            m.SetTexture("_Sky", cube);
            m.SetFloat("_Gloss", gloss);
            m.SetFloat("_Facing", facing);
            m.SetFloat("_Blur", blur);
            m.SetColor("_SkyTint", dusk);
            m.SetFloat("_ProbeRadius", RoomRadius);
            m.SetVector("_ProbeCenter", ProbeAt);
            m.SetFloat("_ProbeFloor", 0);
            m.SetFloat("_ProbeCeiling", RoomCeiling);
            m.SetTexture("_Detail", detail);
            m.SetFloat("_DetailScale", 4);
            m.SetFloat("_DetailNormal", bump);
            m.SetFloat("_DetailGloss", 1);
            EditorUtility.SetDirty(m);
        }
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(hub);
        EditorSceneManager.SaveScene(hub);
        Debug.Log("zr: Hub reflections baked");
    }
}
