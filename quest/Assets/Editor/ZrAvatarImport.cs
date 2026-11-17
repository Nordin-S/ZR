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
        // The streak behind the ball she throws (ZrAvatar's Play): her lines' amber, additive.
        var trail = AssetDatabase.LoadAssetAtPath<Material>(Dir + "Trail.mat");
        if (trail == null)
        {
            trail = new Material(Shader.Find("zr/Streak"));
            AssetDatabase.CreateAsset(trail, Dir + "Trail.mat");
        }
        trail.shader = Shader.Find("zr/Streak");
        trail.SetColor("_Color", new Color(1f, 0.62f, 0.28f));
        EditorUtility.SetDirty(trail);
        behaviour.trail = trail;
        string floating = FloatLayer(controller, animator);
        string fingers = FingerLayer(controller);
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        var uv1 = new System.Collections.Generic.List<Vector2>();
        skin.sharedMesh.GetUVs(1, uv1);
        string done = $"iris: clips {clipNames}; {floating}; {fingers}; heart distances {(uv1.Count > 0 ? $"0-{uv1.Max(u => u.x):F2} m" : "missing")}; avatar valid {avatar != null && avatar.isValid}, human {avatar != null && avatar.isHuman}, " +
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

    // Her floating pose as she glides (the user's reference, 2026-11-14: legs together and hanging, one knee soft, feet
    // pointed, arms down a little out, hands loosely closed): Humanoid muscles (-1 to 1) set by eye against it in the
    // editor. On her rig Upper Leg Front-Back rises toward the back, straight down about 0.2; Foot Up-Down 1 points the
    // foot. Every finger's Stretched muscles at Fist.
    static readonly (string muscle, float value)[] Float =
    {
        ("Left Upper Leg Front-Back", 0.22f), ("Right Upper Leg Front-Back", 0.12f),
        ("Left Upper Leg In-Out", -0.02f), ("Right Upper Leg In-Out", -0.02f),
        ("Left Upper Leg Twist In-Out", 0), ("Right Upper Leg Twist In-Out", 0),
        ("Left Lower Leg Stretch", 1), ("Right Lower Leg Stretch", 0.55f),
        ("Left Foot Up-Down", 1), ("Right Foot Up-Down", 1),
        ("Left Toes Up-Down", 0.3f), ("Right Toes Up-Down", 0.3f),
        ("Left Arm Down-Up", -0.65f), ("Right Arm Down-Up", -0.65f),
        ("Left Arm Front-Back", 0.1f), ("Right Arm Front-Back", 0.1f),
        ("Left Forearm Stretch", 0.85f), ("Right Forearm Stretch", 0.85f),
    };
    const float Fist = -0.7f;

    /// The floating pose as a clip on a second layer, over her legs, arms and hands only (her body and head keep her
    /// idle, so she still breathes and looks about), its weight ZrAvatar's as she rises. Made from a frame of her idle
    /// with Float's muscles set. A layer rather than setting the pose from a script each frame: HumanPoseHandler's
    /// SetHumanPose on the lifted body carried her hips up with every frame, hundreds of metres into the sky
    /// (2026-11-14).
    static string FloatLayer(AnimatorController controller, Animator animator)
    {
        var idle = controller.animationClips.First(c => c.name == "idle");
        AnimationMode.StartAnimationMode();
        AnimationMode.BeginSampling();
        AnimationMode.SampleAnimationClip(animator.gameObject, idle, 2);
        AnimationMode.EndSampling();
        var handler = new HumanPoseHandler(animator.avatar, animator.transform);
        var pose = new HumanPose();
        handler.GetHumanPose(ref pose);
        handler.Dispose();
        AnimationMode.StopAnimationMode();

        var clip = new AnimationClip { name = "float" };
        var names = HumanTrait.MuscleName;
        int set = 0;
        for (int i = 0; i < names.Length; i++)
        {
            float v = pose.muscles[i];
            if (names[i].EndsWith("Stretched"))
                v = Fist;
            foreach (var f in Float)
                if (names[i] == f.muscle)
                {
                    v = f.value;
                    set++;
                }
            var curve = AnimationCurve.Constant(0, 1, v);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), Curve(names[i])), curve);
        }
        // The idle frame's body too, though the layer's mask leaves the body to her idle: so the clip shows her whole
        // when played or previewed on its own.
        var body = new[] { ("RootT.x", pose.bodyPosition.x), ("RootT.y", pose.bodyPosition.y), ("RootT.z", pose.bodyPosition.z),
                           ("RootQ.x", pose.bodyRotation.x), ("RootQ.y", pose.bodyRotation.y), ("RootQ.z", pose.bodyRotation.z),
                           ("RootQ.w", pose.bodyRotation.w) };
        foreach (var (name, v) in body)
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), name), AnimationCurve.Constant(0, 1, v));
        var settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = true;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        AssetDatabase.DeleteAsset(Dir + "Float.anim");
        AssetDatabase.CreateAsset(clip, Dir + "Float.anim");

        var mask = new AvatarMask();
        for (var part = AvatarMaskBodyPart.Root; part < AvatarMaskBodyPart.LastBodyPart; part++)
            mask.SetHumanoidBodyPartActive(part, part == AvatarMaskBodyPart.LeftLeg || part == AvatarMaskBodyPart.RightLeg ||
                                                 part == AvatarMaskBodyPart.LeftArm || part == AvatarMaskBodyPart.RightArm ||
                                                 part == AvatarMaskBodyPart.LeftFingers || part == AvatarMaskBodyPart.RightFingers);
        AssetDatabase.DeleteAsset(Dir + "Float.mask");
        AssetDatabase.CreateAsset(mask, Dir + "Float.mask");
        controller.AddLayer("float");
        var layers = controller.layers;
        var layer = layers[layers.Length - 1];
        layer.avatarMask = mask;
        layer.blendingMode = AnimatorLayerBlendingMode.Override;
        layer.defaultWeight = 0;
        layer.stateMachine.defaultState = layer.stateMachine.AddState("float");
        layer.stateMachine.defaultState.motion = clip;
        controller.layers = layers;
        AssetDatabase.SaveAssets();
        return $"float: {set} of {Float.Length} muscles set";
    }

    // Her fingers alive (2026-11-17, after the user found her arms stiff): idle2 holds them still and the float layer
    // in a fist, so a layer over all of it adds slow motion of their own, as resting fingers drift. A finger's three
    // joints curl together, the middle most (Joint); each finger drags its neighbours a little (Neighbour), the thumb
    // apart; the little finger moves most and the index least (Curl, in muscle: a tenth is about 5 degrees), the
    // spreads a little (Spread). Each a pair of sines of whole cycles in FingersFor s (periods 4-12 s), so it loops, the
    // hands drawn apart. Additive: every curve is 0 at the clip's start, its reference pose, so the clip under it keeps
    // its pose and gains the motion.
    const float FingersFor = 24, Neighbour = 0.4f, Spread = 0.08f;
    static readonly string[] Digits = { "Thumb", "Index", "Middle", "Ring", "Little" };
    static readonly float[] Curl = { 0.1f, 0.12f, 0.14f, 0.16f, 0.18f };
    static readonly float[] Joint = { 0.6f, 1, 0.7f };

    static string FingerLayer(AnimatorController controller)
    {
        var random = new System.Random(17);
        System.Func<float, float> Wave()
        {
            int a = random.Next(2, 7), b = random.Next(2, 7);
            if (b == a)
                b = a == 6 ? 2 : a + 1;
            float sa = random.Next(2) == 0 ? 1 : -1, sb = random.Next(2) == 0 ? 1 : -1;
            return t => 0.6f * sa * Mathf.Sin(2 * Mathf.PI * a * t / FingersFor) + 0.4f * sb * Mathf.Sin(2 * Mathf.PI * b * t / FingersFor);
        }
        var clip = new AnimationClip { name = "fingers" };
        int curves = 0;
        float most = 0;
        void Set(string muscle, System.Func<float, float> f)
        {
            var curve = new AnimationCurve();
            for (float t = 0; t <= FingersFor + 1e-3f; t += 0.1f)
            {
                float v = f(t);
                curve.AddKey(t, v);
                most = Mathf.Max(most, Mathf.Abs(v));
            }
            for (int k = 0; k < curve.length; k++)
                curve.SmoothTangents(k, 0);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), Curve(muscle)), curve);
            curves++;
        }
        foreach (var side in new[] { "Left", "Right" })
        {
            var own = Digits.Select(_ => Wave()).ToArray();
            for (int d = 0; d < Digits.Length; d++)
            {
                int digit = d;
                System.Func<float, float> curl = digit == 0 ? own[0]
                    : t => (own[digit](t) + Neighbour * ((digit > 1 ? own[digit - 1](t) : 0) + (digit < 4 ? own[digit + 1](t) : 0))) /
                           (1 + Neighbour * ((digit > 1 ? 1 : 0) + (digit < 4 ? 1 : 0)));
                for (int j = 1; j <= 3; j++)
                {
                    float scale = Curl[digit] * Joint[j - 1];
                    Set($"{side} {Digits[digit]} {j} Stretched", t => scale * curl(t));
                }
                var spread = Wave();
                Set($"{side} {Digits[digit]} Spread", t => Spread * spread(t));
            }
        }
        var settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = true;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        AssetDatabase.DeleteAsset(Dir + "Fingers.anim");
        AssetDatabase.CreateAsset(clip, Dir + "Fingers.anim");

        var mask = new AvatarMask();
        for (var part = AvatarMaskBodyPart.Root; part < AvatarMaskBodyPart.LastBodyPart; part++)
            mask.SetHumanoidBodyPartActive(part, part == AvatarMaskBodyPart.LeftFingers || part == AvatarMaskBodyPart.RightFingers);
        AssetDatabase.DeleteAsset(Dir + "Fingers.mask");
        AssetDatabase.CreateAsset(mask, Dir + "Fingers.mask");
        controller.AddLayer("fingers");
        var layers = controller.layers;
        var layer = layers[layers.Length - 1];
        layer.avatarMask = mask;
        layer.blendingMode = AnimatorLayerBlendingMode.Additive;
        layer.defaultWeight = 1;
        layer.stateMachine.defaultState = layer.stateMachine.AddState("fingers");
        layer.stateMachine.defaultState.motion = clip;
        controller.layers = layers;
        AssetDatabase.SaveAssets();
        return $"fingers: {curves} curves, at most {most:F2}";
    }

    // A muscle's name as a clip's curve has it: the fingers' are "LeftHand.Index.1 Stretched", "LeftHand.Thumb.Spread".
    static string Curve(string muscle)
    {
        var w = muscle.Split(' ');
        if (w.Length >= 3 && (w[0] == "Left" || w[0] == "Right") &&
            new[] { "Thumb", "Index", "Middle", "Ring", "Little" }.Contains(w[1]))
            return w.Length == 3 ? $"{w[0]}Hand.{w[1]}.{w[2]}" : $"{w[0]}Hand.{w[1]}.{w[2]} {w[3]}";
        return muscle;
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
