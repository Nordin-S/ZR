using System.Collections.Generic;
using System.Linq;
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
        foreach (var (texture, size) in new[] { ("PlatformDeckLit", 8192), ("PlatformCanopyLit", 4096), ("PlatformUndersideLit", 1024),
                     ("PlatformCeilingLit", 4096) })
            TextureSize(texture, size);

        var deck = Copy("HubDeck", "PlatformDeck", "PlatformDeckLit");
        var canopy = Copy("HubDeck", "PlatformCanopy", "PlatformCanopyLit");
        var underside = Copy("HubTower", "PlatformUnderside", "PlatformUndersideLit");
        var ceiling = Copy("HubDeck", "PlatformCeiling", "PlatformCeilingLit");
        // The core's rings aren't baked (platform.py BAKED): black glass, all reflection; _BaseColor black (below).
        var rings = Copy("HubDeck", "PlatformRings", null);
        rings.SetTexture("_BaseMap", null);
        var amber = Inlay("PlatformAmber", Amber);
        var cyan = AssetDatabase.LoadAssetAtPath<Material>(Dir + "HubInlay.mat");

        var materials = new List<(string, Material)>
        {
            ("PlatformDeckLit", deck), ("PlatformCanopyLit", canopy), ("PlatformUndersideLit", underside),
            ("PlatformCeilingLit", ceiling), ("RingMetal", rings),
            ("PlatformCyan", cyan), ("PlatformAmber", amber), ("PlatformField", Field()), ("Wormhole", Wormhole()),
        };
        materials.AddRange(CoreMaterials());
        foreach (var (_, m) in materials)
            EditorUtility.SetDirty(m);
        AssetDatabase.SaveAssets();

        var model = (ModelImporter)AssetImporter.GetAtPath(Dir + "Platform.fbx");
        model.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
        // Remaps of materials the model no longer has would keep their old targets alive as dependencies.
        foreach (var key in model.GetExternalObjectMap().Keys.ToList())
            if (key.type == typeof(Material) && !materials.Exists(e => e.Item1 == key.name))
                model.RemoveRemap(key);
        foreach (var (name, m) in materials)
            model.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), name), m);
        model.importCameras = false;
        model.importLights = false;
        model.importAnimation = false;
        model.animationType = ModelImporterAnimationType.None;
        model.SaveAndReimport();

        CoreRadii();
        PlaceInHub();
        BakeReflections(deck, canopy, ceiling, underside, rings);
    }

    // The core's lights, in the colours art/hub/platform.py gives them (core), as far as an 8-bit eye buffer keeps a
    // colour: what Cycles has brighter than white is held at its hue here.
    // Since 2026-11-04 all gold like the reference's (platform.py GOLD, WHITE_HOT): each light white-hot along its
    // middle, the outer ones dimmer so the light gathers at the orb.
    static readonly Color RingDim = new Color(0.62f, 0.36f, 0.13f), RingAmber = new Color(1f, 0.62f, 0.25f),
        Hot = new Color(1f, 0.88f, 0.65f);

    /// The core's materials, by the names art/hub/platform.py gives them: its lines of light unlit like the deck's,
    /// the orb's layers on zr/Core, drawn inner first.
    static IEnumerable<(string, Material)> CoreMaterials()
    {
        foreach (var (name, colour) in new[] { ("RingDim", RingDim), ("RingAmber", RingAmber), ("RingHot", Hot),
                     ("CoreChip", Hot), ("CoreFrame", RingAmber), ("CoreSpark", new Color(1f, 0.8f, 0.5f)) })
            yield return (name, Inlay(name, colour));
        var a = CircuitTexture("CoreCircuitA");
        var b = CircuitTexture("CoreCircuitB");
        // Gold circuitry, fading where a shell turns away (there the box projection smears it into streaks); the outer
        // glass carries the crispest of it, the shells inside fainter, for depth.
        var gold = new Color(1f, 0.6f, 0.22f);
        // The pool a hot spot under the orb rather than a disc: the reference's gold spreads along the rings' lines.
        yield return ("RingPool", Core("RingPool", 3000, null, new Color(1f, 0.65f, 0.3f), 1.6f, radial: 3f));
        // The shells faint and only where they face the eye, so the glass's circuitry reads in front of them.
        yield return ("CoreShell2", Core("CoreShell2", 3001, b, gold, 0.2f, facing: 3f));
        yield return ("CoreShell1", Core("CoreShell1", 3002, a, gold, 0.25f, facing: 3f));
        // A thin gold fresnel round it, as the reference's has (2026-11-04, the user).
        var glass = Core("CoreGlass", 3003, b, new Color(1f, 0.78f, 0.5f), 1f, facing: 0.7f, rim: 1.2f, smoke: 0.08f);
        glass.SetFloat("_RimPower", 7);
        glass.SetColor("_Key", new Color(0.75f, 0.9f, 1f));
        glass.SetFloat("_KeyStrength", 1.2f);
        glass.SetColor("_RimColor", new Color(1f, 0.62f, 0.28f));
        glass.SetTexture("_Env", AssetDatabase.LoadAssetAtPath<Cubemap>(Dir + "HubReflection.exr"));
        glass.SetFloat("_EnvStrength", 2f);
        glass.SetColor("_Warm", new Color(1f, 0.6f, 0.25f));
        // The glowing plate under it lights its underside.
        glass.SetFloat("_WarmStrength", 1f);
        yield return ("CoreGlass", glass);
        yield return ("ChipBloom", Core("ChipBloom", 3004, null, new Color(1f, 0.6f, 0.25f), 1.8f, facing: 2));
    }

    static Material Inlay(string name, Color colour)
    {
        var m = Copy("HubInlay", name, null);
        m.shader = AssetDatabase.LoadAssetAtPath<Material>(Dir + "HubInlay.mat").shader;
        m.SetColor("_BaseColor", colour);
        return m;
    }

    static Material Core(string name, int queue, Texture2D circuit, Color colour, float strength, float facing = 0,
        float radial = 0, float rim = 0, float smoke = 0)
    {
        var m = Shaded(name, "zr/Core");
        m.renderQueue = queue;
        m.SetTexture("_Circuit", circuit != null ? circuit : Texture2D.whiteTexture);
        m.SetColor("_Color", colour);
        m.SetFloat("_Strength", strength);
        m.SetFloat("_Facing", facing);
        m.SetFloat("_Radial", radial);
        m.SetFloat("_Rim", rim);
        m.SetFloat("_Smoke", smoke);
        m.SetFloat("_Cull", (float)CullMode.Off);
        return m;
    }

    /// A circuit mask: data, not colour; its lines one or two texels wide, so ASTC 4x4, which keeps them.
    static Texture2D CircuitTexture(string name)
    {
        var path = Dir + name + ".png";
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.sRGBTexture = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.anisoLevel = 2;
        importer.maxTextureSize = 1024;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = 1024;
        android.format = TextureImporterFormat.ASTC_4x4;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// zr/Core projects the circuitry by the shell's radius, which is the mesh's own (in its units, whatever the FBX
    /// scale).
    static void CoreRadii()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Platform.fbx");
        foreach (var f in model.GetComponentsInChildren<MeshFilter>())
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(Dir + f.name + ".mat");
            if (m != null && m.shader.name == "zr/Core")
            {
                m.SetFloat("_Radius", f.sharedMesh.bounds.extents.x);
                EditorUtility.SetDirty(m);
            }
        }
        AssetDatabase.SaveAssets();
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

    // art/hub/materials.py's slices, in its order: glossy-black-metal, hexagon-floor, scifi-panel-15, scifi-panel-16,
    // brushed-black, metal-006, scifi-vent-3, gloss-panels; and the metres one repeat of each spans. Which one each
    // kind of surface gets has to match art/hub/platform.py (KINDS), which bakes the same materials onto the surfaces.
    static readonly float[] SurfaceSizes = { 7, 2, 2, 3, 1, 1, 3, 3 };
    // Black glass-like plates on the deck, dark gloss panels on pillars, roof and ceiling, brushed black trim: the
    // reference's clean obsidian, which the grimy grey sci-fi tiles weren't (look capture, 2026-11-03).
    static readonly Vector3Int SurfacePick = new Vector3Int(0, 7, 4); // floor, panels, trim
    const int RingSlice = 5;
    // How much of their colour platform.py's bake kept (KINDS), for the metals' reflections to match.
    static readonly Vector4 SurfaceAlbedo = new Vector4(1, 1, 1, 1);
    // And of their metallic: the dark gloss panels are pure metal, which bakes black.
    static readonly Vector4 SurfaceMetal = new Vector4(1, 0.5f, 1, 1);
    // The floor is authored a near-mirror (roughness 0.06): at the headset's 16 px per degree its fine reflections
    // alias into shimmer, so half as rough again; rougher still (3x) only blurs the sky away. The brushed trim twice
    // as rough, so a light's highlight runs along a rail and shows its shape.
    // 2026-11-03, the user: reflections still too sharp; the floor (and the pillars and ceiling, which share its kind)
    // twice as rough as authored.
    static readonly Vector4 SurfaceRough = new Vector4(2.2f, 1, 2, 1);
    // A lacquered obsidian like the reference's deck: a black dielectric reflects 4-10% at standing angles, which over
    // a dark room is invisible. Three times that keeps the floor black and lets the sky's blue and the spire show in
    // it; five washed the black out (look capture, 2026-11-03). Two since, the user finding them too strong in space,
    // where the cube holds the bright field and the black sky.
    const float SurfaceSpecular = 2;
    // The baked light raised on the pillars and the ceiling, which in space have little to light them: their polished
    // black read as near black on the headset (the user, 2026-11-03).
    const float FrameGain = 2f;
    // The floor's own relief bent its mirror into waves (the user, 2026-11-03): a quarter of it, which still breaks a
    // reflection up where the tiles are worn.
    static readonly Vector4 SurfaceNormal = new Vector4(0.25f, 1.5f, 2, 1);

    /// One of art/hub/materials.py's sheets, a 4 x 2 grid of 1K tiles, imported as a texture array. ASTC 4x4: the
    /// panels' fine grooves are what they're for.
    static Texture2DArray SurfacesTexture(string name, bool color)
    {
        var path = Dir + name + ".png";
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        var settings = new TextureImporterSettings();
        importer.ReadTextureSettings(settings);
        settings.textureShape = TextureImporterShape.Texture2DArray;
        settings.flipbookColumns = 4;
        settings.flipbookRows = 2;
        importer.SetTextureSettings(settings);
        importer.sRGBTexture = color;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.anisoLevel = 8;
        importer.maxTextureSize = 4096;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = 4096;
        android.format = TextureImporterFormat.ASTC_4x4;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2DArray>(path);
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

    /// The force field between the pillars (zr/ForceField), its edges where platform.py puts them (field).
    static Material Field()
    {
        var m = Shaded("PlatformField", "zr/ForceField");
        m.SetFloat("_Bottom", -0.9f);
        m.SetFloat("_Top", 6f);
        return m;
    }

    static Material Wormhole()
    {
        var m = Shaded("Wormhole", "zr/Wormhole");
        m.SetTexture("_Flow", ImportTexture("WormholeFlow", false, 1024, TextureWrapMode.Repeat, TextureWrapMode.Repeat));
        return m;
    }

    /// A texture of art/hub/sky.py's, ASTC 6x6: colour (sRGB) or data.
    static Texture2D ImportTexture(string name, bool color, int size, TextureWrapMode u, TextureWrapMode v)
    {
        var path = Dir + name + ".png";
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.sRGBTexture = color;
        importer.wrapModeU = u;
        importer.wrapModeV = v;
        importer.anisoLevel = 4;
        importer.maxTextureSize = size;
        importer.alphaSource = TextureImporterAlphaSource.None;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = size;
        android.format = TextureImporterFormat.ASTC_6x6;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// The planet, its air and the streaks across the sky (ZrSpace), with the planet's maps (art/hub/sky.py:
    /// planet-maps): the lights at 4K, which carry the lattice's lines; land and clouds are soft, 2K.
    static void Space(Scene hub)
    {
        GameObject space = null;
        foreach (var root in hub.GetRootGameObjects())
            if (root.name == "Space")
                space = root;
        if (space == null)
        {
            space = new GameObject("Space");
            SceneManager.MoveGameObjectToScene(space, hub);
        }
        var s = space.GetComponent<ZrSpace>();
        if (s == null)
            s = space.AddComponent<ZrSpace>();
        var planet = Shaded("Planet", "zr/Planet");
        planet.SetTexture("_Lights", ImportTexture("PlanetLights", true, 4096, TextureWrapMode.Repeat, TextureWrapMode.Clamp));
        planet.SetTexture("_Surface", ImportTexture("PlanetSurface", false, 2048, TextureWrapMode.Repeat, TextureWrapMode.Clamp));
        s.planet = planet;
        s.air = Shaded("PlanetAir", "zr/Atmosphere");
        s.streak = Shaded("Streak", "zr/Streak");
        foreach (var m in new[] { s.planet, s.air, s.streak })
            EditorUtility.SetDirty(m);
        EditorUtility.SetDirty(s);
        // Rebuilt with the materials it now has.
        s.enabled = false;
        s.enabled = true;
    }

    /// The platform replaces the first Hub's deck and consoles; the walk area stops short of the deck's edge (7.29 m
    /// to the middle of a side) and of the core's ledge (3.2 m).
    static void PlaceInHub()
    {
        var hub = EditorSceneManager.OpenScene(Dir + "Hub.unity", OpenSceneMode.Single);
        GameObject platform = null;
        foreach (var root in hub.GetRootGameObjects())
        {
            if (root.name == "Platform")
                platform = root;
            else if (root.name == "Walk Area")
            {
                var area = root.GetComponent<ZrWalkArea>();
                area.radius = 6.9f;
                area.inner = 3.5f;
                EditorUtility.SetDirty(area);
            }
        }
        if (platform == null)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Platform.fbx");
            platform = (GameObject)PrefabUtility.InstantiatePrefab(prefab, hub);
            // Like the first Hub's model: Blender's export faces the other way.
            platform.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(0, 180, 0));
        }
        // The core's rings, holograms and orb in motion.
        if (platform.GetComponent<ZrCoreMotion>() == null)
            platform.AddComponent<ZrCoreMotion>();
        Flare(platform.transform);
        foreach (var r in platform.GetComponentsInChildren<MeshRenderer>())
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
        Atmosphere(hub);
        Space(hub);
        Sound(hub);
        EditorSceneManager.MarkSceneDirty(hub);
        EditorSceneManager.SaveScene(hub);
        Debug.Log("zr: Hub platform imported");
    }

    /// The flare where the orb meets the plate under it, as the reference has it: bloom the Quest can't draw, as a
    /// glow of its own (zr/Halo), wide and low, just above the pool.
    static void Flare(Transform platform)
    {
        var pool = platform.Find("RingPool");
        if (pool == null)
            return;
        var old = platform.Find("CoreFlare");
        if (old != null)
            Object.DestroyImmediate(old.gameObject);
        var m = Shaded("CoreFlare", "zr/Halo");
        m.renderQueue = 3010;
        m.SetColor("_Color", new Color(1f, 0.62f, 0.3f));
        m.SetFloat("_Strength", 1f);
        m.SetVector("_Size", new Vector4(1.3f, 0.22f, 0, 0));
        m.SetFloat("_Core", 0.12f);
        m.SetFloat("_Pull", 0.8f);
        var go = new GameObject("CoreFlare");
        go.transform.SetParent(platform, false);
        go.transform.position = pool.GetComponent<Renderer>().bounds.center + Vector3.up * 0.03f;
        // Big enough a quad that its bounds hold the glow the shader lays out round its centre.
        go.transform.localScale = Vector3.one * 2;
        go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
    }

    /// The sky around the platform: space (art/hub/sky.py), shown as rendered, so no grade and no haze, which was
    /// for the sunset city's dusk. The planet is ZrSpace's, in front of it.
    static void Atmosphere(Scene hub)
    {
        var sky = AssetDatabase.LoadAssetAtPath<Material>(Dir + "HubSkybox.mat");
        sky.shader = Shader.Find("zr/SkyGrade");
        // The sun ahead to the right (ZrSpace.Sun); art/hub/platform.py turns the bake's sky the same way (SKY_TURN).
        sky.SetTexture("_Tex", AssetDatabase.LoadAssetAtPath<Cubemap>(Dir + "HubSkySpace.png"));
        sky.SetFloat("_Rotation", 180f);
        sky.SetFloat("_Exposure", 1f);
        sky.SetFloat("_Saturation", 1f);
        sky.SetColor("_Shadows", Color.white);
        sky.SetColor("_Highlights", Color.white);
        sky.SetFloat("_HazeAmount", 0f);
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
        s.core = Clip("HubCore", AudioClipLoadType.DecompressOnLoad);
        s.ping = Clip("HubPing", AudioClipLoadType.DecompressOnLoad);
        s.ship = Clip("HubShip", AudioClipLoadType.DecompressOnLoad);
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
        AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformUnderside.mat"),
        AssetDatabase.LoadAssetAtPath<Material>(Dir + "PlatformRings.mat"));

    static bool IsCore(string name) =>
        name.StartsWith("Core") || name.StartsWith("Ring") || name.StartsWith("Holo") || name.StartsWith("Chip");

    static void BakeReflections(Material deck, Material canopy, Material ceiling, Material underside, Material rings)
    {
        var hub = EditorSceneManager.OpenScene(Dir + "Hub.unity", OpenSceneMode.Single);
        ReflectionProbe probe = null;
        foreach (var root in hub.GetRootGameObjects())
        {
            if (root.name == "Reflections")
                probe = root.GetComponent<ReflectionProbe>();
            // The core's parts are left out: they move (or will), and the probe is captured from inside the orb.
            if (root.name == "Platform")
                foreach (Transform part in root.transform)
                    GameObjectUtility.SetStaticEditorFlags(part.gameObject, IsCore(part.name) ? 0 : StaticEditorFlags.ReflectionProbeStatic);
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
        var surfaceColor = SurfacesTexture("HubSurfacesColor", true);
        var surfaceData = SurfacesTexture("HubSurfacesData", false);
        // Cool: through the gaps between the pillars the cube holds the sunset, which turned the black floor brown.
        // Where a surface has a tile, its roughness sets the blur (zr/BakedGloss); elsewhere subtle and blurred well
        // down the mips. The detail tile's bend is gentle, since the tiles bring their own relief, and gentler than
        // that once the floor reflects strongly: its smudges then read as cracks.
        var dusk = new Color(0.6f, 0.75f, 1f);
        Vector3 orb = Vector3.zero;
        foreach (var root in hub.GetRootGameObjects())
            if (root.name == "Platform" && root.transform.Find("CoreGlass") is Transform glass)
                orb = glass.position;
        foreach (var (m, gloss, facing, blur, bump, gain) in new[] { (deck, 0.22f, 0.015f, 3.5f, 0.08f, 1f), (canopy, 0.25f, 0.02f, 2.5f, 0.15f, FrameGain), (ceiling, 0.3f, 0.03f, 2f, 0.15f, FrameGain), (underside, 0.22f, 0.015f, 3f, 0.3f, 1f), (rings, 0.25f, 0.02f, 2.5f, 0.1f, 1f) })
        {
            bool core = m == rings;
            m.SetColor("_BaseColor", core ? Color.black : new Color(gain, gain, gain, 1));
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
            m.SetTexture("_SurfaceColor", surfaceColor);
            m.SetTexture("_SurfaceData", surfaceData);
            // The rings' faces carry the floor's colour but are Black Opaque Glass (platform.py KINDS: RING).
            var pick = core ? new Vector3Int(RingSlice, SurfacePick.y, SurfacePick.z) : SurfacePick;
            m.SetVector("_SurfaceSlice", new Vector4(pick.x, pick.y, pick.z, 0));
            m.SetVector("_SurfaceSize", new Vector4(SurfaceSizes[pick.x], SurfaceSizes[pick.y], SurfaceSizes[pick.z], 1));
            m.SetVector("_SurfaceAlbedo", SurfaceAlbedo);
            // The glass is authored a perfect mirror, which at the headset's resolution shimmers on curved rings.
            m.SetFloat("_RoughMin", core ? 0.12f : 0);
            // Grooves every 3 cm or so (and finer between) round the platform's centre, so the rings read as more of
            // them, narrower.
            m.SetVector("_Grooves", core ? new Vector4(0.03f, 0.35f, 0, 0) : Vector4.zero);
            // The rings polished black chrome like the reference's, catching the ceiling's lights and the wormhole:
            // much sharper and stronger than the floor, which a mirror would make shimmer at a distance.
            m.SetVector("_SurfaceRough", core ? new Vector4(0.7f, 1, 1, 1) : SurfaceRough);
            m.SetVector("_SurfaceMetal", SurfaceMetal);
            m.SetVector("_SurfaceNormal", SurfaceNormal);
            m.SetFloat("_SurfaceSpecular", core ? 3.5f : SurfaceSpecular);
            // The orb's glint on its rings (the reference's gold streaks on polished metal); nowhere else.
            m.SetVector("_GlintAt", orb);
            m.SetColor("_GlintColor", core ? new Color(1f, 0.6f, 0.28f, 1.3f) : Color.clear);
            m.SetFloat("_UseSurfaces", 1);
            m.EnableKeyword("_SURFACES");
            // The realtime-lights test gave the metals nothing but glints: lit by the bake only.
            m.SetFloat("_Realtime", 0);
            m.DisableKeyword("_REALTIME");
            EditorUtility.SetDirty(m);
        }
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(hub);
        EditorSceneManager.SaveScene(hub);
        Debug.Log("zr: Hub reflections baked");
    }
}

