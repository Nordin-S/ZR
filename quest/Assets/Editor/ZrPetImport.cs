using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// The fox from art/pets/fox.py export (Assets/Pets/Fox/Fox.fbx) made ready: its clips named by the names every kind
/// shares and looped or not, its material (zr/Fox), its kind (Fox.asset), and the fox placed in the Hub. Rerunnable
/// after each export: zr -> Import Pet Fox.
public static class ZrPetImport
{
    const string Dir = "Assets/Pets/Fox/";
    const string Hub = "Assets/Environments/Hub/Hub.unity";
    // Played once, the moves from one posture to another and the accents; the others loop (art/pets/mocap.py and
    // fox.py CLIPS).
    static readonly string[] Once = { "sit_down", "stand_up", "sit_to_lie", "lie_to_sit", "lie_down", "get_up",
                                      "look_around", "play_bow", "stretch" };
    // On the deck, side on to the deck viewpoint (Look.txt `deck`, `fox`) with its nose to the right, as in the concept.
    static readonly Vector3 Place = new Vector3(-0.6f, 0, -4.6f);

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

        var material = AssetDatabase.LoadAssetAtPath<Material>(Dir + "Fox.mat");
        if (material == null)
        {
            material = new Material(Shader.Find("zr/Fox"));
            AssetDatabase.CreateAsset(material, Dir + "Fox.mat");
        }
        var kind = AssetDatabase.LoadAssetAtPath<ZrPetKind>(Dir + "Fox.asset");
        if (kind == null)
        {
            kind = ScriptableObject.CreateInstance<ZrPetKind>();
            AssetDatabase.CreateAsset(kind, Dir + "Fox.asset");
        }
        var clips = AssetDatabase.LoadAllAssetsAtPath(Dir + "Fox.fbx").OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__")).ToArray();
        // The showcase's order: standing, moving, settling down and up again, then the accents.
        string[] order = { "idle", "look_around", "walk", "trot", "sit_down", "sit", "sit_to_lie", "lie", "sleep",
                           "lie_to_sit", "stand_up", "lie_down", "get_up", "stretch", "play_bow", "tail_wag",
                           "ears_perk", "ears_flat" };
        kind.clips = clips.OrderBy(c => System.Array.IndexOf(order, c.name) is var i && i < 0 ? 99 : i)
            .Select(c => new ZrPetKind.Clip { name = c.name, clip = c }).ToArray();
        // The walk's and trot's speeds at speed 1, as fox.py mocap prints them. Its size: 0.19 m wide, 0.53 m to the
        // ears' tips.
        kind.walkSpeed = 0.409f;
        kind.trotSpeed = 0.846f;
        kind.radius = 0.15f;
        kind.height = 0.5f;
        // The toe bones' lengths, from fox.py FRONT and HIND: the ball of the foot to the toes' tip.
        kind.frontToes = 0.041f;
        kind.hindToes = 0.048f;
        EditorUtility.SetDirty(kind);
        AssetDatabase.SaveAssets();

        var scene = EditorSceneManager.OpenScene(Hub);
        var pet = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Pet") ?? new GameObject("Pet");
        pet.transform.SetPositionAndRotation(Place, Quaternion.LookRotation(Vector3.right));
        foreach (Transform child in pet.transform.Cast<Transform>().ToList())
            Object.DestroyImmediate(child.gameObject);
        var body = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Fox.fbx"),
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

        // Its nose should point along the Pet's forward: the head bone ahead of the hips there.
        var head = body.GetComponentsInChildren<Transform>().First(t => t.name == "head");
        var hips = body.GetComponentsInChildren<Transform>().First(t => t.name == "hips");
        Vector3 nose = pet.transform.InverseTransformPoint(head.position) - pet.transform.InverseTransformPoint(hips.position);
        return $"fox: {clips.Length} clips ({string.Join(", ", kind.clips.Select(c => c.name + (c.clip.isLooping ? "" : " once")))}); " +
               $"{skin.sharedMesh.vertexCount} vertices, {skin.sharedMesh.triangles.Length / 3} triangles, {skin.bones.Length} bones, " +
               $"size {skin.sharedMesh.bounds.size}; head from hips in the pet's frame {nose}";
    }
}
