using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// The fox from art/pets/fox.py export (Assets/Pets/Fox/Fox.fbx) made ready: its clips named by the names every kind
/// shares and looped or not, its sounds (art/pets/sounds.py), its material (zr/Fox, a hologram, with its texture and mask), its kind (Fox.asset), and the fox
/// placed in the Hub and the Void (with a walk area of its own there). Rerunnable after each export: zr -> Import Pet
/// Fox.
public static class ZrPetImport
{
    const string Dir = "Assets/Pets/Fox/";
    const string Hub = "Assets/Environments/Hub/Hub.unity";
    const string Void = "Assets/Environments/Void/Void.unity";
    // The Void's floor goes on for ever, so the pet gets a deck of its own round where the user stands, the user
    // still kept where they stand (ZrWalkArea.user).
    const float VoidDeck = 3.5f;
    // Played once, the moves from one posture to another and the accents; the others loop (art/pets/mocap.py and
    // fox.py CLIPS).
    static readonly string[] Once = { "sit_down", "stand_up", "sit_to_lie", "lie_to_sit", "lie_down", "get_up",
                                      "look_around", "play_bow", "stretch", "sniff", "forage", "pounce" };
    // On the deck, side on to the deck viewpoint (Look.txt `deck`, `fox`) with its nose to the right, as in the concept.
    static readonly Vector3 Place = new Vector3(-0.6f, 0, -4.6f);
    // In the Void, ahead and to the right of the user, facing them.
    static readonly Vector3 VoidPlace = new Vector3(1.0f, 0, 1.5f);
    // Its sounds under the shared names.
    static readonly (string, string)[] Sounds = { ("chirp", "FoxChirp"), ("query", "FoxQuery"), ("content", "FoxContent"),
                                                  ("sigh", "FoxSigh") };

    [MenuItem("zr/Import Pet Fox")]
    static void Menu() => Debug.Log(Import());

