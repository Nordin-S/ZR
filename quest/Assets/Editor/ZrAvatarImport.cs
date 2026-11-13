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
        // Her arms hang a little wider than the capture's actor's: her hips and thighs are fuller, so with the default
        // range (Arm Down-Up from -60 degrees) a hand at rest sank up to 5 cm into her thigh in every idle frame. The
        // Humanoid maps a clip's muscle values onto this range, so -42 opens every clip's lowered arms out without
        // touching the clips; raised arms keep their range. Measured on the idles and talk (hands' vertices inside the
        // thighs' surface): none at -42, the idle still in by up to 0.8 cm at -44; -40 held them
        // visibly out.
        var description = model.humanDescription;
        var bones = description.human;
        for (int i = 0; i < bones.Length; i++)
            if (bones[i].humanName == "LeftUpperArm" || bones[i].humanName == "RightUpperArm")
                bones[i].limit = new HumanLimit
                {
                    useDefaultValues = false,
                    min = new Vector3(-90, -100, -42),
                    max = new Vector3(90, 100, 100),
                    center = Vector3.zero,
                };
        description.human = bones;
        model.humanDescription = description;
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

    /// Her clips from Rokoko's capture (art/avatar/rokoko.py: Assets/Avatar/Clips/Rokoko/), each a stretch of a long
    /// take: (take, her name for it, from, to in seconds, loops). Chosen by eye on her (2026-11-13): standing facing
    /// ahead, the stretch before the actor turns or moves off; a loop's ends where the pose comes back round (the
    /// closest pair of poses some seconds apart, summed over the main joints), so loopPose has little to bend.
    /// One-shots play once and hand back to her idle (slice 2's mind).
    static readonly (string take, string name, float from, float to, bool loop)[] Cuts =
    {
        ("Regular_Light_mixamo", "idle", 3, 22.4f, true),
        ("Light_mixamo", "idle2", 9.9f, 18.5f, true),
        ("Light_mixamo", "fold_arms", 26, 40, true),
        ("Idle_Conversation_Loop_HUMANIK_769_segment-2", "talk", 5.6f, 15.5f, true),
        ("Idle_LookingAround_HUMANIK_769", "wave", 22.5f, 28, false),
        ("Idle_LookingAround02_HUMANIK_769", "look", 6, 23, false),
        ("Idle_Pointing_HUMANIK_769", "point", 5, 14, false),
        ("Shrugging_mixamo", "shrug", 4.5f, 9, false),
    };

    /// Her clips as Humanoid, so they play on her through retargeting: Rokoko's takes cut by Cuts, and the walk from
    /// art/avatar/mocap.py (Assets/Avatar/Clips/UAL1.fbx, a take per clip). The root's travel, turn and height baked
    /// into the pose so she stays where ZrAvatar puts her. The controller starts in the idle.
    static AnimatorController Clips(out string names)
    {
        var clips = new System.Collections.Generic.List<AnimationClip>();
        foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { Dir + "Clips" }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var file = System.IO.Path.GetFileNameWithoutExtension(path);
            var model = (ModelImporter)AssetImporter.GetAtPath(path);
            model.importCameras = false;
            model.importLights = false;
            // Rokoko's takes come with a mesh of their own; only the motion is wanted.
            model.materialImportMode = ModelImporterMaterialImportMode.None;
            // A lone armature is the file's only root, and Unity folds a lone root into the prefab, dropping its
            // transform: Blender's Y-up turn on it, so she played lying down. Kept, she stands.
            model.preserveHierarchy = true;
            model.importAnimation = true;
            model.animationType = ModelImporterAnimationType.Human;
            model.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            model.animationCompression = ModelImporterAnimationCompression.Off;
            var cuts = Cuts.Where(c => c.take == file).ToList();
            if (cuts.Count > 0)
            {
                var take = model.importedTakeInfos[0];
                model.clipAnimations = cuts.Select(c =>
                {
                    var clip = Baked(new ModelImporterClipAnimation { takeName = take.name, name = c.name });
                    clip.firstFrame = (take.startTime + c.from) * take.sampleRate;
                    clip.lastFrame = (take.startTime + c.to) * take.sampleRate;
                    clip.loopTime = clip.loopPose = c.loop;
                    return clip;
                }).ToArray();
            }
            else
            {
                model.clipAnimations = model.defaultClipAnimations.Select(c =>
                {
                    // Blender names a take "<armature>|<action>".
                    c.name = c.takeName.Substring(c.takeName.LastIndexOf('|') + 1);
                    c.loopTime = c.loopPose = true;
                    return Baked(c);
                }).ToArray();
            }
            model.SaveAndReimport();
            clips.AddRange(AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")));
        }
        names = string.Join(", ", clips.Select(c => $"{c.name} {c.length:F1} s"));

        AssetDatabase.DeleteAsset(Dir + "Iris.controller");
        var controller = AnimatorController.CreateAnimatorControllerAtPath(Dir + "Iris.controller");
        var machine = controller.layers[0].stateMachine;
        var states = clips.ToDictionary(c => c.name, c =>
        {
            var state = machine.AddState(c.name);
            state.motion = c;
            return state;
        });
        machine.defaultState = states["idle"];
        // A gesture plays once and eases back into her idle by itself, so whoever starts one needn't end it.
        foreach (var clip in clips.Where(c => !c.isLooping))
        {
            var back = states[clip.name].AddTransition(states["idle"]);
            back.hasExitTime = true;
            back.exitTime = 0.9f;
            back.hasFixedDuration = true;
            back.duration = 0.5f;
        }
        // Her look-at (slice 4) is the Animator's own Humanoid IK.
        var layers = controller.layers;
        layers[0].iKPass = true;
        controller.layers = layers;
        return controller;
    }

    static ModelImporterClipAnimation Baked(ModelImporterClipAnimation c)
    {
        c.lockRootRotation = true;
        c.lockRootHeightY = true;
        c.lockRootPositionXZ = true;
        c.keepOriginalOrientation = false;
        c.keepOriginalPositionY = false;
        c.heightFromFeet = true;
        c.keepOriginalPositionXZ = false;
        return c;
    }
}
