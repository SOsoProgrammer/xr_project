using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class SetupBaseDogAnimator
{
    private const string BaseFbxPath = "Assets/dog/Golden Retriever Model-base.fbx";
    private const string ControllerPath = "Assets/dog/GoldenRetriever_Animator.controller";
    private const string PrefabPath = "Assets/dog/GoldenRetriever_Base.prefab";
    private const string UrpMatPath = "Assets/modeling/DogMaterials/GoldenRetriever_URP.mat";
    private const string TestScenePath = "Assets/Scenes/TestScene.unity";

    [MenuItem("Tools/Dog/Setup Base Dog State Machine")]
    public static void Run()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== SETUP DOG INTERACTION STATE MACHINE START ===");

        // 1. Configure FBX importer (Generic Rig, clean clip names, Loop Time, URP material)
        var importer = AssetImporter.GetAtPath(BaseFbxPath) as ModelImporter;
        if (importer == null)
        {
            sb.AppendLine("ERROR: FBX not found at " + BaseFbxPath);
            WriteReport(sb);
            return;
        }

        importer.animationType = ModelImporterAnimationType.Generic;
        importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        importer.importAnimation = true;

        var defaultClips = importer.defaultClipAnimations;
        if (defaultClips != null && defaultClips.Length > 0)
        {
            var clips = new ModelImporterClipAnimation[defaultClips.Length];
            for (int i = 0; i < defaultClips.Length; i++)
            {
                clips[i] = defaultClips[i];
                string cleanName = clips[i].name;
                int pipeIdx = cleanName.LastIndexOf('|');
                if (pipeIdx >= 0 && pipeIdx + 1 < cleanName.Length)
                    cleanName = cleanName.Substring(pipeIdx + 1);
                clips[i].name = cleanName;
                clips[i].loopTime = true;
            }
            importer.clipAnimations = clips;
        }

        var urpMat = AssetDatabase.LoadAssetAtPath<Material>(UrpMatPath);
        if (urpMat != null)
        {
            foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(BaseFbxPath))
            {
                if (sub is Material embeddedMat)
                {
                    importer.AddRemap(new AssetImporter.SourceAssetIdentifier(embeddedMat), urpMat);
                }
            }
        }

        importer.SaveAndReimport();

        // 2. Collect AnimationClips from base FBX
        var clipMap = new Dictionary<string, AnimationClip>();
        foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(BaseFbxPath))
        {
            if (sub is AnimationClip clip && !clip.name.StartsWith("__preview__"))
            {
                clipMap[clip.name.ToLowerInvariant()] = clip;
            }
        }

        // 3. Build AnimatorController State Machine:
        //    walk <-> fastwalk <-> run  |  default (no animation)  |  sit
        if (AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath) != null)
        {
            AssetDatabase.DeleteAsset(ControllerPath);
        }

        var controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
        controller.AddParameter("IsDefault", AnimatorControllerParameterType.Bool);
        controller.AddParameter("IsSitting", AnimatorControllerParameterType.Bool);

        var sm = controller.layers[0].stateMachine;
        sm.entryPosition = new Vector3(40f, 120f, 0f);
        sm.anyStatePosition = new Vector3(40f, 20f, 0f);
        sm.exitPosition = new Vector3(40f, 260f, 0f);

        AnimatorState sWalk = AddState(sm, "walk", clipMap, new Vector3(300f, 120f, 0f));
        AnimatorState sFastWalk = AddState(sm, "fastwalk", clipMap, new Vector3(580f, 120f, 0f));
        AnimatorState sRun = AddState(sm, "run", clipMap, new Vector3(860f, 120f, 0f));

        // Animation-less Default state (motion = null, writeDefaultValues = true)
        AnimatorState sDefault = sm.AddState("default", new Vector3(440f, 260f, 0f));
        sDefault.motion = null;
        sDefault.writeDefaultValues = true;

        AnimatorState sSit = AddState(sm, "sit", clipMap, new Vector3(720f, 260f, 0f));

        sm.defaultState = sWalk;

        // Walk <-> FastWalk <-> Run
        AddTransition(sWalk, sFastWalk, 0.20f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Greater, 1.35f));
        AddTransition(sFastWalk, sWalk, 0.20f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Less, 1.35f));
        AddTransition(sFastWalk, sRun, 0.18f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Greater, 2.4f));
        AddTransition(sRun, sFastWalk, 0.20f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Less, 2.4f));

        // Any movement -> Default (player nearby)
        AddTransition(sWalk, sDefault, 0.20f,
            ("IsDefault", AnimatorConditionMode.If, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f));
        AddTransition(sFastWalk, sDefault, 0.20f,
            ("IsDefault", AnimatorConditionMode.If, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f));
        AddTransition(sRun, sDefault, 0.22f,
            ("IsDefault", AnimatorConditionMode.If, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f));

        // Default -> Walk / Run (resume wander or called to run immediately)
        AddTransition(sDefault, sRun, 0.15f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Greater, 2.4f));
        AddTransition(sDefault, sWalk, 0.20f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Less, 2.4f));

        // Walk -> Run (direct jump when called to run immediately)
        AddTransition(sWalk, sRun, 0.15f,
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Greater, 2.4f));

        // Default <-> Sit (Right controller sit interaction)
        AddTransition(sDefault, sSit, 0.25f, ("IsSitting", AnimatorConditionMode.If, 0f));
        AddTransition(sSit, sDefault, 0.25f,
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("IsDefault", AnimatorConditionMode.If, 0f));

        // Any movement -> Sit (Right controller sit interaction)
        AddTransition(sWalk, sSit, 0.25f, ("IsSitting", AnimatorConditionMode.If, 0f));
        AddTransition(sFastWalk, sSit, 0.25f, ("IsSitting", AnimatorConditionMode.If, 0f));
        AddTransition(sRun, sSit, 0.25f, ("IsSitting", AnimatorConditionMode.If, 0f));

        // Sit -> Run / Walk (Left controller call -> Run immediately, or stand up -> Walk)
        AddTransition(sSit, sRun, 0.15f,
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Greater, 2.4f));
        AddTransition(sSit, sWalk, 0.20f,
            ("IsSitting", AnimatorConditionMode.IfNot, 0f),
            ("IsDefault", AnimatorConditionMode.IfNot, 0f),
            ("Speed", AnimatorConditionMode.Less, 2.4f));

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        sb.AppendLine($"Created AnimatorController at {ControllerPath} with 5 states (walk, fastwalk, run, default[no-anim], sit) & 14 transitions.");

        // 4. Create/update GoldenRetriever_Base.prefab
        var baseFbxObj = AssetDatabase.LoadAssetAtPath<GameObject>(BaseFbxPath);
        var tempInstance = (GameObject)PrefabUtility.InstantiatePrefab(baseFbxObj);
        tempInstance.name = "Golden Retriever Model";

        var animator = tempInstance.GetComponent<Animator>();
        if (animator == null) animator = tempInstance.AddComponent<Animator>();
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        var rb = tempInstance.GetComponent<Rigidbody>();
        if (rb == null) rb = tempInstance.AddComponent<Rigidbody>();
        rb.isKinematic = true;
        rb.useGravity = false;
        rb.constraints = RigidbodyConstraints.FreezeRotation;

        var box = tempInstance.GetComponent<BoxCollider>();
        if (box == null) box = tempInstance.AddComponent<BoxCollider>();
        box.center = Vector3.zero;
        box.size = new Vector3(0.4f, 0.65f, 0.9f);

        var fsm = tempInstance.GetComponent<DogStateMachine>();
        if (fsm == null) fsm = tempInstance.AddComponent<DogStateMachine>();

        var prefabAsset = PrefabUtility.SaveAsPrefabAsset(tempInstance, PrefabPath);
        Object.DestroyImmediate(tempInstance);
        sb.AppendLine($"Saved Prefab at {PrefabPath}.");

        // 5. Update TestScene to use updated GoldenRetriever_Base.prefab
        Scene testScene = EditorSceneManager.OpenScene(TestScenePath, OpenSceneMode.Single);
        Vector3 dogPos = new Vector3(-5.2f, 0.33f, 6.0f);
        Quaternion dogRot = Quaternion.Euler(0f, 260f, 0f);
        Vector3 dogScale = Vector3.one;

        var roots = new List<GameObject>(testScene.GetRootGameObjects());
        foreach (var root in roots)
        {
            if (root.name.Contains("Golden Retriever") || root.GetComponent<DogWander>() != null || root.GetComponent<DogStateMachine>() != null)
            {
                dogPos = root.transform.position;
                if (dogPos.y < 0.1f) dogPos.y = 0.33f;
                dogRot = root.transform.rotation;
                dogScale = root.transform.localScale;
                Object.DestroyImmediate(root);
            }
        }

        var sceneDog = (GameObject)PrefabUtility.InstantiatePrefab(prefabAsset, testScene);
        sceneDog.name = "Golden Retriever Model";
        sceneDog.transform.position = dogPos;
        sceneDog.transform.rotation = dogRot;
        sceneDog.transform.localScale = dogScale;

        bool saved = EditorSceneManager.SaveScene(testScene, TestScenePath);
        sb.AppendLine($"Saved TestScene ({TestScenePath}): {saved}");
        sb.AppendLine("=== SETUP DOG INTERACTION STATE MACHINE END ===");

        WriteReport(sb);
    }

    private static AnimatorState AddState(AnimatorStateMachine sm, string key, Dictionary<string, AnimationClip> clipMap, Vector3 pos)
    {
        var state = sm.AddState(key, pos);
        if (clipMap.TryGetValue(key, out var clip))
        {
            state.motion = clip;
        }
        return state;
    }

    private static void AddTransition(AnimatorState from, AnimatorState to, float duration, params (string param, AnimatorConditionMode mode, float threshold)[] conditions)
    {
        var t = from.AddTransition(to);
        t.hasExitTime = false;
        t.hasFixedDuration = true;
        t.duration = duration;
        foreach (var c in conditions)
        {
            t.AddCondition(c.mode, c.threshold, c.param);
        }
    }

    private static void WriteReport(StringBuilder sb)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/dog_fsm_report.txt", sb.ToString());
        Debug.Log(sb.ToString());
    }
}
