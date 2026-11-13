using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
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

        var controller = Clips(out var clipNames);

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
        animator.runtimeAnimatorController = controller;
        // Her clips' travel is baked into their poses; where she goes is ZrAvatar's to say.
        animator.applyRootMotion = false;
        // In the core until called out (ZrAvatar).
        var behaviour = root.GetComponent<ZrAvatar>();
        if (behaviour == null)
            behaviour = root.AddComponent<ZrAvatar>();
        behaviour.rez = AssetDatabase.LoadAssetAtPath<AudioClip>(Dir + "rez.wav");
        behaviour.derez = AssetDatabase.LoadAssetAtPath<AudioClip>(Dir + "derez.wav");
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        var uv1 = new System.Collections.Generic.List<Vector2>();
        skin.sharedMesh.GetUVs(1, uv1);
        string done = $"iris: clips {clipNames}; heart distances {(uv1.Count > 0 ? $"0-{uv1.Max(u => u.x):F2} m" : "missing")}; avatar valid {avatar != null && avatar.isValid}, human {avatar != null && avatar.isHuman}, " +
                      $"{human.Length} bones mapped; {skin.sharedMesh.vertexCount} vertices, " +
                      $"{skin.sharedMesh.triangles.Length / 3} triangles, {skin.bones.Length} bones, size {skin.sharedMesh.bounds.size}; " +
                      $"head at {(head != null ? head.position.ToString("F3") : "none")}, facing {root.transform.forward:F2}";
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        return done;
    }

    /// Her capture clips (art/avatar/mocap.py: Assets/Avatar/Clips.fbx, CMU's skeleton) as Humanoid, so they play on
    /// her through retargeting; each loops with its end blended into its start, the root's travel, turn and height
    /// baked into the pose so she stays where ZrAvatar puts her. The controller starts in the idle.
    static AnimatorController Clips(out string names)
    {
        var model = (ModelImporter)AssetImporter.GetAtPath(Dir + "Clips.fbx");
        model.importCameras = false;
        model.importLights = false;
        model.importAnimation = true;
        model.animationType = ModelImporterAnimationType.Human;
        model.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        model.animationCompression = ModelImporterAnimationCompression.Off;
        model.clipAnimations = model.defaultClipAnimations.Select(c =>
        {
            // Blender names a take "<armature>|<action>".
            c.name = c.takeName.Substring(c.takeName.LastIndexOf('|') + 1);
            c.loopTime = true;
            c.loopPose = true;
            c.lockRootRotation = true;
            c.lockRootHeightY = true;
            c.lockRootPositionXZ = true;
            c.keepOriginalOrientation = true;
            c.keepOriginalPositionY = true;
            c.keepOriginalPositionXZ = false;
            return c;
        }).ToArray();
        model.SaveAndReimport();
        var clips = AssetDatabase.LoadAllAssetsAtPath(Dir + "Clips.fbx").OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__")).ToArray();
        names = string.Join(", ", clips.Select(c => $"{c.name} {c.length:F1} s"));

        AssetDatabase.DeleteAsset(Dir + "Iris.controller");
        var controller = AnimatorController.CreateAnimatorControllerAtPath(Dir + "Iris.controller");
        var machine = controller.layers[0].stateMachine;
        foreach (var clip in clips)
        {
            var state = machine.AddState(clip.name);
            state.motion = clip;
            if (clip.name == "idle")
                machine.defaultState = state;
        }
        // Her look-at (slice 4) is the Animator's own Humanoid IK.
        var layers = controller.layers;
        layers[0].iKPass = true;
        controller.layers = layers;
        return controller;
    }
}