    public static string Import()
    {
        var model = (ModelImporter)AssetImporter.GetAtPath(Dir + "Fox.fbx");
        model.materialImportMode = ModelImporterMaterialImportMode.None;
        model.importCameras = false;
        model.importLights = false;
        model.importBlendShapes = false;
        model.animationType = ModelImporterAnimationType.Generic;
        // An avatar of its own, or the model gets no Animator and nothing plays.
        model.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        model.importAnimation = true;
        // Every baked key kept: keyframe reduction's error, small per bone, adds up down the legs and tail into
        // jitter, and the clips are small.
        model.animationCompression = ModelImporterAnimationCompression.Off;
        model.clipAnimations = model.defaultClipAnimations.Select(c =>
        {
            // Blender names a take "<armature>|<action>".
            c.name = c.takeName.Substring(c.takeName.LastIndexOf('|') + 1);
            c.loopTime = !Once.Contains(c.name);
            return c;
        }).ToArray();
        model.SaveAndReimport();

        foreach (var name in new[] { "FoxColour.jpg", "FoxMask.png" })
        {
            var texture = (TextureImporter)AssetImporter.GetAtPath(Dir + name);
            texture.maxTextureSize = 2048;
            texture.mipmapEnabled = true;
            texture.anisoLevel = 4;
            // The mask is data (R its lines, A their glow), not colour.
            texture.sRGBTexture = name != "FoxMask.png";
            texture.alphaSource = TextureImporterAlphaSource.FromInput;
            texture.SaveAndReimport();
        }
        var material = AssetDatabase.LoadAssetAtPath<Material>(Dir + "Fox.mat");
        if (material == null)
        {
            material = new Material(Shader.Find("zr/Fox"));
            AssetDatabase.CreateAsset(material, Dir + "Fox.mat");
        }
        material.shader = Shader.Find("zr/Fox");
        material.SetTexture("_Colour", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "FoxColour.jpg"));
        material.SetTexture("_Mask", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "FoxMask.png"));
        EditorUtility.SetDirty(material);
        var kind = AssetDatabase.LoadAssetAtPath<ZrPetKind>(Dir + "Fox.asset");
        if (kind == null)
        {
            kind = ScriptableObject.CreateInstance<ZrPetKind>();
            AssetDatabase.CreateAsset(kind, Dir + "Fox.asset");
        }
        var clips = AssetDatabase.LoadAllAssetsAtPath(Dir + "Fox.fbx").OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__")).ToArray();
        // The showcase's order: standing, moving, settling down and up again, then the accents.
        string[] order = { "idle", "look_around", "walk", "trot", "run", "sit_down", "sit", "sit_to_lie", "lie", "sleep",
                           "lie_to_sit", "stand_up", "lie_down", "get_up", "stretch", "play_bow", "tail_wag",
                           "ears_perk", "ears_flat", "sniff", "forage", "pounce" };
        kind.clips = clips.OrderBy(c => System.Array.IndexOf(order, c.name) is var i && i < 0 ? 99 : i)
            .Select(c => new ZrPetKind.Clip { name = c.name, clip = c }).ToArray();
        // The walk's, trot's and run's speeds at speed 1, as fox.py mocap prints them. Its size: 0.21 m wide, 0.64 m to the
        // ears' tips.
        kind.walkSpeed = 0.386f;
        kind.trotSpeed = 1.001f;
        kind.runSpeed = 1.985f;
        kind.radius = 0.15f;
        kind.height = 0.64f;
        // The toe bones' lengths, from fox.py FRONT and HIND: the ball of the foot to the toes' tip.
        kind.frontToes = 0.046f;
        kind.hindToes = 0.054f;
        foreach (var (name, file) in Sounds)
        {
            var sound = (AudioImporter)AssetImporter.GetAtPath(Dir + "Sounds/" + file + ".wav");
            var settings = sound.defaultSampleSettings;
            // Short and played at once: decoded on load, so the first doesn't wait on a decoder.
            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            sound.defaultSampleSettings = settings;
            sound.forceToMono = true;
            sound.SaveAndReimport();
        }
        kind.sounds = Sounds.Select(s => new ZrPetKind.Sound
            { name = s.Item1, clip = AssetDatabase.LoadAssetAtPath<AudioClip>(Dir + "Sounds/" + s.Item2 + ".wav") }).ToArray();
        EditorUtility.SetDirty(kind);
        AssetDatabase.SaveAssets();

        var skin = PlaceIn(Hub, Place, Quaternion.LookRotation(Vector3.right), kind, material, out var pet, out var body);
        // Its nose should point along the Pet's forward: the head bone ahead of the hips there.
        var head = body.GetComponentsInChildren<Transform>().First(t => t.name == "head");
        var hips = body.GetComponentsInChildren<Transform>().First(t => t.name == "hips");
        Vector3 nose = pet.transform.InverseTransformPoint(head.position) - pet.transform.InverseTransformPoint(hips.position);
        // Read before the Void's scene replaces the Hub's.
        string done = $"fox: {clips.Length} clips ({string.Join(", ", kind.clips.Select(c => c.name + (c.clip.isLooping ? "" : " once")))}); " +
                      $"{kind.sounds.Count(s => s.clip != null)} sounds; " +
                      $"{skin.sharedMesh.vertexCount} vertices, {skin.sharedMesh.triangles.Length / 3} triangles, {skin.bones.Length} bones, " +
                      $"size {skin.sharedMesh.bounds.size}; head from hips in the pet's frame {nose}";
        PlaceIn(Void, VoidPlace, Quaternion.LookRotation(-VoidPlace), kind, material, out _, out _);
        return done;
    }

    // What the ball (ZrBall) meets in the Hub, as the eye sees it: the deck with the core's well and the tiers past
    // its edge, the rings in the well, the orb's glass, the pillars and roof, the force field.
    static readonly string[] Solid = { "PlatformDeck", "PlatformCanopy", "PlatformCeiling", "PlatformField", "CoreGlass" };

    [MenuItem("zr/Ball Solids")]
    static void SolidsMenu() => Debug.Log(Solids());

    /// Each of those meshes a collider on ZrBall.SolidLayer, in a child of its own so the layer doesn't touch how it's
    /// drawn; the build cooks them (bakeCollisionMeshes), the meshes being unreadable at runtime. Rerunnable.
    public static string Solids()
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(Hub);
        bool opened = !scene.isLoaded;
        if (opened)
            scene = EditorSceneManager.OpenScene(Hub, OpenSceneMode.Additive);
        int n = 0, triangles = 0;
        foreach (var root in scene.GetRootGameObjects())
            foreach (var f in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!Solid.Contains(f.name) && !System.Text.RegularExpressions.Regex.IsMatch(f.name, @"^CoreRing\d+$"))
                    continue;
                string name = f.name == "PlatformField" ? ZrBall.FieldSolid : "Ball solid";
                var old = f.transform.Cast<Transform>().FirstOrDefault(t => t.GetComponent<MeshCollider>() != null);
                if (old != null)
                    Object.DestroyImmediate(old.gameObject);
                var go = new GameObject(name) { layer = ZrBall.SolidLayer };
                go.transform.SetParent(f.transform, false);
                go.AddComponent<MeshCollider>().sharedMesh = f.sharedMesh;
                n++;
                triangles += f.sharedMesh.triangles.Length / 3;
            }
        PlayerSettings.bakeCollisionMeshes = true;
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        if (opened)
            EditorSceneManager.CloseScene(scene, true);
        return $"ball: {n} solids in the Hub, {triangles} triangles";
    }

    // The fox in that environment's scene, at `at`, made afresh from the model; the Void gets its walk area.
    static SkinnedMeshRenderer PlaceIn(string path, Vector3 at, Quaternion facing, ZrPetKind kind, Material material,
                                     out GameObject pet, out GameObject body)
    {
        var scene = EditorSceneManager.OpenScene(path);
        if (path == Void && !scene.GetRootGameObjects().Any(g => g.GetComponentInChildren<ZrWalkArea>() != null))
        {
            var deck = new GameObject("PetDeck").AddComponent<ZrWalkArea>();
            deck.radius = VoidDeck;
            deck.user = false;
        }
        pet = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Pet") ?? new GameObject("Pet");
        pet.transform.SetPositionAndRotation(at, facing);
        foreach (Transform child in pet.transform.Cast<Transform>().ToList())
            Object.DestroyImmediate(child.gameObject);
        body = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Fox.fbx"),
                                                               pet.transform);
        body.transform.localPosition = Vector3.zero;
        body.transform.localRotation = Quaternion.identity;
        var skin = body.GetComponentInChildren<SkinnedMeshRenderer>();
        skin.sharedMaterial = material;
        skin.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        skin.receiveShadows = false;
        (pet.GetComponent<ZrPet>() ?? pet.AddComponent<ZrPet>()).kind = kind;
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        return skin;
    }
}
