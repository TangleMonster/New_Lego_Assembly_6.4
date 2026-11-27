using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Lego.Core.Config;
using Lego.Composition;
using Lego.Presentation;
using TryAR.MarkerTracking;

namespace Lego.EditorTools
{
    /// <summary>
    /// One-click multi-model setup (zero hand-edited YAML): creates/updates the per-model
    /// <see cref="LegoModelProfile"/> assets (+ a car_hard <see cref="FlyInConfig"/>), adds a
    /// <see cref="ModelCatalog"/> to the CompositionRoot GameObject with both models' scene refs resolved by
    /// an INCLUDE-INACTIVE search (the model roots/steps-roots are inactive, so GameObject.Find can't see
    /// them), and wires CompositionRoot's modelCatalog + arucoCoordinator fields via SerializedObject.
    ///
    /// Run AFTER the new scripts have compiled (a type written this editor tick isn't loaded until the
    /// domain reload). Idempotent — re-running updates the same assets/component in place.
    /// </summary>
    static class SetupMultiModelTool
    {
        const string ConfigDir = "Assets/Settings/Config";

        // Per-model definitions. Scene names from the scene audit; board fields for car_easy match the
        // existing ArUco marker pair, car_hard is a placeholder (tuned when its data is authored).
        struct ModelDef
        {
            public string displayName, serverModelId, modelRootName, stepsRootName, flyInAssetPath;
            public int markerId;
            public Vector3 posOffset, scale, rotEuler;
        }

        static readonly ModelDef[] Models =
        {
            new ModelDef {
                displayName = "Car (easy)", serverModelId = "car_easy",
                modelRootName = "Lego_Car_60399", stepsRootName = "AssemblySteps",
                flyInAssetPath = ConfigDir + "/FlyInConfig.asset",
                markerId = 0, posOffset = new Vector3(0.12f, 0.14f, 0f), scale = Vector3.one,
                rotEuler = new Vector3(90f, 0f, 0f),
            },
            new ModelDef {
                displayName = "Car (hard)", serverModelId = "car_hard",
                modelRootName = "Lego_Car_77234", stepsRootName = "Lego_77243_car",
                flyInAssetPath = ConfigDir + "/FlyInConfig_Hard.asset",
                markerId = 0, posOffset = new Vector3(0.12f, 0.14f, 0f), scale = Vector3.one,
                rotEuler = new Vector3(90f, 0f, 0f),
            },
        };

