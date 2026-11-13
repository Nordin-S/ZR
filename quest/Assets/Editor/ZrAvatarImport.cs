using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// The avatar from art/avatar/avatar.py export (Assets/Avatar/Iris.fbx, IrisColour.png, IrisMask.png) made ready
/// (avatar spec, The body, step 5): imported as a Humanoid avatar from Tripo's Mixamo rig, its textures set up for
/// zr/Avatar, its material, and iris standing in the Hub. Rerunnable after each export: zr -> Import Avatar.
public static class ZrAvatarImport
{
    const string Dir = "Assets/Avatar/";
    const string Hub = "Assets/Environments/Hub/Hub.unity";
    // On the deck, to the right of where the user stands looking at the core (Look.txt `deck`), 1.5 m off, turned to
    // them: the spec's place (1.2-2 m, to the side, facing them) until slice 3 moves it.
    static readonly Vector3 Place = new Vector3(1.3f, 0, -4.6f);
    static readonly Vector3 User = new Vector3(0, 0, -5.5f);

    [MenuItem("zr/Import Avatar")]
    static void Menu() => Debug.Log(Import());

    public static string Import()
    {
        var mask = (TextureImporter)AssetImporter.GetAtPath(Dir + "IrisMask.png");
        // Data, not colour; mipmapped, as the lines' glow is a lower mip of the mask.
        mask.sRGBTexture = false;
        // A is the lines' glow, data like the rest: kept as it is, not treated as transparency.
        mask.alphaSource = TextureImporterAlphaSource.FromInput;
        mask.alphaIsTransparency = false;
        mask.mipmapEnabled = true;
        mask.textureCompression = TextureImporterCompression.CompressedHQ;
        mask.SaveAndReimport();
        var colour = (TextureImporter)AssetImporter.GetAtPath(Dir + "IrisColour.png");
        colour.sRGBTexture = true;
        colour.mipmapEnabled = true;
        colour.textureCompression = TextureImporterCompression.CompressedHQ;
        colour.SaveAndReimport();

        var model = (ModelImporter)AssetImporter.GetAtPath(Dir + "Iris.fbx");
        model.materialImportMode = ModelImporterMaterialImportMode.None;
        model.importCameras = false;
        model.importLights = false;
        model.importBlendShapes = false;
        model.importAnimation = false;
        // The hologram needs no tangents; uv1 (how far from the heart, for the glints) comes with the mesh.
        model.importTangents = ModelImporterTangents.None;
        // Humanoid, so capture clips play on it as they are (spec, Animation); Unity maps Mixamo's names itself.
        model.animationType = ModelImporterAnimationType.Human;
        model.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        model.SaveAndReimport();
        var avatar = AssetDatabase.LoadAllAssetsAtPath(Dir + "Iris.fbx").OfType<Avatar>().FirstOrDefault();
        var human = model.humanDescription.human;

        var material = AssetDatabase.LoadAssetAtPath<Material>(Dir + "Iris.mat");
        if (material == null)
        {
            material = new Material(Shader.Find("zr/Avatar"));
            AssetDatabase.CreateAsset(material, Dir + "Iris.mat");
        }
        material.shader = Shader.Find("zr/Avatar");
        material.SetTexture("_Colour", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "IrisColour.png"));
        material.SetTexture("_Mask", AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + "IrisMask.png"));
        EditorUtility.SetDirty(material);
        AssetDatabase.SaveAssets();

        var scene = EditorSceneManager.OpenScene(Hub);
        var root = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Avatar") ?? new GameObject("Avatar");
        var toUser = User - Place;
        toUser.y = 0;
        root.transform.SetPositionAndRotation(Place, Quaternion.LookRotation(toUser));
        foreach (Transform child in root.transform.Cast<Transform>().ToList())
            Object.DestroyImmediate(child.gameObject);
        var body = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Iris.fbx"),
                                                               root.transform);
        body.transform.localPosition = Vector3.zero;
        body.transform.localRotation = Quaternion.identity;
        var skin = body.GetComponentInChildren<SkinnedMeshRenderer>();
        skin.sharedMaterial = material;
        skin.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        skin.receiveShadows = false;
        var animator = body.GetComponent<Animator>();
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        var uv1 = new System.Collections.Generic.List<Vector2>();
        skin.sharedMesh.GetUVs(1, uv1);
        string done = $"iris: heart distances {(uv1.Count > 0 ? $"0-{uv1.Max(u => u.x):F2} m" : "missing")}; avatar valid {avatar != null && avatar.isValid}, human {avatar != null && avatar.isHuman}, " +
                      $"{human.Length} bones mapped; {skin.sharedMesh.vertexCount} vertices, " +
                      $"{skin.sharedMesh.triangles.Length / 3} triangles, {skin.bones.Length} bones, size {skin.sharedMesh.bounds.size}; " +
                      $"head at {(head != null ? head.position.ToString("F3") : "none")}, facing {root.transform.forward:F2}";
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        return done;
    }
}