        [MenuItem("Tools/Lego/Setup Multi-Model")]
        static void Setup()
        {
            var correction = AssetDatabase.LoadAssetAtPath<CorrectionConfig>(ConfigDir + "/CorrectionConfig.asset");

            // 1) Profiles (+ per-model FlyInConfig), created/updated in place.
            var profiles = new List<LegoModelProfile>();
            foreach (ModelDef def in Models)
            {
                FlyInConfig fly = AssetDatabase.LoadAssetAtPath<FlyInConfig>(def.flyInAssetPath);
                if (fly == null)
                {
                    fly = ScriptableObject.CreateInstance<FlyInConfig>();
                    AssetDatabase.CreateAsset(fly, def.flyInAssetPath);
                    Debug.Log($"[SetupMultiModel] Created {def.flyInAssetPath}");
                }

                string profilePath = $"{ConfigDir}/Profile_{def.serverModelId}.asset";
                var profile = AssetDatabase.LoadAssetAtPath<LegoModelProfile>(profilePath);
                if (profile == null)
                {
                    profile = ScriptableObject.CreateInstance<LegoModelProfile>();
                    AssetDatabase.CreateAsset(profile, profilePath);
                    Debug.Log($"[SetupMultiModel] Created {profilePath}");
                }

                profile.displayName        = def.displayName;
                profile.serverModelId      = def.serverModelId;
                profile.flyInConfig        = fly;
                profile.correctionConfig   = correction;
                profile.markerId           = def.markerId;
                profile.boardPositionOffset= def.posOffset;
                profile.boardScale         = def.scale;
                profile.boardRotationEuler = def.rotEuler;
                EditorUtility.SetDirty(profile);
                profiles.Add(profile);
            }

            // 2) CompositionRoot host GameObject + ModelCatalog component.
            var root = Object.FindAnyObjectByType<CompositionRoot>(FindObjectsInactive.Include);
            if (root == null) { Debug.LogError("[SetupMultiModel] No CompositionRoot in the open scene."); return; }
            var catalog = root.GetComponent<ModelCatalog>() ?? Undo.AddComponent<ModelCatalog>(root.gameObject);

            // The StepView's CURRENT steps-root is the proven default — reuse it for entry 0 so the working
            // car_easy config is preserved exactly (rather than trusting a by-name search).
            var stepView = Object.FindAnyObjectByType<StepView>(FindObjectsInactive.Include);
            GameObject existingStepsRoot = null;
            if (stepView != null)
                existingStepsRoot = new SerializedObject(stepView).FindProperty("stepsRoot").objectReferenceValue as GameObject;

            // 3) Fill the catalog entries with include-inactive-resolved scene refs.
            var catSo = new SerializedObject(catalog);
            SerializedProperty entries = catSo.FindProperty("entries");
            entries.arraySize = Models.Length;
            for (int i = 0; i < Models.Length; i++)
            {
                ModelDef def = Models[i];
                GameObject modelRoot = FindInScene(def.modelRootName);
                // Entry 0 = the proven default (StepView's serialized root). Others: by-name only — NO
                // GetChild(0) guess (that could wire a mesh/transform as the per-step parent → empty/wrong
                // AssemblyModel at switch). A null surfaces via ModelCatalog.OnValidate / LoadModel instead.
                GameObject stepsRoot = (i == 0 && existingStepsRoot != null)
                    ? existingStepsRoot
                    : FindUnder(modelRoot, def.stepsRootName);
                if (modelRoot == null) Debug.LogError($"[SetupMultiModel] modelRoot '{def.modelRootName}' not found — set entry {i} by hand in ModelCatalog.");
                if (stepsRoot == null) Debug.LogError($"[SetupMultiModel] stepsRoot '{def.stepsRootName}' not found under '{def.modelRootName}' — set entry {i}'s stepsRoot by hand in ModelCatalog.");

                SerializedProperty e = entries.GetArrayElementAtIndex(i);
                e.FindPropertyRelative("profile").objectReferenceValue   = profiles[i];
                e.FindPropertyRelative("modelRoot").objectReferenceValue = modelRoot;
                e.FindPropertyRelative("stepsRoot").objectReferenceValue = stepsRoot;
            }
            catSo.FindProperty("defaultIndex").intValue = 0;
            catSo.ApplyModifiedProperties();

            // 4) Wire CompositionRoot.modelCatalog (+ arucoCoordinator if present).
            var rootSo = new SerializedObject(root);
            SetRef(rootSo, "modelCatalog", catalog);
            var aruco = Object.FindAnyObjectByType<ArUcoTrackingAppCoordinator>(FindObjectsInactive.Include);
            if (aruco != null) SetRef(rootSo, "arucoCoordinator", aruco);
            rootSo.ApplyModifiedProperties();

            EditorUtility.SetDirty(catalog);
            EditorUtility.SetDirty(root);
            EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[SetupMultiModel] Done. {Models.Length} models registered on '{root.name}'. " +
                      "Review the ModelCatalog entries, then enter Play. " +
                      "(Author car_hard's per-step grouping / coordinates / instructions separately.)");
            Selection.activeObject = catalog;
        }

        static void SetRef(SerializedObject so, string field, Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[SetupMultiModel] field '{field}' not found on {so.targetObject.GetType().Name}.");
        }

        /// <summary>First GameObject in the open scene with this exact name, INCLUDING inactive ones.</summary>
        static GameObject FindInScene(string name)
        {
            foreach (GameObject rootGo in SceneManager.GetActiveScene().GetRootGameObjects())
                foreach (Transform t in rootGo.GetComponentsInChildren<Transform>(true))
                    if (t.name == name) return t.gameObject;
            return null;
        }

        /// <summary>First descendant of <paramref name="parent"/> with this exact name (include inactive).</summary>
        static GameObject FindUnder(GameObject parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return null;
            foreach (Transform t in parent.GetComponentsInChildren<Transform>(true))
                if (t != parent.transform && t.name == name) return t.gameObject;
            return null;
        }
    }
}
